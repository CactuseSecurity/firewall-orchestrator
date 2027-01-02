using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Workflow;
using FWO.ExternalSystems.FirewallWrite;
using FWO.Logging;
using FWO.Services.PathAnalysis;

namespace FWO.Services.Workflow
{
    /// <summary>
    /// Decides with the device specific settings autoPlanImplementation and autoPlanImplementationForRules which
    /// implementation tasks are created automatically, and determines the gateways of access tasks.
    /// </summary>
    public partial class WfHandler
    {
        private const string kAutoPlanLogTitle = "Auto Plan Implementation";

        /// <summary>
        /// Effective auto plan settings resolved in the current creation run, by scope type and id (null for global).
        /// </summary>
        private readonly Dictionary<(DeviceSpecificScopeType ScopeType, int? Id), GlobalDeviceSpecificSettings> autoPlanCache = [];

        /// <summary>
        /// Whether resolving the settings failed in the current creation run; it is not retried for every further task.
        /// </summary>
        private bool autoPlanResolveFailed;

        /// <summary>
        /// Replaces the path analyzer selected by the configuration; used by tests.
        /// </summary>
        internal IPathAnalyzer? PathAnalyzerOverride { get; set; }

        /// <summary>
        /// Replaces the resolved auto plan settings of all levels; used by tests that check other parts of the creation.
        /// </summary>
        internal GlobalDeviceSpecificSettings? AutoPlanSettingsOverride { get; set; }

        /// <summary>
        /// No gateways or managements to resolve, only the global settings.
        /// </summary>
        private static readonly List<int> kNoIds = [];

        /// <summary>
        /// Settings applied when no settings could be resolved: auto plan Yes, for rules No.
        /// </summary>
        private static readonly GlobalDeviceSpecificSettings kDefaultAutoPlanSettings = new();

        private static readonly List<string> kRuleTaskTypes =
            [WfTaskType.access.ToString(), WfTaskType.rule_modify.ToString(), WfTaskType.rule_delete.ToString()];

        /// <summary>
        /// Returns whether a task type orders a rule, so that autoPlanImplementationForRules applies to it.
        /// </summary>
        public static bool IsRuleTaskType(string taskType)
        {
            return kRuleTaskTypes.Contains(taskType);
        }

        private void ResetAutoPlanCache()
        {
            autoPlanCache.Clear();
            autoPlanResolveFailed = false;
        }

        /// <summary>
        /// Creates the implementation tasks of an access task: one per entered or found gateway whose settings allow the
        /// automatic creation and whose implementation mode for new rules is Automatic, or one without gateway when all
        /// devices are selected and one task is wanted for them. When no gateway can be determined at all, the
        /// fallback task without gateway is created. Gateways ignored in workflows get none, and no fallback either.
        /// If the gateways cannot be determined completely, because the members of a Flow catalog group behind a source
        /// or destination could not be read, no implementation task is created and the user is told: the tasks of some
        /// gateways only would keep a later run from creating those of the others.
        /// </summary>
        /// <param name="reqTask">Access task to create the implementation tasks for.</param>
        private async Task AutoCreateAccessImplTasks(WfReqTask reqTask)
        {
            if (reqTask.HasAllDevicesSelected() && Devices.Count > 0 && WorkflowDevices.Count == 0)
            {
                Log.WriteInfo(kAutoPlanLogTitle, $"No implementation task created for request task {reqTask.Id}: all gateways are ignored in workflows.");
                return;
            }
            List<int?>? determinedTargets = await DetermineAccessTargets(reqTask);
            if (determinedTargets == null)
            {
                ReportUnresolvedGroupsOnAutoPlan(reqTask);
                return;
            }
            List<int?> targets = determinedTargets;
            // the fallback is only for a missing target, not for targets planned manually or ignored in workflows
            bool noTargetFound = targets.Count == 0;
            targets = await DropIgnoredGateways(reqTask, targets);
            List<int> targetDeviceIds = [.. targets.OfType<int>()];
            await EnsureAutoPlanSettings(targetDeviceIds, kNoIds);
            // before the auto plan filter: a manual gateway needs the hint also when its rules are not auto planned
            await AddNewRulesDisabledHintForManualGateways(reqTask, targets);
            targets = [.. targets.Where(deviceId => IsAutoPlanned(true, DeviceSpecificScopeType.Gateway, deviceId))];
            targets = await FilterAutomaticRuleTargets(reqTask, targets);
            List<int> deviceIds = [.. targets.OfType<int>()];
            if (targets.Contains(null))
            {
                await CreateAccessImplTask(reqTask, null, false);
            }
            await CreateImplTasksForDevices(reqTask, deviceIds);
            if (noTargetFound && reqTask.ImplementationTasks.Count == 0)
            {
                await CreateFallbackImplTask(reqTask);
            }
        }

