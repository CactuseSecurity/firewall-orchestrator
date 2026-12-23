using Bunit;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data.Workflow;
using FWO.Middleware.Client;
using FWO.Services.Workflow;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using static FWO.Test.WorkflowConfigurationComponentTestSupport;

namespace FWO.Test
{
    [TestFixture]
    internal class SettingsStateMatrixComponentTest
    {
        private static readonly int[] kStateIds1122 = [11, 22];
        private static readonly int[] kConfigurationIds12 = [1, 2];
        private static readonly WfTaskType[] kAvailableTaskTypes = [WfTaskType.master, WfTaskType.access];
        private static readonly int[] kConfigurationIds21 = [2, 1];
        private static readonly int[] kPhaseMatrixIds57 = [5, 7];
        private static readonly int[] kConfigurationIds123 = [1, 2, 3];
        private static readonly int[] kGroupIds21 = [2, 1];
        private static readonly int[] kLinkableTransitionGroupIds23 = [2, 3];
        private static readonly int[] kDerivedStateKeys23 = [2, 3];
        private static readonly int[] kTransitionGroupIds21 = [2, 1];
        private static readonly int[] kConfigurationIds213 = [2, 1, 3];
        private static readonly bool[] kSingleError = [true];
        private static readonly object[] kEmptyVisibilityGroupArguments = [new StateMatrixTransitionGroup()];

        [Test]
        public void HasCompleteMatrix_RequiresEveryWorkflowPhase()
        {
            SettingsStateMatrix component = new();
            GlobalStateMatrix matrix = new()
            {
                GlobalMatrix = new Dictionary<WorkflowPhases, StateMatrix>
                {
                    [WorkflowPhases.request] = new()
                }
            };
            SetField(component, "actStateMatrix", matrix);
            Assert.That(GetProperty<bool>(component, "HasCompleteMatrix"), Is.False);

            matrix.GlobalMatrix = Enum.GetValues<WorkflowPhases>().ToDictionary(phase => phase, _ => new StateMatrix());
            Assert.That(GetProperty<bool>(component, "HasCompleteMatrix"), Is.True);
        }

        [Test]
        public async Task OnInitializedAsync_LoadsInitialDataAndTaskTypes()
        {
            SettingsStateMatrix component = new();
            RecordingWorkflowApiConnection apiConnection = new();
            RecordingGlobalStateMatrix matrix = new();
            SimulatedUserConfig userConfig = new()
            {
                ReqAvailableTaskTypes = "[0,2]"
            };
            apiConnection.Respond(RequestQueries.getStates, new List<WfState>
            {
                new() { Id = 11, Name = "Open" },
                new() { Id = 22, Name = "Done", AutomaticOnly = true }
            });
            apiConnection.Respond(RequestQueries.getWorkflowConfigurations, new List<WorkflowConfiguration>
            {
                new() { Id = 2, Name = "Beta" },
                new() { Id = 1, Name = "Alpha", IsActive = true }
            });
            apiConnection.Respond(RequestQueries.getStateMatrixTransitionGroups, new List<StateMatrixTransitionGroup>());
            SetProperty(component, "apiConnection", apiConnection);
            SetProperty(component, "userConfig", userConfig);
            SetField(component, "actStateMatrix", matrix);

            await InvokeAsync(component, "OnInitializedAsync");

            Assert.Multiple(() =>
            {
                Assert.That(GetField<bool>(component, "InitComplete"), Is.True);
                Assert.That(GetField<List<int>>(component, "stateIds"), Is.EqualTo(kStateIds1122));
                Assert.That(GetField<List<int>>(component, "configurationIds"), Is.EqualTo(kConfigurationIds12));
                Assert.That(GetField<int>(component, "selectedConfigurationId"), Is.EqualTo(1));
                Assert.That(GetProperty<List<WfTaskType>>(component, "availableTaskTypes"), Is.EqualTo(kAvailableTaskTypes));
                Assert.That(matrix.InitCalls.Single(), Is.EqualTo((WfTaskType.master, "Alpha")));
            });
        }

        [Test]
        public async Task ChangeConfiguration_ReloadsSelectedConfigurationWhenClean()
        {
            SettingsStateMatrix component = new();
            RecordingWorkflowApiConnection apiConnection = new();
            RecordingGlobalStateMatrix matrix = new();
            SetField(component, "actStateMatrix", matrix);
            SetProperty(component, "apiConnection", apiConnection);
            SetField(component, "workflowConfigurations", new List<WorkflowConfiguration>
            {
                new() { Id = 1, Name = "Alpha", IsActive = true },
                new() { Id = 2, Name = "Beta" }
            });
            SetField(component, "selectedConfigurationId", 1);
            apiConnection.Respond(RequestQueries.getStateMatrixTransitionGroups, new List<StateMatrixTransitionGroup>());

            await InvokeAsync(component, "ChangeConfiguration", 2);

            Assert.Multiple(() =>
            {
                Assert.That(GetField<int>(component, "selectedConfigurationId"), Is.EqualTo(2));
                Assert.That(matrix.InitCalls.Single(), Is.EqualTo((WfTaskType.master, "Beta")));
            });
        }

        [Test]
        public async Task ChangeTaskType_ReloadsMatrixWhenClean()
        {
            SettingsStateMatrix component = new();
            RecordingWorkflowApiConnection apiConnection = new();
            RecordingGlobalStateMatrix matrix = new();
            SetField(component, "actStateMatrix", matrix);
            SetProperty(component, "apiConnection", apiConnection);
            SetField(component, "workflowConfigurations", new List<WorkflowConfiguration>
            {
                new() { Id = 1, Name = "Alpha", IsActive = true }
            });
            SetField(component, "selectedConfigurationId", 1);
            apiConnection.Respond(RequestQueries.getStateMatrixTransitionGroups, new List<StateMatrixTransitionGroup>());

            await InvokeAsync(component, "ChangeTaskType", WfTaskType.access);

            Assert.Multiple(() =>
            {
                Assert.That(GetField<WfTaskType>(component, "actTaskType"), Is.EqualTo(WfTaskType.access));
                Assert.That(matrix.InitCalls.Single(), Is.EqualTo((WfTaskType.access, "Alpha")));
            });
        }

