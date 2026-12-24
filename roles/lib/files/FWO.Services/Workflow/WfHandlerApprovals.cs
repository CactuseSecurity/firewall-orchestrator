using FWO.Basics;
using FWO.Data;
using FWO.Data.Workflow;
using System.Text.Json;

namespace FWO.Services.Workflow
{
    public partial class WfHandler
    {
        public bool DisplayAssignApprovalMode = false;
        public bool DisplayApprovalCommentMode = false;

        // approvals

        public async Task SetApprovalEnv(WfApproval? approval = null, bool createIfMissing = true)
        {
            if (approval != null)
            {
                ActApproval = new WfApproval(approval);
            }
            else
            {
                if (ActReqTask.Approvals.Count == 0 && createIfMissing)
                {
                    await AddApproval();
                }
                ActApproval = ActReqTask.Approvals.FirstOrDefault(x => x.StateId < ActStateMatrix.LowestEndState)
                    ?? ActReqTask.Approvals.LastOrDefault() ?? new();  // todo: select own approvals
            }
        }

        public void SetApprovalPopUpOpt(ObjAction action)
        {
            DisplayAssignApprovalMode = action == ObjAction.displayAssign;
            DisplayApprovalCommentMode = action == ObjAction.displayComment;
        }

        public async Task SelectApprovalPopUp(WfApproval approval, ObjAction action)
        {
            await SetApprovalEnv(approval);
            SetApprovalPopUpOpt(action);
        }

        public void ResetApprovalActions()
        {
            DisplayAssignApprovalMode = false;
            DisplayApprovalCommentMode = false;
        }

        public async Task AddApproval(string extParams = "")
        {
            ApprovalParams approvalParams = new();
            if (extParams != "")
            {
                approvalParams = JsonSerializer.Deserialize<ApprovalParams>(extParams) ?? throw new JsonException("Extparams could not be parsed.");
            }

            DateOnly? deadline = null;
            if (extParams != "")
            {
                deadline = approvalParams.Deadline > 0 ? userConfig.Today().AddDays(approvalParams.Deadline) : null;
            }
            else
            {
                int? appDeadline = PrioList.FirstOrDefault(x => x.NumPrio == ActTicket.Priority)?.ApprovalDeadline;
                deadline = appDeadline != null && appDeadline > 0 ? userConfig.Today().AddDays((int)appDeadline) : null;
            }

            WfApproval approval = new()
            {
                TaskId = ActReqTask.Id,
                StateId = extParams != "" ? approvalParams.StateId : ActStateMatrix.LowestInputState,
                ApproverGroup = extParams != "" ? approvalParams.ApproverGroup : "", // todo: get from owner ???,
                TenantId = ActTicket.TenantId, // ??
                DeadlineDate = deadline,
                InitialApproval = ActReqTask.Approvals.Count == 0
            };
            if (!approval.InitialApproval && dbAcc != null)
            {
                // todo: checks if new approval allowed (only one open per group?, ...)
                approval.Id = await dbAcc.AddApprovalToDb(approval, ActTicket.Id, ActTicket.Requester);
                DisplayMessageInUi(null, userConfig.GetText("add_approval"), userConfig.GetText("U8002"), false);
            }
            ActReqTask.Approvals.Add(approval);
        }

        /// <summary>
        /// Promotes the approval into the state set on it, e.g. by a configured button; the request task follows its approvals.
        /// </summary>
        /// <returns>False if the approval was not promoted: its request task was not found, or the promotion was refused as it
        /// would change something the acting person cannot see (see <see cref="RefusesApprovalBeyondCaller"/>); the approval
        /// then holds the state it was read in.</returns>
        private async Task<bool> PromoteApproval(WfApproval approval)
        {
            if (!SetReqTaskEnv(approval.TaskId))
            {
                return false;
            }

            int readStateId = approval.StateChanged() ? approval.ChangedFrom() : approval.StateId;
            await SetApprovalEnv(approval, false);
            StateMatrix approvalTaskMatrix = stateMatrixDict.Matrices[ActReqTask.TaskType];
            approval.StateId = approvalTaskMatrix.GetApprovalStateForRequestTask(approval.StateId);
            if (await TryApproveTask(approval))
            {
                return true;
            }
            approval.StateId = readStateId;
            approval.ResetStateChanged();
            return false;
        }

        /// <summary>
        /// Sets the active approval into the state of the given one; the request task follows its approvals, and the ticket
        /// its request tasks.
        /// </summary>
        /// <param name="approval">Approval holding the target state and the comment.</param>
        public async Task ApproveTask(WfStatefulObject approval)
        {
            await TryApproveTask(approval);
        }

        /// <summary>See <see cref="ApproveTask"/>.</summary>
        /// <returns>False if the approval was refused, see <see cref="RefusesApprovalBeyondCaller"/>.</returns>
        private async Task<bool> TryApproveTask(WfStatefulObject approval)
        {
            using IDisposable stateChangeCommentScope = BeginStateChangeComment(approval.OptComment());
            try
            {
                if (await RefusesApprovalBeyondCaller(ActApproval, approval.StateId))
                {
                    ApproveReqTaskMode = false;
                    DisplayApproveMode = false;
                    return false;
                }
                ActApproval.StateId = approval.StateId;
                if (ActApproval.StateId >= ActStateMatrix.LowestEndState)
                {
                    ActApproval.ApprovalDate = DateTime.UtcNow;
                    ActApproval.ApproverDn = CurrentUserDn();
                }
                if (approval.OptComment() != null && approval.OptComment() != "")
                {
                    await ConfAddCommentToApproval(approval.OptComment()!);
                }

                if (ActApproval.Sanitize())
                {
                    DisplayMessageInUi(null, userConfig.GetText("save_approval"), userConfig.GetText("U0001"), true);
                }
                await UpdateActApproval();
                await UpdateActReqTaskStateFromApprovals();
                SyncActTicketFromReqTask(ActReqTask);
                await UpdateActTicketStateFromReqTasks();
                ApproveReqTaskMode = false;
                DisplayApproveMode = false;
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("save_approval"), "", true);
            }
            return true;
        }

