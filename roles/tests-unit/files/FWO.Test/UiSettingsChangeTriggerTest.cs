using AngleSharp.Dom;
using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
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
    /// Tests the change trigger settings page: loading, saving the notification and sleep time settings and the
    /// read-only view of auditors.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    internal class UiSettingsChangeTriggerTest
    {
        private readonly List<(Exception? Exception, string Title, string Message, bool Error)> messages = [];

        [SetUp]
        public void SetUp()
        {
            messages.Clear();
        }

        [Test]
        public async Task Render_ShowsSettingsAndBothNotificationEditors()
        {
            SimulatedGlobalConfig globalConfig = new() { ImpChangeNotifySleepTime = 77, ImpChangeNotifyActive = true };
            await using BunitContext context = CreateContext(Roles.Admin, new ChangeTriggerApiConn(), globalConfig, out SimulatedUserConfig userConfig);

            IRenderedComponent<SettingsChangeTrigger> page = RenderPage(context);

            Assert.Multiple(() =>
            {
                Assert.That(page.Find("#impChangeNotifySleepTime").GetAttribute("value"), Is.EqualTo("77"));
                Assert.That(page.Find("#cbx_change_notify_active").HasAttribute("checked"), Is.True);
                Assert.That(page.FindComponents<Bunit.TestDoubles.Stub<EditNotifications>>(), Has.Count.EqualTo(2));
                Assert.That(FindSaveButton(page, userConfig).HasAttribute("disabled"), Is.False);
                Assert.That(page.FindComponents<Loading>(), Is.Empty);
            });
        }

        [Test]
        public async Task Render_AuditorSeesDisabledSaveButton()
        {
            await using BunitContext context = CreateContext(Roles.Auditor, new ChangeTriggerApiConn(), new SimulatedGlobalConfig(), out SimulatedUserConfig userConfig);

            IRenderedComponent<SettingsChangeTrigger> page = RenderPage(context);

            Assert.That(FindSaveButton(page, userConfig).HasAttribute("disabled"), Is.True);
        }

        [Test]
        public async Task Render_ConfigReadErrorShowsLoadingAndIsReported()
        {
            // a disposed config refuses to hand out its editable copy
            SimulatedGlobalConfig globalConfig = new();
            globalConfig.Dispose();
            await using BunitContext context = CreateContext(Roles.Admin, new ChangeTriggerApiConn(), globalConfig, out SimulatedUserConfig userConfig);

            IRenderedComponent<SettingsChangeTrigger> page = RenderPage(context);

            Assert.Multiple(() =>
            {
                Assert.That(page.FindComponents<Loading>(), Has.Count.EqualTo(1));
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Exception != null && message.Title == userConfig.GetText("read_config") && message.Message == userConfig.GetText("E5301")));
            });
        }

        [Test]
        public async Task Save_WritesEditedValuesAndCombinedStartTime()
        {
            ChangeTriggerApiConn apiConn = new();
            SimulatedGlobalConfig globalConfig = new() { ImpChangeNotifySleepTime = 60, FlowSyncSleepTime = 5 };
            await using BunitContext context = CreateContext(Roles.Admin, apiConn, globalConfig, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsChangeTrigger> page = RenderPage(context);

            await page.InvokeAsync(() => page.Find("#impChangeNotifySleepTime").Change("90"));
            await page.InvokeAsync(() => page.Find("#flowSyncSleepTime").Change("15"));
            await page.InvokeAsync(() => page.Find("#impChangeNotifyStartTime").Change("08:30:00"));
            await page.InvokeAsync(() => page.Find("input[type=date]").Change("2026-05-01"));
            await page.InvokeAsync(() => FindSaveButton(page, userConfig).Click());

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.UpsertCalls, Is.EqualTo(1));
                Assert.That(globalConfig.ImpChangeNotifySleepTime, Is.EqualTo(90));
                Assert.That(globalConfig.FlowSyncSleepTime, Is.EqualTo(15));
                Assert.That(globalConfig.ImpChangeNotifyStartAt, Is.EqualTo(new DateTime(2026, 5, 1, 8, 30, 0)));
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Message == userConfig.GetText("U5301") && !message.Error));
            });
        }

        [Test]
        public async Task Save_WriteErrorIsReported()
        {
            ChangeTriggerApiConn apiConn = new() { ThrowOnUpsert = true };
            await using BunitContext context = CreateContext(Roles.Admin, apiConn, new SimulatedGlobalConfig(), out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsChangeTrigger> page = RenderPage(context);

            await page.InvokeAsync(() => page.Find("#impChangeNotifySleepTime").Change("90"));
            await page.InvokeAsync(() => FindSaveButton(page, userConfig).Click());

            Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                message => message.Exception != null && message.Title == userConfig.GetText("change_default") && message.Error));
        }

        [Test]
        public async Task Save_BeforeConfigIsLoadedIsReported()
        {
            await using BunitContext context = CreateContext(Roles.Admin, new ChangeTriggerApiConn(), new SimulatedGlobalConfig(), out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsChangeTrigger> page = RenderPage(context);
            FieldInfo configField = typeof(SettingsChangeTrigger).GetField("configData", BindingFlags.NonPublic | BindingFlags.Instance)!;
            configField.SetValue(page.Instance, null);
            MethodInfo save = typeof(SettingsChangeTrigger).GetMethod("Save", BindingFlags.NonPublic | BindingFlags.Instance)!;

            await page.InvokeAsync(async () => await (Task)save.Invoke(page.Instance, null)!);

            Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                message => message.Exception is ArgumentException && message.Error));
        }

        private IRenderedComponent<SettingsChangeTrigger> RenderPage(BunitContext context)
        {
            Action<Exception?, string, string, bool> displayMessage = (exception, title, message, error) => messages.Add((exception, title, message, error));
            Task<AuthenticationState> authState = context.Services.GetRequiredService<AuthenticationStateProvider>().GetAuthenticationStateAsync();
            return context.Render<SettingsChangeTrigger>(parameters => parameters
                .AddCascadingValue(displayMessage)
                .AddCascadingValue(authState));
        }

        private static BunitContext CreateContext(string role, ApiConnection apiConn, GlobalConfig globalConfig, out SimulatedUserConfig userConfig)
        {
            BunitContext context = new();
            // the notification editors have tests of their own
            context.ComponentFactories.AddStub<EditNotifications>();
            userConfig = new SimulatedUserConfig { ModIconify = false };
            userConfig.User.Roles = [role];
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new MonitoringTestAuthStateProvider(role));
            context.Services.AddSingleton(apiConn);
            context.Services.AddSingleton(globalConfig);
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddScoped<DomEventService>();
            return context;
        }

        private static IElement FindSaveButton(IRenderedComponent<SettingsChangeTrigger> page, SimulatedUserConfig userConfig)
        {
            return page.FindAll("button").Single(button => button.TextContent.Trim() == userConfig.GetText("save"));
        }

        /// <summary>
        /// API connection answering the config write of the change trigger settings page.
        /// </summary>
        private sealed class ChangeTriggerApiConn : SimulatedApiConnection
        {
            public int UpsertCalls { get; private set; }
            public bool ThrowOnUpsert { get; init; }

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == ConfigQueries.upsertConfigItems)
                {
                    if (ThrowOnUpsert)
                    {
                        throw new InvalidOperationException("config write failed");
                    }
                    UpsertCalls++;
                    return Task.FromResult(default(QueryResponseType)!);
                }
                throw new NotImplementedException($"Unhandled query {query}");
            }
        }
    }
}