        [Test]
        public async Task SetSelectedConfigurationActive_ActivatesSelectedConfigurationAndReordersList()
        {
            SettingsStateMatrix component = new();
            RecordingWorkflowApiConnection apiConnection = new();
            SetProperty(component, "apiConnection", apiConnection);
            SetProperty(component, "userConfig", new SimulatedUserConfig());
            SetField(component, "workflowConfigurations", new List<WorkflowConfiguration>
            {
                new() { Id = 1, Name = "Alpha", IsActive = true },
                new() { Id = 2, Name = "Beta" }
            });
            SetField(component, "selectedConfigurationId", 2);
            apiConnection.Respond(RequestQueries.setActiveWorkflowConfiguration, new object());

            await InvokeAsync(component, "SetSelectedConfigurationActive");

            Assert.Multiple(() =>
            {
                object configurationVariables = GetRecordedCallVariables(apiConnection, RequestQueries.setActiveWorkflowConfiguration)
                    ?? throw new InvalidOperationException("Expected configuration mutation variables.");
                Assert.That(GetField<List<int>>(component, "configurationIds"), Is.EqualTo(kConfigurationIds21));
                Assert.That(GetAnonymousProperty<int>(configurationVariables, "configurationId"), Is.EqualTo(2));
                Assert.That(GetField<List<WorkflowConfiguration>>(component, "workflowConfigurations").Single(configuration => configuration.Id == 2).IsActive, Is.True);
                Assert.That(GetField<List<WorkflowConfiguration>>(component, "workflowConfigurations").Single(configuration => configuration.Id == 1).IsActive, Is.False);
            });
        }

        [Test]
        public async Task DeleteSelectedConfiguration_DeletesInactiveConfigurationAndRefreshesData()
        {
            SettingsStateMatrix component = new();
            RecordingWorkflowApiConnection apiConnection = new();
            RecordingGlobalStateMatrix matrix = new();
            SetProperty(component, "apiConnection", apiConnection);
            SetProperty(component, "userConfig", new SimulatedUserConfig());
            SetField(component, "actStateMatrix", matrix);
            SetField(component, "workflowConfigurations", new List<WorkflowConfiguration>
            {
                new() { Id = 1, Name = "Alpha", IsActive = true },
                new() { Id = 2, Name = "Beta" }
            });
            SetField(component, "selectedConfigurationId", 2);
            apiConnection.Respond(RequestQueries.getWorkflowConfigurationPhaseMappings, new List<WorkflowConfigurationPhase>
            {
                new() { PhaseMatrixId = 5 },
                new() { PhaseMatrixId = 5 },
                new() { PhaseMatrixId = 7 }
            });
            apiConnection.Respond(RequestQueries.deleteWorkflowConfiguration, new ReturnId { AffectedRows = 1 });
            apiConnection.Respond(RequestQueries.getWorkflowConfigurations, new List<WorkflowConfiguration>
            {
                new() { Id = 1, Name = "Alpha", IsActive = true }
            });
            apiConnection.Respond(RequestQueries.getStateMatrixTransitionGroups, new List<StateMatrixTransitionGroup>());

            await InvokeAsync(component, "DeleteSelectedConfiguration");

            Assert.Multiple(() =>
            {
                object deleteVariables = GetRecordedCallVariables(apiConnection, RequestQueries.deleteWorkflowConfiguration)
                    ?? throw new InvalidOperationException("Expected delete mutation variables.");
                Assert.That(GetField<int>(component, "selectedConfigurationId"), Is.EqualTo(1));
                Assert.That(GetAnonymousProperty<List<int>>(deleteVariables, "phaseMatrixIds"),
                    Is.EqualTo(kPhaseMatrixIds57));
                Assert.That(matrix.InitCalls.Single(), Is.EqualTo((WfTaskType.master, "Alpha")));
            });
        }

        [Test]
        public async Task LinkTransitionGroup_UsesNextSortOrderAndClosesPopup()
        {
            SettingsStateMatrix component = new();
            RecordingWorkflowApiConnection apiConnection = new();
            SetProperty(component, "apiConnection", apiConnection);
            SetProperty(component, "userConfig", new SimulatedUserConfig());
            SetField(component, "actStateMatrix", new GlobalStateMatrix
            {
                GlobalMatrix = new Dictionary<WorkflowPhases, StateMatrix>
                {
                    [WorkflowPhases.request] = new()
                }
            });
            SetProperty(GetField<GlobalStateMatrix>(component, "actStateMatrix"), "PhaseBindings", new Dictionary<WorkflowPhases, StateMatrixPhaseBinding>
            {
                [WorkflowPhases.request] = new(10, "Request", [], [])
            });
            SetField(component, "linkTransitionGroupPhase", WorkflowPhases.request);
            SetField(component, "selectedTransitionGroupId", 3);
            SetField(component, "transitionGroups", new List<StateMatrixTransitionGroup>
            {
                GroupWithUsage(1, 10, 1),
                GroupWithUsage(2, 10, 4),
                new() { Id = 3, Name = "Target" }
            });
            apiConnection.Respond(RequestQueries.linkStateMatrixTransitionGroup, new ReturnId());
            apiConnection.Respond(RequestQueries.getStateMatrixTransitionGroups, new List<StateMatrixTransitionGroup>());

            await InvokeAsync(component, "LinkTransitionGroup");

            Assert.Multiple(() =>
            {
                object linkVariables = GetRecordedCallVariables(apiConnection, RequestQueries.linkStateMatrixTransitionGroup)
                    ?? throw new InvalidOperationException("Expected link mutation variables.");
                Assert.That(GetField<bool>(component, "LinkTransitionGroupMode"), Is.False);
                Assert.That(GetAnonymousProperty<int>(linkVariables, "sortOrder"), Is.EqualTo(5));
                Assert.That(GetAnonymousProperty<int>(linkVariables, "phaseMatrixId"), Is.EqualTo(10));
                Assert.That(GetAnonymousProperty<int>(linkVariables, "transitionGroupId"), Is.EqualTo(3));
            });
        }

