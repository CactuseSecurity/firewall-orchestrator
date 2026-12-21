using FWO.Data.Workflow;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// Fills the source, destination and service placeholders of a rule step from the elements of an implementation task.
    /// The full lists hold all elements not being deleted. A side without elements is never widened to the vendor's "any":
    /// its full list placeholders get no value, so a template that needs them fails. Allowing any takes an explicit element.
    /// </summary>
    public static class FirewallRuleValues
    {
        private const string kCsvSeparator = ",";
        private const string kTcpAndUdp = "TCP/UDP";
        private const string kSourceSide = "source";
        private const string kDestinationSide = "destination";
        private const string kServiceSide = "service";

        private static readonly List<string> SourceFields = [nameof(ElemFieldType.source), nameof(ElemFieldType.modelled_source)];
        private static readonly List<string> DestinationFields = [nameof(ElemFieldType.destination), nameof(ElemFieldType.modelled_destination)];
        private static readonly List<string> AddActions = [nameof(RequestAction.create), nameof(RequestAction.addAfterCreation)];
        private static readonly HashSet<string> TcpAndUdpProtocols = new(StringComparer.OrdinalIgnoreCase) { "TCP", "UDP" };

        /// <summary>Sets all rule element placeholders of the step.</summary>
        public static void SetRuleElements(FirewallWriteStep step, WfImplTask implTask, FirewallVendorProfile profile)
        {
            List<WfImplElement> sources = [.. implTask.ImplElements.Where(element => SourceFields.Contains(element.Field))];
            List<WfImplElement> destinations = [.. implTask.ImplElements.Where(element => DestinationFields.Contains(element.Field))];
            List<WfImplElement> services = [.. implTask.ImplElements.Where(FirewallElementValues.IsServiceElement)];

            SetNetworkList(step, sources, profile, new(kSourceSide, FirewallWritePlaceholders.RuleSources, FirewallWritePlaceholders.RuleSourcesToAdd,
                FirewallWritePlaceholders.RuleSourcesToRemove, FirewallWritePlaceholders.RuleSourcesNameObjects,
                FirewallWritePlaceholders.RuleSourcesCsv, FirewallWritePlaceholders.RuleSourceAddresses));
            SetNetworkList(step, destinations, profile, new(kDestinationSide, FirewallWritePlaceholders.RuleDestinations,
                FirewallWritePlaceholders.RuleDestinationsToAdd, FirewallWritePlaceholders.RuleDestinationsToRemove,
                FirewallWritePlaceholders.RuleDestinationsNameObjects, FirewallWritePlaceholders.RuleDestinationsCsv,
                FirewallWritePlaceholders.RuleDestinationAddresses));
            SetServiceList(step, services, profile);
        }

        /// <summary>
        /// Ensures that a rule to modify names its complete target state. A rule is modified by setting its sources,
        /// destinations and services as whole lists, for every vendor; a task without a current element on one side would
        /// therefore empty that side of the rule, so it is refused before anything is sent.
        /// </summary>
        /// <param name="implTask">The rule_modify implementation task.</param>
        /// <exception cref="FirewallWriteException">Thrown if a side has no current element.</exception>
        public static void EnsureCompleteTargetState(WfImplTask implTask)
        {
            List<WfImplElement> sources = [.. implTask.ImplElements.Where(element => SourceFields.Contains(element.Field))];
            List<WfImplElement> destinations = [.. implTask.ImplElements.Where(element => DestinationFields.Contains(element.Field))];
            List<WfImplElement> services = [.. implTask.ImplElements.Where(FirewallElementValues.IsServiceElement)];
            List<string> emptySides = [];
            if (Current(sources).Count == 0)
            {
                emptySides.Add(kSourceSide);
            }
            if (Current(destinations).Count == 0)
            {
                emptySides.Add(kDestinationSide);
            }
            if (Current(services).Count == 0)
            {
                emptySides.Add(kServiceSide);
            }
            if (emptySides.Count > 0)
            {
                throw new FirewallWriteException(FirewallWriteErrorKind.InvalidTaskData,
                    $"A rule to modify is written as its complete target state, but the task has no current {string.Join(", ", emptySides)} " +
                    "element; the rule would lose all of them. List every element the rule keeps, not only the changes.");
            }
        }

        private sealed record NetworkListPlaceholders(string Side, string Full, string ToAdd, string ToRemove, string NameObjects, string Csv,
            string Addresses);

        private static void SetNetworkList(FirewallWriteStep step, List<WfImplElement> elements, FirewallVendorProfile profile,
            NetworkListPlaceholders placeholders)
        {
            List<WfImplElement> current = Current(elements);
            List<string> names = Names(current, profile);
            List<string> addresses = profile.ReferencesObjectsByAddress
                ? [.. current.Select(FirewallElementValues.AddressNotation).Distinct()]
                : [];
            string reason = NoElementReason(placeholders.Side);
            step.SetStringList(placeholders.ToAdd, Names(Added(elements), profile))
                .SetStringList(placeholders.ToRemove, Names(Removed(elements), profile));
            SetListOrMissing(step, placeholders.Full, names, reason);
            SetNameObjectsOrMissing(step, placeholders.NameObjects, names, reason);
            SetCsvOrMissing(step, placeholders.Csv, names, reason);
            SetListOrMissing(step, placeholders.Addresses, addresses, reason);
        }

        private static void SetServiceList(FirewallWriteStep step, List<WfImplElement> elements, FirewallVendorProfile profile)
        {
            List<WfImplElement> current = Current(elements);
            List<string> serviceNames = ServiceNames(current, profile);
            List<string> ports = [.. current.Select(FirewallElementValues.PortRange).Where(range => range.Length > 0).Distinct()];
            List<string> protocols = [.. current.Select(element => FirewallElementValues.ProtocolName(element.ProtoId).ToUpperInvariant()).Distinct()];
            // services without ports (e.g. icmp) match every port of their protocol
            List<string> renderedPorts = current.Count > 0 && ports.Count == 0 ? [profile.AnyServiceName] : ports;
            string reason = NoElementReason(kServiceSide);

            step.SetStringList(FirewallWritePlaceholders.RuleServicesToAdd, ServiceNames(Added(elements), profile))
                .SetStringList(FirewallWritePlaceholders.RuleServicesToRemove, ServiceNames(Removed(elements), profile));
            SetListOrMissing(step, FirewallWritePlaceholders.RuleServices, serviceNames, reason);
            SetNameObjectsOrMissing(step, FirewallWritePlaceholders.RuleServicesNameObjects, serviceNames, reason);
            SetCsvOrMissing(step, FirewallWritePlaceholders.RuleServicesCsv, serviceNames, reason);
            SetListOrMissing(step, FirewallWritePlaceholders.RuleServiceProtocols, protocols, reason);
            SetListOrMissing(step, FirewallWritePlaceholders.RuleServicePorts, renderedPorts, reason);
            SetRuleProtocol(step, protocols, reason);
        }

        /// <summary>A single protocol, or "TCP/UDP" for exactly these two; other mixes would widen the rule to any protocol.</summary>
        private static void SetRuleProtocol(FirewallWriteStep step, List<string> protocols, string noServiceReason)
        {
            if (protocols.Count == 0)
            {
                step.SetMissing(FirewallWritePlaceholders.RuleProtocol, noServiceReason);
            }
            else if (protocols.Count == 1)
            {
                step.SetText(FirewallWritePlaceholders.RuleProtocol, protocols[0]);
            }
            else if (protocols.All(TcpAndUdpProtocols.Contains))
            {
                step.SetText(FirewallWritePlaceholders.RuleProtocol, kTcpAndUdp);
            }
            else
            {
                step.SetMissing(FirewallWritePlaceholders.RuleProtocol, "the services use several protocols that one rule cannot express",
                    FirewallWriteErrorKind.Unsupported);
            }
        }

        private static string NoElementReason(string side) =>
            $"the task has no {side} element that can be written here; to allow any, request the vendor's any object explicitly";

        private static void SetListOrMissing(FirewallWriteStep step, string placeholder, List<string> values, string reason)
        {
            if (values.Count == 0)
            {
                step.SetMissing(placeholder, reason);
                return;
            }
            step.SetStringList(placeholder, values);
        }

        private static void SetNameObjectsOrMissing(FirewallWriteStep step, string placeholder, List<string> names, string reason)
        {
            if (names.Count == 0)
            {
                step.SetMissing(placeholder, reason);
                return;
            }
            step.SetNameObjectList(placeholder, names);
        }

        private static void SetCsvOrMissing(FirewallWriteStep step, string placeholder, List<string> names, string reason)
        {
            step.SetRequiredText(placeholder, string.Join(kCsvSeparator, names), reason);
        }

        private static List<WfImplElement> Current(List<WfImplElement> elements) =>
            [.. elements.Where(element => element.ImplAction != nameof(RequestAction.delete))];

        private static List<WfImplElement> Added(List<WfImplElement> elements) =>
            [.. elements.Where(element => AddActions.Contains(element.ImplAction))];

        private static List<WfImplElement> Removed(List<WfImplElement> elements) =>
            [.. elements.Where(element => element.ImplAction == nameof(RequestAction.delete))];

        /// <summary>
        /// Names of network elements. Vendors referencing objects by address skip elements without name; an element naming
        /// an existing object without address, see <see cref="WfImplElement.KeepNameVerbatim"/>, cannot be written to them.
        /// </summary>
        /// <exception cref="FirewallWriteException">Thrown for an object without address on a vendor referencing objects by address.</exception>
        private static List<string> Names(List<WfImplElement> elements, FirewallVendorProfile profile)
        {
            WfImplElement? verbatimElement = elements.FirstOrDefault(element => element.KeepNameVerbatim);
            if (profile.ReferencesObjectsByAddress && verbatimElement != null)
            {
                throw new FirewallWriteException(FirewallWriteErrorKind.Unsupported,
                    $"The object '{verbatimElement.GroupName}' has no address, and rules of this firewall reference objects by address only.");
            }
            return profile.ReferencesObjectsByAddress
                ? [.. elements.Where(element => !string.IsNullOrWhiteSpace(element.Name)).Select(element => element.Name!.Trim()).Distinct()]
                : [.. elements.Select(element => ReferenceName(element, profile)).Distinct()];
        }

        /// <summary>
        /// The name a rule references a network element by. An element without name but with a group name refers to the
        /// whole group, as modelling requests do for app roles and network areas; any other element needs a name. The name
        /// of an existing object kept verbatim, see <see cref="WfImplElement.KeepNameVerbatim"/>, is not normalized.
        /// </summary>
        private static string ReferenceName(WfImplElement element, FirewallVendorProfile profile)
        {
            if (string.IsNullOrWhiteSpace(element.Name) && !string.IsNullOrWhiteSpace(element.GroupName))
            {
                string groupName = element.GroupName.Trim();
                return element.KeepNameVerbatim ? groupName : profile.NormalizeName(groupName);
            }
            return FirewallElementValues.RequireName(element, profile);
        }

        private static List<string> ServiceNames(List<WfImplElement> elements, FirewallVendorProfile profile) =>
            [.. elements.Select(element => profile.NormalizeName(ServiceReferenceName(element))).Distinct()];

        /// <summary>
        /// The name a rule references a service element by: an element without name, ports and protocol but with a group
        /// name refers to the whole service group, as modelling requests do; any other element to its service.
        /// </summary>
        private static string ServiceReferenceName(WfImplElement element)
        {
            bool isGroupReference = string.IsNullOrWhiteSpace(element.Name) && !string.IsNullOrWhiteSpace(element.GroupName)
                && element.Port == null && element.ProtoId == null;
            return isGroupReference ? element.GroupName!.Trim() : FirewallElementValues.ServiceName(element);
        }
    }
}
