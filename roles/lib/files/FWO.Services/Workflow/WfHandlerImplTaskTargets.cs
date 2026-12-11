using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Data.Workflow;
using FWO.Logging;
using RestSharp;

namespace FWO.Services.Workflow
{
    /// <summary>
    /// Creates object tasks (groups and single objects) per target management of the device specific settings and
    /// hosts the action creating the missing implementation tasks of a ticket.
    /// </summary>
    public partial class WfHandler
    {
        private const string kImplTaskTargetsLogTitle = "Implementation Tasks";

        /// <summary>
        /// Upper bound of the pages requested from the middleware for one target lookup, so a middleware that keeps
        /// announcing further pages cannot keep the ui in an endless loop.
        /// </summary>
        private const int kMaxImplTaskTargetPages = 100;

        /// <summary>
        /// Stands for the request management of an object task without management: its targets are taken from every
        /// hierarchy of managements.
        /// </summary>
        private const int kAllManagements = 0;

        /// <summary>
        /// Target managements resolved in the current creation run, by request management and kind of ordered
        /// objects (true for services).
        /// </summary>
        private readonly Dictionary<(int ManagementId, ObjectTaskKind Kind), List<Management>> objectTargetCache = [];

        /// <summary>
        /// Creates the implementation tasks still missing for every open request task of a ticket, on the gateways and
        /// managements whose auto plan device specific settings allow it. This state action is the only place where
        /// implementation tasks are created automatically. Existing implementation tasks are kept; a gateway or
        /// management that already has one is skipped.
        /// </summary>
        /// <param name="ticket">Ticket whose request tasks get their implementation tasks.</param>
        /// <param name="scopeTask">Request task the action runs for in the request task scope: only this task gets its
        /// implementation tasks, a bundled task together with its bundle once every member of the bundle has reached
        /// the state of this task. Null in the ticket scope, where every open request task gets them.</param>
        /// <param name="byButton">True if a person triggered the action by a button: targets whose settings leave the
        /// creation to a planner (automatic creation off) or the implementation to a person (Manual) get implementation
        /// tasks as well. Targets handed to an external ticket system never do.</param>
        /// <returns>The number of created implementation tasks.</returns>
        public async Task<int> CreateMissingImplTasksForTicket(WfTicket ticket, WfReqTask? scopeTask = null, bool byButton = false)
        {
            implTaskCreationByButton = byButton;
            try
            {
                return await CreateMissingImplTasks(ticket, scopeTask);
            }
            finally
            {
                implTaskCreationByButton = false;
            }
        }

        /// <summary>Creates the implementation tasks still missing for the request tasks in scope; returns the number created.</summary>
        private async Task<int> CreateMissingImplTasks(WfTicket ticket, WfReqTask? scopeTask)
        {
            SetTicketEnv(ticket);
            if (scopeTask != null)
            {
                SyncActTicketFromReqTask(scopeTask);
            }
            int previousCount = CountImplTasks(ActTicket);
            List<WfReqTask> openTasks = [.. ActTicket.Tasks.Where(RequestTaskIsOpen)];
            if (scopeTask != null)
            {
                openTasks = TasksOfRequestTaskScope(openTasks, scopeTask);
            }
            foreach (WfReqTask task in await RequestTasksForInitialImplCreation(openTasks, includeExistingImplementationTasks: true))
            {
                await AutoCreateImplTasks(task);
                SyncActTicketFromReqTask(task);
            }
            int createdCount = Math.Max(0, CountImplTasks(ActTicket) - previousCount);
            Log.WriteInfo(kImplTaskTargetsLogTitle, $"Created {createdCount} implementation tasks for ticket {ActTicket.Id}, " +
                $"considering {CountBundles(ActTicket)} task bundles.");
            return createdCount;
        }