        [Test]
        public async Task TransitionGroupMutations_UnlinkAndDeleteUseExpectedMutations()
        {
            SettingsStateMatrix component = new();
            RecordingWorkflowApiConnection apiConnection = new();
            SetProperty(component, "apiConnection", apiConnection);
            SetProperty(component, "userConfig", new SimulatedUserConfig());
            SetField(component, "actStateMatrix", new GlobalStateMatrix
            {
                GlobalMatrix = new Dictionary<WorkflowPhases, StateMatrix>
                {
                    [WorkflowPhases.request] = new()
                }
            });
            SetProperty(GetField<GlobalStateMatrix>(component, "actStateMatrix"), "PhaseBindings", new Dictionary<WorkflowPhases, StateMatrixPhaseBinding>
            {
                [WorkflowPhases.request] = new(10, "Request", [], [])
            });
            StateMatrixTransitionGroup group = new() { Id = 7, Name = "Shared" };
            SetField(component, "unlinkTransitionGroupPhase", WorkflowPhases.request);
            SetField(component, "transitionGroupToUnlink", group);
            SetField(component, "transitionGroupToDelete", group);
            apiConnection.Respond(RequestQueries.unlinkStateMatrixTransitionGroup, new ReturnId());
            apiConnection.Respond(RequestQueries.deleteStateMatrixTransitionGroup, new ReturnId());
            apiConnection.Respond(RequestQueries.getStateMatrixTransitionGroups, new List<StateMatrixTransitionGroup>());

            await InvokeAsync(component, "UnlinkSelectedTransitionGroup");
            await InvokeAsync(component, "DeleteSelectedTransitionGroup");

            Assert.Multiple(() =>
            {
                object unlinkVariables = GetRecordedCallVariables(apiConnection, RequestQueries.unlinkStateMatrixTransitionGroup)
                    ?? throw new InvalidOperationException("Expected unlink mutation variables.");
                object deleteVariables = GetRecordedCallVariables(apiConnection, RequestQueries.deleteStateMatrixTransitionGroup)
                    ?? throw new InvalidOperationException("Expected delete mutation variables.");
                Assert.That(GetAnonymousProperty<int>(unlinkVariables, "phaseMatrixId"), Is.EqualTo(10));
                Assert.That(GetAnonymousProperty<int>(unlinkVariables, "transitionGroupId"), Is.EqualTo(7));
                Assert.That(GetAnonymousProperty<int>(deleteVariables, "id"), Is.EqualTo(7));
            });
        }

        [Test]
        public void ConfigurationDisplayName_UsesActiveSuffixAndReturnsEmptyForUnknownConfiguration()
        {
            SettingsStateMatrix component = new();
            SetProperty(component, "userConfig", new SimulatedUserConfig());
            SetField(component, "workflowConfigurations", new List<WorkflowConfiguration>
            {
                new() { Id = 1, Name = "Alpha", IsActive = true },
                new() { Id = 2, Name = "Beta" }
            });

            Assert.Multiple(() =>
            {
                Assert.That(Invoke(component, "ConfigurationDisplayName", 1), Is.EqualTo("Alpha (Active)"));
                Assert.That(Invoke(component, "ConfigurationDisplayName", 2), Is.EqualTo("Beta"));
                Assert.That(Invoke(component, "ConfigurationDisplayName", 99), Is.EqualTo(""));
                Assert.That(Invoke(component, "TransitionGroupName", 77), Is.EqualTo(""));
            });
        }

        [Test]
        public void StateDisplayName_CombinesStateNameAndId()
        {
            SettingsStateMatrix component = new();
            SetField(component, "stateNames", new Dictionary<int, string> { [11] = "Open" });

            Assert.That(Invoke(component, "StateDisplayName", 11), Is.EqualTo("Open (11)"));
        }

        [Test]
        public void RenderExclusiveFlag_IsEmptyWithoutVisibilityGroup()
        {
            MethodInfo method = typeof(SettingsStateMatrix).GetMethod("RenderExclusiveFlag", BindingFlags.Static | BindingFlags.NonPublic)
                ?? throw new MissingMethodException(typeof(SettingsStateMatrix).FullName, "RenderExclusiveFlag");

            object? result = method.Invoke(null, kEmptyVisibilityGroupArguments);

            Assert.That(result?.ToString(), Is.Empty);
        }

        [Test]
        public void DerivedStateEditorTitle_ReflectsAddAndEditModes()
        {
            SettingsStateMatrix component = new();
            SetProperty(component, "userConfig", new SimulatedUserConfig());
            SetField(component, "derivedStatePhase", WorkflowPhases.request);

            Assert.That(GetProperty<string>(component, "DerivedStateEditorTitle"), Is.EqualTo("add_derived_state: request"));

            SetField(component, "originalDerivedFromStateId", 1);
            Assert.That(GetProperty<string>(component, "DerivedStateEditorTitle"), Is.EqualTo("edit_derived_state: request"));
        }

        [Test]
        public void CloseDerivedStateEditor_ClearsEditState()
        {
            SettingsStateMatrix component = new();
            SetField(component, "EditDerivedStateMode", true);
            SetField(component, "originalDerivedFromStateId", 1);

            Invoke(component, "CloseDerivedStateEditor");

            Assert.Multiple(() =>
            {
                Assert.That(GetField<bool>(component, "EditDerivedStateMode"), Is.False);
                Assert.That(GetFieldValue(component, "originalDerivedFromStateId"), Is.Null);
            });
        }

        [Test]
        public async Task SaveMatrix_DelegatesToMatrixSaveAndClosesDialog()
        {
            SettingsStateMatrix component = new();
            RecordingGlobalStateMatrix matrix = new();
            SetField(component, "actStateMatrix", matrix);
            SetProperty(component, "userConfig", new SimulatedUserConfig());
            SetField(component, "SaveMatrixMode", true);

            await InvokeAsync(component, "SaveMatrix");

            Assert.Multiple(() =>
            {
                Assert.That(GetField<bool>(component, "SaveMatrixMode"), Is.False);
                Assert.That(matrix.SaveCalls, Is.EqualTo(1));
            });
        }

        [Test]
        public void RefreshConfigurationIds_OrdersActiveFirstThenByName()
        {
            SettingsStateMatrix component = new();
            SetField(component, "workflowConfigurations", new List<WorkflowConfiguration>
            {
                new() { Id = 3, Name = "Zulu" },
                new() { Id = 1, Name = "Beta", IsActive = true },
                new() { Id = 2, Name = "Alpha" }
            });

            Invoke(component, "RefreshConfigurationIds");

            Assert.That(GetField<List<int>>(component, "configurationIds"), Is.EqualTo(kConfigurationIds123));
        }

