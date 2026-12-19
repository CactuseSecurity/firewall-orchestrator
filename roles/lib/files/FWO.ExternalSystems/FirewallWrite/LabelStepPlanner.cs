using System.Collections.Frozen;
using FWO.Basics;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Labelling;
using FWO.Data.Modelling;
using FWO.Data.Workflow;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// Plans the steps of host-based vendors, which write groups as named address sets (see
    /// <see cref="FirewallVendorProfile.IsHostBased"/>): dynamic IP labels with IP criteria (Guardicore) or IP lists
    /// (Illumio), both called labels here and named "key: value". A group task writes the label its request names (<see cref="FirewallWriteContext.LabelName"/>, renaming the label of a former name if it names one),
    /// else the label its group stands for (see <see cref="DynamicIpLabel.FromGroupName"/>): a new group gets exactly its members as IP
    /// criteria, a changed group gets its members to remove taken out and its other members added, and a deleted group
    /// deletes the label value. Network objects exist only as criteria of labels, so object tasks write nothing. These vendors
    /// know no service groups either: the services are part of the rules, so service group tasks write nothing.
    /// The App label of an app is not written with IP criteria: its task assigns it to the assets of the app servers of the
    /// app (see <see cref="FirewallWriteContext.AppLabelAppServers"/>), and a plain group task cannot write a label of the
    /// App key. Rule tasks and App label tasks are refused for vendors that do not write label rules
    /// (<see cref="FirewallVendorProfile.WritesLabelRules"/>) or assign App labels (<see cref="FirewallVendorProfile.AssignsAppLabels"/>).
    /// </summary>
    public static class LabelStepPlanner
    {
        private const string kNoCriteria = "[]";

        private static readonly FrozenSet<string> GroupTaskTypes =
            [nameof(WfTaskType.group_create), nameof(WfTaskType.group_modify), nameof(WfTaskType.group_delete)];

        /// <summary>
        /// Whether a task changes a service group: a group task whose request names the type service group, or whose
        /// elements are services. Such tasks are left out of provisioning with a note.
        /// </summary>
        public static bool IsServiceGroupTask(WfImplTask implTask, FirewallWriteContext context)
        {
            ArgumentNullException.ThrowIfNull(implTask);
            ArgumentNullException.ThrowIfNull(context);
            return GroupTaskTypes.Contains(implTask.TaskType)
                && (context.GroupObjectType == ModellingTypes.ModObjectType.ServiceGroup
                    || implTask.ImplElements.Any(FirewallElementValues.IsServiceElement));
        }

        /// <summary>Plans the steps of a task.</summary>
        /// <exception cref="FirewallWriteException">Thrown for unknown task types, groups that stand for no label, members without addresses
        /// and rules that cannot be written, see <see cref="LabelRuleStepPlanner"/>.</exception>
        public static List<FirewallWriteStep> Plan(WfImplTask implTask, FirewallWriteContext context)
        {
            ArgumentNullException.ThrowIfNull(implTask);
            ArgumentNullException.ThrowIfNull(context);
            FirewallVendorProfile profile = FirewallVendorProfile.For(context.Vendor);
            if (context.AppLabelAppServers is List<IpInterval> appServers)
            {
                return profile.AssignsAppLabels
                    ? PlanAppLabel(implTask, context, appServers)
                    : throw Unsupported(context, $"App labels cannot be assigned to the hosts of {context.Vendor} yet.");
            }
            if (IsServiceGroupTask(implTask, context))
            {
                return [];
            }
            return implTask.TaskType switch
            {
                nameof(WfTaskType.object_create) or nameof(WfTaskType.object_modify) => [],
                nameof(WfTaskType.group_create) => [LabelWriteStep(implTask, context, true)],
                nameof(WfTaskType.group_modify) => [LabelWriteStep(implTask, context, false)],
                nameof(WfTaskType.group_delete) => [LabelDeleteStep(implTask, context)],
                nameof(WfTaskType.access) or nameof(WfTaskType.rule_modify) or nameof(WfTaskType.rule_delete) => PlanRule(implTask, context, profile),
                _ => throw new FirewallWriteException(FirewallWriteErrorKind.Unsupported,
                    $"Task type '{implTask.TaskType}' cannot be written to a firewall that segments by labels.")
            };
        }

        private static FirewallWriteException Unsupported(FirewallWriteContext context, string message) =>
            new(FirewallWriteErrorKind.Unsupported, $"Management '{context.Management.Name}': {message}");

        /// <summary>
        /// The address entries of a new label as the vendor writes them: Guardicore IP criteria or Illumio IP list ranges.
        /// </summary>
        internal static string EntriesJson(FirewallVendor vendor, IEnumerable<IpInterval> members) => vendor == FirewallVendor.Illumio
            ? IllumioIpRanges.CreationJson(members)
            : GuardicoreLabelCriteria.CreationJson(members);

        /// <summary>
        /// Plans a rule task. Vendors that write no label rules yet refuse it. Rules of these vendors have no time objects,
        /// so a rule that is to be restricted in time is refused instead of being written without its restriction; a rule
        /// to delete may name any time.
        /// </summary>
        private static List<FirewallWriteStep> PlanRule(WfImplTask implTask, FirewallWriteContext context, FirewallVendorProfile profile)
        {
            if (!profile.WritesLabelRules)
            {
                throw Unsupported(context, $"Rules cannot be written to {context.Vendor} yet; implement task {implTask.Id} manually.");
            }
            if (implTask.TaskType != nameof(WfTaskType.rule_delete))
            {
                FirewallTimeValues.EnsureNoRuleTime(implTask, "a firewall that segments by labels");
            }
            return LabelRuleStepPlanner.Plan(implTask, context, profile);
        }

        /// <summary>
        /// Returns the label a group task writes: the label its request names for an app role, app zone or network area,
        /// else the label its group stands for.
        /// </summary>
        /// <exception cref="FirewallWriteException">Thrown if the named label is no label of the object type of the group, or
        /// if the group is neither named "key: value" nor requested as app role, app zone or network area.</exception>
        public static DynamicIpLabel Label(WfImplTask implTask, FirewallWriteContext context)
        {
            ArgumentNullException.ThrowIfNull(implTask);
            ArgumentNullException.ThrowIfNull(context);
            if (context.LabelName != null)
            {
                return RequestedLabel(implTask, context, context.LabelName);
            }
            string groupName = ImplTaskStepPlanner.GroupName(implTask);
            DynamicIpLabel label = DynamicIpLabel.FromGroupName(groupName, context.GroupObjectType)
                ?? throw new FirewallWriteException(FirewallWriteErrorKind.InvalidTaskData,
                    $"Group '{groupName}' of implementation task {implTask.Id} stands for no label: it is neither named \"key{DynamicIpLabel.kKeyValueSeparator}value\" " +
                    "nor requested as app role, app zone or network area.");
            string appLabelKey = context.AppLabelKey?.Trim() ?? "";
            if (appLabelKey.Length > 0 && label.Key == appLabelKey)
            {
                throw new FirewallWriteException(FirewallWriteErrorKind.InvalidTaskData,
                    $"Group '{groupName}' of implementation task {implTask.Id} is an App label, which is assigned to the assets of the app servers of " +
                    "its app by the App label task of the app only.");
            }
            return label;
        }

        /// <summary>
        /// Plans the task writing the App label of an app (see <see cref="FirewallWriteContext.AppLabelAppServers"/>): the label
        /// is assigned to exactly the assets of the app servers, which the writer reads from the firewall, and renamed from
        /// a former name if the task names one; a group delete task deletes the label value (its step names no app server
        /// addresses, so that a writer that keeps App labels, see <see cref="FirewallVendorProfile.AppLabelScopesRuleSets"/>,
        /// takes the label from all hosts instead).
        /// </summary>
        private static List<FirewallWriteStep> PlanAppLabel(WfImplTask implTask, FirewallWriteContext context, List<IpInterval> appServers)
        {
            DynamicIpLabel label = DynamicIpLabel.FromName(context.LabelName ?? "")
                ?? throw new FirewallWriteException(FirewallWriteErrorKind.InvalidTaskData, $"Implementation task {implTask.Id} names no App label.");
            return implTask.TaskType switch
            {
                nameof(WfTaskType.group_create) or nameof(WfTaskType.group_modify) => [AppLabelWriteStep(implTask, context, label, appServers)],
                nameof(WfTaskType.group_delete) =>
                    [SetLabel(new FirewallWriteStep(FirewallWriteOperation.LabelDelete) { TargetName = label.Name, AssetAddresses = [] }, label, implTask)],
                _ => throw new FirewallWriteException(FirewallWriteErrorKind.Unsupported,
                    $"Task type '{implTask.TaskType}' cannot write the App label '{label.Name}'.")
            };
        }

        private static FirewallWriteStep AppLabelWriteStep(WfImplTask implTask, FirewallWriteContext context, DynamicIpLabel label, List<IpInterval> appServers)
        {
            FirewallWriteStep step = new(FirewallWriteOperation.LabelWrite)
            {
                TargetName = label.Name,
                ReplacesMembers = true,
                FormerLabelValue = FormerValue(implTask, context, label),
                AssetAddresses = [.. appServers.Select(IpAddressSet.Format)]
            };
            // the assets are read from the firewall when the step is executed, so the rendered label holds no criteria
            return SetLabel(step, label, implTask).SetJson(FirewallWritePlaceholders.LabelCriteria, kNoCriteria);
        }

        /// <summary>
        /// The label the request names for its group, which has to be a label of the object type of the group, so that a
        /// request cannot write other labels this way.
        /// </summary>
        private static DynamicIpLabel RequestedLabel(WfImplTask implTask, FirewallWriteContext context, string labelName)
        {
            DynamicIpLabel? label = DynamicIpLabel.FromName(labelName);
            if (label == null || label.ObjectType == null || label.ObjectType != context.GroupObjectType)
            {
                throw new FirewallWriteException(FirewallWriteErrorKind.InvalidTaskData,
                    $"Label '{labelName}' of implementation task {implTask.Id} is no label of its group type '{context.GroupObjectType}'.");
            }
            return label;
        }

        /// <summary>The former value of the label of a group task to rename, null if it keeps its value.</summary>
        /// <exception cref="FirewallWriteException">Thrown if the former label has another key.</exception>
        private static string? FormerValue(WfImplTask implTask, FirewallWriteContext context, DynamicIpLabel label)
        {
            if (context.LabelName == null || context.FormerLabelName == null)
            {
                return null;
            }
            DynamicIpLabel? former = DynamicIpLabel.FromName(context.FormerLabelName);
            if (former == null || former.Key != label.Key)
            {
                throw new FirewallWriteException(FirewallWriteErrorKind.InvalidTaskData,
                    $"Former label '{context.FormerLabelName}' of implementation task {implTask.Id} has not the key of label '{label.Name}'.");
            }
            return former.Value == label.Value ? null : former.Value;
        }

        private static FirewallWriteStep LabelWriteStep(WfImplTask implTask, FirewallWriteContext context, bool replace)
        {
            DynamicIpLabel label = Label(implTask, context);
            string? formerValue = FormerValue(implTask, context, label);
            List<WfImplElement> members = ImplTaskStepPlanner.GroupMembers(implTask);
            List<IpInterval> keep = MemberIntervals(members.Where(member => member.ImplAction != nameof(RequestAction.delete)));
            List<IpInterval> remove = replace ? [] : MemberIntervals(members.Where(member => member.ImplAction == nameof(RequestAction.delete)));

            FirewallWriteStep step = new(FirewallWriteOperation.LabelWrite) { TargetName = label.Name, ReplacesMembers = replace, FormerLabelValue = formerValue };
            step.MembersToAdd.AddRange(keep.Select(IpAddressSet.Format));
            step.MembersToRemove.AddRange(remove.Select(IpAddressSet.Format));
            return SetLabel(step, label, implTask)
                .SetJson(FirewallWritePlaceholders.LabelCriteria, EntriesJson(context.Vendor, keep));
        }

        private static FirewallWriteStep LabelDeleteStep(WfImplTask implTask, FirewallWriteContext context)
        {
            DynamicIpLabel label = Label(implTask, context);
            return SetLabel(new FirewallWriteStep(FirewallWriteOperation.LabelDelete) { TargetName = label.Name }, label, implTask);
        }

        private static FirewallWriteStep SetLabel(FirewallWriteStep step, DynamicIpLabel label, WfImplTask implTask)
        {
            return step.SetText(FirewallWritePlaceholders.LabelKey, label.Key)
                .SetText(FirewallWritePlaceholders.LabelValue, label.Value)
                .SetText(FirewallWritePlaceholders.GroupName, label.Name)
                .SetText(FirewallWritePlaceholders.Comment, ImplTaskStepPlanner.Comment(implTask));
        }

        /// <summary>The addresses of group members; a label holds addresses only, so every member needs one.</summary>
        private static List<IpInterval> MemberIntervals(IEnumerable<WfImplElement> members)
        {
            List<IpInterval> intervals = [];
            foreach (WfImplElement member in members)
            {
                if (!IpAddressSet.TryParseInterval(member.IpString, member.IpEnd, out IpInterval interval))
                {
                    throw new FirewallWriteException(FirewallWriteErrorKind.InvalidTaskData,
                        $"Group member '{member.Name}' has no valid IP address; labels hold the addresses of their members only.");
                }
                intervals.Add(interval);
            }
            return intervals;
        }
    }
}