        /// <summary>
        /// Returns the gateways of an access task: entered devices take precedence; an access task of a management that
        /// writes labels (Guardicore) gets the gateway of its management; otherwise the path analysis algorithm decides.
        /// The gateways the algorithm finds for an access task with management are limited to that management and its
        /// hierarchy (<see cref="WfRequestManagementScope"/>), as the request task orders the rule there only; so are the
        /// gateways "all devices" stands for. Gateways entered one by one outside of it are reported when the
        /// implementation tasks are created. A null entry stands for one implementation task without gateway.
        /// </summary>
        /// <returns>The targets; null if the algorithm could not determine them completely, see
        /// <see cref="GetAlgorithmDeviceIds"/>.</returns>
        private async Task<List<int?>?> DetermineAccessTargets(WfReqTask reqTask)
        {
            if (reqTask.HasAllDevicesSelected() && userConfig.ReqDeviceInput == ReqDeviceInputOptions.oneTaskForAllDevices)
            {
                return [null];
            }
            if (reqTask.GetDeviceList().Count > 0)
            {
                List<int> enteredDeviceIds = [.. reqTask.GetResolvedDeviceList(WorkflowDevices).Distinct()];
                if (reqTask.HasAllDevicesSelected())
                {
                    enteredDeviceIds = await KeepDerivedGatewaysWithinRequestManagement(reqTask, enteredDeviceIds, "selected as all devices");
                }
                return [.. enteredDeviceIds.Select(deviceId => (int?)deviceId)];
            }
            List<int>? labelWriterGateway = await GetLabelWriterGateway(reqTask);
            if (labelWriterGateway != null)
            {
                return [.. labelWriterGateway.Select(deviceId => (int?)deviceId)];
            }
            IReadOnlySet<int>? managementIds = await GetManagementsOfRequestTask(reqTask);
            List<int>? algorithmDeviceIds = await GetAlgorithmDeviceIds(reqTask, managementIds);
            if (algorithmDeviceIds == null)
            {
                return null;
            }
            List<int> gatewayIds = KeepGatewaysOfManagements(reqTask, algorithmDeviceIds, managementIds);
            return [.. gatewayIds.Select(deviceId => (int?)deviceId)];
        }

        /// <summary>
        /// Returns the managements the implementation tasks of a request task may be implemented on, see
        /// <see cref="WfRequestManagementScope"/>: its management with its super- and sub-managements.
        /// </summary>
        /// <returns>Null for a request task without management, whose gateways may belong to any management.</returns>
        private async Task<IReadOnlySet<int>?> GetManagementsOfRequestTask(WfReqTask reqTask)
        {
            if (reqTask.ManagementId is not > 0)
            {
                return null;
            }
            await EnsureManagementHierarchyLoaded();
            return WfRequestManagementScope.ManagementsOf(reqTask.ManagementId, Managements);
        }

        /// <summary>
        /// Keeps the gateways found by the path analysis that belong to one of the given managements; a gateway that is
        /// not loaded cannot be assigned and is left out as well. If none is left, the fallback task without gateway
        /// applies, which is implemented on the management of the request task.
        /// </summary>
        /// <param name="reqTask">Access task the gateways were found for.</param>
        /// <param name="deviceIds">Gateways found by the path analysis.</param>
        /// <param name="managementIds">Managements of the request task; null keeps every gateway.</param>
        private List<int> KeepGatewaysOfManagements(WfReqTask reqTask, List<int> deviceIds, IReadOnlySet<int>? managementIds)
        {
            if (managementIds == null)
            {
                return deviceIds;
            }
            List<int> keptDeviceIds = [.. deviceIds.Where(deviceId => GetManagementIdOfDevice(deviceId) is int managementId
                && managementIds.Contains(managementId))];
            List<int> droppedDeviceIds = [.. deviceIds.Except(keptDeviceIds)];
            if (droppedDeviceIds.Count > 0)
            {
                Log.WriteInfo(kAutoPlanLogTitle, $"Request task {reqTask.Id} of management {reqTask.ManagementId}: no implementation task " +
                    $"on gateways {string.Join(", ", droppedDeviceIds)} found by the path analysis, as they belong to other managements.");
            }
            return keptDeviceIds;
        }