        [Test]
        public void SelectedConfiguration_TracksSelectedIdAndReturnsNullForUnknownId()
        {
            SettingsStateMatrix component = new();
            WorkflowConfiguration selected = new() { Id = 4, Name = "Selected" };
            SetField(component, "workflowConfigurations", new List<WorkflowConfiguration> { selected });
            SetField(component, "selectedConfigurationId", 4);
            Assert.That(GetProperty<WorkflowConfiguration>(component, "SelectedConfiguration"), Is.SameAs(selected));

            SetField(component, "selectedConfigurationId", 99);
            Assert.That(GetNullableProperty<WorkflowConfiguration>(component, "SelectedConfiguration"), Is.Null);
        }

        [Test]
        public void GetPhaseTransitionGroups_UsesBindingOrderAndSkipsMissingGroups()
        {
            SettingsStateMatrix component = new();
            GlobalStateMatrix matrix = MatrixWithPhase(WorkflowPhases.approval);
            SetProperty(matrix, "PhaseBindings", new Dictionary<WorkflowPhases, StateMatrixPhaseBinding>
            {
                [WorkflowPhases.approval] = new(6, "Approval", [2, 99, 1], [])
            });
            SetField(component, "actStateMatrix", matrix);
            SetField(component, "transitionGroups", new List<StateMatrixTransitionGroup>
            {
                new() { Id = 1, Name = "First" },
                new() { Id = 2, Name = "Second" }
            });

            List<StateMatrixTransitionGroup> result = (List<StateMatrixTransitionGroup>)Invoke(component, "GetPhaseTransitionGroups", WorkflowPhases.approval)!;

            Assert.That(result.Select(group => group.Id), Is.EqualTo(kGroupIds21));
            Assert.That((List<StateMatrixTransitionGroup>)Invoke(component, "GetPhaseTransitionGroups", WorkflowPhases.request)!, Is.Empty);
        }

        [Test]
        public void TransitionGroupManagerActions_SelectOverviewOrSpecificGroup()
        {
            SettingsStateMatrix component = new();
            SetField(component, "transitionGroupIdToEdit", 5);
            Invoke(component, "OpenTransitionGroupManager");
            Assert.Multiple(() =>
            {
                Assert.That(GetFieldValue(component, "transitionGroupIdToEdit"), Is.Null);
                Assert.That(GetField<bool>(component, "EditTransitionGroupsMode"), Is.True);
            });

            SetField(component, "EditTransitionGroupsMode", false);
            Invoke(component, "EditTransitionGroup", new StateMatrixTransitionGroup { Id = 17 });
            Assert.Multiple(() =>
            {
                Assert.That(GetField<int?>(component, "transitionGroupIdToEdit"), Is.EqualTo(17));
                Assert.That(GetField<bool>(component, "EditTransitionGroupsMode"), Is.True);
            });
        }

        [Test]
        public void OpenLinkTransitionGroup_FiltersLinkedAndWrongPhaseGroups()
        {
            SettingsStateMatrix component = new();
            GlobalStateMatrix matrix = MatrixWithPhase(WorkflowPhases.request);
            SetProperty(matrix, "PhaseBindings", new Dictionary<WorkflowPhases, StateMatrixPhaseBinding>
            {
                [WorkflowPhases.request] = new(10, "Request", [1], [])
            });
            SetField(component, "actStateMatrix", matrix);
            SetField(component, "transitionGroups", new List<StateMatrixTransitionGroup>
            {
                new() { Id = 1, Name = "Already linked", Phase = "request" },
                new() { Id = 2, Name = "Generic" },
                new() { Id = 3, Name = "Request", Phase = "REQUEST" },
                new() { Id = 4, Name = "Approval", Phase = "approval" }
            });

            Invoke(component, "OpenLinkTransitionGroup", WorkflowPhases.request);

            Assert.Multiple(() =>
            {
                Assert.That(GetField<List<int>>(component, "linkableTransitionGroupIds"), Is.EqualTo(kLinkableTransitionGroupIds23));
                Assert.That(GetField<int>(component, "selectedTransitionGroupId"), Is.EqualTo(2));
                Assert.That(GetField<bool>(component, "LinkTransitionGroupMode"), Is.True);
            });
        }

        [Test]
        public void DerivedStateOverview_IsSparseAndSorted()
        {
            SettingsStateMatrix component = ComponentWithStates([1, 2, 3, 4], new Dictionary<int, int>
            {
                [3] = 4,
                [1] = 1,
                [2] = 4
            });

            List<KeyValuePair<int, int>> result = (List<KeyValuePair<int, int>>)Invoke(component, "GetDerivedStates", WorkflowPhases.request)!;

            Assert.Multiple(() =>
            {
                Assert.That(result.Select(mapping => mapping.Key), Is.EqualTo(kDerivedStateKeys23));
                Assert.That(Invoke(component, "HasDerivedStates", WorkflowPhases.request), Is.True);
            });
        }

        [Test]
        public void AddDerivedState_SupportsZeroStateIdAndSelectsDifferentTarget()
        {
            SettingsStateMatrix component = ComponentWithStates([0, 1], []);

            Invoke(component, "AddDerivedState", WorkflowPhases.request);

            Assert.Multiple(() =>
            {
                Assert.That(GetField<int>(component, "selectedDerivedFromStateId"), Is.Zero);
                Assert.That(GetField<int>(component, "selectedDerivedStateId"), Is.EqualTo(1));
                Assert.That(GetField<bool>(component, "EditDerivedStateMode"), Is.True);
            });
        }

        [Test]
        public void CanAddDerivedState_RequiresTwoStatesAndAnUnusedInputState()
        {
            SettingsStateMatrix oneState = ComponentWithStates([1], []);
            Assert.That(Invoke(oneState, "CanAddDerivedState", WorkflowPhases.request), Is.False);

            SettingsStateMatrix fullyMapped = ComponentWithStates([1, 2], new Dictionary<int, int> { [1] = 2, [2] = 1 });
            Assert.That(Invoke(fullyMapped, "CanAddDerivedState", WorkflowPhases.request), Is.False);

            fullyMapped = ComponentWithStates([1, 2], new Dictionary<int, int> { [1] = 1, [2] = 1 });
            Assert.That(Invoke(fullyMapped, "CanAddDerivedState", WorkflowPhases.request), Is.True);
        }

