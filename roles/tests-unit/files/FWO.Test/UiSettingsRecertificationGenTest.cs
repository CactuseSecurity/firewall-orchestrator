using AngleSharp.Dom;
using Bunit;
using Bunit.TestDoubles;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Config.Api.Data;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;

namespace FWO.Test
{
    [TestFixture]
    internal class UiSettingsRecertificationGenTest
    {
        [Test]
        public async Task SettingsRecertificationGen_RendersRuleByRuleControls()
        {
            await using BunitContext context = CreateContext(new SettingsRecertificationTestApiConnection(), CreateGlobalConfig());

            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context);

            wrapper.WaitForAssertion(() =>
            {
                Assert.That(wrapper.FindAll("#cbx_rec_check_active"), Has.Count.EqualTo(1));
                Assert.That(wrapper.FindAll("#cbx_rec_refresh_startup"), Has.Count.EqualTo(1));
                Assert.That(wrapper.FindAll("#cbx_rec_refresh_daily"), Has.Count.EqualTo(1));
                Assert.That(wrapper.FindAll("#cbx_rec_auto_create_delete_ticket"), Has.Count.EqualTo(1));
                Assert.That(wrapper.FindAll("button.btn-info"), Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task SettingsRecertificationGen_SelectsAnyActiveOwnerAsDefaultOwnerOfFirewallRules()
        {
            List<string> messages = [];
            SettingsRecertificationTestApiConnection apiConnection = new() { Owners = CreateOwners() };
            await using BunitContext context = CreateContext(apiConnection, CreateGlobalConfig(), Roles.Admin);
            context.ComponentFactories.AddStub<EditNotifications>();
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context, messages);
            UserConfig userConfig = context.Services.GetRequiredService<UserConfig>();
            wrapper.WaitForAssertion(() => Assert.That(wrapper.FindComponents<Dropdown<FwoOwner>>(), Has.Count.EqualTo(1)));
            IRenderedComponent<Dropdown<FwoOwner>> dropdown = wrapper.FindComponent<Dropdown<FwoOwner>>();
            string? initialSelection = dropdown.Find("input").GetAttribute("value");
            await wrapper.InvokeAsync(() => dropdown.Find("input").Focus());
            List<string> expectedOptions = ["Payments (APP-2)", "super-owner (NONE)"];
            List<string> options = [.. dropdown.FindAll("button.dropdown-item").Select(button => button.TextContent.Trim())];

            await wrapper.InvokeAsync(() => FindButton(wrapper, userConfig.GetText("save")).Click());
            List<int> changesWithoutSelection = [.. apiConnection.DefaultOwnerChanges];
            await wrapper.InvokeAsync(() => dropdown.FindAll("button.dropdown-item").Single(button => button.TextContent.Trim() == "Payments (APP-2)").Click());
            await wrapper.InvokeAsync(() => FindButton(wrapper, userConfig.GetText("save")).Click());
            await wrapper.InvokeAsync(() => FindButton(wrapper, userConfig.GetText("save")).Click());

            Assert.Multiple(() =>
            {
                Assert.That(initialSelection, Is.EqualTo("super-owner (NONE)"));
                Assert.That(options, Is.EquivalentTo(expectedOptions));
                Assert.That(changesWithoutSelection, Is.Empty);
                Assert.That(apiConnection.DefaultOwnerChanges, Is.EqualTo(new List<int> { 2 }));
                Assert.That(messages, Has.Count.EqualTo(3).And.All.EndsWith("|False"));
            });
        }

        [Test]
        public async Task SettingsRecertificationGen_ReportsOwnersThatCannotBeLoadedAndKeepsTheOtherSettings()
        {
            List<string> messages = [];
            SettingsRecertificationTestApiConnection apiConnection = new() { Owners = null };
            await using BunitContext context = CreateContext(apiConnection, CreateGlobalConfig(), Roles.Admin);
            context.ComponentFactories.AddStub<EditNotifications>();
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context, messages);
            UserConfig userConfig = context.Services.GetRequiredService<UserConfig>();
            wrapper.WaitForElement("#recertificationPeriod");

            await wrapper.InvokeAsync(() => wrapper.Find("#recertificationPeriod").Change("400"));
            await wrapper.InvokeAsync(() => FindButton(wrapper, userConfig.GetText("save")).Click());

            Assert.Multiple(() =>
            {
                Assert.That(messages[0], Is.EqualTo($"{userConfig.GetText("recert_default_rule_owner")}||True"));
                Assert.That(wrapper.FindComponents<Dropdown<FwoOwner>>(), Is.Empty);
                Assert.That(GetConfigValue(apiConnection.LastUpsertConfigItems, "recertificationPeriod"), Is.EqualTo("400"));
                Assert.That(apiConnection.DefaultOwnerChanges, Is.Empty);
            });
        }

        /// <summary>The default owner is a device specific setting, so the page only points to it, and only while it can be set.</summary>
        [TestCase(true)]
        [TestCase(false)]
        public async Task SettingsRecertificationGen_PointsToTheDefaultOwnerOfGenericDevices(bool isModuleAvailable)
        {
            await using BunitContext context = CreateContext(new SettingsRecertificationTestApiConnection(), CreateGlobalConfig());
            context.Services.GetRequiredService<UserConfig>().AvailableModules =
                JsonSerializer.Serialize(new List<FWO.Basics.Module> { isModuleAvailable ? FWO.Basics.Module.GenericRecertification : FWO.Basics.Module.Report });

            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context);

            List<string?> links = [.. wrapper.FindAll("#defaultOwnerHint a").Select(link => link.GetAttribute("href"))];
            Assert.That(links, isModuleAvailable ? Is.EqualTo(new List<string> { "/settings/devicespecificsettings" }) : Is.Empty);
        }

