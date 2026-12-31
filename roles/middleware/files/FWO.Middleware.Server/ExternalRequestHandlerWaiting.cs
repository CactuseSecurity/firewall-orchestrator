using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.Modelling;
using FWO.Data.Workflow;
using FWO.Logging;
using FWO.Services.Workflow;
using System.Text.Json;

namespace FWO.Middleware.Server
{
    /// <summary>
    /// Result of checking a request the provisioning of a ticket waits with, see
    /// <see cref="ExternalRequestHandler.CheckWaitForPersonRequest"/>.
    /// </summary>
    /// <param name="State">ExtReqInProgress while the ticket still waits; ExtReqDone when the wait is over, ExtReqRejected
    /// when the awaited task was rejected, ExtReqDiscarded when the awaited task or its ticket no longer exists.</param>
    /// <param name="Message">Description of the result for the request.</param>
    public sealed record WaitForPersonCheck(ExtStates State, string Message);

    /// <summary>
    /// Requests the provisioning of a ticket waits with, see <see cref="ExternalVarKeys.WaitForPerson"/>: an entry of
    /// the work list a person implements, or a request task still being planned, holds back the entries behind it. The
    /// request sends nothing; in every cycle the work list is built anew, and the provisioning continues as soon as it no
    /// longer waits for that entry.
    /// </summary>
    public partial class ExternalRequestHandler
    {
        private const string kWaitForPersonLogTitle = "Wait For Person";
        private const string kWaitForPersonRequester = "Provisioning";

        /// <summary>Whether a request is one the provisioning waits with for a person, marked in its query variables.</summary>
        internal static bool IsWaitForPersonRequest(ExternalRequest? request) =>
            ExtQueryVariable(request, ExternalVarKeys.WaitForPerson) != null;

        /// <summary>Whether the provisioning waits at an entry: a person implements it, or its request task is still being planned.</summary>
        private static bool IsWaitingEntry(ProvisioningWorkItem item) =>
            item.Way == ProvisioningWay.WaitForPerson || item.WaitsForPlanning;

        /// <summary>
        /// Creates the request the provisioning of the ticket waits with at the given entry. It references the awaited
        /// implementation task, without one the request task by its number, and carries the task type of the awaited task
        /// like any other request; the wait is marked in its query variables. A release by a button is kept for the
        /// provisioning after the wait.
        /// </summary>
        private async Task CreateWaitForPersonRequest(WfTicket ticket, ProvisioningWorkList workList, ProvisioningWorkItem entry, ProvisioningRelease? release)
        {
            Dictionary<string, List<int>> extQueryVariables = new() { [ExternalVarKeys.WaitForPerson] = [1] };
            int? managementId = entry.ImplTask == null ? entry.ReqTask.ManagementId : await wfHandler.ResolveImplTaskManagementId(entry.ReqTask, entry.ImplTask);
            if (managementId is int id && id > 0)
            {
                extQueryVariables[ExternalVarKeys.ManagementId] = [id];
            }
            AddRelease(extQueryVariables, release);
            string description = DescribeWait(workList, entry);
            var variables = new
            {
                ownerId = entry.ReqTask.Owners.FirstOrDefault()?.Owner.Id ?? ticket.Tasks.FirstOrDefault()?.Owners.FirstOrDefault()?.Owner.Id,
                ticketId = ticket.Id,
                taskNumber = entry.ReqTask.TaskNumber,
                extTicketSystem = "",
                extTaskType = entry.ImplTask?.TaskType ?? entry.ReqTask.TaskType,
                extTaskContent = description,
                extQueryVariables = JsonSerializer.Serialize(extQueryVariables),
                extRequestState = ExtStates.ExtReqInitialized.ToString(),
                waitCycles = 0,
                implTaskId = entry.ImplTask?.Id
            };
            await ApiConnection.SendQueryAsync<ReturnIdWrapper>(ExtRequestQueries.addExtRequest, variables);
            Log.WriteInfo(kWaitForPersonLogTitle, $"Ticket {ticket.Id}: {description}");
        }

        /// <summary>
        /// Checks whether the provisioning of the ticket of a request still waits for the task it references: the work
        /// list is built anew (without reporting its gaps again), and the wait goes on as long as that task is the next
        /// entry and still waited for. Otherwise the wait is over: the awaited task was finished or its settings changed;
        /// or it was rejected, which rejects the tasks behind it.
        /// </summary>
        /// <param name="request">Request the provisioning waits with.</param>
        /// <returns>The state the request takes and its description.</returns>
        /// <exception cref="InvalidOperationException">The device specific settings could not be resolved.</exception>
        public async Task<WaitForPersonCheck> CheckWaitForPersonRequest(ExternalRequest request)
        {
            WfTicket? ticket = await InitAndResolve(request.TicketId);
            if (ticket == null)
            {
                return new(ExtStates.ExtReqDiscarded, $"Ticket {request.TicketId} no longer exists.");
            }
            WfTaskBase? awaited = AwaitedTask(ticket, request);
            if (awaited == null)
            {
                return new(ExtStates.ExtReqDiscarded, $"The awaited {AwaitedTaskText(request)} no longer exists; the provisioning continues.");
            }
            ProvisioningWorkList workList = await wfHandler.BuildProvisioningWorkList(ticket, null, ReleaseOf(request), false);
            // checked in every cycle, so a changed implementation mode shows while the provisioning waits
            await wfHandler.MarkAutomaticImplTasks(ticket, workList);
            ProvisioningWorkItem? next = workList.Next;
            if (next != null && IsWaitingEntry(next) && next.ReqTask.TaskNumber == request.TaskNumber && next.ImplTask?.Id == request.ImplTaskId)
            {
                return new(ExtStates.ExtReqInProgress, DescribeWait(workList, next));
            }
            if (extStateHandler?.GetInternalStateId(ExtStates.ExtReqRejected) is int rejectedStateId && awaited.StateId == rejectedStateId)
            {
                return new(ExtStates.ExtReqRejected, $"The awaited {AwaitedTaskText(request)} was rejected; the following tasks are rejected as well.");
            }
            bool finished = awaited.StateId >= wfHandler.StateMatrix(awaited.TaskType).ImplementationLowestEndState;
            return new(ExtStates.ExtReqDone, finished
                ? $"The awaited {AwaitedTaskText(request)} is finished; the provisioning continues."
                : $"The {AwaitedTaskText(request)} is no longer waited for (e.g. its settings changed); the provisioning continues.");
        }

