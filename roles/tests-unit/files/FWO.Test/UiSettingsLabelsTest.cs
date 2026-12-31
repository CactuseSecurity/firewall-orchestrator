using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Labelling;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Reflection;

namespace FWO.Test
{
    /// <summary>
    /// The settings page of all label settings: modelling with labels, the App label and the display of labels in reports.
    /// Saving checks both value formats, stores the values trimmed and moves the App labels on a changed key or format.
    /// </summary>
    [TestFixture]
    internal class UiSettingsLabelsTest
    {
        private const string kInvalidFormat = "{name}";
        private const string kSaveButton = "button.btn-primary:not([disabled])";
        private static readonly List<string> kSettingIds =
        [
            "cbx_label_based_modelling", "dropdown-input-labelModellingMode", "groupLabelValueFormat", "appLabelKey", "appLabelValueFormat", "dropdown-input-ruleLabelDisplay",
            "cbx_showRuleLevelLabels"
        ];
        private static readonly List<string> kSections = ["modelling", "app_labels", "reporting"];
        private static readonly List<string> kFormerAppKey = ["App"];
        private static readonly List<string> kNewAppKey = ["Application"];

        [Test]
        public async Task Render_ShowsAllLabelSettingsInSections()
        {
            await using BunitContext context = CreateContext(new LabelSettingsApiConnection(), out _);

            IRenderedComponent<CascadingAuthenticationState> page = Render(context, []);

            page.WaitForAssertion(() => Assert.Multiple(() =>
            {
                Assert.That(kSettingIds.Where(id => page.FindAll($"#{id}").Count == 0), Is.Empty);
                Assert.That(page.FindAll("h4").Select(heading => heading.TextContent.Trim()), Is.EqualTo(kSections.Select(new SimulatedUserConfig().GetText)));
                Assert.That(page.Find("#appLabelKey").GetAttribute("value"), Is.EqualTo("App"));
            }));
        }

