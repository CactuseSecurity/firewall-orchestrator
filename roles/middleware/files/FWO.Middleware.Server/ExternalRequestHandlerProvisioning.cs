using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Workflow;
using FWO.Logging;
using FWO.Services;
using FWO.Services.Workflow;
using System.Text.Json;

namespace FWO.Middleware.Server
{
    /// <summary>
    /// Provisioning of a ticket along its provisioning work list, see <see cref="ProvisioningWorkList"/>.
    /// </summary>
    public partial class ExternalRequestHandler
    {
        private const string kProvisioningLogTitle = "Provisioning";
        private const string kWorkflowAlertSource = "workflow";

        /// <summary>
        /// Creates the external request for the next entry of the provisioning work list of a ticket: a request task
        /// handed to its external ticket system, or an implementation task written to the firewall. The requests of a
        /// ticket run one after another, so nothing is created while a request of the ticket is still being processed or
        /// waits for a person. Started by a button or by a state, it is the same: implementation tasks on Manual targets
        /// are left to a person; the button of an implementation task writes one (see <see cref="ProvisionImplTask"/>), and
        /// a button of the ticket or a request task set to write manual targets releases its scope, see
        /// <see cref="ProvisioningRelease"/>.
        /// The work list is built anew from the current tasks and settings each time, so a second call creates nothing
        /// twice and a finished entry, e.g. set to done by hand, is skipped. After a finished firewall write whose
        /// implementation task is still not finished, nothing is created and a workflow alert is raised, as the same
        /// task would be written again.
        /// The open tasks of the ticket the provisioning writes itself are marked with each step, also outside a request
        /// task scope, as the provisioning goes on in the ticket scope after the first request. A provisioning that stops,
        /// e.g. after a failure, leaves its marks behind: they count only while a request of the ticket carries the
        /// provisioning on, see <see cref="WfImplTask.ProvisioningRunning"/>.
        /// </summary>
        /// <param name="ticketId">Ticket to provision.</param>
        /// <param name="scopeReqTaskId">Request task in the request task scope; null in the ticket scope.</param>
        /// <param name="previousRequest">Request just finished, if the provisioning continues after it; a group change it
        /// made may let the next request to an external ticket system wait some cycles, see <see cref="GetWaitCycles"/>,
        /// and a release by a button it carries continues.</param>
        /// <param name="writeManualTargets">True if a person pressed a button set to write manual targets as well: the
        /// scope is released, and a wait for a person ends.</param>
        /// <returns>true if a request was created or nothing is to be done; false if the provisioning failed.</returns>
        public async Task<bool> StartProvisioning(long ticketId, long? scopeReqTaskId = null, ExternalRequest? previousRequest = null,
            bool writeManualTargets = false)
        {
            if (IsSingleImplTaskRequest(previousRequest) && !ResumesProvisioning(previousRequest))
            {
                Log.WriteInfo(kProvisioningLogTitle, $"External request {previousRequest?.Id} wrote a single implementation task of ticket {ticketId}; nothing follows it.");
                return true;
            }
            try
            {
                WfTicket? ticket = await InitAndResolve(ticketId);
                if (ticket == null)
                {
                    Log.WriteWarning(kProvisioningLogTitle, $"Ticket {ticketId} not found.");
                    return false;
                }
                if (await StopsAfterUnfinishedWrite(ticket, previousRequest))
                {
                    return false;
                }
                if (!TryFindScopeTask(ticket, scopeReqTaskId, out WfReqTask? scopeTask))
                {
                    return false;
                }
                List<ExternalRequest> unfinishedRequests = await GetUnfinishedRequests(ticket.Id);
                bool blocked = BlocksNewRequests(unfinishedRequests, writeManualTargets);
                ProvisioningRelease? release = ReleaseForProvisioning(previousRequest, unfinishedRequests, blocked, writeManualTargets, scopeTask);
                // the gaps are reported when the provisioning reaches them
                ProvisioningWorkList workList = await wfHandler.BuildProvisioningWorkList(ticket, scopeTask, release, reportGaps: !blocked);
                if (blocked)
                {
                    await MarkWhileBlocked(ticket, workList, unfinishedRequests, scopeTask, release);
                    return true;
                }
                await MarkAutomaticImplTasks(ticket, workList, scopeTask, release);
                await EndWaitsForPerson(unfinishedRequests, "ended by a person pressing a button that writes manual targets; the provisioning continues.");
                return await CreateRequestForNextEntry(ticket, workList, previousRequest, release);
            }
            catch (Exception exception)
            {
                Log.WriteError(kProvisioningLogTitle, $"Provisioning of ticket {ticketId} failed: ", exception);
                return false;
            }
        }

