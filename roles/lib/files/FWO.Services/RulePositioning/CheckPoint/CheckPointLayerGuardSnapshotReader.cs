using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Data.RulePositioning;
using FWO.Data.RulePositioning.CheckPoint;
using FWO.Services.RulePositioning;
using NetTools;
using Newtonsoft.Json;
using CheckPointLayerGuardReadResult = FWO.Data.RulePositioning.PositioningResult<
    FWO.Data.RulePositioning.CheckPoint.CheckPointLayerGuardSnapshot,
    FWO.Services.RulePositioning.CheckPoint.CheckPointLayerGuardReadFailureCategory>;

namespace FWO.Services.RulePositioning.CheckPoint;

/// <summary>Reads immutable Check Point inline guard semantics at one fixed import.</summary>
public sealed class CheckPointLayerGuardSnapshotReader(ApiConnection apiConnection)
    : ICheckPointLayerGuardSnapshotReader
{
    private const string kGroupObjectType = "group";
    private const string kOperation = "getCheckPointLayerGuardsAtImport";
    private static readonly IReadOnlyCollection<CheckPointLayerGuard> kNoGuards =
        new List<CheckPointLayerGuard>().AsReadOnly();

    /// <inheritdoc />
    public async Task<CheckPointLayerGuardReadResult> ReadAsync(
        RulebaseGraphSnapshot graph,
        long importId,
        CancellationToken cancellationToken)
    {
        if (graph == null || importId <= 0 || graph.ManagementId <= 0 || graph.GatewayId <= 0)
        {
            return Failure(CheckPointLayerGuardReadFailureCategory.InvalidInput);
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryBuildCandidates(graph, out List<GuardCandidate> candidates))
        {
            return Failure(CheckPointLayerGuardReadFailureCategory.ScopeMismatch);
        }
        if (candidates.Count == 0)
        {
            return Success(graph, importId, kNoGuards);
        }

        List<long> sourceRuleIds = candidates.Select(candidate => candidate.SourceRuleId).Order().ToList();
        List<RuleWire>? rules;
        try
        {
            rules = await apiConnection.SendQueryAsync<List<RuleWire>>(
                RulePositioningQueries.getCheckPointLayerGuardsAtImport,
                new { managementId = graph.ManagementId, sourceRuleIds, importId },
                kOperation).WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return Failure(CheckPointLayerGuardReadFailureCategory.QueryFailed);
        }

        if (!TryMapGuards(
                rules, candidates, graph.ManagementId, importId,
                out List<CheckPointLayerGuard> guards,
                out CheckPointLayerGuardReadFailureCategory failureCategory))
        {
            return Failure(failureCategory);
        }
        return Success(graph, importId, guards);
    }

    /// <summary>Derives one unambiguous candidate per inline source rule and target layer.</summary>
    private static bool TryBuildCandidates(
        RulebaseGraphSnapshot graph,
        out List<GuardCandidate> candidates)
    {
        candidates = [];
        List<RulebaseGraphLink> links = [.. graph.Links.Where(link => link.LinkType == RulebaseLinkTypes.Inline)];
        HashSet<long> initialTargets = [.. graph.Links.Where(link => link.IsInitial)
            .Select(link => link.TargetRulebaseId)];
        if (!HasValidCandidateLinks(links, initialTargets))
        {
            return false;
        }
        foreach (RulebaseGraphLink link in links)
        {
            if (!TryCreateCandidate(graph, link, out GuardCandidate? candidate))
            {
                return false;
            }
            candidates.Add(candidate!);
        }
        return true;
    }

    /// <summary>Checks inline-link identity, scope, and one-to-one cardinality.</summary>
    private static bool HasValidCandidateLinks(
        List<RulebaseGraphLink> links,
        HashSet<long> initialTargets) =>
        links.All(link => link.SourceRuleId.HasValue && link.SourceRulebaseId.HasValue &&
            !link.IsInitial && !link.IsSection && !link.IsGlobal &&
            !initialTargets.Contains(link.TargetRulebaseId)) &&
        links.GroupBy(link => link.SourceRuleId).All(group => group.Count() == 1) &&
        links.GroupBy(link => link.TargetRulebaseId).All(group => group.Count() == 1);

    /// <summary>Maps one validated inline link to a guard query candidate.</summary>
    private static bool TryCreateCandidate(
        RulebaseGraphSnapshot graph,
        RulebaseGraphLink link,
        out GuardCandidate? candidate)
    {
        candidate = null;
        RulebaseGraphNode? source = graph.Rulebases.SingleOrDefault(rulebase =>
            rulebase.Id == link.SourceRulebaseId);
        RulebaseGraphNode? target = graph.Rulebases.SingleOrDefault(rulebase =>
            rulebase.Id == link.TargetRulebaseId);
        if (source == null || target == null || source.Rules.Count(rule => rule.Id == link.SourceRuleId) != 1)
        {
            return false;
        }
        candidate = new GuardCandidate(
            link.SourceRuleId!.Value,
            link.SourceRulebaseId!.Value,
            link.TargetRulebaseId);
        return true;
    }

    /// <summary>Validates exact query cardinality and maps every rule side.</summary>
    private static bool TryMapGuards(
        List<RuleWire>? rules,
        IReadOnlyCollection<GuardCandidate> candidates,
        int managementId,
        long importId,
        out List<CheckPointLayerGuard> guards,
        out CheckPointLayerGuardReadFailureCategory failureCategory)
    {
        guards = [];
        failureCategory = CheckPointLayerGuardReadFailureCategory.InvalidGuardData;
        if (!HasValidGuardRules(rules, candidates.Count))
        {
            return false;
        }
        foreach (GuardCandidate candidate in candidates)
        {
            if (!TryMapGuard(
                    rules!, candidate, managementId, importId,
                    out CheckPointLayerGuard? guard, out bool serviceResolutionFailed))
            {
                if (serviceResolutionFailed)
                {
                    failureCategory = CheckPointLayerGuardReadFailureCategory.ServiceResolutionFailed;
                }
                return false;
            }
            guards.Add(guard!);
        }
        return true;
    }

    /// <summary>Checks guard query count, nullability, and rule identity uniqueness.</summary>
    private static bool HasValidGuardRules(List<RuleWire>? rules, int expectedCount) =>
        rules != null && rules.Count == expectedCount && rules.All(rule => rule != null) &&
        rules.GroupBy(rule => rule.Id).All(group => group.Count() == 1);

    /// <summary>Validates and maps one queried guard rule.</summary>
    private static bool TryMapGuard(
        List<RuleWire> rules,
        GuardCandidate candidate,
        int managementId,
        long importId,
        out CheckPointLayerGuard? guard,
        out bool serviceResolutionFailed)
    {
        guard = null;
        serviceResolutionFailed = false;
        RuleWire? rule = rules.SingleOrDefault(item => item.Id == candidate.SourceRuleId);
        if (rule == null || rule.ManagementId != managementId ||
            rule.RulebaseId != candidate.SourceRulebaseId ||
            !rule.SourceNegated.HasValue || !rule.DestinationNegated.HasValue ||
            !IsHistorical(rule.Created, rule.Removed, importId))
        {
            return false;
        }
        if (!TryMapSide(
                rule.Froms, candidate.SourceRuleId, rule.SourceNegated.Value, true, importId,
                out CheckPointGuardSide? source) ||
            !TryMapSide(
                rule.Tos, candidate.SourceRuleId, rule.DestinationNegated.Value, false, importId,
                out CheckPointGuardSide? destination))
        {
            return false;
        }
        if (!TryMapServices(rule.Services, candidate.SourceRuleId, importId,
                out List<NetworkService> services))
        {
            serviceResolutionFailed = true;
            return false;
        }
        guard = new CheckPointLayerGuard(
            candidate.SourceRuleId,
            candidate.SourceRulebaseId,
            candidate.TargetLayerId,
            source!,
            destination!,
            services);
        return true;
    }

    /// <summary>Maps all active service associations into validated semantic leaves.</summary>
    private static bool TryMapServices(
        List<ServiceAssociationWire>? associations,
        long expectedRuleId,
        long importId,
        out List<NetworkService> services)
    {
        services = [];
        if (associations == null || associations.Count == 0 ||
            associations.Any(association => association == null) ||
            associations.GroupBy(association => association.ServiceId).Any(group => group.Count() != 1))
        {
            return false;
        }
        foreach (ServiceAssociationWire association in associations)
        {
            if (association.RuleId != expectedRuleId || association.ServiceId is not > 0 ||
                association.Negated != false ||
                !IsHistorical(association.Created, association.Removed, importId) ||
                association.Service?.Id != association.ServiceId ||
                !TryMapService(association.Service, importId, services))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Maps one direct service or the flattened leaf services of one group.</summary>
    private static bool TryMapService(
        ServiceWire? service,
        long importId,
        List<NetworkService> services)
    {
        if (!IsValidServiceIdentity(service, importId))
        {
            return false;
        }
        if (string.Equals(service!.Type?.Name, kGroupObjectType, StringComparison.OrdinalIgnoreCase))
        {
            return TryMapServiceGroup(service, importId, services);
        }
        if (!TryCreateService(service, out NetworkService? leaf))
        {
            return false;
        }
        services.Add(leaf!);
        return true;
    }

    /// <summary>Maps flattened group rows after proving they form the complete imported member closure.</summary>
    private static bool TryMapServiceGroup(
        ServiceWire group,
        long importId,
        List<NetworkService> services)
    {
        if (group.Flats == null || group.Flats.Any(flat => flat == null) ||
            group.Flats.GroupBy(flat => flat.MemberId)
            .Any(members => members.Count() != 1))
        {
            return false;
        }
        foreach (ServiceFlatWire flat in group.Flats!)
        {
            if (!IsValidServiceFlat(flat, group.Id!.Value, importId))
            {
                return false;
            }
        }
        if (!HasCompleteServiceGroupClosure(group))
        {
            return false;
        }
        foreach (ServiceFlatWire flat in group.Flats)
        {
            if (flat.MemberId == group.Id || string.Equals(
                    flat.Service!.Type?.Name, kGroupObjectType, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (!TryCreateService(flat.Service, out NetworkService? leaf))
            {
                return false;
            }
            services.Add(leaf!);
        }
        return true;
    }

    /// <summary>Checks raw direct member references against the complete flattened transitive closure.</summary>
    private static bool HasCompleteServiceGroupClosure(ServiceWire group)
    {
        if (string.IsNullOrWhiteSpace(group.Uid) ||
            group.Flats!.Count(flat => flat.MemberId == group.Id) != 1)
        {
            return false;
        }
        Dictionary<string, ServiceWire> servicesByUid = new(StringComparer.Ordinal);
        foreach (ServiceFlatWire flat in group.Flats!)
        {
            ServiceWire service = flat.Service!;
            if (string.IsNullOrWhiteSpace(service.Uid) || !servicesByUid.TryAdd(service.Uid.Trim(), service))
            {
                return false;
            }
        }
        string groupUid = group.Uid.Trim();
        if (!servicesByUid.TryGetValue(groupUid, out ServiceWire? self) || self.Id != group.Id ||
            !EquivalentMemberReferences(group.MemberRefs, self.MemberRefs))
        {
            return false;
        }
        servicesByUid[groupUid] = group;
        HashSet<string> reachable = new(StringComparer.Ordinal);
        return TryCollectServiceClosure(groupUid, servicesByUid, reachable, []) &&
            reachable.Count == servicesByUid.Count;
    }

    /// <summary>Collects the complete acyclic service-group closure from the flattened import rows.</summary>
    private static bool TryCollectServiceClosure(
        string uid,
        IReadOnlyDictionary<string, ServiceWire> servicesByUid,
        HashSet<string> reachable,
        HashSet<string> path)
    {
        if (!servicesByUid.TryGetValue(uid, out ServiceWire? service) || !path.Add(uid))
        {
            return false;
        }
        if (!reachable.Add(uid))
        {
            path.Remove(uid);
            return true;
        }
        if (string.Equals(service.Type?.Name, kGroupObjectType, StringComparison.OrdinalIgnoreCase) &&
            (!TryParseMemberReferences(service.MemberRefs, out List<string> members) ||
                members.Any(member => !TryCollectServiceClosure(member, servicesByUid, reachable, path))))
        {
            return false;
        }
        path.Remove(uid);
        return true;
    }

    /// <summary>Checks whether two serialized member-reference lists have the same normalized order.</summary>
    private static bool EquivalentMemberReferences(string? left, string? right) =>
        TryParseMemberReferences(left, out List<string> leftMembers) &&
        TryParseMemberReferences(right, out List<string> rightMembers) &&
        leftMembers.SequenceEqual(rightMembers, StringComparer.Ordinal);

    /// <summary>Parses a pipe-delimited member-reference list and rejects empty references.</summary>
    private static bool TryParseMemberReferences(string? value, out List<string> members)
    {
        members = [];
        if (string.IsNullOrWhiteSpace(value))
        {
            return true;
        }
        members = [.. value.Split('|').Select(member => member.Trim())];
        return members.All(member => member.Length > 0);
    }

    /// <summary>Checks one flattened service row against its parent and fixed import.</summary>
    private static bool IsValidServiceFlat(ServiceFlatWire flat, long groupId, long importId) =>
        flat.GroupId == groupId && flat.MemberId is > 0 && flat.Negated == false &&
        IsHistorical(flat.Created, flat.Removed, importId) &&
        flat.Service?.Id == flat.MemberId && IsValidServiceIdentity(flat.Service, importId);

    /// <summary>Checks imported service identity and fixed-import visibility.</summary>
    private static bool IsValidServiceIdentity(ServiceWire? service, long importId) =>
        service?.Id is > 0 && IsHistorical(service.Created, service.Removed, importId);

    /// <summary>Creates one semantic leaf and validates its protocol and normalized port range.</summary>
    private static bool TryCreateService(ServiceWire service, out NetworkService? result)
    {
        result = new NetworkService
        {
            Id = service.Id!.Value,
            Uid = service.Uid ?? string.Empty,
            Name = service.Name ?? string.Empty,
            ProtoId = service.ProtocolId,
            DestinationPort = service.Port,
            DestinationPortEnd = service.PortEnd
        };
        if (!PositioningServiceSemantics.IsValid(result))
        {
            result = null;
            return false;
        }
        return true;
    }

    /// <summary>Maps one side while checking duplicated negation and association history.</summary>
    private static bool TryMapSide(
        List<AssociationWire>? associations,
        long expectedRuleId,
        bool sideNegated,
        bool sourceSide,
        long importId,
        out CheckPointGuardSide? side)
    {
        side = null;
        if (associations == null || associations.Any(association => association == null) ||
            associations.GroupBy(association => association.ObjectId).Any(group => group.Count() != 1))
        {
            return false;
        }
        List<CheckPointGuardAddressTerm> terms = [];
        foreach (AssociationWire association in associations)
        {
            long? created = sourceSide ? association.SourceCreated : association.DestinationCreated;
            if (association.RuleId != expectedRuleId || association.ObjectId is not > 0 ||
                association.Negated != sideNegated || !IsHistorical(created, association.Removed, importId) ||
                association.Object?.Id != association.ObjectId ||
                !TryMapTerm(association.Object, importId, out CheckPointGuardAddressTerm? term))
            {
                return false;
            }
            terms.Add(term!);
        }
        side = new CheckPointGuardSide(sideNegated, terms);
        return true;
    }

    /// <summary>Preserves one independent term per top-level object association.</summary>
    private static bool TryMapTerm(
        ObjectWire? topLevel,
        long importId,
        out CheckPointGuardAddressTerm? term)
    {
        term = null;
        if (!IsValidObject(topLevel, importId))
        {
            return false;
        }
        List<IPAddressRange> included = [];
        List<IPAddressRange> excluded = [];
        bool unresolvedIncluded = false;
        bool unresolvedExcluded = false;
        if (HasAddress(topLevel!))
        {
            if (!TryAddDirectAddress(topLevel!, included))
            {
                return false;
            }
        }
        else if (!TryMapGroupMembers(
            topLevel!,
            importId,
            included,
            excluded,
            out unresolvedIncluded,
            out unresolvedExcluded))
        {
            return false;
        }
        term = new CheckPointGuardAddressTerm(
            included,
            excluded,
            unresolvedIncluded,
            unresolvedExcluded);
        return true;
    }

    /// <summary>Adds one direct object address to the included ranges.</summary>
    private static bool TryAddDirectAddress(ObjectWire directObject, List<IPAddressRange> included)
    {
        if (!TryParseRange(directObject.Ip, directObject.IpEnd, out IPAddressRange? range))
        {
            return false;
        }
        included.Add(range!);
        return true;
    }

    /// <summary>Maps flattened group members while preserving unresolved positive and negative terms.</summary>
    private static bool TryMapGroupMembers(
        ObjectWire group,
        long importId,
        List<IPAddressRange> included,
        List<IPAddressRange> excluded,
        out bool unresolvedIncluded,
        out bool unresolvedExcluded)
    {
        unresolvedIncluded = false;
        unresolvedExcluded = false;
        if (group.Flats == null || group.Flats.GroupBy(flat => flat.MemberId).Any(members => members.Count() != 1))
        {
            return false;
        }

        foreach (FlatWire flat in group.Flats)
        {
            if (!TryMapFlat(
                    flat, group.Id!.Value, importId, included, excluded,
                    ref unresolvedIncluded, ref unresolvedExcluded))
            {
                return false;
            }
        }

        if (included.Count == 0 && excluded.Count == 0 && !unresolvedIncluded && !unresolvedExcluded)
        {
            unresolvedIncluded = true;
        }
        return true;
    }

    /// <summary>Maps one flattened group row into address or unresolved-term state.</summary>
    private static bool TryMapFlat(
        FlatWire flat,
        long groupId,
        long importId,
        List<IPAddressRange> included,
        List<IPAddressRange> excluded,
        ref bool unresolvedIncluded,
        ref bool unresolvedExcluded)
    {
        if (!IsValidFlat(flat, groupId, importId))
        {
            return false;
        }
        if (IsStructuralGroupRow(flat, groupId))
        {
            return true;
        }
        if (!HasAddress(flat.Object!))
        {
            unresolvedIncluded |= !flat.Negated!.Value;
            unresolvedExcluded |= flat.Negated.Value;
            return true;
        }
        if (!TryParseRange(flat.Object!.Ip, flat.Object.IpEnd, out IPAddressRange? range))
        {
            return false;
        }
        (flat.Negated!.Value ? excluded : included).Add(range!);
        return true;
    }

    /// <summary>Returns whether a flattened member represents group structure rather than an address leaf.</summary>
    private static bool IsStructuralGroupRow(FlatWire flat, long groupId)
    {
        return flat.MemberId == groupId || flat.Object!.Type?.Name == kGroupObjectType;
    }

    /// <summary>Validates one flattened member against its group and fixed import.</summary>
    private static bool IsValidFlat(FlatWire flat, long groupId, long importId)
    {
        return IsHistorical(flat.Created, flat.Removed, importId) &&
            flat.GroupId == groupId && flat.Negated.HasValue &&
            flat.MemberId is > 0 && flat.Object?.Id == flat.MemberId &&
            IsValidObject(flat.Object, importId);
    }

    /// <summary>Parses normalized IP/end data without crossing address families.</summary>
    private static bool TryParseRange(string? start, string? end, out IPAddressRange? range)
    {
        return IpOperations.TryParseIPRange(start?.Trim(), end?.Trim(), out range);
    }

    /// <summary>Checks whether an imported object contains address data.</summary>
    private static bool HasAddress(ObjectWire value) =>
        !string.IsNullOrWhiteSpace(value.Ip) || !string.IsNullOrWhiteSpace(value.IpEnd);

    /// <summary>Checks imported object identity and fixed-import visibility.</summary>
    private static bool IsValidObject(ObjectWire? value, long importId) =>
        value?.Id is > 0 && IsHistorical(value.Created, value.Removed, importId) &&
        (string.IsNullOrWhiteSpace(value.IpEnd) || !string.IsNullOrWhiteSpace(value.Ip));

    /// <summary>Applies the fixed-import half-open historical interval.</summary>
    private static bool IsHistorical(long? created, long? removed, long importId) =>
        created is > 0 && created <= importId && (!removed.HasValue || removed > importId);

    /// <summary>Creates a successful immutable guard snapshot result.</summary>
    private static CheckPointLayerGuardReadResult Success(
        RulebaseGraphSnapshot graph,
        long importId,
        IReadOnlyCollection<CheckPointLayerGuard> guards) =>
        CheckPointLayerGuardReadResult.Success(
            new CheckPointLayerGuardSnapshot(graph.ManagementId, graph.GatewayId, importId, guards));

    /// <summary>Creates one category-only guard read failure.</summary>
    private static CheckPointLayerGuardReadResult Failure(CheckPointLayerGuardReadFailureCategory category) =>
        CheckPointLayerGuardReadResult.Failure(category);

    /// <summary>Identities required to query and map one inline-layer guard.</summary>
    private sealed record GuardCandidate(long SourceRuleId, long SourceRulebaseId, long TargetLayerId);

    /// <summary>GraphQL shape for one guard rule.</summary>
    private sealed class RuleWire
    {
        [JsonProperty("rule_id")] public long? Id { get; set; }
        [JsonProperty("mgm_id")] public int? ManagementId { get; set; }
        [JsonProperty("rulebase_id")] public long? RulebaseId { get; set; }
        [JsonProperty("rule_create")] public long? Created { get; set; }
        [JsonProperty("removed")] public long? Removed { get; set; }
        [JsonProperty("rule_src_neg")] public bool? SourceNegated { get; set; }
        [JsonProperty("rule_dst_neg")] public bool? DestinationNegated { get; set; }
        [JsonProperty("rule_services")] public List<ServiceAssociationWire>? Services { get; set; }
        [JsonProperty("rule_froms")] public List<AssociationWire>? Froms { get; set; }
        [JsonProperty("rule_tos")] public List<AssociationWire>? Tos { get; set; }
    }

    /// <summary>GraphQL shape for one rule-to-service association.</summary>
    private sealed class ServiceAssociationWire
    {
        [JsonProperty("rule_id")] public long? RuleId { get; set; }
        [JsonProperty("svc_id")] public long? ServiceId { get; set; }
        [JsonProperty("negated")] public bool? Negated { get; set; }
        [JsonProperty("rs_create")] public long? Created { get; set; }
        [JsonProperty("removed")] public long? Removed { get; set; }
        [JsonProperty("service")] public ServiceWire? Service { get; set; }
    }

    /// <summary>GraphQL shape for an imported service or service group.</summary>
    private sealed class ServiceWire
    {
        [JsonProperty("svc_id")] public long? Id { get; set; }
        [JsonProperty("svc_uid")] public string? Uid { get; set; }
        [JsonProperty("svc_name")] public string? Name { get; set; }
        [JsonProperty("svc_port")] public int? Port { get; set; }
        [JsonProperty("svc_port_end")] public int? PortEnd { get; set; }
        [JsonProperty("ip_proto_id")] public int? ProtocolId { get; set; }
        [JsonProperty("svc_member_refs")] public string? MemberRefs { get; set; }
        [JsonProperty("svc_create")] public long? Created { get; set; }
        [JsonProperty("removed")] public long? Removed { get; set; }
        [JsonProperty("service_type")] public ObjectTypeWire? Type { get; set; }
        [JsonProperty("svcgrp_flats")] public List<ServiceFlatWire>? Flats { get; set; }
    }

    /// <summary>GraphQL shape for one flattened service-group member.</summary>
    private sealed class ServiceFlatWire
    {
        [JsonProperty("svcgrp_flat_id")] public long? GroupId { get; set; }
        [JsonProperty("svcgrp_flat_member_id")] public long? MemberId { get; set; }
        [JsonProperty("negated")] public bool? Negated { get; set; }
        [JsonProperty("import_created")] public long? Created { get; set; }
        [JsonProperty("removed")] public long? Removed { get; set; }
        [JsonProperty("object")] public ServiceWire? Service { get; set; }
    }

    /// <summary>GraphQL shape for one rule-to-object association.</summary>
    private sealed class AssociationWire
    {
        [JsonProperty("rule_id")] public long? RuleId { get; set; }
        [JsonProperty("obj_id")] public long? ObjectId { get; set; }
        [JsonProperty("negated")] public bool? Negated { get; set; }
        [JsonProperty("rf_create")] public long? SourceCreated { get; set; }
        [JsonProperty("rt_create")] public long? DestinationCreated { get; set; }
        [JsonProperty("removed")] public long? Removed { get; set; }
        [JsonProperty("object")] public ObjectWire? Object { get; set; }
    }

    /// <summary>GraphQL shape for one imported network object.</summary>
    private sealed class ObjectWire
    {
        [JsonProperty("obj_id")] public long? Id { get; set; }
        [JsonProperty("obj_uid")] public string? Uid { get; set; }
        [JsonProperty("obj_name")] public string? Name { get; set; }
        [JsonProperty("obj_ip")] public string? Ip { get; set; }
        [JsonProperty("obj_ip_end")] public string? IpEnd { get; set; }
        [JsonProperty("obj_create")] public long? Created { get; set; }
        [JsonProperty("removed")] public long? Removed { get; set; }
        [JsonProperty("type")] public ObjectTypeWire? Type { get; set; }
        [JsonProperty("objgrp_flats")] public List<FlatWire>? Flats { get; set; }
    }

    /// <summary>GraphQL shape for one flattened network-group member.</summary>
    private sealed class FlatWire
    {
        [JsonProperty("objgrp_flat_id")] public long? GroupId { get; set; }
        [JsonProperty("objgrp_flat_member_id")] public long? MemberId { get; set; }
        [JsonProperty("negated")] public bool? Negated { get; set; }
        [JsonProperty("import_created")] public long? Created { get; set; }
        [JsonProperty("removed")] public long? Removed { get; set; }
        [JsonProperty("object")] public ObjectWire? Object { get; set; }
    }

    /// <summary>GraphQL shape for an imported object type.</summary>
    private sealed class ObjectTypeWire
    {
        [JsonProperty("name")] public string? Name { get; set; }
    }
}
