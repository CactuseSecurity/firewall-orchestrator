using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Ui.Services;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;
using FWO.Test.Helpers;
using NUnit.Framework;
using System.Reflection;
using static FWO.Test.WorkflowConfigurationComponentTestSupport;

namespace FWO.Test
{
    [TestFixture]
    internal class EditStateMatrixTransitionGroupsComponentTest
    {
        [TestCase(null, null)]
        [TestCase("", null)]
        [TestCase("   ", null)]
        [TestCase("  request  ", "request")]
        public void NormalizeOptional_TrimsOrReturnsNull(string? input, string? expected)
        {
            Assert.That(InvokeStatic("NormalizeOptional", input), Is.EqualTo(expected));
        }

        [Test]
        public void Clone_DeepCopiesTransitionsAndPreservesMetadata()
        {
            StateMatrixTransitionGroup source = new()
            {
                Id = 5,
                Name = "Approval",
                Description = "Description",
                Phase = "approval",
                VisibilityGroupId = 9,
                Exclusive = true,
                PhaseMatrixUsages = [new() { PhaseMatrixId = 3, SortOrder = 2 }],
                Transitions = [new() { FromStateId = 1, ToStateId = 2, SortOrder = 4 }]
            };

            StateMatrixTransitionGroup clone = (StateMatrixTransitionGroup)InvokeStatic("Clone", source)!;
            clone.Transitions[0].ToStateId = 8;
            clone.Transitions.Add(new() { FromStateId = 8, ToStateId = 9 });

            Assert.Multiple(() =>
            {
                Assert.That(clone.Id, Is.EqualTo(5));
                Assert.That(clone.Phase, Is.EqualTo("approval"));
                Assert.That(clone.VisibilityGroupId, Is.EqualTo(9));
                Assert.That(clone.Exclusive, Is.True);
                Assert.That(clone.PhaseMatrixUsages, Is.SameAs(source.PhaseMatrixUsages));
                Assert.That(source.Transitions, Has.Count.EqualTo(1));
                Assert.That(source.Transitions[0].ToStateId, Is.EqualTo(2));
            });
        }

        [Test]
        public void CanSave_ValidatesNameUniquenessAndTransitionUniqueness()
        {
            EditStateMatrixTransitionGroups component = new();
            SetField(component, "transitionGroups", new List<StateMatrixTransitionGroup>
            {
                new() { Id = 1, Name = "Existing" },
                new() { Id = 2, Name = "Current" }
            });
            StateMatrixTransitionGroup edit = new() { Id = 2, Name = " " };
            SetField(component, "editGroup", edit);
            Assert.That(GetProperty<bool>(component, "CanSave"), Is.False);

            edit.Name = " existing ";
            Assert.That(GetProperty<bool>(component, "CanSave"), Is.False);

            edit.Name = "Current";
            edit.Transitions =
            [
                new() { FromStateId = 1, ToStateId = 2 },
                new() { FromStateId = 1, ToStateId = 2 }
            ];
            Assert.That(GetProperty<bool>(component, "CanSave"), Is.False);

            edit.Transitions.RemoveAt(1);
            Assert.That(GetProperty<bool>(component, "CanSave"), Is.True);
        }

        [Test]
        public void AddTransition_UsesFirstAvailableStateForBothEnds()
        {
            EditStateMatrixTransitionGroups component = new();
            SetProperty(component, nameof(EditStateMatrixTransitionGroups.States), new List<WfState>
            {
                new() { Id = 6, Name = "First" },
                new() { Id = 7, Name = "Second" }
            });

            Invoke(component, "AddTransition");

            StateMatrixTransition transition = GetField<StateMatrixTransitionGroup>(component, "editGroup").Transitions.Single();
            Assert.Multiple(() =>
            {
                Assert.That(transition.FromStateId, Is.EqualTo(6));
                Assert.That(transition.ToStateId, Is.EqualTo(6));
            });
        }

        [Test]
        public void AddTransition_DoesNothingWhenNoStatesAreAvailable()
        {
            EditStateMatrixTransitionGroups component = new();
            SetProperty(component, nameof(EditStateMatrixTransitionGroups.States), new List<WfState>());

            Invoke(component, "AddTransition");

            Assert.That(GetField<StateMatrixTransitionGroup>(component, "editGroup").Transitions, Is.Empty);
        }

