using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Config.Api.Data;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Data.Report;
using FWO.Middleware.Client;
using FWO.Test.Mocks;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Bunit;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using RestSharp;
using System.Net;
using System.Reflection;
using System.Text.Json;

namespace FWO.Test
{
    [TestFixture]
    internal class UiSettingsReportGeneralTest
    {
        private const string kReporterRoleResponse = "[{\"role\":\"cn=reporter,ou=roles,dc=example\",\"attributes\":[]}]";
        private const string kLegacySchedulerConfig = "[{\"report_schedule_id\":7,\"to_archive\":true,\"to_email\":false}]";

        [Test]
        public void BuildReportTypeVisibilityByRole_InitializesAllTypesAndKeepsSavedOptions()
        {
            Dictionary<ReportType, ReportTypeVisibilityOption> savedOptions = new()
            {
                [ReportType.Connections] = ReportTypeVisibilityOption.NotVisible
            };
            Dictionary<string, Dictionary<ReportType, ReportTypeVisibilityOption>> saved = new()
            {
                [Roles.Admin] = savedOptions
            };

            List<string> roles = [Roles.Admin, Roles.Auditor];
            Dictionary<string, Dictionary<ReportType, ReportTypeVisibilityOption>> result = InvokeBuild(roles, saved);
            List<string> expectedRoles = [Roles.Admin, Roles.Auditor];

            Assert.Multiple(() =>
            {
                Assert.That(result.Keys, Is.EquivalentTo(expectedRoles));
                Assert.That(result[Roles.Admin][ReportType.Connections], Is.EqualTo(ReportTypeVisibilityOption.NotVisible));
                Assert.That(result[Roles.Admin].Keys, Is.EquivalentTo(ReportTypeGroups.AllReportTypes()));
                Assert.That(result[Roles.Auditor].Values, Has.All.EqualTo(ReportTypeVisibilityOption.Inherited));
            });
        }

        [Test]
        public async Task OnInitializedAsync_WithNoLdapRolesFinishesLoadingAndReportsWarning()
        {
            SettingsReportGeneral component = CreateComponent(new SingleResponseHandler(HttpStatusCode.OK, "[]"), out RecordingMessageSink sink);

            await InvokeAsync(component, "OnInitializedAsync");

            Assert.Multiple(() =>
            {
                Assert.That(GetField<bool>(component, "rolesLoaded"), Is.True);
                Assert.That(GetField<List<string>>(component, "availableRoles"), Is.Empty);
                Assert.That(sink.Messages, Has.Count.EqualTo(1));
                Assert.That(sink.Messages[0].IsError, Is.True);
                Assert.That(sink.Messages[0].Message, Is.EqualTo("No roles found"));
            });
        }

        [Test]
        public async Task OnInitializedAsync_WithLdapRolesBuildsInheritedVisibilityOptions()
        {
            const string response = "[{\"role\":\"cn=reporter,ou=roles,dc=example\",\"attributes\":[]}]";
            SettingsReportGeneral component = CreateComponent(new SingleResponseHandler(HttpStatusCode.OK, response), out RecordingMessageSink sink);

            await InvokeAsync(component, "OnInitializedAsync");

            Dictionary<string, Dictionary<ReportType, ReportTypeVisibilityOption>> visibility =
                GetField<Dictionary<string, Dictionary<ReportType, ReportTypeVisibilityOption>>>(component, "reportTypeVisibilityByRole");

            Assert.Multiple(() =>
            {
                Assert.That(sink.Messages, Is.Empty);
                Assert.That(GetField<List<string>>(component, "availableRoles"), Is.EqualTo(new List<string> { "reporter" }));
                Assert.That(visibility["reporter"][ReportType.Rules], Is.EqualTo(ReportTypeVisibilityOption.Inherited));
            });
        }

        [Test]
        public async Task OnInitializedAsync_WhenConfigIsInvalidReportsReadErrorAndFinishesLoading()
        {
            SimulatedGlobalConfig globalConfig = new() { AvailableReportTypes = "not-json" };
            SettingsReportGeneral component = new();
            RecordingMessageSink sink = new();
            SetMember(component, "globalConfig", globalConfig);
            SetMember(component, "userConfig", new SimulatedUserConfig());
            SetMember(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)sink.Handler);

