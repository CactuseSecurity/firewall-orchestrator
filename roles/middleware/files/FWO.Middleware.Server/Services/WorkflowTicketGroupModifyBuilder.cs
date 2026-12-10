using FWO.Data.Flow;
using FWO.Data.Workflow;
using FWO.Middleware.Server.Requests;
using FWO.Middleware.Server.Responses;

namespace FWO.Middleware.Server.Services;

/// <summary>
/// Builds the <c>group_modify</c> request tasks of create-ticket group entries with the predicate <c>modify</c>.
/// </summary>
/// <remarks>
/// The member list of such an entry is the complete target member list of an existing Flow group. The task
/// contains one element per target member, <c>unchanged</c> for a current member and <c>create</c> for a new one,
/// and one <c>delete</c> element per current member that is missing from the target list.
/// </remarks>
internal static class WorkflowTicketGroupModifyBuilder
{
    /// <summary>
    /// Builds the request task that changes the members of an existing Flow network group.
    /// </summary>
    /// <param name="group">The address group entry with the predicate <c>modify</c>.</param>
    /// <param name="taskContext">The entities, Flow references and validation state of the ticket build.</param>
    /// <param name="taskNumber">The number of the new task.</param>
    /// <param name="groupPath">The request path of the group entry, used for validation errors.</param>
    /// <returns>The task, or null when the entry is invalid; its errors are added to the validation state.</returns>
    public static WfReqTask? BuildNetworkGroupModifyTask(CreateTicketRequest.CreateAddressGroupRequest group,
        WorkflowTicketTaskContext taskContext, int taskNumber, string groupPath)
    {
        if (group.Id <= 0)
        {
            return null; // already reported by the entity index
        }

        if (!taskContext.FlowReferences.NetworkGroups.TryGetValue(group.Id, out FlowNwGroup? flowGroup))
        {
            AddError(taskContext, $"{groupPath}.id", $"Unknown Flow network group id {group.Id}.");
            return null;
        }

        Dictionary<long, WfReqElement> removalElements = [];
        foreach (FlowNwGroupMember member in flowGroup.NwGroupMembers)
        {
            removalElements.TryAdd(member.NwObjectId, BuildNetworkRemovalElement(member));
        }

        GroupModifyInput input = new(group.Id, flowGroup.Name, group.Name, group.MemberIds ?? [], ElemFieldType.source,
            removalElements, taskNumber, groupPath);
        return BuildModifyTask(input, taskContext);
    }

    /// <summary>
    /// Builds the request task that changes the members of an existing Flow service group.
    /// </summary>
    /// <param name="group">The service group entry with the predicate <c>modify</c>.</param>
    /// <param name="taskContext">The entities, Flow references and validation state of the ticket build.</param>
    /// <param name="taskNumber">The number of the new task.</param>
    /// <param name="groupPath">The request path of the group entry, used for validation errors.</param>
    /// <returns>The task, or null when the entry is invalid; its errors are added to the validation state.</returns>
    public static WfReqTask? BuildServiceGroupModifyTask(CreateTicketRequest.CreateServiceGroupRequest group,
        WorkflowTicketTaskContext taskContext, int taskNumber, string groupPath)
    {
        if (group.Id <= 0)
        {
            return null; // already reported by the entity index
        }

        if (!taskContext.FlowReferences.ServiceGroups.TryGetValue(group.Id, out FlowSvcGroup? flowGroup))
        {
            AddError(taskContext, $"{groupPath}.id", $"Unknown Flow service group id {group.Id}.");
            return null;
        }

        Dictionary<long, WfReqElement> removalElements = [];
        foreach (FlowSvcGroupMember member in flowGroup.SvcGroupMembers)
        {
            removalElements.TryAdd(member.SvcObjectId, BuildServiceRemovalElement(member));
        }

        GroupModifyInput input = new(group.Id, flowGroup.Name, group.Name, group.MemberIds ?? [], ElemFieldType.service,
            removalElements, taskNumber, groupPath);
        return BuildModifyTask(input, taskContext);
    }

