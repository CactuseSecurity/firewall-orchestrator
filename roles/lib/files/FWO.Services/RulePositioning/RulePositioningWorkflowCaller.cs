using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.RulePositioning;
using FWO.Data.Workflow;
using FWO.Logging;

namespace FWO.Services.RulePositioning;

/// <summary>Calculates and persists semantic positions without changing workflow state.</summary>
public sealed class RulePositioningWorkflowCaller : IRulePositioningWorkflowCaller
{
    private const string kLogTitle = "Rule positioning";

    private readonly ApiConnection apiConnection;
    private readonly RulePositioningManager positioningManager;
    private readonly DeviceSpecificSettingsManager settingsManager;
    private readonly GlobalConfig startupGlobalConfig;

    /// <summary>Creates an independently callable rule-positioning service.</summary>
    public RulePositioningWorkflowCaller(
        ApiConnection apiConnection,
        RulePositioningManager positioningManager,
        DeviceSpecificSettingsManager settingsManager,
        GlobalConfig startupGlobalConfig)
    {
        this.apiConnection = apiConnection ?? throw new ArgumentNullException(nameof(apiConnection));
        this.positioningManager = positioningManager ?? throw new ArgumentNullException(nameof(positioningManager));
        this.settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
        this.startupGlobalConfig = startupGlobalConfig ?? throw new ArgumentNullException(nameof(startupGlobalConfig));
    }

