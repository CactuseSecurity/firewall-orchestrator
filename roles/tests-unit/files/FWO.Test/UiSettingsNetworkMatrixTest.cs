using AngleSharp.Dom;
using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Services.EventMediator.Events;
using FWO.Services.EventMediator.Interfaces;
using FWO.Ui.Data;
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
    /// Tests the network matrix settings page: the reaction to file upload and matrix import events, the import
    /// result popup, saving and the error paths of loading and saving.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    internal class UiSettingsNetworkMatrixTest
    {
        private const string kReadFileEvent = nameof(FileUploadService.ReadFileToBytes);
        private const string kImportMatrixEvent = nameof(FileUploadService.ImportMatrix);
        private static readonly List<string> kUploadEvents = [kReadFileEvent, kImportMatrixEvent];

        private readonly List<(Exception? Exception, string Title, string Message, bool Error)> messages = [];

        [SetUp]
        public void SetUp()
        {
            messages.Clear();
        }

        [Test]
        public async Task Render_SelectsDesignatedMatrixAndSubscribesToUploadEvents()
        {
            CapturingEventMediator mediator = new();
            await using BunitContext context = CreateContext(new MatrixApiConn(), new SimulatedGlobalConfig { DesignatedZoneMatrixId = 2 }, mediator, out _);

            IRenderedComponent<SettingsNetworkMatrix> page = RenderPage(context);
            await page.InvokeAsync(() => page.Find("input[id^='dropdown-input-']").Focus());
            IRenderedComponent<Dropdown<ComplianceCriterion>> dropdown = page.FindComponent<Dropdown<ComplianceCriterion>>();

            Assert.Multiple(() =>
            {
                Assert.That(dropdown.Instance.SelectedElement?.Id, Is.EqualTo(2));
                Assert.That(mediator.Handlers.Keys, Is.EquivalentTo(kUploadEvents));
                // the matrices are sorted by name, and the opened menu lists the one not selected as well
                Assert.That(dropdown.Instance.Elements.Select(matrix => matrix.Name).First(), Is.EqualTo("Alpha matrix"));
                Assert.That(page.Markup, Does.Contain("Alpha matrix"));
            });
        }

        [Test]
        public async Task FileUploadEvent_ReportsFailedUploadsOnly()
        {
            CapturingEventMediator mediator = new();
            await using BunitContext context = CreateContext(new MatrixApiConn(), new SimulatedGlobalConfig(), mediator, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsNetworkMatrix> page = RenderPage(context);
            InvalidOperationException uploadException = new("upload failed");

            await page.InvokeAsync(() => mediator.Raise(kReadFileEvent, null));
            await page.InvokeAsync(() => mediator.Raise(kReadFileEvent, new FileUploadEventArgs(true, "matrix.json")));
            await page.InvokeAsync(() => mediator.Raise(kReadFileEvent, new FileUploadEventArgs(false, "matrix.json") { Error = null }));
            await page.InvokeAsync(() => mediator.Raise(kReadFileEvent, new FileUploadEventArgs(false, "matrix.json", new ErrorBaseModel { Message = "broken file", InternalException = uploadException })));
            await page.InvokeAsync(() => mediator.Raise(kReadFileEvent, new FileUploadEventArgs(false, "matrix.json", new ErrorBaseModel())));

            Assert.That(messages, Is.EqualTo(new List<(Exception?, string, string, bool)>
            {
                (uploadException, userConfig.GetText("import_matrix"), "broken file", true),
                (null, userConfig.GetText("import_matrix"), "", true)
            }));
        }

        [Test]
        public async Task MatrixImportEvent_SuccessShowsResultAndOkClosesThePopup()
        {
            CapturingEventMediator mediator = new();
            await using BunitContext context = CreateContext(new MatrixApiConn(), new SimulatedGlobalConfig(), mediator, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsNetworkMatrix> page = RenderPage(context);

            await page.InvokeAsync(() => mediator.Raise(kImportMatrixEvent, null));
            Assert.That(page.FindAll(".popup-close"), Is.Empty);

            FileUploadEventArgs args = new(true, "matrix.json") { Data = "3 zones imported" };
            await page.InvokeAsync(() => mediator.Raise(kImportMatrixEvent, args));

            Assert.That(page.Markup, Does.Contain($"{userConfig.GetText("E9401")}: 3 zones imported"));

            await page.InvokeAsync(() => page.FindAll("button").Single(button => button.TextContent.Trim() == userConfig.GetText("ok")).Click());

            Assert.That(page.FindAll(".popup-close"), Is.Empty);
        }

        [Test]
        public async Task MatrixImportEvent_FailureShowsAlertAndCloseButtonClosesThePopup()
        {
            CapturingEventMediator mediator = new();
            await using BunitContext context = CreateContext(new MatrixApiConn(), new SimulatedGlobalConfig(), mediator, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsNetworkMatrix> page = RenderPage(context);

            await page.InvokeAsync(() => mediator.Raise(kImportMatrixEvent, new FileUploadEventArgs(false, "matrix.json")));

            Assert.That(page.Find(".alert-info").TextContent.Trim(), Is.EqualTo($"{userConfig.GetText("E9402")}:"));

            await page.InvokeAsync(() => page.Find(".popup-close").Click());

            Assert.That(page.FindAll(".alert-info"), Is.Empty);
        }

        [Test]
        public async Task Save_WriteErrorIsReported()
        {
            MatrixApiConn apiConn = new() { ThrowOnUpsert = true };
            await using BunitContext context = CreateContext(apiConn, new SimulatedGlobalConfig(), new CapturingEventMediator(), out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsNetworkMatrix> page = RenderPage(context);

            await page.InvokeAsync(() => page.Find("#cbx_sort_matrix_by_id").Change(true));
            await page.InvokeAsync(() => FindSaveButton(page, userConfig).Click());

            Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                message => message.Exception is InvalidOperationException && message.Title == userConfig.GetText("change_default") && message.Error));
        }

        [Test]
        public async Task Save_WithoutDesignatedMatrixReportsSuccess()
        {
            MatrixApiConn apiConn = new();
            SimulatedGlobalConfig globalConfig = new() { DesignatedZoneMatrixId = 0 };
            await using BunitContext context = CreateContext(apiConn, globalConfig, new CapturingEventMediator(), out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsNetworkMatrix> page = RenderPage(context);

            await page.InvokeAsync(() => page.Find("#cbx_matrix_allow_nested_zones").Change(true));
            await page.InvokeAsync(() => FindSaveButton(page, userConfig).Click());

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.UpsertCalls, Is.EqualTo(1));
                Assert.That(globalConfig.MatrixAllowNestedZones, Is.True);
                Assert.That(globalConfig.DesignatedZoneMatrixId, Is.Zero);
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Message == userConfig.GetText("U5301") && !message.Error));
            });
        }

        [Test]
        public async Task Save_BeforeConfigIsLoadedIsReported()
        {
            await using BunitContext context = CreateContext(new MatrixApiConn(), new SimulatedGlobalConfig(), new CapturingEventMediator(), out _);
            IRenderedComponent<SettingsNetworkMatrix> page = RenderPage(context);
            typeof(SettingsNetworkMatrix).GetField("configData", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(page.Instance, null);
            MethodInfo save = typeof(SettingsNetworkMatrix).GetMethod("Save", BindingFlags.NonPublic | BindingFlags.Instance)!;

            await page.InvokeAsync(async () => await (Task)save.Invoke(page.Instance, null)!);

            Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                message => message.Exception is InvalidOperationException && message.Error));
        }

        [Test]
        public async Task Render_ConfigReadErrorShowsLoadingAndIsReported()
        {
            // a disposed config refuses to hand out its editable copy
            SimulatedGlobalConfig globalConfig = new();
            globalConfig.Dispose();
            CapturingEventMediator mediator = new();
            await using BunitContext context = CreateContext(new MatrixApiConn(), globalConfig, mediator, out SimulatedUserConfig userConfig);

            IRenderedComponent<SettingsNetworkMatrix> page = RenderPage(context);

            Assert.Multiple(() =>
            {
                Assert.That(page.FindComponents<Loading>(), Has.Count.EqualTo(1));
                Assert.That(mediator.Handlers, Is.Empty);
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Exception != null && message.Title == userConfig.GetText("read_config") && message.Message == userConfig.GetText("E5301")));
            });
        }

        [Test]
        public async Task Render_MissingMatrixListShowsNoMatrices()
        {
            await using BunitContext context = CreateContext(new MatrixApiConn { ReturnNullMatrices = true }, new SimulatedGlobalConfig { DesignatedZoneMatrixId = 1 }, new CapturingEventMediator(), out _);

            IRenderedComponent<SettingsNetworkMatrix> page = RenderPage(context);

            IRenderedComponent<Dropdown<ComplianceCriterion>> dropdown = page.FindComponent<Dropdown<ComplianceCriterion>>();
            Assert.Multiple(() =>
            {
                Assert.That(dropdown.Instance.Elements, Is.Empty);
                Assert.That(dropdown.Instance.SelectedElement, Is.Null);
            });
        }

        [Test]
        public async Task Dispose_UnsubscribesFromBothUploadEvents()
        {
            CapturingEventMediator mediator = new();
            await using BunitContext context = CreateContext(new MatrixApiConn(), new SimulatedGlobalConfig(), mediator, out _);
            IRenderedComponent<SettingsNetworkMatrix> page = RenderPage(context);

            page.Instance.Dispose();

            Assert.That(mediator.UnsubscribedNames, Is.EquivalentTo(kUploadEvents));
        }

        private IRenderedComponent<SettingsNetworkMatrix> RenderPage(BunitContext context)
        {
            Action<Exception?, string, string, bool> displayMessage = (exception, title, message, error) => messages.Add((exception, title, message, error));
            Task<AuthenticationState> authState = context.Services.GetRequiredService<AuthenticationStateProvider>().GetAuthenticationStateAsync();
            return context.Render<SettingsNetworkMatrix>(parameters => parameters
                .AddCascadingValue(displayMessage)
                .AddCascadingValue(authState));
        }

        private static BunitContext CreateContext(ApiConnection apiConn, GlobalConfig globalConfig, IEventMediator mediator, out SimulatedUserConfig userConfig)
        {
            BunitContext context = new();
            // the upload component has tests of its own and would need the middleware client
            context.ComponentFactories.AddStub<ImportFileUpload>();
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
            context.Services.AddSingleton(mediator);
            context.Services.AddScoped<DomEventService>();
            return context;
        }

        private static IElement FindSaveButton(IRenderedComponent<SettingsNetworkMatrix> page, SimulatedUserConfig userConfig)
        {
            return page.FindAll("button").Single(button => button.TextContent.Trim() == userConfig.GetText("save"));
        }

        /// <summary>
        /// Event mediator keeping the subscribed file upload handlers so the test can raise events with chosen
        /// arguments, including none at all.
        /// </summary>
        private sealed class CapturingEventMediator : IEventMediator
        {
            public Dictionary<string, Action<FileUploadEvent>> Handlers { get; } = [];
            public List<string> UnsubscribedNames { get; } = [];

            public void Subscribe<TEvent>(string name, Action<TEvent> handler) where TEvent : class, IEvent
            {
                if (handler is Action<FileUploadEvent> uploadHandler)
                {
                    Handlers[name] = uploadHandler;
                }
            }

            public void Publish<TEvent>(string name, TEvent @event) where TEvent : class, IEvent
            {
            }

            public bool Unsubscribe<TEvent>(string name) where TEvent : class, IEvent
            {
                UnsubscribedNames.Add(name);
                return Handlers.Remove(name);
            }

            public void Raise(string name, FileUploadEventArgs? args)
            {
                Handlers[name](new FileUploadEvent { EventArgs = args });
            }
        }

        /// <summary>
        /// API connection answering the matrix list and the config write of the network matrix settings page.
        /// </summary>
        private sealed class MatrixApiConn : SimulatedApiConnection
        {
            public int UpsertCalls { get; private set; }
            public bool ThrowOnUpsert { get; init; }
            public bool ReturnNullMatrices { get; init; }

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == ComplianceQueries.getMatrices)
                {
                    List<ComplianceCriterion>? matrices = ReturnNullMatrices ? null :
                    [
                        new ComplianceCriterion { Id = 2, Name = "Beta matrix" },
                        new ComplianceCriterion { Id = 1, Name = "Alpha matrix" }
                    ];
                    return Task.FromResult((QueryResponseType)(object)matrices!);
                }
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