        /// <summary>
        /// Creates the external request writing a single implementation task to the firewall, see
        /// <see cref="WfHandler.BuildProvisioningOfImplTask"/>. The request is marked, so that nothing follows it. Pressed
        /// as a button while the provisioning of the ticket waits for a person, it ends the wait and is marked to let the
        /// provisioning continue afterwards, so that it waits again or goes on; a release by a button the wait carries is
        /// kept for that. The task is marked as written automatically, so that it is shown read-only while its request
        /// runs, see <see cref="WfImplTask.ProvisioningRunning"/>.
        /// </summary>
        /// <param name="ticketId">Ticket of the implementation task.</param>
        /// <param name="implTaskId">Implementation task to write.</param>
        /// <param name="byButton">True if a person pressed the button of the task: it is written on a Manual target as well
        /// and ends a wait of the provisioning for a person.</param>
        /// <returns>true if the request was created or nothing is to be done; false if the provisioning failed or another
        /// request of the ticket is still being processed, which is reported with an alert.</returns>
        public async Task<bool> ProvisionImplTask(long ticketId, long implTaskId, bool byButton = false)
        {
            try
            {
                WfTicket? ticket = await InitAndResolve(ticketId);
                (WfReqTask? reqTask, WfImplTask? implTask) = FindImplTask(ticket, implTaskId);
                if (ticket == null || reqTask == null || implTask == null)
                {
                    Log.WriteWarning(kProvisioningLogTitle, $"Implementation task {implTaskId} not found in ticket {ticketId}.");
                    return false;
                }
                List<ExternalRequest> unfinishedRequests = await GetUnfinishedRequests(ticket.Id);
                if (BlocksNewRequests(unfinishedRequests, byButton))
                {
                    await ReportImplTaskNotWritten(ticket, reqTask, implTask, unfinishedRequests.All(IsWaitForPersonRequest) && !byButton
                        ? "the provisioning of the ticket waits for a person; write it by button or start it again when the wait is over."
                        : "another external request of the ticket is still being processed; start it again when that request is finished.");
                    return false;
                }
                ProvisioningWorkItem? item = await wfHandler.BuildProvisioningOfImplTask(ticket, implTaskId, byButton);
                if (item == null || item.Way != ProvisioningWay.FirewallWrite || item.IsFinished || item.WaitsForPlanning)
                {
                    Log.WriteInfo(kProvisioningLogTitle, $"Implementation task {implTaskId} of ticket {ticket.Id} is not written: it is finished, " +
                        "still being planned, or not written by FWO in its implementation mode.");
                    return true;
                }
                if (IsCoveredByUnfinishedTask(reqTask, implTask, item.Rule))
                {
                    Log.WriteInfo(kProvisioningLogTitle, $"Implementation task {implTask.TaskNumber} of request task {reqTask.TaskNumber} of ticket {ticket.Id} " +
                        $"is not written: its rule is written by implementation task {item.Rule!.WriterTaskNumber}, which is to be written first.");
                    return true;
                }
                bool endsWait = unfinishedRequests.Count > 0;
                ProvisioningRelease? releaseOfTheWait = unfinishedRequests.Select(ReleaseOf).FirstOrDefault(release => release != null);
                await EndWaitsForPerson(unfinishedRequests, $"ended by a person writing implementation task {implTask.Id} by a button; " +
                    "the provisioning continues after it.");
                await wfHandler.MarkImplTaskWrittenByItsAction(ticket, implTask);
                await CreateFirewallWriteRequest(ticket, reqTask, implTask, releaseOfTheWait, true, item.Rule, endsWait);
                Log.WriteInfo(kProvisioningLogTitle, $"Created the external request for implementation task {implTask.TaskNumber} " +
                    $"of request task {reqTask.TaskNumber} of ticket {ticket.Id}.");
                return true;
            }
            catch (Exception exception)
            {
                Log.WriteError(kProvisioningLogTitle, $"Writing implementation task {implTaskId} of ticket {ticketId} failed: ", exception);
                return false;
            }
        }