    private static WfReqTask? BuildModifyTask(GroupModifyInput input, WorkflowTicketTaskContext taskContext)
    {
        int errorCount = taskContext.Validation.ValidationErrors.Count;
        ValidateName(input, taskContext);
        if (input.MemberIds.Count == 0)
        {
            AddError(taskContext, $"{input.Path}.memberIds",
                $"'{input.Path}.memberIds' must contain at least one member, because it is the complete target member list of the group.");
        }

        List<WfReqElement> elements = BuildTargetMemberElements(input, taskContext);
        HashSet<long> targetFlowObjectIds = [.. input.MemberIds.Where(memberId => memberId > 0)];
        elements.AddRange(input.CurrentMembers
            .Where(member => !targetFlowObjectIds.Contains(member.Key))
            .Select(member => member.Value));
        if (taskContext.Validation.ValidationErrors.Count > errorCount)
        {
            return null;
        }

        if (elements.All(element => element.RequestAction == RequestAction.unchanged.ToString()))
        {
            AddError(taskContext, $"{input.Path}.memberIds",
                $"The target member list equals the current members of group '{input.ExistingName}', so the request would not change the group.");
            return null;
        }

        return new WfReqTask
        {
            Title = input.ExistingName,
            TaskNumber = input.TaskNumber,
            TaskType = WfTaskType.group_modify.ToString(),
            RequestAction = RequestAction.modify.ToString(),
            StateId = taskContext.TicketStateId,
            AdditionalInfo = WorkflowTicketBuilder.BuildGroupAdditionalInfo(input.ExistingName, input.GroupId),
            Elements = elements,
            Approvals = [WorkflowTicketBuilder.BuildApproval(taskContext.TicketStateId)],
            Locked = true
        };
    }

    private static void ValidateName(GroupModifyInput input, WorkflowTicketTaskContext taskContext)
    {
        string requestedName = input.RequestedName?.Trim() ?? string.Empty;
        if (requestedName.Length > 0 && !string.Equals(requestedName, input.ExistingName.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            AddError(taskContext, $"{input.Path}.name",
                $"'{input.Path}.name' must be empty or match the name '{input.ExistingName}' of Flow group {input.GroupId}, because renaming a group is not supported.");
        }
    }

    /// <summary>
    /// Builds one element per distinct target member: <c>unchanged</c> for a current member of the group, otherwise
    /// the action of a new member. Ids of request entries that are already reported as invalid are skipped.
    /// </summary>
    private static List<WfReqElement> BuildTargetMemberElements(GroupModifyInput input, WorkflowTicketTaskContext taskContext)
    {
        List<WfReqElement> elements = [];
        HashSet<long> seenMemberIds = [];
        for (int index = 0; index < input.MemberIds.Count; index++)
        {
            long memberId = input.MemberIds[index];
            if (!seenMemberIds.Add(memberId) || taskContext.Validation.InvalidEntityIds.Contains(memberId))
            {
                continue;
            }

            try
            {
                WfReqElement element = WorkflowTicketBuilder.BuildGroupMemberElement(memberId, taskContext.Entities, input.Field,
                    taskContext.FlowReferences);
                if (memberId > 0 && input.CurrentMembers.ContainsKey(memberId))
                {
                    element.RequestAction = RequestAction.unchanged.ToString();
                }
                elements.Add(element);
            }
            catch (ArgumentException exception)
            {
                AddError(taskContext, $"{input.Path}.memberIds[{index}]", exception.Message);
            }
        }

        return elements;
    }

    private static WfReqElement BuildNetworkRemovalElement(FlowNwGroupMember member)
    {
        return new WfReqElement
        {
            Field = ElemFieldType.source.ToString(),
            RequestAction = RequestAction.delete.ToString(),
            Name = member.NwObject.Name,
            IpString = member.NwObject.IpStart,
            IpEnd = member.NwObject.IpEnd,
            FlowNetworkObjectId = member.NwObjectId
        };
    }

    private static WfReqElement BuildServiceRemovalElement(FlowSvcGroupMember member)
    {
        return new WfReqElement
        {
            Field = ElemFieldType.service.ToString(),
            RequestAction = RequestAction.delete.ToString(),
            Name = member.SvcObject.Name,
            Port = member.SvcObject.PortStart,
            PortEnd = member.SvcObject.PortEnd,
            ProtoId = member.SvcObject.ProtoId,
            FlowServiceObjectId = member.SvcObjectId
        };
    }

    private static void AddError(WorkflowTicketTaskContext taskContext, string path, string message)
    {
        taskContext.Validation.ValidationErrors.Add(new RequestValidationError { Path = path, Message = message });
    }

    /// <summary>
    /// The resolved input of one group modification.
    /// </summary>
    /// <param name="GroupId">Id of the existing Flow group.</param>
    /// <param name="ExistingName">Name of the existing Flow group.</param>
    /// <param name="RequestedName">Name supplied in the request, which may be empty.</param>
    /// <param name="MemberIds">The complete target member list.</param>
    /// <param name="Field">The element field of the members (source for network, service for service groups).</param>
    /// <param name="CurrentMembers">The removal element of each current member, keyed by its Flow object id.</param>
    /// <param name="TaskNumber">The number of the new task.</param>
    /// <param name="Path">The request path of the group entry.</param>
    private sealed record GroupModifyInput(long GroupId, string ExistingName, string? RequestedName, List<long> MemberIds,
        ElemFieldType Field, Dictionary<long, WfReqElement> CurrentMembers, int TaskNumber, string Path);
}