        /// <summary>
        /// Returns the open request tasks the action handles in the request task scope: the task itself, or with
        /// bundling its whole bundle, but only once no member of the bundle is in a lower state than the task. The
        /// member reaching the state last then creates the implementation tasks of the bundle.
        /// </summary>
        private List<WfReqTask> TasksOfRequestTaskScope(List<WfReqTask> openTasks, WfReqTask scopeTask)
        {
            string bundleId = userConfig.ReqConsiderBundling ? scopeTask.GetAddInfoValue(AdditionalInfoKeys.FlowBundleId) : "";
            if (string.IsNullOrWhiteSpace(bundleId))
            {
                return [.. openTasks.Where(task => task.Id == scopeTask.Id)];
            }
            List<WfReqTask> bundleMembers = [.. ActTicket.Tasks.Where(task => task.GetAddInfoValue(AdditionalInfoKeys.FlowBundleId) == bundleId)];
            if (bundleMembers.Any(member => member.StateId < scopeTask.StateId))
            {
                Log.WriteInfo(kImplTaskTargetsLogTitle, $"Implementation tasks of request task {scopeTask.Id} wait for bundle {bundleId}: " +
                    "not every bundled task has reached its state yet.");
                return [];
            }
            return [.. openTasks.Where(task => bundleMembers.Any(member => member.Id == task.Id))];
        }

        /// <summary>
        /// Set while a person creates the implementation tasks by a button, see <see cref="CreateMissingImplTasksForTicket"/>.
        /// </summary>
        private bool implTaskCreationByButton;

        private bool RequestTaskIsOpen(WfReqTask reqTask)
        {
            return stateMatrixDict.Matrices.TryGetValue(reqTask.TaskType, out StateMatrix? matrix)
                && reqTask.StateId < matrix.MinTicketCompleted;
        }

        private static int CountImplTasks(WfTicket ticket)
        {
            return ticket.Tasks.Sum(task => task.ImplementationTasks.Count);
        }

        private int CountBundles(WfTicket ticket)
        {
            if (!userConfig.ReqConsiderBundling)
            {
                return 0;
            }
            return ticket.Tasks.Select(task => task.GetAddInfoValue(AdditionalInfoKeys.FlowBundleId))
                .Where(bundleId => !string.IsNullOrWhiteSpace(bundleId)).Distinct().Count();
        }

        /// <summary>
        /// Creates one implementation task per target management of an object task, i.e. a group task
        /// (group_create, group_modify, group_delete) or a single object task (object_create, object_modify).
        /// The targets follow the object creation setting of the request management, without request management
        /// (e.g. "All" or ordered through the REST interface) of every hierarchy of managements. In the ui they are
        /// resolved through the middleware endpoint, which gives the same result.
        /// </summary>
        /// <param name="reqTask">Object task to create the implementation tasks for; only target managements whose
        /// auto plan device specific settings allow it and whose implementation mode is Automatic get one.</param>
        private async Task AutoCreateObjectImplTasks(WfReqTask reqTask)
        {
            int managementId = reqTask.ManagementId is int requestManagementId && requestManagementId > 0 ? requestManagementId : kAllManagements;
            List<Management>? targets = await GetObjectTargetManagements(reqTask, managementId);
            if (targets == null)
            {
                await AutoCreateSingleImplTask(reqTask);
                return;
            }
            targets = IgnoredInWorkflows.WithoutIgnoredManagements(targets);
            if (targets.Count == 0)
            {
                // ignore is an explicit setting, so no fallback task is created
                Log.WriteWarning(kImplTaskTargetsLogTitle, $"No implementation task created for request task {reqTask.Id}: " +
                    $"every target management of {DescribeRequestManagement(managementId)} is set to ignore objects of this kind or ignored in workflows.");
                return;
            }
            targets = await FilterAutoPlannedManagements(targets);
            targets = await FilterAutomaticObjectTargets(reqTask, targets);
            List<Management> missingTargets = [.. targets.Where(target =>
                reqTask.ImplementationTasks.All(implTask => (implTask.ManagementId ?? reqTask.ManagementId) != target.Id))];
            bool adaptTitle = targets.Count > 1 || targets.Any(target => target.Id != managementId);
            WfTicket? storedTicket = await LoadTicketForImplTaskCreation(reqTask, missingTargets.Count);
            foreach (Management target in missingTargets)
            {
                await CreateObjectImplTask(reqTask, target, adaptTitle, storedTicket);
            }
        }