        [Test]
        public void CanSaveDerivedState_RejectsIdentityAndDuplicateInputMappings()
        {
            SettingsStateMatrix component = ComponentWithStates([1, 2, 3], new Dictionary<int, int> { [2] = 3 });
            SetField(component, "derivedStatePhase", WorkflowPhases.request);
            SetField(component, "selectedDerivedFromStateId", 1);
            SetField(component, "selectedDerivedStateId", 1);
            Assert.That(GetProperty<bool>(component, "CanSaveDerivedState"), Is.False);

            SetField(component, "selectedDerivedFromStateId", 2);
            SetField(component, "selectedDerivedStateId", 1);
            Assert.That(GetProperty<bool>(component, "CanSaveDerivedState"), Is.False);

            SetField(component, "selectedDerivedFromStateId", 1);
            SetField(component, "selectedDerivedStateId", 3);
            Assert.That(GetProperty<bool>(component, "CanSaveDerivedState"), Is.True);
        }

        [Test]
        public void SaveDerivedState_CanMoveMappingToAnotherInputState()
        {
            SettingsStateMatrix component = ComponentWithStates([1, 2, 3], new Dictionary<int, int> { [1] = 3 });
            Invoke(component, "EditDerivedState", WorkflowPhases.request, new KeyValuePair<int, int>(1, 3));
            SetField(component, "selectedDerivedFromStateId", 2);
            SetField(component, "selectedDerivedStateId", 3);

            Invoke(component, "SaveDerivedState");

            Dictionary<int, int> mappings = GetField<GlobalStateMatrix>(component, "actStateMatrix").GlobalMatrix[WorkflowPhases.request].DerivedStates;
            Assert.Multiple(() =>
            {
                Assert.That(mappings, Is.EqualTo(new Dictionary<int, int> { [2] = 3 }));
                Assert.That(GetField<bool>(component, "EditDerivedStateMode"), Is.False);
                Assert.That(GetFieldValue(component, "originalDerivedFromStateId"), Is.Null);
            });
        }

        [Test]
        public void RequestDeleteTransitionGroup_OpensOnlyForSingleUseGroup()
        {
            SettingsStateMatrix component = new();
            StateMatrixTransitionGroup shared = GroupWithUsages(1, 2);
            Invoke(component, "RequestDeleteTransitionGroup", shared);
            Assert.That(GetField<bool>(component, "DeleteTransitionGroupMode"), Is.False);

            StateMatrixTransitionGroup single = GroupWithUsages(3);
            Invoke(component, "RequestDeleteTransitionGroup", single);
            Assert.Multiple(() =>
            {
                Assert.That(GetField<bool>(component, "DeleteTransitionGroupMode"), Is.True);
                Assert.That(GetField<StateMatrixTransitionGroup>(component, "transitionGroupToDelete"), Is.SameAs(single));
            });
        }

        [Test]
        public void RequestUnlinkTransitionGroup_StoresPhaseAndGroup()
        {
            SettingsStateMatrix component = new();
            StateMatrixTransitionGroup group = new() { Id = 8 };

            Invoke(component, "RequestUnlinkTransitionGroup", WorkflowPhases.implementation, group);

            Assert.Multiple(() =>
            {
                Assert.That(GetField<WorkflowPhases>(component, "unlinkTransitionGroupPhase"), Is.EqualTo(WorkflowPhases.implementation));
                Assert.That(GetField<StateMatrixTransitionGroup>(component, "transitionGroupToUnlink"), Is.SameAs(group));
                Assert.That(GetField<bool>(component, "UnlinkTransitionGroupMode"), Is.True);
            });
        }

