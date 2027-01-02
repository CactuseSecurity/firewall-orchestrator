using AngleSharp.Dom;
using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Config.Api.Data;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Shared;
using FWO.Ui.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Reflection;
using System.Security.Claims;

namespace FWO.Test
{
    [TestFixture]
    internal class UiWorkflowCustomizingTest
    {
        private const string kNoneAlgorithmName = "None";
        private const string kNetworkZoneTreeAlgorithmName = "Network Zone Tree";
        private static readonly List<long> kAlgorithmIdsInOrder =
        [
            GlobalConst.kPathAnalysisAlgorithmNone,
            GlobalConst.kPathAnalysisAlgorithmNetworkZoneTree,
            GlobalConst.kPathAnalysisAlgorithmForEachDevice,
            GlobalConst.kPathAnalysisAlgorithmFirstDevice
        ];
        private static readonly List<string> kAlgorithmTextKeysInOrder =
        [
            "path_algo_" + PathAnalysisAlgorithmNames.kNone,
            "path_algo_" + PathAnalysisAlgorithmNames.kNetworkZoneTree,
            "path_algo_" + PathAnalysisAlgorithmNames.kForEachDevice,
            "path_algo_" + PathAnalysisAlgorithmNames.kFirstDevice
        ];
        private const long kUnknownAlgorithmId = 99;
        private const string kUnknownAlgorithmName = "Custom <b>algorithm</b>";
        private static readonly object[] kNoArguments = [];

        private static MethodInfo GetPrivateMethod(Type type, string name)
        {
            return type.GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(type.FullName, name);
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

            throw new MissingFieldException(type.FullName, memberName);
        }

        /// <summary>
        /// The tooltip of a setting sits on its settings row or, for a single check box, on its form-check wrapper.
        /// </summary>
        private static string? GetTooltip(AngleSharp.Dom.IElement label)
        {
            return label.Closest("[title]")?.GetAttribute("title");
        }

        /// <summary>
        /// Finds the action button in the same settings row as the given label.
        /// </summary>
        private static AngleSharp.Dom.IElement FindRowButton(AngleSharp.Dom.IElement label)
        {
            AngleSharp.Dom.IElement row = label.Closest(".settings-row")
                ?? throw new InvalidOperationException("The label is not part of a settings row.");
            return row.QuerySelector("button")
                ?? throw new InvalidOperationException("The settings row has no button.");
        }

        private static AngleSharp.Dom.IElement FindElementByText(List<AngleSharp.Dom.IElement> elements, string text)
        {
            foreach (AngleSharp.Dom.IElement element in elements)
            {
                if (element.TextContent.Contains(text))
                {
                    return element;
                }
            }

            throw new InvalidOperationException($"Element containing '{text}' was not found.");
        }

        private static ConfigItem FindConfigItem(List<ConfigItem> configItems, string key)
        {
            foreach (ConfigItem configItem in configItems)
            {
                if (configItem.Key == key)
                {
                    return configItem;
                }
            }

            throw new InvalidOperationException($"Config item '{key}' was not found.");
        }

        [Test]
        public async Task HandleAllowedChangesByApproverChanged_PersistsConfigImmediately()
        {
            SettingsCustomizing component = new();
            WorkflowCustomizingApiConn apiConnection = new();
            SimulatedGlobalConfig globalConfig = new()
            {
                ReqAvailableTaskTypes = "[]"
            };
            SimulatedUserConfig userConfig = new();
            ConfigData editableConfig = await globalConfig.GetEditableConfig();
            ApproverAllowedChangesConfig newConfig = new();
            newConfig.SetTicketField(WorkflowEditableFieldKeys.Reason, true);

            SetMember(component, "apiConnection", apiConnection);
            SetMember(component, "globalConfig", globalConfig);
            SetMember(component, "userConfig", userConfig);
            SetMember(component, "configData", editableConfig);

            Task handlerTask = (Task)GetPrivateMethod(typeof(SettingsCustomizing), "HandleAllowedChangesByApproverChanged")
                .Invoke(component, [newConfig.ToConfigValue()])!;
            await handlerTask;

            Assert.That(apiConnection.UpsertConfigCallCount, Is.EqualTo(1));
            Assert.That(apiConnection.LastConfigItems, Has.Count.EqualTo(1));
            Assert.That(apiConnection.LastConfigItems[0].Key, Is.EqualTo("reqAllowedChangesByApprover"));
            Assert.That(apiConnection.LastConfigItems[0].Value, Is.EqualTo(newConfig.ToConfigValue()));
            Assert.That(editableConfig.ReqAllowedChangesByApprover, Is.EqualTo(newConfig.ToConfigValue()));
        }

        [Test]
        public async Task Save_PersistsReqUseFlowDb()
        {
            SettingsCustomizing component = new();
            WorkflowCustomizingApiConn apiConnection = new();
            SimulatedGlobalConfig globalConfig = new()
            {
                ReqAvailableTaskTypes = "[]",
                ReqPriorities = "[]",
                ReqUseFlowDb = false
            };
            SimulatedUserConfig userConfig = new();
            ConfigData editableConfig = await globalConfig.GetEditableConfig();
            editableConfig.ReqUseFlowDb = true;

            SetMember(component, "apiConnection", apiConnection);
            SetMember(component, "globalConfig", globalConfig);
            SetMember(component, "userConfig", userConfig);
            SetMember(component, "configData", editableConfig);
            SetMember(component, "taskTypesActiveDict", Enum.GetValues<WfTaskType>().ToDictionary(type => type, _ => false));
            SetMember(component, "prioList", new List<WfPriority>());

            Task saveTask = (Task)GetPrivateMethod(typeof(SettingsCustomizing), "Save").Invoke(component, [])!;
            await saveTask;

            Assert.That(apiConnection.UpsertConfigCallCount, Is.EqualTo(1));
            ConfigItem flowDbConfig = FindConfigItem(apiConnection.LastConfigItems, "reqUseFlowDb");
            Assert.That(flowDbConfig.Value, Is.EqualTo("True"));
        }

        [Test]
        public async Task Save_PersistsTicketFieldVisibilityAsOneJsonSetting()
        {
            SettingsCustomizing component = new();
            WorkflowCustomizingApiConn apiConnection = new();
            SimulatedGlobalConfig globalConfig = new()
            {
                ReqAvailableTaskTypes = "[]",
                ReqPriorities = "[]"
            };
            SimulatedUserConfig userConfig = new();
            ConfigData editableConfig = await globalConfig.GetEditableConfig();

            SetMember(component, "apiConnection", apiConnection);
            SetMember(component, "globalConfig", globalConfig);
            SetMember(component, "userConfig", userConfig);
            SetMember(component, "configData", editableConfig);
            SetMember(component, "taskTypesActiveDict", Enum.GetValues<WfTaskType>().ToDictionary(type => type, _ => false));
            SetMember(component, "prioList", new List<WfPriority>());
            SetMember(component, "ticketFieldVisibilityConfig", new TicketFieldVisibilityConfig { ShowPriority = false });

            Task saveTask = (Task)GetPrivateMethod(typeof(SettingsCustomizing), "Save").Invoke(component, [])!;
            await saveTask;

            ConfigItem setting = FindConfigItem(apiConnection.LastConfigItems, "reqTicketFieldVisibility");
            TicketFieldVisibilityConfig stored = TicketFieldVisibilityConfig.Parse(setting.Value);
            Assert.Multiple(() =>
            {
                Assert.That(stored.ShowRequester, Is.True);
                Assert.That(stored.ShowPriority, Is.False);
                Assert.That(stored.ShowDeadline, Is.True);
                Assert.That(stored.ShowReason, Is.True);
                Assert.That(stored.ShowComments, Is.False);
                Assert.That(stored.AccessTask.ShowManagement, Is.True);
                Assert.That(stored.AccessTask.ShowOwner, Is.True);
                Assert.That(stored.AccessTask.ShowRuleAction, Is.True);
                Assert.That(stored.AccessTask.ShowTracking, Is.True);
                Assert.That(stored.AccessTask.ShowValidFrom, Is.True);
                Assert.That(stored.AccessTask.ShowValidTo, Is.True);
                Assert.That(stored.AccessTask.ShowReason, Is.True);
                Assert.That(stored.AccessTask.ShowFreeText, Is.False);
                Assert.That(stored.AccessTask.ShowComments, Is.True);
            });
        }

        [Test]
        public async Task Save_PersistsApiTicketInitialStateId()
        {
            SettingsCustomizing component = new();
            WorkflowCustomizingApiConn apiConnection = new()
            {
                States =
                [
                    new() { Id = 0, Name = "draft" },
                    new() { Id = 17, Name = "requested" }
                ]
            };
            SimulatedGlobalConfig globalConfig = new()
            {
                ReqAvailableTaskTypes = "[]",
                ReqPriorities = "[]",
                ReqApiTicketInitialStateId = -1
            };
            SimulatedUserConfig userConfig = new();
            ConfigData editableConfig = await globalConfig.GetEditableConfig();
            editableConfig.ReqApiTicketInitialStateId = 17;

            SetMember(component, "apiConnection", apiConnection);
            SetMember(component, "globalConfig", globalConfig);
            SetMember(component, "userConfig", userConfig);
            SetMember(component, "configData", editableConfig);
            SetMember(component, "states", apiConnection.States);
            SetMember(component, "stateIds", apiConnection.States.Select(state => state.Id).ToList());
            SetMember(component, "validInitialStateIds", new List<int> { 17 });
            SetMember(component, "selectedApiTicketInitialStateId", 17);
            SetMember(component, "taskTypesActiveDict", Enum.GetValues<WfTaskType>().ToDictionary(type => type, _ => false));
            SetMember(component, "prioList", new List<WfPriority>());

            Task saveTask = (Task)GetPrivateMethod(typeof(SettingsCustomizing), "Save").Invoke(component, [])!;
            await saveTask;

            Assert.That(apiConnection.UpsertConfigCallCount, Is.EqualTo(1));
            ConfigItem stateConfig = FindConfigItem(apiConnection.LastConfigItems, "reqApiTicketInitialStateId");
            Assert.That(stateConfig.Value, Is.EqualTo("17"));
        }