        /// <summary>
        /// Creates the implementation task of an object task on one target management.
        /// </summary>
        private async Task CreateObjectImplTask(WfReqTask reqTask, Management target, bool adaptTitle, WfTicket? previousTicket)
        {
            WfImplTask newImplTask = new(reqTask)
            {
                TaskNumber = reqTask.HighestImplTaskNumber() + 1,
                StateId = reqTask.StateId,
                ManagementId = target.Id
            };
            if (adaptTitle && !string.IsNullOrWhiteSpace(target.Name))
            {
                newImplTask.Title += ": " + target.Name;
            }
            if (!await IsCreatedWithinRequestManagement(reqTask, newImplTask))
            {
                return;
            }
            if (dbAcc != null)
            {
                newImplTask.Id = await dbAcc.AddImplTaskToDb(newImplTask, reqTask, previousTicket);
            }
            reqTask.ImplementationTasks.Add(newImplTask);
        }

        /// <summary>
        /// Starts a new implementation task creation run: target managements resolved in an earlier run are
        /// dropped, so changed device specific settings or managements take effect.
        /// </summary>
        /// <remarks>
        /// Cleared at the start of a run rather than at its end, so a run aborted by an exception leaves no stale
        /// entries behind. A nested run (e.g. a create implementation tasks action triggered while a ticket state
        /// is synchronized) only causes cache misses for the outer run, never wrong targets.
        /// </remarks>
        private void ResetObjectTargetCache()
        {
            objectTargetCache.Clear();
        }

        /// <summary>
        /// Resolves the target managements of an object task once per run and kind of ordered objects. If that
        /// fails, the request management itself is the only target, as before.
        /// </summary>
        /// <param name="reqTask">The object task.</param>
        /// <param name="managementId">Management of the request task, or <see cref="kAllManagements"/>.</param>
        /// <returns>The target managements; null for a task without request management whose targets cannot be
        /// resolved, so that one task without management is created as a fallback.</returns>
        private async Task<List<Management>?> GetObjectTargetManagements(WfReqTask reqTask, int managementId)
        {
            ObjectTaskKind kind = WfObjectTaskHelper.GetCreationKind(reqTask);
            if (objectTargetCache.TryGetValue((managementId, kind), out List<Management>? cachedTargets))
            {
                return cachedTargets;
            }
            try
            {
                List<Management>? targets = await ResolveObjectTargetManagements(managementId, kind);
                if (targets != null)
                {
                    objectTargetCache[(managementId, kind)] = targets;
                    return targets;
                }
            }
            catch (Exception exception)
            {
                Log.WriteError(kImplTaskTargetsLogTitle, $"Could not resolve the target managements of request task {reqTask.Id}, " +
                    $"using {DescribeRequestManagement(managementId)}.", exception);
            }
            return managementId == kAllManagements ? null : [new() { Id = managementId }];
        }

        private static string DescribeRequestManagement(int managementId)
        {
            return managementId == kAllManagements ? "all managements" : $"management {managementId}";
        }

        /// <summary>
        /// Checks before saving whether an object task with a management gets at least one implementation task, i.e.
        /// whether the device specific settings allow creating its kind of objects there. Only time objects can be set
        /// to ignore, so other tasks and tasks without management are not checked.
        /// </summary>
        /// <returns>True or false; null when the targets cannot be resolved, so that the caller does not block the
        /// request on an unavailable middleware.</returns>
        public async Task<bool?> HasObjectTargets(WfReqTask reqTask)
        {
            if (reqTask.ManagementId is not int managementId || managementId <= 0
                || WfObjectTaskHelper.GetCreationKind(reqTask) != ObjectTaskKind.Time)
            {
                return true;
            }
            try
            {
                List<Management>? targets = await ResolveObjectTargetManagements(managementId, ObjectTaskKind.Time);
                return targets == null ? null : targets.Count > 0;
            }
            catch (Exception exception)
            {
                Log.WriteError(kImplTaskTargetsLogTitle, $"Could not check the target managements of management {managementId}.", exception);
                return null;
            }
        }