    /// <inheritdoc />
    public async Task<RulePositioningWorkflowOutcome> CalculateAndPersistAsync(
        WfReqTask requestTask,
        WfImplTask implementationTask,
        CancellationToken cancellationToken)
    {
        if (!IsApplicable(requestTask, implementationTask))
        {
            return LoggedOutcome(
                implementationTask?.Id ?? 0,
                RulePositioningWorkflowStatus.NotApplicable,
                null);
        }

        RulePositioningStepTracker tracker = RulePositioningStepTracker.Start($"Implementation task {implementationTask.Id}");
        if (cancellationToken.IsCancellationRequested)
        {
            // the time limit of the operation was used up by earlier tasks: no attempt is counted, but the task is retried
            return await RecordTimeoutAsync(requestTask, implementationTask, tracker);
        }
        if (!await RecordStartAsync(implementationTask))
        {
            return LoggedOutcome(implementationTask.Id, RulePositioningWorkflowStatus.TargetChanged, tracker);
        }
        try
        {
            return await CalculateAndStoreAsync(requestTask, implementationTask, tracker, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return await RecordTimeoutAsync(requestTask, implementationTask, tracker);
        }
    }

    /// <summary>Loads the context, calculates the position and stores it or the failure.</summary>
    private async Task<RulePositioningWorkflowOutcome> CalculateAndStoreAsync(
        WfReqTask requestTask,
        WfImplTask implementationTask,
        RulePositioningStepTracker tracker,
        CancellationToken cancellationToken)
    {
        RulePositioningFailure failure;
        try
        {
            RulePositioningContext context = await LoadContextAsync(requestTask, implementationTask, cancellationToken);
            RulePositioningResult calculation = await positioningManager.CalculateAsync(
                context,
                cancellationToken);
            if (calculation is RulePositioningSuccess success)
            {
                return await PersistAsync(
                    implementationTask,
                    success.Position,
                    RulePositioningWorkflowStatus.Stored,
                    null,
                    tracker);
            }

            failure = calculation as RulePositioningFailure
                ?? new RulePositioningFailure(RulePositioningFailureCategory.CalculationFailed);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            failure = new RulePositioningFailure(RulePositioningFailureCategory.CalculationFailed);
        }

        LogCalculationFailure(requestTask, implementationTask, failure);
        return await PersistAsync(
            implementationTask,
            null,
            RulePositioningWorkflowStatus.ClearedAfterFailure,
            failure.Category,
            tracker);
    }

    /// <summary>Loads gateway, settings, ticket tasks and configuration of one calculation.</summary>
    private async Task<RulePositioningContext> LoadContextAsync(
        WfReqTask requestTask,
        WfImplTask implementationTask,
        CancellationToken cancellationToken)
    {
        using IDisposable step = RulePositioningStepTracker.Step("context read");
        cancellationToken.ThrowIfCancellationRequested();
        (Device Gateway, Management Management) target = await LoadTargetAsync(
            requestTask,
            implementationTask).WaitAsync(cancellationToken);
        DeviceSpecificSettingsLevel<GatewayDeviceSpecificSettings> settings =
            await settingsManager.LoadLevelAsync<GatewayDeviceSpecificSettings>(
                DeviceSpecificScopePath.ForGateway(target.Management, target.Gateway)).WaitAsync(cancellationToken);
        IReadOnlyCollection<WfReqTask>? ticketTasks = await LoadTicketTasksIfRequiredAsync(
            requestTask,
            settings.Settings.PositioningAlgorithm,
            cancellationToken);
        RulePositioningConfiguration? configuration = await LoadConfigurationIfRequiredAsync(
            settings.Settings.PositioningAlgorithm,
            cancellationToken);

        return new RulePositioningContext(
            implementationTask,
            requestTask,
            target.Gateway,
            target.Management,
            settings.Settings,
            ticketTasks,
            configuration);
    }

    /// <summary>
    /// Marks the start of an attempt, so a stop of the middleware during it leaves a task to retry.
    /// </summary>
    /// <returns>False if the gateway or management of the task was changed since it was loaded, so the attempt is void.</returns>
    private async Task<bool> RecordStartAsync(WfImplTask implementationTask)
    {
        RulePositioningTarget target = RulePositioningTarget.Of(implementationTask);
        int? affectedRows = await WriteForTargetAsync(
            RequestQueries.startImplementationTaskRulePositioning,
            new { id = implementationTask.Id, gateway = target.GatewayCondition, management = target.ManagementCondition, time = DateTime.UtcNow });
        if (affectedRows == null)
        {
            Log.WriteWarning(kLogTitle, $"The start of the rule positioning of implementation task {implementationTask.Id} could not be recorded.");
        }
        return affectedRows != 0;
    }

    /// <summary>Records that the calculation did not end in time, so that it is retried, and logs the running step.</summary>
    private async Task<RulePositioningWorkflowOutcome> RecordTimeoutAsync(
        WfReqTask requestTask,
        WfImplTask implementationTask,
        RulePositioningStepTracker tracker)
    {
        Log.WriteWarning(
            kLogTitle,
            $"Rule positioning timed out for implementation task {implementationTask.Id}, " +
            $"request task {requestTask.Id}, ticket {requestTask.TicketId}, gateway {implementationTask.DeviceId ?? 0} " +
            $"after {tracker.Elapsed.TotalSeconds:F1} s in step '{tracker.CurrentStep}'; it is retried later.");
        int? affectedRows = await UpdateStatusAsync(
            implementationTask.Id,
            RulePositioningTarget.Of(implementationTask),
            RulePositioningTaskStatus.kTimedOut);
        return LoggedOutcome(implementationTask.Id, StatusOfWrite(affectedRows, RulePositioningWorkflowStatus.TimedOut), tracker);
    }

    /// <inheritdoc />
    public async Task<bool> RecordNotRetriedAsync(long implementationTaskId, RulePositioningTarget target)
    {
        return await UpdateStatusAsync(
            implementationTaskId,
            target,
            RulePositioningTaskStatus.kFailed,
            RulePositioningFailureCategory.UnsupportedTask) > 0;
    }

    /// <summary>Writes a positioning status without changing the stored position.</summary>
    /// <returns>Number of tasks written, 0 if the target was changed; null if the write failed.</returns>
    private Task<int?> UpdateStatusAsync(
        long implementationTaskId,
        RulePositioningTarget target,
        string status,
        RulePositioningFailureCategory? failureCategory = null)
    {
        return WriteForTargetAsync(
            RequestQueries.updateImplementationTaskRulePositioningStatus,
            new
            {
                id = implementationTaskId,
                gateway = target.GatewayCondition,
                management = target.ManagementCondition,
                status,
                failure = failureCategory?.ToString(),
                time = DateTime.UtcNow
            });
    }

    /// <summary>
    /// Writes positioning columns of an implementation task only while it still has the gateway and management they
    /// were determined for: a planner may change either while the position is calculated, and the database then
    /// discards the position and marks the task for a new calculation, which a late write must not overwrite.
    /// </summary>
    /// <returns>Number of tasks written, 0 if the target was changed; null if the write failed.</returns>
    private async Task<int?> WriteForTargetAsync(string mutation, object variables)
    {
        try
        {
            return (await apiConnection.SendQueryAsync<ReturnId>(mutation, variables)).AffectedRows;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Outcome of a positioning write.</summary>
    private static RulePositioningWorkflowStatus StatusOfWrite(int? affectedRows, RulePositioningWorkflowStatus successfulStatus) =>
        affectedRows switch
        {
            null => RulePositioningWorkflowStatus.PersistenceFailed,
            0 => RulePositioningWorkflowStatus.TargetChanged,
            _ => successfulStatus
        };

    /// <summary>Writes one correlated summary using a known cause when available.</summary>
    private static void LogCalculationFailure(
        WfReqTask requestTask,
        WfImplTask implementationTask,
        RulePositioningFailure failure)
    {
        string technicalSummary = failure.TechnicalDiagnostic ?? failure.Diagnostic;
        Log.WriteError(
            kLogTitle,
            $"Rule positioning failed for implementation task {implementationTask.Id}, " +
            $"request task {requestTask.Id}, ticket {requestTask.TicketId}, " +
            $"gateway {implementationTask.DeviceId ?? 0}: {failure.Category}; {technicalSummary}");
    }

    /// <summary>Loads one current immutable global-settings snapshot for customer positioning.</summary>
    private async Task<RulePositioningConfiguration?> LoadConfigurationIfRequiredAsync(
        ProvisioningPositioningAlgorithm algorithm,
        CancellationToken cancellationToken)
    {
        if (algorithm != ProvisioningPositioningAlgorithm.CheckPointLayerGuardEndOfZonePairSection)
        {
            return null;
        }

        using GlobalConfig currentConfig = await startupGlobalConfig
            .WithCurrentConfigItemsAsync(apiConnection)
            .WaitAsync(cancellationToken);
        return new RulePositioningConfiguration(
            currentConfig.DesignatedZoneMatrixId,
            currentConfig.AutoCalculateInternetZone,
            currentConfig.GetText("internet_local_zone"));
    }

    /// <summary>Loads and validates the ticket container only for ticket-aware positioning.</summary>
    private async Task<IReadOnlyCollection<WfReqTask>?> LoadTicketTasksIfRequiredAsync(
        WfReqTask requestTask,
        ProvisioningPositioningAlgorithm algorithm,
        CancellationToken cancellationToken)
    {
        if (algorithm != ProvisioningPositioningAlgorithm.CheckPointLayerGuardEndOfZonePairSection)
        {
            return null;
        }
        if (requestTask.TicketId <= 0)
        {
            throw new InvalidOperationException("The rule-positioning ticket context is invalid.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        WfTicket? ticket = await apiConnection.SendQueryAsync<WfTicket>(
            RequestQueries.getTicketById,
            new { id = requestTask.TicketId }).WaitAsync(cancellationToken);
        if (ticket == null || ticket.Id != requestTask.TicketId || ticket.Tasks == null)
        {
            throw new InvalidOperationException("The rule-positioning ticket is unavailable or inconsistent.");
        }

        List<WfReqTask> tasks = [.. ticket.Tasks.Where(task =>
                IsValidTicketTask(task, ticket.Id))
            .OrderBy(task => task.TaskNumber).ThenBy(task => task.Id)];
        if (tasks.Count(task => task.Id == requestTask.Id) != 1)
        {
            throw new InvalidOperationException("The rule-positioning ticket does not contain the request task.");
        }
        return tasks.AsReadOnly();
    }

    /// <summary>Checks one task against the loaded ticket container.</summary>
    private static bool IsValidTicketTask(WfReqTask? task, long ticketId) =>
        task != null && task.Id > 0 && task.TaskNumber > 0 &&
        task.TicketId == ticketId;

    /// <summary>Checks task shape and identity before loading any external context.</summary>
    public bool IsApplicable(WfReqTask? requestTask, WfImplTask? implementationTask)
    {
        return RulePositioningContextValidator.IsApplicable(requestTask, implementationTask);
    }

    /// <summary>Loads exactly one gateway and resolves its canonical target management.</summary>
    private async Task<(Device Gateway, Management Management)> LoadTargetAsync(
        WfReqTask requestTask,
        WfImplTask implementationTask)
    {
        int gatewayId = implementationTask.DeviceId!.Value;
        List<Device> gateways = await apiConnection.SendQueryAsync<List<Device>>(
            DeviceQueries.getImplementationTaskGatewayTarget,
            new { gatewayId });
        if (gateways.Count != 1 ||
            !WfImplTaskTargetManagementResolver.TryResolveManagementId(
                requestTask,
                implementationTask,
                gateways[0],
                out int managementId) ||
            gateways[0].Management.Id != managementId)
        {
            throw new InvalidOperationException("The rule-positioning target is unavailable or inconsistent.");
        }

        return (gateways[0], gateways[0].Management);
    }

    /// <summary>
    /// Stores or clears one position with its status. Runs even when the time limit has just passed, so that a
    /// calculated result is not lost.
    /// </summary>
    private async Task<RulePositioningWorkflowOutcome> PersistAsync(
        WfImplTask implementationTask,
        RulePosition? position,
        RulePositioningWorkflowStatus successfulStatus,
        RulePositioningFailureCategory? failureCategory,
        RulePositioningStepTracker tracker)
    {
        RulePositioningTarget target = RulePositioningTarget.Of(implementationTask);
        int? affectedRows = await WriteForTargetAsync(
            RequestQueries.updateImplementationTaskRulePosition,
            new
            {
                id = implementationTask.Id,
                gateway = target.GatewayCondition,
                management = target.ManagementCondition,
                rulePosition = position,
                status = position != null ? RulePositioningTaskStatus.kStored : RulePositioningTaskStatus.kFailed,
                failure = failureCategory?.ToString(),
                time = DateTime.UtcNow
            });
        return LoggedOutcome(implementationTask.Id, StatusOfWrite(affectedRows, successfulStatus), tracker, failureCategory);
    }

    /// <summary>Logs only identifiers, stable typed outcome data and the duration.</summary>
    private static RulePositioningWorkflowOutcome LoggedOutcome(
        long implementationTaskId,
        RulePositioningWorkflowStatus status,
        RulePositioningStepTracker? tracker,
        RulePositioningFailureCategory? failureCategory = null)
    {
        string category = failureCategory?.ToString() ?? "None";
        string duration = tracker != null ? $" after {tracker.Elapsed.TotalSeconds:F1} s" : "";
        Log.WriteInfo(
            kLogTitle,
            $"Implementation task {implementationTaskId}: {status}{duration}; failure category: {category}.");
        return new RulePositioningWorkflowOutcome(status, failureCategory);
    }
}
