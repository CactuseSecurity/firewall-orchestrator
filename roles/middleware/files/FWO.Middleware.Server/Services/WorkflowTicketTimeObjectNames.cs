using FWO.Basics;
using FWO.Data.Middleware;
using FWO.Data.Modelling;
using FWO.Data.Workflow;
using FWO.Middleware.Server.Requests;
using FWO.Middleware.Server.Responses;
using FWO.Services.Workflow;

namespace FWO.Middleware.Server.Services;

/// <summary>
/// The names of the new time objects of a createTicket request, checked or generated before the ticket is built: a
/// given name must fit Check Point and must not be taken by a time object with another period, a missing name is
/// generated. Later time objects of the request see the names of the earlier ones as taken.
/// </summary>
internal sealed class WorkflowTicketTimeObjectNames
{
    private const string kNeverText = "never";
    private const string kImmediatelyText = "immediately";

    private readonly Dictionary<long, TimeObjectNameResult> resultsByEntityId;

    private WorkflowTicketTimeObjectNames(Dictionary<long, TimeObjectNameResult> resultsByEntityId)
    {
        this.resultsByEntityId = resultsByEntityId;
    }

    /// <summary>Checks or generates the names of all new time objects of the request.</summary>
    /// <param name="request">The createTicket request.</param>
    /// <param name="nameService">The name service with the current naming settings.</param>
    /// <param name="zone">Installation zone, in which times without offset are read.</param>
    public static async Task<WorkflowTicketTimeObjectNames> ResolveAsync(CreateTicketRequest request, TimeObjectNameService nameService,
        TimeZoneInfo zone)
    {
        Dictionary<long, TimeObjectNameResult> results = [];
        List<TimeObjectNameEntry> reserved = [];
        foreach (CreateTicketRequest.CreateTimeObjectRequest timeObject in request.TimeObjects.Take(CreateTicketRequest.kMaxCollectionCount))
        {
            WorkflowTicketEntity? entity = TryReadNewTimeObject(timeObject, zone);
            if (entity == null || results.ContainsKey(timeObject.Id))
            {
                // the ticket builder reports invalid and duplicate time objects
                continue;
            }
            TimeObjectNameResult result = await nameService.CheckOrGenerate(new TimeObjectNameParameters
            {
                Name = timeObject.Name,
                StartTime = entity.TimeStart,
                EndTime = entity.TimeEnd,
                Origin = TimeObjectOrigin.Requester,
                ReservedNames = [.. reserved]
            });
            results[timeObject.Id] = result;
            if (result.IsUsable)
            {
                reserved.Add(new TimeObjectNameEntry { Name = result.Name, StartTime = entity.TimeStart, EndTime = entity.TimeEnd });
            }
        }
        return new WorkflowTicketTimeObjectNames(results);
    }

    /// <summary>
    /// The name of a new time object, or an error at the given request path if it may not be used.
    /// </summary>
    /// <param name="entityId">The negative id of the time object in the request.</param>
    /// <param name="path">Request path of the name, for the error.</param>
    /// <param name="validationErrors">Receives the error.</param>
    /// <param name="name">The name, including the origin suffix; null if the time object was not resolved.</param>
    /// <returns>False if the name may not be used.</returns>
    public bool TryGetName(long entityId, string path, List<RequestValidationError> validationErrors, out string? name)
    {
        name = null;
        if (!resultsByEntityId.TryGetValue(entityId, out TimeObjectNameResult? result))
        {
            return true;
        }
        if (!result.IsUsable)
        {
            validationErrors.Add(new RequestValidationError { Path = path, Message = ErrorMessage(path, result) });
            return false;
        }
        name = result.Name;
        return true;
    }

    /// <summary>The message for a name that may not be used.</summary>
    /// <param name="path">Request path of the name.</param>
    /// <param name="result">The result of the check.</param>
    public static string ErrorMessage(string path, TimeObjectNameResult result)
    {
        return result.Status switch
        {
            TimeObjectNameStatus.TooLong => $"'{path}' gives the time object name '{result.Name}' with {result.Name.Length} characters, " +
                $"but Check Point accepts at most {ModellingTimeObjectNaming.kMaxNameLength}, including the origin suffix.",
            TimeObjectNameStatus.InvalidPeriod => $"'{path}': the time object starts after it ends.",
            TimeObjectNameStatus.TakenWithOtherPeriod => $"'{path}': the time object name '{result.Name}' is already used by a time object " +
                $"valid from {Bound(result.Conflict?.StartTime, kImmediatelyText)} until {Bound(result.Conflict?.EndTime, kNeverText)}.",
            _ => $"'{path}': no time object name of at most {ModellingTimeObjectNaming.kMaxNameLength} characters is free for this period; give a name."
        };
    }

    private static WorkflowTicketEntity? TryReadNewTimeObject(CreateTicketRequest.CreateTimeObjectRequest timeObject, TimeZoneInfo zone)
    {
        if (timeObject.Id >= 0)
        {
            return null;
        }
        try
        {
            return WorkflowTicketEntity.FromTimeObject(timeObject.Id, timeObject, zone);
        }
        catch (ArgumentException)
        {
            // the ticket builder reads the time object again and reports the error at its request path
            return null;
        }
    }

    private static string Bound(DateTime? instant, string openText) => instant is DateTime value ? FwoTime.Iso(value) : openText;
}
