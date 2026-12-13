using FWO.Api.Client.Queries;
using FWO.Data.Workflow;
using FWO.Logging;
using System.Globalization;
using System.Text.Json;


namespace FWO.Services.Workflow
{
    public partial class ActionHandler
    {
        /// <summary>
        /// Text key of the ticket comment written when an object is moved into the error state after a timeout.
        /// </summary>
        public const string kAutoPromoteTimeoutTextKey = "auto_promote_timeout";

        private const string kAutoPromoteLogTitle = "AutoPromote";
        private const string kCommentDateFormat = "yyyy-MM-dd HH:mm:ss";
        private const string kCommentSeparator = " ";

        /// <summary>
        /// Clock used to measure how long an object has been in its state.
        /// </summary>
        public TimeProvider Clock { get; set; } = TimeProvider.System;

        private async Task PerformAutoPromote(WfStateAction action, WfStatefulObject statefulObject, WfObjectScopes scope)
        {
            AutoPromoteDecision decision = await GetAutoPromoteDecision(action.ExternalParams, statefulObject, scope);
            if (decision.RemainsInState)
            {
                LogRemainInState(action, decision, statefulObject, scope);
                return;
            }

            int? toState = decision.ToStateId;
            if (toState != null && !states.Any(state => state.Id == toState))
            {
                return;
            }

            if (!await wfHandler.AutoPromote(statefulObject, scope, toState))
            {
                // nothing was moved (e.g. the ticket was changed concurrently), so there is nothing to document
                return;
            }
            await AddAutoPromoteComment(decision.TicketComment);
            if (WfStateAction.HasConfirmUiMessage(action.ExternalParams))
            {
                wfHandler.DisplayMessage(null, action.Name, BuildAutoPromoteMessage(statefulObject), false);
            }
        }

        private async Task<AutoPromoteDecision> GetAutoPromoteDecision(string externalParams, WfStatefulObject statefulObject, WfObjectScopes scope)
        {
            if (!WfStateAction.TryParseAutoPromoteParams(externalParams, out int? toState, out ConditionalAutoPromoteParams? conditionalParams))
            {
                throw new JsonException("Extparams could not be parsed.");
            }

            if (conditionalParams == null)
            {
                return new AutoPromoteDecision(toState);
            }

            ConditionalCheckResult checkResult = await EvaluateConditionalAutoPromote(conditionalParams, statefulObject, scope);
            if (checkResult.Passed)
            {
                return ConditionalDecision(conditionalParams.IfCompliantState, checkResult.TicketComment, statefulObject);
            }

            AutoPromoteDecision? errorDecision = await CheckErrorConditions(conditionalParams, checkResult, statefulObject, scope);
            return errorDecision ?? ConditionalDecision(conditionalParams.IfNotCompliantState, checkResult.TicketComment, statefulObject);
        }

        /// <summary>
        /// A conditional target equal to the current state keeps the object where it is, so that a periodically
        /// performed action neither moves the object into its own state nor comments the ticket on every run.
        /// The target "automatic" is not supported for conditional targets; configurations saved with it keep the
        /// object where it is as well, and the decision is marked so that the misconfiguration is logged.
        /// </summary>
        private static AutoPromoteDecision ConditionalDecision(int targetState, string? ticketComment, WfStatefulObject statefulObject)
        {
            if (targetState == WfStateAction.AutomaticStateId)
            {
                return AutoPromoteDecision.RemainForAutomaticTarget;
            }

            return targetState == statefulObject.StateId
                ? AutoPromoteDecision.Remain
                : new AutoPromoteDecision(targetState, ticketComment);
        }

        /// <summary>
        /// Logs that the object stays in its state: as warning for the unsupported conditional target "automatic",
        /// so that the misconfigured action becomes visible, otherwise as debug message.
        /// </summary>
        private static void LogRemainInState(WfStateAction action, AutoPromoteDecision decision, WfStatefulObject statefulObject, WfObjectScopes scope)
        {
            long objectId = GetStatefulObjectId(statefulObject, scope);
            if (decision.HasAutomaticTarget)
            {
                Log.WriteWarning(kAutoPromoteLogTitle, $"Action '{action.Name}' has the conditional target \"automatic\", which is not supported. " +
                    $"{scope} {objectId} remains in state {statefulObject.StateId}. Select a state or \"Remain in state\" as target.");
                return;
            }
            Log.WriteDebug(kAutoPromoteLogTitle, $"Action '{action.Name}' keeps {scope} {objectId} in state {statefulObject.StateId}.");
        }