        /// <summary>
        /// Returns the gateway an access task of a management that writes labels (Guardicore) is implemented on. Such a
        /// management enforces its policy on the hosts and has no gateway in a network path, so the path analysis cannot
        /// find it: the rule is written once, on the gateway of the management (the first one, if it has several).
        /// </summary>
        /// <returns>
        /// Null if the task has no management or its management does not write labels; an empty list if the management
        /// has no gateway, so the fallback task without gateway applies.
        /// </returns>
        private async Task<List<int>?> GetLabelWriterGateway(WfReqTask reqTask)
        {
            if (reqTask.ManagementId is not int managementId || managementId <= 0)
            {
                return null;
            }
            await EnsureDevicesLoaded();
            List<Device> gateways = [.. Devices.Where(device => device.Management.Id == managementId).OrderBy(device => device.Id)];
            DeviceType? deviceType = gateways.FirstOrDefault()?.Management.DeviceType;
            if (deviceType == null)
            {
                await EnsureManagementHierarchyLoaded();
                deviceType = Managements.Find(management => management.Id == managementId)?.DeviceType;
            }
            if (deviceType == null || !FirewallVendors.WritesLabels(deviceType.Id))
            {
                return null;
            }
            return gateways.Count > 0 ? [gateways[0].Id] : [];
        }

        /// <summary>
        /// Loads the managements unless they are already loaded, e.g. by the UI initialization; the middleware server does
        /// not load them at initialization.
        /// </summary>
        /// <returns>False if loading them failed; true if they are loaded, or there is no api connection to load them.</returns>
        private async Task<bool> EnsureManagementHierarchyLoaded()
        {
            if (Managements.Count > 0 || apiConnection == null)
            {
                return true;
            }
            try
            {
                Managements = await apiConnection.SendQueryAsync<List<Management>>(DeviceQueries.getManagementHierarchy) ?? [];
                return true;
            }
            catch (Exception exception)
            {
                Log.WriteError(kAutoPlanLogTitle, "Could not load the managements with their hierarchy.", exception);
                return false;
            }
        }

        /// <summary>
        /// Runs the configured path analysis algorithm on the sources and destinations of the request task; their
        /// addresses are resolved only for an algorithm that uses them. A failing analysis is logged and finds no
        /// gateway, so the fallback applies instead of aborting the state change.
        /// </summary>
        /// <param name="reqTask">The access task.</param>
        /// <param name="managementIds">Managements of the request task, which the algorithms selecting gateways without
        /// a path select from; null for all managements.</param>
        /// <returns>The gateways found; null if the addresses are not <see cref="PathAnalysisRanges.Complete"/>, as the
        /// gateways of the missing group members would be left out.</returns>
        private async Task<List<int>?> GetAlgorithmDeviceIds(WfReqTask reqTask, IReadOnlySet<int>? managementIds)
        {
            IPathAnalyzer? analyzer = CreatePathAnalyzer();
            if (analyzer == null)
            {
                Log.WriteWarning(kAutoPlanLogTitle, $"No path analysis possible for request task {reqTask.Id}: no configuration or API connection.");
                return [];
            }
            try
            {
                // only resolved if the algorithm needs them, as the catalog groups may be resolved by the middleware
                PathAnalysisRanges ranges = analyzer.UsesAddresses ? await GetPathAnalysisRanges(reqTask) : new();
                if (!ranges.Complete)
                {
                    return null;
                }
                PathAnalysisRequest request = new()
                {
                    Sources = ranges.Sources,
                    Destinations = ranges.Destinations,
                    ManagementIds = managementIds
                };
                PathAnalysisResult result = await analyzer.AnalyzeAsync(request);
                return [.. result.Devices.Select(device => device.Id).Distinct()];
            }
            catch (Exception exception)
            {
                Log.WriteError(kAutoPlanLogTitle, $"Path analysis failed for request task {reqTask.Id}; no gateway found.", exception);
                return [];
            }
        }

