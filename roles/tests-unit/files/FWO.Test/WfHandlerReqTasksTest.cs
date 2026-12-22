using FWO.Data;
using FWO.Services;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data.Flow;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;
using System.Reflection;
using System.Text.Json;

namespace FWO.Test
{
    [TestFixture]
    internal class WfHandlerReqTasksTest
    {
        private static readonly List<WfState> kRequestedStates = [new WfState { Id = 1, Name = "requested" }];
        private static readonly List<string> kForbiddenServiceReason = ["forbidden service"];
        // ids of the stm_action seed data: accept (allowed) and drop (not allowed)
        private const int kAllowingRuleActionId = 1;
        private const int kBlockingRuleActionId = 2;

        private static void SetMatrix(WfHandler handler, string taskType, StateMatrix? matrix = null)
        {
            FieldInfo? field = typeof(WfHandler).GetField("stateMatrixDict", BindingFlags.NonPublic | BindingFlags.Instance);
            StateMatrixDict dict = (StateMatrixDict)(field?.GetValue(handler) ?? new StateMatrixDict());
            dict.Matrices[taskType] = matrix ?? new StateMatrix();
        }

        [Test]
        public void SetReqTaskMode_SetsFlags()
        {
            WfHandler handler = new();

            handler.SetReqTaskMode(ObjAction.add);

            Assert.That(handler.DisplayReqTaskMode, Is.True);
            Assert.That(handler.EditReqTaskMode, Is.True);
            Assert.That(handler.AddReqTaskMode, Is.True);
            Assert.That(handler.PlanReqTaskMode, Is.False);
        }

        [Test]
        public void SetReqTaskPopUpOpt_SetsFlags()
        {
            WfHandler handler = new();

            handler.SetReqTaskPopUpOpt(ObjAction.displayAssign);
            Assert.That(handler.DisplayAssignReqTaskMode, Is.True);

            handler.SetReqTaskPopUpOpt(ObjAction.displayApprovals);
            Assert.That(handler.DisplayApprovalReqMode, Is.True);

            handler.SetReqTaskPopUpOpt(ObjAction.displayPromote);
            Assert.That(handler.DisplayPromoteReqTaskMode, Is.True);

            handler.SetReqTaskPopUpOpt(ObjAction.displayApprove);
            Assert.That(handler.DisplayApproveMode, Is.True);

            handler.SetReqTaskPopUpOpt(ObjAction.displayPathAnalysis);
            Assert.That(handler.DisplayPathAnalysisMode, Is.True);

            handler.SetReqTaskPopUpOpt(ObjAction.displayDelete);
            Assert.That(handler.DisplayDeleteReqTaskMode, Is.True);

            handler.SetReqTaskPopUpOpt(ObjAction.displayComment);
            Assert.That(handler.DisplayReqTaskCommentMode, Is.True);
        }

        [Test]
        public void ResetReqTaskActions_ClearsFlags()
        {
            WfHandler handler = new();
            handler.DisplayReqTaskMode = true;
            handler.EditReqTaskMode = true;
            handler.AddReqTaskMode = true;
            handler.PlanReqTaskMode = true;
            handler.DisplayAssignReqTaskMode = true;
            handler.DisplayApprovalReqMode = true;
            handler.DisplayApproveMode = true;
            handler.DisplayPromoteReqTaskMode = true;
            handler.DisplayDeleteReqTaskMode = true;
            handler.DisplayReqTaskCommentMode = true;
            handler.DisplayPathAnalysisMode = true;

            handler.ResetReqTaskActions();

            Assert.That(handler.DisplayReqTaskMode, Is.False);
            Assert.That(handler.EditReqTaskMode, Is.False);
            Assert.That(handler.AddReqTaskMode, Is.False);
            Assert.That(handler.PlanReqTaskMode, Is.False);
            Assert.That(handler.DisplayAssignReqTaskMode, Is.False);
            Assert.That(handler.DisplayApprovalReqMode, Is.False);
            Assert.That(handler.DisplayApproveMode, Is.False);
            Assert.That(handler.DisplayPromoteReqTaskMode, Is.False);
            Assert.That(handler.DisplayDeleteReqTaskMode, Is.False);
            Assert.That(handler.DisplayReqTaskCommentMode, Is.False);
            Assert.That(handler.DisplayPathAnalysisMode, Is.False);
        }