            await InvokeAsync(component, "OnInitializedAsync");

            Assert.Multiple(() =>
            {
                Assert.That(GetField<bool>(component, "rolesLoaded"), Is.True);
                Assert.That(sink.Messages, Has.Count.EqualTo(1));
                Assert.That(sink.Messages[0].Title, Is.EqualTo("Read Config"));
                Assert.That(sink.Messages[0].IsError, Is.False);
            });
        }

        [Test]
        public async Task Render_WithNoRolesShowsWarningAndCoreSettings()
        {
            SimulatedGlobalConfig globalConfig = new();
            await using BunitContext context = CreateRenderContext(new SingleResponseHandler(HttpStatusCode.OK, "[]"), globalConfig);

            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderReport(context);

            wrapper.WaitForAssertion(() =>
            {
                Assert.Multiple(() =>
                {
                    Assert.That(wrapper.Find("h3").TextContent, Is.EqualTo("report_settings"));
                    Assert.That(wrapper.Markup, Does.Contain("No roles found"));
                    Assert.That(wrapper.Find("#cbx_auto_fill_right_sidebar"), Is.Not.Null);
                    Assert.That(wrapper.FindComponent<RulesViewSelect>(), Is.Not.Null);
                    Assert.That(wrapper.Find("label[for='dropdown-input-defaultRulesView']"), Is.Not.Null);
                    Assert.That(wrapper.Find("#dropdown-input-defaultRulesView"), Is.Not.Null);
                    Assert.That(wrapper.Find("button.btn-primary"), Is.Not.Null);
                });
            });
        }

        [Test]
        public async Task Render_WithRolesShowsRoleVisibilityControls()
        {
            const string response = "[{\"role\":\"cn=reporter,ou=roles,dc=example\",\"attributes\":[]}]";
            await using BunitContext context = CreateRenderContext(new SingleResponseHandler(HttpStatusCode.OK, response), new SimulatedGlobalConfig());

            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderReport(context);
            IRenderedComponent<SettingsReportGeneral> component = wrapper.FindComponent<SettingsReportGeneral>();
            wrapper.WaitForAssertion(() => Assert.That(component.FindComponents<Dropdown<string>>(), Has.Count.EqualTo(1)));

            SetMember(component.Instance, "selectedRole", "reporter");
            component.Render();

            Assert.That(component.FindAll("input[type='radio']"), Is.Not.Empty);
        }