        [Test]
        public void InitSaveMatrix_OpensConfirmation()
        {
            SettingsStateMatrix component = new();
            Invoke(component, "InitSaveMatrix");
            Assert.That(GetField<bool>(component, "SaveMatrixMode"), Is.True);
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task OpenConfigurationTransfer_SelectsModeAndOpensPopup(bool importMode)
        {
            SettingsStateMatrix component = new();

            await InvokeAsync(component, "OpenConfigurationTransfer", importMode);

            Assert.Multiple(() =>
            {
                Assert.That(GetField<bool>(component, "transferImportMode"), Is.EqualTo(importMode));
                Assert.That(GetField<bool>(component, "TransferConfigurationMode"), Is.True);
            });
        }

        [Test]
        public void HasUnsavedChanges_ReflectsDeferredMatrixEditsAfterInitialization()
        {
            SettingsStateMatrix component = ComponentWithSnapshot();

            Assert.That(GetProperty<bool>(component, "HasUnsavedChanges"), Is.False);
            GetField<GlobalStateMatrix>(component, "actStateMatrix").GlobalMatrix[WorkflowPhases.request].Active = true;
            Assert.That(GetProperty<bool>(component, "HasUnsavedChanges"), Is.True);
        }

        [Test]
        public void HasUnsavedChanges_ReflectsPhaseVisibilityModeEdit()
        {
            SettingsStateMatrix component = ComponentWithSnapshot();
            StateMatrix matrix = GetField<GlobalStateMatrix>(component, "actStateMatrix").GlobalMatrix[WorkflowPhases.request];

            Assert.That(matrix.VisibilityMode, Is.EqualTo(PhaseVisibilityMode.AnyTask));
            matrix.VisibilityMode = PhaseVisibilityMode.TicketState;

            Assert.That(GetProperty<bool>(component, "HasUnsavedChanges"), Is.True);
        }

        [Test]
        public void HasUnsavedChanges_ReflectsPromotionModeEdit()
        {
            SettingsStateMatrix component = new();
            GlobalStateMatrix matrix = new()
            {
                GlobalMatrix = Enum.GetValues<WorkflowPhases>().ToDictionary(_ => _, _ => new StateMatrix())
            };
            SetProperty(matrix, "OriginalGlobalMatrix", Enum.GetValues<WorkflowPhases>().ToDictionary(_ => _, _ => new StateMatrix()));
            SetField(component, "actStateMatrix", matrix);
            SetField(component, "InitComplete", true);

            matrix.GlobalMatrix[WorkflowPhases.planning].PromotionMode = PromotionMode.Task;

            Assert.That(GetProperty<bool>(component, "HasUnsavedChanges"), Is.True);
        }

        [Test]
        public async Task OnBeforeInternalNavigation_CleanStateAllowsNavigation()
        {
            await using BunitContext context = CreateRenderContext();
            IRenderedComponent<SettingsStateMatrix> rendered = context.Render<SettingsStateMatrix>();
            SettingsStateMatrix component = rendered.Instance;
            NavigationManager navigationManager = context.Services.GetRequiredService<NavigationManager>();

            navigationManager.NavigateTo("/settings/other");
            await rendered.InvokeAsync(() => { });

            Assert.Multiple(() =>
            {
                Assert.That(navigationManager.Uri, Does.EndWith("/settings/other"));
                Assert.That(GetField<bool>(component, "DiscardChangesMode"), Is.False);
            });
        }

        [Test]
        public async Task OnBeforeInternalNavigation_DirtyStatePreventsNavigationAndOpensDiscardPrompt()
        {
            await using BunitContext context = CreateRenderContext();
            IRenderedComponent<SettingsStateMatrix> rendered = context.Render<SettingsStateMatrix>();
            SettingsStateMatrix component = rendered.Instance;
            GlobalStateMatrix matrix = MatrixWithAllPhases();
            SetField(component, "actStateMatrix", matrix);
            SetField(component, "InitComplete", true);
            matrix.GlobalMatrix[WorkflowPhases.request].Active = true;
            NavigationManager navigationManager = context.Services.GetRequiredService<NavigationManager>();

            navigationManager.NavigateTo("/settings/other");
            await rendered.InvokeAsync(() => { });

            Assert.Multiple(() =>
            {
                Assert.That(navigationManager.Uri, Does.Not.EndWith("/settings/other"));
                Assert.That(GetField<bool>(component, "DiscardChangesMode"), Is.True);
                Assert.That(GetFieldValue(component, "pendingDiscardAction"), Is.Not.Null);
            });
        }

        [Test]
        public async Task ExecuteOrConfirmDiscard_DefersDirtyActionUntilConfirmed()
        {
            SettingsStateMatrix component = ComponentWithSnapshot();
            GetField<GlobalStateMatrix>(component, "actStateMatrix").GlobalMatrix[WorkflowPhases.request].LowestEndState = 9;
            bool executed = false;

            await InvokeAsync(component, "ExecuteOrConfirmDiscard", (Func<Task>)(() =>
            {
                executed = true;
                return Task.CompletedTask;
            }), null);

            Assert.Multiple(() =>
            {
                Assert.That(executed, Is.False);
                Assert.That(GetField<bool>(component, "DiscardChangesMode"), Is.True);
                Assert.That(GetFieldValue(component, "pendingDiscardAction"), Is.Not.Null);
            });

            await InvokeAsync(component, "ConfirmDiscardChanges");

            Assert.Multiple(() =>
            {
                Assert.That(executed, Is.True);
                Assert.That(GetField<bool>(component, "DiscardChangesMode"), Is.False);
                Assert.That(GetFieldValue(component, "pendingDiscardAction"), Is.Null);
            });
        }

        [Test]
        public async Task DiscardChangesDisplayChanged_CancelsPendingSelectorChange()
        {
            SettingsStateMatrix component = ComponentWithSnapshot();
            GetField<GlobalStateMatrix>(component, "actStateMatrix").GlobalMatrix[WorkflowPhases.request].Active = true;
            SetField(component, "selectedConfigurationId", 3);

            await InvokeAsync(component, "ChangeConfiguration", 8);
            await InvokeAsync(component, "DiscardChangesDisplayChanged", false);

            Assert.Multiple(() =>
            {
                Assert.That(GetField<int>(component, "selectedConfigurationId"), Is.EqualTo(3));
                Assert.That(GetFieldValue(component, "pendingDiscardAction"), Is.Null);
                Assert.That(GetFieldValue(component, "pendingDiscardCancellation"), Is.Null);
            });
        }

        [Test]
        public async Task RefreshTransitionGroups_UpdatesBindingsWithoutReplacingDeferredValues()
        {
            SettingsStateMatrix component = ComponentWithSnapshot();
            GlobalStateMatrix matrix = GetField<GlobalStateMatrix>(component, "actStateMatrix");
            matrix.GlobalMatrix[WorkflowPhases.request].LowestEndState = 42;
            SetProperty(matrix, "PhaseBindings", new Dictionary<WorkflowPhases, StateMatrixPhaseBinding>
            {
                [WorkflowPhases.request] = new(7, "Request", [99], [])
            });
            RecordingWorkflowApiConnection apiConnection = new();
            apiConnection.Respond(RequestQueries.getStateMatrixTransitionGroups, new List<StateMatrixTransitionGroup>
            {
                GroupWithUsage(1, 7, 2),
                GroupWithUsage(2, 7, 1),
                GroupWithUsage(3, 8, 0)
            });
            SetProperty(component, "apiConnection", apiConnection);

            await InvokeAsync(component, "RefreshTransitionGroups");

            Assert.Multiple(() =>
            {
                Assert.That(matrix.PhaseBindings[WorkflowPhases.request].TransitionGroupIds, Is.EqualTo(kTransitionGroupIds21));
                Assert.That(matrix.GlobalMatrix[WorkflowPhases.request].LowestEndState, Is.EqualTo(42));
                Assert.That(GetProperty<bool>(component, "HasUnsavedChanges"), Is.True);
            });
        }

        [Test]
        public async Task RefreshConfigurations_SelectsRequestedConfigurationAndSortsIds()
        {
            SettingsStateMatrix component = new();
            RecordingWorkflowApiConnection apiConnection = new();
            apiConnection.Respond(RequestQueries.getWorkflowConfigurations, new List<WorkflowConfiguration>
            {
                new() { Id = 3, Name = "Gamma" },
                new() { Id = 2, Name = "Beta", IsActive = true },
                new() { Id = 1, Name = "Alpha" }
            });
            SetProperty(component, "apiConnection", apiConnection);

            await InvokeAsync(component, "RefreshConfigurations", 3);

            Assert.Multiple(() =>
            {
                Assert.That(GetField<int>(component, "selectedConfigurationId"), Is.EqualTo(3));
                Assert.That(GetField<List<int>>(component, "configurationIds"), Is.EqualTo(kConfigurationIds213));
            });
        }

        [Test]
        public async Task RefreshConfigurations_LeavesSelectionAndReportsWhenNoActiveConfigurationExists()
        {
            SettingsStateMatrix component = new();
            RecordingWorkflowApiConnection apiConnection = new();
            List<(Exception? Exception, string Title, bool IsError)> messages = [];
            apiConnection.Respond(RequestQueries.getWorkflowConfigurations, new List<WorkflowConfiguration>
            {
                new() { Id = 1, Name = "Alpha" }
            });
            SetProperty(component, "apiConnection", apiConnection);
            SetProperty(component, "userConfig", new SimulatedUserConfig());
            SetProperty(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((exception, title, _, isError) =>
                messages.Add((exception, title, isError))));
            object?[] noConfigurationSelectionArguments = [null];

            await InvokeAsync(component, "RefreshConfigurations", noConfigurationSelectionArguments);

            Assert.Multiple(() =>
            {
                Assert.That(GetField<int>(component, "selectedConfigurationId"), Is.Zero);
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Exception, Is.TypeOf<InvalidOperationException>());
                Assert.That(messages[0].IsError, Is.True);
            });
        }

