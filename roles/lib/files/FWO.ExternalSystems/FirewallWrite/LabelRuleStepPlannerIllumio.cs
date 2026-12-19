using System.Text.Json.Nodes;
using FWO.Basics;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Labelling;
using FWO.Data.Workflow;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// Plans the rule steps of Illumio, whose rules take IP lists, labels and workloads as sides, but no addresses, and hold
    /// all protocols and ports of a connection as ingress services. A modelled connection is written as one rule of the
    /// rule set of its app:
    /// <list type="bullet">
    /// <item>access and rule_modify tasks first write the IP lists of the addresses of each side (app servers and networks,
    /// see <see cref="IllumioWriteDefaults.AddressListName"/>), then one <see cref="FirewallWriteOperation.RuleCreate"/>
    /// step that writes the rule (created, or the existing one changed), then one <see cref="FirewallWriteOperation.RuleDelete"/>
    /// step that deletes the other rules of the connection, and last the address IP lists of the sides that have no
    /// addresses any more,</item>
    /// <item>rule_delete tasks delete all rules of the connection and then both address IP lists.</item>
    /// </list>
    /// App roles, app zones and network areas are the IP lists of their name (written by their group tasks, see
    /// <see cref="LabelStepPlanner"/>). Labels as rule sides follow with #5934 and are refused until then.
    /// </summary>
    public static partial class LabelRuleStepPlanner
    {
        private const string kIpListActor = "ip_list";
        private const string kActorName = "name";
        private const string kProtoField = "proto";
        private const string kPortField = "port";
        private const string kToPortField = "to_port";
        private const int kTcpProtocol = 6;
        private const int kUdpProtocol = 17;

        /// <summary>Plans the steps of an access, rule_modify or rule_delete task of Illumio.</summary>
        private static List<FirewallWriteStep> PlanIpListRule(WfImplTask implTask, FirewallWriteContext context, FirewallVendorProfile profile, string marker)
        {
            List<FirewallWriteStep> steps = [];
            List<bool> sidesWithoutAddresses = [true, false];
            if (implTask.TaskType != nameof(WfTaskType.rule_delete))
            {
                string ruleset = Ruleset(implTask, context);
                List<WfImplElement> target = [.. implTask.ImplElements.Where(element => element.ImplAction != nameof(RequestAction.delete))];
                RuleSide sourceSide = Side(target, nameof(ElemFieldType.source), implTask);
                RuleSide destinationSide = Side(target, nameof(ElemFieldType.destination), implTask);
                CheckAppBound(sourceSide, destinationSide, context, implTask);
                CheckIpListsOnly(sourceSide, nameof(ElemFieldType.source), implTask);
                CheckIpListsOnly(destinationSide, nameof(ElemFieldType.destination), implTask);
                string services = IngressServicesJson(target, implTask);
                foreach ((bool consumers, RuleSide side) in new List<(bool, RuleSide)> { (true, sourceSide), (false, destinationSide) }
                    .Where(entry => entry.Item2.Intervals.Count > 0))
                {
                    steps.Add(AddressListWriteStep(marker, consumers, side, implTask));
                    sidesWithoutAddresses.Remove(consumers);
                }
                FirewallWriteStep ruleStep = new(FirewallWriteOperation.RuleCreate) { TargetName = marker, RulesetScope = RulesetScope(context) };
                ruleStep.SetText(FirewallWritePlaceholders.RuleName, ruleset)
                    .SetText(FirewallWritePlaceholders.RuleComment, marker)
                    .SetText(FirewallWritePlaceholders.RuleAction, profile.AcceptAction)
                    .SetJson(FirewallWritePlaceholders.RuleServices, services)
                    .SetJson(FirewallWritePlaceholders.RuleSources, ActorsJson(sourceSide, marker, true))
                    .SetJson(FirewallWritePlaceholders.RuleDestinations, ActorsJson(destinationSide, marker, false));
                steps.Add(ruleStep);
            }
            bool writesRule = steps.Exists(step => step.Operation == FirewallWriteOperation.RuleCreate);
            steps.Add(new FirewallWriteStep(FirewallWriteOperation.RuleDelete) { TargetName = writesRule ? $"{marker} other rules" : $"{marker} all rules" }
                .SetText(FirewallWritePlaceholders.RuleComment, marker));
            steps.AddRange(sidesWithoutAddresses.Select(consumers => AddressListDeleteStep(marker, consumers, implTask)));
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

        /// <summary>A side may hold IP lists (app roles, app zones, network areas) and addresses; labels follow with #5934.</summary>
        /// <exception cref="FirewallWriteException">Thrown for a label group of the side.</exception>
        private static void CheckIpListsOnly(RuleSide side, string field, WfImplTask implTask)
        {
            string? labelGroup = side.GroupOrder.FirstOrDefault(group => side.LabelGroups[group].Count > 0);
            if (labelGroup != null)
            {
                throw new FirewallWriteException(FirewallWriteErrorKind.Unsupported, $"Implementation task {implTask.Id}: the {field} " +
                    $"'{labelGroup}' consists of labels, which cannot be rule sides on Illumio yet; implement the task manually.");
            }
        }

        /// <summary>The actors of a rule side: the IP lists of its groups by name, and the address IP list of the rule if the side has addresses.</summary>
        private static string ActorsJson(RuleSide side, string marker, bool consumers)
        {
            List<string> names = [.. side.GroupOrder];
            if (side.Intervals.Count > 0)
            {
                names.Add(IllumioWriteDefaults.AddressListName(marker, consumers));
            }
            JsonArray actors = [.. names.Distinct(StringComparer.Ordinal)
                .Select(name => (JsonNode)new JsonObject { [kIpListActor] = new JsonObject { [kActorName] = name } })];
            return actors.ToJsonString();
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