        /// <summary>
        /// Checks the error conditions after the check did not pass. The first condition that applies moves the
        /// object into the error state instead of the target for a check that did not pass.
        /// </summary>
        /// <param name="conditionalParams">Parameters of the conditional auto-forward.</param>
        /// <param name="checkResult">Result of the check that did not pass; its comment is kept in the error comment.</param>
        /// <param name="statefulObject">Object the action is performed for.</param>
        /// <param name="scope">Scope of the object.</param>
        /// <returns>The decision for the error state, or null when no error state is set or no condition applies.</returns>
        private async Task<AutoPromoteDecision?> CheckErrorConditions(ConditionalAutoPromoteParams conditionalParams, ConditionalCheckResult checkResult,
            WfStatefulObject statefulObject, WfObjectScopes scope)
        {
            if (conditionalParams.ErrorState is not int errorState)
            {
                return null;
            }

            string? timeoutComment = await CheckTimeout(conditionalParams.ErrorConditions, statefulObject, scope);
            return timeoutComment == null
                ? null
                : ConditionalDecision(errorState, CombineComments(timeoutComment, checkResult.TicketComment), statefulObject);
        }

        /// <summary>
        /// Joins the comment documenting an error condition and the comment of the check that did not pass,
        /// e.g. the list of missing managements, into one ticket comment.
        /// </summary>
        private static string CombineComments(string errorComment, string? checkComment)
        {
            return string.IsNullOrWhiteSpace(checkComment)
                ? errorComment
                : errorComment + kCommentSeparator + checkComment;
        }

        /// <summary>
        /// Checks whether the object has been in its state for longer than the configured timeout.
        /// </summary>
        /// <returns>The ticket comment documenting the timeout, or null when no timeout applies.</returns>
        private async Task<string?> CheckTimeout(ConditionalErrorConditions errorConditions, WfStatefulObject statefulObject, WfObjectScopes scope)
        {
            if (!errorConditions.HasTimeout)
            {
                return null;
            }

            DateTime? stateEntry = await GetStateEntryTime(statefulObject, scope);
            if (stateEntry is not DateTime enteredAt)
            {
                return null;
            }

            int timeoutMinutes = errorConditions.TimeoutMinutes!.Value;
            TimeSpan timeInState = Clock.GetUtcNow().UtcDateTime - enteredAt.ToUniversalTime();
            if (timeInState < TimeSpan.FromMinutes(timeoutMinutes))
            {
                return null;
            }

            string enteredAtText = enteredAt.ToLocalTime().ToString(kCommentDateFormat, CultureInfo.InvariantCulture);
            Log.WriteInfo(kAutoPromoteLogTitle, $"{scope} {GetStatefulObjectId(statefulObject, scope)} is in state {statefulObject.StateId} " +
                $"since {enteredAtText}, longer than the timeout of {timeoutMinutes} minutes.");
            return string.Format(CultureInfo.InvariantCulture, wfHandler.userConfig.GetText(kAutoPromoteTimeoutTextKey), timeoutMinutes, enteredAtText);
        }

        /// <summary>
        /// Returns the time the object entered its current state, taken from the state change the middleware
        /// recorded when it executed the state actions.
        /// </summary>
        /// <returns>The time, or null when no state change into the current state is recorded.</returns>
        private async Task<DateTime?> GetStateEntryTime(WfStatefulObject statefulObject, WfObjectScopes scope)
        {
            long objectId = GetStatefulObjectId(statefulObject, scope);
            if (objectId <= 0)
            {
                return null;
            }

            try
            {
                List<WfStateChangeExecution> executions = await apiConnection.SendQueryAsync<List<WfStateChangeExecution>>(
                    RequestQueries.getStateChangeExecution, new { objectScope = scope.ToString(), objectId }) ?? [];
                WfStateChangeExecution? execution = executions.FirstOrDefault(candidate => candidate.ToStateId == statefulObject.StateId);
                if (execution == null)
                {
                    Log.WriteDebug(kAutoPromoteLogTitle, $"No recorded state change of {scope} {objectId} into state {statefulObject.StateId}.");
                    return null;
                }
                return execution.ExecutedAt.ToLocalTime();
            }
            catch (Exception exception)
            {
                Log.WriteWarning(kAutoPromoteLogTitle, $"State entry time of {scope} {objectId} could not be read: {exception.Message}");
                return null;
            }
        }