        [TestCase(" REQ- ", true, "REQ-")]
        [TestCase("", true, "")]
        [TestCase("FW OT", false, "")]
        public async Task Save_ChecksAndTrimsTheTicketPrefix(string prefix, bool saved, string storedPrefix)
        {
            SettingsCustomizing component = new();
            WorkflowCustomizingApiConn apiConnection = new() { States = [new() { Id = 0, Name = "draft" }] };
            SimulatedGlobalConfig globalConfig = new() { ReqAvailableTaskTypes = "[]", ReqPriorities = "[]" };
            ConfigData editableConfig = await globalConfig.GetEditableConfig();
            editableConfig.ReqTicketPrefix = prefix;
            List<string> messages = [];

            SetMember(component, "apiConnection", apiConnection);
            SetMember(component, "globalConfig", globalConfig);
            SetMember(component, "userConfig", new SimulatedUserConfig());
            SetMember(component, "configData", editableConfig);
            SetMember(component, "taskTypesActiveDict", Enum.GetValues<WfTaskType>().ToDictionary(type => type, _ => false));
            SetMember(component, "prioList", new List<WfPriority>());
            SetMember(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((_, _, message, _) => messages.Add(message)));

            await (Task)GetPrivateMethod(typeof(SettingsCustomizing), "Save").Invoke(component, [])!;

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.UpsertConfigCallCount, Is.EqualTo(saved ? 1 : 0));
                if (saved)
                {
                    Assert.That(FindConfigItem(apiConnection.LastConfigItems, "reqTicketPrefix").Value, Is.EqualTo(storedPrefix));
                }
                else
                {
                    Assert.That(messages, Is.EqualTo(new List<string> { new SimulatedUserConfig().GetText("E5509") }));
                }
            });
        }

        [TestCase(250, true)]
        [TestCase(1, true)]
        [TestCase(0, false)]
        [TestCase(-3, false)]
        public async Task Save_ChecksTheMaximumPathsPerPathAnalysis(int maxPaths, bool saved)
        {
            SettingsCustomizing component = new();
            WorkflowCustomizingApiConn apiConnection = new() { States = [new() { Id = 0, Name = "draft" }] };
            SimulatedGlobalConfig globalConfig = new() { ReqAvailableTaskTypes = "[]", ReqPriorities = "[]" };
            ConfigData editableConfig = await globalConfig.GetEditableConfig();
            editableConfig.ReqPathAnalysisMaxPaths = maxPaths;
            List<string> messages = [];

            SetMember(component, "apiConnection", apiConnection);
            SetMember(component, "globalConfig", globalConfig);
            SetMember(component, "userConfig", new SimulatedUserConfig());
            SetMember(component, "configData", editableConfig);
            SetMember(component, "taskTypesActiveDict", Enum.GetValues<WfTaskType>().ToDictionary(type => type, _ => false));
            SetMember(component, "prioList", new List<WfPriority>());
            SetMember(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((_, _, message, _) => messages.Add(message)));

            await (Task)GetPrivateMethod(typeof(SettingsCustomizing), "Save").Invoke(component, [])!;

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.UpsertConfigCallCount, Is.EqualTo(saved ? 1 : 0));
                if (saved)
                {
                    Assert.That(FindConfigItem(apiConnection.LastConfigItems, "reqPathAnalysisMaxPaths").Value, Is.EqualTo(maxPaths.ToString()));
                }
                else
                {
                    Assert.That(messages, Is.EqualTo(new List<string> { new SimulatedUserConfig().GetText("E5510") }));
                }
            });
        }

        [Test]
        public async Task SettingsCustomizing_RendersTheMaximumPathsPerPathAnalysis()
        {
            await using BunitContext context = new();
            SimulatedGlobalConfig globalConfig = new() { ReqAvailableTaskTypes = "[]", ReqPriorities = "[]", ReqPathAnalysisMaxPaths = 250 };
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderCustomizing(context, globalConfig);

            wrapper.WaitForAssertion(() =>
            {
                IElement input = wrapper.Find("#num_path_analysis_max_paths");
                Assert.That(input.GetAttribute("value"), Is.EqualTo("250"));
                Assert.That(input.GetAttribute("min"), Is.EqualTo("1"));
                Assert.That(wrapper.Find("label[for='num_path_analysis_max_paths']").TextContent, Does.Contain("reqPathAnalysisMaxPaths"));
            });
        }

        [Test]
        public void ReqPathAnalysisMaxPaths_DefaultsTo1000()
        {
            Assert.That(new ConfigData().ReqPathAnalysisMaxPaths, Is.EqualTo(GlobalConst.kDefaultPathAnalysisMaxPaths).And.EqualTo(1000));
        }

        [Test]
        public async Task SettingsCustomizing_RendersPathAnalysisAlgorithmOptions()
        {
            await using BunitContext context = new();
            SimulatedGlobalConfig globalConfig = new()
            {
                ReqAvailableTaskTypes = "[]",
                ReqPriorities = "[]",
                PathAnalysisAlgorithm = GlobalConst.kPathAnalysisAlgorithmNetworkZoneTree
            };
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderCustomizing(context, globalConfig);

            wrapper.WaitForAssertion(() =>
            {
                IRenderedComponent<Dropdown<long>> algorithmDropdown = wrapper.FindComponent<Dropdown<long>>();
                List<long> algorithmIds = [.. algorithmDropdown.Instance.Elements];
                Assert.That(algorithmIds, Is.EqualTo(kAlgorithmIdsInOrder));
                // the simulated user config returns the text key: the name is localized, not taken from the database
                Assert.That(algorithmIds.Select(algorithmDropdown.Instance.ElementToString), Is.EqualTo(kAlgorithmTextKeysInOrder));
                Assert.That(wrapper.Find("#dropdown-input-pathAnalysisAlgorithm").GetAttribute("value"),
                    Is.EqualTo(kAlgorithmTextKeysInOrder[1]));
                Assert.That(wrapper.Find("label[for='dropdown-input-pathAnalysisAlgorithm']"), Is.Not.Null);
                Assert.That(wrapper.FindAll(".text-warning"), Is.Empty);
            });
            IRenderedComponent<Dropdown<long>> algorithmDropdown = wrapper.FindComponent<Dropdown<long>>();
            algorithmDropdown.Find("input").Focus();
            Assert.That(wrapper.FindAll("button.dropdown-item"), Is.Not.Empty);
            Assert.That(algorithmDropdown.Instance.ElementToString(99), Is.Empty);
        }

        [Test]
        public async Task Save_PersistsDeviceInput()
        {
            WorkflowCustomizingApiConn apiConnection = new();
            SimulatedGlobalConfig globalConfig = new() { ReqAvailableTaskTypes = "[]", ReqPriorities = "[]" };
            ConfigData editableConfig = await globalConfig.GetEditableConfig();
            editableConfig.ReqDeviceInput = ReqDeviceInputOptions.oneTaskForAllDevices;
            SettingsCustomizing component = CreateSavableComponent(apiConnection, globalConfig, editableConfig);

            await (Task)GetPrivateMethod(typeof(SettingsCustomizing), "Save").Invoke(component, kNoArguments)!;

            ConfigItem deviceInputConfig = FindConfigItem(apiConnection.LastConfigItems, "reqDeviceInput");
            Assert.That(deviceInputConfig.Value, Is.EqualTo(nameof(ReqDeviceInputOptions.oneTaskForAllDevices)));
        }

        [Test]
        public async Task Save_PersistsPathAnalysisAlgorithm()
        {
            WorkflowCustomizingApiConn apiConnection = new();
            SimulatedGlobalConfig globalConfig = new() { ReqAvailableTaskTypes = "[]", ReqPriorities = "[]" };
            ConfigData editableConfig = await globalConfig.GetEditableConfig();
            editableConfig.PathAnalysisAlgorithm = GlobalConst.kPathAnalysisAlgorithmNetworkZoneTree;
            SettingsCustomizing component = CreateSavableComponent(apiConnection, globalConfig, editableConfig);

            await (Task)GetPrivateMethod(typeof(SettingsCustomizing), "Save").Invoke(component, kNoArguments)!;

            Assert.That(apiConnection.UpsertConfigCallCount, Is.EqualTo(1));
            ConfigItem algorithmConfig = FindConfigItem(apiConnection.LastConfigItems, "pathAnalysisAlgorithm");
            Assert.That(algorithmConfig.Value, Is.EqualTo(GlobalConst.kPathAnalysisAlgorithmNetworkZoneTree.ToString()));
        }

        [Test]
        public async Task Save_PersistsExternalRequestSettings()
        {
            WorkflowCustomizingApiConn apiConnection = new();
            SimulatedGlobalConfig globalConfig = new() { ReqAvailableTaskTypes = "[]", ReqPriorities = "[]" };
            ConfigData editableConfig = await globalConfig.GetEditableConfig();
            editableConfig.ExternalRequestSleepTime = 120;
            editableConfig.ExternalRequestWaitCycles = 4;
            editableConfig.ExtTicketSystemsCheckCertificates = false;
            SettingsCustomizing component = CreateSavableComponent(apiConnection, globalConfig, editableConfig);
            // the start is edited as time of day and date
            SetMember(component, "extReqStartDate", new DateTime(2026, 11, 5, 18, 0, 0));
            SetMember(component, "extReqStartTime", new DateTime(2000, 1, 1, 6, 30, 0));

            await (Task)GetPrivateMethod(typeof(SettingsCustomizing), "Save").Invoke(component, kNoArguments)!;

            using (Assert.EnterMultipleScope())
            {
                Assert.That(editableConfig.ExternalRequestStartAt, Is.EqualTo(new DateTime(2026, 11, 5, 6, 30, 0)));
                Assert.That(FindConfigItem(apiConnection.LastConfigItems, "externalRequestSleepTime").Value, Is.EqualTo("120"));
                Assert.That(FindConfigItem(apiConnection.LastConfigItems, "externalRequestWaitCycles").Value, Is.EqualTo("4"));
                Assert.That(FindConfigItem(apiConnection.LastConfigItems, ConfigData.kExtTicketSystemsCheckCertificatesKey).Value, Is.EqualTo("False"));
                Assert.That(apiConnection.LastConfigItems.Any(item => item.Key == "externalRequestStartAt"), Is.True);
            }
        }

        private static SettingsCustomizing CreateSavableComponent(WorkflowCustomizingApiConn apiConnection, SimulatedGlobalConfig globalConfig, ConfigData editableConfig)
        {
            SettingsCustomizing component = new();
            SetMember(component, "apiConnection", apiConnection);
            SetMember(component, "globalConfig", globalConfig);
            SetMember(component, "userConfig", new SimulatedUserConfig());
            SetMember(component, "configData", editableConfig);
            SetMember(component, "taskTypesActiveDict", Enum.GetValues<WfTaskType>().ToDictionary(type => type, _ => false));
            SetMember(component, "prioList", new List<WfPriority>());
            return component;
        }

        [Test]
        public async Task SettingsCustomizing_AlgorithmWithoutApiName_KeepsStoredNameEncoded()
        {
            await using BunitContext context = new();
            SimulatedGlobalConfig globalConfig = new() { ReqAvailableTaskTypes = "[]", ReqPriorities = "[]" };
            WorkflowCustomizingApiConn apiConnection = new();
            apiConnection.PathAnalysisAlgorithms.Add(new PathAnalysisAlgorithm { Id = kUnknownAlgorithmId, Name = kUnknownAlgorithmName });
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderCustomizing(context, globalConfig, apiConnection);

            wrapper.WaitForAssertion(() =>
            {
                IRenderedComponent<Dropdown<long>> algorithmDropdown = wrapper.FindComponent<Dropdown<long>>();
                Assert.That(algorithmDropdown.Instance.Elements, Does.Contain(kUnknownAlgorithmId));
                Assert.That(algorithmDropdown.Instance.ElementToString(kUnknownAlgorithmId), Is.EqualTo(kUnknownAlgorithmName));
            });
        }

        private static IRenderedComponent<CascadingAuthenticationState> RenderCustomizing(BunitContext context, SimulatedGlobalConfig globalConfig,
            WorkflowCustomizingApiConn? apiConnection = null)
        {
            // ExecutionModeAuthorizeView also checks the roles of the user config; without them only the
            // always disabled save button of the NotAuthorized branch is rendered.
            SimulatedUserConfig userConfig = new();
            userConfig.User.Roles = [Roles.Admin];
            context.Services.AddSingleton<ApiConnection>(apiConnection ?? new WorkflowCustomizingApiConn());
            context.Services.AddSingleton<GlobalConfig>(globalConfig);
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddLocalization();
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new WorkflowCustomizingAuthStateProvider(Roles.Admin));
            return context.Render<CascadingAuthenticationState>(parameters => parameters.AddChildContent<SettingsCustomizing>());
        }

        [Test]
        public async Task SettingsCustomizing_OffersTheChoicesOfAllDropdownsAndTheListStartOfEveryListView()
        {
            await using BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            SimulatedGlobalConfig globalConfig = new()
            {
                ReqAvailableTaskTypes = "[2]",
                ReqPriorities = "[]",
                // a configured initial state outside the active phases is still offered by its id
                ReqApiTicketInitialStateId = 5,
                ReqApprovalEditMode = ApprovalEditMode.ListView,
                ReqPlannerEditMode = PlannerEditMode.ListView,
                ReqImplementerEditMode = ImplementerEditMode.ListView,
                ReqReviewerEditMode = ReviewerEditMode.ListView
            };
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderCustomizing(context, globalConfig);
            wrapper.WaitForAssertion(() => Assert.That(wrapper.FindAll("#cbx_review_list_with_request_tasks"), Has.Count.EqualTo(1)));

            List<string> choices = [];
            foreach (IElement input in wrapper.FindAll("input[id^='dropdown-input-'], .settings-input-md input"))
            {
                await wrapper.InvokeAsync(() => input.Focus());
                choices.AddRange(wrapper.FindAll("button[id^='dropdown-menu-element-'], button[id^='dropdown-menu-selected-']")
                    .Select(button => button.TextContent.Trim()));
            }
            wrapper.Find("#cbx_implementation_list_with_request_tasks").Change(true);
            SettingsCustomizing page = wrapper.FindComponent<SettingsCustomizing>().Instance;

            Assert.Multiple(() =>
            {
                Assert.That(wrapper.FindAll("#cbx_planning_list_with_request_tasks"), Has.Count.EqualTo(1));
                Assert.That(choices, Does.Contain("ticket_handler_display_mode_all_active_tasks").And.Contain("approval_edit_mode_access_task_view")
                    .And.Contain("planning_edit_mode_planning_view").And.Contain("implementation_edit_mode_card_view").And.Contain("review_edit_mode_card_view"));
                Assert.That(((ConfigData)GetField(page, "configData")).ReqImplementerListWithRequestTasks, Is.True);
                Assert.That(choices, Does.Contain("5"));
            });
        }

        [Test]
        public async Task SettingsCustomizing_ButtonsOpenTheDialogsOfTheSettings()
        {
            await using BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderCustomizing(context, new SimulatedGlobalConfig { ReqAvailableTaskTypes = "[]", ReqPriorities = "[]" });
            wrapper.WaitForAssertion(() => Assert.That(wrapper.FindAll("form button.btn-warning"), Is.Not.Empty));

            int buttonCount = wrapper.FindAll("form button.btn-warning").Count;
            for (int index = 0; index < buttonCount; index++)
            {
                await wrapper.FindAll("form button.btn-warning")[index].ClickAsync(new());
            }
            SettingsCustomizing page = wrapper.FindComponent<SettingsCustomizing>().Instance;

            Assert.Multiple(() =>
            {
                Assert.That(GetField(page, "editFlowIntegrationMode"), Is.True);
                Assert.That(GetField(page, "editCreateRequestTaskSortConfigMode"), Is.True);
                Assert.That(GetField(page, "editAllowedChangesByApproverMode"), Is.True);
                Assert.That(GetField(page, "editTimeObjectOriginSuffixesMode"), Is.True);
            });
        }

        [Test]
        public async Task SettingsCustomizing_ShowsTheLoadingIndicatorIfTheSettingsCanNotBeRead()
        {
            await using BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.ComponentFactories.AddStub<Loading>();

            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderCustomizing(context, new SimulatedGlobalConfig(),
                new WorkflowCustomizingApiConn { ThrowOnGetStates = true });

            Assert.Multiple(() =>
            {
                Assert.That(wrapper.FindComponents<Bunit.TestDoubles.Stub<Loading>>(), Has.Count.EqualTo(1));
                Assert.That(GetField(wrapper.FindComponent<SettingsCustomizing>().Instance, "InitComplete"), Is.False);
            });
        }

        [Test]
        public async Task Save_StoresTheActiveTaskTypes()
        {
            await using BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            WorkflowCustomizingApiConn apiConnection = new();
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderCustomizing(context,
                new SimulatedGlobalConfig { ReqAvailableTaskTypes = "[2]", ReqPriorities = "[]" }, apiConnection);
            SettingsCustomizing page = wrapper.FindComponent<SettingsCustomizing>().Instance;
            ((Dictionary<WfTaskType, bool>)GetField(page, "taskTypesActiveDict"))[WfTaskType.generic] = true;

            await wrapper.InvokeAsync(() => UiRequestCoverageTest.InvokePrivateTask(typeof(SettingsCustomizing), page, "Save"));

            Assert.That(apiConnection.LastConfigItems.Single(item => item.Key == "reqAvailableTaskTypes").Value, Is.EqualTo("[1,2]"));
        }

        [Test]
        public async Task Save_RejectsAnInitialStateOutsideTheActivePhases()
        {
            await using BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            WorkflowCustomizingApiConn apiConnection = new();
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderCustomizing(context,
                new SimulatedGlobalConfig { ReqAvailableTaskTypes = "[]", ReqPriorities = "[]" }, apiConnection);
            SettingsCustomizing page = wrapper.FindComponent<SettingsCustomizing>().Instance;
            UiRequestWorkflowTest.SetMember(page, "selectedApiTicketInitialStateId", 777);

            await wrapper.InvokeAsync(() => UiRequestCoverageTest.InvokePrivateTask(typeof(SettingsCustomizing), page, "Save"));

            Assert.That(apiConnection.UpsertConfigCallCount, Is.Zero);
        }

        [TestCase("Save")]
        [TestCase("HandleAllowedChangesByApproverChanged", "{}")]
        [TestCase("HandleFlowIntegrationChanged", "{}")]
        [TestCase("HandleTimeObjectOriginSuffixesChanged", "{}")]
        [TestCase("HandleCreateRequestTaskSortConfigChanged", "{}")]
        public async Task SettingsCustomizing_ReportsChangesBeforeTheSettingsAreLoaded(string methodName, params object[] args)
        {
            SimulatedUserConfig userConfig = new();
            List<string> messages = [];
            SettingsCustomizing page = new();
            UiRequestWorkflowTest.SetMember(page, "userConfig", userConfig);
            UiRequestWorkflowTest.SetMember(page, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((_, title, _, _) => messages.Add(title)));

            await UiRequestCoverageTest.InvokePrivateTask(typeof(SettingsCustomizing), page, methodName, args);

            Assert.That(messages, Is.EqualTo(new List<string> { userConfig.GetText("change_default") }));
        }

        [TestCase("Save")]
        [TestCase("HandleAllowedChangesByApproverChanged", "{\"TicketFields\":[\"priority\"]}")]
        [TestCase("HandleFlowIntegrationChanged", "{\"changed\":true}")]
        [TestCase("HandleTimeObjectOriginSuffixesChanged", "{\"changed\":true}")]
        public async Task SettingsCustomizing_ReportsAFailingWrite(string methodName, params object[] args)
        {
            await using BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            WorkflowCustomizingApiConn apiConnection = new() { ThrowOnUpsertConfig = true };
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderCustomizing(context,
                new SimulatedGlobalConfig { ReqAvailableTaskTypes = "[]", ReqPriorities = "[]" }, apiConnection);
            SettingsCustomizing page = wrapper.FindComponent<SettingsCustomizing>().Instance;
            List<string> messages = [];
            UiRequestWorkflowTest.SetMember(page, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((_, title, _, _) => messages.Add(title)));
            if (methodName == "Save")
            {
                ((Dictionary<WfTaskType, bool>)GetField(page, "taskTypesActiveDict"))[WfTaskType.generic] = true;
            }

            await wrapper.InvokeAsync(() => UiRequestCoverageTest.InvokePrivateTask(typeof(SettingsCustomizing), page, methodName, args));

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.UpsertConfigCallCount, Is.EqualTo(1));
                Assert.That(messages, Is.EqualTo(new List<string> { new SimulatedUserConfig().GetText("change_default") }));
            });
        }

        [Test]
        public async Task SettingsCustomizing_RendersPlannerOwnerAndEditModeSettings()
        {
            await using BunitContext context = new();
            SimulatedGlobalConfig globalConfig = new()
            {
                ReqAvailableTaskTypes = "[]",
                ReqPriorities = "[]",
                ReqAllowOwnerChangesByPlanner = true,
                ReqPlannerEditMode = PlannerEditMode.PlanningView,
                ReqImplementerEditMode = ImplementerEditMode.CardView,
                ReqReviewerEditMode = ReviewerEditMode.ListView,
                ReqReviewFourEyes = true
            };

            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderCustomizing(context, globalConfig);

            wrapper.WaitForAssertion(() =>
            {
                IElement ownerCheckbox = wrapper.Find("#cbx_allow_owner_changes_by_planner");
                IElement plannerMode = wrapper.Find("#dropdown-sel_planning_edit_mode");
                IElement implementationMode = wrapper.Find("#dropdown-sel_implementation_edit_mode");
                IElement reviewMode = wrapper.Find("#dropdown-sel_review_edit_mode");
                IElement fourEyes = wrapper.Find("#cbx_review_four_eyes");

                Assert.Multiple(() =>
                {
                    Assert.That(ownerCheckbox.HasAttribute("checked"), Is.True);
                    Assert.That(plannerMode, Is.Not.Null);
                    Assert.That(implementationMode, Is.Not.Null);
                    // the list start is only offered next to a list view
                    Assert.That(wrapper.FindAll("#cbx_planning_list_with_request_tasks"), Is.Empty);
                    Assert.That(wrapper.FindAll("#cbx_implementation_list_with_request_tasks"), Is.Empty);
                    Assert.That(wrapper.FindAll("#cbx_review_list_with_request_tasks"), Has.Count.EqualTo(1));
                    Assert.That(reviewMode, Is.Not.Null);
                    Assert.That(fourEyes.HasAttribute("checked"), Is.True);
                    Assert.That(wrapper.Markup, Does.Contain("sel_approval_edit_mode"));
                });
            });
        }

        [Test]
        public async Task SettingsCustomizing_FiltersApiTicketInitialStatesToActivePhaseStates()
        {
            await using BunitContext context = new();
            WorkflowCustomizingApiConn apiConnection = new()
            {
                States =
                [
                    new() { Id = 0, Name = "draft" },
                    new() { Id = 17, Name = "requested" },
                    new() { Id = 50, Name = "approval" }
                ],
                WorkflowConfigurations =
                [
                    CreateWorkflowConfiguration("request-active",
                        CreateWorkflowConfigurationPhase(WorkflowPhases.request, true, 17, 18, 101),
                        CreateWorkflowConfigurationPhase(WorkflowPhases.approval, false, 50, 60, 102))
                ]
            };
            SimulatedGlobalConfig globalConfig = new()
            {
                ReqAvailableTaskTypes = "[]",
                ReqPriorities = "[]",
                ReqApiTicketInitialStateId = 50
            };
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<GlobalConfig>(globalConfig);
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddLocalization();
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<AuthenticationStateProvider>(new WorkflowCustomizingAuthStateProvider(Roles.Admin));

            IRenderedComponent<CascadingAuthenticationState> wrapper = context.Render<CascadingAuthenticationState>(parameters =>
                parameters.AddChildContent<SettingsCustomizing>());

            wrapper.WaitForAssertion(() =>
            {
                IRenderedComponent<SettingsCustomizing> settings = wrapper.FindComponent<SettingsCustomizing>();
                List<int> stateIds = (List<int>)GetField(settings.Instance, "stateIds");
                int? selectedStateId = (int?)GetField(settings.Instance, "selectedApiTicketInitialStateId");

                Assert.That(stateIds, Is.EqualTo(new List<int> { 17, 50 }));
                Assert.That(selectedStateId, Is.EqualTo(50));
            });
        }

        [Test]
        public void SettingsCustomizing_StateDisplayNameIncludesStateId()
        {
            SettingsCustomizing component = new();
            SimulatedUserConfig userConfig = new();
            List<WfState> states =
            [
                new WfState { Id = 17, Name = "requested" }
            ];

            SetMember(component, "userConfig", userConfig);
            SetMember(component, "states", states);
            MethodInfo stateDisplayName = GetPrivateMethod(typeof(SettingsCustomizing), "StateDisplayName");

            string defaultText = (string)stateDisplayName.Invoke(component, new List<object?> { null }.ToArray())!;
            string knownStateText = (string)stateDisplayName.Invoke(component, new List<object?> { 17 }.ToArray())!;
            string unknownStateText = (string)stateDisplayName.Invoke(component, new List<object?> { 99 }.ToArray())!;

            Assert.Multiple(() =>
            {
                Assert.That(defaultText, Is.EqualTo(userConfig.GetText("use_default")));
                Assert.That(knownStateText, Is.EqualTo("requested (17)"));
                Assert.That(unknownStateText, Is.EqualTo("99"));
            });
        }

        [Test]
        public async Task Save_PersistsReqConsiderBundling()
        {
            SettingsCustomizing component = new();
            WorkflowCustomizingApiConn apiConnection = new();
            SimulatedGlobalConfig globalConfig = new()
            {
                ReqAvailableTaskTypes = "[]",
                ReqPriorities = "[]",
                ReqConsiderBundling = false
            };
            SimulatedUserConfig userConfig = new();
            ConfigData editableConfig = await globalConfig.GetEditableConfig();
            editableConfig.ReqConsiderBundling = true;

            SetMember(component, "apiConnection", apiConnection);
            SetMember(component, "globalConfig", globalConfig);
            SetMember(component, "userConfig", userConfig);
            SetMember(component, "configData", editableConfig);
            SetMember(component, "taskTypesActiveDict", Enum.GetValues<WfTaskType>().ToDictionary(type => type, _ => false));
            SetMember(component, "prioList", new List<WfPriority>());

            Task saveTask = (Task)GetPrivateMethod(typeof(SettingsCustomizing), "Save").Invoke(component, [])!;
            await saveTask;

            Assert.That(apiConnection.UpsertConfigCallCount, Is.EqualTo(1));
            ConfigItem considerBundlingConfig = FindConfigItem(apiConnection.LastConfigItems, "reqConsiderBundling");
            Assert.That(considerBundlingConfig.Value, Is.EqualTo("True"));
        }

        [Test]
        public async Task HandleFlowIntegrationChanged_PersistsConfigImmediately()
        {
            SettingsCustomizing component = new();
            WorkflowCustomizingApiConn apiConnection = new();
            SimulatedGlobalConfig globalConfig = new()
            {
                ReqAvailableTaskTypes = "[]"
            };
            SimulatedUserConfig userConfig = new();
            ConfigData editableConfig = await globalConfig.GetEditableConfig();
            string newValue = new FlowIntegrationConfig
            {
                SelectObjects = FlowIntegrationObjectSelectionOptions.FromFlowDb,
                SelectServices = FlowIntegrationObjectSelectionOptions.Manually,
                SelectTimeObjects = FlowIntegrationObjectSelectionOptions.Both,
                TimeObjectPrecision = FlowIntegrationTimePrecisionOptions.Minutes
            }.ToConfigValue();

            SetMember(component, "apiConnection", apiConnection);
            SetMember(component, "globalConfig", globalConfig);
            SetMember(component, "userConfig", userConfig);
            SetMember(component, "configData", editableConfig);

            Task handlerTask = (Task)GetPrivateMethod(typeof(SettingsCustomizing), "HandleFlowIntegrationChanged")
                .Invoke(component, [newValue])!;
            await handlerTask;

            Assert.That(apiConnection.UpsertConfigCallCount, Is.EqualTo(1));
            Assert.That(apiConnection.LastConfigItems, Has.Count.EqualTo(1));
            Assert.That(apiConnection.LastConfigItems[0].Key, Is.EqualTo("reqFlowIntegration"));
            Assert.That(apiConnection.LastConfigItems[0].Value, Is.EqualTo(newValue));
            Assert.That(editableConfig.ReqFlowIntegration, Is.EqualTo(newValue));
        }

        [Test]
        public async Task HandleTimeObjectOriginSuffixesChanged_PersistsConfigImmediately()
        {
            SettingsCustomizing component = new();
            WorkflowCustomizingApiConn apiConnection = new();
            SimulatedGlobalConfig globalConfig = new() { ReqAvailableTaskTypes = "[]" };
            SimulatedUserConfig userConfig = new();
            ConfigData editableConfig = await globalConfig.GetEditableConfig();
            string newValue = "{\"requester\":\"_user\",\"approver\":\"_approver\"}";

            SetMember(component, "apiConnection", apiConnection);
            SetMember(component, "globalConfig", globalConfig);
            SetMember(component, "userConfig", userConfig);
            SetMember(component, "configData", editableConfig);

            Task handlerTask = (Task)GetPrivateMethod(typeof(SettingsCustomizing), "HandleTimeObjectOriginSuffixesChanged")
                .Invoke(component, [newValue])!;
            await handlerTask;

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.UpsertConfigCallCount, Is.EqualTo(1));
                Assert.That(apiConnection.LastConfigItems.Single().Key, Is.EqualTo("reqTimeObjectOriginSuffixes"));
                Assert.That(apiConnection.LastConfigItems.Single().Value, Is.EqualTo(newValue));
                Assert.That(editableConfig.ReqTimeObjectOriginSuffixes, Is.EqualTo(newValue));
            });
        }

        [Test]
        public async Task HandleCreateRequestTaskSortConfigChanged_UpdatesLocalStateOnly()
        {
            SettingsCustomizing component = new();
            WorkflowCustomizingApiConn apiConnection = new();
            SimulatedGlobalConfig globalConfig = new()
            {
                ReqAvailableTaskTypes = "[]",
                ReqPriorities = "[]",
                ReqCreateRequestTaskSortConfig = new CreateRequestTaskSortConfig
                {
                    GroupCreatePriority = 99,
                    GroupModifyAddPriority = 98,
                    AccessPriority = 97,
                    RuleModifyPriority = 96,
                    RuleDeletePriority = 95,
                    GroupModifyRemovePriority = 94,
                    GroupDeletePriority = 93,
                    AllowTaskSplit = false
                }.ToConfigValue()
            };
            SimulatedUserConfig userConfig = new();
            ConfigData editableConfig = await globalConfig.GetEditableConfig();
            CreateRequestTaskSortConfig newConfig = new()
            {
                GroupCreatePriority = 6,
                GroupModifyAddPriority = 5,
                AccessPriority = 4,
                RuleModifyPriority = 3,
                RuleDeletePriority = 2,
                GroupModifyRemovePriority = 1,
                GroupDeletePriority = 0,
                AllowTaskSplit = false
            };

            SetMember(component, "apiConnection", apiConnection);
            SetMember(component, "globalConfig", globalConfig);
            SetMember(component, "userConfig", userConfig);
            SetMember(component, "configData", editableConfig);

            Task handlerTask = (Task)GetPrivateMethod(typeof(SettingsCustomizing), "HandleCreateRequestTaskSortConfigChanged")
                .Invoke(component, [newConfig.ToConfigValue()])!;
            await handlerTask;

            Assert.That(apiConnection.UpsertConfigCallCount, Is.EqualTo(0));
            Assert.That(editableConfig.ReqCreateRequestTaskSortConfig, Is.EqualTo(newConfig.ToConfigValue()));
        }

        [Test]
        public async Task SettingsCustomizing_ShowsTaskSortConfigTooltipAndOpensPopup()
        {
            await using BunitContext context = new();
            WorkflowCustomizingApiConn apiConnection = new();
            SimulatedUserConfig userConfig = new();
            SimulatedGlobalConfig globalConfig = new()
            {
                ReqAvailableTaskTypes = "[]",
                ReqPriorities = "[]",
                ReqCreateRequestTaskSortConfig = new CreateRequestTaskSortConfig().ToConfigValue()
            };

            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<GlobalConfig>(globalConfig);
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddLocalization();
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<AuthenticationStateProvider>(new WorkflowCustomizingAuthStateProvider(Roles.Admin));

            IRenderedComponent<CascadingAuthenticationState> wrapper = context.Render<CascadingAuthenticationState>(parameters =>
                parameters.AddChildContent<SettingsCustomizing>());

            wrapper.WaitForAssertion(() =>
            {
                IRenderedComponent<SettingsCustomizing> settings = wrapper.FindComponent<SettingsCustomizing>();
                string sortLabelText = userConfig.GetText("reqCreateRequestTaskSortConfig");
                List<AngleSharp.Dom.IElement> sortLabels = [.. settings.FindAll("label")];
                AngleSharp.Dom.IElement sortLabel = FindElementByText(sortLabels, sortLabelText);
                Assert.That(GetTooltip(sortLabel), Is.EqualTo(userConfig.PureLine("C9034")));
                string bundledTasksLabelText = userConfig.GetText("reqDisplayBundledTasksAsOne");
                AngleSharp.Dom.IElement bundledTasksLabel = FindElementByText(sortLabels, bundledTasksLabelText);
                Assert.That(GetTooltip(bundledTasksLabel), Is.EqualTo(userConfig.PureLine("H5579c")));
                IRenderedComponent<CreateRequestTaskSortConfigPopup> popup = settings.FindComponent<CreateRequestTaskSortConfigPopup>();
                Assert.That(popup.Instance.Display, Is.False);
            });

            IRenderedComponent<SettingsCustomizing> settingsComponent = wrapper.FindComponent<SettingsCustomizing>();
            string expectedLabelText = userConfig.GetText("reqCreateRequestTaskSortConfig");
            List<AngleSharp.Dom.IElement> labels = [.. settingsComponent.FindAll("label")];
            AngleSharp.Dom.IElement label = FindElementByText(labels, expectedLabelText);
            FindRowButton(label).Click();

            wrapper.WaitForAssertion(() =>
            {
                IRenderedComponent<CreateRequestTaskSortConfigPopup> popup = settingsComponent.FindComponent<CreateRequestTaskSortConfigPopup>();
                Assert.That(popup.Instance.Display, Is.True);
                Assert.That(popup.Markup, Does.Contain(userConfig.GetText("allow_task_split")));
                Assert.That(popup.Markup, Does.Contain(userConfig.PureLine("C9033")));
            });
        }

        /// <summary>
        /// Renders the customizing settings with the list view selected for planning and review, the card view for the
        /// implementation and the classic mode for the approval.
        /// </summary>
        private static IRenderedComponent<CascadingAuthenticationState> RenderCustomizingWithListViews(BunitContext context,
            WorkflowCustomizingApiConn apiConnection, SimulatedUserConfig userConfig)
        {
            SimulatedGlobalConfig globalConfig = new()
            {
                ReqAvailableTaskTypes = "[]",
                ReqPriorities = "[]",
                ReqApprovalEditMode = ApprovalEditMode.Classic,
                ReqPlannerEditMode = PlannerEditMode.ListView,
                ReqImplementerEditMode = ImplementerEditMode.CardView,
                ReqReviewerEditMode = ReviewerEditMode.ListView
            };

            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<GlobalConfig>(globalConfig);
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddLocalization();
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<AuthenticationStateProvider>(new WorkflowCustomizingAuthStateProvider(Roles.Admin));

            return context.Render<CascadingAuthenticationState>(parameters => parameters.AddChildContent<SettingsCustomizing>());
        }

        [Test]
        public async Task SettingsCustomizing_OffersTheTaskListColumnsOfThePhasesWithListView()
        {
            await using BunitContext context = new();
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderCustomizingWithListViews(context, new WorkflowCustomizingApiConn(),
                new SimulatedUserConfig());

            List<string?> phases = [];
            wrapper.WaitForAssertion(() =>
            {
                IRenderedComponent<SettingsCustomizing> settings = wrapper.FindComponent<SettingsCustomizing>();
                phases = [.. settings.FindAll("button.task-list-columns-edit").Select(button => button.GetAttribute("data-phase"))];
                Assert.That(phases, Is.EqualTo(new List<string?> { nameof(WorkflowPhases.planning), nameof(WorkflowPhases.review) }));
                Assert.That(settings.FindComponent<TaskListColumnsConfigPopup>().Instance.Display, Is.False);
            });

            wrapper.Find($"button.task-list-columns-edit[data-phase={nameof(WorkflowPhases.review)}]").Click();

            wrapper.WaitForAssertion(() =>
            {
                IRenderedComponent<TaskListColumnsConfigPopup> popup = wrapper.FindComponent<TaskListColumnsConfigPopup>();
                Assert.That(popup.Instance.Display, Is.True);
                Assert.That(popup.Instance.Phase, Is.EqualTo(WorkflowPhases.review));
                Assert.That(popup.FindAll(".task-list-columns-config-row"), Is.Not.Empty);
            });
        }

        [Test]
        public async Task SettingsCustomizing_TakesOverTheTaskListColumnsSavedInThePopup()
        {
            await using BunitContext context = new();
            WorkflowCustomizingApiConn apiConnection = new();
            SimulatedUserConfig userConfig = new();
            userConfig.User.Roles = [Roles.Admin];
            // admins also see the authorized parts of the page, which check the roles with the authorization service
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderCustomizingWithListViews(context, apiConnection, userConfig);
            wrapper.WaitForAssertion(() =>
                Assert.That(wrapper.FindAll($"button.task-list-columns-edit[data-phase={nameof(WorkflowPhases.planning)}]"), Has.Count.EqualTo(1)));

            wrapper.Find($"button.task-list-columns-edit[data-phase={nameof(WorkflowPhases.planning)}]").Click();
            wrapper.WaitForAssertion(() => Assert.That(wrapper.FindComponent<TaskListColumnsConfigPopup>().Instance.Display, Is.True));
            wrapper.FindComponent<TaskListColumnsConfigPopup>().Find("button.btn.btn-primary").Click();

            wrapper.WaitForAssertion(() =>
            {
                string? savedValue = apiConnection.LastConfigItems.Single(item => item.Key == "reqTaskListColumns").Value;
                ConfigData? configData = UiRequestWorkflowTest.GetMember<ConfigData?>(wrapper.FindComponent<SettingsCustomizing>().Instance, "configData");
                Assert.That(configData, Is.Not.Null);
                Assert.That(configData!.ReqTaskListColumns, Is.EqualTo(savedValue));
                Assert.That(TaskListColumnConfig.Parse(savedValue).Phases.Keys, Is.EquivalentTo(new[] { nameof(WorkflowPhases.planning) }));
                Assert.That(wrapper.FindComponent<TaskListColumnsConfigPopup>().Instance.Display, Is.False);
            });
        }

        [Test]
        public async Task SettingsCustomizing_DisablesTaskSortSaveForAuditor()
        {
            await using BunitContext context = new();
            WorkflowCustomizingApiConn apiConnection = new();
            SimulatedUserConfig userConfig = new();
            userConfig.User.Roles = [Roles.Auditor];
            SimulatedGlobalConfig globalConfig = new()
            {
                ReqAvailableTaskTypes = "[]",
                ReqPriorities = "[]",
                ReqCreateRequestTaskSortConfig = new CreateRequestTaskSortConfig().ToConfigValue()
            };

            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<GlobalConfig>(globalConfig);
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddLocalization();
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<AuthenticationStateProvider>(new WorkflowCustomizingAuthStateProvider(Roles.Auditor));

            IRenderedComponent<CascadingAuthenticationState> wrapper = context.Render<CascadingAuthenticationState>(parameters =>
                parameters.AddChildContent<SettingsCustomizing>());

            wrapper.WaitForAssertion(() =>
            {
                IRenderedComponent<SettingsCustomizing> settings = wrapper.FindComponent<SettingsCustomizing>();
                string sortLabelText = userConfig.GetText("reqCreateRequestTaskSortConfig");
                List<AngleSharp.Dom.IElement> sortLabels = [.. settings.FindAll("label")];
                AngleSharp.Dom.IElement sortLabel = FindElementByText(sortLabels, sortLabelText);
                FindRowButton(sortLabel).Click();
            });

            IRenderedComponent<CreateRequestTaskSortConfigPopup> popup = wrapper.FindComponent<CreateRequestTaskSortConfigPopup>();
            AngleSharp.Dom.IElement saveButton = popup.Find("button.btn.btn-primary");

            Assert.Multiple(() =>
            {
                Assert.That(saveButton.HasAttribute("disabled"), Is.True);
                saveButton.Click();
                Assert.That(apiConnection.UpsertConfigCallCount, Is.EqualTo(0));
            });
        }

        [Test]
        public async Task CreateRequestTaskSortConfigPopup_RendersRowsAndAllowSplitTooltip()
        {
            await using BunitContext context = new();
            SimulatedUserConfig userConfig = new();
            WorkflowCustomizingApiConn apiConnection = new();
            SimulatedGlobalConfig globalConfig = new()
            {
                ReqAvailableTaskTypes = "[]",
                ReqPriorities = "[]",
                ReqCreateRequestTaskSortConfig = new CreateRequestTaskSortConfig().ToConfigValue()
            };

            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<GlobalConfig>(globalConfig);
            context.Services.AddSingleton<DomEventService>();

            IRenderedComponent<CreateRequestTaskSortConfigPopup> popup = context.Render<CreateRequestTaskSortConfigPopup>(parameters => parameters
                .Add(p => p.Display, true)
                .Add(p => p.ConfigValue, new CreateRequestTaskSortConfig().ToConfigValue()));

            List<AngleSharp.Dom.IElement> rows = [.. popup.FindAll(".form-group.row.py-2.align-items-center")];
            List<AngleSharp.Dom.IElement> allRows = [.. popup.FindAll("div.form-group.row.mt-2")];
            AngleSharp.Dom.IElement allowSplitRow = FindElementByText(allRows, userConfig.GetText("allow_task_split"));

            Assert.Multiple(() =>
            {
                Assert.That(rows, Has.Count.EqualTo(7));
                Assert.That(rows[0].TextContent, Does.Contain(userConfig.GetText("create_group")));
                Assert.That(rows[1].TextContent, Does.Contain(userConfig.GetText("group_modify") + userConfig.GetText("add_members")));
                Assert.That(rows[6].TextContent, Does.Contain(userConfig.GetText("delete_group")));
                Assert.That(allowSplitRow.GetAttribute("title"), Is.EqualTo(userConfig.PureLine("C9033")));
                Assert.That(allowSplitRow.QuerySelector("input[type=checkbox]")!.HasAttribute("checked"), Is.True);
            });
        }

        [Test]
        public async Task CreateRequestTaskSortConfigPopup_ReordersAndSavesUpdatedPriorities()
        {
            await using BunitContext context = new();
            SimulatedUserConfig userConfig = new();
            userConfig.User.Roles = [Roles.Admin];
            WorkflowCustomizingApiConn apiConnection = new()
            {
                States = [new WfState { Id = 0, Name = "draft" }]
            };
            SimulatedGlobalConfig globalConfig = new()
            {
                ReqAvailableTaskTypes = "[]",
                ReqPriorities = "[]",
                ReqCreateRequestTaskSortConfig = new CreateRequestTaskSortConfig().ToConfigValue()
            };
            bool display = true;
            string? savedValue = null;

            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<GlobalConfig>(globalConfig);
            context.Services.AddSingleton<DomEventService>();

            IRenderedComponent<CreateRequestTaskSortConfigPopup> popup = context.Render<CreateRequestTaskSortConfigPopup>(parameters => parameters
                .Add(p => p.Display, true)
                .Add(p => p.DisplayChanged, EventCallback.Factory.Create<bool>(this, value => display = value))
                .Add(p => p.ConfigValue, new CreateRequestTaskSortConfig().ToConfigValue())
                .Add(p => p.ConfigValueChanged, EventCallback.Factory.Create<string>(this, value => savedValue = value)));

            RowDragSimulation.DragRow(() => popup.FindAll(".form-group.row.py-2.align-items-center"), 0, 1);

            popup.WaitForAssertion(() =>
            {
                Assert.That(popup.FindAll(".form-group.row.py-2.align-items-center")[0].TextContent,
                    Does.Contain(userConfig.GetText("group_modify") + userConfig.GetText("add_members")));
            });

            popup.Find("button.btn.btn-primary").Click();

            CreateRequestTaskSortConfig saved = CreateRequestTaskSortConfig.Parse(savedValue);
            Assert.Multiple(() =>
            {
                Assert.That(display, Is.False);
                Assert.That(apiConnection.UpsertConfigCallCount, Is.EqualTo(1));
                Assert.That(FindConfigItem(apiConnection.LastConfigItems, "reqCreateRequestTaskSortConfig").Value, Is.EqualTo(savedValue));
                Assert.That(saved.GroupModifyAddPriority, Is.EqualTo(0));
                Assert.That(saved.GroupCreatePriority, Is.EqualTo(1));
                Assert.That(saved.AccessPriority, Is.EqualTo(2));
                Assert.That(saved.RuleModifyPriority, Is.EqualTo(3));
                Assert.That(saved.RuleDeletePriority, Is.EqualTo(4));
                Assert.That(saved.GroupModifyRemovePriority, Is.EqualTo(5));
                Assert.That(saved.GroupDeletePriority, Is.EqualTo(6));
                Assert.That(saved.AllowTaskSplit, Is.True);
            });
        }

        [Test]
        public async Task CreateRequestTaskSortConfigPopup_CancelClosesWithoutSaving()
        {
            await using BunitContext context = new();
            SimulatedUserConfig userConfig = new();
            WorkflowCustomizingApiConn apiConnection = new();
            SimulatedGlobalConfig globalConfig = new()
            {
                ReqAvailableTaskTypes = "[]",
                ReqPriorities = "[]",
                ReqCreateRequestTaskSortConfig = new CreateRequestTaskSortConfig().ToConfigValue()
            };
            bool display = true;
            bool configChangedCalled = false;

            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<GlobalConfig>(globalConfig);
            context.Services.AddSingleton<DomEventService>();

            IRenderedComponent<CreateRequestTaskSortConfigPopup> popup = context.Render<CreateRequestTaskSortConfigPopup>(parameters => parameters
                .Add(p => p.Display, true)
                .Add(p => p.DisplayChanged, EventCallback.Factory.Create<bool>(this, value => display = value))
                .Add(p => p.ConfigValue, new CreateRequestTaskSortConfig().ToConfigValue())
                .Add(p => p.ConfigValueChanged, EventCallback.Factory.Create<string>(this, _ => configChangedCalled = true)));

            List<AngleSharp.Dom.IElement> buttonGroups = [.. popup.FindAll(".btn-group")];
            List<AngleSharp.Dom.IElement> buttons = [.. buttonGroups[^1].QuerySelectorAll("button")];
            buttons[^1].Click();

            Assert.Multiple(() =>
            {
                Assert.That(display, Is.False);
                Assert.That(configChangedCalled, Is.False);
            });
        }

        [Test]
        public async Task CreateRequestTaskSortConfigPopup_AllowsAccessBeforeCreateGroup()
        {
            await using BunitContext context = new();
            SimulatedUserConfig userConfig = new();
            userConfig.User.Roles = [Roles.Admin];
            WorkflowCustomizingApiConn apiConnection = new();
            SimulatedGlobalConfig globalConfig = new()
            {
                ReqAvailableTaskTypes = "[]",
                ReqPriorities = "[]",
                ReqCreateRequestTaskSortConfig = new CreateRequestTaskSortConfig
                {
                    GroupCreatePriority = 99,
                    GroupModifyAddPriority = 98,
                    AccessPriority = 97,
                    RuleModifyPriority = 96,
                    RuleDeletePriority = 95,
                    GroupModifyRemovePriority = 94,
                    GroupDeletePriority = 93,
                    AllowTaskSplit = false
                }.ToConfigValue()
            };
            CreateRequestTaskSortConfig invalidSortConfig = new()
            {
                AccessPriority = 0,
                GroupCreatePriority = 1,
                GroupModifyAddPriority = 2,
                RuleModifyPriority = 3,
                RuleDeletePriority = 4,
                GroupModifyRemovePriority = 5,
                GroupDeletePriority = 6,
                AllowTaskSplit = true
            };
            bool display = true;
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<GlobalConfig>(globalConfig);
            context.Services.AddSingleton<DomEventService>();

            IRenderedComponent<CreateRequestTaskSortConfigPopup> popup = context.Render<CreateRequestTaskSortConfigPopup>(parameters => parameters
                .Add(p => p.Display, true)
                .Add(p => p.DisplayChanged, EventCallback.Factory.Create<bool>(this, value => display = value))
                .Add(p => p.ConfigValue, invalidSortConfig.ToConfigValue()));

            popup.Find("button.btn.btn-primary").Click();

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.UpsertConfigCallCount, Is.EqualTo(1));
                Assert.That(display, Is.False);
            });

            CreateRequestTaskSortConfig saved = CreateRequestTaskSortConfig.Parse(
                FindConfigItem(apiConnection.LastConfigItems, "reqCreateRequestTaskSortConfig").Value);
            Assert.That(saved.AccessPriority, Is.EqualTo(0));
        }

        [Test]
        public async Task CreateRequestTaskSortConfigPopup_ShowsErrorWhenSavingFails()
        {
            await using BunitContext context = new();
            SimulatedUserConfig userConfig = new();
            userConfig.User.Roles = [Roles.Admin];
            WorkflowCustomizingApiConn apiConnection = new()
            {
                ThrowOnUpsertConfig = true
            };
            SimulatedGlobalConfig globalConfig = new()
            {
                ReqAvailableTaskTypes = "[]",
                ReqPriorities = "[]",
                ReqCreateRequestTaskSortConfig = new CreateRequestTaskSortConfig
                {
                    GroupCreatePriority = 99,
                    GroupModifyAddPriority = 98,
                    AccessPriority = 97,
                    RuleModifyPriority = 96,
                    RuleDeletePriority = 95,
                    GroupModifyRemovePriority = 94,
                    GroupDeletePriority = 93,
                    AllowTaskSplit = false
                }.ToConfigValue()
            };
            bool display = true;
            string? savedValue = null;
            Exception? displayedException = null;

            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<GlobalConfig>(globalConfig);
            context.Services.AddSingleton<DomEventService>();

            IRenderedComponent<CreateRequestTaskSortConfigPopup> popup = context.Render<CreateRequestTaskSortConfigPopup>(parameters => parameters
                .Add(p => p.Display, true)
                .Add(p => p.DisplayChanged, EventCallback.Factory.Create<bool>(this, value => display = value))
                .Add(p => p.ConfigValue, new CreateRequestTaskSortConfig().ToConfigValue())
                .Add(p => p.ConfigValueChanged, EventCallback.Factory.Create<string>(this, value => savedValue = value))
                .Add(p => p.DisplayMessageInUi, (Exception? exception, string _, string __, bool ___) => displayedException = exception));

            popup.Find("button.btn.btn-primary").Click();

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.UpsertConfigCallCount, Is.EqualTo(1));
                Assert.That(display, Is.True);
                Assert.That(savedValue, Is.Null);
                Assert.That(displayedException, Is.Not.Null);
                Assert.That(displayedException!.Message, Does.Contain("upsert failed"));
            });
        }

        [Test]
        public async Task CreateRequestTaskSortConfigPopup_DraggedRowMovesAndKeepsSavedOrder()
        {
            await using BunitContext context = new();
            SimulatedUserConfig userConfig = new();
            userConfig.User.Roles = [Roles.Admin];
            WorkflowCustomizingApiConn apiConnection = new()
            {
                States = [new WfState { Id = 0, Name = "draft" }]
            };
            SimulatedGlobalConfig globalConfig = new()
            {
                ReqAvailableTaskTypes = "[]",
                ReqPriorities = "[]",
                ReqCreateRequestTaskSortConfig = new CreateRequestTaskSortConfig().ToConfigValue()
            };
            string? savedValue = null;

            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<GlobalConfig>(globalConfig);
            context.Services.AddSingleton<DomEventService>();

            IRenderedComponent<CreateRequestTaskSortConfigPopup> popup = context.Render<CreateRequestTaskSortConfigPopup>(parameters => parameters
                .Add(p => p.Display, true)
                .Add(p => p.ConfigValue, new CreateRequestTaskSortConfig().ToConfigValue())
                .Add(p => p.ConfigValueChanged, EventCallback.Factory.Create<string>(this, value => savedValue = value)));

            RowDragSimulation.DragRow(() => popup.FindAll(".form-group.row.py-2.align-items-center"), 1, 0);

            popup.WaitForAssertion(() =>
            {
                List<AngleSharp.Dom.IElement> rows = [.. popup.FindAll(".form-group.row.py-2.align-items-center")];
                Assert.That(rows[0].TextContent, Does.Contain(userConfig.GetText("group_modify") + userConfig.GetText("add_members")));
                Assert.That(rows[1].TextContent, Does.Contain(userConfig.GetText("create_group")));
            });

            popup.Find("button.btn.btn-primary").Click();

            CreateRequestTaskSortConfig saved = CreateRequestTaskSortConfig.Parse(savedValue);
            Assert.That(saved.GroupModifyAddPriority, Is.EqualTo(0));
            Assert.That(apiConnection.UpsertConfigCallCount, Is.EqualTo(1));
            Assert.That(FindConfigItem(apiConnection.LastConfigItems, "reqCreateRequestTaskSortConfig").Value, Is.EqualTo(savedValue));
        }

        [Test]
        public async Task CreateRequestTaskSortConfigPopup_UsesConfiguredPriorityOrder()
        {
            await using BunitContext context = new();
            SimulatedUserConfig userConfig = new();
            WorkflowCustomizingApiConn apiConnection = new();
            SimulatedGlobalConfig globalConfig = new()
            {
                ReqAvailableTaskTypes = "[]",
                ReqPriorities = "[]",
                ReqCreateRequestTaskSortConfig = new CreateRequestTaskSortConfig().ToConfigValue()
            };
            CreateRequestTaskSortConfig sortConfig = new()
            {
                GroupCreatePriority = 60,
                GroupModifyAddPriority = 10,
                AccessPriority = 40,
                RuleModifyPriority = 20,
                RuleDeletePriority = 30,
                GroupModifyRemovePriority = 50,
                GroupDeletePriority = 0,
                AllowTaskSplit = true
            };

            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<GlobalConfig>(globalConfig);
            context.Services.AddSingleton<DomEventService>();

            IRenderedComponent<CreateRequestTaskSortConfigPopup> popup = context.Render<CreateRequestTaskSortConfigPopup>(parameters => parameters
                .Add(p => p.Display, true)
                .Add(p => p.ConfigValue, sortConfig.ToConfigValue()));

            List<AngleSharp.Dom.IElement> rows = [.. popup.FindAll(".form-group.row.py-2.align-items-center")];

            Assert.Multiple(() =>
            {
                Assert.That(rows[0].TextContent, Does.Contain(userConfig.GetText("group_delete")));
                Assert.That(rows[1].TextContent, Does.Contain(userConfig.GetText("group_modify") + userConfig.GetText("add_members")));
                Assert.That(rows[2].TextContent, Does.Contain(userConfig.GetText("modify_rule")));
                Assert.That(rows[3].TextContent, Does.Contain(userConfig.GetText("remove_rule")));
                Assert.That(rows[4].TextContent, Does.Contain(userConfig.GetText("access")));
                Assert.That(rows[5].TextContent, Does.Contain(userConfig.GetText("group_modify") + userConfig.GetText("remove_members")));
                Assert.That(rows[6].TextContent, Does.Contain(userConfig.GetText("create_group")));
            });
        }

        [Test]
        public async Task SettingsCustomizing_RendersFlowIntegrationButtonAndPassesConfig()
        {
            await using BunitContext context = new();
            WorkflowCustomizingApiConn apiConnection = new();
            string configValue = new FlowIntegrationConfig
            {
                SelectObjects = FlowIntegrationObjectSelectionOptions.Manually,
                SelectServices = FlowIntegrationObjectSelectionOptions.FromFlowDb,
                SelectTimeObjects = FlowIntegrationObjectSelectionOptions.FromFlowDb,
                TimeObjectPrecision = FlowIntegrationTimePrecisionOptions.Hours
            }.ToConfigValue();
            SimulatedGlobalConfig globalConfig = new()
            {
                ReqAvailableTaskTypes = "[]",
                ReqPriorities = "[]",
                ReqFlowIntegration = configValue
            };
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<GlobalConfig>(globalConfig);
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddLocalization();
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<AuthenticationStateProvider>(new WorkflowCustomizingAuthStateProvider(Roles.Admin));

            IRenderedComponent<CascadingAuthenticationState> wrapper = context.Render<CascadingAuthenticationState>(parameters =>
                parameters.AddChildContent<SettingsCustomizing>());

            wrapper.WaitForAssertion(() =>
            {
                IRenderedComponent<SettingsCustomizing> settings = wrapper.FindComponent<SettingsCustomizing>();
                IRenderedComponent<FlowIntegration> flowIntegration = settings.FindComponent<FlowIntegration>();
                Assert.That(settings.Markup, Does.Contain("flow_integration"));
                Assert.That(settings.Markup, Does.Contain("cbx_visibility_based"));
                Assert.That(settings.Markup, Does.Contain("cbx_consider_bundling"));
                Assert.That(settings.Markup, Does.Contain("cbx_show_ticket_requester"));
                Assert.That(settings.Markup, Does.Contain("cbx_show_ticket_priority"));
                Assert.That(settings.Markup, Does.Contain("cbx_show_ticket_deadline"));
                Assert.That(settings.Markup, Does.Contain("cbx_show_ticket_reason"));
                Assert.That(settings.Markup, Does.Contain("cbx_show_ticket_comments"));
                Assert.That(flowIntegration.Instance.ConfigValue, Is.EqualTo(configValue));
            });
        }

        [Test]
        public async Task FlowIntegration_LoadsConfigIntoFiveDropdowns()
        {
            await using BunitContext context = new();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());
            context.Services.AddSingleton<DomEventService>();
            string configValue = new FlowIntegrationConfig
            {
                SelectObjects = FlowIntegrationObjectSelectionOptions.FromFlowDb,
                SelectServices = FlowIntegrationObjectSelectionOptions.Manually,
                SelectTimeObjects = FlowIntegrationObjectSelectionOptions.Both,
                TimeObjectPrecision = FlowIntegrationTimePrecisionOptions.Minutes,
                TimeObjectBounds = FlowIntegrationTimeObjectBoundsOptions.EndOnly
            }.ToConfigValue();

            IRenderedComponent<FlowIntegration> component = context.Render<FlowIntegration>(parameters => parameters
                .Add(p => p.Display, true)
                .Add(p => p.ConfigValue, configValue));

            List<IRenderedComponent<Dropdown<string>>> dropdowns = [.. component.FindComponents<Dropdown<string>>()];

            Assert.Multiple(() =>
            {
                Assert.That(dropdowns, Has.Count.EqualTo(5));
                Assert.That(dropdowns[0].Instance.SelectedElement, Is.EqualTo(FlowIntegrationObjectSelectionOptions.FromFlowDb));
                Assert.That(dropdowns[1].Instance.SelectedElement, Is.EqualTo(FlowIntegrationObjectSelectionOptions.Manually));
                Assert.That(dropdowns[2].Instance.SelectedElement, Is.EqualTo(FlowIntegrationObjectSelectionOptions.Both));
                Assert.That(dropdowns[3].Instance.SelectedElement, Is.EqualTo(FlowIntegrationTimePrecisionOptions.Minutes));
                Assert.That(dropdowns[0].Instance.ElementToString(FlowIntegrationObjectSelectionOptions.FromFlowDb), Is.EqualTo("from Flow DB"));
                Assert.That(dropdowns[3].Instance.ElementToString(FlowIntegrationTimePrecisionOptions.Hours), Is.EqualTo("hours"));
                Assert.That(dropdowns[4].Instance.SelectedElement, Is.EqualTo(FlowIntegrationTimeObjectBoundsOptions.EndOnly));
                Assert.That(dropdowns[4].Instance.Elements, Is.EqualTo(FlowIntegrationTimeObjectBoundsOptions.All));
            });
        }

        [Test]
        public async Task FlowIntegration_SaveEmitsSerializedConfigAndCloses()
        {
            await using BunitContext context = new();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());
            context.Services.AddSingleton<DomEventService>();
            string? savedValue = null;
            bool display = true;
            FlowIntegrationConfig changedConfig = new()
            {
                SelectObjects = FlowIntegrationObjectSelectionOptions.Manually,
                SelectServices = FlowIntegrationObjectSelectionOptions.FromFlowDb,
                SelectTimeObjects = FlowIntegrationObjectSelectionOptions.FromFlowDb,
                TimeObjectPrecision = FlowIntegrationTimePrecisionOptions.Hours
            };

            IRenderedComponent<FlowIntegration> component = context.Render<FlowIntegration>(parameters => parameters
                .Add(p => p.Display, display)
                .Add(p => p.DisplayChanged, EventCallback.Factory.Create<bool>(this, value => display = value))
                .Add(p => p.ConfigValue, new FlowIntegrationConfig().ToConfigValue())
                .Add(p => p.ConfigValueChanged, EventCallback.Factory.Create<string>(this, value => savedValue = value)));

            SetMember(component.Instance, "actConfig", changedConfig);
            component.Find("button.btn-primary").Click();

            FlowIntegrationConfig savedConfig = FlowIntegrationConfig.Parse(savedValue);
            Assert.Multiple(() =>
            {
                Assert.That(display, Is.False);
                Assert.That(savedConfig.SelectObjects, Is.EqualTo(FlowIntegrationObjectSelectionOptions.Manually));
                Assert.That(savedConfig.SelectServices, Is.EqualTo(FlowIntegrationObjectSelectionOptions.FromFlowDb));
                Assert.That(savedConfig.SelectTimeObjects, Is.EqualTo(FlowIntegrationObjectSelectionOptions.FromFlowDb));
                Assert.That(savedConfig.TimeObjectPrecision, Is.EqualTo(FlowIntegrationTimePrecisionOptions.Hours));
            });
        }

        private sealed class WorkflowCustomizingApiConn : SimulatedApiConnection
        {
            public int UpsertConfigCallCount { get; private set; }
            public List<ConfigItem> LastConfigItems { get; private set; } = [];
            public List<WfState> States { get; set; } = [new WfState { Id = 0, Name = "draft" }];
            public bool ThrowOnUpsertConfig { get; set; } = false;
            public bool ThrowOnGetStates { get; set; }
            public List<PathAnalysisAlgorithm> PathAnalysisAlgorithms { get; set; } =
            [
                // ordered by name like the query
                new() { Id = GlobalConst.kPathAnalysisAlgorithmForEachDevice, Name = "For each device" },
                new() { Id = GlobalConst.kPathAnalysisAlgorithmNetworkZoneTree, Name = kNetworkZoneTreeAlgorithmName },
                new() { Id = GlobalConst.kPathAnalysisAlgorithmNone, Name = kNoneAlgorithmName },
                new() { Id = GlobalConst.kPathAnalysisAlgorithmFirstDevice, Name = "First device (if available)" }
            ];
            public List<WorkflowConfiguration> WorkflowConfigurations { get; set; } =
            [
                new()
                {
                    Id = 1,
                    Name = "default",
                    Phases =
                    [
                        new()
                        {
                            TaskType = WfTaskType.master.ToString(),
                            Phase = WorkflowPhases.request.ToString(),
                            PhaseMatrix = new StateMatrixPhase
                            {
                                Id = 11,
                                Name = "request",
                                Phase = WorkflowPhases.request.ToString(),
                                Active = true,
                                LowestInputState = 0,
                                LowestStartState = 0,
                                LowestEndState = 0
                            }
                        }
                    ]
                }
            ];

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, FWO.Api.Client.QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == RequestQueries.getStates && ThrowOnGetStates)
                {
                    throw new InvalidOperationException("states not available");
                }
                if (query == RequestQueries.getStates && typeof(QueryResponseType) == typeof(List<WfState>))
                {
                    return Task.FromResult((QueryResponseType)(object)States);
                }

                if (query == RequestQueries.getActiveStateMatrixConfiguration && typeof(QueryResponseType) == typeof(List<WorkflowConfiguration>))
                {
                    return Task.FromResult((QueryResponseType)(object)WorkflowConfigurations);
                }

                if (query == PathAnalysisQueries.getPathAnalysisAlgorithms && typeof(QueryResponseType) == typeof(List<PathAnalysisAlgorithm>))
                {
                    return Task.FromResult((QueryResponseType)(object)PathAnalysisAlgorithms);
                }

                if (query == ConfigQueries.upsertConfigItems)
                {
                    UpsertConfigCallCount++;
                    if (ThrowOnUpsertConfig)
                    {
                        return Task.FromException<QueryResponseType>(new InvalidOperationException("upsert failed"));
                    }

                    PropertyInfo configItemsProperty = variables?.GetType().GetProperty("config_items")
                        ?? throw new MissingFieldException("config_items");
                    LastConfigItems = ((IEnumerable<ConfigItem>)configItemsProperty.GetValue(variables)!).ToList();
                    return Task.FromResult((QueryResponseType)(object)new object());
                }

                throw new NotImplementedException();
            }
        }

        private static object GetField(object instance, string memberName)
        {
            Type type = instance.GetType();
            FieldInfo? field = type.GetField(memberName, BindingFlags.NonPublic | BindingFlags.Instance);
            if (field != null)
            {
                return field.GetValue(instance)!;
            }

            PropertyInfo? property = type.GetProperty(memberName, BindingFlags.NonPublic | BindingFlags.Instance);
            if (property != null)
            {
                return property.GetValue(instance)!;
            }

            throw new MissingFieldException(type.FullName, memberName);
        }

        private static WorkflowConfiguration CreateWorkflowConfiguration(string name, params WorkflowConfigurationPhase[] phases)
        {
            return new WorkflowConfiguration
            {
                Id = 1,
                Name = name,
                Phases = phases.ToList()
            };
        }

        private static WorkflowConfigurationPhase CreateWorkflowConfigurationPhase(WorkflowPhases phase, bool active, int lowestInputState, int lowestEndState, int id)
        {
            return new WorkflowConfigurationPhase
            {
                TaskType = WfTaskType.master.ToString(),
                Phase = phase.ToString(),
                PhaseMatrix = new StateMatrixPhase
                {
                    Id = id,
                    Name = phase.ToString(),
                    Phase = phase.ToString(),
                    Active = active,
                    LowestInputState = lowestInputState,
                    LowestStartState = lowestInputState,
                    LowestEndState = lowestEndState
                }
            };
        }

        private sealed class WorkflowCustomizingAuthStateProvider(params string[] roles) : AuthenticationStateProvider
        {
            public override Task<AuthenticationState> GetAuthenticationStateAsync()
            {
                List<Claim> claims = [];
                foreach (string role in roles)
                {
                    claims.Add(new Claim(ClaimTypes.Role, role));
                }

                ClaimsIdentity identity = new(claims, "Test");
                return Task.FromResult(new AuthenticationState(new ClaimsPrincipal(identity)));
            }
        }
    }
}
