using FWO.Basics;
using FWO.Data.Middleware;
using FWO.Data.Modelling;
using FWO.Data.Workflow;
using FWO.Middleware.Server.Requests;
using FWO.Middleware.Server.Responses;
using FWO.Services.Workflow;

namespace FWO.Middleware.Server.Services;

/// <summary>
/// The new time objects of a createTicket request as they are stored, resolved before the ticket is built: a given name
/// must fit Check Point and must not be taken by a time object with another period, a missing name is generated, and a
/// start in the past becomes "at once". Later time objects of the request see the names of the earlier ones as taken.
/// </summary>
internal sealed class WorkflowTicketTimeObjectNames
{
    private const string kNeverText = "never";
    private const string kImmediatelyText = "immediately";

    private readonly Dictionary<long, ResolvedTimeObject> resolvedByEntityId;

    private sealed record ResolvedTimeObject(WorkflowTicketEntity Entity, TimeObjectNameResult Result);

    private WorkflowTicketTimeObjectNames(Dictionary<long, ResolvedTimeObject> resolvedByEntityId)
    {
        this.resolvedByEntityId = resolvedByEntityId;
    }

    /// <summary>Checks or generates the names of all new time objects of the request.</summary>
    /// <param name="request">The createTicket request.</param>
    /// <param name="nameService">The name service with the current naming settings.</param>
    /// <param name="zone">Installation zone, in which times without offset are read.</param>
    /// <param name="now">The current instant, which decides whether a start is in the past.</param>
    public static async Task<WorkflowTicketTimeObjectNames> ResolveAsync(CreateTicketRequest request, TimeObjectNameService nameService,
        TimeZoneInfo zone, DateTime now)
    {
        // the ticket builder reports invalid and duplicate time objects
        List<WorkflowTicketEntity> entities = [.. request.TimeObjects
            .Select(timeObject => TryReadNewTimeObject(timeObject, zone, now))
            .OfType<WorkflowTicketEntity>()
            .DistinctBy(entity => entity.Id)];
        await nameService.Preload([.. entities.Select(entity => NameParameters(entity, []))]);

        Dictionary<long, ResolvedTimeObject> resolved = [];
        List<TimeObjectNameEntry> reserved = [];
        foreach (WorkflowTicketEntity entity in entities)
        {
            TimeObjectNameResult result = await nameService.CheckOrGenerate(NameParameters(entity, reserved));
            resolved[entity.Id] = new ResolvedTimeObject(entity with { DisplayName = result.Name }, result);
            if (result.IsUsable)
            {
                reserved.Add(new TimeObjectNameEntry { Name = result.Name, StartTime = entity.TimeStart, EndTime = entity.TimeEnd });
            }
        }
        return new WorkflowTicketTimeObjectNames(resolved);
    }

    private static TimeObjectNameParameters NameParameters(WorkflowTicketEntity entity, List<TimeObjectNameEntry> reservedNames) => new()
    {
        Name = entity.DisplayName,
        StartTime = entity.TimeStart,
        EndTime = entity.TimeEnd,
        Origin = TimeObjectOrigin.Requester,
        ReservedNames = reservedNames
    };

    /// <summary>
    /// The new time object as it is stored, or an error at the given request path if its name may not be used.
    /// </summary>
    /// <param name="entity">The time object as given in the request.</param>
    /// <param name="path">Request path of the name, for the error.</param>
    /// <param name="validationErrors">Receives the error.</param>
    /// <returns>Null if the name may not be used.</returns>
    public WorkflowTicketEntity? Resolve(WorkflowTicketEntity entity, string path, List<RequestValidationError> validationErrors)
    {
        ResolvedTimeObject resolved = resolvedByEntityId[entity.Id];
        if (resolved.Result.IsUsable)
        {
            return resolved.Entity;
        }
        validationErrors.Add(new RequestValidationError { Path = path, Message = ErrorMessage(path, resolved.Result) });
        return null;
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

    private static WorkflowTicketEntity? TryReadNewTimeObject(CreateTicketRequest.CreateTimeObjectRequest timeObject, TimeZoneInfo zone,
        DateTime now)
    {
        if (timeObject.Id >= 0)
        {
            return null;
        }
        try
        {
            WorkflowTicketEntity entity = WorkflowTicketEntity.FromTimeObject(timeObject.Id, timeObject, zone);
            return entity with { TimeStart = TimeObjectPeriodHelper.EffectiveStart(entity.TimeStart, entity.TimeEnd, now) };
        }
        catch (ArgumentException)
        {
            // the ticket builder reads the time object again and reports the error at its request path
            return null;
        }
    }

    private static string Bound(DateTime? instant, string openText) => instant is DateTime value ? FwoTime.Iso(value) : openText;
}