        /// <summary>Creates the external request of the next unfinished entry of the work list, if any; returns false if that failed.</summary>
        private async Task<bool> CreateRequestForNextEntry(WfTicket ticket, ProvisioningWorkList workList, ExternalRequest? previousRequest,
            ProvisioningRelease? release)
        {
            ProvisioningWorkItem? next = workList.Next;
            if (next == null)
            {
                Log.WriteInfo(kProvisioningLogTitle, $"Nothing left to provision for ticket {ticket.Id}.");
                return true;
            }
            if (IsWaitingEntry(next))
            {
                // the request holds the ticket and lets the sender continue once the wait is over
                await CreateWaitForPersonRequest(ticket, workList, next, release);
                return true;
            }
            if (next.Way == ProvisioningWay.FirewallWrite && next.ImplTask != null)
            {
                // a firewall write follows at once: the previous write is only finished once it is published
                await CreateFirewallWriteRequest(ticket, next.ReqTask, next.ImplTask, release, sharedRule: next.Rule);
            }
            else
            {
                await CreateExternalTicketSystemRequest(ticket, workList, next, previousRequest, release);
            }
            Log.WriteInfo(kProvisioningLogTitle, $"Created the external request for request task {next.ReqTask.TaskNumber}" +
                $"{(next.ImplTask == null ? "" : $", implementation task {next.ImplTask.TaskNumber}")} of ticket {ticket.Id}.");
            return true;
        }

        /// <summary>
        /// Reports an implementation task that a person started to be written but that is not written now, with a
        /// workflow alert, as the person gets no other answer; the task keeps its state and can be started again.
        /// </summary>
        private async Task ReportImplTaskNotWritten(WfTicket ticket, WfReqTask reqTask, WfImplTask implTask, string reason)
        {
            await ReportImplTaskAlert(ticket, reqTask, implTask, $"not written, {reason}");
        }

        /// <summary>
        /// Whether the provisioning stops after a finished firewall write whose implementation task is still not
        /// finished, usually because the external state of the request is mapped to an internal state below the end state of
        /// the implementation phase: the work list would write the same task again. The stop is reported with a workflow
        /// alert naming the mapping; the task keeps its state, so a person can set it and start the provisioning again. As
        /// no request of the ticket runs then, its open tasks are left to a person, see <see cref="WfImplTask.ProvisioningRunning"/>.
        /// Only a request finished as done counts: a discarded request leaves its task unfinished on purpose, and the
        /// provisioning continues with the next entry, which no longer contains that task. A wait for a person writes
        /// nothing: it may be done while its awaited task is still open, e.g. as FWO writes the task after a changed
        /// setting, so it never stops the provisioning.
        /// </summary>
        /// <param name="ticket">Ticket just resolved for the provisioning.</param>
        /// <param name="previousRequest">Request just finished, if the provisioning continues after it.</param>
        /// <returns>true if the provisioning stops.</returns>
        private async Task<bool> StopsAfterUnfinishedWrite(WfTicket ticket, ExternalRequest? previousRequest)
        {
            if (previousRequest?.ImplTaskId == null || previousRequest.ExtRequestState != ExtStates.ExtReqDone.ToString()
                || IsWaitForPersonRequest(previousRequest))
            {
                return false;
            }
            (WfReqTask? reqTask, WfImplTask? implTask) = FindImplTask(ticket, previousRequest.ImplTaskId);
            if (reqTask == null || implTask == null || IsImplTaskFinished(implTask))
            {
                return false;
            }
            string extState = previousRequest.ExtRequestState;
            int? mappedStateId = extStateHandler?.GetInternalStateId(extState);
            int endStateId = wfHandler.StateMatrix(implTask.TaskType).ImplementationLowestEndState;
            string mapping = mappedStateId == null ? "no internal state" : $"internal state {mappedStateId}";
            await ReportImplTaskAlert(ticket, reqTask, implTask, $"external request {previousRequest.Id} finished in state {extState}, " +
                $"but the task is still in state {implTask.StateId}, below the end state {endStateId} of the implementation phase. " +
                $"Check the external state mapping: {extState} is mapped to {mapping}. " +
                "The provisioning of the ticket stops so that the task is not written again; set the state of the task and start the provisioning again.");
            return true;
        }

