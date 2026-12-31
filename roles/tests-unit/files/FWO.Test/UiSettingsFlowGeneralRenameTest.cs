using System.Reflection;
using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Services.Flow;
using FWO.Test.Mocks;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// The rename dialog of Settings > Flow > General: soft and hard rename of existing flow objects (#5902).
    /// </summary>
    [TestFixture]
    internal class UiSettingsFlowGeneralRenameTest
    {
        private readonly List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];

        [SetUp]
        public void ClearMessages()
        {
            messages.Clear();
        }

        private static FlowNamingCandidate Candidate(long id, string? name, params (int ManagementId, string Name, bool Active)[] mappings)
        {
            return new FlowNamingCandidate
            {
                Id = id,
                Name = name,
                Mappings = [.. mappings.Select(mapping => new FlowNamingMapping { ManagementId = mapping.ManagementId, Name = mapping.Name, FlowActive = mapping.Active })]
            };
        }

        /// <summary>
        /// Management 3 ranks first. Flow object 1 has no name, 2 is named after an object of management 7, 3 has a name
        /// chosen by hand.
        /// </summary>
        private IRenderedComponent<SettingsFlowGeneral> RenderPage(BunitContext context, out SimulatedFlowNamingApiConn apiConnection,
            SimulatedGlobalConfig? globalConfig = null)
        {
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddScoped<DomEventService>();
            context.Services.AddSingleton<IAuthorizationService>(new AllowAllAuthorizationService());
            AuthenticationStateProvider authStateProvider = new SettingsStatesAuthStateProvider([Roles.Admin]);
            context.Services.AddSingleton(authStateProvider);
            apiConnection = new SimulatedFlowNamingApiConn();
            apiConnection.Managements.AddRange([new Management { Id = 3, Name = "mgm-3" }, new Management { Id = 7, Name = "mgm-7" }]);
            apiConnection.CandidatesByQuery[FlowQueries.getFlowNwObjectNamingCandidates] =
            [
                Candidate(1, null, (3, "from-3", true)),
                Candidate(2, "from-7", (3, "top-3", true), (7, "from-7", true)),
                Candidate(3, "my-name", (3, "other-3", true))
            ];
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<GlobalConfig>(globalConfig ?? new SimulatedGlobalConfig());
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig { User = { Roles = [Roles.Admin] } });

            Action<Exception?, string, string, bool> displayMessage = (exception, title, message, error) => messages.Add((exception, title, message, error));
            Task<AuthenticationState> authState = authStateProvider.GetAuthenticationStateAsync();
            IRenderedComponent<SettingsFlowGeneral> component = context.Render<SettingsFlowGeneral>(parameters => parameters
                .AddCascadingValue(displayMessage)
                .AddCascadingValue(authState));
            component.WaitForAssertion(() => Assert.That(component.Markup, Does.Contain("mgm-7")));
            return component;
        }

        private static async Task Invoke(IRenderedComponent<SettingsFlowGeneral> component, string methodName, params object[] arguments)
        {
            MethodInfo method = typeof(SettingsFlowGeneral).GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new MissingMethodException(nameof(SettingsFlowGeneral), methodName);
            await component.InvokeAsync(async () =>
            {
                object? result = method.Invoke(component.Instance, arguments);
                if (result is Task task)
                {
                    await task;
                }
            });
        }

        private static T? GetField<T>(IRenderedComponent<SettingsFlowGeneral> component, string fieldName)
        {
            return (T?)typeof(SettingsFlowGeneral).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(component.Instance);
        }

        [Test]
        public async Task RenameDialog_ShowsTheCountsOfBothModesWithoutWriting()
        {
            await using BunitContext context = new();
            IRenderedComponent<SettingsFlowGeneral> component = RenderPage(context, out SimulatedFlowNamingApiConn apiConnection);

            await Invoke(component, "OpenRenamePreview");

            Assert.That(apiConnection.Updates, Is.Empty);
            FlowRenamePlan? plan = GetField<FlowRenamePlan>(component, "renamePlan");
            Assert.That(plan?.ChangesFor(FlowRenameMode.Soft), Has.Count.EqualTo(2));
            Assert.That(plan?.ChangesFor(FlowRenameMode.Hard), Has.Count.EqualTo(3));
            Assert.That(GetField<List<FlowRenameChange>>(component, "selectedRenameChanges")?.Select(change => change.Id), Is.EqualTo(new List<long> { 1, 2 }));
            component.WaitForAssertion(() => Assert.That(component.Markup, Does.Contain("top-3").And.Contain("from-7")));
            Assert.That(component.Markup, Does.Not.Contain("other-3"));

            await component.InvokeAsync(() => component.Find("#flowRenameHard").Change(true));

            component.WaitForAssertion(() => Assert.That(component.Markup, Does.Contain("other-3")));
        }

        [Test]
        public async Task SoftRename_WritesOnlyNamesTakenFromMappedObjects()
        {
            await using BunitContext context = new();
            IRenderedComponent<SettingsFlowGeneral> component = RenderPage(context, out SimulatedFlowNamingApiConn apiConnection);

            await Invoke(component, "OpenRenamePreview");
            await component.InvokeAsync(() => component.Find(".custom-modal-footer .btn-warning").Click());

            Assert.That(apiConnection.Updates.Select(update => (update.Id, update.Name)), Is.EqualTo(new List<(long, string)> { (1, "from-3"), (2, "top-3") }));
            Assert.That(GetField<FlowRenamePlan>(component, "renamePlan"), Is.Null);
            Assert.That(messages.Single(message => !message.IsError).Message, Is.EqualTo("U5338"));
        }

        [Test]
        public async Task HardRename_AsksFirstAndThenRenamesAlsoNamesChosenByHand()
        {
            await using BunitContext context = new();
            IRenderedComponent<SettingsFlowGeneral> component = RenderPage(context, out SimulatedFlowNamingApiConn apiConnection);

            await Invoke(component, "OpenRenamePreview");
            await component.InvokeAsync(() => component.Find("#flowRenameHard").Change(true));
            await component.InvokeAsync(() => component.Find(".custom-modal-footer .btn-warning").Click());

            Assert.That(apiConnection.Updates, Is.Empty);
            Assert.That(GetField<bool>(component, "HardRenameConfirmMode"), Is.True);

            await component.InvokeAsync(() => component.Find(".custom-modal-sm .custom-modal-footer .btn-danger").Click());

            Assert.That(apiConnection.Updates.Select(update => update.Id), Is.EqualTo(new List<long> { 1, 2, 3 }));
            Assert.That(GetField<bool>(component, "HardRenameConfirmMode"), Is.False);
        }

        private static void SwapManagements(IRenderedComponent<SettingsFlowGeneral> component)
        {
            RowDragSimulation.DragRow(() => [.. component.Find("table").QuerySelectorAll("tbody tr")], 0, 1);
        }

        [Test]
        public async Task Save_OpensTheRenameDialogOnlyWhenTheRankingChanged()
        {
            await using BunitContext context = new();
            IRenderedComponent<SettingsFlowGeneral> component = RenderPage(context, out SimulatedFlowNamingApiConn apiConnection);

            // nothing is saved yet, but the order shown is the one by id that already applies
            await Invoke(component, "SaveNamingSource");

            Assert.That(apiConnection.Updates.Select(update => update.Id), Is.EqualTo(new List<long> { 1 }));
            Assert.That(GetField<FlowRenamePlan>(component, "renamePlan"), Is.Null);

            SwapManagements(component);
            await Invoke(component, "SaveNamingSource");

            Assert.That(GetField<FlowRenamePlan>(component, "renamePlan"), Is.Not.Null);

            await Invoke(component, "CloseRenamePreview");
            await Invoke(component, "SaveNamingSource");

            Assert.That(GetField<FlowRenamePlan>(component, "renamePlan"), Is.Null);
        }

        [Test]
        public async Task Save_WithANewManagementAtTheEndDoesNotOpenTheRenameDialog()
        {
            await using BunitContext context = new();
            IRenderedComponent<SettingsFlowGeneral> component = RenderPage(context, out _, new SimulatedGlobalConfig { FlowNamingSourceManagementRanking = "[3]" });

            await Invoke(component, "SaveNamingSource");

            Assert.That(messages.Exists(message => message.IsError), Is.False);
            Assert.That(GetField<FlowRenamePlan>(component, "renamePlan"), Is.Null);
        }

        /// <summary>
        /// Saving the ranking, loading the naming candidates and writing missing names can each fail. The next "Save" then
        /// still has to open the dialog for the changed ranking.
        /// </summary>
        [TestCase(nameof(ConfigQueries.upsertConfigItems))]
        [TestCase(nameof(FlowMutations.updateFlowNwObjects))]
        [TestCase(nameof(FlowQueries.getFlowTimeObjectNamingCandidates))]
        public async Task Save_AgainAfterAFailureOpensTheRenameDialog(string failingStep)
        {
            await using BunitContext context = new();
            IRenderedComponent<SettingsFlowGeneral> component = RenderPage(context, out SimulatedFlowNamingApiConn apiConnection);
            SwapManagements(component);
            string failingQuery = failingStep switch
            {
                nameof(ConfigQueries.upsertConfigItems) => ConfigQueries.upsertConfigItems,
                nameof(FlowMutations.updateFlowNwObjects) => FlowMutations.updateFlowNwObjects,
                _ => FlowQueries.getFlowTimeObjectNamingCandidates
            };
            apiConnection.FailingQueries.Add(failingQuery);

            await Invoke(component, "SaveNamingSource");

            Assert.That(messages.Exists(message => message.IsError), Is.True);
            Assert.That(GetField<FlowRenamePlan>(component, "renamePlan"), Is.Null);

            apiConnection.FailingQueries.Clear();
            await Invoke(component, "SaveNamingSource");

            Assert.That(GetField<FlowRenamePlan>(component, "renamePlan"), Is.Not.Null);
        }

        [Test]
        public async Task Save_AfterARenameWithAnUnsavedRankingDoesNotOpenTheDialogAgain()
        {
            await using BunitContext context = new();
            IRenderedComponent<SettingsFlowGeneral> component = RenderPage(context, out _);
            SwapManagements(component);

            await Invoke(component, "OpenRenamePreview");
            await Invoke(component, "ApplyRenames");
            await Invoke(component, "SaveNamingSource");

            Assert.That(messages.Exists(message => message.IsError), Is.False);
            Assert.That(GetField<FlowRenamePlan>(component, "renamePlan"), Is.Null);
        }
    }
}