        [Test]
        public void AddAndEditGroup_InitializeIndependentEditorState()
        {
            EditStateMatrixTransitionGroups component = new();
            Invoke(component, "AddGroup");
            Assert.That(GetField<bool>(component, "EditMode"), Is.True);

            StateMatrixTransitionGroup source = new()
            {
                Id = 8,
                Name = "Source",
                Transitions = [new() { FromStateId = 1, ToStateId = 2 }]
            };
            Invoke(component, "EditGroup", source);
            GetField<StateMatrixTransitionGroup>(component, "editGroup").Transitions[0].ToStateId = 3;

            Assert.Multiple(() =>
            {
                Assert.That(source.Transitions[0].ToStateId, Is.EqualTo(2));
                Assert.That(GetField<StateMatrixTransitionGroup>(component, "originalGroup").Transitions[0].ToStateId, Is.EqualTo(2));
            });
        }

        [Test]
        public async Task Editor_RendersPhaseVisibilityAndTransitionDropdowns()
        {
            await using BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new AllowAllAuthStateProvider(Roles.Admin));
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());
            context.Services.AddSingleton<ApiConnection>(new RecordingWorkflowApiConnection());
            context.Services.AddLocalization();

            IRenderedComponent<EditStateMatrixTransitionGroups> rendered = context.Render<EditStateMatrixTransitionGroups>(parameters => parameters
                .Add(parameter => parameter.States,
                [
                    new WfState { Id = 1, Name = "Open" },
                    new WfState { Id = 2, Name = "Closed" }
                ]));
            EditStateMatrixTransitionGroups component = rendered.Instance;
            SetField(component, "visibilityGroups", new List<WorkflowVisibilityGroup> { new() { Id = 7, Name = "Operators" } });
            SetField(component, "editGroup", new StateMatrixTransitionGroup
            {
                Phase = WorkflowPhases.request.ToString(),
                VisibilityGroupId = 7,
                Transitions = [new() { FromStateId = 1, ToStateId = 2 }]
            });
            SetField(component, "EditMode", true);
            rendered.Render();

            Assert.That(rendered.FindComponents<Dropdown<string>>(), Has.Count.EqualTo(1));
            Assert.That(rendered.FindComponents<Dropdown<int?>>(), Has.Count.EqualTo(1));
            Assert.That(rendered.FindComponents<Dropdown<int>>(), Has.Count.EqualTo(2));

            foreach (IRenderedComponent<Dropdown<string>> dropdown in rendered.FindComponents<Dropdown<string>>())
            {
                dropdown.Find("input").Focus();
            }
            foreach (IRenderedComponent<Dropdown<int?>> dropdown in rendered.FindComponents<Dropdown<int?>>())
            {
                dropdown.Find("input").Focus();
            }
            foreach (IRenderedComponent<Dropdown<int>> dropdown in rendered.FindComponents<Dropdown<int>>())
            {
                dropdown.Find("input").Focus();
            }