        [Test]
        public async Task Save_PersistsAvailableReportsAndMergesRoleVisibility()
        {
            RecordingSettingsApiConn apiConnection = new();
            SimulatedGlobalConfig globalConfig = new();
            SettingsReportGeneral component = new();
            ConfigData configData = new()
            {
                AvailableReportTypes = JsonSerializer.Serialize(new List<ReportType> { ReportType.Rules }),
                ReportTypeVisibilityByRole = "{}"
            };
            SetMember(component, "apiConnection", apiConnection);
            SetMember(component, "globalConfig", globalConfig);
            SetMember(component, "userConfig", new SimulatedUserConfig());
            SetMember(component, "configData", configData);
            SetMember(component, "reportTypesActiveDict", new Dictionary<ReportType, bool>
            {
                [ReportType.Rules] = true,
                [ReportType.Connections] = false
            });
            SetMember(component, "reportTypeVisibilityByRole", new Dictionary<string, Dictionary<ReportType, ReportTypeVisibilityOption>>
            {
                [Roles.Admin] = new() { [ReportType.Rules] = ReportTypeVisibilityOption.Visible }
            });
            SetMember(component, "savedReportTypeVisibilityByRole", new Dictionary<string, Dictionary<ReportType, ReportTypeVisibilityOption>>
            {
                [Roles.Auditor] = new() { [ReportType.Connections] = ReportTypeVisibilityOption.NotVisible }
            });

            await InvokeAsync(component, "Save");

            ConfigItem reports = apiConnection.LastUpsertConfigItems.Single(item => item.Key == "availableReportTypes");
            ConfigItem visibility = apiConnection.LastUpsertConfigItems.Single(item => item.Key == "reportTypeVisibilityByRole");
            Dictionary<string, Dictionary<int, ReportTypeVisibilityOption>> serializedVisibility =
                JsonSerializer.Deserialize<Dictionary<string, Dictionary<int, ReportTypeVisibilityOption>>>(visibility.Value!)!;

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.UpsertConfigCallCount, Is.EqualTo(1));
                Assert.That(JsonSerializer.Deserialize<List<ReportType>>(reports.Value!)!, Is.EqualTo(new List<ReportType> { ReportType.Rules }));
                Assert.That(serializedVisibility[Roles.Admin][(int)ReportType.Rules], Is.EqualTo(ReportTypeVisibilityOption.Visible));
                Assert.That(serializedVisibility[Roles.Auditor][(int)ReportType.Connections], Is.EqualTo(ReportTypeVisibilityOption.NotVisible));
            });
        }

        [Test]
        public async Task Save_ReportsErrorWhenConfigurationWasNotLoaded()
        {
            SettingsReportGeneral component = new();
            RecordingMessageSink sink = new();
            SetMember(component, "userConfig", new SimulatedUserConfig());
            SetMember(component, "globalConfig", new SimulatedGlobalConfig());
            SetMember(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)sink.Handler);

            await InvokeAsync(component, "Save");

            Assert.That(sink.Messages, Has.Count.EqualTo(1));
            Assert.That(sink.Messages[0].IsError, Is.True);
        }

        [Test]
        public void GetMigrateSchedulerConfigMessage_UsesCountWhenLegacyConfigExists()
        {
            SettingsReportGeneral component = new();
            SetMember(component, "userConfig", new SimulatedUserConfig());
            SetMember(component, "configData", new ConfigData { ReportSchedulerConfig = "{}" });

            string message = (string)Invoke(component, "GetMigrateSchedulerConfigMessage")!;

            Assert.That(message, Does.StartWith("0 "));
        }

        [Test]
        public void GetMigrateSchedulerConfigMessage_UsesDefaultPromptWithoutLegacyConfig()
        {
            SettingsReportGeneral component = new();
            SetMember(component, "userConfig", new SimulatedUserConfig());

            string message = (string)Invoke(component, "GetMigrateSchedulerConfigMessage")!;

            Assert.That(message, Is.EqualTo("confirm_migrate_scheduler_config"));
        }

        [Test]
        public async Task MigrateSchedulerConfig_SkipsMissingSchedulesAndClearsLegacyConfig()
        {
            MigrationApiConnection apiConnection = new();
            SimulatedGlobalConfig globalConfig = new() { ReportSchedulerConfig = "legacy" };
            SettingsReportGeneral component = CreateMigrationComponent(apiConnection, globalConfig, out RecordingMessageSink sink);
            SetLegacyConfigs(component, CreateLegacyConfig(99));

            await InvokeAsync(component, "MigrateSchedulerConfig");

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.GetSchedulesCalls, Is.EqualTo(1));
                Assert.That(apiConnection.EditScheduleCalls, Is.Zero);
                Assert.That(globalConfig.ReportSchedulerConfig, Is.Empty);
                Assert.That(GetField<bool>(component, "ShowMigrateSchedulerConfigDialog"), Is.False);
                Assert.That(sink.Messages.Single().IsError, Is.False);
            });
        }

        [Test]
        public async Task MigrateSchedulerConfig_UpdatesMatchingSchedule()
        {
            ReportSchedule schedule = new()
            {
                Id = 7,
                Name = "Weekly report",
                ScheduleOwningUser = new UiUser { DbId = 11 },
                Template = new ReportTemplate { Id = 12 },
                Notifications = [new FwoNotification()]
            };
            MigrationApiConnection apiConnection = new() { Schedules = [schedule] };
            SimulatedGlobalConfig globalConfig = new() { ReportSchedulerConfig = "legacy" };
            SettingsReportGeneral component = CreateMigrationComponent(apiConnection, globalConfig, out RecordingMessageSink sink);
            SetLegacyConfigs(component, CreateLegacyConfig(7, toArchive: true));

            await InvokeAsync(component, "MigrateSchedulerConfig");

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.EditScheduleCalls, Is.EqualTo(1));
                Assert.That(schedule.Archive, Is.True);
                Assert.That(sink.Messages.Single().IsError, Is.False);
            });
        }

        [Test]
        public async Task MigrateButton_MigratesLegacySchedulesAfterConfirmation()
        {
            List<string> messages = [];
            ReportSchedule schedule = new()
            {
                Id = 7,
                Name = "Weekly report",
                ScheduleOwningUser = new UiUser { DbId = 11 },
                Template = new ReportTemplate { Id = 12 },
                OutputFormat = [new FileFormat { Name = "pdf" }, new FileFormat { Name = "csv" }]
            };
            MigrationApiConnection apiConnection = new() { Schedules = [schedule] };
            SimulatedGlobalConfig globalConfig = new() { ReportSchedulerConfig = kLegacySchedulerConfig };
            await using BunitContext context = CreateRenderContext(new SingleResponseHandler(HttpStatusCode.OK, kReporterRoleResponse), globalConfig, apiConnection, Roles.Admin);
            UserConfig userConfig = context.Services.GetRequiredService<UserConfig>();
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderReport(context, messages);
            wrapper.WaitForAssertion(() => Assert.That(wrapper.FindAll(".mt-2 button.btn-danger"), Has.Count.EqualTo(1)));

            await wrapper.InvokeAsync(() => wrapper.Find(".mt-2 button.btn-danger").Click());
            string confirmationText = wrapper.Find(".modal-body").TextContent;
            await wrapper.InvokeAsync(() => wrapper.Find(".custom-modal-footer .btn-danger").ClickAsync(new MouseEventArgs()));

            Assert.Multiple(() =>
            {
                Assert.That(confirmationText, Does.Contain($"1 {userConfig.GetText("confirm_migrate_scheduler_config")}"));
                Assert.That(apiConnection.EditScheduleCalls, Is.EqualTo(1));
                Assert.That(GetVariable<List<string>>(apiConnection.LastEditVariables, "report_schedule_format_names"), Is.EqualTo(new List<string> { "pdf", "csv" }));
                Assert.That(GetVariable<System.Collections.IList>(apiConnection.LastEditVariables, "report_schedule_format_rel"), Has.Count.EqualTo(2));
                Assert.That(schedule.Archive, Is.True);
                Assert.That(schedule.Notifications, Is.Empty);
                Assert.That(globalConfig.ReportSchedulerConfig, Is.Empty);
                Assert.That(messages, Is.EqualTo(new List<string> { $"{userConfig.GetText("migrate_scheduler_config")}|1 {userConfig.GetText("scheduler_config_migrated")}|False" }));
                Assert.That(wrapper.FindAll(".mt-2 button.btn-danger"), Is.Empty);
                Assert.That(wrapper.FindAll(".modal-body"), Is.Empty);
            });
        }

        [Test]
        public async Task VisibilityRadios_ChangeRoleOptionsThatSaveStores()
        {
            List<string> messages = [];
            RecordingSettingsApiConn apiConnection = new();
            await using BunitContext context = CreateRenderContext(new SingleResponseHandler(HttpStatusCode.OK, kReporterRoleResponse), new SimulatedGlobalConfig(), apiConnection, Roles.Admin);
            UserConfig userConfig = context.Services.GetRequiredService<UserConfig>();
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderReport(context, messages);
            wrapper.WaitForAssertion(() => Assert.That(wrapper.FindAll("#dropdown-input-reportTypeVisibilityRole"), Has.Count.EqualTo(1)));

            await wrapper.InvokeAsync(() => wrapper.Find("#dropdown-input-reportTypeVisibilityRole").Focus());
            await wrapper.InvokeAsync(() => wrapper.FindAll("button.dropdown-item").Single(item => item.TextContent.Trim() == "reporter").Click());
            await wrapper.InvokeAsync(() => wrapper.Find($"#rtv_{ReportType.Rules}_visible").Input("on"));
            await wrapper.InvokeAsync(() => wrapper.Find($"#rtv_{ReportType.Rules}_inherited").Input("on"));
            await wrapper.InvokeAsync(() => wrapper.Find($"#rtv_{ReportType.Connections}_notvisible").Input("on"));
            bool connectionsHiddenChecked = wrapper.Find($"#rtv_{ReportType.Connections}_notvisible").HasAttribute("checked");
            await wrapper.InvokeAsync(() => wrapper.FindAll("button.btn-primary").Single(button => button.TextContent.Trim() == userConfig.GetText("save")).Click());

            ConfigItem visibility = apiConnection.LastUpsertConfigItems.Single(item => item.Key == "reportTypeVisibilityByRole");
            Dictionary<string, Dictionary<int, ReportTypeVisibilityOption>> serializedVisibility =
                JsonSerializer.Deserialize<Dictionary<string, Dictionary<int, ReportTypeVisibilityOption>>>(visibility.Value!)!;
            Assert.Multiple(() =>
            {
                Assert.That(connectionsHiddenChecked, Is.True);
                Assert.That(serializedVisibility["reporter"][(int)ReportType.Connections], Is.EqualTo(ReportTypeVisibilityOption.NotVisible));
                Assert.That(serializedVisibility["reporter"].GetValueOrDefault((int)ReportType.Rules, ReportTypeVisibilityOption.Inherited), Is.EqualTo(ReportTypeVisibilityOption.Inherited));
                Assert.That(messages, Is.EqualTo(new List<string> { $"{userConfig.GetText("change_default")}|{userConfig.GetText("U5301")}|False" }));
            });
        }

        [Test]
        public async Task Render_ShowsLoadingForRoleVisibility_WhileRolesAreRead()
        {
            GatedRolesMiddlewareClient middlewareClient = new("[]");
            await using BunitContext context = CreateRenderContext(middlewareClient, new SimulatedGlobalConfig());
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderReport(context);

            wrapper.WaitForAssertion(() => Assert.That(wrapper.FindAll("#elementsPerFetch"), Has.Count.EqualTo(1)));
            int loadingWhileReading = wrapper.FindComponents<Loading>().Count;
            middlewareClient.Release();

            wrapper.WaitForAssertion(() =>
            {
                Assert.That(loadingWhileReading, Is.EqualTo(1));
                Assert.That(wrapper.FindComponents<Loading>(), Is.Empty);
                Assert.That(wrapper.Markup, Does.Contain("No roles found"));
            });
        }

        [Test]
        public async Task Render_ShowsLoadingAndReportsError_WhenConfigCannotBeRead()
        {
            List<string> messages = [];
            SimulatedGlobalConfig globalConfig = new();
            globalConfig.Dispose();
            await using BunitContext context = CreateRenderContext(new SingleResponseHandler(HttpStatusCode.OK, "[]"), globalConfig);
            UserConfig userConfig = context.Services.GetRequiredService<UserConfig>();

            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderReport(context, messages);

            wrapper.WaitForAssertion(() =>
            {
                Assert.That(messages, Is.EqualTo(new List<string> { $"{userConfig.GetText("read_config")}|{userConfig.GetText("E5301")}|False" }));
                Assert.That(wrapper.FindComponents<Loading>(), Has.Count.EqualTo(1));
                Assert.That(wrapper.FindAll("#elementsPerFetch"), Is.Empty);
            });
        }

        [Test]
        public async Task MigrateSchedulerConfig_ReportsError_WhenConfigWasNotLoaded()
        {
            MigrationApiConnection apiConnection = new();
            SettingsReportGeneral component = CreateMigrationComponent(apiConnection, new SimulatedGlobalConfig(), out RecordingMessageSink sink);
            SetMember(component, "configData", null);

            await InvokeAsync(component, "MigrateSchedulerConfig");

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.GetSchedulesCalls, Is.Zero);
                Assert.That(sink.Messages.Single().Exception, Is.TypeOf<ArgumentException>());
                Assert.That(sink.Messages.Single().IsError, Is.True);
            });
        }

        [Test]
        public async Task MigrateSchedulerConfig_ReportsErrorAndKeepsLegacyConfig_WhenSchedulesCannotBeRead()
        {
            MigrationApiConnection apiConnection = new() { ThrowOnSchedules = true };
            SimulatedGlobalConfig globalConfig = new() { ReportSchedulerConfig = "legacy" };
            SettingsReportGeneral component = CreateMigrationComponent(apiConnection, globalConfig, out RecordingMessageSink sink);
            SetLegacyConfigs(component, CreateLegacyConfig(7));
            SetMember(component, "ShowMigrateSchedulerConfigDialog", true);

            await InvokeAsync(component, "MigrateSchedulerConfig");

            Assert.Multiple(() =>
            {
                Assert.That(sink.Messages.Single().Title, Is.EqualTo("migrate_scheduler_config"));
                Assert.That(sink.Messages.Single().IsError, Is.True);
                Assert.That(globalConfig.ReportSchedulerConfig, Is.EqualTo("legacy"));
                Assert.That(GetField<bool>(component, "ShowMigrateSchedulerConfigDialog"), Is.True);
            });
        }

        private static T GetVariable<T>(object? variables, string name)
        {
            PropertyInfo property = variables?.GetType().GetProperty(name) ?? throw new MissingMemberException("variables", name);
            return (T)property.GetValue(variables)!;
        }

        private static SettingsReportGeneral CreateComponent(HttpMessageHandler handler, out RecordingMessageSink sink)
        {
            TestMiddlewareClient middlewareClient = new();
            middlewareClient.UseHandler(handler);
            sink = new RecordingMessageSink();
            SettingsReportGeneral component = new();
            SetMember(component, "apiConnection", new RecordingSettingsApiConn());
            SetMember(component, "globalConfig", new SimulatedGlobalConfig());
            SetMember(component, "userConfig", new SimulatedUserConfig());
            SetMember(component, "middlewareClient", middlewareClient);
            SetMember(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)sink.Handler);
            return component;
        }

        private static BunitContext CreateRenderContext(HttpMessageHandler handler, SimulatedGlobalConfig globalConfig,
            ApiConnection? apiConnection = null, string? userRole = null)
        {
            TestMiddlewareClient middlewareClient = new();
            middlewareClient.UseHandler(handler);
            return CreateRenderContext(middlewareClient, globalConfig, apiConnection, userRole);
        }

        private static BunitContext CreateRenderContext(MiddlewareClient middlewareClient, SimulatedGlobalConfig globalConfig,
            ApiConnection? apiConnection = null, string? userRole = null)
        {
            SimulatedUserConfig userConfig = new() { ModIconify = false };
            if (userRole != null)
            {
                userConfig.User.Roles = [userRole];
            }
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new AllowAllAuthStateProvider(Roles.Admin));
            context.Services.AddSingleton<ApiConnection>(apiConnection ?? new RecordingSettingsApiConn());
            context.Services.AddSingleton<GlobalConfig>(globalConfig);
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddSingleton<MiddlewareClient>(middlewareClient);
            context.Services.AddSingleton<DomEventService>();
            return context;
        }

        private static IRenderedComponent<CascadingAuthenticationState> RenderReport(BunitContext context, List<string>? messages = null)
        {
            return context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<CascadingValue<Action<Exception?, string, string, bool>>>(child => child
                    .Add(parameter => parameter.Value, (_, title, message, isError) => messages?.Add($"{title}|{message}|{isError}"))
                    .AddChildContent<SettingsReportGeneral>()));
        }

        private static SettingsReportGeneral CreateMigrationComponent(MigrationApiConnection apiConnection,
            SimulatedGlobalConfig globalConfig, out RecordingMessageSink sink)
        {
            sink = new RecordingMessageSink();
            SettingsReportGeneral component = new();
            SetMember(component, "apiConnection", apiConnection);
            SetMember(component, "globalConfig", globalConfig);
            SetMember(component, "userConfig", new SimulatedUserConfig());
            SetMember(component, "configData", new ConfigData { ReportSchedulerConfig = "legacy" });
            SetMember(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)sink.Handler);
            return component;
        }

        private static object CreateLegacyConfig(int reportScheduleId, bool toArchive = false)
        {
            Type legacyType = typeof(SettingsReportGeneral).GetNestedType("LegacyReportSchedulerConfig", BindingFlags.NonPublic)
                ?? throw new MissingMemberException(typeof(SettingsReportGeneral).FullName, "LegacyReportSchedulerConfig");
            object legacyConfig = Activator.CreateInstance(legacyType)!;
            legacyType.GetProperty("ReportScheduleId")!.SetValue(legacyConfig, reportScheduleId);
            legacyType.GetProperty("ToArchive")!.SetValue(legacyConfig, toArchive);
            return legacyConfig;
        }

        private static void SetLegacyConfigs(SettingsReportGeneral component, object legacyConfig)
        {
            Type listType = typeof(List<>).MakeGenericType(legacyConfig.GetType());
            System.Collections.IList configs = (System.Collections.IList)Activator.CreateInstance(listType)!;
            configs.Add(legacyConfig);
            SetMember(component, "legacyReportSchedulerConfigs", configs);
        }

        private static Dictionary<string, Dictionary<ReportType, ReportTypeVisibilityOption>> InvokeBuild(
            List<string> roles,
            Dictionary<string, Dictionary<ReportType, ReportTypeVisibilityOption>> saved)
        {
            MethodInfo method = typeof(SettingsReportGeneral).GetMethod("BuildReportTypeVisibilityByRole", BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new MissingMethodException(typeof(SettingsReportGeneral).FullName, "BuildReportTypeVisibilityByRole");
            object?[] arguments = [roles, saved];
            return (Dictionary<string, Dictionary<ReportType, ReportTypeVisibilityOption>>)method.Invoke(null, arguments)!;
        }

        private static async Task InvokeAsync(object component, string methodName)
        {
            MethodInfo method = component.GetType().GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(component.GetType().FullName, methodName);
            await (Task)(method.Invoke(component, null) ?? throw new InvalidOperationException($"{methodName} returned null task."));
        }

        private static object? Invoke(object component, string methodName)
        {
            MethodInfo method = component.GetType().GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(component.GetType().FullName, methodName);
            return method.Invoke(component, null);
        }

        private static void SetMember(object component, string memberName, object? value)
        {
            Type type = component.GetType();
            FieldInfo? field = type.GetField(memberName, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
            if (field != null)
            {
                field.SetValue(component, value);
                return;
            }

            PropertyInfo? property = type.GetProperty(memberName, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
            if (property != null)
            {
                property.SetValue(component, value);
                return;
            }

            throw new MissingMemberException(type.FullName, memberName);
        }

        private static T GetField<T>(object component, string fieldName)
        {
            FieldInfo field = component.GetType().GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingFieldException(component.GetType().FullName, fieldName);
            return (T)field.GetValue(component)!;
        }

        private sealed class RecordingMessageSink
        {
            public List<(Exception? Exception, string Title, string Message, bool IsError)> Messages { get; } = [];

            public void Handler(Exception? exception, string title, string message, bool isError)
            {
                Messages.Add((exception, title, message, isError));
            }
        }

        private sealed class MigrationApiConnection : SimulatedApiConnection
        {
            public List<ReportSchedule> Schedules { get; set; } = [];
            public int GetSchedulesCalls { get; private set; }
            public int EditScheduleCalls { get; private set; }
            public object? LastEditVariables { get; private set; }
            public bool ThrowOnSchedules { get; init; }

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null,
                string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == ReportQueries.getReportSchedules && typeof(QueryResponseType) == typeof(List<ReportSchedule>))
                {
                    GetSchedulesCalls++;
                    if (ThrowOnSchedules)
                    {
                        throw new InvalidOperationException("schedules not available");
                    }
                    return Task.FromResult((QueryResponseType)(object)Schedules);
                }

                if (query == ReportQueries.editReportSchedule && typeof(QueryResponseType) == typeof(object))
                {
                    EditScheduleCalls++;
                    LastEditVariables = variables;
                    return Task.FromResult((QueryResponseType)(object)new object());
                }

                if (query == ConfigQueries.upsertConfigItems)
                {
                    return Task.FromResult(default(QueryResponseType)!);
                }

                throw new NotImplementedException($"Unhandled query {query}");
            }
        }

        /// <summary>
        /// Reads the roles only after <see cref="Release"/>, so the page can be seen while it waits for them.
        /// </summary>
        private sealed class GatedRolesMiddlewareClient : TestMiddlewareClient
        {
            private readonly TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public GatedRolesMiddlewareClient(string response)
            {
                UseHandler(new SingleResponseHandler(HttpStatusCode.OK, response));
            }

            public void Release()
            {
                gate.SetResult();
            }

            public override async Task<RestResponse<List<RoleGetReturnParameters>>> GetAllRoles()
            {
                await gate.Task;
                return await base.GetAllRoles();
            }
        }
    }
}
