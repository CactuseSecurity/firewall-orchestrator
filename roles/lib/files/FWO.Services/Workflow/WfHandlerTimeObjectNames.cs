using FWO.Data.Middleware;
using FWO.Data.Workflow;
using RestSharp;

namespace FWO.Services.Workflow
{
    public partial class WfHandler
    {
        /// <summary>
        /// Checks the name of the new time object of an object task, or generates one if it has none, through the
        /// middleware, and writes a usable name into the time element. A start in the past becomes "at once", see
        /// <see cref="TimeObjectPeriodHelper.EffectiveStart"/>. Names of the other time objects of the ticket count as taken,
        /// the stored ones of the ticket itself do not.
        /// </summary>
        /// <param name="task">The object task.</param>
        /// <param name="origin">Who introduces the time object; decides prefix and origin suffix.</param>
        /// <returns>The result; null if the task creates no new time object, whose name is then kept.</returns>
        /// <exception cref="InvalidOperationException">The middleware is not available or fails.</exception>
        public async Task<TimeObjectNameResult?> CheckOrGenerateTimeObjectName(WfReqTask task, TimeObjectOrigin origin)
        {
            WfReqElement? timeElement = NewTimeObjectElement(task);
            if (timeElement == null)
            {
                return null;
            }
            DateTime? start = TimeObjectPeriodHelper.EffectiveStart(timeElement.StartTime, timeElement.EndTime, DateTime.UtcNow);
            TimeObjectNameResult result = await CheckOrGenerateTimeObjectName(timeElement.Name, start, timeElement.EndTime, origin, task);
            if (result.IsUsable)
            {
                timeElement.Name = result.Name;
                timeElement.StartTime = start;
            }
            return result;
        }

        /// <summary>
        /// Checks a time object name, or generates one if the name is empty, through the middleware. A period that starts
        /// after it ends is refused without asking the middleware. A call takes only
        /// <see cref="TimeObjectNameParameters.kMaxReservedNames"/> names of the ticket, so the answer is checked against all
        /// of them here, and a generated name that the ticket already has is asked for again. The result names the time object
        /// that has an entered name only if it belongs to the ticket.
        /// </summary>
        /// <param name="name">The name entered, without origin suffix.</param>
        /// <param name="start">Start of the validity, null for "immediately".</param>
        /// <param name="end">End of the validity, null for "never ends".</param>
        /// <param name="origin">Who introduces or renames the time object.</param>
        /// <param name="ownTask">The request task the time object belongs to; its time object does not count as taken.</param>
        /// <exception cref="InvalidOperationException">The middleware is not available or fails.</exception>
        public async Task<TimeObjectNameResult> CheckOrGenerateTimeObjectName(string? name, DateTime? start, DateTime? end,
            TimeObjectOrigin origin, WfReqTask? ownTask)
        {
            if (start > end)
            {
                return new TimeObjectNameResult { Name = name?.Trim() ?? "", Status = TimeObjectNameStatus.InvalidPeriod };
            }
            List<TimeObjectNameEntry> namesOfTicket = OtherTimeObjectNamesOfTicket(ownTask);
            TimeObjectNameRegistry ticketRegistry = new(false, [], [], namesOfTicket);
            List<TimeObjectNameEntry> conflicts = [];
            while (conflicts.Count < TimeObjectNameParameters.kMaxReservedNames)
            {
                TimeObjectNameResult result = await AskForTimeObjectName(new TimeObjectNameParameters
                {
                    Name = name,
                    StartTime = start,
                    EndTime = end,
                    Origin = origin,
                    TicketId = ActTicket.Id > 0 ? ActTicket.Id : null,
                    ReservedNames = [.. conflicts.Union(namesOfTicket).Take(TimeObjectNameParameters.kMaxReservedNames)]
                });
                TimeObjectNameResult ticketResult = ticketRegistry.Check(result.Name, start, end);
                bool refusedForAnotherReason = !result.IsUsable && result.Status != TimeObjectNameStatus.TakenWithOtherPeriod;
                if (refusedForAnotherReason || ticketResult.Conflict == null)
                {
                    return result;
                }
                if (!result.Generated)
                {
                    return ticketResult;
                }
                if (conflicts.Contains(ticketResult.Conflict))
                {
                    break;
                }
                conflicts.Add(ticketResult.Conflict);
            }
            return new TimeObjectNameResult { Status = TimeObjectNameStatus.NoFreeName };
        }

        private async Task<TimeObjectNameResult> AskForTimeObjectName(TimeObjectNameParameters parameters)
        {
            if (MiddlewareClient == null)
            {
                throw new InvalidOperationException("The middleware is needed to check time object names.");
            }
            RestResponse<TimeObjectNameResult> response = await MiddlewareClient.CheckOrGenerateTimeObjectName(parameters);
            if (!response.IsSuccessful || response.Data == null)
            {
                throw new InvalidOperationException($"Middleware answered {(int)response.StatusCode} {response.StatusDescription}. " +
                    (response.ErrorMessage ?? response.Content ?? ""));
            }
            return response.Data;
        }

        /// <summary>
        /// The time element of an object task that creates a new time object; null for other tasks and for a time object
        /// selected from the Flow catalog or from the firewall.
        /// </summary>
        /// <param name="task">The request task.</param>
        public static WfReqElement? NewTimeObjectElement(WfReqTask task)
        {
            if (task.TaskType != WfTaskType.object_create.ToString())
            {
                return null;
            }
            return task.Elements.FirstOrDefault(element => element.Field == ElemFieldType.time.ToString()
                && element.RequestAction == RequestAction.create.ToString()
                && element.TimeObjId is null or <= 0
                && element.FlowTimeObjectId == null);
        }

        /// <summary>
        /// The time objects the other object tasks of the ticket create or change, with their periods and with the names
        /// given to them in the planning. Each one is listed once, although it has an implementation task per management.
        /// </summary>
        private List<TimeObjectNameEntry> OtherTimeObjectNamesOfTicket(WfReqTask? ownTask)
        {
            return [.. ActTicket.Tasks
                .Where(task => ownTask == null || !IsSameTask(task, ownTask))
                .Where(task => WfObjectTaskHelper.IsObjectTask(task.TaskType))
                .SelectMany(task => task.Elements.Concat<WfElementBase>(task.ImplementationTasks.SelectMany(implTask => implTask.ImplElements)))
                .Where(element => element.Field == ElemFieldType.time.ToString() && !string.IsNullOrWhiteSpace(element.Name))
                .Select(element => new TimeObjectNameEntry { Name = element.Name!, StartTime = element.StartTime, EndTime = element.EndTime })
                .DistinctBy(entry => (entry.Name, entry.StartTime, entry.EndTime))];
        }

        private static bool IsSameTask(WfReqTask task, WfReqTask ownTask) =>
            ReferenceEquals(task, ownTask)
            || (ownTask.Id > 0 && task.Id == ownTask.Id)
            || (ownTask.TaskNumber > 0 && task.TaskNumber == ownTask.TaskNumber);
    }
}