        /// <summary>
        /// Logs and tells the user that no implementation task was created for an access task, as the members of a Flow
        /// catalog group behind a source or destination could not be read.
        /// </summary>
        private void ReportUnresolvedGroupsOnAutoPlan(WfReqTask reqTask)
        {
            Log.WriteWarning(kAutoPlanLogTitle, $"No implementation task created for request task {reqTask.Id}: the members of a " +
                "Flow catalog group of its sources or destinations could not be read, so its gateways are not known completely.");
            DisplayMessageInUi(null, userConfig.GetText("implementation"),
                string.Format(userConfig.GetText("auto_plan_groups_unresolved"), reqTask.Title), true);
        }

        private IPathAnalyzer? CreatePathAnalyzer()
        {
            if (PathAnalyzerOverride != null)
            {
                return PathAnalyzerOverride;
            }
            if (apiConnection == null || userConfig.GlobalConfig == null)
            {
                return null;
            }
            return new PathAnalyzerFactory(apiConnection, userConfig.GlobalConfig).Create();
        }

        /// <summary>
        /// Creates the single implementation task of a request task that needs no gateway determination: rule_modify and
        /// rule_delete with the gateway of the rule, every other non-access and non-object task type without gateway.
        /// Created only if the settings of the gateway, or the global settings without gateway, allow it; for rule tasks
        /// the implementation mode for rules must be Automatic as well. A rule gateway ignored in workflows gets none.
        /// </summary>
        private async Task AutoCreateSingleImplTask(WfReqTask reqTask)
        {
            int ruleDeviceId = IsRuleTaskType(reqTask.TaskType) ? reqTask.GetRuleDeviceId() : 0;
            int? deviceId = ruleDeviceId > 0 ? ruleDeviceId : null;
            if (IgnoredInWorkflows.IsGatewayIgnored(deviceId))
            {
                Log.WriteInfo(kAutoPlanLogTitle, $"No implementation task created for request task {reqTask.Id}: gateway {deviceId} is ignored in workflows.");
                return;
            }
            if (reqTask.ImplementationTasks.Count == 0 && await IsAutoPlannedForDevice(reqTask, deviceId)
                && await IsImplementedAutomaticallyOnDevice(reqTask, deviceId))
            {
                await CreateGenericImplTask(reqTask);
            }
        }

        /// <summary>
        /// Returns whether a rule task is implemented automatically on a gateway, or with the global settings when
        /// there is no gateway; other task types have no implementation mode here.
        /// </summary>
        private async Task<bool> IsImplementedAutomaticallyOnDevice(WfReqTask reqTask, int? deviceId)
        {
            if (!IsRuleTaskType(reqTask.TaskType))
            {
                return true;
            }
            List<int?> targets = [deviceId];
            return (await FilterAutomaticRuleTargets(reqTask, targets)).Count > 0;
        }

        /// <summary>
        /// Returns whether the implementation tasks of a request task are created automatically on a gateway, or with the
        /// global settings when there is no gateway.
        /// </summary>
        private async Task<bool> IsAutoPlannedForDevice(WfReqTask reqTask, int? deviceId)
        {
            List<int> deviceIds = deviceId == null ? [] : [deviceId.Value];
            await EnsureAutoPlanSettings(deviceIds, kNoIds);
            return IsAutoPlanned(IsRuleTaskType(reqTask.TaskType), DeviceSpecificScopeType.Gateway, deviceId);
        }

        /// <summary>
        /// Keeps the target managements of an object task whose settings allow the automatic creation.
        /// </summary>
        private async Task<List<Management>> FilterAutoPlannedManagements(List<Management> targets)
        {
            List<int> targetManagementIds = [.. targets.Select(target => target.Id)];
            await EnsureAutoPlanSettings(kNoIds, targetManagementIds);
            return [.. targets.Where(target => IsAutoPlanned(false, DeviceSpecificScopeType.Management, target.Id))];
        }