        /// <summary>Reports a problem with an implementation task with a warning and a workflow alert on its management.</summary>
        private async Task ReportImplTaskAlert(WfTicket ticket, WfReqTask reqTask, WfImplTask implTask, string problem)
        {
            string description = $"Ticket {ticket.Id}, request task {reqTask.Id}, implementation task {implTask.Id}: {problem}";
            Log.WriteWarning(kProvisioningLogTitle, description);
            int? managementId = await wfHandler.ResolveImplTaskManagementId(reqTask, implTask) ?? implTask.ManagementId;
            await AlertHelper.SetAlert(ApiConnection, kProvisioningLogTitle, description, kWorkflowAlertSource, AlertCode.WorkflowAlert,
                new AlertHelper.AdditionalAlertData { MgmtId = managementId, CompareDesc = true });
        }

        /// <summary>
        /// The requests of a ticket without finish date, which are still being processed or wait for a person; same
        /// criterion as the unique index uidx_ext_request_one_active_per_ticket.
        /// </summary>
        private async Task<List<ExternalRequest>> GetUnfinishedRequests(long ticketId)
        {
            return await ApiConnection.SendQueryAsync<List<ExternalRequest>>(ExtRequestQueries.getUnfinishedRequestsOfTicket, new { ticketId });
        }

        /// <summary>
        /// Whether the unfinished requests of a ticket let no new request be created: any request still being processed,
        /// and a request waiting for a person unless a person pressed a button that writes manual tasks (the button of an
        /// implementation task, or one of the ticket or a request task set to do so), who decides instead of the order of
        /// the work list. A waiting request the sender is checking right now (locked) blocks as well.
        /// </summary>
        private static bool BlocksNewRequests(List<ExternalRequest> unfinishedRequests, bool byButton)
        {
            if (unfinishedRequests.Count == 0)
            {
                return false;
            }
            return !byButton || !unfinishedRequests.All(request => IsWaitForPersonRequest(request) && !request.Locked);
        }

        /// <summary>
        /// Ends the waits for a person a button overrides: the requests are discarded with the reason, so that the ticket
        /// is free for the request the button creates.
        /// </summary>
        /// <param name="unfinishedRequests">Unfinished requests of the ticket; only those waiting for a person are ended.</param>
        /// <param name="reason">Why the wait ended, stored with the request.</param>
        private async Task EndWaitsForPerson(List<ExternalRequest> unfinishedRequests, string reason)
        {
            foreach (ExternalRequest request in unfinishedRequests.Where(IsWaitForPersonRequest))
            {
                request.ExtRequestState = ExtStates.ExtReqDiscarded.ToString();
                await ApiConnection.SendQueryAsync<ReturnId>(ExtRequestQueries.updateExtRequestProcess,
                    new { id = request.Id, extRequestState = request.ExtRequestState, processingResponse = $"Wait {reason}" });
                await UpdateRequestState(request);
                Log.WriteInfo(kWaitForPersonLogTitle, $"External request {request.Id} of ticket {request.TicketId}: wait {reason}");
            }
        }

