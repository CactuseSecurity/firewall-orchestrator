using FWO.Data;
using FWO.Data.Workflow;

namespace FWO.Middleware.Server.Services;

/// <summary>
/// Orders request tasks for persistence using the same priority model as firewall change requests.
/// </summary>
public static class CreateRequestTaskSorter
{
    private const int DefaultPriority = int.MaxValue;

    /// <summary>
    /// Returns the tasks in save order and renumbers them if sorting is enabled.
    /// </summary>
    public static List<WfReqTask> OrderForSave(IEnumerable<WfReqTask> tasks, bool sortTasks, CreateRequestTaskSortConfig? sortConfig = null)
    {
        if (!sortTasks)
        {
            return [.. tasks];
        }

        sortConfig ??= new CreateRequestTaskSortConfig();
        List<TaskEntry> entries = [.. tasks.SelectMany((task, index) => ExpandTask(task, index, sortConfig))];
        List<WfReqTask> orderedTasks = [.. entries
            .OrderBy(entry => entry.Priority)
            .ThenBy(entry => entry.OriginalIndex)
            .ThenBy(entry => entry.SegmentIndex)
            .Select(entry => entry.Task)];

        RenumberTasks(orderedTasks);
        return orderedTasks;
    }

    private static IEnumerable<TaskEntry> ExpandTask(WfReqTask task, int originalIndex, CreateRequestTaskSortConfig sortConfig)
    {
        if (task.TaskType != WfTaskType.group_modify.ToString())
        {
            yield return new TaskEntry(task, originalIndex, 0, GetPriority(task, sortConfig));
            yield break;
        }

        List<WfReqElement> addElements = [.. task.Elements.Where(IsAddMemberElement)];
        List<WfReqElement> removeElements = [.. task.Elements.Where(IsRemoveMemberElement)];
        if (sortConfig.AllowTaskSplit && addElements.Count > 0 && removeElements.Count > 0)
        {
            yield return new TaskEntry(CloneTask(task, task.Elements.Where(element => !IsRemoveMemberElement(element))), originalIndex, 0, sortConfig.GroupModifyAddPriority);
            yield return new TaskEntry(BuildRemoveTask(task), originalIndex, 1, sortConfig.GroupModifyRemovePriority);
            yield break;
        }

        yield return new TaskEntry(task, originalIndex, 0, GetPriority(task, sortConfig));
    }

    private static int GetPriority(WfReqTask task, CreateRequestTaskSortConfig sortConfig)
    {
        bool hasAddElements = ContainsAddElements(task);
        bool hasRemoveElements = ContainsRemoveElements(task);
        return task.TaskType switch
        {
            var taskType when taskType == WfTaskType.object_create.ToString() => int.MinValue,
            var taskType when taskType == WfTaskType.group_create.ToString() => sortConfig.GroupCreatePriority,
            var taskType when taskType == WfTaskType.group_modify.ToString() && hasAddElements && hasRemoveElements => Math.Min(sortConfig.GroupModifyAddPriority, sortConfig.GroupModifyRemovePriority),
            var taskType when taskType == WfTaskType.group_modify.ToString() && hasAddElements => sortConfig.GroupModifyAddPriority,
            var taskType when taskType == WfTaskType.access.ToString() => sortConfig.AccessPriority,
            // These priorities are currently unused by createTicket; they become relevant
            // once the API can emit rule_modify and rule_delete tasks as well.
            var taskType when taskType == WfTaskType.rule_modify.ToString() => sortConfig.RuleModifyPriority,
            var taskType when taskType == WfTaskType.rule_delete.ToString() => sortConfig.RuleDeletePriority,
            var taskType when taskType == WfTaskType.group_modify.ToString() && hasRemoveElements => sortConfig.GroupModifyRemovePriority,
            var taskType when taskType == WfTaskType.group_delete.ToString() => sortConfig.GroupDeletePriority,
            _ => DefaultPriority
        };
    }

    private static bool ContainsAddElements(WfReqTask task)
    {
        return task.Elements.Any(IsAddMemberElement);
    }

    private static bool ContainsRemoveElements(WfReqTask task)
    {
        return task.Elements.Any(IsRemoveMemberElement);
    }

