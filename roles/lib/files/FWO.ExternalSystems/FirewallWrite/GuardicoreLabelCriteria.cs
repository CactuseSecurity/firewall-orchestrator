using System.Collections.Immutable;
using System.Collections.Frozen;
using FWO.Basics;
using FWO.Data.Labelling;
using System.Text.Json.Nodes;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>A dynamic criterion of a Guardicore label.</summary>
    /// <param name="Field">Criterion field, e.g. numeric_ip_addresses.</param>
    /// <param name="Op">Operator, e.g. SUBNET or RANGE.</param>
    /// <param name="Argument">Argument, e.g. "10.0.0.0/24".</param>
    /// <param name="ReadOnly">Whether Guardicore manages the criterion itself.</param>
    public sealed record GuardicoreCriterion(string Field, string Op, string Argument, bool ReadOnly = false);

    /// <summary>The change of an existing label, see <see cref="GuardicoreLabelCriteria.PlanUpdate"/>.</summary>
    /// <param name="IpCriteria">The IP criteria the label is to have.</param>
    /// <param name="IpCriteriaChange">Whether these differ from the current IP criteria of the label.</param>
    /// <param name="RemovesStaticAssignments">Whether the static asset assignments of the label are removed.</param>
    /// <param name="NotRemovable">Addresses to remove that neither an IP criterion nor a removed static assignment holds.</param>
    public sealed record GuardicoreLabelUpdate(List<GuardicoreCriterion> IpCriteria, bool IpCriteriaChange, bool RemovesStaticAssignments,
        List<IpInterval> NotRemovable)
    {
        /// <summary>Whether the label already is as requested, so nothing is sent.</summary>
        public bool WritesNothing => !IpCriteriaChange && !RemovesStaticAssignments;
    }

    /// <summary>
    /// The addresses a label write could not remove (see <see cref="GuardicoreLabelUpdate.NotRemovable"/>), split by the
    /// assets holding them, see <see cref="GuardicoreLabelCriteria.SplitNotRemovable"/>.
    /// </summary>
    /// <param name="Kept">Addresses of assets that still carry the label after the write.</param>
    /// <param name="KeepingAssets">Names of these assets, ordered.</param>
    /// <param name="Leaving">Addresses that leave the label with their assets, or that no asset holds.</param>
    /// <param name="LeavingAssets">Names of the assets that leave the label, ordered.</param>
    public sealed record GuardicoreNotRemovableSplit(List<IpInterval> Kept, List<string> KeepingAssets, List<IpInterval> Leaving, List<string> LeavingAssets);

    /// <summary>A criteria list of a label that was read with fewer criteria than Guardicore counts for it.</summary>
    /// <param name="List">Name of the list, e.g. dynamic_criteria.</param>
    /// <param name="Read">Number of criteria read.</param>
    /// <param name="Counted">Number of criteria Guardicore counts for the list.</param>
    public sealed record GuardicoreCriteriaCount(string List, int Read, int Counted);

    /// <summary>
    /// IP criteria of Guardicore labels: one criterion per address entry, "SUBNET" with a CIDR block ("1.2.3.4/32",
    /// "2.3.4.0/24") or "RANGE" with "start-end" for other ranges. FWO manages the IP criteria that are not read-only;
    /// when it replaces the criteria of a label, all other criteria are written back unchanged, and so are the static
    /// asset assignments ("static_criteria": field id EQUALS asset id) unless the label is one FWO owns (app role, app
    /// zone, network area), which hold IP criteria only.
    /// </summary>
    public static class GuardicoreLabelCriteria
    {
        /// <summary>Criterion field of IP addresses.</summary>
        public const string kIpField = "numeric_ip_addresses";

        /// <summary>Operator of CIDR blocks.</summary>
        public const string kSubnetOp = "SUBNET";

        /// <summary>Operator of address ranges.</summary>
        public const string kRangeOp = "RANGE";

        /// <summary>Criterion field of the static asset assignments, compared with the asset id.</summary>
        public const string kAssetIdField = "id";

        private const string kEqualsOp = "EQUALS";
        private static readonly FrozenSet<string> IpOperators = [kSubnetOp, kRangeOp, kEqualsOp];

        /// <summary>
        /// The properties of a criterion that are written back; ids and flags set by Guardicore are not, nor are compound
        /// criteria, which the label write of API v4 rejects (see <see cref="HasCompoundCriteria"/>).
        /// </summary>
        private static readonly ImmutableArray<string> WritableProperties = ["field", "op", "argument"];

        private const string kCompoundCriteria = "compound_criteria";

        /// <summary>The criteria lists of a label that a label write sends back; each has a counter named after it.</summary>
        private static readonly ImmutableArray<string> WrittenCriteriaLists = ["dynamic_criteria", "static_criteria"];

        private const string kCounterSuffix = "_counter";

        /// <summary>Returns the IP criterion of an address entry.</summary>
        public static GuardicoreCriterion ToCriterion(IpInterval interval)
        {
            string argument = IpAddressSet.Format(interval);
            return new GuardicoreCriterion(kIpField, argument.Contains('/') ? kSubnetOp : kRangeOp, argument);
        }

        /// <summary>
        /// Parses address entries ("1.2.3.4/32", "10.0.0.0/24", "10.0.0.1-10.0.0.9").
        /// </summary>
        /// <exception cref="FirewallWriteException">Thrown for an entry that is no address.</exception>
        public static List<IpInterval> ParseEntries(IEnumerable<string> entries)
        {
            List<IpInterval> intervals = [];
            foreach (string entry in entries)
            {
                if (!IpAddressSet.TryParseInterval(entry, out IpInterval interval))
                {
                    throw new FirewallWriteException(FirewallWriteErrorKind.InvalidTaskData, $"'{entry}' is no IP address, network or range.");
                }
                intervals.Add(interval);
            }
            return intervals;
        }

        /// <summary>
        /// Returns the address entries a new label is created with: the members in their order, without those already
        /// covered by an earlier member.
        /// </summary>
        public static List<IpInterval> CreationEntries(IEnumerable<IpInterval> members)
        {
            IpAddressSet covered = new();
            List<IpInterval> entries = [];
            foreach (IpInterval member in members.Where(member => !covered.Contains(member)))
            {
                entries.Add(member);
                covered.Add(member);
            }
            return entries;
        }

        /// <summary>The IP criteria of a new label as JSON array.</summary>
        public static string CreationJson(IEnumerable<IpInterval> members)
        {
            JsonArray criteria = [.. CreationEntries(members).Select(entry => (JsonNode?)ToJson(ToCriterion(entry)))];
            return criteria.ToJsonString();
        }

        /// <summary>
        /// Returns the IP criteria that give an existing label its target addresses, or null if it already has them. The
        /// target is the members to keep (<paramref name="replace"/>, e.g. for a newly created group), else the current
        /// addresses without the members to remove plus the members to keep. Current IP criteria inside the target stay
        /// as they are, missing members are added as one criterion each, and addresses of the target that are still not
        /// covered (the rest of a criterion that was partly removed) are added as further criteria.
        /// </summary>
        /// <param name="current">Dynamic criteria of the label.</param>
        /// <param name="keep">Members the label is to hold.</param>
        /// <param name="remove">Members the label is no longer to hold.</param>
        /// <param name="replace">True to give the label exactly the members to keep.</param>
        public static List<GuardicoreCriterion>? TargetIpCriteria(IReadOnlyList<GuardicoreCriterion> current, List<IpInterval> keep,
            List<IpInterval> remove, bool replace)
        {
            List<(GuardicoreCriterion Criterion, IpInterval Interval)> managed = ManagedCriteria(current);
            IpAddressSet currentSet = IpAddressSet.Of(managed.Select(entry => entry.Interval));
            IpAddressSet target = replace ? new IpAddressSet() : currentSet.Copy();
            target.Remove(IpAddressSet.Of(remove));
            target.Add(IpAddressSet.Of(keep));
            if (target.SetEquals(currentSet))
            {
                return null;
            }

            List<(GuardicoreCriterion Criterion, IpInterval Interval)> kept = [.. managed.Where(entry => target.Contains(entry.Interval))];
            List<GuardicoreCriterion> criteria = [.. kept.Select(entry => entry.Criterion)];
            IpAddressSet covered = IpAddressSet.Of(kept.Select(entry => entry.Interval));
            foreach (IpInterval member in keep.Where(member => !covered.Contains(member)))
            {
                criteria.Add(ToCriterion(member));
                covered.Add(member);
            }
            IpAddressSet rest = target.Copy();
            rest.Remove(covered);
            criteria.AddRange(rest.Intervals.Select(ToCriterion));
            return criteria;
        }

        /// <summary>
        /// Plans the change of an existing label. The imported members of a label are the addresses of its IP criteria
        /// plus all addresses of the assets carrying it, so the variance analysis may ask to remove addresses that no IP
        /// criterion holds. A label FWO owns loses its static asset assignments, which may hold them; any other address
        /// to remove that no IP criterion holds and that is not kept stems from an asset carrying the label through
        /// another of its addresses, an implicit criterion or a static assignment that is kept, and cannot be removed by
        /// the write; whether it leaves the label with its asset tells <see cref="SplitNotRemovable"/>.
        /// </summary>
        /// <param name="label">The label as read from Guardicore.</param>
        /// <param name="keep">Members the label is to hold.</param>
        /// <param name="remove">Members the label is no longer to hold.</param>
        /// <param name="replace">True to give the label exactly the members to keep.</param>
        /// <param name="ownsAssignments">True for labels FWO owns (app roles, app zones, network areas): their static asset assignments are removed.</param>
        public static GuardicoreLabelUpdate PlanUpdate(JsonNode label, List<IpInterval> keep, List<IpInterval> remove, bool replace, bool ownsAssignments)
        {
            List<GuardicoreCriterion> current = ReadCriteria(label);
            List<GuardicoreCriterion>? target = TargetIpCriteria(current, keep, remove, replace);
            bool removesStaticAssignments = ownsAssignments && StaticAssignmentsOf(label).Any();
            List<IpInterval> notRemovable = removesStaticAssignments ? [] : NotHeldByIpCriteria(current, keep, remove);
            List<GuardicoreCriterion> ipCriteria = target ?? [.. ManagedCriteria(current).Select(entry => entry.Criterion)];
            return new GuardicoreLabelUpdate(ipCriteria, target != null, removesStaticAssignments, notRemovable);
        }

        /// <summary>
        /// Splits the addresses a label write could not remove by the assets that hold them. They are in the label as the
        /// import shows it because an asset carrying the label holds them, so they leave the label with their asset unless
        /// the asset still carries it after the write: through an address that an IP criterion written with the label holds,
        /// or through a static assignment that is kept. A label with a dynamic criterion that is no IP criterion with an
        /// address (e.g. on the asset name) may hold any asset, so all assets holding these addresses keep it. An address no
        /// asset holds leaves the label, as nothing holds it there any more.
        /// </summary>
        /// <param name="label">The label as read from Guardicore.</param>
        /// <param name="update">The update written to the label.</param>
        /// <param name="assets">The assets of the firewall, without deleted ones.</param>
        public static GuardicoreNotRemovableSplit SplitNotRemovable(JsonNode label, GuardicoreLabelUpdate update, IEnumerable<LabelAsset> assets)
        {
            ArgumentNullException.ThrowIfNull(update);
            ArgumentNullException.ThrowIfNull(assets);
            IpAddressSet notRemovable = IpAddressSet.Of(update.NotRemovable);
            IpAddressSet writtenAddresses = WrittenIpAddresses(label, update);
            HashSet<string> assignedAssetIds = update.RemovesStaticAssignments ? [] : [.. StaticAssignedAssetIds(label)];
            bool holdsOtherAssets = ReadCriteria(label).Exists(criterion => !IsIpAddressCriterion(criterion, out _));

            IpAddressSet keptAddresses = new();
            SortedSet<string> keepingAssets = new(StringComparer.Ordinal);
            SortedSet<string> leavingAssets = new(StringComparer.Ordinal);
            foreach (LabelAsset asset in assets.Where(asset => asset.Addresses.Exists(notRemovable.Overlaps)))
            {
                bool keepsLabel = holdsOtherAssets || assignedAssetIds.Contains(asset.Id) || asset.Addresses.Exists(writtenAddresses.Overlaps);
                if (keepsLabel)
                {
                    keptAddresses.Add(IpAddressSet.Of(asset.Addresses));
                }
                (keepsLabel ? keepingAssets : leavingAssets).Add(asset.Name.Length > 0 ? asset.Name : asset.Id);
            }
            IpAddressSet leaving = notRemovable.Copy();
            leaving.Remove(keptAddresses);
            IpAddressSet kept = notRemovable.Copy();
            kept.Remove(leaving);
            return new GuardicoreNotRemovableSplit([.. kept.Intervals], [.. keepingAssets], [.. leaving.Intervals], [.. leavingAssets]);
        }

        /// <summary>The addresses of the IP criteria a label has after the update: the written ones and the read-only ones of Guardicore.</summary>
        private static IpAddressSet WrittenIpAddresses(JsonNode label, GuardicoreLabelUpdate update)
        {
            IpAddressSet addresses = new();
            IEnumerable<GuardicoreCriterion> readOnlyCriteria = ReadCriteria(label).Where(criterion => criterion.ReadOnly);
            foreach (GuardicoreCriterion criterion in update.IpCriteria.Concat(readOnlyCriteria))
            {
                if (IsIpAddressCriterion(criterion, out IpInterval interval))
                {
                    addresses.Add(interval);
                }
            }
            return addresses;
        }

        /// <summary>The ids of the assets a label is assigned to statically (field id EQUALS asset id).</summary>
        private static IEnumerable<string> StaticAssignedAssetIds(JsonNode label) =>
            StaticAssignmentsOf(label).Select(ToCriterion)
                .Where(assignment => assignment.Field == kAssetIdField && assignment.Op == kEqualsOp)
                .Select(assignment => assignment.Argument);

        /// <summary>
        /// Returns the body of the bulk update that replaces the criteria of a label: its criteria that FWO does not
        /// manage and its static asset assignments, written back unchanged, followed by the given IP criteria.
        /// </summary>
        /// <param name="key">Label key.</param>
        /// <param name="value">Label value.</param>
        /// <param name="label">The label as read from Guardicore.</param>
        /// <param name="ipCriteria">The IP criteria the label is to have.</param>
        /// <param name="keepStaticAssignments">False to leave out the static asset assignments, which removes them.</param>
        public static string UpdateJson(string key, string value, JsonNode label, IEnumerable<GuardicoreCriterion> ipCriteria, bool keepStaticAssignments = true)
        {
            JsonArray criteria = [];
            foreach (JsonObject criterion in CriteriaOf(label).Where(criterion => !IsManaged(ToCriterion(criterion), out _)))
            {
                criteria.Add(Writable(criterion));
            }
            if (keepStaticAssignments)
            {
                foreach (JsonObject assignment in StaticAssignmentsOf(label))
                {
                    criteria.Add(Writable(assignment));
                }
            }
            foreach (GuardicoreCriterion criterion in ipCriteria)
            {
                criteria.Add(ToJson(criterion));
            }
            JsonObject update = new() { ["key"] = key, ["value"] = value, ["criteria"] = criteria };
            JsonArray body = [update];
            return body.ToJsonString();
        }

        /// <summary>
        /// Whether a label FWO assigns to assets (an App label) already is as requested: statically assigned to exactly the
        /// given assets, without other static assignments and without IP criteria FWO manages.
        /// </summary>
        /// <param name="label">The label as read from Guardicore.</param>
        /// <param name="assetIds">Ids of the assets the label is to be assigned to.</param>
        public static bool HasExactlyAssets(JsonNode label, IReadOnlyCollection<string> assetIds)
        {
            List<GuardicoreCriterion> assignments = [.. StaticAssignmentsOf(label).Select(ToCriterion)];
            bool onlyAssetIds = assignments.TrueForAll(assignment => assignment.Field == kAssetIdField && assignment.Op == kEqualsOp);
            HashSet<string> assigned = [.. assignments.Select(assignment => assignment.Argument)];
            return onlyAssetIds && assigned.Count == assignments.Count && assigned.SetEquals(assetIds) && ManagedCriteria(ReadCriteria(label)).Count == 0;
        }

        /// <summary>
        /// Returns the body of the bulk write that assigns a label statically to exactly the given assets: its criteria FWO
        /// does not manage are written back unchanged, its IP criteria and former static assignments are left out, and each
        /// asset gets a static assignment (field id EQUALS asset id).
        /// </summary>
        /// <param name="key">Label key.</param>
        /// <param name="value">Label value.</param>
        /// <param name="label">The label as read from Guardicore, null for a label to create.</param>
        /// <param name="assetIds">Ids of the assets the label is to be assigned to.</param>
        public static string AssetAssignmentJson(string key, string value, JsonNode? label, IEnumerable<string> assetIds)
        {
            JsonArray criteria = [];
            foreach (JsonObject criterion in CriteriaOf(label).Where(criterion => !IsManaged(ToCriterion(criterion), out _)))
            {
                criteria.Add(Writable(criterion));
            }
            foreach (string assetId in assetIds)
            {
                criteria.Add(ToJson(new GuardicoreCriterion(kAssetIdField, kEqualsOp, assetId)));
            }
            JsonObject assignment = new() { ["key"] = key, ["value"] = value, ["criteria"] = criteria };
            JsonArray body = [assignment];
            return body.ToJsonString();
        }

        /// <summary>
        /// Returns the criteria lists of a label that hold fewer criteria than their counter names (e.g. dynamic_criteria
        /// and dynamic_criteria_counter), i.e. that the label list cut off. A list without a numeric counter counts as
        /// complete.
        /// </summary>
        /// <param name="label">The label as read from Guardicore.</param>
        public static List<GuardicoreCriteriaCount> IncompleteCriteria(JsonNode? label)
        {
            List<GuardicoreCriteriaCount> incomplete = [];
            foreach (string list in WrittenCriteriaLists)
            {
                int read = label?[list] is JsonArray criteria ? criteria.Count : 0;
                if (label?[list + kCounterSuffix] is JsonValue counter && counter.TryGetValue(out int counted) && read < counted)
                {
                    incomplete.Add(new GuardicoreCriteriaCount(list, read, counted));
                }
            }
            return incomplete;
        }

        /// <summary>
        /// Whether a dynamic criterion of a label has compound criteria. The label write of API v4 rejects them (400
        /// "Unknown field"), and leaving them out would delete them, as the write replaces all criteria of the label, so such
        /// a label cannot be written. Compound criteria only come from the Centra UI or older API versions.
        /// </summary>
        /// <param name="label">The label as read from Guardicore.</param>
        public static bool HasCompoundCriteria(JsonNode? label) =>
            CriteriaOf(label).Any(criterion => criterion[kCompoundCriteria] switch
            {
                JsonArray compound => compound.Count > 0,
                JsonObject compound => compound.Count > 0,
                _ => false
            });

        /// <summary>
        /// Reads the dynamic criteria of a label from its JSON ("dynamic_criteria": [{field, op, argument, read_only}]).
        /// </summary>
        public static List<GuardicoreCriterion> ReadCriteria(JsonNode? label) => [.. CriteriaOf(label).Select(ToCriterion)];

        /// <summary>Returns the text of a JSON string or number; empty for anything else.</summary>
        public static string Text(JsonNode? node)
        {
            if (node is not JsonValue value)
            {
                return "";
            }
            return value.TryGetValue(out string? text) ? text : node.ToJsonString();
        }

        private static IEnumerable<JsonObject> CriteriaOf(JsonNode? label) =>
            label?["dynamic_criteria"] is JsonArray criteria ? criteria.OfType<JsonObject>() : [];

        /// <summary>The static asset assignments of a label ("static_criteria": field id EQUALS asset id).</summary>
        private static IEnumerable<JsonObject> StaticAssignmentsOf(JsonNode? label) =>
            label?["static_criteria"] is JsonArray assignments ? assignments.OfType<JsonObject>() : [];

        /// <summary>The addresses to remove that are not kept and that no IP criterion FWO manages holds.</summary>
        private static List<IpInterval> NotHeldByIpCriteria(IReadOnlyList<GuardicoreCriterion> current, List<IpInterval> keep, List<IpInterval> remove)
        {
            IpAddressSet notHeld = IpAddressSet.Of(remove);
            notHeld.Remove(IpAddressSet.Of(keep));
            notHeld.Remove(IpAddressSet.Of(ManagedCriteria(current).Select(entry => entry.Interval)));
            return [.. notHeld.Intervals];
        }

        private static GuardicoreCriterion ToCriterion(JsonObject criterion) => new(Text(criterion["field"]), Text(criterion["op"]),
            Text(criterion["argument"]), criterion["read_only"] is JsonValue readOnly && readOnly.TryGetValue(out bool isReadOnly) && isReadOnly);

        private static JsonObject ToJson(GuardicoreCriterion criterion) =>
            new() { ["field"] = criterion.Field, ["op"] = criterion.Op, ["argument"] = criterion.Argument };

        /// <exception cref="FirewallWriteException">Thrown for a criterion with compound criteria, which cannot be written (see <see cref="HasCompoundCriteria"/>).</exception>
        private static JsonObject Writable(JsonObject criterion)
        {
            if (criterion[kCompoundCriteria] is JsonArray { Count: > 0 } or JsonObject { Count: > 0 })
            {
                throw new FirewallWriteException(FirewallWriteErrorKind.Unsupported, "A criterion of the label has compound criteria, which the Guardicore API v4 cannot write.");
            }
            JsonObject writable = [];
            foreach (string property in WritableProperties.Where(criterion.ContainsKey))
            {
                writable[property] = criterion[property]?.DeepClone();
            }
            return writable;
        }

        /// <summary>Whether FWO manages a criterion: an IP criterion that is not read-only and whose argument is an address.</summary>
        private static bool IsManaged(GuardicoreCriterion criterion, out IpInterval interval)
        {
            interval = default;
            return !criterion.ReadOnly && IsIpAddressCriterion(criterion, out interval);
        }

        /// <summary>Whether a criterion is an IP criterion whose argument is an address, read-only or not.</summary>
        private static bool IsIpAddressCriterion(GuardicoreCriterion criterion, out IpInterval interval)
        {
            interval = default;
            return criterion.Field == kIpField && IpOperators.Contains(criterion.Op) && IpAddressSet.TryParseInterval(criterion.Argument, out interval);
        }

        private static List<(GuardicoreCriterion Criterion, IpInterval Interval)> ManagedCriteria(IReadOnlyList<GuardicoreCriterion> current)
        {
            List<(GuardicoreCriterion, IpInterval)> managed = [];
            foreach (GuardicoreCriterion criterion in current)
            {
                if (IsManaged(criterion, out IpInterval interval))
                {
                    managed.Add((criterion, interval));
                }
            }
            return managed;
        }
    }
}