        /// <summary>
        /// Creates the request writing an implementation task to the firewall. It references the implementation task,
        /// which the sender loads itself, so the request carries no ticket system and no content. It has no wait cycles:
        /// unlike a request to an external ticket system, a previous write is only finished once it is published. A single
        /// implementation task that ended a wait for a person is marked to let the provisioning continue after it, see
        /// <see cref="ExternalVarKeys.ResumeProvisioning"/>.
        /// </summary>
        private async Task CreateFirewallWriteRequest(WfTicket ticket, WfReqTask reqTask, WfImplTask implTask, ProvisioningRelease? release,
            bool singleImplTask = false, SharedRule? sharedRule = null, bool resumeProvisioning = false)
        {
            Dictionary<string, List<int>> extQueryVariables = [];
            if (await wfHandler.ResolveImplTaskManagementId(reqTask, implTask) is int managementId)
            {
                extQueryVariables[ExternalVarKeys.ManagementId] = [managementId];
            }
            AddRelease(extQueryVariables, release);
            if (singleImplTask)
            {
                extQueryVariables[ExternalVarKeys.SingleImplTask] = [1];
            }
            if (resumeProvisioning)
            {
                extQueryVariables[ExternalVarKeys.ResumeProvisioning] = [1];
            }
            AddSharedRule(extQueryVariables, implTask, sharedRule);
            var variables = new
            {
                ownerId = reqTask.Owners.FirstOrDefault()?.Owner.Id ?? ticket.Tasks.FirstOrDefault()?.Owners.FirstOrDefault()?.Owner.Id,
                ticketId = ticket.Id,
                taskNumber = reqTask.TaskNumber,
                extTicketSystem = "",
                extTaskType = implTask.TaskType,
                extTaskContent = "",
                extQueryVariables = JsonSerializer.Serialize(extQueryVariables),
                extRequestState = ExtStates.ExtReqInitialized.ToString(),
                waitCycles = 0,
                implTaskId = implTask.Id
            };
            await ApiConnection.SendQueryAsync<ReturnIdWrapper>(ExtRequestQueries.addExtRequest, variables);
        }

        /// <summary>
        /// Hands a request task to Tufin SecureChange as configured for its management in the device specific settings
        /// (connection, ticket templates, response timeout and retries), together with the request tasks it is bundled with.
        /// </summary>
        /// <exception cref="InvalidOperationException">The management has no URL or no credential for Tufin SecureChange.</exception>
        private async Task CreateExternalTicketSystemRequest(WfTicket ticket, ProvisioningWorkList workList, ProvisioningWorkItem start, ExternalRequest? previousRequest,
            ProvisioningRelease? release)
        {
            actSystem = ExternalTicketSystem.FromSecureChangeSettings(await GetRequestSettings(start.ReqTask.ManagementId));
            if (string.IsNullOrWhiteSpace(actSystem.Url) || actSystem.CredentialId == null)
            {
                throw new InvalidOperationException($"The Tufin SecureChange connection of management {start.ReqTask.ManagementId} has no URL or no credential.");
            }
            await ApplySecureChangeTemplates(ticket, start.ReqTask);
            (List<WfReqTask> contentTasks, List<WfReqTask> handledTasks) = await BundleRequestTasks(workList, start);
            await CreateExtRequest(ticket, contentTasks, handledTasks, GetWaitCycles(start.ReqTask.TaskType, previousRequest, actSystem), release);
        }