        private async Task AddAutoPromoteComment(string? commentText)
        {
            if (string.IsNullOrWhiteSpace(commentText) || wfHandler.ActTicket.Id <= 0)
            {
                return;
            }
            await wfHandler.ConfAddCommentToTicket(commentText);
        }

        private async Task<ConditionalCheckResult> EvaluateConditionalAutoPromote(ConditionalAutoPromoteParams conditionalParams, WfStatefulObject statefulObject, WfObjectScopes scope)
        {
            return conditionalParams.ToBeCalled switch
            {
                ToBeCalled.PolicyCheck => new ConditionalCheckResult(
                    await ExecutePolicyCheck(conditionalParams.PolicyIds, conditionalParams.CheckResultLabel, statefulObject, scope)),
                ToBeCalled.RolloutCheck => await ExecuteRolloutCheck(conditionalParams.CheckResultLabel, statefulObject, scope),
                _ => new ConditionalCheckResult(false)
            };
        }

        private IRequestedRulePolicyChecker? ResolvePolicyChecker()
        {
            if (requestedRulePolicyChecker == null)
            {
                Log.WriteDebug("Policy Check", "No policy checker is attached to the action handler. Resolving the configured policy checker factory.");
                requestedRulePolicyChecker = (ServiceProvider.Services?.GetService(typeof(IRequestedRulePolicyCheckerFactory))
                    as IRequestedRulePolicyCheckerFactory)?.Create(wfHandler.userConfig, apiConnection, wfHandler.MiddlewareClient);
            }
            return requestedRulePolicyChecker;
        }

        /// <summary>
        /// Checks the requested rules against the selected policies. For the ticket scope all access tasks of the ticket
        /// decide; for the request task, approval and implementation task scopes the related request task decides together
        /// with the request tasks bundled with it, as a bundle is promoted as a whole. The other tasks of the ticket define
        /// the requested objects and groups. Tasks that request no rule (groups, objects, deletions, new interfaces) count as
        /// compliant; for the request task, approval and implementation task scopes, generic tasks and requested rules without
        /// source, destination or service count as not compliant.
        /// </summary>
        /// <param name="selectedPolicyIds">Policies to check against.</param>
        /// <param name="checkResultLabel">Optional label under which the result of each deciding rule task is stored.</param>
        /// <param name="statefulObject">Object the action is performed for.</param>
        /// <param name="scope">Scope of the object.</param>
        /// <returns>True if every deciding access task complies with the selected policies.</returns>
        private async Task<bool> ExecutePolicyCheck(IEnumerable<int> selectedPolicyIds, string checkResultLabel, WfStatefulObject statefulObject, WfObjectScopes scope)
        {
            try
            {
                WfTicket? ticket = await GetCallingTicket(statefulObject, scope);
                List<WfReqTask> policyCheckTasks = ticket == null ? [] : PolicyCheckTasks(ticket);
                List<WfReqTask> decidingTasks = ticket == null ? [] : DecidingPolicyCheckTasks(ticket, policyCheckTasks, statefulObject, scope);
                List<WfReqTask> decidingRuleTasks = [.. decidingTasks.Where(IsPolicyCheckRuleTask)];
                List<WfReqTask> uncheckedWideningTasks = UncheckedWideningTasks(decidingTasks, decidingRuleTasks);
                if (uncheckedWideningTasks.Count > 0)
                {
                    Log.WriteWarning("Policy Check", $"Request tasks {string.Join(", ", uncheckedWideningTasks.Select(task => task.Id))} add group members " +
                        "or change objects that existing rules may use, which the policy check cannot assess; treating it as not compliant.");
                    await AttachCheckResultLabel(decidingRuleTasks, checkResultLabel, false);
                    return false;
                }
                if (!decidingRuleTasks.Any(RequestTaskCompliance.IsCheckedTask))
                {
                    if (decidingTasks.Count > 0)
                    {
                        Log.WriteInfo("Policy Check", "No policy-checkable rule tasks were found; treating the conditional policy check as compliant.");
                        await AttachCheckResultLabel(decidingRuleTasks, checkResultLabel, true);
                        return true;
                    }

                    Log.WriteWarning("Policy Check", "No request tasks to decide the conditional policy check were found; treating it as not compliant.");
                    return false;
                }

                IRequestedRulePolicyChecker? checker = ResolvePolicyChecker();
                if (checker == null)
                {
                    Log.WriteWarning("Policy Check", "No requested-rule policy checker factory is registered. Policy check cannot be executed.");
                    return false;
                }

                // the tasks that are not checked themselves define requested objects and groups used by the deciding tasks
                List<WfReqTask> tasksWithContext = [.. policyCheckTasks.Where(task => decidingTasks.Contains(task) || !RequestTaskCompliance.IsCheckedTask(task))];
                List<TaskCheckResult> taskResults = await CheckPolicyCheckTasks(checker, [.. selectedPolicyIds], decidingRuleTasks, tasksWithContext);
                bool isCompliant = taskResults.All(taskResult => taskResult.Passed);
                Log.WriteDebug("Policy Check", $"Requested-rule policy check for {scope} {GetStatefulObjectId(statefulObject, scope)} completed with result '{isCompliant}' " +
                    $"(request tasks {string.Join(", ", taskResults.Select(taskResult => $"{taskResult.Task.Id}: {taskResult.Passed}"))}).");
                await AttachCheckResultLabels(taskResults, checkResultLabel);
                return isCompliant;
            }
            catch (Exception exc)
            {
                Log.WriteError("Policy Check", "Conditional compliance evaluation failed.", exc);
                return false;
            }
        }

