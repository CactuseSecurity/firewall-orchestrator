using System.Reflection;
using System.Text.Json;
using FWO.Api.Client;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Tests that the conditional auto-forward with policy check decides per request task (together with its bundle)
    /// for the request task, approval and implementation task scopes, and for all access tasks for the ticket scope.
    /// </summary>
    [TestFixture]
    internal class ActionHandlerPolicyCheckScopeTest
    {
        private const int kCheckedState = 1;
        private const int kCompliantState = 2;
        private const int kNotCompliantState = 3;
        private const int kPolicyId = 5;
        private const long kTicketId = 40;
        private const long kCompliantTaskId = 41;
        private const long kViolatingTaskId = 42;
        private const long kGroupTaskId = 43;
        private const long kDeleteTaskId = 44;
        private const long kOtherTaskId = 45;
        private const long kUnknownTaskId = 99;
        private const string kResultLabel = "policy_check";
        private const string kBundleId = "bundle-41-42";
        private const string kGroupName = "app-servers";
        private const string kTrue = "true";
        private const string kFalse = "false";

        [Test]
        public async Task RequestTaskScope_MixedResults_OnlyCompliantTaskMovesToCompliantState()
        {
            WfTicket ticket = CreateTicket(CreateAccessTask(kCompliantTaskId), CreateAccessTask(kViolatingTaskId), CreateGroupTask());
            PerTaskPolicyChecker checker = new(kViolatingTaskId);
            ActionHandler handler = await CreateHandler(ticket, checker);

            await PerformForAccessTasks(handler, ticket);

            Assert.Multiple(() =>
            {
                Assert.That(TaskById(ticket, kCompliantTaskId).StateId, Is.EqualTo(kCompliantState));
                Assert.That(TaskById(ticket, kViolatingTaskId).StateId, Is.EqualTo(kNotCompliantState));
                Assert.That(checker.CheckedTaskIds, Is.EqualTo(new List<List<long>>
                {
                    new() { kCompliantTaskId, kGroupTaskId },
                    new() { kViolatingTaskId, kGroupTaskId }
                }));
            });
        }

        [Test]
        public async Task RequestTaskScope_MixedResults_StoresOwnResultAndLabelPerTask()
        {
            WfTicket ticket = CreateTicket(CreateAccessTask(kCompliantTaskId), CreateAccessTask(kViolatingTaskId));
            ActionHandler handler = await CreateHandler(ticket, new PerTaskPolicyChecker(kViolatingTaskId));

            await PerformForAccessTasks(handler, ticket, kResultLabel);

            Assert.Multiple(() =>
            {
                Assert.That(TaskById(ticket, kCompliantTaskId).GetAddInfoValue(kResultLabel), Is.EqualTo(kTrue));
                Assert.That(TaskById(ticket, kViolatingTaskId).GetAddInfoValue(kResultLabel), Is.EqualTo(kFalse));
                Assert.That(RequestTaskCompliance.StoredResult(TaskById(ticket, kCompliantTaskId)), Is.True);
                Assert.That(RequestTaskCompliance.StoredResult(TaskById(ticket, kViolatingTaskId)), Is.False);
            });
        }

        [Test]
        public async Task TicketScope_MixedResults_FailsAndLabelsEachTask()
        {
            WfTicket ticket = CreateTicket(CreateAccessTask(kCompliantTaskId), CreateAccessTask(kViolatingTaskId));
            ActionHandler handler = await CreateHandler(ticket, new PerTaskPolicyChecker(kViolatingTaskId));

            bool result = await ExecutePolicyCheck(handler, ticket, WfObjectScopes.Ticket, kResultLabel);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.False);
                Assert.That(TaskById(ticket, kCompliantTaskId).GetAddInfoValue(kResultLabel), Is.EqualTo(kTrue));
                Assert.That(TaskById(ticket, kViolatingTaskId).GetAddInfoValue(kResultLabel), Is.EqualTo(kFalse));
            });
        }

        [Test]
        public async Task TicketScope_AllCompliant_Passes()
        {
            WfTicket ticket = CreateTicket(CreateAccessTask(kCompliantTaskId), CreateAccessTask(kViolatingTaskId));
            ActionHandler handler = await CreateHandler(ticket, new PerTaskPolicyChecker());

            bool result = await ExecutePolicyCheck(handler, ticket, WfObjectScopes.Ticket);

            Assert.That(result, Is.True);
        }

        [Test]
        public async Task BundledTasks_MixedResults_BundleMovesTogetherToNotCompliantState()
        {
            WfTicket ticket = CreateTicket(CreateAccessTask(kCompliantTaskId, kBundleId), CreateAccessTask(kViolatingTaskId, kBundleId));
            PerTaskPolicyChecker checker = new(kViolatingTaskId);
            ActionHandler handler = await CreateHandler(ticket, checker, considerBundling: true);

            await PerformForAccessTasks(handler, ticket);

            Assert.Multiple(() =>
            {
                Assert.That(TaskById(ticket, kCompliantTaskId).StateId, Is.EqualTo(kNotCompliantState));
                Assert.That(TaskById(ticket, kViolatingTaskId).StateId, Is.EqualTo(kNotCompliantState));
                Assert.That(checker.CheckedTaskIds[0], Is.EqualTo(new List<long> { kCompliantTaskId, kViolatingTaskId }));
            });
        }

        [Test]
        public async Task BundledTasks_AllCompliant_BundleMovesTogetherToCompliantState()
        {
            WfTicket ticket = CreateTicket(CreateAccessTask(kCompliantTaskId, kBundleId), CreateAccessTask(kViolatingTaskId, kBundleId));
            ActionHandler handler = await CreateHandler(ticket, new PerTaskPolicyChecker(), considerBundling: true);

            await PerformForAccessTasks(handler, ticket);

            Assert.Multiple(() =>
            {
                Assert.That(TaskById(ticket, kCompliantTaskId).StateId, Is.EqualTo(kCompliantState));
                Assert.That(TaskById(ticket, kViolatingTaskId).StateId, Is.EqualTo(kCompliantState));
            });
        }

        [Test]
        public async Task BundlingNotConsidered_BundleIdIsIgnored()
        {
            WfTicket ticket = CreateTicket(CreateAccessTask(kCompliantTaskId, kBundleId), CreateAccessTask(kViolatingTaskId, kBundleId));
            ActionHandler handler = await CreateHandler(ticket, new PerTaskPolicyChecker(kViolatingTaskId), considerBundling: false);

            await PerformForAccessTasks(handler, ticket);

            Assert.Multiple(() =>
            {
                Assert.That(TaskById(ticket, kCompliantTaskId).StateId, Is.EqualTo(kCompliantState));
                Assert.That(TaskById(ticket, kViolatingTaskId).StateId, Is.EqualTo(kNotCompliantState));
            });
        }

        [TestCase(kCompliantTaskId, true)]
        [TestCase(kViolatingTaskId, false)]
        public async Task ApprovalScope_RequestTaskOfTheApprovalDecides(long requestTaskId, bool expectedResult)
        {
            WfTicket ticket = CreateTicket(CreateAccessTask(kCompliantTaskId), CreateAccessTask(kViolatingTaskId));
            ActionHandler handler = await CreateHandler(ticket, new PerTaskPolicyChecker(kViolatingTaskId));

            bool result = await ExecutePolicyCheck(handler, new WfApproval { Id = 1, TaskId = requestTaskId }, WfObjectScopes.Approval);

            Assert.That(result, Is.EqualTo(expectedResult));
        }

        [TestCase(kCompliantTaskId, true)]
        [TestCase(kViolatingTaskId, false)]
        public async Task ImplementationTaskScope_RequestTaskOfTheImplementationTaskDecides(long requestTaskId, bool expectedResult)
        {
            WfTicket ticket = CreateTicket(CreateAccessTask(kCompliantTaskId), CreateAccessTask(kViolatingTaskId));
            ActionHandler handler = await CreateHandler(ticket, new PerTaskPolicyChecker(kViolatingTaskId));

            bool result = await ExecutePolicyCheck(handler, new WfImplTask { Id = 1, ReqTaskId = requestTaskId }, WfObjectScopes.ImplementationTask);

            Assert.That(result, Is.EqualTo(expectedResult));
        }

        [Test]
        public async Task RequestTaskScope_GroupTask_CountsAsCompliantWithoutCheck()
        {
            WfTicket ticket = CreateTicket(CreateAccessTask(kViolatingTaskId), CreateGroupTask());
            PerTaskPolicyChecker checker = new(kViolatingTaskId);
            ActionHandler handler = await CreateHandler(ticket, checker);

            bool result = await ExecutePolicyCheck(handler, TaskById(ticket, kGroupTaskId), WfObjectScopes.RequestTask);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(checker.CheckedTaskIds, Is.Empty);
            });
        }

        [Test]
        public async Task RequestTaskScope_DeletionWithRuleElements_CountsAsCompliantAndIsLabelled()
        {
            WfReqTask deleteTask = CreateAccessTask(kDeleteTaskId);
            deleteTask.RequestAction = nameof(RequestAction.delete);
            WfTicket ticket = CreateTicket(CreateAccessTask(kViolatingTaskId), deleteTask);
            PerTaskPolicyChecker checker = new(kViolatingTaskId);
            ActionHandler handler = await CreateHandler(ticket, checker);

            bool result = await ExecutePolicyCheck(handler, deleteTask, WfObjectScopes.RequestTask, kResultLabel);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(checker.CheckedTaskIds, Is.Empty);
                Assert.That(deleteTask.GetAddInfoValue(kResultLabel), Is.EqualTo(kTrue));
            });
        }

        [TestCase(nameof(WfTaskType.group_delete))]
        [TestCase(nameof(WfTaskType.new_interface))]
        [TestCase(nameof(WfTaskType.rule_delete))]
        public async Task RequestTaskScope_TaskWithoutRule_CountsAsCompliantWithoutCheck(string taskType)
        {
            WfReqTask otherTask = CreateTask(kOtherTaskId, taskType);
            WfTicket ticket = CreateTicket(CreateAccessTask(kViolatingTaskId), otherTask);
            PerTaskPolicyChecker checker = new(kViolatingTaskId);
            ActionHandler handler = await CreateHandler(ticket, checker);

            bool result = await ExecutePolicyCheck(handler, otherTask, WfObjectScopes.RequestTask);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(checker.CheckedTaskIds, Is.Empty);
            });
        }

        [TestCase(nameof(WfTaskType.group_delete), true)]
        [TestCase(nameof(WfTaskType.generic), false)]
        public async Task ApprovalScope_ApprovalOfTaskWithoutCheckableRule_DependsOnTaskType(string taskType, bool expectedResult)
        {
            WfTicket ticket = CreateTicket(CreateAccessTask(kCompliantTaskId), CreateTask(kOtherTaskId, taskType));
            PerTaskPolicyChecker checker = new();
            ActionHandler handler = await CreateHandler(ticket, checker);

            bool result = await ExecutePolicyCheck(handler, new WfApproval { Id = 1, TaskId = kOtherTaskId }, WfObjectScopes.Approval);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.EqualTo(expectedResult));
                Assert.That(checker.CheckedTaskIds, Is.Empty);
            });
        }

        [Test]
        public async Task RequestTaskScope_GenericTask_IsNotCompliantWithoutCheck()
        {
            WfReqTask genericTask = CreateTask(kOtherTaskId, nameof(WfTaskType.generic));
            WfTicket ticket = CreateTicket(CreateAccessTask(kCompliantTaskId), genericTask);
            PerTaskPolicyChecker checker = new();
            ActionHandler handler = await CreateHandler(ticket, checker);

            bool result = await ExecutePolicyCheck(handler, genericTask, WfObjectScopes.RequestTask);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.False);
                Assert.That(checker.CheckedTaskIds, Is.Empty);
            });
        }

        [TestCase(nameof(WfTaskType.access))]
        [TestCase(nameof(WfTaskType.rule_modify))]
        public async Task RequestTaskScope_RuleWithoutService_IsNotCompliantWithoutCheck(string taskType)
        {
            WfReqTask incompleteTask = CreateTask(kOtherTaskId, taskType,
                new WfReqElement { Field = nameof(ElemFieldType.source), IpString = "10.0.0.1/32", Name = "src" },
                new WfReqElement { Field = nameof(ElemFieldType.destination), IpString = "10.0.1.1/32", Name = "dst" });
            WfTicket ticket = CreateTicket(CreateAccessTask(kCompliantTaskId), incompleteTask);
            PerTaskPolicyChecker checker = new();
            ActionHandler handler = await CreateHandler(ticket, checker);

            bool result = await ExecutePolicyCheck(handler, incompleteTask, WfObjectScopes.RequestTask);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.False);
                Assert.That(checker.CheckedTaskIds, Is.Empty);
            });
        }

        [Test]
        public async Task RequestTaskScope_TaskNotInTicket_IsNotCompliant()
        {
            WfTicket ticket = CreateTicket(CreateAccessTask(kCompliantTaskId));
            PerTaskPolicyChecker checker = new();
            ActionHandler handler = await CreateHandler(ticket, checker);

            bool result = await ExecutePolicyCheck(handler, CreateAccessTask(kUnknownTaskId), WfObjectScopes.RequestTask);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.False);
                Assert.That(checker.CheckedTaskIds, Is.Empty);
            });
        }

        [Test]
        public async Task RequestTaskScope_CheckerWithoutPerTaskResults_UsesOverallCheckOfTheCallingTask()
        {
            WfTicket ticket = CreateTicket(CreateAccessTask(kCompliantTaskId), CreateAccessTask(kViolatingTaskId), CreateGroupTask());
            OverallOnlyPolicyChecker checker = new(kViolatingTaskId);
            ActionHandler handler = await CreateHandler(ticket, checker);

            bool result = await ExecutePolicyCheck(handler, TaskById(ticket, kCompliantTaskId), WfObjectScopes.RequestTask);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(checker.CheckedTaskIds, Is.EqualTo(new List<long> { kCompliantTaskId, kGroupTaskId }));
            });
        }

        /// <summary>
        /// Creates an action handler whose workflow has the checked state with the conditional policy check action
        /// and the target states, on a workflow handler holding the ticket.
        /// </summary>
        private static async Task<ActionHandler> CreateHandler(WfTicket ticket, IRequestedRulePolicyChecker checker, bool considerBundling = false)
        {
            WfHandler wfHandler = new()
            {
                ActTicket = ticket,
                userConfig = new SimulatedUserConfig { ReqConsiderBundling = considerBundling },
                MasterStateMatrix = CreateMatrix()
            };
            wfHandler.TicketList.Add(ticket);
            SetMatricesForAllTaskTypes(wfHandler);
            ActionHandler handler = new(new EmptyApiConnection(), wfHandler, null, true, checker);
            WfStateAction action = CreateAction();
            await handler.Init(
            [
                new WfState { Id = kCheckedState, Actions = [new WfStateActionDataHelper { Action = action }] },
                new WfState { Id = kCompliantState },
                new WfState { Id = kNotCompliantState }
            ]);
            return handler;
        }

        private static void SetMatricesForAllTaskTypes(WfHandler wfHandler)
        {
            FieldInfo matrixField = typeof(WfHandler).GetField("stateMatrixDict", BindingFlags.NonPublic | BindingFlags.Instance)!;
            StateMatrixDict matrices = (StateMatrixDict)matrixField.GetValue(wfHandler)!;
            foreach (WfTaskType taskType in Enum.GetValues<WfTaskType>())
            {
                matrices.Matrices[taskType.ToString()] = CreateMatrix();
            }
        }

        private static StateMatrix CreateMatrix()
        {
            return new StateMatrix
            {
                LowestInputState = 0,
                LowestStartedState = kCompliantState,
                LowestEndState = kNotCompliantState + kCompliantState
            };
        }

        private static WfStateAction CreateAction(string checkResultLabel = "")
        {
            return new WfStateAction
            {
                Name = "policy check",
                ActionType = nameof(StateActionTypes.AutoPromote),
                Scope = nameof(WfObjectScopes.RequestTask),
                TaskType = nameof(WfTaskType.access),
                Event = nameof(StateActionEvents.OnSet),
                ExternalParams = JsonSerializer.Serialize(new ConditionalAutoPromoteParams
                {
                    ToBeCalled = ToBeCalled.PolicyCheck,
                    PolicyIds = [kPolicyId],
                    CheckResultLabel = checkResultLabel,
                    IfCompliantState = kCompliantState,
                    IfNotCompliantState = kNotCompliantState
                })
            };
        }

        /// <summary>
        /// Performs the action for each access task still in the checked state, one after the other, like the middleware
        /// does for the request tasks entering the state.
        /// </summary>
        private static async Task PerformForAccessTasks(ActionHandler handler, WfTicket ticket, string checkResultLabel = "")
        {
            List<long> accessTaskIds = [.. ticket.Tasks.Where(task => task.TaskType == nameof(WfTaskType.access)).Select(task => task.Id)];
            WfStateAction action = CreateAction(checkResultLabel);
            foreach (long taskId in accessTaskIds)
            {
                WfReqTask task = TaskById(ticket, taskId);
                if (task.StateId == kCheckedState)
                {
                    await handler.PerformAction(action, task, WfObjectScopes.RequestTask, null, ticket.Id);
                }
            }
        }

        private static async Task<bool> ExecutePolicyCheck(ActionHandler handler, WfStatefulObject statefulObject, WfObjectScopes scope,
            string checkResultLabel = "")
        {
            MethodInfo method = typeof(ActionHandler).GetMethod("ExecutePolicyCheck", BindingFlags.NonPublic | BindingFlags.Instance)!;
            List<int> policyIds = [kPolicyId];
            return await (Task<bool>)method.Invoke(handler, [policyIds, checkResultLabel, statefulObject, scope])!;
        }

        private static WfTicket CreateTicket(params WfReqTask[] tasks)
        {
            return new WfTicket { Id = kTicketId, StateId = kCheckedState, Tasks = [.. tasks] };
        }

        private static WfReqTask TaskById(WfTicket ticket, long taskId)
        {
            return ticket.Tasks.Single(task => task.Id == taskId);
        }

        private static WfReqTask CreateAccessTask(long id, string bundleId = "")
        {
            WfReqTask task = new()
            {
                Id = id,
                TicketId = kTicketId,
                TaskType = nameof(WfTaskType.access),
                StateId = kCheckedState,
                Elements =
                [
                    new WfReqElement { Field = nameof(ElemFieldType.source), IpString = "10.0.0.1/32", Name = "src" },
                    new WfReqElement { Field = nameof(ElemFieldType.destination), IpString = "10.0.1.1/32", Name = "dst" },
                    new WfReqElement { Field = nameof(ElemFieldType.service), Port = 443, ProtoId = 6, Name = "https" }
                ]
            };
            if (bundleId != "")
            {
                task.SetAddInfo(AdditionalInfoKeys.FlowBundleId, bundleId);
            }
            return task;
        }

        private static WfReqTask CreateTask(long id, string taskType, params WfReqElement[] elements)
        {
            return new WfReqTask
            {
                Id = id,
                TicketId = kTicketId,
                TaskType = taskType,
                StateId = kCheckedState,
                Elements = [.. elements]
            };
        }

        private static WfReqTask CreateGroupTask()
        {
            WfReqTask task = new()
            {
                Id = kGroupTaskId,
                TicketId = kTicketId,
                TaskType = nameof(WfTaskType.group_create),
                StateId = kCheckedState,
                Elements = [new WfReqElement { Field = nameof(ElemFieldType.source), IpString = "10.0.2.1/32", Name = "member" }]
            };
            task.SetAddInfo(AdditionalInfoKeys.GrpName, kGroupName);
            return task;
        }

        /// <summary>A checker returning a result per checked task; the given tasks violate the policies.</summary>
        private sealed class PerTaskPolicyChecker(params long[] violatingTaskIds) : IRequestedRulePolicyChecker
        {
            private static readonly IReadOnlyList<string> kNoReasons = [];
            private static readonly IReadOnlyList<string> kViolationReasons = ["violation"];

            public List<List<long>> CheckedTaskIds { get; } = [];

            public Task<bool> AreRequestTasksCompliant(IEnumerable<int> policyIds, IEnumerable<WfReqTask> requestTasks)
            {
                throw new AssertionException("The overall check must not be used by a checker with per-task results.");
            }

            public Task<IReadOnlyDictionary<long, RequestTaskComplianceResult>> CheckRequestTasks(IEnumerable<int> policyIds, IEnumerable<WfReqTask> requestTasks)
            {
                List<WfReqTask> tasks = [.. requestTasks];
                CheckedTaskIds.Add([.. tasks.Select(task => task.Id)]);
                Dictionary<long, RequestTaskComplianceResult> results = [];
                foreach (WfReqTask task in tasks.Where(RequestTaskCompliance.IsCheckedTask))
                {
                    bool compliant = !violatingTaskIds.Contains(task.Id);
                    results[task.Id] = new RequestTaskComplianceResult(task.Id, compliant, compliant ? kNoReasons : kViolationReasons);
                }
                return Task.FromResult<IReadOnlyDictionary<long, RequestTaskComplianceResult>>(results);
            }
        }

        /// <summary>A checker that only implements the overall check: compliant unless a given task is checked.</summary>
        private sealed class OverallOnlyPolicyChecker(params long[] violatingTaskIds) : IRequestedRulePolicyChecker
        {
            public List<long>? CheckedTaskIds { get; private set; }

            public Task<bool> AreRequestTasksCompliant(IEnumerable<int> policyIds, IEnumerable<WfReqTask> requestTasks)
            {
                CheckedTaskIds = [.. requestTasks.Select(task => task.Id)];
                return Task.FromResult(!CheckedTaskIds.Any(violatingTaskIds.Contains));
            }
        }

        private sealed class EmptyApiConnection : JobTestApiConnectionBase
        {
            protected override Task<QueryResponseType> HandleQueryAsync<QueryResponseType>(string query, object? variables,
                string? operationName, QueryChunkingOptions? chunkingOptions)
            {
                return ReturnEmptyOrDefault<QueryResponseType>();
            }
        }
    }
}
