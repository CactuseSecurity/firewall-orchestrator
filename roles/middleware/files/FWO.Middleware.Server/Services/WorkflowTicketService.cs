using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Config.Api;
using FWO.Data.Workflow;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Data.Modelling;
using FWO.Logging;
using FWO.Middleware.Server.Requests;
using FWO.Middleware.Server.Responses;
using FWO.Services.Workflow;
using System.Globalization;
using System.Text.Json;

namespace FWO.Middleware.Server.Services;

/// <summary>
/// Provides workflow ticket data for workflow REST endpoints. The settings are read on every call that depends on them,
/// so a change applies without a restart of the middleware.
/// </summary>
public sealed class WorkflowTicketService
{
    private readonly ApiConnection apiConnection;
    private readonly GlobalConfig globalConfig;
    private readonly WorkflowTicketFlowReferenceService flowReferenceService;
    private readonly TimeProvider timeProvider;

    /// <summary>
    /// Initializes a new instance of the type.
    /// </summary>
    /// <param name="apiConnection">Connection of the middleware server.</param>
    /// <param name="globalConfig">Config loaded at the start of the middleware. Its settings are not used, as they may
    /// have changed since; see <see cref="ReadCurrentConfigAsync"/>.</param>
    /// <param name="timeProvider">Clock that decides whether the start of a new time object is in the past; the system clock by default.</param>
    public WorkflowTicketService(ApiConnection apiConnection, GlobalConfig globalConfig, TimeProvider? timeProvider = null)
    {
        this.timeProvider = timeProvider ?? TimeProvider.System;
        this.apiConnection = apiConnection;
        this.globalConfig = globalConfig;
        flowReferenceService = new WorkflowTicketFlowReferenceService(apiConnection);
    }

    /// <summary>
    /// Creates a new workflow ticket from the high-level request payload.
    /// </summary>
    /// <param name="request">The high-level request payload.</param>
    /// <param name="caller">The authenticated caller: the requester of the ticket, recorded as changer in the change history
    /// if named, and stored as actual requester in the additional info of the ticket.</param>
    /// <param name="aggregateValidationErrors">Whether semantic validation errors should be returned as an aggregate.</param>
    /// <remarks>
    /// A caller who is not an admin only gets what the request UI offers a requester: access requests only while
    /// they are an available task type, and the configured API initial state only if it lies in the phase a
    /// request starts in; otherwise the ticket starts in the start state of that phase. The global settings are read
    /// once for the whole call, so the ticket builder and the actions of the initial state work with the same values.
    /// </remarks>
    public async Task<CreateTicketResponse> CreateTicketAsync(CreateTicketRequest request, WorkflowTicketCaller caller,
        bool aggregateValidationErrors = false)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(caller);
        ValidateCreateTicket(request);
        if (caller.Id <= 0)
        {
            throw new ArgumentException("'requesterId' must be a positive integer.");
        }

        using GlobalConfig currentConfig = await ReadCurrentConfigAsync();
        if (!caller.IsAdmin)
        {
            EnsureAccessRequestsAvailable(currentConfig);
        }

        (WorkflowPhases ticketPhase, int ticketStateId) = await ResolveInitialRequestPhaseAndStateAsync(currentConfig, caller.IsAdmin);
        Dictionary<int, FwoOwner> ownersById = await ResolveOwnersAsync();
        Dictionary<string, int> ruleActionIds = await ResolveRuleActionIdsAsync();
        Dictionary<string, int> trackingIds = await ResolveTrackingIdsAsync();
        Dictionary<string, int> protocolIds = await ResolveProtocolIdsAsync();
        FlowReferenceCatalog flowReferences = await flowReferenceService.ResolveAsync(request);
        WorkflowTicketTimeObjectNames timeObjectNames = await WorkflowTicketTimeObjectNames.ResolveAsync(request,
            await CreateTimeObjectNameServiceAsync(currentConfig), currentConfig.InstallationZone(), timeProvider.GetUtcNow().UtcDateTime);
        WfTicket ticket;
        try
        {
            RuleTaskLookups lookups = new(ownersById, ruleActionIds, trackingIds);
            WorkflowTicketBuilder ticketBuilder = new(currentConfig, timeObjectNames);
            ticket = ticketBuilder.Build(request, ticketStateId, caller.Id, lookups, protocolIds, flowReferences, caller.ActualRequester);
        }
        catch (CreateTicketValidationException exception) when (!aggregateValidationErrors)
        {
            throw new ArgumentException(exception.Errors.Errors[0].Message, exception);
        }
        // the caller is the requester, so it is also the changer - but only when that caller is named. An internal
        // caller supplies a requester without being the user who made the change, and attributing the change
        // history entry to that requester would be wrong.
        int? changerId = string.IsNullOrWhiteSpace(caller.Name) ? null : caller.Id;
        WfTicketCreationResult creation = await SaveTicketAsync(currentConfig, ticket, ticketPhase, caller.Name, changerId);
        string status = await BuildTicketStatusAsync(creation.Ticket.StateId, tolerateStatusErrors: true);