        [Test]
        public void SettingsRecertificationGen_PrepareRecCheckParams_NormalizesDayOfMonth()
        {
            SettingsRecertificationGen component = new();
            ConfigData configData = new();
            SetMember(component, "configData", configData);
            SetMember(component, "recCheckParams", new RecertCheckParams
            {
                RecertCheckInterval = SchedulerInterval.Weeks,
                RecertCheckOffset = 2,
                RecertCheckWeekday = (int)DayOfWeek.Friday,
                RecertCheckDayOfMonth = 0
            });
            SetMember(component, "selectedDayOfWeek", DayOfWeek.Friday);

            InvokePrivate(component, "PrepareRecCheckParams");

            RecertCheckParams? parsed = JsonSerializer.Deserialize<RecertCheckParams>(configData.RecCheckParams);
            Assert.That(parsed, Is.Not.Null);
            Assert.Multiple(() =>
            {
                Assert.That(parsed!.RecertCheckInterval, Is.EqualTo(SchedulerInterval.Weeks));
                Assert.That(parsed.RecertCheckWeekday, Is.EqualTo((int)DayOfWeek.Friday));
                Assert.That(parsed.RecertCheckDayOfMonth, Is.Null);
            });
        }

        [Test]
        public async Task SettingsRecertificationGen_Save_PersistsChangedValues()
        {
            SettingsRecertificationTestApiConnection apiConnection = new();
            SimulatedGlobalConfig globalConfig = CreateGlobalConfig();
            SettingsRecertificationGen component = new();
            ConfigData editableConfig = await globalConfig.GetEditableConfig();
            editableConfig.RecertificationPeriod = 99;
            editableConfig.RecertificationNoticePeriod = 11;
            editableConfig.RecertificationDisplayPeriod = 22;
            editableConfig.RuleRemovalGracePeriod = 33;
            editableConfig.CommentRequired = true;
            editableConfig.RecertificationMode = RecertificationMode.RuleByRule;

            SetMember(component, "globalConfig", globalConfig);
            SetMember(component, "apiConnection", apiConnection);
            SetMember(component, "userConfig", new SimulatedUserConfig());
            SetMember(component, "configData", editableConfig);
            SetMember(component, "recCheckParams", new RecertCheckParams
            {
                RecertCheckInterval = SchedulerInterval.Months,
                RecertCheckOffset = 3,
                RecertCheckDayOfMonth = 0
            });
            SetMember(component, "selectedDayOfWeek", DayOfWeek.Monday);
            SetMember(component, "selectedPriority", new WfPriority { NumPrio = 5, Name = "High" });
            SetMember(component, "selectedState", new WfState { Id = 44, Name = "Done" });

            await InvokeAsync(component, "Save");

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.LastUpsertConfigItems.Count, Is.GreaterThan(0));
                Assert.That(GetConfigValue(apiConnection.LastUpsertConfigItems, "recertificationPeriod"), Is.EqualTo("99"));
                Assert.That(GetConfigValue(apiConnection.LastUpsertConfigItems, "recertificationNoticePeriod"), Is.EqualTo("11"));
                Assert.That(GetConfigValue(apiConnection.LastUpsertConfigItems, "recertificationDisplayPeriod"), Is.EqualTo("22"));
                Assert.That(GetConfigValue(apiConnection.LastUpsertConfigItems, "ruleRemovalGracePeriod"), Is.EqualTo("33"));
                Assert.That(GetConfigValue(apiConnection.LastUpsertConfigItems, "commentRequired"), Is.EqualTo("True"));
                Assert.That(GetConfigValue(apiConnection.LastUpsertConfigItems, "recDeleteRuleTicketPriority"), Is.EqualTo("5"));
                Assert.That(GetConfigValue(apiConnection.LastUpsertConfigItems, "recDeleteRuleInitState"), Is.EqualTo("44"));
                Assert.That(JsonSerializer.Deserialize<RecertCheckParams>(GetConfigValue(apiConnection.LastUpsertConfigItems, "recCheckParams"))!.RecertCheckDayOfMonth, Is.Null);
            });
        }

        [Test]
        public async Task SettingsRecertificationGen_OwnerRecertification_ShowsInitialSettingsAndWeekday()
        {
            SimulatedGlobalConfig globalConfig = CreateGlobalConfig();
            globalConfig.RecertificationMode = RecertificationMode.OwnersAndRules;
            globalConfig.RecCheckParams = JsonSerializer.Serialize(new RecertCheckParams
            {
                RecertCheckInterval = SchedulerInterval.Weeks,
                RecertCheckWeekday = (int)DayOfWeek.Friday
            });
            await using BunitContext context = CreateContext(new SettingsRecertificationTestApiConnection(), globalConfig, Roles.Admin);
            context.ComponentFactories.AddStub<EditNotifications>();
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context);
            wrapper.WaitForElement("#initialRecertifier");
            UserConfig userConfig = context.Services.GetRequiredService<UserConfig>();
            Assert.That(wrapper.FindComponent<Dropdown<DayOfWeek?>>().Find("input").GetAttribute("value"),
                Is.EqualTo(userConfig.GetText(nameof(DayOfWeek.Friday))));

            List<string> openedMarkups = OpenAllDropdowns(wrapper);

            Assert.Multiple(() =>
            {
                Assert.That(wrapper.Find("#initialRecertificationPeriod").GetAttribute("value"), Is.EqualTo("30"));
                Assert.That(wrapper.FindAll("#recertificationNoticePeriod"), Is.Empty);
                Assert.That(wrapper.FindAll("#cbx_rec_refresh_startup"), Is.Empty);
                Assert.That(wrapper.FindAll("#recertCheckDayOfMonth"), Is.Empty);
                Assert.That(wrapper.FindComponent<Stub<EditNotifications>>().Instance.Parameters.Get(p => p.Client), Is.EqualTo(NotificationClient.Recertification));
                Assert.That(openedMarkups.Any(markup => markup.Contains(nameof(RecertificationMode.OwnersAndRules))), Is.True);
                Assert.That(openedMarkups.Any(markup => markup.Contains(nameof(SchedulerInterval.Months))), Is.True);
                Assert.That(openedMarkups.Any(markup => markup.Contains(nameof(DayOfWeek.Friday))), Is.True);
            });
        }

        [Test]
        public async Task SettingsRecertificationGen_MonthlyCheck_ShowsDayOfMonth()
        {
            SimulatedGlobalConfig globalConfig = CreateGlobalConfig();
            globalConfig.RecCheckParams = JsonSerializer.Serialize(new RecertCheckParams
            {
                RecertCheckInterval = SchedulerInterval.Months,
                RecertCheckDayOfMonth = 15
            });
            await using BunitContext context = CreateContext(new SettingsRecertificationTestApiConnection(), globalConfig, Roles.Admin);
            context.ComponentFactories.AddStub<EditNotifications>();

            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context);

            wrapper.WaitForAssertion(() =>
            {
                Assert.That(wrapper.Find("#recertCheckDayOfMonth").GetAttribute("value"), Is.EqualTo("15"));
                Assert.That(wrapper.FindComponent<Stub<EditNotifications>>().Instance.Parameters.Get(p => p.Client), Is.EqualTo(NotificationClient.RuleRecertification));
            });
        }

        [Test]
        public async Task SettingsRecertificationGen_RuleRecertification_SelectsPriorityAndStateAndSaves()
        {
            List<string> messages = [];
            SettingsRecertificationTestApiConnection apiConnection = new()
            {
                States = [new WfState { Id = 1, Name = "Draft" }, new WfState { Id = 4, Name = "Approved" }]
            };
            SimulatedGlobalConfig globalConfig = CreateGlobalConfig();
            globalConfig.ReqPriorities = JsonSerializer.Serialize(new List<WfPriority>
            {
                new() { NumPrio = 2, Name = "Urgent" },
                new() { NumPrio = 3, Name = "Normal" }
            });
            globalConfig.RecDeleteRuleTicketPriority = 2;
            globalConfig.RecDeleteRuleInitState = 4;
            await using BunitContext context = CreateContext(apiConnection, globalConfig, Roles.Admin);
            context.ComponentFactories.AddStub<EditNotifications>();
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context, messages);
            wrapper.WaitForElement("#cbx_rec_refresh_startup");

            IRenderedComponent<Dropdown<WfPriority>> priorityDropdown = wrapper.FindComponent<Dropdown<WfPriority>>();
            await wrapper.InvokeAsync(() => priorityDropdown.Find("input").Focus());
            await wrapper.InvokeAsync(() => priorityDropdown.FindAll("button.dropdown-item").Single(button => button.TextContent.Trim() == "Normal").Click());
            IRenderedComponent<Dropdown<WfState>> stateDropdown = wrapper.FindComponent<Dropdown<WfState>>();
            await wrapper.InvokeAsync(() => stateDropdown.Find("input").Focus());
            await wrapper.InvokeAsync(() => stateDropdown.FindAll("button.dropdown-item").Single(button => button.TextContent.Trim() == "Draft").Click());
            UserConfig userConfig = context.Services.GetRequiredService<UserConfig>();
            await wrapper.InvokeAsync(() => wrapper.Find("#recertificationPeriod").Change("400"));
            await wrapper.InvokeAsync(() => FindButton(wrapper, userConfig.GetText("save")).Click());

            Assert.Multiple(() =>
            {
                Assert.That(GetConfigValue(apiConnection.LastUpsertConfigItems, "recertificationPeriod"), Is.EqualTo("400"));
                Assert.That(GetConfigValue(apiConnection.LastUpsertConfigItems, "recDeleteRuleTicketPriority"), Is.EqualTo("3"));
                Assert.That(GetConfigValue(apiConnection.LastUpsertConfigItems, "recDeleteRuleInitState"), Is.EqualTo("1"));
                Assert.That(messages, Is.EqualTo(new List<string> { $"{userConfig.GetText("change_default")}|{userConfig.GetText("U5301")}|False" }));
            });
        }

        [Test]
        public async Task SettingsRecertificationGen_RecalcNow_ShowsLoadingAndReportsFailedRefresh()
        {
            List<string> messages = [];
            SettingsRecertificationTestApiConnection apiConnection = new();
            await using BunitContext context = CreateContext(apiConnection, CreateGlobalConfig(), Roles.Admin);
            context.ComponentFactories.AddStub<EditNotifications>();
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context, messages);
            UserConfig userConfig = context.Services.GetRequiredService<UserConfig>();
            wrapper.WaitForAssertion(() => Assert.That(wrapper.FindAll("button.btn-info:not([disabled])"), Has.Count.EqualTo(1)));

            Task recalculation = wrapper.InvokeAsync(() => FindButton(wrapper, userConfig.GetText("recalc_now")).ClickAsync(new MouseEventArgs()));
            wrapper.WaitForAssertion(() => Assert.That(wrapper.FindComponents<Loading>(), Has.Count.EqualTo(1)));
            apiConnection.OwnersGate.SetResult();
            await recalculation;

            Assert.Multiple(() =>
            {
                Assert.That(wrapper.FindComponents<Loading>(), Is.Empty);
                Assert.That(wrapper.FindAll("button.btn-info:not([disabled])"), Has.Count.EqualTo(1));
                Assert.That(messages, Is.EqualTo(new List<string> { $"{userConfig.GetText("fetch_data")}|Error during recertification refresh|True" }));
            });
        }

        [Test]
        public async Task SettingsRecertificationGen_ShowsLoadingAndReportsErrors_WhenConfigCannotBeRead()
        {
            List<string> messages = [];
            SimulatedGlobalConfig globalConfig = CreateGlobalConfig();
            globalConfig.Dispose();
            await using BunitContext context = CreateContext(new SettingsRecertificationTestApiConnection(), globalConfig, Roles.Admin);
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context, messages);
            UserConfig userConfig = context.Services.GetRequiredService<UserConfig>();
            wrapper.WaitForAssertion(() => Assert.That(messages, Has.Count.EqualTo(1)));

            await InvokeAsync(wrapper.FindComponent<SettingsRecertificationGen>().Instance, "Save");

            Assert.Multiple(() =>
            {
                Assert.That(wrapper.FindComponents<Loading>(), Has.Count.EqualTo(1));
                Assert.That(wrapper.FindAll("#recertificationPeriod"), Is.Empty);
                Assert.That(messages[0], Is.EqualTo($"{userConfig.GetText("read_config")}|{userConfig.GetText("E5301")}|False"));
                Assert.That(messages[1], Is.EqualTo($"{userConfig.GetText("change_default")}||True"));
            });
        }

        private static List<FwoOwner> CreateOwners()
        {
            return
            [
                new() { Id = 3, Name = "Closed", ExtAppId = "APP-3", Active = false },
                new() { Id = 2, Name = "Payments", ExtAppId = "APP-2" },
                new() { Id = FwoOwner.kSuperOwnerId, Name = "super-owner", ExtAppId = "NONE", IsDefault = true }
            ];
        }

        private static List<string> OpenAllDropdowns(IRenderedComponent<CascadingAuthenticationState> wrapper)
        {
            List<string> openedMarkups = [];
            foreach (string inputId in wrapper.FindAll("input[id^='dropdown-input-']").Select(input => input.Id ?? "").ToList())
            {
                wrapper.InvokeAsync(() => wrapper.Find($"#{inputId}").Focus()).GetAwaiter().GetResult();
                openedMarkups.Add(wrapper.Markup);
            }
            return openedMarkups;
        }

        private static IElement FindButton(IRenderedComponent<CascadingAuthenticationState> wrapper, string text)
        {
            return wrapper.FindAll("button").Single(button => button.TextContent.Trim() == text);
        }

        private static SimulatedGlobalConfig CreateGlobalConfig()
        {
            return new SimulatedGlobalConfig
            {
                RecertificationMode = RecertificationMode.RuleByRule,
                RecertificationPeriod = 365,
                InitialRecertificationPeriod = 30,
                RecertificationNoticePeriod = 7,
                RecertificationDisplayPeriod = 14,
                RuleRemovalGracePeriod = 21,
                CommentRequired = false,
                RecCheckActive = true,
                RecRefreshDaily = true,
                RecCheckParams = JsonSerializer.Serialize(new RecertCheckParams()),
                ReqPriorities = "[]"
            };
        }

        private static BunitContext CreateContext(SettingsRecertificationTestApiConnection apiConnection, SimulatedGlobalConfig globalConfig, string? userRole = null)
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
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<GlobalConfig>(globalConfig);
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddSingleton<AuthenticationStateProvider>(new SettingsRecertificationAuthStateProvider(Roles.Admin));
            context.Services.AddLocalization();
            return context;
        }

        private static IRenderedComponent<CascadingAuthenticationState> RenderComponent(BunitContext context, List<string>? messages = null)
        {
            return context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<CascadingValue<Action<Exception?, string, string, bool>>>(child => child
                    .Add(p => p.Value, (_, title, text, isError) => messages?.Add($"{title}|{text}|{isError}"))
                    .AddChildContent<SettingsRecertificationGen>()));
        }

        private static void SetMember(object instance, string memberName, object? value)
        {
            Type type = instance.GetType();
            PropertyInfo? property = type.GetProperty(memberName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (property != null)
            {
                property.SetValue(instance, value);
                return;
            }

            FieldInfo? field = type.GetField(memberName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (field != null)
            {
                field.SetValue(instance, value);
                return;
            }

            throw new MissingMemberException(type.FullName, memberName);
        }

        private static void InvokePrivate(object instance, string methodName)
        {
            MethodInfo method = instance.GetType().GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(instance.GetType().FullName, methodName);
            method.Invoke(instance, null);
        }

        private static async Task InvokeAsync(object instance, string methodName)
        {
            MethodInfo method = instance.GetType().GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(instance.GetType().FullName, methodName);
            object? result = method.Invoke(instance, null);
            if (result is Task task)
            {
                await task;
            }
        }

        private static string GetConfigValue(List<ConfigItem> items, string key)
        {
            ConfigItem item = items.FirstOrDefault(configItem => configItem.Key == key)
                ?? throw new MissingMemberException(typeof(ConfigItem).FullName, key);
            return item.Value ?? "";
        }

        private sealed class SettingsRecertificationAuthStateProvider : AuthenticationStateProvider
        {
            private readonly AuthenticationState authenticationState;

            public SettingsRecertificationAuthStateProvider(params string[] roles)
            {
                ClaimsIdentity identity = new(
                    roles.Select(role => new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, role)),
                    authenticationType: "Test",
                    nameType: System.Security.Claims.ClaimTypes.Name,
                    roleType: System.Security.Claims.ClaimTypes.Role);
                authenticationState = new AuthenticationState(new System.Security.Claims.ClaimsPrincipal(identity));
            }

            public override Task<AuthenticationState> GetAuthenticationStateAsync()
            {
                return Task.FromResult(authenticationState);
            }
        }

        private sealed class SettingsRecertificationTestApiConnection : SimulatedApiConnection
        {
            public List<ConfigItem> LastUpsertConfigItems { get; private set; } = [];
            public List<WfState> States { get; set; } = [];
            /// <summary>Owners offered as default owner; null lets the query fail.</summary>
            public List<FwoOwner>? Owners { get; set; } = [];
            public List<int> DefaultOwnerChanges { get; } = [];
            /// <summary>
            /// Holds back the owner query of a recertification refresh, which then fails.
            /// </summary>
            public TaskCompletionSource OwnersGate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == RequestQueries.getStates && typeof(QueryResponseType) == typeof(List<WfState>))
                {
                    return Task.FromResult((QueryResponseType)(object)States);
                }

                if (query == OwnerQueries.getOwners)
                {
                    return FailAfterOwnersGate<QueryResponseType>();
                }

                if (query == OwnerQueries.getOwnerReferences && Owners != null)
                {
                    return Task.FromResult((QueryResponseType)(object)Owners);
                }

                if (query == OwnerQueries.setDefaultOwner)
                {
                    DefaultOwnerChanges.Add((int)variables!.GetType().GetProperty("id")!.GetValue(variables)!);
                    return Task.FromResult((QueryResponseType)(object)new List<ReturnId> { new() { AffectedRows = 1 }, new() { AffectedRows = 1 } });
                }

                if (query == ConfigQueries.upsertConfigItems)
                {
                    PropertyInfo? configItemsProperty = variables?.GetType().GetProperty("config_items");
                    LastUpsertConfigItems = configItemsProperty == null
                        ? []
                        : ((IEnumerable<ConfigItem>)configItemsProperty.GetValue(variables)!).ToList();
                    return Task.FromResult(default(QueryResponseType)!);
                }

                throw new InvalidOperationException($"Unexpected query: {query}");
            }

            private async Task<QueryResponseType> FailAfterOwnersGate<QueryResponseType>()
            {
                await OwnersGate.Task;
                throw new InvalidOperationException("owners not available");
            }
        }
    }
}
