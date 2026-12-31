using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Workflow;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// Plans the steps of service group tasks for vendors that write service groups as objects of their own (Check Point).
    /// New member services that the task brings along with protocol and ports are created first; a service that is
    /// already present as requested counts as created. The members are referenced by their service names, see
    /// <see cref="FirewallElementValues.ServiceName"/>. Vendors without service group calls fail before anything is sent.
    /// </summary>
    public static class ServiceGroupStepPlanner
    {
        private static readonly List<string> MemberAddActions = [nameof(RequestAction.create), nameof(RequestAction.addAfterCreation)];

        /// <summary>Plans a new service group with all members the task does not delete.</summary>
        /// <exception cref="FirewallWriteException">Thrown for network members or a group without members.</exception>
        public static List<FirewallWriteStep> PlanCreate(WfImplTask implTask, FirewallVendorProfile profile)
        {
            List<WfImplElement> members = [.. Members(implTask).Where(element => element.ImplAction != nameof(RequestAction.delete))];
            if (members.Count == 0)
            {
                throw new FirewallWriteException(FirewallWriteErrorKind.InvalidTaskData, $"Implementation task {implTask.Id}: the service group has no member.");
            }
            List<FirewallWriteStep> steps = MemberServiceSteps(implTask, members, profile);
            steps.Add(GroupStep(FirewallWriteOperation.ServiceGroupCreate, implTask, profile, members, []));
            return steps;
        }

        /// <summary>Plans the change of an existing service group: members to add, then members to remove.</summary>
        /// <exception cref="FirewallWriteException">Thrown for network members.</exception>
        public static List<FirewallWriteStep> PlanModify(WfImplTask implTask, FirewallVendorProfile profile)
        {
            List<WfImplElement> members = Members(implTask);
            List<WfImplElement> toAdd = [.. members.Where(element => MemberAddActions.Contains(element.ImplAction))];
            List<WfImplElement> toRemove = [.. members.Where(element => element.ImplAction == nameof(RequestAction.delete))];
            List<FirewallWriteStep> steps = MemberServiceSteps(implTask, toAdd, profile);
            if (toAdd.Count > 0)
            {
                steps.Add(GroupStep(FirewallWriteOperation.ServiceGroupAddMembers, implTask, profile, toAdd, []));
            }
            if (toRemove.Count > 0)
            {
                steps.Add(GroupStep(FirewallWriteOperation.ServiceGroupRemoveMembers, implTask, profile, [], toRemove));
            }
            return steps;
        }

        /// <summary>The service elements of a service group task; network elements do not belong into a service group.</summary>
        private static List<WfImplElement> Members(WfImplTask implTask)
        {
            if (implTask.ImplElements.Any(FirewallElementValues.IsNetworkElement))
            {
                throw new FirewallWriteException(FirewallWriteErrorKind.InvalidTaskData,
                    $"Implementation task {implTask.Id}: a service group cannot have network objects as members.");
            }
            return [.. implTask.ImplElements.Where(FirewallElementValues.IsServiceElement)];
        }

        /// <summary>
        /// Creates the new member services that the task brings along with their protocol, before they are used in the
        /// group. Members naming an existing firewall service, and members to add after their creation by an object task
        /// of their own (addAfterCreation), are expected to exist.
        /// </summary>
        private static List<FirewallWriteStep> MemberServiceSteps(WfImplTask implTask, List<WfImplElement> members, FirewallVendorProfile profile)
        {
            // modelled services with the same values share a generated name, the firewall gets the object once
            return [.. members
                .Where(element => element.ImplAction == nameof(RequestAction.create) && element.ServiceId == null && element.ProtoId != null)
                .DistinctBy(element => FirewallElementValues.ServiceName(element), StringComparer.OrdinalIgnoreCase)
                .Select(element => FirewallElementValues.ServiceStep(element, nameof(RequestAction.create), profile, ImplTaskStepPlanner.Comment(implTask)))];
        }

        private static FirewallWriteStep GroupStep(FirewallWriteOperation operation, WfImplTask implTask, FirewallVendorProfile profile,
            List<WfImplElement> toAdd, List<WfImplElement> toRemove)
        {
            string groupName = profile.NormalizeName(ImplTaskStepPlanner.GroupName(implTask));
            List<string> namesToAdd = MemberNames(toAdd, profile);
            List<string> namesToRemove = MemberNames(toRemove, profile);
            List<string> renderedMembers = operation == FirewallWriteOperation.ServiceGroupRemoveMembers ? namesToRemove : namesToAdd;

            FirewallWriteStep step = new(operation) { TargetName = groupName };
            step.MembersToAdd.AddRange(namesToAdd);
            step.MembersToRemove.AddRange(namesToRemove);
            if (renderedMembers.Count == 1)
            {
                step.SetText(FirewallWritePlaceholders.MemberName, renderedMembers[0]);
            }
            else
            {
                step.SetMissing(FirewallWritePlaceholders.MemberName, "the call does not write exactly one member", FirewallWriteErrorKind.Configuration);
            }
            return step.SetText(FirewallWritePlaceholders.GroupName, groupName)
                .SetText(FirewallWritePlaceholders.GroupNameInUrl, profile.NameInUrl(groupName))
                .SetText(FirewallWritePlaceholders.Comment, ImplTaskStepPlanner.Comment(implTask))
                .SetStringList(FirewallWritePlaceholders.Members, namesToAdd)
                .SetStringList(FirewallWritePlaceholders.MembersToAdd, namesToAdd)
                .SetStringList(FirewallWritePlaceholders.MembersToRemove, namesToRemove)
                .SetNameObjectList(FirewallWritePlaceholders.MembersNameObjects, renderedMembers)
                .SetText(FirewallWritePlaceholders.MembersLines, string.Join('\n', renderedMembers))
                .SetStringList(FirewallWritePlaceholders.MemberAddresses, []);
        }

        private static List<string> MemberNames(List<WfImplElement> members, FirewallVendorProfile profile) =>
            [.. members.Select(element => profile.NormalizeName(FirewallElementValues.ServiceName(element))).Distinct()];
    }
}
