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
using FWO.Ui.Services;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Reflection;
using System.Text.Json;

namespace FWO.Test
{
    /// <summary>
    /// Tests the importer settings page: the change-ID key editor, the three save paths (plain save, save with an
    /// incomplete owner mapping and save requiring a rule owner mapping rebuild) and the error paths.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    internal class UiSettingsImportTest
    {
        private const string kOwnerMappingEvent = "UpdateOwnerRuleMappings";

        private readonly List<(Exception? Exception, string Title, string Message, bool Error)> messages = [];

        [SetUp]
        public void SetUp()
        {
            messages.Clear();
        }

        [Test]
        public async Task Render_ShowsSettingsAndConfiguredChangeIdKeys()
        {
            SimulatedGlobalConfig globalConfig = new() { ImportSleepTime = 40, CustomFieldChangeIdKey = "[\"TicketId\"]" };
            OwnerMappingEventMediator mediator = new();
            await using BunitContext context = CreateContext(Roles.Admin, new ImportApiConn(), globalConfig, mediator, out SimulatedUserConfig userConfig);

            IRenderedComponent<SettingsImport> page = RenderPage(context);
            await page.InvokeAsync(() => page.Find("input[id^='dropdown-input-']").Focus());

            Assert.Multiple(() =>
            {
                Assert.That(page.Find("#importSleepTime").GetAttribute("value"), Is.EqualTo("40"));
                Assert.That(page.Markup, Does.Contain("TicketId"));
                Assert.That(FindSaveButton(page, userConfig).HasAttribute("disabled"), Is.False);
                Assert.That(page.FindComponents<Bunit.TestDoubles.Stub<OwnerMappingSourceEditor>>(), Has.Count.EqualTo(1));
                Assert.That(mediator.Handler, Is.Not.Null);
                Assert.That(page.FindComponents<Loading>(), Is.Empty);
            });
        }

        [Test]
        public async Task Render_AuditorSeesDisabledSaveButton()
        {
            await using BunitContext context = CreateContext(Roles.Auditor, new ImportApiConn(), new SimulatedGlobalConfig(), new OwnerMappingEventMediator(), out SimulatedUserConfig userConfig);

            IRenderedComponent<SettingsImport> page = RenderPage(context);

            Assert.That(FindSaveButton(page, userConfig).HasAttribute("disabled"), Is.True);
        }

        [Test]
        public async Task Render_ConfigReadErrorShowsLoadingAndIsReported()
        {
            // a disposed config refuses to hand out its editable copy
            SimulatedGlobalConfig globalConfig = new();
            globalConfig.Dispose();
            await using BunitContext context = CreateContext(Roles.Admin, new ImportApiConn(), globalConfig, new OwnerMappingEventMediator(), out SimulatedUserConfig userConfig);

            IRenderedComponent<SettingsImport> page = RenderPage(context);

            Assert.Multiple(() =>
            {
                Assert.That(page.FindComponents<Loading>(), Has.Count.EqualTo(1));
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Exception != null && message.Title == userConfig.GetText("read_config") && message.Message == userConfig.GetText("E5301")));
            });
        }

        [Test]
        public async Task Save_WritesAddedChangeIdKeyWithoutRebuild()
        {
            ImportApiConn apiConn = new();
            SimulatedGlobalConfig globalConfig = new() { CustomFieldChangeIdKey = "[\"TicketId\"]" };
            OwnerMappingEventMediator mediator = new();
            await using BunitContext context = CreateContext(Roles.Admin, apiConn, globalConfig, mediator, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsImport> page = RenderPage(context);

            await AddChangeIdKeyThroughEditor(page, " ChangeNo ");
            await page.InvokeAsync(() => FindSaveButton(page, userConfig).Click());

            Assert.Multiple(() =>
            {
                Assert.That(DeserializeKeys(globalConfig.CustomFieldChangeIdKey), Is.EqualTo(new List<string> { "TicketId", "ChangeNo" }));
                Assert.That(GetField<List<string>>(page.Instance, "ChangeIdKeysToAdd"), Is.Empty);
                Assert.That(mediator.PublishCount, Is.Zero);
                Assert.That(apiConn.Queries, Does.Not.Contain(ConfigQueries.upsertConfigItem));
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Message == userConfig.GetText("U5301") && !message.Error));
            });
        }

        [Test]
        public async Task Save_IncompleteOwnerMappingWritesOnlyTheChangeIdKeys()
        {
            ImportApiConn apiConn = new();
            SimulatedGlobalConfig globalConfig = new() { ImportSleepTime = 40, CustomFieldChangeIdKey = "" };
            await using BunitContext context = CreateContext(Roles.Admin, apiConn, globalConfig, new OwnerMappingEventMediator(), out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsImport> page = RenderPage(context);
            // a custom field source without any owner key cannot be saved
            GetField<OwnerMappingSourceHandler>(page.Instance, "ownerMappingSourceHandler").SelectSource(OwnerMappingSourceStm.CustomField);

            await page.InvokeAsync(() => page.Find("#importSleepTime").Change("99"));
            await AddChangeIdKeyThroughEditor(page, "ChangeNo");
            await page.InvokeAsync(() => FindSaveButton(page, userConfig).Click());

            Assert.Multiple(() =>
            {
                Assert.That(DeserializeKeys(globalConfig.CustomFieldChangeIdKey), Is.EqualTo(new List<string> { "ChangeNo" }));
                Assert.That(globalConfig.ImportSleepTime, Is.EqualTo(40));
                Assert.That(GetField<List<string>>(page.Instance, "ChangeIdKeys"), Is.EqualTo(new List<string> { "ChangeNo" }));
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Title == userConfig.GetText("modelling_settings")
                        && message.Message == $"{userConfig.GetText(OwnerMappingSourceHandler.kNoOwnerKeyError)} {userConfig.GetText("E5506")}"
                        && message.Error));
            });
        }

        [Test]
        public async Task Save_SourceChangeRecordsPendingChangesAndRebuildsTheMappings()
        {
            ImportApiConn apiConn = new();
            SimulatedGlobalConfig globalConfig = new();
            OwnerMappingEventMediator mediator = new();
            await using BunitContext context = CreateContext(Roles.Admin, apiConn, globalConfig, mediator, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsImport> page = RenderPage(context);
            OwnerMappingSourceHandler handler = SelectNameFieldSource(page);

            await page.InvokeAsync(() => FindSaveButton(page, userConfig).Click());

            Assert.Multiple(() =>
            {
                Assert.That(globalConfig.OwnerSoruceMappingID, Is.EqualTo((int)OwnerMappingSourceStm.NameField));
                Assert.That(apiConn.Queries, Does.Contain(ConfigQueries.upsertConfigItem));
                Assert.That(mediator.PublishCount, Is.EqualTo(1));
                Assert.That(mediator.LastArgs!.isFullReInitialize, Is.True);
                Assert.That(mediator.LastArgs!.TriggeredByChange, Is.True);
                Assert.That(mediator.LastArgs!.Changes, Is.Not.Empty);
                Assert.That(handler.AppliedChanges, Is.Empty);
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Message == userConfig.GetText("U5301") && !message.Error));
            });
        }

        [Test]
        public async Task Save_FailedRebuildIsReportedAndKeptPending()
        {
            OwnerMappingEventMediator mediator = new() { Outcome = MediatorOutcome.Failure };
            await using BunitContext context = CreateContext(Roles.Admin, new ImportApiConn(), new SimulatedGlobalConfig(), mediator, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsImport> page = RenderPage(context);
            OwnerMappingSourceHandler handler = SelectNameFieldSource(page);

            await page.InvokeAsync(() => FindSaveButton(page, userConfig).Click());

            Assert.Multiple(() =>
            {
                Assert.That(handler.AppliedChanges, Is.Not.Empty);
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Title == userConfig.GetText("owner_mapping") && message.Message == userConfig.GetText("E5502") && message.Error));
                Assert.That(messages, Has.None.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Message == userConfig.GetText("U5301")));
            });
        }

        [Test]
        public async Task Save_WriteErrorIsReported()
        {
            ImportApiConn apiConn = new() { ThrowOnUpsert = true };
            await using BunitContext context = CreateContext(Roles.Admin, apiConn, new SimulatedGlobalConfig { ImportSleepTime = 40 }, new OwnerMappingEventMediator(), out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsImport> page = RenderPage(context);

            await page.InvokeAsync(() => page.Find("#importSleepTime").Change("99"));
            await page.InvokeAsync(() => FindSaveButton(page, userConfig).Click());

            Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                message => message.Exception is InvalidOperationException && message.Title == userConfig.GetText("change_default") && message.Error));
        }

        [Test]
        public async Task Save_BeforeConfigIsLoadedIsReported()
        {
            await using BunitContext context = CreateContext(Roles.Admin, new ImportApiConn(), new SimulatedGlobalConfig(), new OwnerMappingEventMediator(), out _);
            IRenderedComponent<SettingsImport> page = RenderPage(context);
            SetField<ConfigData?>(page.Instance, "configData", null);

            await page.InvokeAsync(async () => await (Task)GetMethod("Save", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(page.Instance, null)!);

            Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                message => message.Exception is ArgumentException && message.Error));
        }

        [Test]
        public async Task SubscribedHandler_RunsTheRuleOwnerMappingUpdate()
        {
            OwnerMappingEventMediator mediator = new();
            await using BunitContext context = CreateContext(Roles.Admin, new ImportApiConn(), new SimulatedGlobalConfig(), mediator, out _);
            RenderPage(context);
            TaskCompletionSource<bool> completion = new();

            mediator.Handler!(new UpdateRuleOwnerMappingEvent(new UpdateRuleOwnerMappingEventArgs { Completion = completion }));

            // the real handler runs against the test API; it has to report its outcome either way
            Task finished = await Task.WhenAny(completion.Task, Task.Delay(TimeSpan.FromSeconds(10)));
            Assert.That(finished, Is.SameAs(completion.Task));
        }

        [Test]
        public async Task Dispose_UnsubscribesFromRuleOwnerMappingUpdates()
        {
            OwnerMappingEventMediator mediator = new();
            await using BunitContext context = CreateContext(Roles.Admin, new ImportApiConn(), new SimulatedGlobalConfig(), mediator, out _);
            IRenderedComponent<SettingsImport> page = RenderPage(context);

            page.Instance.Dispose();

            Assert.That(mediator.UnsubscribedNames, Is.EqualTo(new List<string> { kOwnerMappingEvent }));
        }

        [Test]
        public void DeserializeChangeIdKeys_ReadsJsonAndLegacyValues()
        {
            List<string> jsonKeys = InvokeDeserialize("[\"field-2\",\"ChangeId\"]");
            List<string> legacyKeys = InvokeDeserialize(" LegacyChangeId ");
            List<string> emptyKeys = InvokeDeserialize(" ");

            Assert.That(jsonKeys, Is.EqualTo(new List<string> { "field-2", "ChangeId" }));
            Assert.That(legacyKeys, Is.EqualTo(new List<string> { "LegacyChangeId" }));
            Assert.That(emptyKeys, Is.Empty);
        }

        [Test]
        public void DeserializeChangeIdKeys_ReturnsEmptyList_ForMalformedJson()
        {
            Assert.That(InvokeDeserialize("[\"field-2\",]"), Is.Empty);
            Assert.That(InvokeDeserialize("[1,2]"), Is.Empty);
            Assert.That(InvokeDeserialize("[]"), Is.Empty);
        }

        [Test]
        public void AddChangeIdKey_TrimsAndRejectsDuplicateKeys()
        {
            SettingsImport component = new();
            SetField(component, "ChangeIdKeys", new List<string> { "field-2" });
            SetField(component, "ChangeIdKeysToAdd", new List<string>());
            SetField(component, "ActiveChangeIdKey", " TicketId ");

            InvokeInstanceMethod(component, "AddChangeIdKey");

            Assert.That(GetField<List<string>>(component, "ChangeIdKeysToAdd"), Is.EqualTo(new List<string> { "TicketId" }));
            Assert.That(GetField<string>(component, "ActiveChangeIdKey"), Is.Empty);

            SetField(component, "ActiveChangeIdKey", "field-2");
            InvokeInstanceMethod(component, "AddChangeIdKey");

            Assert.That(GetField<List<string>>(component, "ChangeIdKeysToAdd"), Has.Count.EqualTo(1));
        }

        [Test]
        public void MergeChangeIdKeys_AppliesPendingChangesWithoutTouchingEditorState()
        {
            SettingsImport component = new();
            SetField(component, "ChangeIdKeys", new List<string> { "field-2", "obsolete" });
            SetField(component, "ChangeIdKeysToAdd", new List<string> { "ChangeId" });
            SetField(component, "ChangeIdKeysToDelete", new List<string> { "obsolete" });

            List<string> mergedKeys = InvokeMergeChangeIdKeys(component);

            Assert.That(mergedKeys, Is.EqualTo(new List<string> { "field-2", "ChangeId" }));
            // a failed save must leave the editor able to retry the same pending changes
            Assert.That(GetField<List<string>>(component, "ChangeIdKeys"), Is.EqualTo(new List<string> { "field-2", "obsolete" }));
            Assert.That(GetField<List<string>>(component, "ChangeIdKeysToAdd"), Is.EqualTo(new List<string> { "ChangeId" }));
            Assert.That(GetField<List<string>>(component, "ChangeIdKeysToDelete"), Is.EqualTo(new List<string> { "obsolete" }));
        }

        [Test]
        public void CommitChangeIdKeys_AppliesPersistedKeysAndClearsQueues()
        {
            SettingsImport component = new();
            SetField(component, "ChangeIdKeys", new List<string> { "field-2", "obsolete" });
            SetField(component, "ChangeIdKeysToAdd", new List<string> { "ChangeId" });
            SetField(component, "ChangeIdKeysToDelete", new List<string> { "obsolete" });

            InvokeCommitChangeIdKeys(component, ["field-2", "ChangeId"]);

            Assert.That(GetField<List<string>>(component, "ChangeIdKeys"), Is.EqualTo(new List<string> { "field-2", "ChangeId" }));
            Assert.That(GetField<List<string>>(component, "ChangeIdKeysToAdd"), Is.Empty);
            Assert.That(GetField<List<string>>(component, "ChangeIdKeysToDelete"), Is.Empty);
        }

        [Test]
        public void MergeChangeIdKeys_KeepsPendingKeys_WhenOwnerMappingIsInvalid()
        {
            SettingsImport component = new();
            OwnerMappingSourceHandler ownerMappingSourceHandler = GetField<OwnerMappingSourceHandler>(component, "ownerMappingSourceHandler");
            ownerMappingSourceHandler.SelectSource(null);
            SetField(component, "ChangeIdKeys", new List<string> { "field-2" });
            SetField(component, "ChangeIdKeysToAdd", new List<string> { "ChangeID" });
            SetField(component, "ChangeIdKeysToDelete", new List<string>());

            // an invalid owner mapping must not discard the pending change-ID edits, they are saved independently
            Assert.That(ownerMappingSourceHandler.Validate(), Is.Not.Null);
            Assert.That(InvokeMergeChangeIdKeys(component), Is.EqualTo(new List<string> { "field-2", "ChangeID" }));
        }

        private IRenderedComponent<SettingsImport> RenderPage(BunitContext context)
        {
            Action<Exception?, string, string, bool> displayMessage = (exception, title, message, error) => messages.Add((exception, title, message, error));
            Task<AuthenticationState> authState = context.Services.GetRequiredService<AuthenticationStateProvider>().GetAuthenticationStateAsync();
            return context.Render<SettingsImport>(parameters => parameters
                .AddCascadingValue(displayMessage)
                .AddCascadingValue(authState));
        }

        private static BunitContext CreateContext(string role, ApiConnection apiConn, GlobalConfig globalConfig, IEventMediator mediator, out SimulatedUserConfig userConfig)
        {
            BunitContext context = new();
            // the owner mapping source editor has tests of its own; the page drives it through its handler
            context.ComponentFactories.AddStub<OwnerMappingSourceEditor>();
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
            context.Services.AddSingleton(mediator);
            context.Services.AddScoped<DomEventService>();
            return context;
        }

        private static IElement FindSaveButton(IRenderedComponent<SettingsImport> page, SimulatedUserConfig userConfig)
        {
            return page.FindAll("button").Single(button => button.TextContent.Trim() == userConfig.GetText("save"));
        }

        private static async Task AddChangeIdKeyThroughEditor(IRenderedComponent<SettingsImport> page, string key)
        {
            await page.InvokeAsync(() => page.Find("div.input-group.mt-1 > input").Change(key));
            await page.InvokeAsync(() => page.Find("div.input-group.mt-1 > button").Click());
        }

        private static OwnerMappingSourceHandler SelectNameFieldSource(IRenderedComponent<SettingsImport> page)
        {
            OwnerMappingSourceHandler handler = GetField<OwnerMappingSourceHandler>(page.Instance, "ownerMappingSourceHandler");
            handler.SelectSource(OwnerMappingSourceStm.NameField);
            handler.ModelledMarker = "_modelled_";
            return handler;
        }

        private static List<string> DeserializeKeys(string serializedKeys)
        {
            return JsonSerializer.Deserialize<List<string>>(serializedKeys) ?? [];
        }

        private static List<string> InvokeDeserialize(string value)
        {
            MethodInfo method = GetMethod("DeserializeChangeIdKeys", BindingFlags.NonPublic | BindingFlags.Static);
            object?[] arguments = new object?[1];
            arguments[0] = value;
            return (List<string>)(method.Invoke(null, arguments)
                ?? throw new InvalidOperationException("DeserializeChangeIdKeys returned null."));
        }

        private static void InvokeInstanceMethod(SettingsImport component, string methodName)
        {
            GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance).Invoke(component, null);
        }

        private static List<string> InvokeMergeChangeIdKeys(SettingsImport component)
        {
            MethodInfo method = GetMethod("MergeChangeIdKeys", BindingFlags.NonPublic | BindingFlags.Instance);
            return (List<string>)(method.Invoke(component, null)
                ?? throw new InvalidOperationException("MergeChangeIdKeys returned null."));
        }

        private static void InvokeCommitChangeIdKeys(SettingsImport component, List<string> persistedKeys)
        {
            MethodInfo method = GetMethod("CommitChangeIdKeys", BindingFlags.NonPublic | BindingFlags.Instance);
            object?[] arguments = new object?[1];
            arguments[0] = persistedKeys;
            method.Invoke(component, arguments);
        }

        private static MethodInfo GetMethod(string methodName, BindingFlags bindingFlags)
        {
            return typeof(SettingsImport).GetMethod(methodName, bindingFlags)
                ?? throw new MissingMethodException(typeof(SettingsImport).FullName, methodName);
        }

        private static void SetField<T>(SettingsImport component, string fieldName, T value)
        {
            GetFieldInfo(fieldName).SetValue(component, value);
        }

        private static T GetField<T>(SettingsImport component, string fieldName)
        {
            return (T)(GetFieldInfo(fieldName).GetValue(component)
                ?? throw new InvalidOperationException($"Field {fieldName} returned null."));
        }

        private static FieldInfo GetFieldInfo(string fieldName)
        {
            return typeof(SettingsImport).GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingFieldException(typeof(SettingsImport).FullName, fieldName);
        }

        /// <summary>
        /// API connection answering the config writes of the importer settings page and the pending change note
        /// of the rule owner mapping run history, and recording the queries.
        /// </summary>
        private sealed class ImportApiConn : SimulatedApiConnection
        {
            public List<string> Queries { get; } = [];
            public bool ThrowOnUpsert { get; init; }

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                Queries.Add(query);
                if (query == ConfigQueries.upsertConfigItems)
                {
                    if (ThrowOnUpsert)
                    {
                        throw new InvalidOperationException("config write failed");
                    }
                    return Task.FromResult(default(QueryResponseType)!);
                }
                if (query == ConfigQueries.getConfigItemByKey && typeof(QueryResponseType) == typeof(List<ConfigItem>))
                {
                    return Task.FromResult((QueryResponseType)(object)new List<ConfigItem>());
                }
                if (query == ConfigQueries.upsertConfigItem)
                {
                    return Task.FromResult(default(QueryResponseType)!);
                }
                throw new NotImplementedException($"Unhandled query {query}");
            }
        }
    }
}