        /// <summary>
        /// Returns the tasks whose check result decides the conditional policy check: for the ticket scope all tasks to check,
        /// for the request task, approval and implementation task scopes the related request task and the request tasks
        /// bundled with it, as long as they are tasks to check. If none of them is a task to check and none of them requests
        /// a rule (e.g. group deletion or new interface tasks), they are returned as they are and count as compliant.
        /// Generic tasks and requested rules without source, destination or service cannot be checked, so then no task decides.
        /// </summary>
        private List<WfReqTask> DecidingPolicyCheckTasks(WfTicket ticket, List<WfReqTask> policyCheckTasks, WfStatefulObject statefulObject, WfObjectScopes scope)
        {
            if (scope is not (WfObjectScopes.RequestTask or WfObjectScopes.Approval or WfObjectScopes.ImplementationTask))
            {
                return policyCheckTasks;
            }

            long requestTaskId = GetCallingRequestTaskId(statefulObject, scope);
            WfReqTask? requestTask = ticket.Tasks.FirstOrDefault(task => task.Id == requestTaskId);
            if (requestTask == null)
            {
                Log.WriteWarning("Policy Check", $"Request task {requestTaskId} of {scope} {GetStatefulObjectId(statefulObject, scope)} was not found in its ticket.");
                return [];
            }

            List<WfReqTask> bundledTasks = WfHandler.GetBundledRequestTasks(ticket.Tasks, requestTask, wfHandler.userConfig.ReqConsiderBundling);
            List<WfReqTask> decidingTasks = [.. policyCheckTasks.Where(bundledTasks.Contains)];
            if (decidingTasks.Count > 0)
            {
                return decidingTasks;
            }

            List<long> uncheckableTaskIds = [.. bundledTasks.Where(MayRequestRule).Select(task => task.Id)];
            if (uncheckableTaskIds.Count > 0)
            {
                Log.WriteWarning("Policy Check", $"Request tasks {string.Join(", ", uncheckableTaskIds)} cannot be checked for {scope} " +
                    $"{GetStatefulObjectId(statefulObject, scope)}: they request a rule without source, destination or service, or are generic tasks.");
                return [];
            }
            return bundledTasks;
        }

        /// <summary>
        /// Returns the deciding tasks that can widen rules outside the check: members added to an existing group, or changed
        /// objects, change every rule using that group or object. Only a group change whose group is used by an assessed
        /// rule task of the check is covered, as far as that rule goes.
        /// </summary>
        private static List<WfReqTask> UncheckedWideningTasks(List<WfReqTask> decidingTasks, List<WfReqTask> decidingRuleTasks)
        {
            // the policy checker resolves a group of a requested rule by its name, which group tasks carry in GrpName
            HashSet<string> checkedGroupNames = new(decidingRuleTasks
                .Where(RequestTaskCompliance.IsCheckedTask)
                .SelectMany(task => task.Elements)
                .Select(element => element.GroupName ?? "")
                .Where(groupName => groupName != ""), StringComparer.OrdinalIgnoreCase);
            return [.. decidingTasks.Where(task => WidensExistingRules(task)
                && (task.TaskType != WfTaskType.group_modify.ToString()
                    || !checkedGroupNames.Contains(task.GetAddInfoValue(AdditionalInfoKeys.GrpName))))];
        }