        [Test]
        public async Task Save_InvalidFormatReportsAnErrorAndWritesNothing()
        {
            LabelSettingsApiConnection api = new();
            await using BunitContext context = CreateContext(api, out _);
            List<(string Title, string Message, bool IsError)> messages = [];
            IRenderedComponent<CascadingAuthenticationState> page = Render(context, messages);

            page.WaitForElement("#appLabelValueFormat").Change(kInvalidFormat);
            page.WaitForElement(kSaveButton).Click();

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Message, Is.EqualTo("E5603"));
                Assert.That(messages[0].IsError, Is.True);
                Assert.That(api.ConfigWrites, Is.Zero);
                Assert.That(api.Labels.Calls, Is.Empty);
            });
        }

        [Test]
        public async Task Save_ChangedAppKeyIsStoredTrimmedAndMovesTheAppLabels()
        {
            LabelSettingsApiConnection api = new();
            api.Labels.Owners.Add(new OwnerAppServerAppLabels { AppIdExternal = "APP-1", AppServers = [new() { Id = 1 }] });
            api.Labels.OwnersWithNetworks.Add(new FwoOwner { Id = 5, Name = "Owner", Active = true, OwnerNetworks = [new()] });
            await using BunitContext context = CreateContext(api, out SimulatedGlobalConfig globalConfig);
            List<(string Title, string Message, bool IsError)> messages = [];
            IRenderedComponent<CascadingAuthenticationState> page = Render(context, messages);

            page.WaitForElement("#appLabelKey").Change(" Application ");
            page.WaitForElement(kSaveButton).Click();

            page.WaitForAssertion(() => Assert.Multiple(() =>
            {
                Assert.That(api.ConfigWrites, Is.EqualTo(1));
                Assert.That(globalConfig.AppLabelKey, Is.EqualTo("Application"));
                Assert.That(api.Labels.ClosedKeys, Is.EqualTo(kFormerAppKey));
                Assert.That(api.Labels.UpsertedKeys, Is.EqualTo(kNewAppKey));
                Assert.That(api.Labels.AddedServerLabels, Has.Count.EqualTo(1), "the app server of the active owner");
                Assert.That(messages.Single().Message, Is.EqualTo(new SimulatedUserConfig().GetText("U5301")));
                Assert.That(messages.Single().IsError, Is.False);
            }));
        }

        [Test]
        public async Task Save_UnchangedAppLabelSettingsLeaveTheLabelsAlone()
        {
            LabelSettingsApiConnection api = new();
            await using BunitContext context = CreateContext(api, out SimulatedGlobalConfig globalConfig);
            List<(string Title, string Message, bool IsError)> messages = [];
            IRenderedComponent<CascadingAuthenticationState> page = Render(context, messages);

            page.WaitForElement("#cbx_label_based_modelling").Change(true);
            page.WaitForElement(kSaveButton).Click();

            page.WaitForAssertion(() => Assert.Multiple(() =>
            {
                Assert.That(api.ConfigWrites, Is.EqualTo(1));
                Assert.That(globalConfig.LabelBasedModelling, Is.True);
                Assert.That(api.Labels.Calls, Is.Empty);
                Assert.That(messages.Single().IsError, Is.False);
            }));
        }

        [Test]
        public async Task Save_FailureIsReported()
        {
            LabelSettingsApiConnection api = new() { FailConfigWrite = true };
            await using BunitContext context = CreateContext(api, out _);
            List<(string Title, string Message, bool IsError)> messages = [];
            IRenderedComponent<CascadingAuthenticationState> page = Render(context, messages);

            page.WaitForElement("#cbx_showRuleLevelLabels").Change(false);
            page.WaitForElement(kSaveButton).Click();

            page.WaitForAssertion(() => Assert.Multiple(() =>
            {
                Assert.That(messages.Single().Title, Is.EqualTo("labels"));
                Assert.That(messages.Single().IsError, Is.True);
                Assert.That(api.Labels.Calls, Is.Empty);
            }));
        }

        [Test]
        public async Task Render_AuditorSeesOptionsButCannotSave()
        {
            await using BunitContext context = CreateContext(new LabelSettingsApiConnection(), out _, Roles.Auditor);
            IRenderedComponent<CascadingAuthenticationState> page = Render(context, []);

            page.WaitForElement("#dropdown-input-labelModellingMode").Focus();
            page.WaitForElement("#dropdown-input-ruleLabelDisplay").Focus();

            Assert.That(page.FindAll("button.btn-primary[disabled]"), Has.Count.EqualTo(1));
            Assert.That(page.FindAll("#dropdown-menu-labelModellingMode button"), Is.Not.Empty);
            Assert.That(page.FindAll("#dropdown-menu-ruleLabelDisplay button"), Is.Not.Empty);
        }

        [Test]
        public async Task LoadFailure_ShowsLoadingAndRejectsSave()
        {
            await using BunitContext context = CreateContext(new LabelSettingsApiConnection(), out SimulatedGlobalConfig globalConfig);
            globalConfig.Dispose();
            List<(string Title, string Message, bool IsError)> messages = [];
            IRenderedComponent<CascadingAuthenticationState> page = Render(context, messages);
            SettingsLabels component = page.FindComponent<SettingsLabels>().Instance;

            page.WaitForAssertion(() => Assert.That(messages, Has.Count.EqualTo(1)));
            Assert.That(page.FindAll(".spinner-border[role=status]"), Has.Count.EqualTo(1));

            MethodInfo? save = typeof(SettingsLabels).GetMethod("Save", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(save, Is.Not.Null);
            await page.InvokeAsync(async () => await (Task)save!.Invoke(component, null)!);
            Assert.That(messages[^1].IsError, Is.True);
            Assert.That(messages[^1].Message, Is.Empty);

            MethodInfo? logRejected = typeof(SettingsLabels).GetMethod("LogRejectedAppLabel", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(logRejected, Is.Not.Null);
            Task logging = (Task)logRejected!.Invoke(component, [1, "warning", "Rejected app label"])!;
            await logging;
            Assert.That(logging.IsCompletedSuccessfully, Is.True);
        }

        private static BunitContext CreateContext(LabelSettingsApiConnection api, out SimulatedGlobalConfig globalConfig, string role = Roles.Admin)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            globalConfig = new SimulatedGlobalConfig();
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new AllowAllAuthStateProvider(role));
            context.Services.AddSingleton<ApiConnection>(api);
            context.Services.AddSingleton<GlobalConfig>(globalConfig);
            SimulatedUserConfig userConfig = new();
            userConfig.User.Roles = [role];
            userConfig.SetExecutionMode(role);
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddSingleton<DomEventService>();
            return context;
        }

        private static IRenderedComponent<CascadingAuthenticationState> Render(BunitContext context, List<(string Title, string Message, bool IsError)> messages)
        {
            Action<Exception?, string, string, bool> callback = (_, title, message, isError) => messages.Add((title, message, isError));
            return context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<CascadingValue<Action<Exception?, string, string, bool>>>(child => child
                    .Add(value => value.Value, callback)
                    .AddChildContent<SettingsLabels>()));
        }

        /// <summary>
        /// Records the config writes and passes the label queries of the App label move to the App label test backend.
        /// </summary>
        private sealed class LabelSettingsApiConnection : SimulatedApiConnection
        {
            public AppLabelTestApiConnection Labels { get; } = new();
            public int ConfigWrites { get; private set; }
            public bool FailConfigWrite { get; init; }

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (query != ConfigQueries.upsertConfigItems)
                {
                    return Labels.SendQueryAsync<QueryResponseType>(query, variables, operationName, chunkingOptions);
                }
                if (FailConfigWrite)
                {
                    throw new InvalidOperationException("simulated config write failure");
                }
                ConfigWrites++;
                return Task.FromResult((QueryResponseType)(object)new ReturnId());
            }
        }
    }
}
