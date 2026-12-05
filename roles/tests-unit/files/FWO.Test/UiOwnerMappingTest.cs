using AngleSharp.Dom;
using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Config.Api.Data;
using FWO.Services.EventMediator.Events;
using FWO.Services.EventMediator.Interfaces;
using FWO.Test.Mocks;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Reflection;

namespace FWO.Test
{
    /// <summary>
    /// Tests the owner mapping popup: loading, saving the mapping source settings, triggering the rule owner
    /// rebuild and closing.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    internal class UiOwnerMappingTest
    {
        private readonly List<(Exception? Exception, string Title, string Message, bool Error)> messages = [];

        [SetUp]
        public void SetUp()
        {
            messages.Clear();
        }

        [Test]
        public async Task Render_AdminSeesEnabledButtonsAndEditor()
        {
            await using BunitContext context = CreateContext(Roles.Admin, new OwnerMappingTestApiConn(), new OwnerMappingEventMediator(), out SimulatedUserConfig userConfig);

            IRenderedComponent<OwnerMapping> popup = Render(context, display: true);

            popup.WaitForAssertion(() =>
            {
                Assert.That(FindButton(popup, userConfig.GetText("save")).HasAttribute("disabled"), Is.False);
                Assert.That(FindButton(popup, userConfig.GetText("H5913")).HasAttribute("disabled"), Is.False);
                Assert.That(popup.FindComponents<OwnerMappingSourceEditor>(), Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task Render_AuditorSeesDisabledButtons()
        {
            await using BunitContext context = CreateContext(Roles.Auditor, new OwnerMappingTestApiConn(), new OwnerMappingEventMediator(), out SimulatedUserConfig userConfig);

            IRenderedComponent<OwnerMapping> popup = Render(context, display: true);

            popup.WaitForAssertion(() =>
            {
                Assert.That(FindButton(popup, userConfig.GetText("save")).HasAttribute("disabled"), Is.True);
                Assert.That(FindButton(popup, userConfig.GetText("H5913")).HasAttribute("disabled"), Is.True);
            });
        }

        [Test]
        public async Task Render_HiddenPopupDoesNotRenderEditor()
        {
            await using BunitContext context = CreateContext(Roles.Admin, new OwnerMappingTestApiConn(), new OwnerMappingEventMediator(), out _);

            IRenderedComponent<OwnerMapping> popup = Render(context, display: false);

            Assert.That(popup.FindComponents<OwnerMappingSourceEditor>(), Is.Empty);
        }

        [Test]
        public async Task Init_SubscribesHandlerWhichRunsTheRuleOwnerMapping()
        {
            OwnerMappingEventMediator mediator = new();
            await using BunitContext context = CreateContext(Roles.Admin, new OwnerMappingTestApiConn(), mediator, out _);

            Render(context, display: true);

            Assert.That(mediator.Handler, Is.Not.Null);
            TaskCompletionSource<bool> completion = new();
            mediator.Handler!(new UpdateRuleOwnerMappingEvent(new UpdateRuleOwnerMappingEventArgs { Completion = completion }));

            // the real handler runs against the test API; it has to report its outcome either way
            Task finished = await Task.WhenAny(completion.Task, Task.Delay(TimeSpan.FromSeconds(10)));
            Assert.That(finished, Is.SameAs(completion.Task));
        }

        [Test]
        public async Task Init_ShowsErrorWhenConfigCannotBeLoaded()
        {
            // a disposed config refuses to hand out its editable copy
            SimulatedGlobalConfig globalConfig = new();
            globalConfig.Dispose();
            await using BunitContext context = CreateContext(Roles.Admin, new OwnerMappingTestApiConn(), new OwnerMappingEventMediator(), out SimulatedUserConfig userConfig, globalConfig);

            Render(context, display: true);

            Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                message => message.Exception != null && message.Title == userConfig.GetText("modelling_settings") && message.Error));
        }

        [Test]
        public async Task Recalculate_SuccessConfirmsRebuild()
        {
            OwnerMappingEventMediator mediator = new() { Outcome = MediatorOutcome.Success };
            await using BunitContext context = CreateContext(Roles.Admin, new OwnerMappingTestApiConn(), mediator, out SimulatedUserConfig userConfig);
            IRenderedComponent<OwnerMapping> popup = Render(context, display: true);

            await popup.InvokeAsync(() => FindButton(popup, userConfig.GetText("H5913")).Click());

            popup.WaitForAssertion(() => Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                message => message.Message == userConfig.GetText("U5503") && !message.Error)));
            UpdateRuleOwnerMappingEventArgs args = mediator.LastArgs!;
            Assert.Multiple(() =>
            {
                Assert.That(args.isFullReInitialize, Is.True);
                Assert.That(args.TriggeredByChange, Is.False);
                Assert.That(GetField<bool>(popup.Instance, "OwnerMappingCalcInProgress"), Is.False);
            });
        }

        [Test]
        public async Task Recalculate_FailureShowsError()
        {
            OwnerMappingEventMediator mediator = new() { Outcome = MediatorOutcome.Failure };
            await using BunitContext context = CreateContext(Roles.Admin, new OwnerMappingTestApiConn(), mediator, out SimulatedUserConfig userConfig);
            IRenderedComponent<OwnerMapping> popup = Render(context, display: true);

            await popup.InvokeAsync(() => FindButton(popup, userConfig.GetText("H5913")).Click());

            popup.WaitForAssertion(() => Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                message => message.Message == userConfig.GetText("E5502") && message.Error)));
        }

        [Test]
        public async Task Recalculate_ExceptionShowsError()
        {
            OwnerMappingEventMediator mediator = new() { Outcome = MediatorOutcome.Exception };
            await using BunitContext context = CreateContext(Roles.Admin, new OwnerMappingTestApiConn(), mediator, out SimulatedUserConfig userConfig);
            IRenderedComponent<OwnerMapping> popup = Render(context, display: true);

            await popup.InvokeAsync(() => FindButton(popup, userConfig.GetText("H5913")).Click());

            popup.WaitForAssertion(() => Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                message => message.Exception != null && message.Message == userConfig.GetText("E5503") && message.Error)));
        }

        [Test]
        public async Task Recalculate_ShowsLoadingWhileInProgress()
        {
            OwnerMappingEventMediator mediator = new() { Outcome = MediatorOutcome.Pending };
            await using BunitContext context = CreateContext(Roles.Admin, new OwnerMappingTestApiConn(), mediator, out SimulatedUserConfig userConfig);
            IRenderedComponent<OwnerMapping> popup = Render(context, display: true);

            await popup.InvokeAsync(() => FindButton(popup, userConfig.GetText("H5913")).Click());

            popup.WaitForAssertion(() =>
            {
                Assert.That(popup.FindComponents<Loading>(), Has.Count.EqualTo(1));
                Assert.That(FindButtons(popup, userConfig.GetText("H5913")), Is.Empty);
            });

            await popup.InvokeAsync(() => mediator.LastArgs!.Completion!.SetResult(true));

            popup.WaitForAssertion(() => Assert.That(FindButtons(popup, userConfig.GetText("H5913")), Has.Count.EqualTo(1)));
        }

        [Test]
        public async Task Save_WithoutChangeWritesConfigWithoutRebuild()
        {
            OwnerMappingTestApiConn apiConn = new();
            OwnerMappingEventMediator mediator = new();
            await using BunitContext context = CreateContext(Roles.Admin, apiConn, mediator, out SimulatedUserConfig userConfig);
            IRenderedComponent<OwnerMapping> popup = Render(context, display: true);

            await popup.InvokeAsync(() => FindButton(popup, userConfig.GetText("save")).Click());

            popup.WaitForAssertion(() => Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                message => message.Message == userConfig.GetText("U5301") && !message.Error)));
            Assert.That(mediator.PublishCount, Is.EqualTo(0));
        }

        [Test]
        public async Task Save_WithSourceChangeRecordsPendingChangesAndRebuilds()
        {
            OwnerMappingTestApiConn apiConn = new();
            OwnerMappingEventMediator mediator = new() { Outcome = MediatorOutcome.Success };
            await using BunitContext context = CreateContext(Roles.Admin, apiConn, mediator, out SimulatedUserConfig userConfig);
            IRenderedComponent<OwnerMapping> popup = Render(context, display: true);
            OwnerMappingSourceHandler handler = GetField<OwnerMappingSourceHandler>(popup.Instance, "ownerMappingSourceHandler");
            await popup.InvokeAsync(() => handler.SelectSource(OwnerMappingSourceStm.IpBased));

            await popup.InvokeAsync(() => FindButton(popup, userConfig.GetText("save")).Click());

            popup.WaitForAssertion(() => Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                message => message.Message == userConfig.GetText("U5301") && !message.Error)));
            Assert.Multiple(() =>
            {
                Assert.That(apiConn.Queries, Does.Contain(ConfigQueries.upsertConfigItems));
                Assert.That(apiConn.Queries, Does.Contain(ConfigQueries.upsertConfigItem));
                Assert.That(mediator.LastArgs!.TriggeredByChange, Is.True);
                Assert.That(mediator.LastArgs!.Changes, Is.Not.Empty);
                Assert.That(handler.AppliedChanges, Is.Empty);
            });
        }

        [Test]
        public async Task Save_WithFailedRebuildShowsError()
        {
            OwnerMappingEventMediator mediator = new() { Outcome = MediatorOutcome.Failure };
            await using BunitContext context = CreateContext(Roles.Admin, new OwnerMappingTestApiConn(), mediator, out SimulatedUserConfig userConfig);
            IRenderedComponent<OwnerMapping> popup = Render(context, display: true);
            OwnerMappingSourceHandler handler = GetField<OwnerMappingSourceHandler>(popup.Instance, "ownerMappingSourceHandler");
            await popup.InvokeAsync(() => handler.SelectSource(OwnerMappingSourceStm.IpBased));

            await popup.InvokeAsync(() => FindButton(popup, userConfig.GetText("save")).Click());

            popup.WaitForAssertion(() => Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                message => message.Message == userConfig.GetText("E5502") && message.Error)));
            Assert.Multiple(() =>
            {
                Assert.That(messages.Any(message => message.Message == userConfig.GetText("U5301")), Is.False);
                Assert.That(handler.AppliedChanges, Is.Not.Empty);
                Assert.That(GetField<bool>(popup.Instance, "OwnerMappingCalcInProgress"), Is.False);
            });
        }

        [Test]
        public async Task Save_WithInvalidSettingsShowsValidationError()
        {
            OwnerMappingTestApiConn apiConn = new();
            await using BunitContext context = CreateContext(Roles.Admin, apiConn, new OwnerMappingEventMediator(), out SimulatedUserConfig userConfig);
            IRenderedComponent<OwnerMapping> popup = Render(context, display: true);
            OwnerMappingSourceHandler handler = GetField<OwnerMappingSourceHandler>(popup.Instance, "ownerMappingSourceHandler");
            // the custom field source needs at least one owner key, and none is configured
            await popup.InvokeAsync(() => handler.SelectSource(OwnerMappingSourceStm.CustomField));

            await popup.InvokeAsync(() => FindButton(popup, userConfig.GetText("save")).Click());

            popup.WaitForAssertion(() => Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                message => message.Message == userConfig.GetText(OwnerMappingSourceHandler.kNoOwnerKeyError) && message.Error)));
            Assert.That(apiConn.Queries, Does.Not.Contain(ConfigQueries.upsertConfigItems));
        }

        [Test]
        public async Task Save_BeforeConfigIsLoadedShowsError()
        {
            await using BunitContext context = CreateContext(Roles.Admin, new OwnerMappingTestApiConn(), new OwnerMappingEventMediator(), out SimulatedUserConfig userConfig);
            IRenderedComponent<OwnerMapping> popup = Render(context, display: true);
            SetField<ConfigData?>(popup.Instance, "ConfigData", null);

            await popup.InvokeAsync(() => FindButton(popup, userConfig.GetText("save")).Click());

            popup.WaitForAssertion(() => Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                message => message.Exception is ArgumentException && message.Title == userConfig.GetText("modelling_settings"))));
        }

        [Test]
        public async Task Close_DiscardsEditsAndReportsHiddenState()
        {
            await using BunitContext context = CreateContext(Roles.Admin, new OwnerMappingTestApiConn(), new OwnerMappingEventMediator(), out SimulatedUserConfig userConfig);
            bool? reportedDisplay = null;
            IRenderedComponent<OwnerMapping> popup = Render(context, display: true, value => reportedDisplay = value);
            OwnerMappingSourceHandler handler = GetField<OwnerMappingSourceHandler>(popup.Instance, "ownerMappingSourceHandler");
            await popup.InvokeAsync(() => handler.SelectSource(OwnerMappingSourceStm.NameField));

            await popup.InvokeAsync(() => FindButton(popup, userConfig.GetText("cancel")).Click());

            Assert.Multiple(() =>
            {
                Assert.That(reportedDisplay, Is.False);
                Assert.That(handler.SelectedSource, Is.EqualTo(OwnerMappingSourceStm.Disabled));
            });
        }

        [Test]
        public async Task Dispose_UnsubscribesHandler()
        {
            OwnerMappingEventMediator mediator = new();
            await using BunitContext context = CreateContext(Roles.Admin, new OwnerMappingTestApiConn(), mediator, out _);
            IRenderedComponent<OwnerMapping> popup = Render(context, display: true);

            await popup.InvokeAsync(popup.Instance.Dispose);

            Assert.That(mediator.UnsubscribedNames, Does.Contain("UpdateOwnerRuleMappings"));
        }

        private IRenderedComponent<OwnerMapping> Render(BunitContext context, bool display, Action<bool>? displayChanged = null)
        {
            Action<Exception?, string, string, bool> displayMessage = (exception, title, message, error) => messages.Add((exception, title, message, error));
            AuthenticationStateProvider authStateProvider = context.Services.GetRequiredService<AuthenticationStateProvider>();
            Task<AuthenticationState> authState = authStateProvider.GetAuthenticationStateAsync();
            return context.Render<OwnerMapping>(parameters => parameters
                .Add(component => component.Display, display)
                .Add(component => component.DisplayChanged, displayChanged ?? (_ => { }))
                .AddCascadingValue(displayMessage)
                .AddCascadingValue(authState));
        }

        private static BunitContext CreateContext(string role, ApiConnection apiConnection, IEventMediator eventMediator,
            out SimulatedUserConfig userConfig, GlobalConfig? globalConfig = null)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new MonitoringTestAuthStateProvider(role));
            context.Services.AddSingleton(apiConnection);
            context.Services.AddSingleton(globalConfig ?? new SimulatedGlobalConfig());
            context.Services.AddSingleton(eventMediator);
            context.Services.AddScoped<DomEventService>();
            userConfig = new SimulatedUserConfig { ModIconify = false };
            userConfig.User.Roles = [role];
            context.Services.AddSingleton<UserConfig>(userConfig);
            return context;
        }

        private static IElement FindButton(IRenderedComponent<OwnerMapping> popup, string text)
        {
            return FindButtons(popup, text).Single();
        }

        private static List<IElement> FindButtons(IRenderedComponent<OwnerMapping> popup, string text)
        {
            return [.. popup.FindAll("button").Where(button => button.TextContent.Trim() == text)];
        }

        private static T GetField<T>(object instance, string name)
        {
            FieldInfo field = instance.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingFieldException(instance.GetType().FullName, name);
            return (T)field.GetValue(instance)!;
        }

        private static void SetField<T>(object instance, string name, T value)
        {
            FieldInfo field = instance.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingFieldException(instance.GetType().FullName, name);
            field.SetValue(instance, value);
        }

        /// <summary>
        /// API connection answering the config writes and the run history read of the owner mapping popup.
        /// </summary>
        private sealed class OwnerMappingTestApiConn : SimulatedApiConnection
        {
            public List<string> Queries { get; } = [];

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                Queries.Add(query);
                if (query == ConfigQueries.getConfigItemByKey && typeof(QueryResponseType) == typeof(List<ConfigItem>))
                {
                    return Task.FromResult((QueryResponseType)(object)new List<ConfigItem>());
                }
                if (query == ConfigQueries.upsertConfigItems || query == ConfigQueries.upsertConfigItem)
                {
                    return Task.FromResult(default(QueryResponseType)!);
                }
                throw new NotImplementedException($"Unhandled query {query}");
            }
        }
    }
}
