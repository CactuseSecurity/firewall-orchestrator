using FWO.Data.Workflow;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class WfStateTest
    {
        private static readonly int[] kExpectedPolicyIds = [1, 2];

        [Test]
        public void ActionList_ReturnsCommaSeparatedNames()
        {
            WfState state = new()
            {
                Actions =
                [
                    new WfStateActionDataHelper { Action = new WfStateAction { Name = "A" } },
                    new WfStateActionDataHelper { Action = new WfStateAction { Name = "B" } }
                ]
            };

            string list = state.ActionList();

            Assert.That(list, Is.EqualTo("A, B"));
        }

        private static WfStateActionDataHelper StateAction(int sortOrder, int id, StateActionTypes type,
            WfObjectScopes scope = WfObjectScopes.Ticket, StateActionEvents stateActionEvent = StateActionEvents.OnSet)
        {
            return new WfStateActionDataHelper
            {
                SortOrder = sortOrder,
                Action = new WfStateAction { Id = id, Name = type.ToString(), ActionType = type.ToString(), Scope = scope.ToString(), Event = stateActionEvent.ToString() }
            };
        }

        [Test]
        public void CreatesExtRequestsBeforeImplTasks_ExternalRequestsSortedFirst_IsReported()
        {
            WfState state = new() { Actions = [StateAction(1, 2, StateActionTypes.CreateExtRequests), StateAction(2, 1, StateActionTypes.CreateImplTasks)] };

            Assert.That(state.CreatesExtRequestsBeforeImplTasks(), Is.True);
        }

        [Test]
        public void CreatesExtRequestsBeforeImplTasks_ImplementationTasksFirst_IsNotReported()
        {
            WfState state = new() { Actions = [StateAction(2, 2, StateActionTypes.CreateExtRequests), StateAction(1, 1, StateActionTypes.CreateImplTasks)] };

            Assert.That(state.CreatesExtRequestsBeforeImplTasks(), Is.False);
        }

        [Test]
        public void CreatesExtRequestsBeforeImplTasks_EqualSortOrder_FollowsTheActionId()
        {
            WfState extRequestsFirst = new() { Actions = [StateAction(0, 1, StateActionTypes.CreateExtRequests), StateAction(0, 2, StateActionTypes.CreateImplTasks)] };
            WfState implTasksFirst = new() { Actions = [StateAction(0, 2, StateActionTypes.CreateExtRequests), StateAction(0, 1, StateActionTypes.CreateImplTasks)] };

            using (Assert.EnterMultipleScope())
            {
                Assert.That(extRequestsFirst.CreatesExtRequestsBeforeImplTasks(), Is.True);
                Assert.That(implTasksFirst.CreatesExtRequestsBeforeImplTasks(), Is.False);
            }
        }

        [Test]
        public void CreatesExtRequestsBeforeImplTasks_ButtonOrOtherScope_IsNotReported()
        {
            WfState button = new()
            {
                Actions = [StateAction(1, 3, StateActionTypes.CreateExtRequests, stateActionEvent: StateActionEvents.OfferButton), StateAction(2, 1, StateActionTypes.CreateImplTasks)]
            };
            WfState otherScope = new()
            {
                Actions = [StateAction(1, 2, StateActionTypes.CreateExtRequests, WfObjectScopes.RequestTask), StateAction(2, 1, StateActionTypes.CreateImplTasks)]
            };
            WfState onlyOne = new() { Actions = [StateAction(1, 2, StateActionTypes.CreateExtRequests)] };

            using (Assert.EnterMultipleScope())
            {
                Assert.That(button.CreatesExtRequestsBeforeImplTasks(), Is.False);
                Assert.That(otherScope.CreatesExtRequestsBeforeImplTasks(), Is.False);
                Assert.That(onlyOne.CreatesExtRequestsBeforeImplTasks(), Is.False);
            }
        }

        [Test]
        public void CopyConstructor_CopiesFields()
        {
            WfState original = new()
            {
                Id = 3,
                Name = "state",
                AutomaticOnly = true,
                IconType = nameof(WfStateIconType.Rework),
                Actions =
                [
                    new WfStateActionDataHelper { Action = new WfStateAction { Name = "A" } }
                ]
            };

            WfState copy = new(original);

            Assert.That(copy.Id, Is.EqualTo(3));
            Assert.That(copy.Name, Is.EqualTo("state"));
            Assert.That(copy.AutomaticOnly, Is.True);
            Assert.That(copy.IconType, Is.EqualTo(nameof(WfStateIconType.Rework)));
            Assert.That(copy.Actions, Is.EqualTo(original.Actions));
        }

        [Test]
        public void CopyConstructor_CopiesStateActionLinks()
        {
            WfStateAction originalAction = new()
            {
                Id = 11,
                Name = "action",
                StateActions =
                [
                    new WfStateActionStateHelper
                    {
                        SortOrder = 7,
                        State = new WfState { Id = 8, Name = "linked-state" }
                    }
                ]
            };

            WfStateAction copy = new(originalAction);

            Assert.That(copy.StateActions, Is.Not.SameAs(originalAction.StateActions));
            Assert.That(copy.StateActions, Has.Count.EqualTo(1));
            Assert.That(copy.StateActions[0].SortOrder, Is.EqualTo(7));
            Assert.That(copy.StateActions[0].State.Id, Is.EqualTo(8));
            Assert.That(copy.StateActions[0].State.Name, Is.EqualTo("linked-state"));
        }

        [Test]
        public void StateCount_ReturnsNumberOfLinks()
        {
            WfStateAction action = new()
            {
                StateActions =
                [
                    new WfStateActionStateHelper(),
                    new WfStateActionStateHelper()
                ]
            };

            Assert.That(action.StateCount, Is.EqualTo(2));
        }

        [Test]
        public void Automatic_DefaultsToFalse()
        {
            WfState state = new();

            Assert.That(state.AutomaticOnly, Is.False);
        }

        [Test]
        public void IsReadonlyType_ReturnsTrueForReadonlyActions()
        {
            Assert.That(WfStateAction.IsReadonlyType(StateActionTypes.TrafficPathAnalysis.ToString()), Is.True);
            Assert.That(WfStateAction.IsReadonlyType(StateActionTypes.DisplayConnection.ToString()), Is.True);
        }

        [Test]
        public void IsReadonlyType_ReturnsFalseForOtherActions()
        {
            Assert.That(WfStateAction.IsReadonlyType(StateActionTypes.SendEmail.ToString()), Is.False);
            Assert.That(WfStateAction.IsReadonlyType("NotAType"), Is.False);
        }

        [Test]
        public void TryParseAutoPromoteParams_ParsesLegacyStateId()
        {
            bool parsed = WfStateAction.TryParseAutoPromoteParams("7", out int? toStateId, out ConditionalAutoPromoteParams? conditionalParams);

            Assert.That(parsed, Is.True);
            Assert.That(toStateId, Is.EqualTo(7));
            Assert.That(conditionalParams, Is.Null);
        }

        [Test]
        public void TryParseAutoPromoteParams_ParsesConditionalPayload()
        {
            string payload = "{\"to_be_called\":\"PolicyCheck\",\"policy_ids\":[1,2],\"check_result_label\":\"policy_check\",\"if_compliant_state\":3,\"if_not_compliant_state\":4}";

            bool parsed = WfStateAction.TryParseAutoPromoteParams(payload, out int? toStateId, out ConditionalAutoPromoteParams? conditionalParams);

            Assert.That(parsed, Is.True);
            Assert.That(toStateId, Is.Null);
            Assert.That(conditionalParams, Is.Not.Null);
            Assert.That(conditionalParams?.ToBeCalled, Is.EqualTo(ToBeCalled.PolicyCheck));
            Assert.That(conditionalParams?.PolicyIds, Is.EqualTo(kExpectedPolicyIds));
            Assert.That(conditionalParams?.CheckResultLabel, Is.EqualTo("policy_check"));
            Assert.That(conditionalParams?.IfCompliantState, Is.EqualTo(3));
            Assert.That(conditionalParams?.IfNotCompliantState, Is.EqualTo(4));
        }

        [Test]
        public void TryParseAutoPromoteParams_ParsesSimpleJsonState()
        {
            bool parsed = WfStateAction.TryParseAutoPromoteParams("{\"to_state_id\":7}", out int? toStateId,
                out ConditionalAutoPromoteParams? conditionalParams);

            Assert.Multiple(() =>
            {
                Assert.That(parsed, Is.True);
                Assert.That(toStateId, Is.EqualTo(7));
                Assert.That(conditionalParams, Is.Null);
            });
        }

        [Test]
        public void TryParseAutoPromoteParams_ParsesAutomaticStateWithConfirmation()
        {
            string payload = "{\"to_state_id\":-1,\"confirm_ui_message\":true}";

            bool parsed = WfStateAction.TryParseAutoPromoteParams(payload, out int? toStateId,
                out ConditionalAutoPromoteParams? conditionalParams);

            Assert.Multiple(() =>
            {
                Assert.That(parsed, Is.True);
                Assert.That(toStateId, Is.Null);
                Assert.That(conditionalParams, Is.Null);
                Assert.That(WfStateAction.HasConfirmUiMessage(payload), Is.True);
            });
        }

        [Test]
        public void TryParseAutoPromoteParams_MapsLegacyAutomaticStateToFallback()
        {
            bool parsed = WfStateAction.TryParseAutoPromoteParams("-1", out int? toStateId,
                out ConditionalAutoPromoteParams? conditionalParams);

            Assert.Multiple(() =>
            {
                Assert.That(parsed, Is.True);
                Assert.That(toStateId, Is.Null);
                Assert.That(conditionalParams, Is.Null);
            });
        }

        [Test]
        public void WfStateActionParsers_RejectInvalidOrUnsupportedValues()
        {
            Assert.Multiple(() =>
            {
                Assert.That(WfStateAction.TryParseAutoPromoteParams("not-json", out _, out _), Is.False);
                Assert.That(WfStateAction.HasConfirmUiMessage("not-json"), Is.False);
                Assert.That(WfStateAction.HasConfirmUiMessage("7"), Is.False);
                Assert.That(WfStateAction.HasConfirmUiMessage("{\"confirm_ui_message\":false}"), Is.False);
            });
        }
    }
}