        private static bool AddsToGroup(WfReqElement element)
        {
            return element.RequestAction == RequestAction.create.ToString() || element.RequestAction == RequestAction.modify.ToString();
        }

        /// <summary>
        /// Whether the task changes a group or object that existing rules may use, so that these rules allow more:
        /// a group change adding members, or an object change. New groups and objects are used by no existing rule, and
        /// removals only narrow the rules.
        /// </summary>
        private static bool WidensExistingRules(WfReqTask task)
        {
            if (task.TaskType == WfTaskType.object_modify.ToString())
            {
                return true;
            }
            return task.TaskType == WfTaskType.group_modify.ToString() && task.Elements.Any(AddsToGroup);
        }

        /// <summary>
        /// Whether the task may request a rule to be created or changed: access and rule modification tasks, and generic tasks,
        /// whose free text may request anything.
        /// </summary>
        private static bool MayRequestRule(WfReqTask task)
        {
            return task.TaskType == WfTaskType.access.ToString()
                || task.TaskType == WfTaskType.rule_modify.ToString()
                || task.TaskType == WfTaskType.generic.ToString();
        }

        /// <summary>
        /// Returns the id of the request task the object belongs to: the request task itself, the request task of the approval
        /// resp. implementation task, or else the active request task of the workflow handler.
        /// </summary>
        private long GetCallingRequestTaskId(WfStatefulObject statefulObject, WfObjectScopes scope)
        {
            return scope switch
            {
                WfObjectScopes.RequestTask when statefulObject is WfReqTask requestTask => requestTask.Id,
                WfObjectScopes.Approval when statefulObject is WfApproval { TaskId: > 0 } approval => approval.TaskId,
                WfObjectScopes.ImplementationTask when statefulObject is WfImplTask { ReqTaskId: > 0 } implTask => implTask.ReqTaskId,
                _ => wfHandler.ActReqTask.Id
            };
        }

        /// <summary>
        /// Checks the deciding rule tasks together with the tasks defining the requested objects and groups and returns the
        /// result per deciding rule task; deletions are not checked and pass. The results are checked per task, so that the
        /// result of each access task can be stored for the approval views. Checkers without a per-task check use the overall
        /// check, whose result then applies to every deciding rule task. The results are only stored if the action checks all
        /// configured policies, as the approval views do.
        /// </summary>
        private async Task<List<TaskCheckResult>> CheckPolicyCheckTasks(IRequestedRulePolicyChecker checker, List<int> selectedPolicyIds,
            List<WfReqTask> decidingRuleTasks, List<WfReqTask> tasksWithContext)
        {
            List<WfReqTask> checkedTasks = [.. decidingRuleTasks.Where(RequestTaskCompliance.IsCheckedTask)];
            IReadOnlyDictionary<long, RequestTaskComplianceResult> taskResults = await checker.CheckRequestTasks(selectedPolicyIds, tasksWithContext);
            if (taskResults.Count == 0 || !checkedTasks.All(task => taskResults.ContainsKey(task.Id)))
            {
                bool overallResult = await checker.AreRequestTasksCompliant(selectedPolicyIds, tasksWithContext);
                return [.. decidingRuleTasks.Select(task => new TaskCheckResult(task, overallResult))];
            }

            if (selectedPolicyIds.Where(policyId => policyId > 0).ToHashSet().SetEquals(GetConditionalPolicyCheckIds()))
            {
                await StoreComplianceResults(checkedTasks, taskResults);
            }
            return [.. decidingRuleTasks.Select(task => new TaskCheckResult(task,
                !RequestTaskCompliance.IsCheckedTask(task) || taskResults[task.Id].IsCompliant))];
        }

