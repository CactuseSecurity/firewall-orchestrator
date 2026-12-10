using System.Collections.ObjectModel;
using FWO.Data;
using FWO.Data.RulePositioning;

namespace FWO.Services.RulePositioning.CheckPoint;

/// <summary>
/// Immutable Check Point interpretation of a normalized rulebase graph.
/// </summary>
internal sealed class CheckPointGraphStructure
{
    /// <summary>Gets all interpreted selectable layers.</summary>
    internal IReadOnlyList<CheckPointLayerStructure> Layers { get; }
    /// <summary>Gets the unique initial layer.</summary>
    internal CheckPointLayerStructure InitialLayer { get; }

    /// <summary>Creates an immutable interpreted graph.</summary>
    private CheckPointGraphStructure(
        IEnumerable<CheckPointLayerStructure> layers,
        CheckPointLayerStructure initialLayer)
    {
        Layers = new ReadOnlyCollection<CheckPointLayerStructure>(layers.ToList());
        InitialLayer = initialLayer;
    }

    /// <summary>
    /// Interprets Check Point layer, section, and inline relationships without performing I/O.
    /// </summary>
    internal static bool TryCreate(
        RulebaseGraphSnapshot snapshot,
        out CheckPointGraphStructure? structure)
    {
        structure = null;
        GraphInterpreter interpreter = new(snapshot);
        if (!interpreter.TryBuild(out List<CheckPointLayerStructure> layers, out CheckPointLayerStructure? initialLayer) ||
            initialLayer == null)
        {
            return false;
        }
        structure = new CheckPointGraphStructure(layers, initialLayer);
        return true;
    }

    /// <summary>Builds the interpreted graph while enforcing structural invariants.</summary>
    private sealed class GraphInterpreter
    {
        /// <summary>A selectable layer and the global policy flag of its incoming link.</summary>
        private readonly record struct LayerTarget(long RulebaseId, bool IsGlobal)
        {
            /// <summary>Reads the target and its provenance from the same relationship.</summary>
            internal static LayerTarget FromLink(RulebaseGraphLink link) => new(link.TargetRulebaseId, link.IsGlobal);
        }

        private readonly RulebaseGraphSnapshot snapshot;
        private readonly Dictionary<long, RulebaseGraphNode> rulebasesById;
        private readonly ILookup<long?, RulebaseGraphLink> linksBySource;
        private readonly HashSet<long> policyIds;
        private readonly Dictionary<long, RulebaseGraphLink> inlineLinksByRuleId;
        private readonly bool hasValidInlineLinks;
        private readonly List<CheckPointLayerStructure> layers = [];
        private readonly HashSet<long> interpretedRulebaseIds = [];

        /// <summary>Creates an interpreter for one immutable graph snapshot.</summary>
        internal GraphInterpreter(RulebaseGraphSnapshot snapshot)
        {
            this.snapshot = snapshot;
            rulebasesById = snapshot.Rulebases.ToDictionary(rulebase => rulebase.Id);
            linksBySource = snapshot.Links.ToLookup(link => link.SourceRulebaseId);
            policyIds = snapshot.Links.Where(link => link.LinkType == RulebaseLinkTypes.Policy)
                .Select(link => link.TargetRulebaseId).ToHashSet();
            (inlineLinksByRuleId, hasValidInlineLinks) = BuildInlineLinkLookup(snapshot.Links);
        }

        /// <summary>
        /// Builds the unique selectable layer graph from its initial relationship.
        /// </summary>
        internal bool TryBuild(
            out List<CheckPointLayerStructure> interpretedLayers,
            out CheckPointLayerStructure? initialLayer)
        {
            interpretedLayers = layers;
            initialLayer = null;
            if (!hasValidInlineLinks || !HasUnambiguousSuccessors(snapshot.Links))
            {
                return false;
            }
            if (!TryResolveInitialLayer(out LayerTarget initialTarget))
            {
                return false;
            }
            return TryAddLayers(initialTarget, out initialLayer);
        }

        /// <summary>Resolves the first selectable layer from the unique initial relationship.</summary>
        private bool TryResolveInitialLayer(out LayerTarget initialTarget)
        {
            initialTarget = default;
            List<RulebaseGraphLink> initialLinks = snapshot.Links.Where(link => link.IsInitial).ToList();
            if (initialLinks.Count != 1 || initialLinks[0].IsSection ||
                initialLinks[0].LinkType == RulebaseLinkTypes.Inline)
            {
                return false;
            }

            return TryResolveLayer(initialLinks[0], out initialTarget);
        }