        /// <summary>
        /// Creates one implementation task without gateway or management when the automatic creation found no target,
        /// so that the ticket does not get stuck without implementation task. Only done when the global settings allow
        /// the automatic creation.
        /// </summary>
        private async Task CreateFallbackImplTask(WfReqTask reqTask)
        {
            if (!await IsAutoPlannedForDevice(reqTask, null) || !await IsImplementedAutomaticallyOnDevice(reqTask, null))
            {
                return;
            }
            Log.WriteWarning(kAutoPlanLogTitle, $"No target found for request task {reqTask.Id} ({reqTask.TaskType}); " +
                "creating one implementation task without gateway or management.");
            await CreateGenericImplTask(reqTask);
        }

        /// <summary>
        /// Returns whether implementation tasks are created automatically on a level. A level that was not resolved
        /// inherits the global settings; without any resolved settings the defaults apply, so rule tasks are not
        /// created automatically against the settings of an administrator. A person creating them by a button decides
        /// instead of the settings.
        /// </summary>
        private bool IsAutoPlanned(bool isRuleTask, DeviceSpecificScopeType scopeType, int? id)
        {
            return implTaskCreationByButton || GetResolvedSettings(scopeType, id).IsAutoPlanned(isRuleTask);
        }

        /// <summary>
        /// Lets unknown gateways and managements inherit the global settings, so they are not queried again in this run.
        /// </summary>
        private void CacheUnknownLevelsAsGlobal(List<int> deviceIds, List<int> managementIds)
        {
            GlobalDeviceSpecificSettings globalSettings = autoPlanCache[(DeviceSpecificScopeType.Global, null)];
            foreach (int deviceId in deviceIds)
            {
                autoPlanCache.TryAdd((DeviceSpecificScopeType.Gateway, deviceId), globalSettings);
            }
            foreach (int managementId in managementIds)
            {
                autoPlanCache.TryAdd((DeviceSpecificScopeType.Management, managementId), globalSettings);
            }
        }

        /// <summary>
        /// Resolves the settings of the given gateways and managements not resolved yet in this run, together with the
        /// global settings, through the own api connection: in the state action it runs in the middleware with the rights
        /// of the middleware server, in the monitoring of an admin with the admin's rights. A failure is logged; the
        /// defaults then apply to all levels.
        /// </summary>
        private async Task EnsureAutoPlanSettings(List<int> deviceIds, List<int> managementIds)
        {
            List<int> missingDeviceIds = [.. deviceIds.Distinct().Where(id => !autoPlanCache.ContainsKey((DeviceSpecificScopeType.Gateway, id)))];
            List<int> missingManagementIds = [.. managementIds.Distinct().Where(id => !autoPlanCache.ContainsKey((DeviceSpecificScopeType.Management, id)))];
            bool allResolved = missingDeviceIds.Count == 0 && missingManagementIds.Count == 0 && autoPlanCache.ContainsKey((DeviceSpecificScopeType.Global, null));
            if (allResolved || autoPlanResolveFailed || AutoPlanSettingsOverride != null)
            {
                return;
            }
            if (apiConnection == null)
            {
                Log.WriteWarning(kAutoPlanLogTitle, "Auto plan settings cannot be resolved without api connection; the default auto plan settings apply.");
                return;
            }
            try
            {
                await EnsureDevicesLoaded();
                List<Device> missingGateways = [.. Devices.Where(device => missingDeviceIds.Contains(device.Id))];
                Dictionary<(DeviceSpecificScopeType ScopeType, int? Id), GlobalDeviceSpecificSettings> settings =
                    await new ImplTaskAutoPlanResolver(apiConnection).Resolve(missingGateways, missingManagementIds);
                foreach (KeyValuePair<(DeviceSpecificScopeType ScopeType, int? Id), GlobalDeviceSpecificSettings> setting in settings)
                {
                    autoPlanCache[setting.Key] = setting.Value;
                }
                CacheUnknownLevelsAsGlobal(missingDeviceIds, missingManagementIds);
            }
            catch (Exception exception)
            {
                autoPlanResolveFailed = true;
                Log.WriteError(kAutoPlanLogTitle, "Could not resolve the auto plan settings; the default auto plan settings apply.", exception);
            }
        }
    }
}
