using FWO.Data.Flow;
using FWO.Data.Workflow;
using FWO.Middleware.Server.Requests;
using FWO.Middleware.Server.Responses;

namespace FWO.Middleware.Server.Services;

/// <summary>
/// Builds the <c>group_modify</c> request tasks of create-ticket group entries with the predicate <c>modify</c>.
/// </summary>
/// <remarks>
/// Such an entry lists the members to add (<c>addMemberIds</c>) and to remove (<c>removeMemberIds</c>) from an
/// existing Flow group. Adding a current member and removing a non-member are ignored, so a retried request gives
/// the same task. The task contains one element per resulting member, <c>unchanged</c> for a kept current member and
/// <c>create</c> for an added one, and one <c>delete</c> element per removed member.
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
        if (!FlowObjectEligibility.IsLive(flowGroup))
        {
            AddError(taskContext, $"{groupPath}.id", BuildNotOfferedMessage("network", flowGroup));
            return null;
        }

        Dictionary<long, WfReqElement> currentMembers = [];
        foreach (FlowNwGroupMember member in flowGroup.NwGroupMembers)
        {
            currentMembers.TryAdd(member.NwObjectId, BuildNetworkMemberElement(member));
        }

        GroupModifyInput input = new(group.Id, flowGroup.Name, group.Name, new(group.AddMemberIds ?? [], group.RemoveMemberIds ?? []),
            ElemFieldType.source, currentMembers, taskNumber, groupPath);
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
        if (!FlowObjectEligibility.IsLive(flowGroup))
        {
            AddError(taskContext, $"{groupPath}.id", BuildNotOfferedMessage("service", flowGroup));
            return null;
        }

        Dictionary<long, WfReqElement> currentMembers = [];
        foreach (FlowSvcGroupMember member in flowGroup.SvcGroupMembers)
        {
            currentMembers.TryAdd(member.SvcObjectId, BuildServiceMemberElement(member));
        }

        GroupModifyInput input = new(group.Id, flowGroup.Name, group.Name, new(group.AddMemberIds ?? [], group.RemoveMemberIds ?? []),
            ElemFieldType.service, currentMembers, taskNumber, groupPath);
        return BuildModifyTask(input, taskContext);
    }

    /// <summary>
    /// Validates the name and the member changes of one modification and builds its task.
    /// </summary>
    /// <param name="input">The resolved input of the modification.</param>
    /// <param name="taskContext">The entities, Flow references and validation state of the ticket build.</param>
    /// <returns>The task, or null when the entry is invalid, does not change the group or would empty it.</returns>
    private static WfReqTask? BuildModifyTask(GroupModifyInput input, WorkflowTicketTaskContext taskContext)
    {
        int errorCount = taskContext.Validation.ValidationErrors.Count;
        ValidateName(input, taskContext);
        int memberErrorCount = taskContext.Validation.ValidationErrors.Count;
        List<WfReqElement> addedElements = BuildAddedMemberElements(input, taskContext);
        HashSet<long> removedMemberIds = [.. input.Changes.RemoveMemberIds.Where(input.CurrentMembers.ContainsKey)];
        if (taskContext.Validation.ValidationErrors.Count == memberErrorCount)
        {
            ValidateResultingMembers(input, addedElements.Count, removedMemberIds.Count, taskContext);
        }
        if (taskContext.Validation.ValidationErrors.Count > errorCount)
        {
            return null;
        }

        List<WfReqElement> elements = [];
        foreach (KeyValuePair<long, WfReqElement> member in input.CurrentMembers)
        {
            member.Value.RequestAction = removedMemberIds.Contains(member.Key)
                ? RequestAction.delete.ToString()
                : RequestAction.unchanged.ToString();
        }
        elements.AddRange(input.CurrentMembers.Values.Where(IsUnchanged));
        elements.AddRange(addedElements);
        elements.AddRange(input.CurrentMembers.Values.Where(element => !IsUnchanged(element)));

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

    /// <summary>
    /// Reports a modification that changes nothing after ignoring no-ops, or that would leave the group without members.
    /// </summary>
    /// <param name="input">The resolved input of the modification.</param>
    /// <param name="addedCount">The number of members that are new to the group.</param>
    /// <param name="removedCount">The number of current members that are removed.</param>
    /// <param name="taskContext">The validation state of the ticket build.</param>
    private static void ValidateResultingMembers(GroupModifyInput input, int addedCount, int removedCount,
        WorkflowTicketTaskContext taskContext)
    {
        if (addedCount == 0 && removedCount == 0)
        {
            AddError(taskContext, input.Path,
                $"'{input.Path}' does not change group '{input.ExistingName}': it adds no new member and removes no current member.");
        }
        else if (addedCount == 0 && removedCount == input.CurrentMembers.Count)
        {
            AddError(taskContext, $"{input.Path}.removeMemberIds",
                $"'{input.Path}' would remove all members of group '{input.ExistingName}', but a group must keep at least one member.");
        }
    }

    /// <summary>
    /// Checks whether an element keeps its member unchanged.
    /// </summary>
    /// <param name="element">The member element.</param>
    /// <returns>True for an <c>unchanged</c> element.</returns>
    private static bool IsUnchanged(WfReqElement element)
    {
        return element.RequestAction == RequestAction.unchanged.ToString();
    }

    /// <summary>
    /// Reports a requested name that differs from the name of the group, because renaming is not supported.
    /// </summary>
    /// <param name="input">The resolved input of the modification.</param>
    /// <param name="taskContext">The validation state of the ticket build.</param>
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
    /// Builds one <c>create</c> element per distinct added member. Ids of current members are ignored, because adding
    /// them changes nothing, and ids of request entries that are already reported as invalid are skipped.
    /// </summary>
    /// <param name="input">The resolved input of the modification.</param>
    /// <param name="taskContext">The entities, Flow references and validation state of the ticket build.</param>
    /// <returns>The elements of the new members.</returns>
    private static List<WfReqElement> BuildAddedMemberElements(GroupModifyInput input, WorkflowTicketTaskContext taskContext)
    {
        List<WfReqElement> elements = [];
        HashSet<long> seenMemberIds = [];
        for (int index = 0; index < input.Changes.AddMemberIds.Count; index++)
        {
            long memberId = input.Changes.AddMemberIds[index];
            if (!seenMemberIds.Add(memberId) || input.CurrentMembers.ContainsKey(memberId)
                || taskContext.Validation.InvalidEntityIds.Contains(memberId))
            {
                continue;
            }

            try
            {
                elements.Add(WorkflowTicketBuilder.BuildGroupMemberElement(memberId, taskContext.Entities, input.Field,
                    taskContext.FlowReferences));
            }
            catch (ArgumentException exception)
            {
                AddError(taskContext, $"{input.Path}.addMemberIds[{index}]", exception.Message);
            }
        }

        return elements;
    }

    /// <summary>
    /// Builds the element of a current network group member. Its action is set once the changes are known.
    /// </summary>
    /// <param name="member">The current member of the Flow group.</param>
    /// <returns>The element of the member.</returns>
    private static WfReqElement BuildNetworkMemberElement(FlowNwGroupMember member)
    {
        return new WfReqElement
        {
            Field = ElemFieldType.source.ToString(),
            RequestAction = RequestAction.unchanged.ToString(),
            Name = member.NwObject.Name,
            IpString = member.NwObject.IpStart,
            IpEnd = member.NwObject.IpEnd,
            FlowNetworkObjectId = member.NwObjectId
        };
    }

    /// <summary>
    /// Builds the element of a current service group member. Its action is set once the changes are known.
    /// </summary>
    /// <param name="member">The current member of the Flow group.</param>
    /// <returns>The element of the member.</returns>
    private static WfReqElement BuildServiceMemberElement(FlowSvcGroupMember member)
    {
        return new WfReqElement
        {
            Field = ElemFieldType.service.ToString(),
            RequestAction = RequestAction.unchanged.ToString(),
            Name = member.SvcObject.Name,
            Port = member.SvcObject.PortStart,
            PortEnd = member.SvcObject.PortEnd,
            ProtoId = member.SvcObject.ProtoId,
            FlowServiceObjectId = member.SvcObjectId
        };
    }

    /// <summary>
    /// Builds the message for a Flow group that is hidden from the request module, removed or has no name.
    /// The message names every reason why the group is not offered.
    /// </summary>
    /// <param name="kind">The kind of the group, network or service.</param>
    /// <param name="group">The Flow group that failed the eligibility check.</param>
    /// <returns>The validation message.</returns>
    private static string BuildNotOfferedMessage(string kind, FlowGroup group)
    {
        string reasons = FlowObjectEligibility.DescribeWhyNotLive(group);
        return $"Flow {kind} group id {group.Id} is not offered in the request module, so it cannot be modified: {reasons}.";
    }

    /// <summary>
    /// Adds a validation error for the given request path.
    /// </summary>
    /// <param name="taskContext">The validation state of the ticket build.</param>
    /// <param name="path">The request path the error refers to.</param>
    /// <param name="message">The validation message.</param>
    private static void AddError(WorkflowTicketTaskContext taskContext, string path, string message)
    {
        taskContext.Validation.ValidationErrors.Add(new RequestValidationError { Path = path, Message = message });
    }

    /// <summary>
    /// The member changes requested for one group.
    /// </summary>
    /// <param name="AddMemberIds">Ids of the members to add.</param>
    /// <param name="RemoveMemberIds">Flow object ids of the members to remove.</param>
    private sealed record GroupMemberChanges(List<long> AddMemberIds, List<long> RemoveMemberIds);

    /// <summary>
    /// The resolved input of one group modification.
    /// </summary>
    /// <param name="GroupId">Id of the existing Flow group.</param>
    /// <param name="ExistingName">Name of the existing Flow group.</param>
    /// <param name="RequestedName">Name supplied in the request, which may be empty.</param>
    /// <param name="Changes">The members to add and to remove.</param>
    /// <param name="Field">The element field of the members (source for network, service for service groups).</param>
    /// <param name="CurrentMembers">The element of each current member, keyed by its Flow object id.</param>
    /// <param name="TaskNumber">The number of the new task.</param>
    /// <param name="Path">The request path of the group entry.</param>
    private sealed record GroupModifyInput(long GroupId, string ExistingName, string? RequestedName, GroupMemberChanges Changes,
        ElemFieldType Field, Dictionary<long, WfReqElement> CurrentMembers, int TaskNumber, string Path);
}