        /// <summary>A policy is a wrapper. Its single successor supplies the selectable layer and its provenance.</summary>
        private bool TryResolveLayer(RulebaseGraphLink link, out LayerTarget target)
        {
            target = LayerTarget.FromLink(link);
            if (policyIds.Contains(target.RulebaseId))
            {
                RulebaseGraphLink? successor = GetUniqueOrderedSuccessor(target.RulebaseId);
                if (successor == null || policyIds.Contains(successor.TargetRulebaseId))
                {
                    return false;
                }
                target = LayerTarget.FromLink(successor);
            }
            return true;
        }

        /// <summary>
        /// Traverses each selectable layer once, including inline targets and local layers entered from global content.
        /// Repeated nodes and cycles are rejected when creating the layer or its contents.
        /// </summary>
        private bool TryAddLayers(LayerTarget initial, out CheckPointLayerStructure? initialLayer)
        {
            initialLayer = null;
            Stack<LayerTarget> pending = new();
            pending.Push(initial);
            while (pending.TryPop(out LayerTarget target))
            {
                List<RulebaseGraphLink> successors = [];
                if (!TryCreateLayer(target, successors, out CheckPointLayerStructure? layer))
                {
                    return false;
                }
                initialLayer ??= layer;
                RulebaseGraphLink? successor = GetUniqueOrderedSuccessor(target.RulebaseId);
                if (successor != null)
                {
                    successors.Add(successor);
                }
                for (int index = successors.Count - 1; index >= 0; index--)
                {
                    if (!TryResolveLayer(successors[index], out LayerTarget next))
                    {
                        return false;
                    }
                    pending.Push(next);
                }
                foreach (RulebaseGraphRule rule in layer!.OrderedRules.Reverse())
                {
                    if (inlineLinksByRuleId.TryGetValue(rule.Id, out RulebaseGraphLink? inline))
                    {
                        pending.Push(LayerTarget.FromLink(inline));
                    }
                }
            }
            return true;
        }

        /// <summary>Validates and adds one layer without traversing its inline successors.</summary>
        private bool TryCreateLayer(LayerTarget target, List<RulebaseGraphLink> domainLinks, out CheckPointLayerStructure? layer)
        {
            layer = null;
            if (!interpretedRulebaseIds.Add(target.RulebaseId) ||
                !rulebasesById.TryGetValue(target.RulebaseId, out RulebaseGraphNode? node) ||
                !TryBuildSections(target, domainLinks, out List<CheckPointSectionStructure> sections))
            {
                return false;
            }

            layer = new CheckPointLayerStructure(node, sections, target.IsGlobal);
            layers.Add(layer);
            return true;
        }

        /// <summary>
        /// Follows the layer's content chain. A standalone global placeholder carries its domain transition without
        /// becoming a selectable section, and the next section can follow that placeholder.
        /// </summary>
        private bool TryBuildSections(
            LayerTarget layer,
            List<RulebaseGraphLink> domainLinks,
            out List<CheckPointSectionStructure> sections)
        {
            sections = [];
            long currentRulebaseId = layer.RulebaseId;
            while (true)
            {
                RulebaseGraphLink? successor = linksBySource[currentRulebaseId].SingleOrDefault(IsContentLink);
                if (successor == null)
                {
                    return true;
                }
                currentRulebaseId = successor.TargetRulebaseId;
                if (!interpretedRulebaseIds.Add(currentRulebaseId) || successor.IsGlobal && !layer.IsGlobal ||
                    !rulebasesById.TryGetValue(currentRulebaseId, out RulebaseGraphNode? sectionNode))
                {
                    return false;
                }
                if (successor.IsSection)
                {
                    sections.Add(new CheckPointSectionStructure(sectionNode));
                }
                RulebaseGraphLink? domain = linksBySource[currentRulebaseId]
                    .SingleOrDefault(link => !link.IsSection && link.LinkType == RulebaseLinkTypes.Domain);
                if (domain != null)
                {
                    if (!layer.IsGlobal || domain.IsGlobal || domain.IsInitial || domain.SourceRuleId.HasValue)
                    {
                        return false;
                    }
                    domainLinks.Add(domain);
                }
            }
        }

        /// <summary>
        /// Returns the already-validated single ordered or domain successor.
        /// </summary>
        private RulebaseGraphLink? GetUniqueOrderedSuccessor(long sourceRulebaseId)
        {
            return linksBySource[sourceRulebaseId].SingleOrDefault(link =>
                !link.IsSection &&
                (link.LinkType == RulebaseLinkTypes.Ordered || link.LinkType == RulebaseLinkTypes.Domain));
        }