        /// <summary>
        /// Resolves the target managements with the rights of the middleware server: in the ui through the
        /// middleware, which sees every sub-management and the device specific settings, in the middleware directly.
        /// </summary>
        /// <param name="managementId">Management of the request task, or <see cref="kAllManagements"/> for the
        /// targets of all managements.</param>
        /// <param name="kind">Kind of the created objects.</param>
        /// <returns>The target managements, or null when they cannot be resolved here.</returns>
        private async Task<List<Management>?> ResolveObjectTargetManagements(int managementId, ObjectTaskKind kind)
        {
            if (MiddlewareClient != null)
            {
                return await GetObjectTargetsFromMiddleware(managementId == kAllManagements ? null : managementId, kind);
            }
            if (apiConnection == null)
            {
                return null;
            }
            ImplTaskManagementResolver resolver = new(apiConnection);
            return managementId == kAllManagements
                ? await resolver.ResolveObjectTargetsOfAllManagements(kind)
                : await resolver.ResolveObjectTargets(managementId, kind);
        }

        /// <summary>
        /// Reads every page of the target managements from the middleware.
        /// </summary>
        /// <exception cref="InvalidOperationException">The middleware fails or announces more than
        /// <see cref="kMaxImplTaskTargetPages"/> pages.</exception>
        private async Task<List<Management>> GetObjectTargetsFromMiddleware(int? managementId, ObjectTaskKind kind)
        {
            List<Management> targets = [];
            for (int page = 0; page < kMaxImplTaskTargetPages; page++)
            {
                RestResponse<ImplTaskTargetResult> response = await MiddlewareClient!.GetImplTaskTargets(new ImplTaskTargetParameters
                {
                    ManagementId = managementId,
                    IsServiceObject = kind == ObjectTaskKind.Service,
                    IsTimeObject = kind == ObjectTaskKind.Time,
                    Options = new ImplTaskTargetPaging { Offset = targets.Count }
                });
                if (!response.IsSuccessful || response.Data == null)
                {
                    throw new InvalidOperationException($"Middleware answered {(int)response.StatusCode} {response.StatusDescription}. " +
                        (response.ErrorMessage ?? response.Content ?? ""));
                }
                targets.AddRange(response.Data.Targets);
                if (response.Data.Targets.Count == 0 || !HasMoreTargets(response))
                {
                    return targets;
                }
            }
            throw new InvalidOperationException($"Middleware announced more than {kMaxImplTaskTargetPages} pages of target managements.");
        }