        /// <summary>
        /// Stores the same check result under the label in the additional info of all given request tasks.
        /// </summary>
        private Task AttachCheckResultLabel(IEnumerable<WfReqTask> requestTasks, string checkResultLabel, bool passed)
        {
            return AttachCheckResultLabels([.. requestTasks.Select(task => new TaskCheckResult(task, passed))], checkResultLabel);
        }

        /// <summary>
        /// Stores the check result of each request task under the label in its additional info. Tasks already
        /// carrying their result are left alone, so that a periodically performed check does not write them again.
        /// </summary>
        private async Task AttachCheckResultLabels(List<TaskCheckResult> taskResults, string checkResultLabel)
        {
            if (string.IsNullOrWhiteSpace(checkResultLabel))
            {
                return;
            }

            string label = checkResultLabel.Trim();
            foreach (bool passed in kStoredComplianceValues)
            {
                string result = passed.ToString().ToLowerInvariant();
                List<WfReqTask> changedTasks = [.. taskResults
                    .Where(taskResult => taskResult.Passed == passed && taskResult.Task.GetAddInfoValue(label) != result)
                    .Select(taskResult => taskResult.Task)];
                if (changedTasks.Count > 0)
                {
                    await wfHandler.SetAddInfoInReqTasks(changedTasks, label, result);
                }
            }
        }

        /// <summary>Result of a check for one request task.</summary>
        /// <param name="Task">The checked request task.</param>
        /// <param name="Passed">Whether the task passed the check.</param>
        private sealed record TaskCheckResult(WfReqTask Task, bool Passed);

        /// <summary>Returns the access tasks of the ticket together with the tasks defining the requested objects and groups.</summary>
        private static List<WfReqTask> PolicyCheckTasks(WfTicket ticket)
        {
            return ticket.Tasks
                .Where(task => task.GetNwObjectElements(ElemFieldType.source).Count > 0)
                .Where(task => task.GetNwObjectElements(ElemFieldType.destination).Count > 0)
                .Where(task => task.GetServiceElements().Count > 0)
                .Concat(ticket.Tasks.Where(task =>
                    task.TaskType == WfTaskType.group_create.ToString()
                    || task.TaskType == WfTaskType.group_modify.ToString()
                    || task.TaskType == WfTaskType.object_create.ToString()
                    || task.TaskType == WfTaskType.object_modify.ToString()
                    || (string.Equals(task.RequestAction, nameof(RequestAction.delete), StringComparison.OrdinalIgnoreCase)
                        && task.GetRuleElements().Count > 0)))
                .Distinct()
                .ToList();
        }

        private static bool IsPolicyCheckRuleTask(WfReqTask task)
        {
            return task.GetNwObjectElements(ElemFieldType.source).Count > 0
                && task.GetNwObjectElements(ElemFieldType.destination).Count > 0
                && task.GetServiceElements().Count > 0;
        }

        private async Task<WfTicket?> GetCallingTicket(WfStatefulObject statefulObject, WfObjectScopes scope)
        {
            if (scope == WfObjectScopes.Ticket && statefulObject is WfTicket ticket)
            {
                return ticket;
            }

            if (wfHandler.ActTicket.Tasks.Count > 0)
            {
                return wfHandler.ActTicket;
            }

            WfReqTask? requestTask = scope switch
            {
                WfObjectScopes.RequestTask when statefulObject is WfReqTask reqTask => reqTask,
                WfObjectScopes.ImplementationTask when wfHandler.ActReqTask.Id > 0 => wfHandler.ActReqTask,
                WfObjectScopes.Approval when wfHandler.ActReqTask.Id > 0 => wfHandler.ActReqTask,
                _ => null
            };
            if (requestTask?.TicketId > 0)
            {
                try
                {
                    WfTicket? fullTicket = await apiConnection.SendQueryAsync<WfTicket>(RequestQueries.getTicketById,
                        new { id = requestTask.TicketId });
                    if (fullTicket?.Id > 0)
                    {
                        fullTicket.UpdateCidrsInTaskElements();
                        return fullTicket;
                    }
                    return new WfTicket { Tasks = [requestTask] };
                }
                catch (Exception exc)
                {
                    Log.WriteWarning("Policy Check", $"Could not load full ticket {requestTask.TicketId} for policy check. Falling back to the current request task. {exc.Message}");
                }
            }

            return requestTask == null
                ? null
                : new WfTicket { Tasks = [requestTask] };
        }
    }
}