        /// <summary>Sections and standalone global placeholders share the importer's concatenated content chain.</summary>
        private static bool IsContentLink(RulebaseGraphLink link) =>
            link.IsSection || link.LinkType == RulebaseLinkTypes.Concatenated && link.IsGlobal && !link.IsInitial;

        /// <summary>
        /// Creates a rule-to-inline-layer lookup and marks ambiguity with an impossible sentinel entry.
        /// </summary>
        private static (Dictionary<long, RulebaseGraphLink> Links, bool IsValid) BuildInlineLinkLookup(
            IEnumerable<RulebaseGraphLink> links)
        {
            Dictionary<long, RulebaseGraphLink> inlineLinks = [];
            foreach (RulebaseGraphLink link in links.Where(link => link.LinkType == RulebaseLinkTypes.Inline))
            {
                if (!link.SourceRuleId.HasValue || !inlineLinks.TryAdd(link.SourceRuleId.Value, link))
                {
                    return (inlineLinks, false);
                }
            }
            return (inlineLinks, true);
        }

        /// <summary>
        /// Rejects topology that would require choosing one structural successor.
        /// </summary>
        private static bool HasUnambiguousSuccessors(IEnumerable<RulebaseGraphLink> links)
        {
            List<RulebaseGraphLink> graphLinks = links.ToList();
            return !HasInvalidStructuralSource(graphLinks) &&
                !HasAmbiguousOrderedSuccessor(graphLinks) &&
                !HasAmbiguousSectionSuccessor(graphLinks) &&
                !HasAmbiguousInlineLink(graphLinks) &&
                !HasInlineLinkWithoutRule(graphLinks);
        }

        /// <summary>Checks structural links for a missing non-initial source rulebase.</summary>
        private static bool HasInvalidStructuralSource(List<RulebaseGraphLink> links) =>
            links.Any(link =>
                (IsContentLink(link) || link.LinkType == RulebaseLinkTypes.Ordered ||
                    link.LinkType == RulebaseLinkTypes.Domain) &&
                !link.IsInitial && !link.SourceRulebaseId.HasValue);

        /// <summary>Checks for multiple ordered successors of one rulebase.</summary>
        private static bool HasAmbiguousOrderedSuccessor(List<RulebaseGraphLink> links) =>
            links.Where(link => !link.IsSection &&
                    (link.LinkType == RulebaseLinkTypes.Ordered || link.LinkType == RulebaseLinkTypes.Domain))
                .Where(link => link.SourceRulebaseId.HasValue)
                .GroupBy(link => link.SourceRulebaseId)
                .Any(group => group.Count() > 1);

        /// <summary>Checks for multiple section successors of one rulebase.</summary>
        private static bool HasAmbiguousSectionSuccessor(List<RulebaseGraphLink> links) =>
            links.Where(link => IsContentLink(link) && link.SourceRulebaseId.HasValue)
                .GroupBy(link => link.SourceRulebaseId)
                .Any(group => group.Count() > 1);

        /// <summary>Checks for multiple inline targets of one source rule.</summary>
        private static bool HasAmbiguousInlineLink(List<RulebaseGraphLink> links) =>
            links.Where(link => link.LinkType == RulebaseLinkTypes.Inline && link.SourceRuleId.HasValue)
                .GroupBy(link => link.SourceRuleId)
                .Any(group => group.Count() > 1);

        /// <summary>Checks for an inline link without its source rule identity.</summary>
        private static bool HasInlineLinkWithoutRule(List<RulebaseGraphLink> links) =>
            links.Any(link => link.LinkType == RulebaseLinkTypes.Inline && !link.SourceRuleId.HasValue);
    }
}

/// <summary>
/// One selectable Check Point layer and its structural content.
/// </summary>
internal sealed class CheckPointLayerStructure
{
    /// <summary>Gets the normalized rulebase node represented by this layer.</summary>
    internal RulebaseGraphNode Node { get; }
    /// <summary>Gets whether the layer belongs to the Check Point global policy.</summary>
    internal bool IsGlobal { get; }
    /// <summary>Gets direct rules and sections in effective order.</summary>
    internal IReadOnlyList<CheckPointLayerItemStructure> Items { get; }
    /// <summary>Gets sections in their structural chain order.</summary>
    internal IReadOnlyList<CheckPointSectionStructure> Sections { get; }
    /// <summary>Gets all rules flattened in effective order.</summary>
    internal IReadOnlyList<RulebaseGraphRule> OrderedRules { get; }

