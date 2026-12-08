using System.Collections.ObjectModel;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Data.RulePositioning;
using FWO.Data.Workflow;
using FWO.Services.RulePositioning;
using FWO.Services.Workflow;
using CreationRuleServiceResolutionResult = FWO.Data.RulePositioning.PositioningResult<
    System.Collections.Generic.IReadOnlyList<FWO.Data.NetworkService>,
    FWO.Compliance.RulePositioning.CreationRuleServiceResolutionFailureCategory>;

namespace FWO.Compliance.RulePositioning;

/// <summary>Resolves effective creation-rule services from ordered ticket and Flow state.</summary>
public sealed class CreationRuleServiceResolver(IFlowGroupResolver flowGroupResolver)
    : ICreationRuleServiceResolver
{
    private const int kMaximumGroupDepth = 100;
    private readonly IFlowGroupResolver flowGroupResolver = flowGroupResolver ??
        throw new ArgumentNullException(nameof(flowGroupResolver));

    /// <inheritdoc />
    public async Task<CreationRuleServiceResolutionResult> ResolveAsync(
        WfReqTask accessTask,
        IReadOnlyCollection<WfReqTask> ticketTasks,
        CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            ValidateAccessTask(accessTask);
            TicketServiceReferenceIndex referenceIndex = TicketServiceReferenceIndex.Create(
                accessTask, ticketTasks);
            List<WfReqElement> activeServices = ActiveServices(accessTask);
            if (activeServices.Count == 0)
            {
                throw Failure(CreationRuleServiceResolutionFailureCategory.InvalidInput);
            }

            CatalogIndex catalog = await LoadCatalogAsync(
                activeServices, referenceIndex, cancellationToken);
            ResolutionContext context = new(referenceIndex, catalog, cancellationToken);
            List<NetworkService> services = ResolveElements(activeServices, context, [], 0);
            if (services.Count == 0)
            {
                throw Failure(CreationRuleServiceResolutionFailureCategory.InvalidInput);
            }
            return CreationRuleServiceResolutionResult.Success(
                new ReadOnlyCollection<NetworkService>(services));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (ServiceResolutionException exception)
        {
            return CreationRuleServiceResolutionResult.Failure(exception.Category);
        }
        catch (Exception)
        {
            return CreationRuleServiceResolutionResult.Failure(
                CreationRuleServiceResolutionFailureCategory.UnexpectedFailure);
        }
    }

    private static void ValidateAccessTask(WfReqTask task)
    {
        if (task == null || task.Elements == null)
        {
            throw Failure(CreationRuleServiceResolutionFailureCategory.InvalidInput);
        }
        if (task.TaskType != WfTaskType.access.ToString() ||
            task.RequestAction != RequestAction.create.ToString())
        {
            throw Failure(CreationRuleServiceResolutionFailureCategory.UnsupportedTask);
        }
    }

    private static List<WfReqElement> ActiveServices(WfReqTask task)
    {
        List<WfReqElement> result = [];
        foreach (WfReqElement element in task.Elements.Where(
            element => element.Field == ElemFieldType.service.ToString()))
        {
            if (!Enum.TryParse(element.RequestAction, false, out RequestAction action))
            {
                throw Failure(CreationRuleServiceResolutionFailureCategory.InvalidInput);
            }
            if (action != RequestAction.delete)
            {
                result.Add(element);
            }
        }
        return result;
    }

    private async Task<CatalogIndex> LoadCatalogAsync(
        IReadOnlyCollection<WfReqElement> accessServices,
        TicketServiceReferenceIndex referenceIndex,
        CancellationToken cancellationToken)
    {
        try
        {
            List<GroupIdentity> requested = [];
            CollectCatalogRequests(
                accessServices, referenceIndex, requested, [], 0, cancellationToken);
            List<long> ids = requested.Select(identity => identity.QueryId)
                .OfType<long>().Where(id => id > 0).Distinct().ToList();
            List<string> names = requested.Where(identity => identity.QueryId is not > 0)
                .Select(identity => identity.Name)
                .Where(name => name.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            List<FlowServiceGroupResolution> groups = [];
            await LoadCatalogIdsAsync(ids, groups, cancellationToken);
            await LoadCatalogNamesAsync(names, groups, cancellationToken);
            return new CatalogIndex(ReconcileCatalogGroups(groups));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (ServiceResolutionException)
        {
            throw;
        }
        catch (Exception)
        {
            throw Failure(CreationRuleServiceResolutionFailureCategory.GroupQueryFailed);
        }
    }

    private async Task LoadCatalogIdsAsync(
        List<long> ids,
        List<FlowServiceGroupResolution> groups,
        CancellationToken cancellationToken)
    {
        foreach (long[] chunk in ids.Chunk(FlowGroupResolutionParameters.MaxSelectors))
        {
            FlowGroupResolutionResult result = await flowGroupResolver.ResolveFlowGroupMembersAsync(
                new FlowGroupResolutionParameters { ServiceGroupIds = [.. chunk] },
                cancellationToken);
            groups.AddRange(result.ServiceGroups);
        }
    }

    private async Task LoadCatalogNamesAsync(
        List<string> names,
        List<FlowServiceGroupResolution> groups,
        CancellationToken cancellationToken)
    {
        foreach (string[] chunk in names.Chunk(FlowGroupResolutionParameters.MaxSelectors))
        {
            FlowGroupResolutionResult result = await flowGroupResolver.ResolveFlowGroupMembersAsync(
                new FlowGroupResolutionParameters { ServiceGroupNames = [.. chunk] },
                cancellationToken);
            groups.AddRange(result.ServiceGroups);
        }
    }

    private static void CollectCatalogRequests(
        IEnumerable<WfReqElement> elements,
        TicketServiceReferenceIndex referenceIndex,
        List<GroupIdentity> requested,
        HashSet<long> groupPath,
        int depth,
        CancellationToken cancellationToken)
    {
        foreach (WfReqElement element in elements)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (element.ObjectTaskId is > 0)
            {
                WfReqTask referenced = referenceIndex.Resolve(
                    element, CreationRuleServiceResolutionFailureCategory.ObjectUnresolved);
                if (IsServiceGroupTask(referenced))
                {
                    CollectGroupCatalogRequests(
                        element, referenced, referenceIndex, requested, groupPath, depth, cancellationToken);
                }
            }
            else if (!HasConcreteService(element))
            {
                GroupIdentity identity = GroupIdentityForElement(element);
                if (!identity.IsUsable)
                {
                    throw Failure(CreationRuleServiceResolutionFailureCategory.ObjectUnresolved);
                }
                requested.Add(identity);
            }
        }
    }

    private static void CollectGroupCatalogRequests(
        WfReqElement reference,
        WfReqTask groupTask,
        TicketServiceReferenceIndex referenceIndex,
        List<GroupIdentity> requested,
        HashSet<long> groupPath,
        int depth,
        CancellationToken cancellationToken)
    {
        EnterGroup(groupTask, groupPath, depth);
        try
        {
            if (groupTask.TaskType != WfTaskType.group_create.ToString() &&
                groupTask.TaskType != WfTaskType.group_modify.ToString())
            {
                throw Failure(CreationRuleServiceResolutionFailureCategory.GroupUnresolved);
            }
            List<WfReqElement> members = SelectReferencedGroupMembers(
                reference, groupTask, EffectiveGroupMembers(groupTask));
            CollectCatalogRequests(
                members, referenceIndex, requested, groupPath, depth + 1,
                cancellationToken);
        }
        finally
        {
            groupPath.Remove(groupTask.Id);
        }
    }

    private static List<FlowServiceGroupResolution> ReconcileCatalogGroups(
        IEnumerable<FlowServiceGroupResolution> groups)
    {
        List<FlowServiceGroupResolution> result = [];
        foreach (FlowServiceGroupResolution group in groups)
        {
            if (!result.Any(existing => EquivalentCatalogGroups(existing, group)))
            {
                result.Add(group);
            }
        }
        return result;
    }

    private static bool EquivalentCatalogGroups(
        FlowServiceGroupResolution left,
        FlowServiceGroupResolution right)
    {
        if (left.Id != right.Id || !SameName(left.Name, right.Name) ||
            left.Members.Count != right.Members.Count)
        {
            return false;
        }
        return left.Members.All(member => right.Members.Any(candidate =>
            member.Id == candidate.Id && member.ProtoId == candidate.ProtoId &&
            member.PortStart == candidate.PortStart && member.PortEnd == candidate.PortEnd));
    }

    private static List<NetworkService> ResolveElements(
        IEnumerable<WfReqElement> elements,
        ResolutionContext context,
        HashSet<long> groupPath,
        int depth)
    {
        List<NetworkService> services = [];
        foreach (WfReqElement element in elements)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            if (element.ObjectTaskId is > 0)
            {
                services.AddRange(ResolveTicketReference(element, context, groupPath, depth));
            }
            else if (HasConcreteService(element))
            {
                services.Add(ToService(
                    element, CreationRuleServiceResolutionFailureCategory.InvalidInput));
            }
            else
            {
                services.AddRange(ResolveCatalogGroup(
                    GroupIdentityForElement(element), context,
                    CreationRuleServiceResolutionFailureCategory.GroupUnresolved));
            }
        }
        return services;
    }

    private static List<NetworkService> ResolveTicketReference(
        WfReqElement reference,
        ResolutionContext context,
        HashSet<long> groupPath,
        int depth)
    {
        WfReqTask task = context.ReferenceIndex.Resolve(
            reference, CreationRuleServiceResolutionFailureCategory.ObjectUnresolved);
        if (IsServiceGroupTask(task))
        {
            return ResolveTicketGroup(reference, task, context, groupPath, depth);
        }
        if (!IsServiceObjectTask(task) || !WfObjectTaskHelper.HasValidElementStructure(task))
        {
            throw Failure(CreationRuleServiceResolutionFailureCategory.ObjectUnresolved);
        }
        WfReqElement? requested = WfObjectTaskHelper.GetRequestedElement(task);
        if (requested == null || requested.Field != ElemFieldType.service.ToString())
        {
            throw Failure(CreationRuleServiceResolutionFailureCategory.ObjectUnresolved);
        }
        return [ToService(requested, CreationRuleServiceResolutionFailureCategory.ObjectUnresolved)];
    }

    private static List<NetworkService> ResolveTicketGroup(
        WfReqElement reference,
        WfReqTask groupTask,
        ResolutionContext context,
        HashSet<long> groupPath,
        int depth)
    {
        EnterGroup(groupTask, groupPath, depth);
        try
        {
            if (groupTask.TaskType != nameof(WfTaskType.group_create) &&
                groupTask.TaskType != nameof(WfTaskType.group_modify))
            {
                throw Failure(CreationRuleServiceResolutionFailureCategory.GroupUnresolved);
            }
            List<WfReqElement> members = SelectReferencedGroupMembers(
                reference, groupTask, EffectiveGroupMembers(groupTask));
            if (members.Count == 0)
            {
                throw Failure(CreationRuleServiceResolutionFailureCategory.GroupUnresolved);
            }
            return ResolveGroupMembers(members, context, groupPath, depth + 1);
        }
        finally
        {
            groupPath.Remove(groupTask.Id);
        }
    }

    /// <summary>Returns the complete requested group state carried by the task.</summary>
    private static List<WfReqElement> EffectiveGroupMembers(WfReqTask groupTask)
    {
        List<WfReqElement> members = [];
        foreach (WfReqElement member in ServiceMembers(groupTask))
        {
            if (!Enum.TryParse(member.RequestAction, false, out RequestAction action))
            {
                throw Failure(CreationRuleServiceResolutionFailureCategory.GroupUnresolved);
            }
            switch (action)
            {
                case RequestAction.create:
                case RequestAction.addAfterCreation:
                case RequestAction.unchanged:
                case RequestAction.modify:
                    members.Add(member);
                    break;
                case RequestAction.delete:
                    break;
                default:
                    throw Failure(CreationRuleServiceResolutionFailureCategory.GroupUnresolved);
            }
        }
        return members;
    }

    /// <summary>Selects one preserved group member identity, or the whole group for a plain task reference.</summary>
    private static List<WfReqElement> SelectReferencedGroupMembers(
        WfReqElement reference,
        WfReqTask groupTask,
        List<WfReqElement> members)
    {
        if (!HasMemberSelector(reference, groupTask))
        {
            return members;
        }
        List<WfReqElement> matches = [.. members.Where(member => MatchesReferencedMember(reference, member))];
        if (matches.Count == 0)
        {
            throw Failure(CreationRuleServiceResolutionFailureCategory.GroupUnresolved);
        }
        if (matches.Count > 1)
        {
            throw Failure(CreationRuleServiceResolutionFailureCategory.GroupAmbiguous);
        }
        return matches;
    }

    private static bool HasMemberSelector(WfReqElement reference, WfReqTask groupTask) =>
        reference.FlowServiceObjectId is > 0 || reference.FlowServiceGroupId is > 0 ||
        reference.ServiceId is > 0 || HasConcreteService(reference) ||
        !string.IsNullOrWhiteSpace(reference.Name) &&
        !SameName(reference.Name, GroupName(groupTask));

    private static bool MatchesReferencedMember(WfReqElement reference, WfReqElement member)
    {
        if (reference.FlowServiceObjectId is > 0)
        {
            return reference.FlowServiceObjectId == member.FlowServiceObjectId;
        }
        if (reference.FlowServiceGroupId is > 0)
        {
            return reference.FlowServiceGroupId == member.FlowServiceGroupId;
        }
        if (reference.ServiceId is > 0)
        {
            return reference.ServiceId == member.ServiceId;
        }
        if (HasConcreteService(reference))
        {
            return HasConcreteService(member) && PositioningServiceSemantics.AreEquivalent(
                ToService(reference, CreationRuleServiceResolutionFailureCategory.GroupUnresolved),
                ToService(member, CreationRuleServiceResolutionFailureCategory.GroupUnresolved));
        }
        return SameName(reference.Name, member.Name);
    }

    private static List<NetworkService> ResolveGroupMembers(
        IEnumerable<WfReqElement> members,
        ResolutionContext context,
        HashSet<long> groupPath,
        int depth)
    {
        List<NetworkService> services = [];
        foreach (WfReqElement member in members)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            if (member.ObjectTaskId is > 0)
            {
                try
                {
                    services.AddRange(ResolveTicketReference(member, context, groupPath, depth));
                }
                catch (ServiceResolutionException exception) when (
                    exception.Category == CreationRuleServiceResolutionFailureCategory.ObjectUnresolved)
                {
                    throw Failure(CreationRuleServiceResolutionFailureCategory.GroupUnresolved);
                }
            }
            else if (HasConcreteService(member))
            {
                services.Add(ToService(
                    member, CreationRuleServiceResolutionFailureCategory.GroupUnresolved));
            }
            else
            {
                services.AddRange(ResolveCatalogGroup(
                    GroupIdentityForElement(member), context,
                    CreationRuleServiceResolutionFailureCategory.GroupUnresolved));
            }
        }
        return services;
    }

    private static List<NetworkService> ResolveCatalogGroup(
        GroupIdentity identity,
        ResolutionContext context,
        CreationRuleServiceResolutionFailureCategory failureCategory)
    {
        if (!identity.IsUsable)
        {
            throw Failure(failureCategory);
        }
        FlowServiceGroupResolution group = context.Catalog.Resolve(identity);
        return [.. group.Members.Select(member => ToService(member, failureCategory))];
    }

    private static NetworkService ToService(
        WfReqElement element,
        CreationRuleServiceResolutionFailureCategory failureCategory)
    {
        NetworkService service = new()
        {
            Id = element.ServiceId.GetValueOrDefault(),
            FlowServiceObjectId = element.FlowServiceObjectId,
            Name = element.Name ?? string.Empty,
            ProtoId = element.ProtoId,
            DestinationPort = element.Port,
            DestinationPortEnd = element.PortEnd
        };
        return RequireValid(service, failureCategory);
    }

    private static NetworkService ToService(
        FlowServiceMemberResolution member,
        CreationRuleServiceResolutionFailureCategory failureCategory)
    {
        NetworkService service = new()
        {
            FlowServiceObjectId = member.Id,
            Name = member.Name,
            ProtoId = member.ProtoId,
            DestinationPort = member.PortStart,
            DestinationPortEnd = member.PortEnd
        };
        return RequireValid(service, failureCategory);
    }

    private static NetworkService RequireValid(
        NetworkService service,
        CreationRuleServiceResolutionFailureCategory failureCategory)
    {
        if (!PositioningServiceSemantics.IsValid(service))
        {
            throw Failure(failureCategory);
        }
        return service;
    }

    private static IEnumerable<WfReqElement> ServiceMembers(WfReqTask task) =>
        task.Elements.Where(element => element.Field == ElemFieldType.service.ToString());

    private static bool HasConcreteService(WfReqElement element) => element.ProtoId != null;

    private static bool IsServiceGroupTask(WfReqTask task) =>
        (task.TaskType == WfTaskType.group_create.ToString() ||
         task.TaskType == WfTaskType.group_modify.ToString() ||
         task.TaskType == WfTaskType.group_delete.ToString()) &&
        WfObjectTaskHelper.OrdersServiceObject(task);

    private static bool IsServiceObjectTask(WfReqTask task) =>
        WfObjectTaskHelper.IsObjectTask(task.TaskType) && WfObjectTaskHelper.OrdersServiceObject(task);

    private static void EnterGroup(WfReqTask groupTask, HashSet<long> groupPath, int depth)
    {
        if (depth >= kMaximumGroupDepth || !groupPath.Add(groupTask.Id))
        {
            throw Failure(CreationRuleServiceResolutionFailureCategory.GroupUnresolved);
        }
    }

    private static GroupIdentity GroupIdentityForElement(WfReqElement element) => new(
        element.FlowServiceGroupId,
        FirstName(element.GroupName, element.Name));

    private static string GroupName(WfReqTask task) =>
        FirstName(task.GetAddInfoValue(AdditionalInfoKeys.GrpName), task.Title);

    private static string FirstName(string? first, string? second) =>
        !string.IsNullOrWhiteSpace(first) ? first.Trim() : second?.Trim() ?? string.Empty;

    private static bool SameName(string? left, string? right) =>
        !string.IsNullOrWhiteSpace(left) && !string.IsNullOrWhiteSpace(right) &&
        string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);

    private static ServiceResolutionException Failure(
        CreationRuleServiceResolutionFailureCategory category) => new(category);

    private sealed record ResolutionContext(
        TicketServiceReferenceIndex ReferenceIndex,
        CatalogIndex Catalog,
        CancellationToken CancellationToken);

    private sealed record GroupIdentity(long? FlowId, string Name)
    {
        internal long? QueryId => FlowId is > 0 ? FlowId : null;
        internal bool IsUsable => QueryId is > 0 || Name.Length > 0;
    }

    private sealed class CatalogIndex(IReadOnlyCollection<FlowServiceGroupResolution> groups)
    {
        internal FlowServiceGroupResolution Resolve(GroupIdentity identity)
        {
            List<FlowServiceGroupResolution> matches = identity.QueryId is > 0
                ? [.. groups.Where(group => group.Id == identity.QueryId)]
                : [.. groups.Where(group => SameName(group.Name, identity.Name))];
            if (matches.Count == 0)
            {
                throw Failure(CreationRuleServiceResolutionFailureCategory.GroupUnresolved);
            }
            if (matches.Count > 1)
            {
                throw Failure(CreationRuleServiceResolutionFailureCategory.GroupAmbiguous);
            }
            return matches[0];
        }
    }
}
