using System.Text.Json.Nodes;
using FWO.Basics;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Labelling;
using FWO.Data.Workflow;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// Plans the rule steps of Illumio, whose rules take IP lists, labels and workloads as sides, but no addresses, and hold
    /// all protocols and ports of a connection as ingress services. A modelled connection is written as rules of the rule
    /// set of its app, scoped to the App label of the app:
    /// <list type="bullet">
    /// <item>access and rule_modify tasks first write the IP lists of the addresses of each side (app servers and networks,
    /// see <see cref="IllumioWriteDefaults.AddressListName"/>), then one <see cref="FirewallWriteOperation.RuleCreate"/>
    /// step per rule (created, or an existing one changed), then one <see cref="FirewallWriteOperation.RuleDelete"/> step
    /// that deletes the other rules of the connection, and last the address IP lists of the sides that have no addresses
    /// any more,</item>
    /// <item>rule_delete tasks delete all rules of the connection and then both address IP lists.</item>
    /// </list>
    /// App roles, app zones and network areas are the IP lists of their name (written by their group tasks, see
    /// <see cref="LabelStepPlanner"/>); together with the address IP list they form one actor set of a side. Each label
    /// group (an AND-group of labels) is an actor set of its own, as the PCE ORs the labels of one key and ANDs keys, see
    /// <see cref="IllumioActorSet"/>; groups that differ in one key only are merged. The connection gets one rule per
    /// combination of a source and a destination actor set. The App label of the app is the scope of the rule set and no
    /// actor; a source label group without the App label makes the rule an extra-scope rule (unscoped consumers), IP lists
    /// are not restricted by the scope. Providers always lie in the scope, so a destination label group without the App
    /// label of the app cannot be written to its rule set.
    /// </summary>
    public static partial class LabelRuleStepPlanner
    {
        private const string kProtoField = "proto";
        private const string kPortField = "port";
        private const string kToPortField = "to_port";
        private const int kTcpProtocol = 6;
        private const int kUdpProtocol = 17;
        private const string kExtraScopeNotWritten = "a source outside the scope of the rule set needs an extra-scope rule, " +
            "which the template would write as intra-scope rule restricted to the scope";

        /// <summary>Plans the steps of an access, rule_modify or rule_delete task of Illumio.</summary>
        private static List<FirewallWriteStep> PlanIllumioRules(WfImplTask implTask, FirewallWriteContext context, FirewallVendorProfile profile, string marker)
        {
            List<FirewallWriteStep> steps = [];
            List<bool> sidesWithoutAddresses = [true, false];
            if (implTask.TaskType != nameof(WfTaskType.rule_delete))
            {
                List<WfImplElement> target = [.. implTask.ImplElements.Where(element => element.ImplAction != nameof(RequestAction.delete))];
                RuleSide sourceSide = Side(target, nameof(ElemFieldType.source), implTask);
                RuleSide destinationSide = Side(target, nameof(ElemFieldType.destination), implTask);
                CheckAppBound(sourceSide, destinationSide, context, implTask);
                foreach ((bool consumers, RuleSide side) in new List<(bool, RuleSide)> { (true, sourceSide), (false, destinationSide) }
                    .Where(entry => entry.Item2.Intervals.Count > 0))
                {
                    steps.Add(AddressListWriteStep(marker, consumers, side, implTask));
                    sidesWithoutAddresses.Remove(consumers);
                }
                string services = IngressServicesJson(target, implTask);
                steps.AddRange(IllumioRuleSteps(implTask, context, profile, marker, (sourceSide, destinationSide), services));
            }
            bool writesRule = steps.Exists(step => step.Operation == FirewallWriteOperation.RuleCreate);
            steps.Add(new FirewallWriteStep(FirewallWriteOperation.RuleDelete) { TargetName = writesRule ? $"{marker} other rules" : $"{marker} all rules" }
                .SetText(FirewallWritePlaceholders.RuleComment, marker));
            steps.AddRange(sidesWithoutAddresses.Select(consumers => AddressListDeleteStep(marker, consumers, implTask)));
            return steps;
        }

        /// <summary>One rule step per combination of a source and a destination actor set, see <see cref="IllumioActorSet"/>.</summary>
        /// <exception cref="FirewallWriteException">Thrown for a destination label group outside the scope of the rule set.</exception>
        private static List<FirewallWriteStep> IllumioRuleSteps(WfImplTask implTask, FirewallWriteContext context, FirewallVendorProfile profile,
            string marker, (RuleSide Source, RuleSide Destination) sides, string services)
        {
            string ruleset = Ruleset(implTask, context);
            DynamicIpLabel scope = RulesetScope(context);
            List<IllumioActorSet> consumers = ActorSets(sides.Source, marker, true, scope, implTask);
            List<IllumioActorSet> providers = ActorSets(sides.Destination, marker, false, scope, implTask);
            if (providers.Find(set => !set.IsIpLists && !set.InScope) is IllumioActorSet outside)
            {
                throw new FirewallWriteException(FirewallWriteErrorKind.Unsupported, $"Implementation task {implTask.Id}: the destination " +
                    $"'{outside.Description}' lacks the App label '{scope.Name}', the scope of the rule set '{ruleset}'; an Illumio rule only " +
                    "provides to the workloads of the scope of its rule set. Implement the task manually.");
            }
            int count = consumers.Count * providers.Count;
            List<FirewallWriteStep> steps = [];
            foreach ((IllumioActorSet consumer, IllumioActorSet provider) in consumers.SelectMany(consumer => providers.Select(provider => (consumer, provider))))
            {
                string targetName = count == 1 ? marker : $"{marker} ({steps.Count + 1}/{count})";
                FirewallWriteStep step = new(FirewallWriteOperation.RuleCreate) { TargetName = targetName, RulesetScope = scope, ConnectionRuleCount = count };
                step.SetText(FirewallWritePlaceholders.RuleName, ruleset)
                    .SetText(FirewallWritePlaceholders.RuleComment, marker)
                    .SetText(FirewallWritePlaceholders.RuleAction, profile.AcceptAction)
                    .SetJson(FirewallWritePlaceholders.RuleServices, services)
                    .SetJson(FirewallWritePlaceholders.RuleSources, consumer.ToJson())
                    .SetJson(FirewallWritePlaceholders.RuleDestinations, provider.ToJson())
                    .SetJson(FirewallWritePlaceholders.RuleUnscopedConsumers, consumer.NeedsUnscopedConsumers ? "true" : "false");
                if (consumer.NeedsUnscopedConsumers)
                {
                    step.Require(FirewallWritePlaceholders.RuleUnscopedConsumers, kExtraScopeNotWritten);
                }
                steps.Add(step);
            }
            return steps;
        }

        /// <summary>
        /// The label the rule set of the app is scoped to: the App label of the app, of the configured App label key or else
        /// of the app dimension of Illumio, with the value of the configured value format.
        /// </summary>
        private static DynamicIpLabel RulesetScope(FirewallWriteContext context)
        {
            string configuredKey = context.AppLabelKey?.Trim() ?? "";
            string key = configuredKey.Length > 0 ? configuredKey : IllumioWriteDefaults.kAppLabelKey;
            string value = new LabelValueFormat(context.AppLabelValueFormat).Value(context.AppName, context.ExtAppId?.Trim() ?? "");
            return new DynamicIpLabel(key, value);
        }

        /// <summary>
        /// The actor sets of a rule side: its IP lists (app roles, app zones, network areas by name, and the address IP list
        /// of the rule if the side has addresses) as one set, and each label group as a set of its own, merged where possible.
        /// </summary>
        private static List<IllumioActorSet> ActorSets(RuleSide side, string marker, bool consumers, DynamicIpLabel scope, WfImplTask implTask)
        {
            List<IllumioActorSet> sets = [];
            List<string> ipLists = [.. side.GroupOrder.Where(group => side.LabelGroups[group].Count == 0)];
            if (side.Intervals.Count > 0)
            {
                ipLists.Add(IllumioWriteDefaults.AddressListName(marker, consumers));
            }
            if (ipLists.Count > 0)
            {
                sets.Add(IllumioActorSet.OfIpLists(ipLists));
            }
            sets.AddRange(side.GroupOrder.Where(group => side.LabelGroups[group].Count > 0)
                .Select(group => IllumioActorSet.OfLabels(group, side.LabelGroups[group], scope, $"Implementation task {implTask.Id}")));
            return IllumioActorSet.Merged(sets);
        }

        /// <summary>The step writing the IP list of the addresses of a side, with exactly these addresses.</summary>
        private static FirewallWriteStep AddressListWriteStep(string marker, bool consumers, RuleSide side, WfImplTask implTask)
        {
            string name = IllumioWriteDefaults.AddressListName(marker, consumers);
            FirewallWriteStep step = new(FirewallWriteOperation.LabelWrite) { TargetName = name, ReplacesMembers = true };
            step.MembersToAdd.AddRange(side.Intervals.Select(IpAddressSet.Format).Distinct(StringComparer.Ordinal));
            return step.SetText(FirewallWritePlaceholders.GroupName, name)
                .SetText(FirewallWritePlaceholders.Comment, ImplTaskStepPlanner.Comment(implTask))
                .SetJson(FirewallWritePlaceholders.LabelCriteria, IllumioIpRanges.CreationJson(side.Intervals));
        }

        /// <summary>The step deleting the IP list of the addresses of a side; one that does not exist counts as deleted.</summary>
        private static FirewallWriteStep AddressListDeleteStep(string marker, bool consumers, WfImplTask implTask)
        {
            string name = IllumioWriteDefaults.AddressListName(marker, consumers);
            return new FirewallWriteStep(FirewallWriteOperation.LabelDelete) { TargetName = name }
                .SetText(FirewallWritePlaceholders.GroupName, name)
                .SetText(FirewallWritePlaceholders.Comment, ImplTaskStepPlanner.Comment(implTask));
        }

        /// <summary>
        /// The ingress services of the rule: one entry per protocol and port or port range, {"proto":6,"port":8080,"to_port":8090};
        /// a service without port (and every service of a protocol other than TCP and UDP, e.g. ICMP, which the PCE accepts
        /// only without ports) allows all ports of its protocol, which makes the other entries of the protocol needless.
        /// </summary>
        /// <exception cref="FirewallWriteException">Thrown for a task without service or a service without protocol.</exception>
        private static string IngressServicesJson(List<WfImplElement> elements, WfImplTask implTask)
        {
            SortedSet<(int Proto, int Port, int ToPort)> entries = [];
            foreach (WfImplElement service in elements.Where(FirewallElementValues.IsServiceElement))
            {
                if (service.ProtoId is not int protoId || protoId < 0)
                {
                    throw new FirewallWriteException(FirewallWriteErrorKind.InvalidTaskData,
                        $"Implementation task {implTask.Id}: the service '{service.Name}' has no protocol.");
                }
                bool hasPorts = protoId is kTcpProtocol or kUdpProtocol;
                int port = hasPorts && service.Port is int first && first > 0 ? first : 0;
                int toPort = port > 0 && service.PortEnd is int last && last > port ? last : 0;
                entries.Add((protoId, port, toPort));
            }
            if (entries.Count == 0)
            {
                throw new FirewallWriteException(FirewallWriteErrorKind.InvalidTaskData, $"Implementation task {implTask.Id} has no service.");
            }
            HashSet<int> allPortProtocols = [.. entries.Where(entry => entry.Port == 0).Select(entry => entry.Proto)];
            JsonArray services = [.. entries.Where(entry => entry.Port == 0 || !allPortProtocols.Contains(entry.Proto)).Select(IngressService)];
            return services.ToJsonString();
        }

        /// <summary>One ingress service: the protocol, and the port and end of the port range if it has them.</summary>
        private static JsonNode IngressService((int Proto, int Port, int ToPort) entry)
        {
            JsonObject service = new() { [kProtoField] = entry.Proto };
            if (entry.Port > 0)
            {
                service[kPortField] = entry.Port;
            }
            if (entry.ToPort > 0)
            {
                service[kToPortField] = entry.ToPort;
            }
            return service;
        }
    }
}
