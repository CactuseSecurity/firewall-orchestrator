using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data.Flow;
using FWO.Services.Flow;
using FWO.Test.Mocks;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class FlowLeadingRenameTest
    {
        private readonly List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
        private readonly List<FlowRenameChange> renamed = [];

        [SetUp]
        public void ClearRecords()
        {
            messages.Clear();
            renamed.Clear();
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

        private IRenderedComponent<FlowLeadingRename> Render(BunitContext context, out SimulatedFlowNamingApiConn apiConnection, FlowNamingCandidate candidate)
        {
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService>(new AllowAllAuthorizationService());
            AuthenticationStateProvider authStateProvider = new SettingsStatesAuthStateProvider([Roles.Admin]);
            context.Services.AddSingleton(authStateProvider);
            apiConnection = new SimulatedFlowNamingApiConn();
            apiConnection.CandidatesByQuery[FlowQueries.getFlowNwObjectNamingCandidates] = [candidate];
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig { User = { Roles = [Roles.Admin] } });

            Action<Exception?, string, string, bool> displayMessage = (exception, title, message, error) => messages.Add((exception, title, message, error));
            Task<AuthenticationState> authState = authStateProvider.GetAuthenticationStateAsync();
            return context.Render<FlowLeadingRename>(parameters => parameters
                .Add(component => component.Kind, FlowNamingKind.NetworkObject)
                .Add(component => component.OnRenamed, (FlowRenameChange change) => renamed.Add(change))
                .AddCascadingValue(displayMessage)
                .AddCascadingValue(authState));
        }

        [Test]
        public async Task NameFromMappedObject_IsRenamedRightAwayAndReported()
        {
            await using BunitContext context = new();
            IRenderedComponent<FlowLeadingRename> component = Render(context, out SimulatedFlowNamingApiConn apiConnection,
                Candidate(5, "old-leading", (3, "old-leading", false), (3, "new-leading", true)));

            await component.InvokeAsync(() => component.Instance.AfterLeadingChangeAsync(5, 3));

            Assert.That(apiConnection.Updates, Is.EqualTo(new List<(string, long, string)> { (FlowMutations.updateFlowNwObjects, 5, "new-leading") }));
            Assert.That(renamed.Single().NewName, Is.EqualTo("new-leading"));
            Assert.That(messages.Single().IsError, Is.False);
            Assert.That(component.FindAll(".custom-modal-footer"), Is.Empty);
        }

        [Test]
        public async Task NameChosenByHand_AsksFirstAndRenamesAfterConfirmation()
        {
            await using BunitContext context = new();
            IRenderedComponent<FlowLeadingRename> component = Render(context, out SimulatedFlowNamingApiConn apiConnection,
                Candidate(5, "my-name", (3, "old-leading", false), (3, "new-leading", true)));

            await component.InvokeAsync(() => component.Instance.AfterLeadingChangeAsync(5, 3));

            Assert.That(apiConnection.Updates, Is.Empty);
            Assert.That(component.Markup, Does.Contain("U5340"));
            Assert.That(component.FindAll(".custom-modal-footer .btn-danger"), Has.Count.EqualTo(1));

            await component.InvokeAsync(() => component.Find(".custom-modal-footer .btn-danger").Click());

            Assert.That(apiConnection.Updates, Is.EqualTo(new List<(string, long, string)> { (FlowMutations.updateFlowNwObjects, 5, "new-leading") }));
            Assert.That(renamed.Single().OldName, Is.EqualTo("my-name"));
        }

        [Test]
        public async Task NameChosenByHand_StaysWhenTheUserCancels()
        {
            await using BunitContext context = new();
            IRenderedComponent<FlowLeadingRename> component = Render(context, out SimulatedFlowNamingApiConn apiConnection,
                Candidate(5, "my-name", (3, "old-leading", false), (3, "new-leading", true)));

            await component.InvokeAsync(() => component.Instance.AfterLeadingChangeAsync(5, 3));
            await component.InvokeAsync(() => component.Find(".custom-modal-footer .btn-secondary").Click());

            Assert.That(apiConnection.Updates, Is.Empty);
            Assert.That(renamed, Is.Empty);
            Assert.That(messages, Is.Empty);
        }

        [Test]
        public async Task LowerRankedManagement_LeavesTheNameAlone()
        {
            await using BunitContext context = new();
            IRenderedComponent<FlowLeadingRename> component = Render(context, out SimulatedFlowNamingApiConn apiConnection,
                Candidate(5, "top", (3, "top", true), (7, "lower-new", true)));

            await component.InvokeAsync(() => component.Instance.AfterLeadingChangeAsync(5, 7));

            Assert.That(apiConnection.Updates, Is.Empty);
            Assert.That(renamed, Is.Empty);
            Assert.That(component.FindAll(".custom-modal-footer"), Is.Empty);
        }

        [Test]
        public async Task MissingName_IsFilledInWithoutAMessage()
        {
            await using BunitContext context = new();
            IRenderedComponent<FlowLeadingRename> component = Render(context, out SimulatedFlowNamingApiConn apiConnection,
                Candidate(5, null, (3, "from-3", true)));

            await component.InvokeAsync(() => component.Instance.AfterLeadingChangeAsync(5, 7));

            Assert.That(apiConnection.Updates.Single().Name, Is.EqualTo("from-3"));
            Assert.That(renamed, Has.Count.EqualTo(1));
            Assert.That(messages, Is.Empty);
        }

        [Test]
        public async Task ConfirmedRename_ReportsAnObjectRenamedInTheMeantime()
        {
            await using BunitContext context = new();
            IRenderedComponent<FlowLeadingRename> component = Render(context, out SimulatedFlowNamingApiConn apiConnection,
                Candidate(5, "my-name", (3, "old-leading", false), (3, "new-leading", true)));

            await component.InvokeAsync(() => component.Instance.AfterLeadingChangeAsync(5, 3));
            apiConnection.ChangedMeanwhile.Add(5);
            await component.InvokeAsync(() => component.Find(".custom-modal-footer .btn-danger").Click());

            Assert.That(apiConnection.Updates, Is.Empty);
            Assert.That(renamed, Is.Empty);
            Assert.That(messages.Single(), Is.EqualTo((default(Exception), "rename_flow_object", "E5299", true)));
        }
    }
}