        private static bool HasMoreTargets(RestResponse response)
        {
            string? hasMore = response.Headers?
                .FirstOrDefault(header => string.Equals(header.Name, ImplTaskTargetPaging.kHasMoreHeader, StringComparison.OrdinalIgnoreCase))?
                .Value?.ToString();
            return string.Equals(hasMore, "true", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Returns the name of the management an implementation task is implemented on, as shown in the
        /// implementation task views. The management is taken from the task itself, else from its gateway, else from
        /// the request task.
        /// </summary>
        /// <param name="implTask">The implementation task.</param>
        /// <param name="reqTaskManagementId">Management of the request task, used when the implementation task has
        /// neither its own management nor a gateway.</param>
        /// <returns>The management name; a placeholder when the management or gateway is not visible to the user;
        /// empty when no management is known.</returns>
        public string GetImplTaskManagementName(WfImplTask implTask, int? reqTaskManagementId)
        {
            int? managementId = implTask.ManagementId;
            if (managementId == null && implTask.DeviceId is int deviceId && deviceId > 0)
            {
                Device? device = Devices.FirstOrDefault(candidate => candidate.Id == deviceId);
                if (device == null)
                {
                    return userConfig.GetText("not_visible");
                }
                managementId = device.Management.Id;
            }
            managementId ??= reqTaskManagementId;
            if (managementId is not int visibleManagementId || visibleManagementId <= 0)
            {
                return "";
            }
            return Managements.FirstOrDefault(management => management.Id == visibleManagementId)?.Name
                ?? userConfig.GetText("not_visible");
        }

        /// <summary>
        /// Returns the target management of an implementation task along <see cref="WfImplTaskTargetManagementResolver"/>:
        /// the management of its gateway, which a management stored with the task must match; without gateway the
        /// management of the task, else of the request task. Loads the gateways first if needed.
        /// </summary>
        /// <param name="reqTask">Request task of the implementation task; null if unknown.</param>
        /// <param name="implTask">The implementation task.</param>
        /// <returns>The management id; null if it cannot be resolved consistently, e.g. for an unknown gateway or a stored
        /// management that differs from the one of the gateway.</returns>
        public async Task<int?> ResolveImplTaskManagementId(WfReqTask? reqTask, WfImplTask implTask)
        {
            await EnsureDevicesLoaded();
            return ImplTaskManagementId(reqTask, implTask);
        }

        /// <summary>
        /// Target management of an implementation task with the gateways already loaded, see
        /// <see cref="ResolveImplTaskManagementId"/>.
        /// </summary>
        private int? ImplTaskManagementId(WfReqTask? reqTask, WfImplTask implTask)
        {
            Device? gateway = implTask.DeviceId is int gatewayId && gatewayId > 0
                ? Devices.FirstOrDefault(device => device.Id == gatewayId)
                : null;
            return WfImplTaskTargetManagementResolver.TryResolveManagementId(reqTask, implTask, gateway, out int managementId)
                ? managementId
                : null;
        }

        /// <summary>
        /// Returns the target management of an implementation task if it lies outside the management of its request task
        /// and that management's hierarchy, see <see cref="WfRequestManagementScope"/>. A request task without management
        /// is not limited. A target that cannot be resolved, or whose hierarchy is not known, e.g. as the managements are
        /// not visible to the user, is not judged here: the provisioning checks it with the rights of the middleware.
        /// </summary>
        /// <param name="reqTask">Request task of the implementation task.</param>
        /// <param name="implTask">The implementation task.</param>
        /// <returns>The target management outside the request management; null if the task stays within it.</returns>
        private async Task<int?> TargetOutsideRequestManagement(WfReqTask reqTask, WfImplTask implTask)
        {
            if (reqTask.ManagementId is not > 0)
            {
                return null;
            }
            await EnsureDevicesLoaded();
            await EnsureManagementHierarchyLoaded();
            int? targetManagementId = ImplTaskManagementId(reqTask, implTask);
            return targetManagementId is int targetId && WfRequestManagementScope.IsWithin(reqTask.ManagementId, targetId, Managements) == false
                ? targetId
                : null;
        }

        /// <summary>
        /// Keeps the gateways FWO derived itself, i.e. not entered one by one, that may lie within the management of the
        /// request task: the expansion of "all devices" and the gateways the path analysis button finds. The others are
        /// left out with an info log and no alert, as nobody asked for them; like at saving, a gateway whose management or
        /// hierarchy is not known, e.g. as it is not visible to the user, is kept and checked by the provisioning.
        /// </summary>
        /// <param name="reqTask">Request task the gateways were derived for; without management every gateway is kept.</param>
        /// <param name="deviceIds">The derived gateways.</param>
        /// <param name="origin">How the gateways were derived, for the log.</param>
        /// <returns>The gateways that do not lie outside the management of the request task.</returns>
        private async Task<List<int>> KeepDerivedGatewaysWithinRequestManagement(WfReqTask reqTask, List<int> deviceIds, string origin)
        {
            if (reqTask.ManagementId is not > 0)
            {
                return deviceIds;
            }
            await EnsureDevicesLoaded();
            await EnsureManagementHierarchyLoaded();
            List<int> keptDeviceIds = [.. deviceIds.Where(deviceId => !IsGatewayOutsideRequestManagement(reqTask, deviceId))];
            List<int> droppedDeviceIds = [.. deviceIds.Except(keptDeviceIds)];
            if (droppedDeviceIds.Count > 0)
            {
                Log.WriteInfo(kImplTaskTargetsLogTitle, $"Request task {reqTask.Id} of management {reqTask.ManagementId}: no implementation task " +
                    $"on gateways {string.Join(", ", droppedDeviceIds)} {origin}, as they belong to other managements.");
            }
            return keptDeviceIds;
        }

        /// <summary>
        /// Keeps the gateways found by a path analysis that may lie within the management of the request task, see
        /// <see cref="KeepDerivedGatewaysWithinRequestManagement(WfReqTask, List{int}, string)"/>.
        /// </summary>
        /// <param name="reqTask">Request task the gateways were found for; without management every gateway is kept.</param>
        /// <param name="gateways">The gateways found.</param>
        /// <param name="origin">How the gateways were found, for the log.</param>
        /// <returns>The gateways that do not lie outside the management of the request task, in their found order.</returns>
        private async Task<List<Device>> KeepDerivedGatewaysWithinRequestManagement(WfReqTask reqTask, List<Device> gateways, string origin)
        {
            List<int> foundIds = [.. gateways.Select(gateway => gateway.Id).Distinct()];
            List<int> keptIds = await KeepDerivedGatewaysWithinRequestManagement(reqTask, foundIds, origin);
            return [.. gateways.Where(gateway => keptIds.Contains(gateway.Id))];
        }

        /// <summary>Whether a gateway is known to lie outside the management of the request task and its hierarchy.</summary>
        private bool IsGatewayOutsideRequestManagement(WfReqTask reqTask, int deviceId)
        {
            return GetManagementIdOfDevice(deviceId) is int managementId
                && WfRequestManagementScope.IsWithin(reqTask.ManagementId, managementId, Managements) == false;
        }

        /// <summary>
        /// Checks an implementation task created automatically: one outside the management of its request task is not
        /// created and is reported with an alert, as its request task orders the change on another management.
        /// </summary>
        /// <returns>True if the task may be created.</returns>
        private async Task<bool> IsCreatedWithinRequestManagement(WfReqTask reqTask, WfImplTask implTask)
        {
            if (await TargetOutsideRequestManagement(reqTask, implTask) is not int targetId)
            {
                return true;
            }
            await ReportUnimplementedTarget(reqTask, targetId, implTask.DeviceId, OutsideRequestManagementReason(reqTask, implTask, targetId));
            return false;
        }

        /// <summary>
        /// Checks an implementation task a person adds or changes: one outside the management of its request task is not
        /// saved, and the person is told to select a gateway or management of the request management.
        /// </summary>
        /// <returns>True if the task may be saved.</returns>
        private async Task<bool> IsSavedWithinRequestManagement(WfReqTask reqTask, WfImplTask implTask)
        {
            if (await TargetOutsideRequestManagement(reqTask, implTask) is not int targetId)
            {
                return true;
            }
            Log.WriteWarning(kImplTaskTargetsLogTitle, $"Implementation task of request task {reqTask.Id} not saved: " +
                OutsideRequestManagementReason(reqTask, implTask, targetId));
            DisplayMessageInUi(null, userConfig.GetText("implementation"), userConfig.GetText("E8021"), true);
            return false;
        }

        /// <summary>The reason an implementation task outside the management of its request task is refused.</summary>
        internal static string OutsideRequestManagementReason(WfReqTask reqTask, WfImplTask implTask, int targetManagementId)
        {
            string gateway = implTask.DeviceId is > 0 ? $"gateway {implTask.DeviceId} of " : "";
            return $"its target {gateway}management {targetManagementId} lies outside management {reqTask.ManagementId} of the " +
                "request task and its super- and sub-managements.";
        }

        /// <summary>
        /// Loads the gateways if they are not loaded yet, which is the case when actions run in the middleware.
        /// </summary>
        private async Task EnsureDevicesLoaded()
        {
            if (Devices.Count > 0 || apiConnection == null)
            {
                return;
            }
            try
            {
                Devices = await apiConnection.SendQueryAsync<List<Device>>(DeviceQueries.getDeviceDetails);
            }
            catch (Exception exception)
            {
                Log.WriteError(kImplTaskTargetsLogTitle, "Could not load the gateways for the implementation tasks.", exception);
            }
        }
    }
}