        [Test]
        public void SelectReqTask_SetsEnvironmentAndMode()
        {
            WfHandler handler = new();
            string taskType = WfTaskType.access.ToString();
            StateMatrix matrix = new() { LowestInputState = 1 };
            SetMatrix(handler, taskType, matrix);
            WfReqTask reqTask = new() { Id = 11, TicketId = 7, TaskNumber = 3, TaskType = taskType };
            WfTicket ticket = new() { Id = 7, Tasks = { reqTask } };
            handler.TicketList.Add(ticket);

            handler.SelectReqTask(reqTask, ObjAction.approve);

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActReqTask.Id, Is.EqualTo(11));
                Assert.That(handler.ActReqTask, Is.Not.SameAs(reqTask));
                Assert.That(handler.ActTicket, Is.SameAs(ticket));
                Assert.That(handler.ActStateMatrix, Is.SameAs(matrix));
                Assert.That(handler.DisplayReqTaskMode, Is.True);
                Assert.That(handler.ApproveReqTaskMode, Is.True);
                Assert.That(handler.EditReqTaskMode, Is.False);
            });
        }

        [Test]
        public void SelectReqTask_AddBindsNewTaskToCurrentTicket()
        {
            WfHandler handler = new();
            string taskType = WfTaskType.access.ToString();
            SetMatrix(handler, taskType);
            handler.ActTicket = new WfTicket { Id = 7 };
            WfReqTask reqTask = new() { Id = 11, TicketId = 0, TaskType = taskType };

            handler.SelectReqTask(reqTask, ObjAction.add);

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActReqTask.TicketId, Is.EqualTo(7));
                Assert.That(handler.ActTicket, Is.Not.Null);
                Assert.That(handler.AddReqTaskMode, Is.True);
            });
        }

        [Test]
        public async Task SelectReqTask_AsyncWithoutReloadUsesProvidedTask()
        {
            WfHandler handler = new();
            string taskType = WfTaskType.access.ToString();
            SetMatrix(handler, taskType);
            WfReqTask reqTask = new() { Id = 11, TicketId = 7, TaskNumber = 3, TaskType = taskType };
            handler.TicketList.Add(new WfTicket { Id = 7, Tasks = { reqTask } });

            await handler.SelectReqTask(reqTask, ObjAction.plan, reload: false);

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActReqTask.Id, Is.EqualTo(11));
                Assert.That(handler.PlanReqTaskMode, Is.True);
                Assert.That(handler.DisplayReqTaskMode, Is.True);
                Assert.That(handler.EditReqTaskMode, Is.False);
            });
        }

        [Test]
        public void SelectReqTaskPopUp_SetsEnvironmentAndPopupMode()
        {
            WfHandler handler = new();
            string taskType = WfTaskType.access.ToString();
            SetMatrix(handler, taskType);
            WfReqTask reqTask = new() { Id = 11, TicketId = 7, TaskType = taskType };
            handler.TicketList.Add(new WfTicket { Id = 7, Tasks = { reqTask } });

            handler.SelectReqTaskPopUp(reqTask, ObjAction.displayDelete);

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActReqTask.Id, Is.EqualTo(11));
                Assert.That(handler.DisplayDeleteReqTaskMode, Is.True);
            });
        }

        [Test]
        public async Task SelectReqTaskPopUp_AsyncWithoutReloadSetsPopupMode()
        {
            WfHandler handler = new();
            string taskType = WfTaskType.access.ToString();
            SetMatrix(handler, taskType);
            WfReqTask reqTask = new() { Id = 11, TicketId = 7, TaskType = taskType };
            handler.TicketList.Add(new WfTicket { Id = 7, Tasks = { reqTask } });

            await handler.SelectReqTaskPopUp(reqTask, ObjAction.displayComment, reload: false);

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActReqTask.Id, Is.EqualTo(11));
                Assert.That(handler.DisplayReqTaskCommentMode, Is.True);
            });
        }

        [Test]
        public async Task ReloadActReqTask_ReturnsFalseWhenTaskOrTicketInvalid()
        {
            WfHandler handler = new();

            bool missingTask = await handler.ReloadActReqTask();
            handler.ActReqTask = new WfReqTask { Id = 11, TicketId = 0 };
            bool missingTicket = await handler.ReloadActReqTask();

            Assert.Multiple(() =>
            {
                Assert.That(missingTask, Is.False);
                Assert.That(missingTicket, Is.False);
            });
        }

        [Test]
        public async Task ReloadActReqTask_RefreshesTicketAndTask()
        {
            string taskType = WfTaskType.access.ToString();
            WfReqTask refreshedTask = new() { Id = 11, TicketId = 7, TaskType = taskType };
            WfTicket refreshedTicket = new() { Id = 7, Tasks = { refreshedTask } };
            WfHandler handler = CreateReloadHandler(refreshedTicket);
            SetMatrix(handler, taskType);
            handler.ActReqTask = new WfReqTask { Id = 11, TicketId = 7, TaskType = taskType };
            handler.TicketList.Add(new WfTicket { Id = 7, Tasks = { new WfReqTask { Id = 11, TicketId = 7, TaskType = taskType } } });

            bool reloaded = await handler.ReloadActReqTask();

            Assert.Multiple(() =>
            {
                Assert.That(reloaded, Is.True);
                Assert.That(handler.ActTicket, Is.SameAs(refreshedTicket));
                Assert.That(handler.ActReqTask, Is.Not.SameAs(refreshedTask));
                Assert.That(handler.ActReqTask.Id, Is.EqualTo(11));
                Assert.That(handler.TicketList[0], Is.SameAs(refreshedTicket));
            });
        }

        [Test]
        public async Task ReloadActReqTask_ReturnsFalseWhenReloadedTaskCannotBeActivated()
        {
            string taskType = WfTaskType.access.ToString();
            WfReqTask refreshedTask = new() { Id = 11, TicketId = 7, TaskType = taskType };
            WfTicket refreshedTicket = new() { Id = 7, Tasks = { refreshedTask } };
            WfHandler handler = CreateReloadHandler(refreshedTicket);
            handler.ActReqTask = new WfReqTask { Id = 11, TicketId = 7, TaskType = taskType };

            bool reloaded = await handler.ReloadActReqTask();

            Assert.That(reloaded, Is.False);
        }

        [Test]
        public void SetReqTaskEnv_ById_FindsTaskInTickets()
        {
            WfHandler handler = new();
            string taskType = WfTaskType.access.ToString();
            SetMatrix(handler, taskType);
            WfReqTask reqTask = new() { Id = 11, TicketId = 7, TaskType = taskType };
            handler.TicketList.Add(new WfTicket { Id = 7, Tasks = { reqTask } });

            bool found = handler.SetReqTaskEnv(11);

            Assert.Multiple(() =>
            {
                Assert.That(found, Is.True);
                Assert.That(handler.ActReqTask.Id, Is.EqualTo(11));
                Assert.That(handler.ActTicket.Id, Is.EqualTo(7));
            });
        }

        [Test]
        public void SetReqTaskEnv_ById_ReturnsFalseWhenTaskMissing()
        {
            WfHandler handler = new();
            handler.TicketList.Add(new WfTicket { Id = 7 });

            bool found = handler.SetReqTaskEnv(11);

            Assert.That(found, Is.False);
        }

        [Test]
        public void SetReqTaskMode_DisplayOnlyLeavesEditAndApprovalModesFalse()
        {
            WfHandler handler = new();
            handler.EditReqTaskMode = true;
            handler.ApproveReqTaskMode = true;

            handler.SetReqTaskMode(ObjAction.display);

            Assert.Multiple(() =>
            {
                Assert.That(handler.DisplayReqTaskMode, Is.True);
                Assert.That(handler.EditReqTaskMode, Is.False);
                Assert.That(handler.ApproveReqTaskMode, Is.False);
                Assert.That(handler.AddReqTaskMode, Is.False);
            });
        }

        [Test]
        public void TrySetReqTaskEnv_ReturnsFalseForUnknownTaskType()
        {
            WfHandler handler = new();
            handler.ActReqTask = new WfReqTask { Id = 99 };
            WfReqTask reqTask = new() { Id = 11, TicketId = 7, TaskType = WfTaskType.access.ToString() };

            bool found = handler.TrySetReqTaskEnv(reqTask);

            Assert.Multiple(() =>
            {
                Assert.That(found, Is.False);
                Assert.That(handler.ActReqTask.Id, Is.EqualTo(99));
            });
        }

        [Test]
        public void TrySetReqTaskEnv_SetsEnvironmentForKnownTaskType()
        {
            WfHandler handler = new();
            string taskType = WfTaskType.access.ToString();
            StateMatrix matrix = new();
            SetMatrix(handler, taskType, matrix);
            WfReqTask reqTask = new() { Id = 11, TicketId = 7, TaskType = taskType };
            WfTicket ticket = new() { Id = 7, Tasks = { reqTask } };
            handler.TicketList.Add(ticket);

            bool found = handler.TrySetReqTaskEnv(reqTask);

            Assert.Multiple(() =>
            {
                Assert.That(found, Is.True);
                Assert.That(handler.ActReqTask.Id, Is.EqualTo(11));
                Assert.That(handler.ActTicket, Is.SameAs(ticket));
                Assert.That(handler.ActStateMatrix, Is.SameAs(matrix));
            });
        }

        [Test]
        public void TrySetReqTaskEnv_ReturnsFalseWhenTicketCannotBeResolved()
        {
            WfHandler handler = new();
            string taskType = WfTaskType.access.ToString();
            SetMatrix(handler, taskType);
            WfReqTask reqTask = new() { Id = 11, TicketId = 7, TaskType = taskType };

            bool found = handler.TrySetReqTaskEnv(reqTask);

            Assert.That(found, Is.False);
        }

        [Test]
        public void TrySetReqTaskEnv_UsesUnsavedCurrentTicketWhenRequestTaskHasNoTicketId()
        {
            WfHandler handler = new();
            string taskType = WfTaskType.access.ToString();
            SetMatrix(handler, taskType);
            WfReqTask reqTask = new() { Id = 11, TicketId = 0, TaskType = taskType };
            handler.ActTicket = new WfTicket { Id = 0 };
            handler.AddTicketMode = true;

            bool found = handler.TrySetReqTaskEnv(reqTask);

            Assert.Multiple(() =>
            {
                Assert.That(found, Is.True);
                Assert.That(handler.ActTicket, Is.Not.Null);
                Assert.That(handler.ActReqTask.Id, Is.EqualTo(11));
            });
        }

        [Test]
        public void TrySetReqTaskEnv_ReturnsFalseWhenZeroTicketIdUsesDefaultPlaceholderTicket()
        {
            WfHandler handler = new();
            string taskType = WfTaskType.access.ToString();
            SetMatrix(handler, taskType);
            WfReqTask reqTask = new() { Id = 11, TicketId = 0, TaskType = taskType };
            handler.ActTicket = new WfTicket { Id = 0 };

            bool found = handler.TrySetReqTaskEnv(reqTask);

            Assert.That(found, Is.False);
        }

        [Test]
        public void SetReqTaskEnv_ThrowsWhenTicketCannotBeResolved()
        {
            WfHandler handler = new();
            string taskType = WfTaskType.access.ToString();
            SetMatrix(handler, taskType);
            WfReqTask reqTask = new() { Id = 11, TicketId = 7, TaskType = taskType };

            InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => handler.SetReqTaskEnv(reqTask))!;

            Assert.That(exception.Message, Does.Contain("Could not resolve ticket 7"));
        }

        [Test]
        public void SetReqTaskEnv_UsesCurrentTicketWhenRequestTaskHasNoTicketId()
        {
            WfHandler handler = new();
            string taskType = WfTaskType.access.ToString();
            StateMatrix matrix = new();
            SetMatrix(handler, taskType, matrix);
            WfReqTask reqTask = new() { Id = 11, TaskType = taskType };
            WfTicket ticket = new() { Id = 7, Tasks = { reqTask } };
            handler.ActTicket = ticket;

            handler.SetReqTaskEnv(reqTask);

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActTicket, Is.SameAs(ticket));
                Assert.That(handler.ActReqTask.Id, Is.EqualTo(11));
                Assert.That(handler.ActStateMatrix, Is.SameAs(matrix));
            });
        }

        [Test]
        public void SetReqTaskEnv_UsesCurrentTicketWhenItMatchesTheTicketId()
        {
            WfHandler handler = new();
            string taskType = WfTaskType.access.ToString();
            StateMatrix matrix = new();
            SetMatrix(handler, taskType, matrix);
            WfReqTask reqTask = new() { Id = 11, TicketId = 7, TaskType = taskType };
            WfTicket ticket = new() { Id = 7, Tasks = { reqTask } };
            handler.ActTicket = ticket;

            handler.SetReqTaskEnv(reqTask);

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActTicket, Is.SameAs(ticket));
                Assert.That(handler.ActReqTask.Id, Is.EqualTo(11));
                Assert.That(handler.ActStateMatrix, Is.SameAs(matrix));
            });
        }

        [Test]
        public async Task AddReqTask_ExistingTicketAssignsTicketAndAddsTask()
        {
            WfHandler handler = new();
            handler.ActTicket = new WfTicket { Id = 7 };
            handler.ActReqTask = new WfReqTask { TaskNumber = 1, TaskType = WfTaskType.access.ToString() };

            await handler.AddReqTask();

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActReqTask.TicketId, Is.EqualTo(7));
                Assert.That(handler.ActTicket.Tasks, Has.Count.EqualTo(1));
                Assert.That(handler.ActTicket.Tasks[0], Is.SameAs(handler.ActReqTask));
                Assert.That(handler.ActReqTask.Approvals, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task AddReqTask_NewTicketAddsTaskWithoutAssigningTicketId()
        {
            WfHandler handler = new();
            handler.ActTicket = new WfTicket();
            handler.ActReqTask = new WfReqTask { TicketId = 0, TaskNumber = 1, TaskType = WfTaskType.access.ToString() };

            await handler.AddReqTask();

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActReqTask.TicketId, Is.EqualTo(0));
                Assert.That(handler.ActTicket.Tasks, Has.Count.EqualTo(1));
                Assert.That(handler.ActTicket.Tasks[0], Is.SameAs(handler.ActReqTask));
                Assert.That(handler.ActReqTask.Approvals, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task AddReqTask_DoesNotCreateDuplicateApproval()
        {
            WfHandler handler = new();
            handler.ActTicket = new WfTicket { Id = 7 };
            handler.ActReqTask = new WfReqTask
            {
                TaskNumber = 1,
                TaskType = WfTaskType.access.ToString(),
                Approvals = [new WfApproval { Id = 9 }]
            };

            await handler.AddReqTask();

            Assert.That(handler.ActReqTask.Approvals, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task AddReqTask_DatabaseInsertFailureLeavesTaskUnadded()
        {
            WfHandler handler = await CreateDbBackedHandler(returnNullTaskId: true);

            await handler.AddReqTask();

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActReqTask.Approvals, Has.Count.EqualTo(1));
                Assert.That(handler.ActTicket.Tasks, Is.Empty);
            });
        }

        [Test]
        public async Task AddReqTask_DatabaseInsertAddsTaskWhenReloadFails()
        {
            WfHandler handler = await CreateDbBackedHandler(returnNullTaskId: false, forceReloadFailure: true);

            await handler.AddReqTask();

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActReqTask.Id, Is.EqualTo(201));
                Assert.That(handler.ActReqTask.TicketId, Is.EqualTo(7));
                Assert.That(handler.ActReqTask.Approvals, Has.Count.EqualTo(1));
                Assert.That(handler.ActTicket.Tasks, Has.Count.EqualTo(1));
                Assert.That(handler.ActTicket.Tasks[0], Is.SameAs(handler.ActReqTask));
            });
        }

        [Test]
        public async Task AddReqTask_LockedTicketDoesNotAddTask()
        {
            WfHandler handler = new();
            handler.ActTicket = new WfTicket { Id = 7, Locked = true };
            handler.ActReqTask = new WfReqTask { TaskNumber = 1, TaskType = WfTaskType.access.ToString() };

            await handler.AddReqTask();

            Assert.That(handler.ActTicket.Tasks, Is.Empty);
        }

        [Test]
        public async Task AddReqTask_ApprovalOverrideAddsTaskToLockedTicket()
        {
            WfHandler handler = new();
            handler.ActTicket = new WfTicket { Id = 7, Locked = true };
            handler.ActReqTask = new WfReqTask
            {
                TicketId = 7,
                TaskNumber = 1,
                TaskType = WfTaskType.object_create.ToString(),
                Locked = true,
                Approvals = [new WfApproval { StateId = 3 }]
            };

            await handler.AddReqTask(allowLockedApprovalUpdate: true);

            Assert.That(handler.ActTicket.Tasks, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task ChangeReqTask_ReplacesTaskByTaskNumber()
        {
            WfHandler handler = new();
            WfReqTask oldTask = new() { Id = 11, TaskNumber = 2, Title = "Old" };
            handler.ActTicket = new WfTicket { Tasks = { oldTask } };
            handler.ActReqTask = new WfReqTask { Id = 11, TaskNumber = 2, Title = "New" };

            await handler.ChangeReqTask();

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActTicket.Tasks, Has.Count.EqualTo(1));
                Assert.That(handler.ActTicket.Tasks[0].Title, Is.EqualTo("New"));
                Assert.That(handler.ActTicket.Tasks[0], Is.SameAs(handler.ActReqTask));
            });
        }

        [Test]
        public async Task ChangeReqTask_LockedTaskDoesNotReplaceTask()
        {
            WfHandler handler = new();
            WfReqTask oldTask = new() { Id = 11, TaskNumber = 2, Title = "Old" };
            handler.ActTicket = new WfTicket { Tasks = { oldTask } };
            handler.ActReqTask = new WfReqTask { Id = 11, TaskNumber = 2, Title = "New", Locked = true };

            await handler.ChangeReqTask();

            Assert.That(handler.ActTicket.Tasks[0], Is.SameAs(oldTask));
        }

        /// <summary>
        /// Verifies that an explicitly permitted approval edit can replace a locked task.
        /// </summary>
        [Test]
        public async Task ChangeReqTask_AllowsExplicitApprovalUpdateForLockedTask()
        {
            WfHandler handler = new();
            WfReqTask oldTask = new() { Id = 11, TaskNumber = 2, Title = "Old" };
            handler.ActTicket = new WfTicket { Tasks = { oldTask } };
            handler.ActReqTask = new WfReqTask { Id = 11, TaskNumber = 2, Title = "New", Locked = true };

            await handler.ChangeReqTask(allowLockedApprovalUpdate: true);

            Assert.That(handler.ActTicket.Tasks[0], Is.SameAs(handler.ActReqTask));
        }

        [Test]
        public async Task ChangeReqTask_ChecksAgainAndStoresChangedComplianceResult()
        {
            (WfHandler handler, FixedResultPolicyChecker checker) = await CreateComplianceHandler(compliantAfterChange: false);
            handler.ActReqTask = new WfReqTask(handler.ActTicket.Tasks[0]);
            handler.ActReqTask.Elements = [.. handler.ActReqTask.Elements.Select(element => new WfReqElement(element))];
            handler.ActReqTask.Elements.Single(element => element.Field == ElemFieldType.service.ToString()).Port = 8443;

            await handler.ChangeReqTask();

            Assert.Multiple(() =>
            {
                Assert.That(checker.CheckCount, Is.EqualTo(1));
                Assert.That(RequestTaskCompliance.StoredResult(handler.ActTicket.Tasks[0]), Is.False);
                Assert.That(RequestTaskCompliance.StoredResult(handler.ActReqTask), Is.False);
            });
        }

        [Test]
        public async Task ChangeReqTask_DetectsElementsChangedInPlaceSinceTheLastCheck()
        {
            (WfHandler handler, FixedResultPolicyChecker checker) = await CreateComplianceHandler(compliantAfterChange: false);
            WfReqTask accessTask = handler.ActTicket.Tasks[0];
            await handler.ActionHandler!.CheckRequestTaskCompliance(handler.ActTicket);
            accessTask.Elements.Single(element => element.Field == ElemFieldType.service.ToString()).Port = 8443;
            handler.ActReqTask = new WfReqTask(accessTask);

            await handler.ChangeReqTask();

            Assert.Multiple(() =>
            {
                Assert.That(checker.CheckCount, Is.EqualTo(1));
                Assert.That(RequestTaskCompliance.StoredResult(handler.ActTicket.Tasks[0]), Is.False);
            });
        }

        [Test]
        public async Task ChangeReqTask_DoesNotCheckWhenOnlyUncheckedFieldsChange()
        {
            (WfHandler handler, FixedResultPolicyChecker checker) = await CreateComplianceHandler(compliantAfterChange: false);
            await handler.ActionHandler!.CheckRequestTaskCompliance(handler.ActTicket);
            handler.ActReqTask = new WfReqTask(handler.ActTicket.Tasks[0]) { Title = "renamed" };

            await handler.ChangeReqTask();

            Assert.Multiple(() =>
            {
                Assert.That(checker.CheckCount, Is.Zero);
                Assert.That(RequestTaskCompliance.StoredResult(handler.ActTicket.Tasks[0]), Is.True);
            });
        }

        [Test]
        public async Task ChangeReqTask_ChecksAgainWhenTheRuleActionChanges()
        {
            (WfHandler handler, FixedResultPolicyChecker checker) = await CreateComplianceHandler(compliantAfterChange: false);
            WfReqTask accessTask = handler.ActTicket.Tasks[0];
            accessTask.RuleAction = kBlockingRuleActionId;
            // the last check covers the current content, so only a change of the checked content leads to a new check
            await handler.ActionHandler!.CheckRequestTaskCompliance(handler.ActTicket);
            handler.ActReqTask = new WfReqTask(accessTask) { RuleAction = kAllowingRuleActionId };

            await handler.ChangeReqTask();

            Assert.Multiple(() =>
            {
                Assert.That(checker.CheckCount, Is.EqualTo(1));
                Assert.That(checker.CheckedTaskIds, Does.Contain(61L));
                Assert.That(RequestTaskCompliance.StoredResult(handler.ActTicket.Tasks[0]), Is.False);
            });
        }

        [Test]
        public async Task ChangeReqTask_DoesNotCheckWhenOnlyTheTitleChangesBesidesAnUnchangedRuleAction()
        {
            (WfHandler handler, FixedResultPolicyChecker checker) = await CreateComplianceHandler(compliantAfterChange: false);
            WfReqTask accessTask = handler.ActTicket.Tasks[0];
            accessTask.RuleAction = kBlockingRuleActionId;
            await handler.ActionHandler!.CheckRequestTaskCompliance(handler.ActTicket);
            handler.ActReqTask = new WfReqTask(accessTask) { Title = "renamed" };

            await handler.ChangeReqTask();

            Assert.Multiple(() =>
            {
                Assert.That(checker.CheckCount, Is.Zero);
                Assert.That(RequestTaskCompliance.StoredResult(handler.ActTicket.Tasks[0]), Is.True);
            });
        }

        [Test]
        public void Fingerprint_ChangesWithTheRuleAction()
        {
            WfReqTask accessTask = ApprovalComplianceTestHelper.CheckableAccessTask(64, "access");
            accessTask.RuleAction = kBlockingRuleActionId;
            WfTicket ticket = new() { Id = 8, Tasks = [accessTask] };
            string before = RequestTaskCompliance.Fingerprint(ticket);

            accessTask.RuleAction = kAllowingRuleActionId;

            Assert.That(RequestTaskCompliance.Fingerprint(ticket), Is.Not.EqualTo(before));
        }

        [Test]
        public async Task ChangeReqTask_FailedCheckRemovesStoredResultSoTheChangedTaskIsCheckedWhenDisplayed()
        {
            (WfHandler handler, FixedResultPolicyChecker checker) = await CreateComplianceHandler(compliantAfterChange: false);
            handler.ActReqTask = new WfReqTask(handler.ActTicket.Tasks[0]);
            handler.ActReqTask.Elements = [.. handler.ActReqTask.Elements.Select(element => new WfReqElement(element))];
            handler.ActReqTask.Elements.Single(element => element.Field == ElemFieldType.source.ToString()).IpString = "10.9.9.9";
            checker.Fail = true;

            await handler.ChangeReqTask();
            bool? storedAfterFailure = RequestTaskCompliance.StoredResult(handler.ActTicket.Tasks[0]);
            bool? activeTaskAfterFailure = RequestTaskCompliance.StoredResult(handler.ActReqTask);
            checker.Fail = false;
            IReadOnlyDictionary<long, RequestTaskComplianceResult>? displayed = await handler.ActionHandler!.CheckRequestTaskCompliance(handler.ActTicket);

            Assert.Multiple(() =>
            {
                Assert.That(storedAfterFailure, Is.Null);
                Assert.That(activeTaskAfterFailure, Is.Null);
                Assert.That(checker.CheckCount, Is.EqualTo(2));
                Assert.That(checker.CheckedTaskIds, Does.Contain(61L));
                Assert.That(displayed![61].IsCompliant, Is.False);
            });
        }

        [Test]
        public async Task ChangeReqTask_ChecksElementsChangedInPlaceWithoutPreviousCheck()
        {
            (WfHandler handler, FixedResultPolicyChecker checker) = await CreateComplianceHandler(compliantAfterChange: false);
            WfReqTask accessTask = handler.ActTicket.Tasks[0];
            accessTask.Elements.Single(element => element.Field == ElemFieldType.service.ToString()).Port = 8443;
            handler.ActReqTask = new WfReqTask(accessTask);

            await handler.ChangeReqTask();

            Assert.Multiple(() =>
            {
                Assert.That(checker.CheckCount, Is.EqualTo(1));
                Assert.That(RequestTaskCompliance.StoredResult(handler.ActTicket.Tasks[0]), Is.False);
            });
        }

        [Test]
        public async Task ChangeReqTask_DoesNotCheckTicketWithoutStoredComplianceResults()
        {
            (WfHandler handler, FixedResultPolicyChecker checker) = await CreateComplianceHandler(compliantAfterChange: false);
            handler.ActTicket.Tasks[0].RemoveAddInfo(AdditionalInfoKeys.ComplianceOk);
            handler.ActReqTask = new WfReqTask(handler.ActTicket.Tasks[0]);
            handler.ActReqTask.Elements = [.. handler.ActReqTask.Elements.Select(element => new WfReqElement(element))];
            handler.ActReqTask.Elements.Single(element => element.Field == ElemFieldType.service.ToString()).Port = 8443;

            await handler.ChangeReqTask();

            Assert.Multiple(() =>
            {
                Assert.That(checker.CheckCount, Is.Zero);
                Assert.That(RequestTaskCompliance.StoredResult(handler.ActTicket.Tasks[0]), Is.Null);
            });
        }

        [Test]
        public async Task AddReqTask_ChecksAgainAndStoresResultOfTheNewTask()
        {
            (WfHandler handler, FixedResultPolicyChecker checker) = await CreateComplianceHandler(compliantAfterChange: true);
            WfReqTask newTask = ApprovalComplianceTestHelper.CheckableAccessTask(62, "new access");
            newTask.TaskNumber = 2;
            handler.ActReqTask = newTask;

            await handler.AddReqTask();

            Assert.Multiple(() =>
            {
                Assert.That(checker.CheckCount, Is.EqualTo(1));
                Assert.That(RequestTaskCompliance.StoredResult(newTask), Is.True);
            });
        }

        [Test]
        public async Task ConfDeleteReqTask_ChecksTheRemainingTasksAgain()
        {
            (WfHandler handler, FixedResultPolicyChecker checker) = await CreateComplianceHandler(compliantAfterChange: false);
            WfReqTask groupTask = new() { Id = 63, TicketId = 7, TaskNumber = 2, TaskType = WfTaskType.group_create.ToString() };
            handler.ActTicket.Tasks.Add(groupTask);
            handler.ActReqTask = groupTask;

            await handler.ConfDeleteReqTask();

            Assert.Multiple(() =>
            {
                Assert.That(checker.CheckCount, Is.EqualTo(1));
                Assert.That(RequestTaskCompliance.StoredResult(handler.ActTicket.Tasks[0]), Is.False);
            });
        }

        /// <summary>
        /// Creates a handler for ticket 7 with access task 61 that has a stored positive compliance result;
        /// the policy check reports the given result for the tasks 61 and 62.
        /// </summary>
        private static async Task<(WfHandler Handler, FixedResultPolicyChecker Checker)> CreateComplianceHandler(bool compliantAfterChange)
        {
            WfReqTask accessTask = ApprovalComplianceTestHelper.CheckableAccessTask(61, "access");
            accessTask.TicketId = 7;
            accessTask.TaskNumber = 1;
            accessTask.SetAddInfo(AdditionalInfoKeys.ComplianceOk, "true");
            WfHandler handler = new() { ActTicket = new WfTicket { Id = 7, Tasks = [accessTask] } };
            FixedResultPolicyChecker checker = new(new Dictionary<long, RequestTaskComplianceResult>
            {
                [61] = new(61, compliantAfterChange, compliantAfterChange ? ApprovalComplianceTestHelper.NoReasons : kForbiddenServiceReason),
                [62] = new(62, compliantAfterChange, compliantAfterChange ? ApprovalComplianceTestHelper.NoReasons : kForbiddenServiceReason)
            });
            await ApprovalComplianceTestHelper.AttachPolicyCheck(handler, new SimulatedApiConnection(), checker);
            return (handler, checker);
        }

        [Test]
        public async Task ChangeOwner_ReplacesTaskByTaskNumber()
        {
            WfHandler handler = new();
            WfReqTask oldTask = new() { Id = 11, TaskNumber = 2, Owners = [new FwoOwnerDataHelper { Owner = new FwoOwner { Id = 1 } }] };
            handler.ActTicket = new WfTicket { Tasks = { oldTask } };
            handler.ActReqTask = new WfReqTask { Id = 11, TaskNumber = 2, Owners = [new FwoOwnerDataHelper { Owner = new FwoOwner { Id = 2 } }] };

            await handler.ChangeOwner();

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActTicket.Tasks, Has.Count.EqualTo(1));
                Assert.That(handler.ActTicket.Tasks[0], Is.SameAs(handler.ActReqTask));
                Assert.That(handler.ActTicket.Tasks[0].Owners[0].Owner.Id, Is.EqualTo(2));
            });
        }

        [Test]
        public async Task ChangeOwner_LockedTaskDoesNotReplaceTask()
        {
            WfHandler handler = new();
            WfReqTask oldTask = new() { Id = 11, TaskNumber = 2, Owners = [new FwoOwnerDataHelper { Owner = new FwoOwner { Id = 1 } }] };
            handler.ActTicket = new WfTicket { Tasks = { oldTask } };
            handler.ActReqTask = new WfReqTask
            {
                Id = 11,
                TaskNumber = 2,
                Locked = true,
                Owners = [new FwoOwnerDataHelper { Owner = new FwoOwner { Id = 2 } }]
            };

            await handler.ChangeOwner();

            Assert.That(handler.ActTicket.Tasks[0], Is.SameAs(oldTask));
        }

        [Test]
        public async Task ContinuePhase_AssignsCurrentHandlerWhenDifferent()
        {
            WfHandler handler = new();
            handler.userConfig.User.Dn = "cn=current";
            handler.userConfig.User.DbId = 10;
            string taskType = WfTaskType.access.ToString();
            SetMatrix(handler, taskType);
            WfReqTask reqTask = new()
            {
                Id = 11,
                TicketId = 7,
                TaskType = taskType,
                CurrentHandler = new UiUser { Dn = "cn=old", DbId = 9 }
            };
            handler.ActTicket = new WfTicket { Id = 7, Tasks = { reqTask } };
            handler.TicketList.Add(handler.ActTicket);

            await handler.ContinuePhase(reqTask);

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActReqTask.CurrentHandler, Is.SameAs(handler.userConfig.User));
                Assert.That(handler.ActTicket.Tasks[0].CurrentHandler, Is.SameAs(handler.userConfig.User));
            });
        }

        [Test]
        public async Task StartWorkOnReqTask_AutoMovesToSingleStartedState()
        {
            WfHandler handler = new();
            handler.userConfig.User.Dn = "cn=current";
            handler.userConfig.User.DbId = 10;
            string taskType = WfTaskType.access.ToString();
            StateMatrix matrix = new()
            {
                Matrix = new Dictionary<int, List<int>> { [0] = [2] },
                LowestStartedState = 2,
                LowestEndState = 10
            };
            SetMatrix(handler, taskType, matrix);
            handler.MasterStateMatrix = new StateMatrix
            {
                LowestInputState = 1,
                LowestStartedState = 2,
                LowestEndState = 10,
                PhaseActive = new Dictionary<WorkflowPhases, bool> { [WorkflowPhases.planning] = true }
            };
            WfReqTask reqTask = new() { Id = 11, TicketId = 7, TaskType = taskType, StateId = 0 };
            handler.ActTicket = new WfTicket { Id = 7, Tasks = { reqTask } };
            handler.TicketList.Add(handler.ActTicket);

            await handler.StartWorkOnReqTask(reqTask, ObjAction.edit);

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActReqTask.StateId, Is.EqualTo(2));
                Assert.That(handler.ActReqTask.CurrentHandler, Is.SameAs(handler.userConfig.User));
                Assert.That(handler.ActTicket.Tasks[0].StateId, Is.EqualTo(2));
                Assert.That(handler.DisplayReqTaskMode, Is.True);
                Assert.That(handler.EditReqTaskMode, Is.True);
            });
        }

        [Test]
        public async Task StartWorkOnReqTask_InApprovalPhase_AutoMovesPendingApprovalWithTask()
        {
            WfHandler handler = new() { Phase = WorkflowPhases.approval };
            handler.userConfig.User.Dn = "cn=approver";
            string taskType = WfTaskType.access.ToString();
            StateMatrix matrix = new()
            {
                Matrix = new Dictionary<int, List<int>> { [0] = [2] },
                LowestStartedState = 2,
                LowestEndState = 10
            };
            SetMatrix(handler, taskType, matrix);
            WfApproval approval = new() { Id = 31, StateId = 0 };
            WfReqTask reqTask = new()
            {
                Id = 11,
                TicketId = 7,
                TaskType = taskType,
                StateId = 0,
                Approvals = [approval]
            };
            handler.ActTicket = new WfTicket { Id = 7, Tasks = { reqTask } };
            handler.TicketList.Add(handler.ActTicket);

            await handler.StartWorkOnReqTask(reqTask, ObjAction.approve);

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActReqTask.StateId, Is.EqualTo(2));
                Assert.That(handler.ActReqTask.Approvals.Single().StateId, Is.EqualTo(2));
                Assert.That(handler.ActTicket.Tasks.Single().StateId, Is.EqualTo(2));
            });
        }

        [Test]
        public async Task StartWorkOnReqTask_InReadOnlyMode_OpensPhaseViewWithoutWriting()
        {
            WfHandler handler = new() { ReadOnlyMode = true };
            string taskType = WfTaskType.access.ToString();
            StateMatrix matrix = new()
            {
                Matrix = new Dictionary<int, List<int>> { [0] = [2] },
                LowestStartedState = 2,
                LowestEndState = 10
            };
            SetMatrix(handler, taskType, matrix);
            WfReqTask reqTask = new() { Id = 11, TicketId = 7, TaskType = taskType, StateId = 0 };
            handler.ActTicket = new WfTicket { Id = 7, Tasks = { reqTask } };
            handler.TicketList.Add(handler.ActTicket);

            await handler.StartWorkOnReqTask(reqTask, ObjAction.approve);

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActReqTask.StateId, Is.EqualTo(0));
                Assert.That(handler.ActReqTask.CurrentHandler, Is.Null);
                Assert.That(handler.ActTicket.Tasks[0].StateId, Is.EqualTo(0));
                Assert.That(handler.DisplayReqTaskMode, Is.True);
                Assert.That(handler.ApproveReqTaskMode, Is.True);
            });
        }

        [Test]
        public async Task ContinuePhase_InReadOnlyMode_KeepsCurrentHandler()
        {
            WfHandler handler = new() { ReadOnlyMode = true };
            handler.userConfig.User.Dn = "cn=auditor";
            handler.userConfig.User.DbId = 10;
            string taskType = WfTaskType.access.ToString();
            SetMatrix(handler, taskType);
            UiUser previousHandler = new() { Dn = "cn=old", DbId = 9 };
            WfReqTask reqTask = new() { Id = 11, TicketId = 7, TaskType = taskType, CurrentHandler = previousHandler };
            handler.ActTicket = new WfTicket { Id = 7, Tasks = { reqTask } };
            handler.TicketList.Add(handler.ActTicket);
            handler.SetContinueEnv(ObjAction.plan);

            await handler.ContinuePhase(reqTask);

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActReqTask.CurrentHandler, Is.SameAs(previousHandler));
                Assert.That(handler.ActTicket.Tasks[0].CurrentHandler, Is.SameAs(previousHandler));
                Assert.That(handler.PlanReqTaskMode, Is.True);
            });
        }

        [Test]
        public async Task ViewReqTaskInPhase_OpensTheTaskInTheContinueMode()
        {
            WfHandler handler = new();
            string taskType = WfTaskType.access.ToString();
            SetMatrix(handler, taskType);
            WfReqTask reqTask = new() { Id = 11, TicketId = 7, TaskType = taskType, StateId = 3 };
            handler.ActTicket = new WfTicket { Id = 7, Tasks = { reqTask } };
            handler.TicketList.Add(handler.ActTicket);
            handler.SetContinueEnv(ObjAction.approve);

            await handler.ViewReqTaskInPhase(reqTask);

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActReqTask.Id, Is.EqualTo(11));
                Assert.That(handler.ActReqTask.StateId, Is.EqualTo(3));
                Assert.That(handler.ActReqTask.CurrentHandler, Is.Null);
                Assert.That(handler.ApproveReqTaskMode, Is.True);
            });
        }

        [Test]
        public async Task AssignReqTaskGroup_UpdatesAssignmentAndRecentHandler()
        {
            WfHandler handler = new();
            handler.userConfig.User.Dn = "cn=fallback";
            handler.userConfig.User.DbId = 10;
            handler.ActReqTask = new WfReqTask
            {
                Id = 11,
                CurrentHandler = new UiUser { Dn = "cn=current", DbId = 9 }
            };
            handler.ActTicket = new WfTicket { Tasks = { handler.ActReqTask } };
            handler.DisplayAssignReqTaskMode = true;

            await handler.AssignReqTaskGroup(new WfStatefulObject { AssignedGroup = "cn=group" });

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActReqTask.AssignedGroup, Is.EqualTo("cn=group"));
                Assert.That(handler.ActReqTask.RecentHandler?.Dn, Is.EqualTo("cn=current"));
                Assert.That(handler.DisplayAssignReqTaskMode, Is.False);
            });
        }

        [Test]
        public async Task AssignReqTaskBack_AssignsRecentHandlerDnAndUsesCurrentAsRecent()
        {
            WfHandler handler = new();
            handler.userConfig.User.Dn = "cn=fallback";
            handler.userConfig.User.DbId = 10;
            handler.ActReqTask = new WfReqTask
            {
                Id = 11,
                CurrentHandler = new UiUser { Dn = "cn=current", DbId = 9 },
                RecentHandler = new UiUser { Dn = "cn=recent", DbId = 8 }
            };
            handler.ActTicket = new WfTicket { Tasks = { handler.ActReqTask } };
            handler.DisplayAssignReqTaskMode = true;

            await handler.AssignReqTaskBack();

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActReqTask.AssignedGroup, Is.EqualTo("cn=recent"));
                Assert.That(handler.ActReqTask.RecentHandler?.Dn, Is.EqualTo("cn=current"));
                Assert.That(handler.DisplayAssignReqTaskMode, Is.False);
            });
        }

        [Test]
        public async Task ConfDeleteReqTask_RemovesTaskAndClearsFlag()
        {
            WfHandler handler = new();
            WfReqTask reqTask = new() { Id = 11 };
            handler.ActTicket = new WfTicket { Tasks = { reqTask, new WfReqTask { Id = 12 } } };
            handler.ActReqTask = reqTask;
            handler.DisplayDeleteReqTaskMode = true;

            await handler.ConfDeleteReqTask();

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActTicket.Tasks.Select(task => task.Id), Is.EqualTo(new long[] { 12 }));
                Assert.That(handler.DisplayDeleteReqTaskMode, Is.False);
            });
        }

        [Test]
        public async Task ConfDeleteReqTask_MissingTaskOnlyClearsFlag()
        {
            WfHandler handler = new();
            handler.ActTicket = new WfTicket { Tasks = { new WfReqTask { Id = 12 } } };
            handler.ActReqTask = new WfReqTask { Id = 11 };
            handler.DisplayDeleteReqTaskMode = true;

            await handler.ConfDeleteReqTask();

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActTicket.Tasks.Select(task => task.Id), Is.EqualTo(new long[] { 12 }));
                Assert.That(handler.DisplayDeleteReqTaskMode, Is.False);
            });
        }

        [Test]
        public async Task ConfDeleteReqTask_LockedTicketKeepsTaskAndClearsFlag()
        {
            WfHandler handler = new();
            WfReqTask reqTask = new() { Id = 11 };
            handler.ActTicket = new WfTicket { Locked = true, Tasks = { reqTask } };
            handler.ActReqTask = reqTask;
            handler.DisplayDeleteReqTaskMode = true;

            await handler.ConfDeleteReqTask();

            Assert.Multiple(() =>
            {
                Assert.That(handler.ActTicket.Tasks, Has.Count.EqualTo(1));
                Assert.That(handler.DisplayDeleteReqTaskMode, Is.False);
            });
        }

        [Test]
        public async Task ConfDeleteReqTask_ApprovalOverrideRemovesTaskFromLockedTicket()
        {
            WfHandler handler = new();
            WfReqTask reqTask = new() { Id = 11 };
            handler.ActTicket = new WfTicket { Locked = true, Tasks = { reqTask } };
            handler.ActReqTask = reqTask;

            await handler.ConfDeleteReqTask(allowLockedApprovalUpdate: true);

            Assert.That(handler.ActTicket.Tasks, Is.Empty);
        }

        [Test]
        public async Task ConfAddCommentToReqTask_AddsCommentAndClearsFlag()
        {
            WfHandler handler = new();
            handler.ActReqTask = new WfReqTask();
            handler.DisplayReqTaskCommentMode = true;

            await handler.ConfAddCommentToReqTask("comment");

            Assert.That(handler.ActReqTask.Comments, Has.Count.EqualTo(1));
            Assert.That(handler.ActReqTask.Comments[0].Comment.CommentText, Is.EqualTo("comment"));
            Assert.That(handler.DisplayReqTaskCommentMode, Is.False);
        }

        [Test]
        public async Task ConfAddCommentToReqTask_StoresCreatorAndScope()
        {
            WfHandler handler = new();
            handler.userConfig.User.Dn = "cn=creator";
            handler.userConfig.User.DbId = 3;
            handler.ActReqTask = new WfReqTask();

            await handler.ConfAddCommentToReqTask("comment");

            WfComment comment = handler.ActReqTask.Comments.Single().Comment;
            Assert.Multiple(() =>
            {
                Assert.That(comment.Scope, Is.EqualTo(WfObjectScopes.RequestTask.ToString()));
                Assert.That(comment.Creator, Is.SameAs(handler.userConfig.User));
                Assert.That(comment.CreationDate, Is.Not.EqualTo(default(DateTime)));
            });
        }

        [Test]
        public void GetRequestingOwner_ReturnsOwnerDisplay()
        {
            WfHandler handler = new();
            handler.AllOwners.Add(new FwoOwner { Id = 7, Name = "Owner" });
            handler.ActReqTask = new WfReqTask();
            handler.ActReqTask.SetAddInfo(AdditionalInfoKeys.ReqOwner, "7");

            string name = handler.GetRequestingOwner();

            Assert.That(name, Does.Contain("Owner"));
        }

        [Test]
        public void GetRequestingOwner_ReturnsEmptyWhenAdditionalInfoMissing()
        {
            WfHandler handler = new();
            handler.AllOwners.Add(new FwoOwner { Id = 7, Name = "Owner" });
            handler.ActReqTask = new WfReqTask();

            string name = handler.GetRequestingOwner();

            Assert.That(name, Is.Empty);
        }

        [Test]
        public async Task SetAddInfoInReqTask_SetsAdditionalInfo()
        {
            WfHandler handler = new();
            WfReqTask task = new();

            await handler.SetAddInfoInReqTask(task, "Key", "Value");

            Assert.That(task.GetAddInfoValue("Key"), Is.EqualTo("Value"));
        }

        [Test]
        public async Task RemoveAddInfoInReqTask_RemovesAdditionalInfo()
        {
            WfHandler handler = new();
            WfReqTask task = new();
            task.SetAddInfo("Key", "Value");

            await handler.RemoveAddInfoInReqTask(task, "Key");

            Assert.That(task.GetAddInfoValue("Key"), Is.Empty);
        }

        [Test]
        public async Task RemoveAddInfoInReqTask_MissingKeyLeavesOtherValues()
        {
            WfHandler handler = new();
            WfReqTask task = new();
            task.SetAddInfo("Other", "Value");

            await handler.RemoveAddInfoInReqTask(task, "Key");

            Assert.That(task.GetAddInfoValue("Other"), Is.EqualTo("Value"));
        }

        [Test]
        public async Task HandlePathAnalysisAction_DefaultShowsPathAnalysisPopup()
        {
            WfHandler handler = new();

            await handler.HandlePathAnalysisAction();

            Assert.That(handler.DisplayPathAnalysisMode, Is.True);
        }

        [Test]
        public void CanActOnReqTaskInCurrentPhase_OnlyAllowsStatesWithinPhaseBounds()
        {
            WfHandler handler = new();
            string taskType = WfTaskType.access.ToString();
            SetMatrix(handler, taskType, new StateMatrix { LowestInputState = 10, LowestEndState = 20 });

            Assert.Multiple(() =>
            {
                Assert.That(handler.CanActOnReqTaskInCurrentPhase(new WfReqTask { TaskType = taskType, StateId = 9 }), Is.False);
                Assert.That(handler.CanActOnReqTaskInCurrentPhase(new WfReqTask { TaskType = taskType, StateId = 10 }), Is.True);
                Assert.That(handler.CanActOnReqTaskInCurrentPhase(new WfReqTask { TaskType = taskType, StateId = 19 }), Is.True);
                Assert.That(handler.CanActOnReqTaskInCurrentPhase(new WfReqTask { TaskType = taskType, StateId = 20 }), Is.False);
            });
        }

        [Test]
        public void CanDeleteReqTaskInCurrentPhase_RequiresPhaseWindowAndNoImplementationTasks()
        {
            WfHandler handler = new();
            string taskType = WfTaskType.object_create.ToString();
            SetMatrix(handler, taskType, new StateMatrix { LowestInputState = 10, LowestEndState = 20 });
            WfReqTask taskWithImplTask = new() { TaskType = taskType, StateId = 15, ImplementationTasks = [new WfImplTask { Id = 3 }] };

            Assert.Multiple(() =>
            {
                Assert.That(handler.CanDeleteReqTaskInCurrentPhase(new WfReqTask { TaskType = taskType, StateId = 15 }), Is.True);
                Assert.That(handler.CanDeleteReqTaskInCurrentPhase(taskWithImplTask), Is.False);
                Assert.That(handler.CanDeleteReqTaskInCurrentPhase(new WfReqTask { TaskType = taskType, StateId = 9 }), Is.False);
                Assert.That(handler.CanDeleteReqTaskInCurrentPhase(new WfReqTask { TaskType = taskType, StateId = 20 }), Is.False);
            });
        }

        [Test]
        public async Task ReloadReqTaskChangeableInCurrentPhase_WhenTicketNotReloadable_ChecksTaskInMemory()
        {
            WfHandler handler = new();
            List<string> messages = WfHandlerTestAccess.CaptureMessages(handler);
            string taskType = WfTaskType.object_create.ToString();
            SetMatrix(handler, taskType, new StateMatrix { LowestInputState = 10, LowestEndState = 20 });
            WfReqTask changeableTask = new() { Id = 11, TaskType = taskType, StateId = 10 };
            WfReqTask promotedTask = new() { Id = 12, TaskType = taskType, StateId = 20 };
            handler.ActTicket = new WfTicket { Tasks = { changeableTask, promotedTask } };

            WfReqTask? changeable = await handler.ReloadReqTaskChangeableInCurrentPhase(11, forDeletion: false);
            WfReqTask? promoted = await handler.ReloadReqTaskChangeableInCurrentPhase(12, forDeletion: false);

            Assert.Multiple(() =>
            {
                Assert.That(changeable, Is.SameAs(changeableTask));
                Assert.That(promoted, Is.Null);
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0], Does.EndWith(handler.userConfig.GetText("E8022")));
            });
        }

        [Test]
        public async Task ReloadReqTaskChangeableInCurrentPhase_WhenTaskWasPromotedMeanwhile_ReturnsNullAndReports()
        {
            string taskType = WfTaskType.object_create.ToString();
            WfTicket refreshedTicket = new() { Id = 7, Tasks = { new WfReqTask { Id = 11, TicketId = 7, TaskType = taskType, StateId = 20 } } };
            WfHandler handler = CreateReloadHandler(refreshedTicket);
            List<string> messages = WfHandlerTestAccess.CaptureMessages(handler);
            SetMatrix(handler, taskType, new StateMatrix { LowestInputState = 10, LowestEndState = 20 });
            handler.ActTicket = new WfTicket { Id = 7, Tasks = { new WfReqTask { Id = 11, TicketId = 7, TaskType = taskType, StateId = 10 } } };

            WfReqTask? reloadedTask = await handler.ReloadReqTaskChangeableInCurrentPhase(11, forDeletion: false);

            Assert.Multiple(() =>
            {
                Assert.That(reloadedTask, Is.Null);
                Assert.That(handler.ActTicket, Is.SameAs(refreshedTicket));
                Assert.That(messages, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task ReloadReqTaskChangeableInCurrentPhase_ReturnsReloadedTaskOnlyWhenChangeable()
        {
            string taskType = WfTaskType.object_create.ToString();
            WfReqTask reloadedTaskInWindow = new() { Id = 11, TicketId = 7, TaskType = taskType, StateId = 15 };
            WfReqTask reloadedTaskWithImplTask = new()
            {
                Id = 12,
                TicketId = 7,
                TaskType = taskType,
                StateId = 15,
                ImplementationTasks = [new WfImplTask { Id = 3 }]
            };
            WfTicket refreshedTicket = new() { Id = 7, Tasks = { reloadedTaskInWindow, reloadedTaskWithImplTask } };
            WfHandler handler = CreateReloadHandler(refreshedTicket);
            List<string> messages = WfHandlerTestAccess.CaptureMessages(handler);
            SetMatrix(handler, taskType, new StateMatrix { LowestInputState = 10, LowestEndState = 20 });
            handler.ActTicket = new WfTicket { Id = 7 };

            WfReqTask? deletable = await handler.ReloadReqTaskChangeableInCurrentPhase(11, forDeletion: true);
            WfReqTask? editableWithImplTask = await handler.ReloadReqTaskChangeableInCurrentPhase(12, forDeletion: false);
            WfReqTask? deletableWithImplTask = await handler.ReloadReqTaskChangeableInCurrentPhase(12, forDeletion: true);
            WfReqTask? removedTask = await handler.ReloadReqTaskChangeableInCurrentPhase(13, forDeletion: false);

            Assert.Multiple(() =>
            {
                Assert.That(deletable, Is.SameAs(reloadedTaskInWindow));
                Assert.That(editableWithImplTask, Is.SameAs(reloadedTaskWithImplTask));
                Assert.That(deletableWithImplTask, Is.Null);
                Assert.That(removedTask, Is.Null);
                Assert.That(messages, Has.Count.EqualTo(2));
            });
        }

        [Test]
        public async Task HandlePathAnalysisAction_DisplayFoundDevicesShowsPathAnalysisPopup()
        {
            WfHandler handler = new();
            string externalParams = JsonSerializer.Serialize(new PathAnalysisActionParams { Option = PathAnalysisOptions.DisplayFoundDevices });

            await handler.HandlePathAnalysisAction(externalParams);

            Assert.That(handler.DisplayPathAnalysisMode, Is.True);
        }

        [Test]
        public async Task HandlePathAnalysisAction_WriteToDeviceListWithoutApiDoesNotShowPopup()
        {
            WfHandler handler = new();
            string externalParams = JsonSerializer.Serialize(new PathAnalysisActionParams { Option = PathAnalysisOptions.WriteToDeviceList });

            await handler.HandlePathAnalysisAction(externalParams);

            Assert.That(handler.DisplayPathAnalysisMode, Is.False);
        }

        [Test]
        public async Task HandlePathAnalysisAction_InvalidParamsDoesNotThrow()
        {
            WfHandler handler = new();

            await handler.HandlePathAnalysisAction("{");

            Assert.That(handler.DisplayPathAnalysisMode, Is.False);
        }

        private static WfHandler CreateReloadHandler(WfTicket refreshedTicket)
        {
            ReloadApiConnection apiConnection = new(refreshedTicket);
            WfHandler handler = new();
            handler.userConfig.ReqOwnerBased = false;
            WfDbAccess dbAccess = new((_, _, _, _) => { }, handler.userConfig, apiConnection, null!, true, WorkflowPhases.request);
            SetPrivateField(handler, "dbAcc", dbAccess);
            return handler;
        }

        private static async Task<WfHandler> CreateDbBackedHandler(bool returnNullTaskId, bool forceReloadFailure = false)
        {
            AddReqTaskApiConnection apiConnection = new() { ReturnNullTaskId = returnNullTaskId };
            WfHandler handler = new();
            handler.userConfig.ReqVisibilityBased = forceReloadFailure;
            ActionHandler actionHandler = new(apiConnection, handler);
            await actionHandler.Init(kRequestedStates);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, handler.userConfig, apiConnection, actionHandler, false, WorkflowPhases.request);
            SetPrivateField(handler, "dbAcc", dbAccess);
            handler.ActTicket = new WfTicket { Id = 7 };
            handler.ActReqTask = new WfReqTask { TaskNumber = 1, TaskType = WfTaskType.access.ToString() };
            return handler;
        }

        private static void SetPrivateField<T>(WfHandler handler, string fieldName, T value)
        {
            FieldInfo field = typeof(WfHandler).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException($"Field '{fieldName}' not found.");
            field.SetValue(handler, value);
        }

        private sealed class ReloadApiConnection : SimulatedApiConnection
        {
            private readonly WfTicket refreshedTicket;

            public ReloadApiConnection(WfTicket refreshedTicket)
            {
                this.refreshedTicket = refreshedTicket;
            }

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, FWO.Api.Client.QueryChunkingOptions? chunkingOptions = null)
            {
                if (typeof(QueryResponseType) == typeof(WfTicket))
                {
                    return Task.FromResult((QueryResponseType)(object)refreshedTicket);
                }

                throw new NotSupportedException($"Unexpected query type {typeof(QueryResponseType).Name}.");
            }
        }

        private sealed class AddReqTaskApiConnection : SimulatedApiConnection
        {
            public bool ReturnNullTaskId { get; set; }

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null,
                QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == RequestQueries.newRequestTask)
                {
                    ReturnIdWrapper response = new()
                    {
                        ReturnIds = ReturnNullTaskId ? null! : [new ReturnId { NewIdLong = 201 }]
                    };
                    return Task.FromResult((T)(object)response);
                }
                if (query == RequestQueries.newApproval)
                {
                    ReturnIdWrapper response = new() { ReturnIds = [new ReturnId { NewIdLong = 301 }] };
                    return Task.FromResult((T)(object)response);
                }
                if (query == ModellingQueries.addHistoryEntry || query == ModellingQueries.addHistoryEntryAsService)
                {
                    return Task.FromResult((T)(object)new ReturnIdWrapper { ReturnIds = [] });
                }
                if (query == RequestQueries.getTicketById)
                {
                    throw new InvalidOperationException("reload intentionally unavailable");
                }
                if (query == FlowQueries.getLiveFlowNwObjectIds)
                {
                    return Task.FromResult((T)(object)new List<FlowNwObject>());
                }
                if (query == FlowQueries.getLiveFlowSvcObjectIds)
                {
                    return Task.FromResult((T)(object)new List<FlowSvcObject>());
                }
                throw new NotSupportedException($"Unexpected query: {query}");
            }
        }
    }
}