    /// <summary>Creates an immutable interpreted layer.</summary>
    internal CheckPointLayerStructure(
        RulebaseGraphNode node,
        IEnumerable<CheckPointSectionStructure> sections,
        bool isGlobal)
    {
        Node = node;
        IsGlobal = isGlobal;
        List<CheckPointSectionStructure> copiedSections = sections.ToList();
        Sections = new ReadOnlyCollection<CheckPointSectionStructure>(copiedSections);
        List<CheckPointLayerItemStructure> items = BuildOrderedItems(node.Rules, copiedSections);
        Items = new ReadOnlyCollection<CheckPointLayerItemStructure>(items);
        OrderedRules = new ReadOnlyCollection<RulebaseGraphRule>(
            items.SelectMany(ItemRules).ToList());
    }

    /// <summary>
    /// Merges direct rules and populated sections by native order, then places empty sections by their chain.
    /// </summary>
    private static List<CheckPointLayerItemStructure> BuildOrderedItems(
        IEnumerable<RulebaseGraphRule> directRules,
        List<CheckPointSectionStructure> sections)
    {
        List<CheckPointLayerItemStructure> items = directRules
            .Select(rule => (CheckPointLayerItemStructure)new CheckPointRuleItemStructure(rule))
            .Concat(sections.Where(section => section.Rules.Count > 0))
            .OrderBy(FirstNativeOrder)
            .ThenBy(item => item is CheckPointSectionStructure ? 1 : 0)
            .ToList();

        CheckPointSectionStructure? previousSection = null;
        for (int index = 0; index < sections.Count; index++)
        {
            CheckPointSectionStructure section = sections[index];
            if (section.Rules.Count == 0)
            {
                CheckPointSectionStructure? nextPopulatedSection = sections
                    .Skip(index + 1)
                    .FirstOrDefault(candidate => candidate.Rules.Count > 0);
                InsertEmptySection(items, section, previousSection, nextPopulatedSection);
            }
            previousSection = section;
        }
        return items;
    }

    /// <summary>
    /// Inserts an empty section next to its closest section-chain neighbor.
    /// </summary>
    private static void InsertEmptySection(
        List<CheckPointLayerItemStructure> items,
        CheckPointSectionStructure section,
        CheckPointSectionStructure? previousSection,
        CheckPointSectionStructure? nextPopulatedSection)
    {
        if (nextPopulatedSection != null)
        {
            items.Insert(items.IndexOf(nextPopulatedSection), section);
        }
        else if (previousSection != null)
        {
            items.Insert(items.IndexOf(previousSection) + 1, section);
        }
        else
        {
            items.Add(section);
        }
    }

    /// <summary>
    /// Returns the first native rule order represented by one populated item.
    /// </summary>
    private static double FirstNativeOrder(CheckPointLayerItemStructure item)
    {
        return item switch
        {
            CheckPointRuleItemStructure rule => rule.Rule.NativeOrder,
            CheckPointSectionStructure section => section.Rules[0].NativeOrder,
            _ => double.MaxValue
        };
    }

    /// <summary>
    /// Flattens one layer item without splitting a section's rules.
    /// </summary>
    private static IEnumerable<RulebaseGraphRule> ItemRules(CheckPointLayerItemStructure item)
    {
        return item switch
        {
            CheckPointRuleItemStructure rule => [rule.Rule],
            CheckPointSectionStructure section => section.Rules,
            _ => []
        };
    }
}

/// <summary>
/// Base value for an ordered item inside a Check Point layer.
/// </summary>
internal abstract class CheckPointLayerItemStructure
{
    /// <summary>Prevents construction outside the structural item hierarchy.</summary>
    private protected CheckPointLayerItemStructure()
    { }
}

/// <summary>
/// One direct rule inside a Check Point layer.
/// </summary>
internal sealed class CheckPointRuleItemStructure : CheckPointLayerItemStructure
{
    /// <summary>Gets the direct structural rule.</summary>
    internal RulebaseGraphRule Rule { get; }

    /// <summary>Creates a direct-rule layer item.</summary>
    internal CheckPointRuleItemStructure(RulebaseGraphRule rule)
    {
        Rule = rule;
    }
}

/// <summary>
/// One section rulebase in its owning Check Point layer.
/// </summary>
internal sealed class CheckPointSectionStructure : CheckPointLayerItemStructure
{
    /// <summary>Gets the normalized section rulebase.</summary>
    internal RulebaseGraphNode Node { get; }
    /// <summary>Gets the rules contained in the section.</summary>
    internal IReadOnlyList<RulebaseGraphRule> Rules => Node.Rules;

    /// <summary>Creates a section layer item.</summary>
    internal CheckPointSectionStructure(RulebaseGraphNode node)
    {
        Node = node;
    }
}