            Assert.That(rendered.FindAll("button.dropdown-item"), Is.Not.Empty);
            Assert.That(rendered.FindAll("button.dropdown-item").Select(item => item.TextContent.Trim()),
                Does.Contain("request"));
            Assert.That(rendered.FindComponent<Dropdown<int?>>().Instance.ElementToString(99), Is.Empty);
            Assert.That(rendered.FindComponents<Dropdown<int>>()[0].Instance.ElementToString(99), Is.Empty);
        }

        [Test]
        public async Task Display_RendersGroupsAndOpensTheEditor()
        {
            await using BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new AllowAllAuthStateProvider(Roles.Admin));
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());
            RecordingWorkflowApiConnection api = new();
            api.Respond(RequestQueries.getStateMatrixTransitionGroups,
                new List<StateMatrixTransitionGroup> { new() { Id = 8, Name = "Approval" } });
            api.Respond(RequestQueries.getWorkflowVisibilityGroups,
                new List<WorkflowVisibilityGroup> { new() { Id = 7, Name = "Operators" } });
            context.Services.AddSingleton<ApiConnection>(api);
            context.Services.AddLocalization();

            IRenderedComponent<EditStateMatrixTransitionGroups> rendered = context.Render<EditStateMatrixTransitionGroups>(parameters => parameters
                .Add(parameter => parameter.Display, true)
                .Add(parameter => parameter.States, [new WfState { Id = 1, Name = "Open" }]));

            rendered.WaitForAssertion(() => Assert.That(rendered.Markup, Does.Contain("Approval")));
            rendered.Find("button.btn-success").Click();

            Assert.That(GetField<bool>(rendered.Instance, "EditMode"), Is.True);
        }

        [Test]
        public async Task OnParametersSet_LoadsGroupsAndOpensRequestedGroup()
        {
            RecordingWorkflowApiConnection api = new();
            StateMatrixTransitionGroup group = new() { Id = 8, Name = "Requested", VisibilityGroupId = null, Exclusive = true };
            api.Respond(RequestQueries.getStateMatrixTransitionGroups, new List<StateMatrixTransitionGroup> { group });
            api.Respond(RequestQueries.getWorkflowVisibilityGroups, new List<WorkflowVisibilityGroup> { new() { Id = 3, Name = "Visible" } });
            EditStateMatrixTransitionGroups component = new();
            SetProperty(component, "apiConnection", api);
            SetProperty(component, "userConfig", new SimulatedUserConfig());
            SetProperty(component, "Display", true);
            SetProperty(component, "TransitionGroupIdToEdit", 8);

            await InvokeAsync(component, "OnParametersSetAsync");

            StateMatrixTransitionGroup editGroup = GetField<StateMatrixTransitionGroup>(component, "editGroup");
            Assert.Multiple(() =>
            {
                Assert.That(GetField<List<StateMatrixTransitionGroup>>(component, "transitionGroups"), Has.Count.EqualTo(1));
                Assert.That(GetField<List<WorkflowVisibilityGroup>>(component, "visibilityGroups"), Has.Count.EqualTo(1));
                Assert.That(GetField<bool>(component, "EditMode"), Is.True);
                Assert.That(editGroup.Name, Is.EqualTo("Requested"));
                Assert.That(editGroup.Exclusive, Is.False);
            });
        }

        [Test]
        public async Task OnParametersSet_ReportsRefreshErrors()
        {
            EditStateMatrixTransitionGroups component = new();
            Exception? reportedException = null;
            SetProperty(component, "apiConnection", new RecordingWorkflowApiConnection());
            SetProperty(component, "userConfig", new SimulatedUserConfig());
            SetProperty(component, "Display", true);
            SetProperty(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((exception, _, _, _) => reportedException = exception));

            await InvokeAsync(component, "OnParametersSetAsync");

            Assert.That(reportedException, Is.Not.Null);
        }

        [Test]
        public async Task OnParametersSet_DoesNotRefreshWhileAlreadyDisplayed()
        {
            RecordingWorkflowApiConnection api = new();
            EditStateMatrixTransitionGroups component = new();
            SetProperty(component, "apiConnection", api);
            SetProperty(component, "userConfig", new SimulatedUserConfig());
            SetProperty(component, "Display", true);

            await InvokeAsync(component, "OnParametersSetAsync");
            int initialCallCount = api.Calls.Count;
            await InvokeAsync(component, "OnParametersSetAsync");

            Assert.That(api.Calls, Has.Count.EqualTo(initialCallCount));
        }

        [Test]
        public async Task DeleteGroup_DeletesRefreshesAndRaisesChangedEvent()
        {
            RecordingWorkflowApiConnection api = new();
            api.Respond(RequestQueries.deleteStateMatrixTransitionGroup, new ReturnId { NewId = 8 });
            api.Respond(RequestQueries.getStateMatrixTransitionGroups, new List<StateMatrixTransitionGroup>());
            api.Respond(RequestQueries.getWorkflowVisibilityGroups, new List<WorkflowVisibilityGroup>());
            EditStateMatrixTransitionGroups component = new();
            bool changed = false;
            SetProperty(component, "apiConnection", api);
            SetProperty(component, "userConfig", new SimulatedUserConfig());
            SetProperty(component, "TransitionGroupsChanged", EventCallback.Factory.Create(new object(), () => changed = true));
            StateMatrixTransitionGroup group = new() { Id = 8, Name = "To delete" };

            Invoke(component, "RequestDeleteGroup", group);
            Assert.That(GetProperty<string>(component, "DeleteGroupMessage"), Does.Contain("To delete"));
            await InvokeAsync(component, "DeleteGroup");

            Assert.Multiple(() =>
            {
                Assert.That(GetField<bool>(component, "DeleteMode"), Is.True);
                Assert.That(changed, Is.True);
                Assert.That(api.Calls.Any(call => call.Query == RequestQueries.deleteStateMatrixTransitionGroup), Is.True);
            });
        }

        [Test]
        public async Task DeleteGroup_ReportsApiErrors()
        {
            EditStateMatrixTransitionGroups component = new();
            Exception? reportedException = null;
            SetProperty(component, "apiConnection", new RecordingWorkflowApiConnection());
            SetProperty(component, "userConfig", new SimulatedUserConfig());
            SetProperty(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((exception, _, _, _) => reportedException = exception));
            Invoke(component, "RequestDeleteGroup", new StateMatrixTransitionGroup { Id = 8, Name = "To delete" });

            await InvokeAsync(component, "DeleteGroup");

            Assert.That(reportedException, Is.Not.Null);
        }

        [Test]
        public async Task Save_ReportsApiErrors()
        {
            EditStateMatrixTransitionGroups component = new();
            Exception? reportedException = null;
            SetProperty(component, "apiConnection", new RecordingWorkflowApiConnection());
            SetProperty(component, "userConfig", new SimulatedUserConfig());
            SetProperty(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((exception, _, _, _) => reportedException = exception));
            SetField(component, "editGroup", new StateMatrixTransitionGroup { Name = "Group" });

            await InvokeAsync(component, "Save");

            Assert.That(reportedException, Is.Not.Null);
        }

        [Test]
        public void StateDisplayName_ContainsNameAndId()
        {
            Assert.Multiple(() =>
            {
                Assert.That(InvokeStatic("StateDisplayName", new WfState { Id = 42, Name = "Done" }), Is.EqualTo("Done (42)"));
                Assert.That(InvokeStatic("StateDisplayName", new object?[] { null }), Is.Empty);
            });
        }

        [Test]
        public void VisibilityGroupName_ResolvesKnownAndUnknownIds()
        {
            EditStateMatrixTransitionGroups component = new();
            SetField(component, "visibilityGroups", new List<WorkflowVisibilityGroup> { new() { Id = 3, Name = "Visible" } });

            Assert.Multiple(() =>
            {
                Assert.That(Invoke(component, "VisibilityGroupName", 3), Is.EqualTo("Visible"));
                Assert.That(Invoke(component, "VisibilityGroupName", 99), Is.EqualTo("-"));
                Assert.That(Invoke(component, "VisibilityGroupName", new object?[] { null }), Is.EqualTo("-"));
            });
        }

        [Test]
        public void DisplayAndRenderExclusiveFlag_HandleOptionalValues()
        {
            EditStateMatrixTransitionGroups component = new();
            SimulatedUserConfig userConfig = new();
            SetProperty(component, "userConfig", userConfig);
            StateMatrixTransitionGroup visibleGroup = new() { VisibilityGroupId = 3, Exclusive = true };
            StateMatrixTransitionGroup hiddenGroup = new() { VisibilityGroupId = null, Exclusive = true };

            Assert.Multiple(() =>
            {
                Assert.That(Invoke(component, "DisplayPhase", "   "), Is.EqualTo(userConfig.GetText("all")));
                Assert.That(Invoke(component, "DisplayPhase", "request"), Is.EqualTo(userConfig.GetText("request")));
                Assert.That(InvokeStatic("RenderExclusiveFlag", visibleGroup)?.ToString(), Is.Not.Empty);
                Assert.That(InvokeStatic("RenderExclusiveFlag", hiddenGroup)?.ToString(), Is.Empty);
            });
        }

        [Test]
        public async Task SaveTransitions_SendsRemovalsInsertionsAndSortOrderUpdates()
        {
            RecordingWorkflowApiConnection api = new();
            api.Respond(RequestQueries.replaceStateMatrixTransitionGroupTransitions, new object());
            EditStateMatrixTransitionGroups component = new();
            SetProperty(component, "apiConnection", api);
            SetProperty(component, "userConfig", new SimulatedUserConfig());
            SetField(component, "originalGroup", new StateMatrixTransitionGroup
            {
                Transitions =
                [
                    new() { FromStateId = 1, ToStateId = 2, SortOrder = 0 },
                    new() { FromStateId = 2, ToStateId = 3, SortOrder = 1 }
                ]
            });
            SetField(component, "editGroup", new StateMatrixTransitionGroup
            {
                Transitions =
                [
                    new() { FromStateId = 3, ToStateId = 4 },
                    new() { FromStateId = 1, ToStateId = 2 }
                ]
            });

            await InvokeAsync(component, "SaveTransitions", 12);

            JObject variables = JObject.FromObject(api.Calls.Single().Variables!);
            Assert.Multiple(() =>
            {
                Assert.That(variables["removedTransitions"], Has.Count.EqualTo(1));
                Assert.That((int?)variables["removedTransitions"]?[0]?["from_state_id"]?["_eq"], Is.EqualTo(2));
                Assert.That(variables["transitions"], Has.Count.EqualTo(2));
                Assert.That((int?)variables["transitions"]?[0]?["from_state_id"], Is.EqualTo(3));
                Assert.That((int?)variables["transitions"]?[0]?["sort_order"], Is.EqualTo(0));
                Assert.That((int?)variables["transitions"]?[1]?["from_state_id"], Is.EqualTo(1));
                Assert.That((int?)variables["transitions"]?[1]?["sort_order"], Is.EqualTo(1));
            });
        }

        [Test]
        public async Task SaveTransitions_DoesNotCallApiWhenNothingChanged()
        {
            RecordingWorkflowApiConnection api = new();
            StateMatrixTransitionGroup group = new()
            {
                Transitions = [new() { FromStateId = 1, ToStateId = 2, SortOrder = 0 }]
            };
            EditStateMatrixTransitionGroups component = new();
            SetProperty(component, "apiConnection", api);
            SetField(component, "originalGroup", (StateMatrixTransitionGroup)InvokeStatic("Clone", group)!);
            SetField(component, "editGroup", (StateMatrixTransitionGroup)InvokeStatic("Clone", group)!);

            await InvokeAsync(component, "SaveTransitions", 4);

            Assert.That(api.Calls, Is.Empty);
        }

        [TestCase(0, false)]
        [TestCase(15, true)]
        public async Task Save_UsesCorrectCreateOrUpdateVariableShape(int groupId, bool expectsId)
        {
            RecordingWorkflowApiConnection api = new();
            string mutation = groupId == 0 ? RequestQueries.createStateMatrixTransitionGroup : RequestQueries.updateStateMatrixTransitionGroup;
            api.Respond(mutation, new ReturnId { NewId = 15, UpdatedId = groupId });
            api.Respond(RequestQueries.getStateMatrixTransitionGroups, new List<StateMatrixTransitionGroup>());
            api.Respond(RequestQueries.getWorkflowVisibilityGroups, new List<WorkflowVisibilityGroup>());
            EditStateMatrixTransitionGroups component = new();
            SetProperty(component, "apiConnection", api);
            SetProperty(component, "userConfig", new SimulatedUserConfig());
            SetField(component, "editGroup", new StateMatrixTransitionGroup
            {
                Id = groupId,
                Name = "  Group  ",
                Description = "   ",
                Phase = " request ",
                VisibilityGroupId = 6,
                Exclusive = true
            });
            SetField(component, "originalGroup", new StateMatrixTransitionGroup { Id = groupId });

            await InvokeAsync(component, "Save");

            JObject variables = JObject.FromObject(api.Calls.First(call => call.Query == mutation).Variables!);
            Assert.Multiple(() =>
            {
                Assert.That((string?)variables["name"], Is.EqualTo("Group"));
                Assert.That(variables["description"]?.Type, Is.EqualTo(JTokenType.Null));
                Assert.That((string?)variables["phase"], Is.EqualTo("request"));
                Assert.That((int?)variables["visibilityGroupId"], Is.EqualTo(6));
                Assert.That((bool?)variables["exclusive"], Is.True);
                Assert.That(variables["id"] != null, Is.EqualTo(expectsId));
            });
        }

        [Test]
        public async Task Save_DisablesExclusiveWhenVisibilityGroupMissing()
        {
            RecordingWorkflowApiConnection api = new();
            api.Respond(RequestQueries.createStateMatrixTransitionGroup, new ReturnId { NewId = 15 });
            api.Respond(RequestQueries.getStateMatrixTransitionGroups, new List<StateMatrixTransitionGroup>());
            api.Respond(RequestQueries.getWorkflowVisibilityGroups, new List<WorkflowVisibilityGroup>());
            EditStateMatrixTransitionGroups component = new();
            SetProperty(component, "apiConnection", api);
            SetProperty(component, "userConfig", new SimulatedUserConfig());
            SetField(component, "editGroup", new StateMatrixTransitionGroup
            {
                Name = "Group",
                Phase = "request",
                VisibilityGroupId = null,
                Exclusive = true
            });
            SetField(component, "originalGroup", new StateMatrixTransitionGroup());

            await InvokeAsync(component, "Save");

            JObject variables = JObject.FromObject(api.Calls.First(call => call.Query == RequestQueries.createStateMatrixTransitionGroup).Variables!);
            Assert.That((bool?)variables["exclusive"], Is.False);
        }

        [Test]
        [NonParallelizable] // the log is captured by redirecting the process global console output
        public async Task Save_AuditsTheCreatedGroupIfStoringItsTransitionsFails()
        {
            RecordingWorkflowApiConnection api = new();
            api.Respond(RequestQueries.createStateMatrixTransitionGroup, new ReturnId { NewId = 15 });
            api.FailOnCall(RequestQueries.replaceStateMatrixTransitionGroupTransitions, 1);
            EditStateMatrixTransitionGroups component = new();
            SetProperty(component, "apiConnection", api);
            SetProperty(component, "userConfig", new SimulatedUserConfig());
            SetField(component, "editGroup", new StateMatrixTransitionGroup { Name = "Group", Transitions = [new() { FromStateId = 1, ToStateId = 2 }] });
            SetField(component, "originalGroup", new StateMatrixTransitionGroup());

            string log = await ConsoleOutput.CaptureAsync(() => InvokeAsync(component, "Save"));

            Assert.That(log, Does.Contain("Added transition group: Group (id=15)"));
            Assert.That(log, Does.Not.Contain("Changed transitions"));
        }

        [Test]
        public void CloseEditor_ClearsEditMode()
        {
            EditStateMatrixTransitionGroups component = new();
            SetField(component, "EditMode", true);

            Invoke(component, "CloseEditor");

            Assert.That(GetField<bool>(component, "EditMode"), Is.False);
        }

        [Test]
        public async Task CloseEditorView_ClosesEditorOrDirectPopup()
        {
            EditStateMatrixTransitionGroups component = new();
            SetField(component, "EditMode", true);
            await InvokeAsync(component, "CloseEditorView");
            Assert.That(GetField<bool>(component, "EditMode"), Is.False);

            bool displayChanged = true;
            SetProperty(component, "Display", true);
            SetProperty(component, "TransitionGroupIdToEdit", 8);
            SetProperty(component, "DisplayChanged", EventCallback.Factory.Create<bool>(new object(), value => displayChanged = value));
            SetField(component, "EditMode", true);

            await InvokeAsync(component, "CloseEditorView");

            Assert.Multiple(() =>
            {
                Assert.That(component.Display, Is.False);
                Assert.That(displayChanged, Is.False);
                Assert.That(GetField<bool>(component, "EditMode"), Is.False);
            });
        }

        private static object? InvokeStatic(string methodName, params object?[] parameters)
        {
            MethodInfo method = typeof(EditStateMatrixTransitionGroups).GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new MissingMethodException(typeof(EditStateMatrixTransitionGroups).FullName, methodName);
            return method.Invoke(null, parameters);
        }
    }
}