    private static bool IsAddMemberElement(WfReqElement element)
    {
        return string.Equals(element.RequestAction, RequestAction.create.ToString(), StringComparison.OrdinalIgnoreCase)
            || string.Equals(element.RequestAction, RequestAction.addAfterCreation.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsRemoveMemberElement(WfReqElement element)
    {
        return string.Equals(element.RequestAction, RequestAction.delete.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Builds the remove half of a split group_modify task. The members the add half adds are kept as
    /// <c>unchanged</c>, because they are members once the add half is implemented: every half then lists the
    /// complete member list, which the Flow DB stores the group from.
    /// </summary>
    private static WfReqTask BuildRemoveTask(WfReqTask task)
    {
        WfReqTask removeTask = CloneTask(task, task.Elements);
        foreach (WfReqElement element in removeTask.Elements.Where(IsAddMemberElement))
        {
            element.RequestAction = RequestAction.unchanged.ToString();
        }
        return removeTask;
    }

    private static WfReqTask CloneTask(WfReqTask task, IEnumerable<WfReqElement> elements)
    {
        return new WfReqTask(task)
        {
            Id = 0,
            TicketId = 0,
            FlowAccessId = null,
            Elements = [.. elements.Select(CloneElement)],
            ImplementationTasks = [.. task.ImplementationTasks.Select(CloneImplementationTask)],
            Approvals = [.. task.Approvals.Select(CloneApproval)],
            Owners = [.. task.Owners.Select(CloneOwnerData)],
            Comments = [.. task.Comments.Select(CloneComment)],
            RemovedElements = [.. task.RemovedElements.Select(CloneElement)],
            NewOwners = [.. task.NewOwners.Select(CloneOwner)],
            RemovedOwners = [.. task.RemovedOwners.Select(CloneOwner)]
        };
    }

    private static WfReqElement CloneElement(WfReqElement element)
    {
        return new WfReqElement(element)
        {
            Cidr = CloneCidr(element.Cidr),
            CidrEnd = CloneCidr(element.CidrEnd)
        };
    }

    private static Cidr? CloneCidr(Cidr? cidr)
    {
        if (cidr == null)
        {
            return null;
        }

        return cidr.Valid ? new Cidr(cidr.CidrString) : new Cidr();
    }

    private static WfImplTask CloneImplementationTask(WfImplTask implTask)
    {
        return new WfImplTask(implTask)
        {
            Id = 0,
            ReqTaskId = 0,
            DeviceId = implTask.DeviceId,
            ImplElements = [.. implTask.ImplElements.Select(CloneImplElement)],
            Comments = [.. implTask.Comments.Select(CloneComment)],
            RemovedElements = [.. implTask.RemovedElements.Select(CloneImplElement)],
            TicketId = 0
        };
    }

    private static WfImplElement CloneImplElement(WfImplElement element)
    {
        return new WfImplElement(element)
        {
            Cidr = CloneCidr(element.Cidr),
            CidrEnd = CloneCidr(element.CidrEnd)
        };
    }

    private static WfApproval CloneApproval(WfApproval approval)
    {
        return new WfApproval(approval)
        {
            Comments = [.. approval.Comments.Select(CloneComment)]
        };
    }

    private static WfCommentDataHelper CloneComment(WfCommentDataHelper comment)
    {
        return new WfCommentDataHelper(new WfComment(comment.Comment));
    }

    private static FwoOwnerDataHelper CloneOwnerData(FwoOwnerDataHelper ownerData)
    {
        return new FwoOwnerDataHelper
        {
            Owner = new FwoOwner(ownerData.Owner)
        };
    }

    private static FwoOwner CloneOwner(FwoOwner owner)
    {
        return new FwoOwner(owner);
    }

    private static void RenumberTasks(List<WfReqTask> tasks)
    {
        int taskNumber = 1;
        foreach (WfReqTask task in tasks)
        {
            task.TaskNumber = taskNumber++;
        }
    }

    private sealed record TaskEntry(WfReqTask Task, int OriginalIndex, int SegmentIndex, int Priority);
}