        /// <summary>
        /// Takes over the end of a wait: the request is acknowledged and the provisioning continues with the next entry
        /// of the work list. A rejected wait rejects the awaited task if it is still open, the other open implementation
        /// tasks of its request task and the following request tasks, as the provisioning of the ticket ends there.
        /// </summary>
        private async Task HandleWaitForPersonStateChange(WfTicket ticket, ExternalRequest request)
        {
            bool rejected = request.ExtRequestState == ExtStates.ExtReqRejected.ToString();
            if (!rejected && request.ExtRequestState != ExtStates.ExtReqDone.ToString())
            {
                return;
            }
            await Acknowledge(request);
            if (!rejected)
            {
                await StartProvisioning(ticket.Id, null, request);
                return;
            }
            await RejectAwaitedTask(ticket, request);
            await RejectFollowingTasks(ticket, request.TaskNumber, kWaitForPersonRequester);
            Log.WriteInfo(kWaitForPersonLogTitle, $"External request {request.Id} rejected: the following tasks of ticket {ticket.Id} are rejected.");
        }

        /// <summary>
        /// Rejects the awaited task of a rejected wait unless it is finished already, e.g. rejected by the person, and
        /// the other open implementation tasks of its request task.
        /// </summary>
        private async Task RejectAwaitedTask(WfTicket ticket, ExternalRequest request)
        {
            const string kReason = "the provisioning waiting for it was rejected";
            if (request.ImplTaskId == null)
            {
                WfReqTask? awaitedReqTask = ticket.Tasks.FirstOrDefault(task => task.TaskNumber == request.TaskNumber);
                if (awaitedReqTask != null && awaitedReqTask.StateId < wfHandler.StateMatrix(awaitedReqTask.TaskType).ImplementationLowestEndState
                    && await UpdateTaskState(ticket, awaitedReqTask, ExtStates.ExtReqRejected.ToString()))
                {
                    await LogRequestTasks([awaitedReqTask], kWaitForPersonRequester, ModellingTypes.ChangeType.Reject, kReason);
                }
                return;
            }
            (WfReqTask? reqTask, WfImplTask? implTask) = FindImplTask(ticket, request.ImplTaskId);
            if (reqTask == null || implTask == null)
            {
                return;
            }
            await CompleteImplTask(ticket, reqTask, implTask, ExtStates.ExtReqRejected.ToString(), kReason, kWaitForPersonRequester);
            await RejectOpenImplTasksOfRequestTask(ticket, reqTask, implTask, request);
        }

        /// <summary>The task a request waits for: its implementation task, without one the request task with its number; null if it no longer exists.</summary>
        private static WfTaskBase? AwaitedTask(WfTicket ticket, ExternalRequest request)
        {
            if (request.ImplTaskId == null)
            {
                return ticket.Tasks.FirstOrDefault(task => task.TaskNumber == request.TaskNumber);
            }
            return FindImplTask(ticket, request.ImplTaskId).ImplTask;
        }

        private static string AwaitedTaskText(ExternalRequest request) => request.ImplTaskId == null
            ? $"request task {request.TaskNumber}"
            : $"implementation task with id {request.ImplTaskId} of request task {request.TaskNumber}";

        /// <summary>
        /// Describes what the provisioning waits for at an entry: the task, and why a person implements it, e.g. the
        /// reason of a gap.
        /// </summary>
        private static string DescribeWait(ProvisioningWorkList workList, ProvisioningWorkItem entry)
        {
            string task = $"request task {entry.ReqTask.TaskNumber}" + (entry.ImplTask == null ? "" : $", implementation task {entry.ImplTask.TaskNumber}");
            if (entry.WaitsForPlanning)
            {
                return $"Waits for {task}, which is still being planned.";
            }
            ProvisioningGap? gap = workList.Gaps.FirstOrDefault(candidate => candidate.ReqTask.Id == entry.ReqTask.Id && candidate.ImplTask?.Id == entry.ImplTask?.Id);
            string reason = gap == null ? "." : $": {gap.Reason}";
            return $"Waits for {task}, which is implemented by a person{reason} The provisioning continues once it is done; if it is rejected, the following tasks are rejected as well.";
        }
    }
}