        /// <summary>
        /// Bundles the open entries directly following the start entry into one request, as long as they are handed to
        /// the same external ticket system with the same connection, have the same task type and the same ticket templates.
        /// Only rule tasks are bundled. A rule change of the same connection on another gateway of the same management
        /// is merged into the task before (if the system bundles gateways); other tasks join as tasks of their own if
        /// bundling is switched on, up to the maximum number of tasks of the system. The first entry that does not fit
        /// ends the bundle, also an unfinished task implemented by a person, which nothing may overtake; finished entries
        /// do not interrupt it.
        /// </summary>
        /// <returns>The tasks forming the content of the request and all request tasks it handles.</returns>
        private async Task<(List<WfReqTask> ContentTasks, List<WfReqTask> HandledTasks)> BundleRequestTasks(ProvisioningWorkList workList, ProvisioningWorkItem start)
        {
            List<WfReqTask> contentTasks = [];
            List<WfReqTask> handledTasks = [start.ReqTask];
            WfReqTask currentTask = start.ReqTask;
            if (IsBundledTaskType(start.ReqTask.TaskType))
            {
                foreach (ProvisioningWorkItem further in OpenEntriesAfter(workList, start))
                {
                    if (!await CanBundle(further, start))
                    {
                        break;
                    }
                    if (actSystem.BundleGateways() && actSystem.TaskTypesToBundleGateways().Contains(start.ReqTask.TaskType)
                        && IsSameRuleOnDiffGw(currentTask, further.ReqTask))
                    {
                        currentTask.Elements.AddRange(further.ReqTask.GetRuleElements().ConvertAll(element => element.ToReqElement()));
                        handledTasks.Add(further.ReqTask);
                        continue;
                    }
                    // the current task and the further one must fit into the request
                    if (!UserConfig.ModRolloutBundleTasks || contentTasks.Count + 2 > actSystem.MaxBundledTasks())
                    {
                        break;
                    }
                    contentTasks.Add(currentTask);
                    currentTask = new(further.ReqTask);
                    handledTasks.Add(further.ReqTask);
                }
            }
            contentTasks.Add(currentTask);
            return (contentTasks, handledTasks);
        }

        /// <summary>
        /// Device specific settings in effect for a management, e.g. the response timeout and retries of its external
        /// requests.
        /// </summary>
        /// <param name="managementId">Management of the request task or implementation task.</param>
        public async Task<GlobalDeviceSpecificSettings> GetRequestSettings(int? managementId)
        {
            return await wfHandler.GetManagementSettings(managementId);
        }

        /// <summary>
        /// Remembers a release by a button with the request, so the provisioning keeps it when it continues afterwards.
        /// </summary>
        private static void AddRelease(Dictionary<string, List<int>> extQueryVariables, ProvisioningRelease? release)
        {
            if (release != null)
            {
                extQueryVariables[ExternalVarKeys.ButtonRelease] = [release.ScopeTaskNumber ?? 0];
            }
        }

        /// <summary>
        /// Marks the tasks of the work list while another request of the ticket runs, so that nobody implements a task FWO
        /// writes later. Nothing follows a single implementation task written by its button, so while only such a request
        /// runs, nothing is marked: no request would ever write the marked tasks. The marks an earlier run left behind do
        /// not count meanwhile either, see <see cref="WfImplTask.ProvisioningRunning"/>.
        /// </summary>
        private async Task MarkWhileBlocked(WfTicket ticket, ProvisioningWorkList workList, List<ExternalRequest> unfinishedRequests,
            WfReqTask? scopeTask, ProvisioningRelease? release)
        {
            bool continuesLater = unfinishedRequests.Exists(CarriesProvisioningOn);
            Log.WriteInfo(kProvisioningLogTitle, $"Ticket {ticket.Id} still has an external request being processed or waiting for a person; " +
                (continuesLater ? "the next one follows when it is finished." : "nothing follows it, start the provisioning again when it is finished."));
            if (continuesLater)
            {
                await MarkAutomaticImplTasks(ticket, workList, scopeTask, release);
            }
        }