        [Test]
        public async Task RefreshStates_PopulatesNamesAndReportsApiFailures()
        {
            SettingsStateMatrix component = new();
            RecordingWorkflowApiConnection apiConnection = new();
            List<Exception?> errors = [];
            apiConnection.Respond(RequestQueries.getStates, new List<WfState>
            {
                new() { Id = 4, Name = "Open" }
            });
            SetProperty(component, "apiConnection", apiConnection);
            await InvokeAsync(component, "RefreshStates");
            Assert.That(GetField<Dictionary<int, string>>(component, "stateNames")[4], Is.EqualTo("Open"));

            SettingsStateMatrix failingComponent = new();
            RecordingWorkflowApiConnection failingApi = new();
            SetProperty(failingComponent, "apiConnection", failingApi);
            SetProperty(failingComponent, "userConfig", new SimulatedUserConfig());
            SetProperty(failingComponent, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((exception, _, _, _) => errors.Add(exception)));

            await InvokeAsync(failingComponent, "RefreshStates");

            Assert.That(errors, Has.Count.EqualTo(1));
            Assert.That(errors[0], Is.TypeOf<InvalidOperationException>());
        }

        [Test]
        public async Task InitMatrix_UsesUnconfiguredMatrixWhenNoConfigurationIsSelected()
        {
            SettingsStateMatrix component = new();
            RecordingGlobalStateMatrix matrix = new();
            RecordingWorkflowApiConnection apiConnection = new();
            apiConnection.Respond(RequestQueries.getStateMatrixTransitionGroups, new List<StateMatrixTransitionGroup>());
            SetField(component, "actStateMatrix", matrix);
            SetProperty(component, "apiConnection", apiConnection);

            await InvokeAsync(component, "InitMatrix");

            (WfTaskType TaskType, string? ConfigurationName) initCall = matrix.InitCalls.Single();
            Assert.Multiple(() =>
            {
                Assert.That(initCall.TaskType, Is.EqualTo(WfTaskType.master));
                Assert.That(initCall.ConfigurationName, Is.Null);
            });
        }

        [Test]
        public async Task NoOpActions_DoNotCallApiOrOpenDialogs()
        {
            SettingsStateMatrix component = new();
            RecordingWorkflowApiConnection apiConnection = new();
            SetProperty(component, "apiConnection", apiConnection);
            SetField(component, "selectedConfigurationId", 1);
            SetField(component, "workflowConfigurations", new List<WorkflowConfiguration>
            {
                new() { Id = 1, IsActive = true }
            });

            await InvokeAsync(component, "ChangeConfiguration", 1);
            await InvokeAsync(component, "ChangeTaskType", WfTaskType.master);
            await InvokeAsync(component, "SetSelectedConfigurationActive");
            await InvokeAsync(component, "DeleteSelectedConfiguration");

            Assert.That(apiConnection.Calls, Is.Empty);
            Assert.That(GetField<bool>(component, "DeleteConfigurationMode"), Is.False);
        }

        [Test]
        public async Task OpenAddConfiguration_WhenDirty_DefersOpeningUntilDiscardConfirmed()
        {
            SettingsStateMatrix component = ComponentWithSnapshot();
            GetField<GlobalStateMatrix>(component, "actStateMatrix").GlobalMatrix[WorkflowPhases.request].Active = true;

            await InvokeAsync(component, "OpenAddConfiguration");

            Assert.Multiple(() =>
            {
                Assert.That(GetField<bool>(component, "DiscardChangesMode"), Is.True);
                Assert.That(GetField<bool>(component, "AddConfigurationMode"), Is.False);
            });
        }

        [Test]
        public async Task OpenConfigurationTransfer_WhenDirty_DefersOpeningAndPreservesImportMode()
        {
            SettingsStateMatrix component = ComponentWithSnapshot();
            GetField<GlobalStateMatrix>(component, "actStateMatrix").GlobalMatrix[WorkflowPhases.request].Active = true;

            await InvokeAsync(component, "OpenConfigurationTransfer", true);

            Assert.Multiple(() =>
            {
                Assert.That(GetField<bool>(component, "DiscardChangesMode"), Is.True);
                Assert.That(GetField<bool>(component, "TransferConfigurationMode"), Is.False);
                Assert.That(GetField<bool>(component, "transferImportMode"), Is.False);
            });
        }

        [Test]
        public async Task DeleteSelectedConfiguration_WhenMutationDoesNotDeleteOneRow_ReportsFailure()
        {
            SettingsStateMatrix component = new();
            RecordingWorkflowApiConnection apiConnection = new();
            List<bool> errors = [];
            SetProperty(component, "apiConnection", apiConnection);
            SetProperty(component, "userConfig", new SimulatedUserConfig());
            SetProperty(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((_, _, _, isError) => errors.Add(isError)));
            SetField(component, "selectedConfigurationId", 2);
            SetField(component, "workflowConfigurations", new List<WorkflowConfiguration>
            {
                new() { Id = 2, Name = "Beta" }
            });
            apiConnection.Respond(RequestQueries.getWorkflowConfigurationPhaseMappings, new List<WorkflowConfigurationPhase>());
            apiConnection.Respond(RequestQueries.deleteWorkflowConfiguration, new ReturnId { AffectedRows = 0 });

            await InvokeAsync(component, "DeleteSelectedConfiguration");

            Assert.That(errors, Is.EqualTo(kSingleError));
            Assert.That(apiConnection.Calls.Count(call => call.Query == RequestQueries.getWorkflowConfigurations), Is.Zero);
        }