        public async Task AssignApprovalGroup(WfStatefulObject statefulObject)
        {
            ActApproval.AssignedGroup = statefulObject.AssignedGroup;
            await AssignApproval(statefulObject);
        }

        public async Task AssignApprovalBack() // Todo: implement callers
        {
            ActApproval.AssignedGroup = ActApproval.RecentHandler?.Dn;
            await AssignApproval(ActApproval);
        }

        public async Task ConfAddCommentToApproval(string commentText)
        {
            WfComment comment = new()
            {
                Scope = WfObjectScopes.Approval.ToString(),
                CreationDate = DateTime.UtcNow,
                Creator = userConfig.User,
                CommentText = commentText
            };
            if (dbAcc != null)
            {
                long commentId = await dbAcc.AddCommentToDb(comment);
                if (commentId != 0)
                {
                    await dbAcc.AssignCommentToApprovalInDb(ActApproval.Id, commentId);
                }
            }
            ActApproval.Comments.Add(new WfCommentDataHelper(comment) { });
            DisplayApprovalCommentMode = false;
        }

        private async Task AssignApproval(WfStatefulObject statefulObject)
        {
            ActApproval.RecentHandler = ActApproval.CurrentHandler;
            await UpdateActApproval();
            if (ActionHandler != null)
            {
                await ActionHandler.DoOnAssignmentActions(statefulObject, WfObjectScopes.Approval, ActApproval.AssignedGroup);
            }
            DisplayAssignApprovalMode = false;
        }

        private async Task UpdateActApproval(bool triggerActions = true)
        {
            if (dbAcc != null)
            {
                await dbAcc.UpdateApprovalInDb(ActApproval, ActTicket.Id, ActTicket.Requester, triggerActions);
            }
            ActReqTask.Approvals[ActReqTask.Approvals.FindIndex(x => x.Id == ActApproval.Id)] = ActApproval;
        }

        private async Task UpdateActReqTaskStateFromApprovals(bool triggerActions = true)
        {
            if (ActReqTask.Approvals.Count > 0)
            {
                List<int> approvalStates = [];
                foreach (var approval in ActReqTask.Approvals)
                {
                    approvalStates.Add(approval.StateId);
                }
                int derivedState = ActStateMatrix.getDerivedStateFromSubStates(approvalStates);
                // An approval action must not downgrade a request task that
                // has already entered a later workflow phase.
                if (derivedState > ActReqTask.StateId)
                {
                    ActReqTask.StateId = derivedState;
                }
            }
            await UpdateActReqTaskState(triggerActions);

            // in the case impl tasks are already existing; a person writes only those they can see
            List<WfImplTask> implTasksToFollow = await ImplTasksWritableForCaller(ActReqTask, ActReqTask.ImplementationTasks);
            // Read the stored ticket once instead of once per implementation task: UpdateImplTaskStateInDb
            // loads the full ticket graph when it is not given one, which matters for request tasks
            // spread over many devices.
            WfTicket? storedTicket = dbAcc != null && implTasksToFollow.Count > 0
                ? await dbAcc.LoadPreviousTicket(ActReqTask.TicketId)
                : null;
            foreach (var implTask in implTasksToFollow)
            {
                implTask.StateId = ActReqTask.StateId;
                await PersistImplTaskState(implTask, null, triggerActions, storedTicket);
            }
        }

        /// <summary>
        /// Moves pending approvals of the given request tasks to the approval outcome that matches the current request task state.
        /// Approvals that are already completed, or not behind their request task, are left untouched.
        /// </summary>
        private async Task SyncPendingApprovalsToReqTaskStates(List<WfReqTask> reqTasks)
        {
            foreach (WfReqTask reqTask in reqTasks)
            {
                StateMatrix reqTaskMatrix = stateMatrixDict.Matrices.TryGetValue(reqTask.TaskType, out StateMatrix? configuredMatrix)
                    ? configuredMatrix
                    : ActStateMatrix;
                await UpdateReqTaskAndApprovalStatesFromTicket(reqTask, reqTaskMatrix, reqTask.StateId);
            }
        }

        private async Task AddImplicitApprovalComment(WfApproval approval)
        {
            string commentText = userConfig.ReqImplicitApprovalComment;
            if (string.IsNullOrWhiteSpace(commentText))
            {
                return;
            }
            await AddApprovalComment(approval, commentText, SystemCommentUser());
        }

        private static UiUser SystemCommentUser()
        {
            return new UiUser
            {
                DbId = 0,
                Name = GlobalConst.kSystemUser,
                Dn = GlobalConst.kSystemUser
            };
        }

        private async Task AddApprovalComment(WfApproval approval, string commentText, UiUser? creator = null)
        {
            WfComment comment = new()
            {
                Scope = WfObjectScopes.Approval.ToString(),
                CreationDate = DateTime.UtcNow,
                Creator = creator ?? userConfig.User,
                CommentText = commentText
            };

            if (dbAcc != null && approval.Id > 0)
            {
                long commentId = await dbAcc.AddCommentToDb(comment);
                if (commentId != 0)
                {
                    await dbAcc.AssignCommentToApprovalInDb(approval.Id, commentId);
                }
            }
            approval.Comments.Add(new WfCommentDataHelper(comment) { });
        }
    }
}