        return new CreateTicketResponse
        {
            Status = status,
            TicketId = creation.Ticket.Id,
            ActionsStatus = creation.ActionsStatus
        };
    }

    /// <summary>
    /// Returns the workflow ticket status and latest ticket comment.
    /// </summary>
    /// <param name="ticketId">Database id of the workflow ticket.</param>
    /// <param name="caller">The authenticated caller, see <see cref="LoadReadableTicketAsync"/>.</param>
    /// <returns>The status, or null when no workflow ticket with that id exists or the caller may not read it.</returns>
    public async Task<GetTicketStatusResponse?> GetTicketStatusAsync(long ticketId, WorkflowTicketCaller caller)
    {
        WfTicket? ticket = await LoadReadableTicketAsync(ticketId, caller);
        if (ticket == null)
        {
            return null;
        }

        return new GetTicketStatusResponse
        {
            Status = await BuildTicketStatusAsync(ticket.StateId, tolerateStatusErrors: false),
            StatusComment = GetLatestTicketComment(ticket)
        };
    }

    /// <summary>
    /// Returns a workflow ticket with all of its tasks, approvals, implementation tasks, elements,
    /// owners and comments.
    /// </summary>
    /// <param name="ticketId">Database id of the workflow ticket.</param>
    /// <param name="filter">Optional request task filter; null returns every task.</param>
    /// <param name="caller">The authenticated caller, see <see cref="LoadReadableTicketAsync"/>.</param>
    /// <returns>The ticket, or null when no workflow ticket with that id exists or the caller may not read it.</returns>
    /// <remarks>
    /// The filter restricts the returned tasks only: a ticket whose tasks the filter excludes is
    /// still returned, with an empty task list, so it cannot be mistaken for a missing ticket.
    /// </remarks>
    public async Task<GetTicketResponse?> GetTicketAsync(long ticketId, TicketTaskFilter? filter, WorkflowTicketCaller caller)
    {
        WfTicket? ticket = await LoadReadableTicketAsync(ticketId, caller);
        if (ticket == null)
        {
            return null;
        }

        WfStateDict states = await GetStateDictAsync();
        string status = await BuildTicketStatusAsync(ticket.StateId, states, tolerateStatusErrors: false);
        return TicketResponseMapper.Map(ticket, states, status, filter);
    }

    /// <summary>
    /// Loads a ticket as far as the caller may read it. An admin or auditor reads every ticket in full. Any other
    /// caller only reads tickets they requested themselves, and of these only what the request UI shows them under
    /// the workflow visibility groups.
    /// </summary>
    /// <param name="ticketId">Database id of the workflow ticket.</param>
    /// <param name="caller">The authenticated caller.</param>
    /// <returns>The ticket, narrowed for a restricted caller; null if it does not exist or the caller may not read it.</returns>
    private async Task<WfTicket?> LoadReadableTicketAsync(long ticketId, WorkflowTicketCaller caller)
    {
        ArgumentNullException.ThrowIfNull(caller);
        WfTicket? ticket = await apiConnection.SendQueryAsync<WfTicket>(RequestQueries.getTicketById, new { id = ticketId });
        if (ticket == null || caller.ReadsAllTickets)
        {
            return ticket;
        }
        if (!IsRequestedBy(ticket, caller))
        {
            return null;
        }
        return await RestrictToVisiblePartsAsync(ticket, caller) ? ticket : null;
    }

    /// <summary>
    /// Checks whether the caller requested the ticket. A caller without a valid id never matches, so a missing user
    /// id claim cannot open foreign tickets.
    /// </summary>
    private static bool IsRequestedBy(WfTicket ticket, WorkflowTicketCaller caller)
    {
        return caller.Id > 0 && ticket.Requester?.DbId == caller.Id;
    }

    /// <summary>
    /// Narrows the ticket to what the request UI shows the caller under the workflow visibility groups, with the
    /// workflow handler's own rule. Does nothing unless the workflow is visibility based.
    /// </summary>
    /// <param name="ticket">The loaded ticket; its task lists are narrowed in place.</param>
    /// <param name="caller">The caller restricted to their own tickets.</param>
    /// <returns>False if the caller may not see the ticket at all.</returns>
    private async Task<bool> RestrictToVisiblePartsAsync(WfTicket ticket, WorkflowTicketCaller caller)
    {
        using GlobalConfig currentConfig = await ReadCurrentConfigAsync();
        if (!currentConfig.ReqVisibilityBased)
        {
            return true;
        }

        using UserConfig userConfig = UserConfig.ForGlobalSettings(currentConfig, apiConnection, currentConfig.DefaultLanguage);
        // the handler filters by its own copy of the setting; it must follow the decision taken above, or the
        // ticket would be returned unfiltered
        userConfig.ReqVisibilityBased = true;
        userConfig.User.DbId = caller.Id;
        userConfig.User.Name = caller.Name;
        userConfig.User.Dn = caller.Dn;
        userConfig.User.WorkflowVisibilityGroupIds = [.. caller.WorkflowVisibilityGroupIds];
        WfHandler wfHandler = new(userConfig, apiConnection, WorkflowPhases.request, (List<UserGroup>?)null);
        if (!await wfHandler.InitStateMatrices())
        {
            // without the state matrices the visibility cannot be decided, so nothing may be shown
            throw new InvalidOperationException("Could not load the workflow state matrices to check the ticket visibility.");
        }
        return wfHandler.RestrictToVisibleParts(ticket);
    }

    /// <summary>
    /// Ensures that access requests are an available task type (setting reqAvailableTaskTypes), as the request UI
    /// requires for a requester. The object and group tasks a request derives from its rules are not checked, as
    /// little as the group tasks the modelling derives.
    /// </summary>
    private static void EnsureAccessRequestsAvailable(GlobalConfig currentConfig)
    {
        List<WfTaskType> availableTaskTypes;
        try
        {
            availableTaskTypes = string.IsNullOrWhiteSpace(currentConfig.ReqAvailableTaskTypes)
                ? []
                : JsonSerializer.Deserialize<List<WfTaskType>>(currentConfig.ReqAvailableTaskTypes) ?? [];
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException("The available task types (reqAvailableTaskTypes) could not be parsed.", exception);
        }
        if (!availableTaskTypes.Contains(WfTaskType.access))
        {
            throw new ArgumentException("Access requests are not an available task type for requesters.");
        }
    }

    /// <summary>
    /// Validates the create-ticket payload before the ticket is built.
    /// </summary>
    private static void ValidateCreateTicket(CreateTicketRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.RequestorName))
        {
            throw new ArgumentException("'requestorName' must not be empty.");
        }
        if (string.IsNullOrWhiteSpace(request.RequestorId))
        {
            throw new ArgumentException("'requestorId' must not be empty.");
        }
        if (string.IsNullOrWhiteSpace(request.RuleContactName))
        {
            throw new ArgumentException("'ruleContactName' must not be empty.");
        }
        if (string.IsNullOrWhiteSpace(request.RuleContactId))
        {
            throw new ArgumentException("'ruleContactId' must not be empty.");
        }
        if (string.IsNullOrWhiteSpace(request.Title))
        {
            throw new ArgumentException("'title' must not be empty.");
        }
        if (request.Rules.Count == 0 && !request.ModifiesExistingGroups())
        {
            throw new ArgumentException(CreateTicketRequestValidator.kRulesRequiredMessage);
        }
    }

    /// <summary>
    /// Resolves the initial workflow phase and state id for a newly created request ticket.
    /// </summary>
    /// <param name="currentConfig">Settings read for this call, which hold the configured API initial state.</param>
    /// <param name="mayStartInAnyPhase">True for an admin, who gets the configured API initial state in any active
    /// phase. Any other caller gets it only if it lies in the phase a request starts in, as a requester can not
    /// bypass the approval in the UI either; otherwise the start state of that phase.</param>
    private async Task<(WorkflowPhases Phase, int StateId)> ResolveInitialRequestPhaseAndStateAsync(GlobalConfig currentConfig,
        bool mayStartInAnyPhase)
    {
        List<WfState> states = await apiConnection.SendQueryAsync<List<WfState>>(RequestQueries.getStates) ?? [];
        StateMatrixConfigurationSnapshot stateMatrix = await StateMatrixConfigurationRepository.Load(apiConnection, WfTaskType.master);
        int configuredStateId = currentConfig.ReqApiTicketInitialStateId;
        if (configuredStateId >= 0)
        {
            WorkflowPhases configuredPhase = ResolveConfiguredStatePhase(states, stateMatrix, configuredStateId);
            if (mayStartInAnyPhase || configuredPhase == ResolveInitialWorkflowPhase(stateMatrix))
            {
                return (configuredPhase, configuredStateId);
            }
            Log.WriteInfo("Create Ticket", $"Configured API ticket state id {configuredStateId} lies in phase {configuredPhase}, " +
                "which only admins may start a ticket in; the ticket starts in the start state of the first active phase.");
        }

        WorkflowPhases startPhase = ResolveInitialWorkflowPhase(stateMatrix);
        return (startPhase, stateMatrix.Matrices[startPhase].LowestInputState);
    }

    /// <summary>
    /// Resolves the active workflow phase the configured API initial state belongs to.
    /// </summary>
    /// <exception cref="InvalidOperationException">The state does not exist or belongs to no or several active phases.</exception>
    private static WorkflowPhases ResolveConfiguredStatePhase(List<WfState> states, StateMatrixConfigurationSnapshot stateMatrix, int configuredStateId)
    {
        if (!states.Any(state => state.Id == configuredStateId))
        {
            throw new InvalidOperationException($"Configured API ticket state id {configuredStateId} does not exist in the current state list.");
        }

        List<WorkflowPhases> matchingPhases = StateMatrixConfigurationRepository.GetMatchingActiveWorkflowPhases(stateMatrix, configuredStateId);
        if (matchingPhases.Count > 1)
        {
            throw new InvalidOperationException($"Configured API ticket state id {configuredStateId} matches multiple active workflow phases: {string.Join(", ", matchingPhases)}.");
        }
        if (matchingPhases.Count == 0)
        {
            throw new InvalidOperationException($"Configured API ticket state id {configuredStateId} does not belong to any active workflow phase.");
        }
        return matchingPhases[0];
    }

    /// <summary>
    /// Resolves the first active workflow phase starting at request.
    /// </summary>
    private static WorkflowPhases ResolveInitialWorkflowPhase(StateMatrixConfigurationSnapshot stateMatrix)
    {
        foreach (WorkflowPhases phase in Enum.GetValues<WorkflowPhases>())
        {
            if (stateMatrix.Matrices.TryGetValue(phase, out StateMatrix? matrix) && matrix.Active)
            {
                return phase;
            }
        }

        throw new InvalidOperationException("No active workflow phase is configured for request creation.");
    }

    /// <summary>
    /// Resolves the available STM rule actions by name.
    /// </summary>
    private async Task<Dictionary<string, int>> ResolveRuleActionIdsAsync()
    {
        List<RuleAction> ruleActions = await apiConnection.SendQueryAsync<List<RuleAction>>(StmQueries.getRuleActions) ?? [];
        return ruleActions
            .Where(ruleAction => !string.IsNullOrWhiteSpace(ruleAction.Name))
            .GroupBy(ruleAction => ruleAction.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Id, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Resolves the available STM tracking (rule logging) ids by name.
    /// </summary>
    private async Task<Dictionary<string, int>> ResolveTrackingIdsAsync()
    {
        List<Tracking> trackings = await apiConnection.SendQueryAsync<List<Tracking>>(StmQueries.getTracking) ?? [];
        return trackings
            .Where(tracking => !string.IsNullOrWhiteSpace(tracking.Name))
            .GroupBy(tracking => tracking.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Id, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Resolves the owners visible to the middleware role.
    /// </summary>
    private async Task<Dictionary<int, FwoOwner>> ResolveOwnersAsync()
    {
        List<FwoOwner> owners = await apiConnection.SendQueryAsync<List<FwoOwner>>(OwnerQueries.getOwners) ?? [];
        return owners
            .Where(owner => owner.Id > 0)
            .GroupBy(owner => owner.Id)
            .ToDictionary(group => group.Key, group => group.First());
    }

    /// <summary>
    /// Resolves the available STM IP protocol ids by name.
    /// </summary>
    private async Task<Dictionary<string, int>> ResolveProtocolIdsAsync()
    {
        List<IpProtocol> protocols = await apiConnection.SendQueryAsync<List<IpProtocol>>(StmQueries.getIpProtocols) ?? [];
        return protocols
            .Where(protocol => !string.IsNullOrWhiteSpace(protocol.Name))
            .GroupBy(protocol => protocol.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Id, StringComparer.OrdinalIgnoreCase);
    }


    /// <summary>
    /// Persists the created ticket through the workflow save path so request actions are executed consistently.
    /// </summary>
    /// <param name="currentConfig">Settings read for this call, which the actions of the initial state follow.</param>
    /// <param name="ticket">Ticket to persist.</param>
    /// <param name="phase">Workflow phase the ticket is created in.</param>
    /// <param name="callerName">Login name of the authenticated caller, empty for unauthenticated internal callers.</param>
    /// <param name="changerId">Database id of the authenticated caller, null for unauthenticated internal callers.</param>
    /// <returns>The saved ticket and whether its initial workflow actions failed.</returns>
    private async Task<WfTicketCreationResult> SaveTicketAsync(GlobalConfig currentConfig, WfTicket ticket, WorkflowPhases phase,
        string? callerName, int? changerId)
    {
        using UserConfig userConfig = CreateWorkflowUserConfig(currentConfig, callerName);
        WfHandler wfHandler = new(userConfig, apiConnection, phase, (List<UserGroup>?)null) { SystemContext = true, ChangerId = changerId };
        if (!await wfHandler.InitForActionExecution() || wfHandler.ActionHandler == null)
        {
            throw new InvalidOperationException($"Could not initialize workflow actions for request ticket creation in phase {phase}.");
        }

        WfDbAccess dbAccess = new((_, _, _, _) => { }, userConfig, apiConnection, wfHandler.ActionHandler, true, phase, false) { ChangerId = changerId };

        WfTicketCreationResult creation = await dbAccess.AddTicketToDb(ticket);
        if (creation.Ticket.Id <= 0)
        {
            throw new InvalidOperationException("Could not create the request ticket.");
        }

        return creation;
    }

    /// <summary>
    /// Builds the workflow config used to save a ticket. It carries the global settings like every other
    /// middleware entry point, plus the login name of the authenticated caller so the change history names
    /// that caller instead of the middleware server. It is created per request because the name differs
    /// between concurrent callers.
    /// </summary>
    /// <param name="currentConfig">Settings read for this call.</param>
    /// <param name="callerName">Login name of the authenticated caller, empty for unauthenticated internal callers.</param>
    private UserConfig CreateWorkflowUserConfig(GlobalConfig currentConfig, string? callerName)
    {
        UserConfig userConfig = UserConfig.ForGlobalSettings(currentConfig, apiConnection, currentConfig.DefaultLanguage);
        userConfig.User.Name = callerName ?? "";
        return userConfig;
    }

    /// <summary>
    /// Checks the name of a new time object, or generates one if none is given, with the naming settings as they are
    /// stored now. Taken names are read with the rights of the middleware, see <see cref="TimeObjectNameService"/>.
    /// </summary>
    /// <param name="parameters">Name, period, origin and the names that do not count or are reserved.</param>
    public async Task<TimeObjectNameResult> CheckOrGenerateTimeObjectNameAsync(TimeObjectNameParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        using GlobalConfig currentConfig = await ReadCurrentConfigAsync();
        TimeObjectNameService nameService = await CreateTimeObjectNameServiceAsync(currentConfig);
        return await nameService.CheckOrGenerate(parameters);
    }

    /// <summary>
    /// Creates the time object name service with the naming settings of the given config, the state from which on a ticket
    /// counts as completed, and the state of a rejected task.
    /// </summary>
    /// <param name="config">The settings as they are stored now.</param>
    private async Task<TimeObjectNameService> CreateTimeObjectNameServiceAsync(GlobalConfig config)
    {
        StateMatrixConfigurationSnapshot stateMatrix = await StateMatrixConfigurationRepository.Load(apiConnection, WfTaskType.master);
        int? rejectedTaskState = await LoadRejectedTaskStateAsync();
        return new TimeObjectNameService(apiConnection, ModellingNamingConvention.FromJson(config.ModNamingConvention),
            TimeObjectNamingHelper.ParseSuffixes(config.ReqTimeObjectOriginSuffixes), config.InstallationZone(),
            stateMatrix.TicketCompletedState(), rejectedTaskState);
    }

    /// <summary>
    /// Loads the state of a rejected task, the one assigned to the external state <see cref="ExtStates.ExtReqRejected"/>.
    /// </summary>
    /// <returns>The state; null if none is assigned or the external states cannot be read.</returns>
    private async Task<int?> LoadRejectedTaskStateAsync()
    {
        ApiResponse<List<WfExtState>> extStateResponse = await apiConnection.SendQuerySafeAsync<List<WfExtState>>(RequestQueries.getExtStates);
        if (extStateResponse.HasErrors || extStateResponse.Result == null)
        {
            Log.WriteWarning("Time object names", "Could not fetch the external workflow states. Names of rejected tasks count as taken until the next import.");
            return null;
        }
        return ExtStateHandler.GetInternalStateId(extStateResponse.Result, ExtStates.ExtReqRejected);
    }

    /// <summary>
    /// Reads the settings as they are stored now. The config loaded at the start of the middleware would keep values
    /// an administrator changed since, e.g. the API initial state or the path analysis algorithm the actions of the
    /// initial state plan the implementation tasks with. The caller disposes the returned config.
    /// </summary>
    private Task<GlobalConfig> ReadCurrentConfigAsync()
    {
        return globalConfig.WithCurrentConfigItemsAsync(apiConnection);
    }

    /// <summary>
    /// Loads workflow state names.
    /// </summary>
    private async Task<WfStateDict> GetStateDictAsync()
    {
        WfStateDict loadedStateDict = new();
        await loadedStateDict.Init(apiConnection);
        return loadedStateDict;
    }

    /// <summary>
    /// Builds the public status string for a workflow request.
    /// </summary>
    /// <remarks>
    /// After ticket creation, status enrichment must not hide the saved ticket when its queries fail.
    /// Read-only status requests continue to report those failures to their caller.
    /// </remarks>
    private async Task<string> BuildTicketStatusAsync(int stateId, bool tolerateStatusErrors)
    {
        try
        {
            return await BuildTicketStatusAsync(stateId, await GetStateDictAsync(), tolerateStatusErrors);
        }
        catch (Exception exception) when (tolerateStatusErrors)
        {
            Log.WriteError("Create Ticket", "Could not enrich the saved ticket status; returning its state ID.", exception);
            return stateId.ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// Builds the public status string for a workflow request from already loaded state names.
    /// </summary>
    private async Task<string> BuildTicketStatusAsync(int stateId, WfStateDict states, bool tolerateStatusErrors)
    {
        string status = states.GetName(stateId);
        ApiResponse<List<WfExtState>> extStateResponse = await apiConnection.SendQuerySafeAsync<List<WfExtState>>(RequestQueries.getExtStates);
        if (extStateResponse.HasErrors || extStateResponse.Result == null)
        {
            if (tolerateStatusErrors)
            {
                return status;
            }

            throw new InvalidOperationException("Could not fetch external workflow states.");
        }

        string? mappedStatus = ExtStateHandler.GetPreferredExternalStateName(extStateResponse.Result, stateId, true);
        if (!string.IsNullOrWhiteSpace(mappedStatus))
        {
            status = mappedStatus;
        }

        return status;
    }

    /// <summary>
    /// Returns the newest non-empty ticket-level comment text.
    /// </summary>
    private static string GetLatestTicketComment(WfTicket ticket)
    {
        return ticket.Comments?
            .Where(comment => comment?.Comment != null && !string.IsNullOrWhiteSpace(comment.Comment.CommentText))
            .OrderByDescending(comment => comment!.Comment.CreationDate)
            .Select(comment => comment!.Comment.CommentText)
            .FirstOrDefault() ?? string.Empty;
    }
}