        /// <summary>
        /// Marks the open tasks the provisioning writes itself, see <see cref="WfHandler.MarkAutomaticImplTasks"/>, in the
        /// whole ticket: after a request is finished, the provisioning goes on in the ticket scope, so it writes the tasks
        /// outside a request task scope as well. Marks an earlier run left on them count again as soon as a request carries
        /// the provisioning on, so they are set right here. If the work list of the ticket cannot be built, the tasks of
        /// the scope are marked, as the provisioning goes on with them.
        /// </summary>
        /// <param name="ticket">Ticket to provision.</param>
        /// <param name="workList">Work list of the scope just built.</param>
        /// <param name="scopeTask">Request task in the request task scope; null in the ticket scope, where the work list covers the ticket.</param>
        /// <param name="release">Release by a button the provisioning works with.</param>
        private async Task MarkAutomaticImplTasks(WfTicket ticket, ProvisioningWorkList workList, WfReqTask? scopeTask, ProvisioningRelease? release)
        {
            ProvisioningWorkList ticketWorkList = workList;
            if (scopeTask != null)
            {
                try
                {
                    ticketWorkList = await wfHandler.BuildProvisioningWorkList(ticket, null, release, reportGaps: false);
                }
                catch (Exception exception)
                {
                    Log.WriteWarning(kProvisioningLogTitle, $"The provisioning of ticket {ticket.Id} beyond request task {scopeTask.Id} could not be " +
                        $"determined; only the tasks of the request task are marked: {exception.Message}");
                }
            }
            await wfHandler.MarkAutomaticImplTasks(ticket, ticketWorkList);
        }

        /// <summary>Finds the request task in the request task scope; false, with a warning, if the ticket does not hold it.</summary>
        /// <param name="ticket">Ticket to provision.</param>
        /// <param name="scopeReqTaskId">Request task in the request task scope; null in the ticket scope, then found as null.</param>
        /// <param name="scopeTask">The request task; null in the ticket scope.</param>
        private static bool TryFindScopeTask(WfTicket ticket, long? scopeReqTaskId, out WfReqTask? scopeTask)
        {
            scopeTask = scopeReqTaskId == null ? null : ticket.Tasks.Find(task => task.Id == scopeReqTaskId);
            if (scopeReqTaskId != null && scopeTask == null)
            {
                Log.WriteWarning(kProvisioningLogTitle, $"Request task {scopeReqTaskId} not found in ticket {ticket.Id}.");
                return false;
            }
            return true;
        }

        /// <summary>The release the provisioning works with. A blocked button releases nothing, as no request takes its
        /// release over; the release a button gave the running request holds for the tasks after it.</summary>
        private static ProvisioningRelease? ReleaseForProvisioning(ExternalRequest? previousRequest, List<ExternalRequest> unfinishedRequests,
            bool blocked, bool writeManualTargets, WfReqTask? scopeTask)
        {
            if (blocked)
            {
                return ReleaseOf(previousRequest) ?? unfinishedRequests.Select(ReleaseOf).FirstOrDefault(runningRelease => runningRelease != null);
            }
            if (writeManualTargets)
            {
                return new(scopeTask?.TaskNumber);
            }
            return ReleaseOf(previousRequest);
        }

        /// <summary>The release by a button a finished request or a wait carries; null if it carries none.</summary>
        private static ProvisioningRelease? ReleaseOf(ExternalRequest? request)
        {
            List<int>? scope = ExtQueryVariable(request, ExternalVarKeys.ButtonRelease);
            if (scope == null || scope.Count == 0)
            {
                return null;
            }
            return new ProvisioningRelease(scope[0] > 0 ? scope[0] : null);
        }

        /// <summary>Whether a task is covered by the shared rule of another task that is not finished yet.</summary>
        private bool IsCoveredByUnfinishedTask(WfReqTask reqTask, WfImplTask implTask, SharedRule? sharedRule)
        {
            if (sharedRule == null || implTask.TaskNumber == sharedRule.WriterTaskNumber)
            {
                return false;
            }
            WfImplTask? writer = reqTask.ImplementationTasks.FirstOrDefault(task => task.TaskNumber == sharedRule.WriterTaskNumber);
            return writer != null && !IsImplTaskFinished(writer);
        }