        [Test]
        public async Task LinkTransitionGroup_WithNoSelectionDoesNothing()
        {
            SettingsStateMatrix component = new();
            RecordingWorkflowApiConnection apiConnection = new();
            SetProperty(component, "apiConnection", apiConnection);
            SetField(component, "selectedTransitionGroupId", 0);

            await InvokeAsync(component, "LinkTransitionGroup");

            Assert.That(apiConnection.Calls, Is.Empty);
        }

        [Test]
        public async Task UnlinkTransitionGroup_WithoutPhaseBindingDoesNothing()
        {
            SettingsStateMatrix component = new();
            RecordingWorkflowApiConnection apiConnection = new();
            SetProperty(component, "apiConnection", apiConnection);
            SetField(component, "unlinkTransitionGroupPhase", WorkflowPhases.request);

            await InvokeAsync(component, "UnlinkSelectedTransitionGroup");

            Assert.That(apiConnection.Calls, Is.Empty);
        }

        private static SettingsStateMatrix ComponentWithStates(List<int> stateIds, Dictionary<int, int> derivedStates)
        {
            SettingsStateMatrix component = new();
            SetField(component, "stateIds", stateIds);
            SetField(component, "actStateMatrix", new GlobalStateMatrix
            {
                GlobalMatrix = new Dictionary<WorkflowPhases, StateMatrix>
                {
                    [WorkflowPhases.request] = new() { DerivedStates = derivedStates }
                }
            });
            return component;
        }

        private static GlobalStateMatrix MatrixWithAllPhases()
        {
            Dictionary<WorkflowPhases, StateMatrix> matrices = Enum.GetValues<WorkflowPhases>()
                .ToDictionary(phase => phase, _ => new StateMatrix());
            GlobalStateMatrix matrix = new() { GlobalMatrix = matrices };
            SetProperty(matrix, "OriginalGlobalMatrix", Enum.GetValues<WorkflowPhases>()
                .ToDictionary(phase => phase, _ => new StateMatrix()));
            return matrix;
        }

        private static BunitContext CreateRenderContext()
        {
            SimulatedGlobalConfig globalConfig = new();
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new SettingsAuthStateProvider());
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddSingleton<ApiConnection>(new SimulatedApiConnection());
            context.Services.AddSingleton(new MiddlewareClient("http://localhost/"));
            context.Services.AddSingleton<GlobalConfig>(globalConfig);
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig { ReqAvailableTaskTypes = "[]" });
            return context;
        }

        private static GlobalStateMatrix MatrixWithPhase(WorkflowPhases phase) => new()
        {
            GlobalMatrix = new Dictionary<WorkflowPhases, StateMatrix> { [phase] = new() }
        };

        private static SettingsStateMatrix ComponentWithSnapshot()
        {
            SettingsStateMatrix component = new();
            GlobalStateMatrix matrix = MatrixWithPhase(WorkflowPhases.request);
            SetProperty(matrix, "OriginalGlobalMatrix", new Dictionary<WorkflowPhases, StateMatrix>
            {
                [WorkflowPhases.request] = new()
            });
            SetField(component, "actStateMatrix", matrix);
            SetField(component, "InitComplete", true);
            return component;
        }

        private static StateMatrixTransitionGroup GroupWithUsages(params int[] phaseMatrixIds) => new()
        {
            PhaseMatrixUsages = phaseMatrixIds.Select(id => new StateMatrixPhaseTransitionGroup { PhaseMatrixId = id }).ToList()
        };

        private static StateMatrixTransitionGroup GroupWithUsage(int groupId, int phaseMatrixId, int sortOrder) => new()
        {
            Id = groupId,
            PhaseMatrixUsages = [new() { PhaseMatrixId = phaseMatrixId, SortOrder = sortOrder }]
        };

        private static object? GetRecordedCallVariables(RecordingWorkflowApiConnection apiConnection, string query) =>
            apiConnection.Calls.First(call => call.Query == query).Variables;

        private static T GetAnonymousProperty<T>(object? instance, string propertyName)
        {
            if (instance == null)
            {
                throw new InvalidOperationException($"Expected anonymous payload for {propertyName}.");
            }
            System.Reflection.PropertyInfo property = instance.GetType().GetProperty(propertyName,
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
                ?? throw new MissingMemberException(instance.GetType().FullName, propertyName);
            return (T)(property.GetValue(instance) ?? throw new InvalidOperationException($"Property {propertyName} is null."));
        }

        private static T? GetNullableProperty<T>(object instance, string propertyName) where T : class
        {
            System.Reflection.PropertyInfo property = instance.GetType().GetProperty(propertyName,
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
                ?? throw new MissingMemberException(instance.GetType().FullName, propertyName);
            return property.GetValue(instance) as T;
        }

        private sealed class RecordingGlobalStateMatrix : GlobalStateMatrix
        {
            public List<(WfTaskType TaskType, string? ConfigurationName)> InitCalls { get; } = [];
            public int SaveCalls { get; private set; }

            public override Task Init(ApiConnection apiConnection, WfTaskType taskType = WfTaskType.master)
            {
                InitCalls.Add((taskType, null));
                return Task.CompletedTask;
            }

            public override Task Init(ApiConnection apiConnection, WfTaskType taskType, string configurationName)
            {
                InitCalls.Add((taskType, configurationName));
                return Task.CompletedTask;
            }

            public override Task Save(ApiConnection apiConnection)
            {
                SaveCalls++;
                return Task.CompletedTask;
            }
        }

        private sealed class SettingsAuthStateProvider : AuthenticationStateProvider
        {
            public override Task<AuthenticationState> GetAuthenticationStateAsync()
            {
                ClaimsIdentity identity = new([new Claim(ClaimTypes.Role, Roles.Admin)], "Test");
                return Task.FromResult(new AuthenticationState(new ClaimsPrincipal(identity)));
            }
        }
    }
}
