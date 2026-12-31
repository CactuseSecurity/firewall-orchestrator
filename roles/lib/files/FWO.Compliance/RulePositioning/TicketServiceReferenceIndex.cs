using FWO.Data.Workflow;

namespace FWO.Compliance.RulePositioning;

/// <summary>Resolves exact ticket-local service object and group references.</summary>
internal sealed class TicketServiceReferenceIndex
{
    private readonly WfReqTask accessTask;
    private readonly IReadOnlyDictionary<long, List<WfReqTask>> candidatesById;

    /// <summary>Initializes a validated ticket-local service-reference lookup.</summary>
    private TicketServiceReferenceIndex(
        WfReqTask accessTask,
        IReadOnlyDictionary<long, List<WfReqTask>> candidatesById)
    {
        this.accessTask = accessTask;
        this.candidatesById = candidatesById;
    }

    /// <summary>Creates a lookup after validating the ticket task container.</summary>
    internal static TicketServiceReferenceIndex Create(
        WfReqTask accessTask,
        IReadOnlyCollection<WfReqTask> ticketTasks)
    {
        if (accessTask == null || accessTask.Id <= 0 || accessTask.TicketId <= 0 ||
            accessTask.TaskNumber <= 0 || accessTask.Elements == null || ticketTasks == null)
        {
            throw Failure(CreationRuleServiceResolutionFailureCategory.InvalidInput);
        }

        List<WfReqTask> tasks = [.. ticketTasks.Where(task => task != null)];
        if (tasks.Count(task => task.Id == accessTask.Id && task.TicketId == accessTask.TicketId) != 1)
        {
            throw Failure(CreationRuleServiceResolutionFailureCategory.InvalidInput);
        }

        Dictionary<long, List<WfReqTask>> candidates = tasks
            .Where(task => task.Id > 0)
            .GroupBy(task => task.Id)
            .ToDictionary(group => group.Key, group => group.ToList());
        return new TicketServiceReferenceIndex(accessTask, candidates);
    }

    /// <summary>Resolves and validates the one service task named by an element.</summary>
    internal WfReqTask Resolve(
        WfReqElement element,
        CreationRuleServiceResolutionFailureCategory unresolvedCategory)
    {
        if (element.ObjectTaskId is not > 0 ||
            !candidatesById.TryGetValue(element.ObjectTaskId.Value, out List<WfReqTask>? matches) ||
            matches.Count != 1)
        {
            throw Failure(unresolvedCategory);
        }

        WfReqTask candidate = matches[0];
        if (candidate.TicketId != accessTask.TicketId || candidate.TaskNumber <= 0 ||
            candidate.Elements == null || !IsSupportedServiceTask(candidate))
        {
            throw Failure(unresolvedCategory);
        }
        if (!IsBefore(candidate))
        {
            throw Failure(CreationRuleServiceResolutionFailureCategory.ProtocolOrderInvalid);
        }
        return candidate;
    }

    /// <summary>Checks whether a candidate task is strictly ordered before the access task.</summary>
    private bool IsBefore(WfReqTask candidate) =>
        candidate.TaskNumber < accessTask.TaskNumber ||
        candidate.TaskNumber == accessTask.TaskNumber && candidate.Id < accessTask.Id;

    /// <summary>Checks whether a task represents a supported service object or group change.</summary>
    private static bool IsSupportedServiceTask(WfReqTask task)
    {
        bool isGroup = task.TaskType == WfTaskType.group_create.ToString() ||
            task.TaskType == WfTaskType.group_modify.ToString() ||
            task.TaskType == WfTaskType.group_delete.ToString();
        return (isGroup || WfObjectTaskHelper.IsObjectTask(task.TaskType)) &&
            WfObjectTaskHelper.OrdersServiceObject(task);
    }

    /// <summary>Creates a typed service-resolution control-flow failure.</summary>
    private static ServiceResolutionException Failure(
        CreationRuleServiceResolutionFailureCategory category) => new(category);
}

/// <summary>Internal typed control-flow failure for service resolution.</summary>
public sealed class ServiceResolutionException(
    CreationRuleServiceResolutionFailureCategory category) : Exception
{
    public CreationRuleServiceResolutionFailureCategory Category { get; } = category;
}
