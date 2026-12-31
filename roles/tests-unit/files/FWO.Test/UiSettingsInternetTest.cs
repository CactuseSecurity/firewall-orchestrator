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
    /// Tests loading and saving the internet zone settings page, including its error paths.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    internal class UiSettingsInternetTest
    {
        private readonly List<(Exception? Exception, string Title, string Message, bool Error)> messages = [];

        [SetUp]
        public void SetUp()
        {
            messages.Clear();
        }

        [Test]
        public async Task Save_WritesEditedSettingsAndReportsSuccess()
        {
            InternetApiConn apiConn = new();
            SimulatedGlobalConfig globalConfig = new() { AutoCalculateInternetZone = true, TreatDynamicAndDomainObjectsAsInternet = false };
            await using BunitContext context = CreateContext(apiConn, globalConfig, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsInternet> page = RenderPage(context);

            await page.InvokeAsync(() => page.Find("#lbl_treat_dynamic_and_domain_objects_as_internet").Change(true));
            await page.InvokeAsync(() => FindSaveButton(page, userConfig).Click());

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.UpsertCalls, Is.EqualTo(1));
                Assert.That(globalConfig.TreatDynamicAndDomainObjectsAsInternet, Is.True);
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Message == userConfig.GetText("U5301") && !message.Error));
            });
        }

        [Test]
        public async Task Save_WriteErrorIsReported()
        {
            InternetApiConn apiConn = new() { ThrowOnUpsert = true };
            await using BunitContext context = CreateContext(apiConn, new SimulatedGlobalConfig { AutoCalculateInternetZone = false }, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsInternet> page = RenderPage(context);

            await page.InvokeAsync(() => page.Find("#lbl_auto_calc_internet_zone").Change(true));
            await page.InvokeAsync(() => FindSaveButton(page, userConfig).Click());

            Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                message => message.Exception is InvalidOperationException && message.Title == userConfig.GetText("change_default") && message.Error));
        }

        [Test]
        public async Task Save_BeforeConfigIsLoadedIsReported()
        {
            await using BunitContext context = CreateContext(new InternetApiConn(), new SimulatedGlobalConfig(), out _);
            IRenderedComponent<SettingsInternet> page = RenderPage(context);
            typeof(SettingsInternet).GetField("configData", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(page.Instance, null);
            MethodInfo save = typeof(SettingsInternet).GetMethod("Save", BindingFlags.NonPublic | BindingFlags.Instance)!;

            await page.InvokeAsync(async () => await (Task)save.Invoke(page.Instance, null)!);

            Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                message => message.Exception is ArgumentException && message.Error));
        }

        [Test]
        public async Task Render_ConfigReadErrorShowsLoadingAndIsReported()
        {
            // a disposed config refuses to hand out its editable copy
            SimulatedGlobalConfig globalConfig = new();
            globalConfig.Dispose();
            await using BunitContext context = CreateContext(new InternetApiConn(), globalConfig, out SimulatedUserConfig userConfig);

            IRenderedComponent<SettingsInternet> page = RenderPage(context);

            Assert.Multiple(() =>
            {
                Assert.That(page.FindComponents<Loading>(), Has.Count.EqualTo(1));
                Assert.That(page.FindAll("#lbl_auto_calc_internet_zone"), Is.Empty);
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Exception != null && message.Title == userConfig.GetText("read_config") && message.Message == userConfig.GetText("E5301")));
            });
        }

        private IRenderedComponent<SettingsInternet> RenderPage(BunitContext context)
        {
            Action<Exception?, string, string, bool> displayMessage = (exception, title, message, error) => messages.Add((exception, title, message, error));
            Task<AuthenticationState> authState = context.Services.GetRequiredService<AuthenticationStateProvider>().GetAuthenticationStateAsync();
            return context.Render<SettingsInternet>(parameters => parameters
                .AddCascadingValue(displayMessage)
                .AddCascadingValue(authState));
        }

        private static BunitContext CreateContext(ApiConnection apiConn, GlobalConfig globalConfig, out SimulatedUserConfig userConfig)
        {
            BunitContext context = new();
            userConfig = new SimulatedUserConfig { ModIconify = false };
            userConfig.User.Roles = [Roles.Admin];
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new MonitoringTestAuthStateProvider(Roles.Admin));
            context.Services.AddSingleton(apiConn);
            context.Services.AddSingleton(globalConfig);
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddScoped<DomEventService>();
            return context;
        }

        private static IElement FindSaveButton(IRenderedComponent<SettingsInternet> page, SimulatedUserConfig userConfig)
        {
            return page.FindAll("button").Single(button => button.TextContent.Trim() == userConfig.GetText("save"));
        }

        /// <summary>
        /// API connection answering the config write of the internet settings page.
        /// </summary>
        private sealed class InternetApiConn : SimulatedApiConnection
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
