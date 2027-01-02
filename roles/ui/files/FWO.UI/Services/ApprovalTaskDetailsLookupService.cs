using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Data.Workflow;
using FWO.Logging;
using FWO.Middleware.Client;

namespace FWO.Ui.Services;

/// <summary>
/// Loads lookup data and derives ticket-local task selections for the approval view.
/// </summary>
internal sealed class ApprovalTaskDetailsLookupService
{
    private readonly ApprovalTaskDetailsEditorContext context;
    private readonly ApprovalTaskDetailsEditorState state;

    internal ApprovalTaskDetailsLookupService(
        ApprovalTaskDetailsEditorContext context,
        ApprovalTaskDetailsEditorState state)
    {
        this.context = context;
        this.state = state;
    }

    internal async Task InitializeAsync(ApiConnection apiConnection)
    {
        try
        {
            state.RuleActions = await apiConnection.SendQueryAsync<List<RuleAction>>(StmQueries.getRuleActions) ?? [];
            state.Trackings = await apiConnection.SendQueryAsync<List<Tracking>>(StmQueries.getTracking) ?? [];
            List<IpProtocol> protocols = await apiConnection.SendQueryAsync<List<IpProtocol>>(StmQueries.getIpProtocols) ?? [];
            state.IpProtocols = ProtocolDisplayHelper.CustomSortProtocols(protocols, null, false);
            state.SelectableIpProtocols = ProtocolDisplayHelper.CustomSortProtocols(
                ProtocolDisplayHelper.GetSelectableProtocols(protocols),
                ProtocolDisplayHelper.ParseProtocolNames(context.UserConfig.ReducedProtocolSetProtocols),
                context.UserConfig.ReducedProtocolSet);
        }
        catch (Exception exception)
        {
            // The IDs remain useful as a fallback when the lookup data is unavailable.
            Log.WriteWarning("Approval Lookup", $"Rule actions, trackings or protocols could not be loaded: {exception.Message}");
            state.RuleActions = [];
            state.Trackings = [];
            state.IpProtocols = [];
            state.SelectableIpProtocols = [];
        }
        state.ZoneLookup = new();
        await ResolveMissingZonesAsync();
    }

    /// <summary>
    /// Resolves the members of the Flow catalog groups of the ticket not known yet, so that the resolved views show
    /// them, and the zones of the designated zone matrix for the address ranges of the ticket that are not known yet.
    /// The middleware resolves both, as the workflow roles may not read the Flow catalog groups' members or the zone
    /// matrix. Without a middleware client nothing is resolved; without a designated zone matrix, or for a user who may
    /// not resolve zones (e.g. a requester only, see <see cref="Roles.ZoneResolutionRolesList"/>) no zones are shown.
    /// </summary>
    internal async Task ResolveMissingZonesAsync()
    {
        MiddlewareClient? middlewareClient = context.WfHandler.MiddlewareClient;
        if (middlewareClient == null)
        {
            return;
        }
        try
        {
            await state.ZoneLookup.ResolveCatalogGroupMembersAsync(middlewareClient, context.WfHandler.ActTicket.Tasks);
        }
        catch (Exception exception)
        {
            // The groups are then shown by their name; the ticket stays usable.
            Log.WriteError("Group Resolution", "The members of the ticket's catalog groups could not be resolved.", exception);
        }
        if (context.UserConfig.DesignatedZoneMatrixId <= 0
            || !context.UserConfig.CanUseAnyRole(ZoneMatrixHint.kZoneResolutionRoles))
        {
            return;
        }
        try
        {
            await state.ZoneLookup.ResolveMissingAsync(middlewareClient, context.WfHandler.ActTicket.Tasks);
        }
        catch (Exception exception)
        {
            // The zone columns are informational; the ticket stays usable without them.
            Log.WriteError("Zone Resolution", "The zones of the ticket's address ranges could not be resolved.", exception);
        }
    }

    /// <summary>
    /// Returns the displayed request tasks, grouped into single tasks and bundles displayed as one. Rule modify and rule
    /// delete tasks are shown read-only with the access tasks.
    /// </summary>
    internal IEnumerable<List<WfReqTask>> GetTaskGroups()
    {
        IEnumerable<WfReqTask> tasks = context.WfHandler.ActTicket.Tasks
            .Where(task => task.TaskType == WfTaskType.access.ToString()
                || task.TaskType == WfTaskType.generic.ToString()
                || task.TaskType == WfTaskType.new_interface.ToString()
                || WfObjectTaskHelper.IsManagementObjectTask(task.TaskType)
                || ApprovalTaskListRowBuilder.IsRuleChangeTask(task));

        return TaskBundleHelper.GroupTasks(tasks, context.UserConfig);
    }

    internal List<FlowTimeObject> GetTicketTimeObjects()
    {
        return [.. TimeObjectReferenceResolver.GetTicketTimeElements(context.WfHandler.ActTicket.Tasks)
            .Select(element => new FlowTimeObject
            {
                Id = TimeObjectReferenceResolver.GetSelectorId(element),
                Name = element.Name ?? "",
                StartTime = element.StartTime,
                EndTime = element.EndTime
            })
            .Where(timeObject => timeObject.Id != 0)
            .DistinctBy(timeObject => timeObject.Id)];
    }

    internal Dictionary<long, long> GetTicketTimeObjectElementIds()
    {
        return TimeObjectReferenceResolver.GetTicketTimeElements(context.WfHandler.ActTicket.Tasks)
            .Where(element => element.Id != 0)
            .GroupBy(TimeObjectReferenceResolver.GetSelectorId)
            .ToDictionary(group => group.Key, group => group.First().Id);
    }
}