        /// <summary>
        /// Remembers a new rule shared by several implementation tasks with the request: the writing task carries the
        /// gateways to install the rule on and the tasks it covers, a covered task the number of the writing task.
        /// </summary>
        internal static void AddSharedRule(Dictionary<string, List<int>> extQueryVariables, WfImplTask implTask, SharedRule? sharedRule)
        {
            if (sharedRule == null)
            {
                return;
            }
            if (implTask.TaskNumber == sharedRule.WriterTaskNumber)
            {
                extQueryVariables[ExternalVarKeys.InstallOnGateways] = [.. sharedRule.InstallOnGatewayIds];
                if (sharedRule.RestrictToGateways)
                {
                    extQueryVariables[ExternalVarKeys.RestrictToGateways] = [1];
                }
                if (sharedRule.CoveredTaskNumbers.Count > 0)
                {
                    extQueryVariables[ExternalVarKeys.CoveredTasks] = [.. sharedRule.CoveredTaskNumbers];
                }
            }
            else
            {
                extQueryVariables[ExternalVarKeys.CoveredBy] = [sharedRule.WriterTaskNumber];
            }
        }

        /// <summary>Whether a request wrote a single implementation task started by its own action, which nothing follows.</summary>
        private static bool IsSingleImplTaskRequest(ExternalRequest? request)
        {
            return ExtQueryVariable(request, ExternalVarKeys.SingleImplTask) != null;
        }

        /// <summary>Whether the provisioning continues after a single implementation task, as it ended a wait for a person.</summary>
        private static bool ResumesProvisioning(ExternalRequest? request)
        {
            return ExtQueryVariable(request, ExternalVarKeys.ResumeProvisioning) != null;
        }

        /// <summary>
        /// Whether the provisioning of the ticket continues after an unfinished request, see <see cref="StartProvisioning"/>;
        /// the database function impltask_provisioning_running decides the same for the marks, and lets the mark of a
        /// single implementation task count while its own request runs as well.
        /// </summary>
        private static bool CarriesProvisioningOn(ExternalRequest request)
        {
            return !IsSingleImplTaskRequest(request) || ResumesProvisioning(request);
        }

        /// <summary>Reads one variable of the query variables of a request, see <see cref="ExternalVarKeys"/>.</summary>
        /// <param name="request">The external request; null gives no value.</param>
        /// <param name="key">The variable to read.</param>
        /// <returns>The values of the variable; null if the request has no such variable or its variables cannot be read.</returns>
        internal static List<int>? ExtQueryVariable(ExternalRequest? request, string key)
        {
            if (string.IsNullOrWhiteSpace(request?.ExtQueryVariables))
            {
                return null;
            }
            Dictionary<string, List<int>>? extQueryVariables = JsonSerializer.Deserialize<Dictionary<string, List<int>>>(request.ExtQueryVariables);
            return extQueryVariables != null && extQueryVariables.TryGetValue(key, out List<int>? values) ? values : null;
        }

        /// <summary>The unfinished entries of the work list after the given one.</summary>
        private static IEnumerable<ProvisioningWorkItem> OpenEntriesAfter(ProvisioningWorkList workList, ProvisioningWorkItem start)
        {
            return workList.Items.SkipWhile(item => item != start).Skip(1).Where(item => !item.IsFinished);
        }

        /// <summary>
        /// Whether a further entry joins the request of the start entry: one request goes to one SecureChange server with
        /// one login and one set of ticket templates.
        /// </summary>
        private async Task<bool> CanBundle(ProvisioningWorkItem further, ProvisioningWorkItem start)
        {
            if (further.Way != ProvisioningWay.ExternalTicketSystem || further.ExternalTicketSystem != start.ExternalTicketSystem
                || further.ReqTask.TaskType != start.ReqTask.TaskType
                || !scTemplates.HaveSameTemplates(further.ReqTask.ManagementId, start.ReqTask.ManagementId))
            {
                return false;
            }
            GlobalDeviceSpecificSettings furtherSettings = await GetRequestSettings(further.ReqTask.ManagementId);
            return furtherSettings.ScUrl == actSystem.Url && furtherSettings.ScCredential == actSystem.CredentialId;
        }

        /// <summary>Whether request tasks of this type may be bundled into one request to an external ticket system.</summary>
        private static bool IsBundledTaskType(string taskType)
        {
            return taskType == WfTaskType.access.ToString() || WfTaskBase.IsRuleChangeOrDelete(taskType);
        }
    }
}
