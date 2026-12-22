using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Config.Api;
using FWO.Logging;

namespace FWO.Services.Flow
{
    /// <summary>
    /// Synchronizes normalized firewall objects and rules to flow database tables.
    /// Implements a three-step process: (1) calculate hashes for normalized objects,
    /// (2) insert missing flow entries, (3) update mappings with flow_active based on uniqueness.
    /// </summary>
    public class FlowSync
    {
        private const string LogMessageTitle = "Flow sync";

        private readonly ApiConnection apiConnection;
        private readonly GlobalConfig globalConfig;
        private readonly FlowHashRecalculator flowHashRecalculator;
        private readonly FlowSyncSkipStore flowSyncSkipStore;
        private readonly FlowSyncAlert flowSyncAlert;
        private readonly FlowSyncStatusStore flowSyncStatusStore;

        /// <summary>
        /// Creates a new flow sync service with API access.
        /// </summary>
        public FlowSync(ApiConnection apiConnection, GlobalConfig globalConfig)
        {
            this.apiConnection = apiConnection;
            this.globalConfig = globalConfig;
            flowHashRecalculator = new FlowHashRecalculator(apiConnection);
            flowSyncSkipStore = new FlowSyncSkipStore(apiConnection);
            flowSyncAlert = new FlowSyncAlert(apiConnection);
            flowSyncStatusStore = new FlowSyncStatusStore(apiConnection);
        }

        /// <summary>
        /// Fetches the normalized objects and existing flow data needed for synchronization.
        /// </summary>
        private async Task<FlowSyncFlowData> GetFlowSyncDataAsync(int mgmId)
        {
            var nwObjects = await apiConnection.SendQueryAsync<List<FlowNwObject>>(FlowQueries.getFlowSyncNwObjects, new { mgmId }) ?? [];
            var nwGroups = await apiConnection.SendQueryAsync<List<FlowNwGroup>>(FlowQueries.getFlowSyncNwGroups, new { mgmId }) ?? [];
            var svcObjects = await apiConnection.SendQueryAsync<List<FlowSvcObject>>(FlowQueries.getFlowSyncSvcObjects, new { mgmId }) ?? [];
            var svcGroups = await apiConnection.SendQueryAsync<List<FlowSvcGroup>>(FlowQueries.getFlowSyncSvcGroups, new { mgmId }) ?? [];
            var timeObjects = await apiConnection.SendQueryAsync<List<FlowTimeObject>>(FlowQueries.getFlowSyncTimeObjects, new { mgmId }) ?? [];
            var accesses = await apiConnection.SendQueryAsync<List<FlowAccess>>(FlowQueries.getFlowSyncAccesses, new { mgmId }) ?? [];

            return new FlowSyncFlowData(new FlowSyncFlowDataInput
            {
                NwObjects = nwObjects,
                NwGroups = nwGroups,
                SvcObjects = svcObjects,
                SvcGroups = svcGroups,
                TimeObjects = timeObjects,
                Accesses = accesses
            });
        }

        /// <summary>
        /// Fetches the flow data and makes sure its hashes match the current hash logic. If they do not,
        /// the hashes stored in the flow database are recalculated and the flow data is fetched again.
        /// </summary>
        /// <returns>The consistent flow data, or null if the hashes could not be brought in line.</returns>
        private async Task<FlowSyncFlowData?> GetConsistentFlowDataAsync(int mgmId)
        {
            FlowSyncFlowData flowData = await GetFlowSyncDataAsync(mgmId);
            List<FlowHashInconsistency> inconsistencies = flowData.GetHashInconsistencies();

            if (inconsistencies.Count == 0)
            {
                return flowData;
            }

            Log.WriteWarning(LogMessageTitle, $"Hash inconsistencies found for management {mgmId}, recalculating flow hashes. " +
                $"Inconsistent entries: {FlowHashInconsistency.Describe(inconsistencies)}");

            FlowHashRecalculationOutcome outcome = await flowHashRecalculator.RecalculateFlowHashesAsync(flowData);

            if (outcome != FlowHashRecalculationOutcome.Updated)
            {
                Log.WriteError(LogMessageTitle, $"Flow hashes could not be recalculated, skipping management {mgmId}. " +
                    $"Inconsistent entries: {FlowHashInconsistency.Describe(inconsistencies)}");
                return null;
            }

            flowData = await GetFlowSyncDataAsync(mgmId);
            List<FlowHashInconsistency> remainingInconsistencies = flowData.GetHashInconsistencies();

            if (remainingInconsistencies.Count > 0)
            {
                Log.WriteError(LogMessageTitle, $"Hash inconsistencies remain after recalculation, skipping management {mgmId}. " +
                    $"Inconsistent entries: {FlowHashInconsistency.Describe(remainingInconsistencies)}");
                return null;
            }

            return flowData;
        }

        /// <summary>
        /// Main entry point of scheduled and manual runs: synchronizes the managements with pending imports and with due
        /// re-sync requests.
        /// </summary>
        /// <param name="cancellationToken">Stops before the next management or sync phase; imports of completely synchronized managements are still marked as done.</param>
        public Task<bool> Run(CancellationToken cancellationToken = default)
        {
            return Run(FlowSyncRunMode.ImportsAndRequests, cancellationToken);
        }

        /// <summary>
        /// Synchronizes the managements the run mode selects: with <see cref="FlowSyncRunMode.ImportsAndRequests"/> those
        /// with pending imports or due re-sync requests, with <see cref="FlowSyncRunMode.RequestsOnly"/> only those with due
        /// re-sync requests (<see cref="FlowSyncRequestService"/>), e.g. after manual mappings.
        /// </summary>
        /// <param name="mode">What the run works on.</param>
        /// <param name="cancellationToken">Stops before the next management or sync phase; imports of completely synchronized managements are still marked as done.</param>
        /// <returns>True if at least one management was synchronized.</returns>
        public async Task<bool> Run(FlowSyncRunMode mode, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            DateTime runStartUtc = DateTime.UtcNow;
            List<FlowSyncRequest> requests = await FlowSyncRequestService.GetRequestsAsync(apiConnection);
            List<int> dueRequestedManagementIds = FlowSyncRequestTiming.GetDueManagementIds(requests, runStartUtc);
            if (mode == FlowSyncRunMode.RequestsOnly && dueRequestedManagementIds.Count == 0)
            {
                return false;
            }

            var pendingImports = await apiConnection.SendQueryAsync<List<ImportControl>>(FlowQueries.getPendingFlowSyncImports) ?? [];
            if (pendingImports.Count == 0 && dueRequestedManagementIds.Count == 0)
            {
                Log.WriteInfo(LogMessageTitle, "No pending flow sync imports found.");
                return false;
            }
            var mgmIdsBySuperMgmId = await apiConnection.SendQueryAsync<List<SuperMgmToMgmsMapping>>(DeviceQueries.getMgmIdsBySuperMgmId) ?? [];
            FlowSyncRunPlan plan = FlowSyncRunPlan.Build(mode, pendingImports, dueRequestedManagementIds, mgmIdsBySuperMgmId);

            if (plan.IsEmpty)
            {
                Log.WriteWarning(LogMessageTitle, "Pending imports do not contain a management id.");
                return false;
            }
            Log.WriteInfo(LogMessageTitle, BuildRunStartMessage(plan));

            HashSet<int> successfullySyncedManagementIds = [];

            try
            {
                foreach (int mgmId in plan.ManagementIdsToSync)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (await SyncManagementWithStatusAsync(mgmId, cancellationToken))
                    {
                        successfullySyncedManagementIds.Add(mgmId);
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // a partially synchronized management stays pending and is synchronized again in the next run
                await CompletePendingImportsAsync(plan.PendingImportsByManagement, plan.SuperMgmToSubMgmIds, successfullySyncedManagementIds);
                throw;
            }

            await ApplyFlowObjectNamesAsync();
            await CompletePendingImportsAsync(plan.PendingImportsByManagement, plan.SuperMgmToSubMgmIds, successfullySyncedManagementIds);
            await CompleteRequestsAsync(plan.RequestedManagementIds, runStartUtc);
            bool hasSuccessfulSync = successfullySyncedManagementIds.Count > 0;

            List<int> failedManagementIds = [.. plan.ManagementIdsToSync.Where(mgmId => !successfullySyncedManagementIds.Contains(mgmId))];
            Log.WriteInfo(LogMessageTitle, $"Flow sync completed after {(DateTime.UtcNow - runStartUtc).TotalSeconds:F0} s for managements " +
                $"{string.Join(", ", successfullySyncedManagementIds)}" + (failedManagementIds.Count > 0 ? $", failed for {string.Join(", ", failedManagementIds)}." : "."));

            return hasSuccessfulSync;
        }

        /// <summary>
        /// Names the flow objects that have no name yet, after all managements of the run are synchronized, so that the
        /// management ranking decides the name and not the order of synchronization. A failure is logged and does not stop
        /// completing the imports; the next run names the remaining flow objects.
        /// </summary>
        private async Task ApplyFlowObjectNamesAsync()
        {
            try
            {
                FlowNamingResult result = await new FlowNaming(apiConnection).ApplyNamesAsync(
                    FlowNamingHelper.ParseManagementRanking(globalConfig.FlowNamingSourceManagementRanking));
                if (result.UpdatedCount > 0)
                {
                    Log.WriteInfo(LogMessageTitle, $"Named {result.UpdatedCount} flow objects.");
                }
            }
            catch (Exception exception)
            {
                Log.WriteError(LogMessageTitle, "Naming the flow objects failed. The next flow sync tries again.", exception);
            }
        }

        /// <summary>
        /// Describes which managements a run synchronizes and why.
        /// </summary>
        private static string BuildRunStartMessage(FlowSyncRunPlan plan)
        {
            string message = $"Flow sync started for managements {string.Join(", ", plan.ManagementIdsToSync)}";
            return plan.RequestedManagementIds.Count == 0
                ? message + " (new imports)."
                : message + $" (requested in Settings > Flow for {string.Join(", ", plan.RequestedManagementIds)}, e.g. after a mapping).";
        }

        /// <summary>
        /// Synchronizes a management and records start and end in flow.sync_status, so that Settings > Flow shows the
        /// progress of a requested update. A failure is logged and does not stop the run.
        /// </summary>
        /// <returns>True if the management was synchronized.</returns>
        private async Task<bool> SyncManagementWithStatusAsync(int mgmId, CancellationToken cancellationToken)
        {
            DateTime startedAtUtc = DateTime.UtcNow;
            await flowSyncStatusStore.MarkStartedAsync(mgmId, startedAtUtc);
            bool synced = false;
            try
            {
                synced = await SyncManagementAsync(mgmId, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                await flowSyncStatusStore.MarkFinishedAsync(mgmId, DateTime.UtcNow, false);
                throw;
            }
            catch (Exception exception)
            {
                Log.WriteError(LogMessageTitle, $"Flow sync failed for management {mgmId}.", exception);
            }
            await flowSyncStatusStore.MarkFinishedAsync(mgmId, DateTime.UtcNow, synced);
            Log.WriteInfo(LogMessageTitle, $"Flow sync of management {mgmId} {(synced ? "finished" : "failed")} after {(DateTime.UtcNow - startedAtUtc).TotalSeconds:F0} s.");
            return synced;
        }

        /// <summary>
        /// Removes the handled re-sync requests, also of managements whose sync failed: the failure is logged, and
        /// retrying a failing management every few seconds would only repeat it. The next import or mapping requests
        /// the management again.
        /// </summary>
        private async Task CompleteRequestsAsync(List<int> requestedManagementIds, DateTime runStartUtc)
        {
            try
            {
                await FlowSyncRequestService.CompleteAsync(apiConnection, requestedManagementIds, runStartUtc);
            }
            catch (Exception exception)
            {
                Log.WriteError(LogMessageTitle, $"Could not remove the handled flow sync requests of managements {string.Join(", ", requestedManagementIds)}.", exception);
            }
        }

        /// <summary>
        /// Synchronizes a single management: fetches normalized objects, calculates hashes,
        /// inserts missing flows, and updates mappings.
        /// </summary>
        private async Task<bool> SyncManagementAsync(int mgmId, CancellationToken cancellationToken)
        {
            var managementData = (await apiConnection.SendQueryAsync<List<FlowSyncManagementData>>(FlowQueries.getFlowSyncManagementData, new { mgmId }))?.FirstOrDefault();

            if (managementData == null)
            {
                Log.WriteWarning(LogMessageTitle, $"No management data returned for mgm_id {mgmId}.");
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var flowData = await GetConsistentFlowDataAsync(mgmId);

            if (flowData == null)
            {
                return false;
            }

            // Process simple objects first, as they are used in groups and accesses
            cancellationToken.ThrowIfCancellationRequested();
            await ProcessNetworkObjectsAsync(mgmId, managementData.NetworkObjects.Where(o => o.Type.Name != ObjectType.Group), flowData);
            cancellationToken.ThrowIfCancellationRequested();
            await ProcessServiceObjectsAsync(mgmId, managementData.ServiceObjects.Where(s => s.Type.Name != ServiceType.Group), flowData);
            cancellationToken.ThrowIfCancellationRequested();
            await ProcessTimeObjectsAsync(mgmId, managementData.TimeObjects, flowData);
            // Refresh flow data to include newly inserted objects
            cancellationToken.ThrowIfCancellationRequested();
            flowData = await GetFlowSyncDataAsync(mgmId);
            // Process groups next, as they are used in accesses
            await ProcessNetworkGroupsAsync(mgmId, managementData.NetworkObjects.Where(o => o.Type.Name == ObjectType.Group), flowData);
            cancellationToken.ThrowIfCancellationRequested();
            await ProcessServiceGroupsAsync(mgmId, managementData.ServiceObjects.Where(s => s.Type.Name == ServiceType.Group), flowData);
            // Refresh flow data to include newly inserted groups
            cancellationToken.ThrowIfCancellationRequested();
            flowData = await GetFlowSyncDataAsync(mgmId);
            // Finally, process accesses which reference all object types
            await ProcessRulesAsync(mgmId, managementData, flowData);

            // remove flow mappings from all normalized entries that are set to removed
            cancellationToken.ThrowIfCancellationRequested();
            await apiConnection.SendQueryAsync<MutationResult>(FlowQueries.updateFlowMappingsForRemoved, new { mgmId });

            return true;
        }

        /// <summary>
        /// Marks original pending imports as complete when their managements and required sub-managements synchronized successfully.
        /// </summary>
        private async Task CompletePendingImportsAsync(List<(int MgmId, long MaxImportId)> pendingImportsByManagement, Dictionary<int, List<int>> superMgmToSubMgmIds, HashSet<int> successfullySyncedManagementIds)
        {
            foreach ((int mgmId, long maxImportId) in pendingImportsByManagement)
            {
                List<int> requiredSubManagementIds = superMgmToSubMgmIds.GetValueOrDefault(mgmId, []);
                bool allRequiredManagementsSynced = successfullySyncedManagementIds.Contains(mgmId)
                    && requiredSubManagementIds.All(successfullySyncedManagementIds.Contains);

                if (!allRequiredManagementsSynced)
                {
                    List<int> unsynchronizedManagementIds = [.. requiredSubManagementIds
                        .Prepend(mgmId)
                        .Where(requiredMgmId => !successfullySyncedManagementIds.Contains(requiredMgmId))];
                    Log.WriteError(LogMessageTitle, $"Not marking flow sync for management {mgmId} as complete because management IDs {string.Join(", ", unsynchronizedManagementIds)} did not synchronize.");
                    continue;
                }

                try
                {
                    await apiConnection.SendQueryAsync<MutationResult>(FlowQueries.updateImportControlForFlowSync, new { controlId = maxImportId, mgmId, flowSyncDone = true });
                }
                catch (Exception exception)
                {
                    Log.WriteError(LogMessageTitle, $"Failed to mark flow sync for management {mgmId} as complete.", exception);
                }
            }
        }

        /// <summary>
        /// Inserts missing flow network objects and updates normalized object mappings.
        /// </summary>
        private async Task ProcessNetworkObjectsAsync(int mgmId, IEnumerable<NetworkObject> nwObjects, FlowSyncFlowData flowData)
        {
            Dictionary<string, FlowNwObjectInsert> pendingNwObjInserts = [];
            Dictionary<string, List<FlowMappingUpdate>> newFLowMappings = [];

            var skippedNwObjects = 0;

            foreach (var obj in nwObjects)
            {
                if (!TryBuildFlowNwObj(obj, flowData, pendingNwObjInserts, newFLowMappings))
                {
                    skippedNwObjects++;
                    continue;
                }
            }

            // make sure FlowActive is false for multiple mapping updates per hash
            newFLowMappings.Where(m => m.Value.Count > 1).ToList().ForEach(m => m.Value.ForEach(update => update.FlowActive = false));

            // insert newFlowNwObjects
            var newFlowNwObjects = pendingNwObjInserts.Values.ToList();
            if (newFlowNwObjects.Count != 0)
            {
                var insertResult = await apiConnection.SendQueryAsync<FlowNwObjectInsertResult>(FlowQueries.insertFlowNwObjects, new { objects = newFlowNwObjects });
                var insertedObjects = insertResult?.Returning ?? [];

                foreach (var inserted in insertedObjects)
                {
                    // update mapping updates needing flow id of newly inserted objects
                    newFLowMappings.GetValueOrDefault(inserted.Hash, []).ForEach(m => m.FlowId = inserted.Id);
                }

                Log.WriteInfo(LogMessageTitle, $"Inserted {insertedObjects.Count} new flow network objects for management {mgmId}.");
            }

            LogSkipped(mgmId, skippedNwObjects, "network objects", "non-technical");

            // update normalized objects with flow mappings and flow_active status
            if (newFLowMappings.Count != 0)
            {
                var updates = new List<object>();
                foreach (var mapping in newFLowMappings.Values.SelectMany(m => m))
                {
                    updates.Add(new
                    {
                        where = new { obj_id = new { _eq = mapping.Id } },
                        _set = new { flow_nwobj_id = mapping.FlowId, flow_active = mapping.FlowActive }
                    });
                }

                var updateCount = await SendUpdateManyAsync(FlowQueries.updateObjectFlowMappings, updates);

                Log.WriteInfo(LogMessageTitle, $"Updated flow mappings for {updateCount} network objects");
            }
        }

        /// <summary>
        /// Builds or reuses a flow network object and prepares mapping updates for the normalized object.
        /// </summary>
        private static bool TryBuildFlowNwObj(NetworkObject obj, FlowSyncFlowData flowData, Dictionary<string, FlowNwObjectInsert> pendingInserts, Dictionary<string, List<FlowMappingUpdate>> newFlowMappings)
        {
            if (!TryGetFlowNwObjectHash(obj, flowData, out var hash))
            {
                return false;
            }

            var alreadyExists = flowData.NwObjects.TryGetValue(hash, out var existingFlowObj);
            var alreadyBeingInserted = pendingInserts.TryGetValue(hash, out var pendingInsert);

            if (!alreadyExists && !alreadyBeingInserted)
            {
                var newInsert = new FlowNwObjectInsert
                {
                    NwObjHash = hash,
                    IpStart = obj.IP,
                    IpEnd = NormalizeNwObjectIpEnd(obj),
                    State = FlowState.Implemented,
                    RemovedDate = null,
                    ShowInRequestModule = true,
                    Name = null
                };
                pendingInserts.Add(hash, newInsert);
            }
            if (alreadyBeingInserted)
            {
                pendingInsert!.Name = null;
            }

            var flowActive = true;
            if (existingFlowObj != null && existingFlowObj.Objects?.Count > 0 || alreadyBeingInserted)
            {
                // a flow mapping exists for current management -> set flow_active to false
                flowActive = false;
            }

            if (!newFlowMappings.TryGetValue(hash, out var mappingUpdates))
            {
                mappingUpdates = [];
                newFlowMappings.Add(hash, mappingUpdates);
            }
            mappingUpdates.Add(new FlowMappingUpdate
            {
                Id = obj.Id,
                FlowId = existingFlowObj?.Id, // will be updated after insertion if object is new
                FlowActive = flowActive
            });

            return true;
        }


        /// <summary>
        /// Inserts missing flow service objects and updates normalized service mappings.
        /// </summary>
        private async Task ProcessServiceObjectsAsync(int mgmId, IEnumerable<NetworkService> svcObjects, FlowSyncFlowData flowData)
        {
            Dictionary<string, FlowSvcObjectInsert> pendingSvcObjInserts = [];
            Dictionary<string, List<FlowMappingUpdate>> newFLowMappings = [];

            var skippedSvcObjects = 0;

            foreach (var svc in svcObjects)
            {
                if (!TryBuildFlowSvcObj(svc, flowData, pendingSvcObjInserts, newFLowMappings))
                {
                    skippedSvcObjects++;
                    continue;
                }
            }

            // make sure FlowActive is false for multiple mapping updates per hash
            newFLowMappings.Where(m => m.Value.Count > 1).ToList().ForEach(m => m.Value.ForEach(update => update.FlowActive = false));

            // insert newFlowSvcObjects
            var newFlowSvcObjects = pendingSvcObjInserts.Values.ToList();
            if (newFlowSvcObjects.Count != 0)
            {
                var insertResult = await apiConnection.SendQueryAsync<FlowSvcObjectInsertResult>(FlowQueries.insertFlowSvcObjects, new { objects = newFlowSvcObjects });
                var insertedObjects = insertResult?.Returning ?? [];

                foreach (var inserted in insertedObjects)
                {
                    newFLowMappings.GetValueOrDefault(inserted.Hash, []).ForEach(m => m.FlowId = inserted.Id);
                }

                Log.WriteInfo(LogMessageTitle, $"Inserted {insertedObjects.Count} new flow service objects for management {mgmId}.");
            }

            LogSkipped(mgmId, skippedSvcObjects, "service objects", "no protocol, or protocol without ports and not mapped manually");

            // update normalized services with flow mappings and flow_active status
            if (newFLowMappings.Count != 0)
            {
                var updates = new List<object>();
                foreach (var mapping in newFLowMappings.Values.SelectMany(m => m))
                {
                    updates.Add(new
                    {
                        where = new { svc_id = new { _eq = mapping.Id } },
                        _set = new { flow_svcobj_id = mapping.FlowId, flow_active = mapping.FlowActive }
                    });
                }

                var updateCount = await SendUpdateManyAsync(FlowQueries.updateServiceFlowMappings, updates);

                Log.WriteInfo(LogMessageTitle, $"Updated flow mappings for {updateCount} service objects of management {mgmId}.");
            }
        }

        /// <summary>
        /// Builds or reuses a flow service object and prepares mapping updates for the normalized service.
        /// </summary>
        private static bool TryBuildFlowSvcObj(NetworkService svc, FlowSyncFlowData flowData, Dictionary<string, FlowSvcObjectInsert> pendingInserts, Dictionary<string, List<FlowMappingUpdate>> newFlowMappings)
        {
            if (!TryGetFlowSvcObjectHash(svc, flowData, out var hash))
            {
                return false;
            }

            var alreadyExists = flowData.SvcObjects.TryGetValue(hash, out var existingFlowObj);
            var alreadyBeingInserted = pendingInserts.TryGetValue(hash, out var pendingInsert);

            if (!alreadyExists && !alreadyBeingInserted)
            {
                var newInsert = new FlowSvcObjectInsert
                {
                    Name = null,
                    PortStart = svc.DestinationPort,
                    PortEnd = NormalizeSvcObjectPortEnd(svc),
                    IpProtoId = svc.ProtoId!.Value,
                    SvcObjHash = hash,
                    State = FlowState.Implemented,
                    RemovedDate = null,
                    ShowInRequestModule = true
                };
                pendingInserts.Add(hash, newInsert);
            }
            if (alreadyBeingInserted)
            {
                pendingInsert!.Name = null;
            }

            var flowActive = true;
            if (existingFlowObj != null && existingFlowObj.Services?.Count > 0 || alreadyBeingInserted)
            {
                // a flow mapping exists for current management -> set flow_active to false
                flowActive = false;
            }

            if (!newFlowMappings.TryGetValue(hash, out var mappingUpdates))
            {
                mappingUpdates = [];
                newFlowMappings.Add(hash, mappingUpdates);
            }
            mappingUpdates.Add(new FlowMappingUpdate
            {
                Id = svc.Id,
                FlowId = existingFlowObj?.Id, // will be updated after insertion if object is new
                FlowActive = flowActive
            });

            return true;
        }

        /// <summary>
        /// Inserts missing flow time objects and updates normalized time object mappings.
        /// </summary>
        private async Task ProcessTimeObjectsAsync(int mgmId, IEnumerable<TimeObject> timeObjects, FlowSyncFlowData flowData)
        {
            Dictionary<string, FlowTimeObjectInsert> pendingTimeObjInserts = [];
            Dictionary<string, List<FlowMappingUpdate>> newFLowMappings = [];

            var skippedTimeObjects = 0;

            foreach (var timeObj in timeObjects)
            {
                if (!TryBuildFlowTimeObj(timeObj, flowData, pendingTimeObjInserts, newFLowMappings))
                {
                    skippedTimeObjects++;
                    continue;
                }
            }

            var newFlowTimeObjects = pendingTimeObjInserts.Values.ToList();
            if (newFlowTimeObjects.Count != 0)
            {
                var insertResult = await apiConnection.SendQueryAsync<FlowTimeObjectInsertResult>(FlowQueries.insertFlowTimeObjects, new { objects = newFlowTimeObjects });
                var insertedObjects = insertResult?.Returning ?? [];

                foreach (var inserted in insertedObjects)
                {
                    newFLowMappings.GetValueOrDefault(inserted.Hash, []).ForEach(m => m.FlowId = inserted.Id);
                }

                Log.WriteInfo(LogMessageTitle, $"Inserted {insertedObjects.Count} new flow time objects for management {mgmId}.");
            }

            LogSkipped(mgmId, skippedTimeObjects, "time objects", "neither start nor end time specified");

            if (newFLowMappings.Count != 0)
            {
                var updates = new List<object>();
                foreach (var mapping in newFLowMappings.Values.SelectMany(m => m))
                {
                    updates.Add(new
                    {
                        where = new { time_obj_id = new { _eq = mapping.Id } },
                        _set = new { flow_timeobj_id = mapping.FlowId, flow_active = mapping.FlowActive }
                    });
                }

                var updateCount = await SendUpdateManyAsync(FlowQueries.updateTimeObjectFlowMappings, updates);

                Log.WriteInfo(LogMessageTitle, $"Updated flow mappings for {updateCount} time objects of management {mgmId}");
            }
        }

        /// <summary>
        /// Builds or reuses a flow time object and prepares mapping updates for the normalized time object.
        /// </summary>
        private static bool TryBuildFlowTimeObj(TimeObject timeObj, FlowSyncFlowData flowData, Dictionary<string, FlowTimeObjectInsert> pendingInserts, Dictionary<string, List<FlowMappingUpdate>> newFlowMappings)
        {
            if (!TryGetFlowTimeObjectHash(timeObj, flowData, out var hash))
            {
                return false;
            }

            var alreadyExists = flowData.TimeObjects.TryGetValue(hash, out var existingFlowObj);
            var alreadyBeingInserted = pendingInserts.TryGetValue(hash, out var pendingInsert);

            if (!alreadyExists && !alreadyBeingInserted)
            {
                var newInsert = new FlowTimeObjectInsert
                {
                    Name = null,
                    StartTime = timeObj.StartTime?.ToUniversalTime(),
                    EndTime = timeObj.EndTime?.ToUniversalTime(),
                    TimeObjHash = hash,
                    State = FlowState.Implemented,
                    RemovedDate = null,
                    ShowInRequestModule = true
                };
                pendingInserts.Add(hash, newInsert);
            }

            if (alreadyBeingInserted)
            {
                pendingInsert!.Name = null;
            }

            var flowActive = true;
            if (existingFlowObj != null && existingFlowObj.TimeObjects?.Count > 0 || alreadyBeingInserted)
            {
                // a flow mapping exists for current management -> set flow_active to false
                flowActive = false;
            }

            if (!newFlowMappings.TryGetValue(hash, out var mappingUpdates))
            {
                mappingUpdates = [];
                newFlowMappings.Add(hash, mappingUpdates);
            }
            mappingUpdates.Add(new FlowMappingUpdate
            {
                Id = timeObj.Id,
                FlowId = existingFlowObj?.Id, // will be updated after insertion if object is new
                FlowActive = flowActive
            });

            return true;
        }


        /// <summary>
        /// Inserts missing flow network groups, including their member references, and updates normalized group mappings.
        /// </summary>
        private async Task ProcessNetworkGroupsAsync(int mgmId, IEnumerable<NetworkObject> nwGroups, FlowSyncFlowData flowData)
        {
            Dictionary<string, FlowNwGroupInsert> pendingNwGroupInserts = [];
            Dictionary<string, List<FlowMappingUpdate>> newFLowMappings = [];

            var skippedNwGroups = 0;
            foreach (var group in nwGroups)
            {
                if (!TryBuildNwGroup(group, flowData, pendingNwGroupInserts, newFLowMappings))
                {
                    skippedNwGroups++;
                    continue; // Skip groups with non-technical members - they need to be manually created first
                }
            }

            // make sure FlowActive is false for multiple mapping updates per hash
            newFLowMappings.Where(m => m.Value.Count > 1).ToList().ForEach(m => m.Value.ForEach(update => update.FlowActive = false));

            // insert newFlowNwGroups and newFlowNwGroupMembers
            var newFlowNwGroups = pendingNwGroupInserts.Values.ToList();
            if (newFlowNwGroups.Count != 0)
            {
                var insertGroupResult = await apiConnection.SendQueryAsync<FlowNwGroupInsertResult>(FlowQueries.insertFlowNwGroups, new { objects = newFlowNwGroups });
                var insertedGroups = insertGroupResult?.Returning ?? [];

                foreach (var inserted in insertedGroups)
                {
                    // update mapping updates needing flow id of newly inserted groups
                    newFLowMappings.GetValueOrDefault(inserted.Hash, []).ForEach(m => m.FlowId = inserted.Id);
                }

                Log.WriteInfo(LogMessageTitle, $"Inserted {insertedGroups.Count} new flow network groups for management {mgmId}.");
            }
            FlowGroupRemapLog.BuildDuplicateMessages(mgmId, "network group", newFLowMappings.Values.SelectMany(m => m))
                .ForEach(message => Log.WriteWarning(LogMessageTitle, message));

            LogSkipped(mgmId, skippedNwGroups, "network groups", "contains non-technical or empty");

            // update normalized objects with flow mappings and flow_active status
            if (newFLowMappings.Count != 0)
            {
                var updates = new List<object>();
                foreach (var mapping in newFLowMappings.Values.SelectMany(m => m))
                {
                    updates.Add(new
                    {
                        where = new { obj_id = new { _eq = mapping.Id } },
                        _set = new { flow_nwgrp_id = mapping.FlowId, flow_active = mapping.FlowActive }
                    });
                }
                await SendUpdateManyAsync(FlowQueries.updateObjectFlowMappings, updates);

                Log.WriteInfo(LogMessageTitle, $"Updated flow mappings for {newFLowMappings.Count} network groups of management {mgmId}");
            }
        }

        /// <summary>
        /// Builds or reuses a flow network group and prepares mapping updates for the normalized group. A mapped group
        /// whose flow group still matches its members is left as it is; one whose members changed is mapped again.
        /// </summary>
        private static bool TryBuildNwGroup(NetworkObject group, FlowSyncFlowData flowData, Dictionary<string, FlowNwGroupInsert> pendingInserts, Dictionary<string, List<FlowMappingUpdate>> newFlowMappings)
        {
            if (!TryBuildNwGroupMemberHashes(group, flowData, out var memberHashes))
            {
                return false;
            }

            var hash = FlowHashGenerator.GenerateGroupHash(memberHashes);
            var alreadyExists = flowData.NwGroups.TryGetValue(hash, out var existingFlowGroup);
            if (existingFlowGroup != null && existingFlowGroup.Id == group.FlowNetworkGroupId)
            {
                return true;
            }
            var alreadyBeingInserted = pendingInserts.TryGetValue(hash, out var pendingInsert);

            if (!alreadyExists && !alreadyBeingInserted)
            {
                var newInsert = new FlowNwGroupInsert
                {
                    Name = null,
                    NwGrpHash = hash,
                    State = FlowState.Implemented,
                    RemovedDate = null,
                    ShowInRequestModule = true,
                    NwGroupMembers = new FlowNwGroupInsertMembersContainer
                    {
                        Data = [.. memberHashes.Select(memberHash => new FlowNwGroupMemberInsert
                        {
                            NwObjId = flowData.NwObjects[memberHash].Id
                        })]
                    }
                };
                pendingInserts.Add(hash, newInsert);
            }
            if (alreadyBeingInserted)
            {
                pendingInsert!.Name = null;
            }

            var flowActive = true;
            if (existingFlowGroup != null && existingFlowGroup.Objects?.Count > 0 || alreadyBeingInserted)
            {
                // a flow mapping exists for current management -> set flow_active to false
                flowActive = false;
            }

            if (!newFlowMappings.TryGetValue(hash, out var mappingUpdates))
            {
                mappingUpdates = [];
                newFlowMappings.Add(hash, mappingUpdates);
            }
            mappingUpdates.Add(new FlowMappingUpdate
            {
                Id = group.Id,
                FlowId = existingFlowGroup?.Id, // will be updated after insertion if group is new
                FlowActive = flowActive,
                PreviousFlowId = group.FlowNetworkGroupId,
                Name = group.Name
            });

            return true;
        }

        /// <summary>
        /// Inserts missing flow service groups, including their member references, and updates normalized group mappings.
        /// </summary>
        private async Task ProcessServiceGroupsAsync(int mgmId, IEnumerable<NetworkService> svcGroups, FlowSyncFlowData flowData)
        {
            Dictionary<string, FlowSvcGroupInsert> pendingSvcGroupInserts = [];
            Dictionary<string, List<FlowMappingUpdate>> newFLowMappings = [];

            var skippedSvcGroups = 0;
            foreach (var group in svcGroups)
            {
                if (!TryBuildSvcGroup(group, flowData, pendingSvcGroupInserts, newFLowMappings))
                {
                    skippedSvcGroups++;
                    continue;
                }
            }

            // make sure FlowActive is false for multiple mapping updates per hash
            newFLowMappings.Where(m => m.Value.Count > 1).ToList().ForEach(m => m.Value.ForEach(update => update.FlowActive = false));

            // insert newFlowSvcGroups and newFlowSvcGroupMembers
            var newFlowSvcGroups = pendingSvcGroupInserts.Values.ToList();
            if (newFlowSvcGroups.Count != 0)
            {
                var insertGroupResult = await apiConnection.SendQueryAsync<FlowSvcGroupInsertResult>(FlowQueries.insertFlowSvcGroups, new { objects = newFlowSvcGroups });
                var insertedGroups = insertGroupResult?.Returning ?? [];

                foreach (var inserted in insertedGroups)
                {
                    newFLowMappings.GetValueOrDefault(inserted.Hash, []).ForEach(m => m.FlowId = inserted.Id);
                }

                Log.WriteInfo(LogMessageTitle, $"Inserted {insertedGroups.Count} new flow service groups for management {mgmId}.");
            }
            FlowGroupRemapLog.BuildDuplicateMessages(mgmId, "service group", newFLowMappings.Values.SelectMany(m => m))
                .ForEach(message => Log.WriteWarning(LogMessageTitle, message));

            LogSkipped(mgmId, skippedSvcGroups, "service groups", "contains non-technical or empty");

            // update normalized services with flow mappings and flow_active status
            if (newFLowMappings.Count != 0)
            {
                var updates = new List<object>();
                foreach (var mapping in newFLowMappings.Values.SelectMany(m => m))
                {
                    updates.Add(new
                    {
                        where = new { svc_id = new { _eq = mapping.Id } },
                        _set = new { flow_svcgrp_id = mapping.FlowId, flow_active = mapping.FlowActive }
                    });
                }
                await SendUpdateManyAsync(FlowQueries.updateServiceFlowMappings, updates);

                Log.WriteInfo(LogMessageTitle, $"Updated flow mappings for {newFLowMappings.Count} service groups of management {mgmId}");
            }
        }

        /// <summary>
        /// Builds or reuses a flow service group and prepares mapping updates for the normalized group. A mapped group
        /// whose flow group still matches its members is left as it is; one whose members changed is mapped again.
        /// </summary>
        private static bool TryBuildSvcGroup(NetworkService group, FlowSyncFlowData flowData, Dictionary<string, FlowSvcGroupInsert> pendingInserts, Dictionary<string, List<FlowMappingUpdate>> newFlowMappings)
        {
            if (!TryBuildSvcGroupMemberHashes(group, flowData, out var memberHashes))
            {
                return false;
            }

            var hash = FlowHashGenerator.GenerateGroupHash(memberHashes);
            var alreadyExists = flowData.SvcGroups.TryGetValue(hash, out var existingFlowGroup);
            if (existingFlowGroup != null && existingFlowGroup.Id == group.FlowServiceGroupId)
            {
                return true;
            }
            var alreadyBeingInserted = pendingInserts.TryGetValue(hash, out var pendingInsert);

            if (!alreadyExists && !alreadyBeingInserted)
            {
                var newInsert = new FlowSvcGroupInsert
                {
                    SvcGrpHash = hash,
                    Name = null,
                    State = FlowState.Implemented,
                    RemovedDate = null,
                    ShowInRequestModule = true,
                    SvcGroupMembers = new FlowSvcGroupInsertMembersContainer
                    {
                        Data = [.. memberHashes.Select(memberHash => new FlowSvcGroupMemberInsert
                        {
                            SvcObjId = flowData.SvcObjects[memberHash].Id
                        })]
                    }
                };
                pendingInserts.Add(hash, newInsert);
            }
            if (alreadyBeingInserted)
            {
                pendingInsert!.Name = null;
            }

            var flowActive = true;
            if (existingFlowGroup != null && existingFlowGroup.Services?.Count > 0 || alreadyBeingInserted)
            {
                // a flow mapping exists for current management -> set flow_active to false
                flowActive = false;
            }

            if (!newFlowMappings.TryGetValue(hash, out var mappingUpdates))
            {
                mappingUpdates = [];
                newFlowMappings.Add(hash, mappingUpdates);
            }
            mappingUpdates.Add(new FlowMappingUpdate
            {
                Id = group.Id,
                FlowId = existingFlowGroup?.Id, // will be updated after insertion if group is new
                FlowActive = flowActive,
                PreviousFlowId = group.FlowServiceGroupId,
                Name = group.Name
            });

            return true;
        }

        /// <summary>
        /// Inserts missing flow accesses and updates normalized rule mappings. Stores the objects that still have no flow
        /// object, those blocking rules and those not used in rules yet, and updates the alert about the blocked rules.
        /// </summary>
        private async Task ProcessRulesAsync(int mgmId, FlowSyncManagementData managementData, FlowSyncFlowData flowData)
        {
            Dictionary<string, FlowAccessInsert> pendingAccessInserts = [];
            Dictionary<string, List<FlowRuleMappingUpdate>> newFlowMappings = [];

            FlowSyncSkipReport skipReport = new();

            foreach (var rule in managementData.Rules)
            {
                if (!TryBuildRuleAccess(rule, flowData, pendingAccessInserts, newFlowMappings))
                {
                    skipReport.AddSkippedRule(rule, FlowSyncSkipCauseFinder.FindCauses(rule, flowData));
                }
            }
            // objects not used in rules yet are listed too: they block future rules and flow requests
            FlowSyncSkipCauseFinder.FindUnmappedObjectCauses(managementData, flowData).ForEach(skipReport.AddUnmappedObject);

            // insert newFlowAccesses and newFlowAccessMembers
            var newFlowAccesses = pendingAccessInserts.Values.ToList();
            if (newFlowAccesses.Count != 0)
            {
                var insertResult = await apiConnection.SendQueryAsync<FlowAccessInsertResult>(FlowQueries.insertFlowAccesses, new { objects = newFlowAccesses });
                var insertedAccesses = insertResult?.Returning ?? [];

                foreach (var inserted in insertedAccesses)
                {
                    newFlowMappings.GetValueOrDefault(inserted.Hash, []).ForEach(m => m.FlowId = inserted.Id);
                }

                Log.WriteInfo(LogMessageTitle, $"Inserted {insertedAccesses.Count} new flow accesses for management {mgmId}.");
            }

            LogSkipped(mgmId, skipReport.SkippedRuleCount, "rules", "no deterministic hash for one of the referenced objects");
            // the summary line as info, the line per object as debug: Settings > Flow lists the objects
            List<string> skipLogLines = skipReport.BuildLogLines(mgmId);
            skipLogLines.Take(1).ToList().ForEach(line => Log.WriteInfo(LogMessageTitle, line));
            skipLogLines.Skip(1).ToList().ForEach(line => Log.WriteDebug(LogMessageTitle, line));
            bool? hadBlockingCausesBefore = await flowSyncSkipStore.ReplaceAsync(mgmId, skipReport);
            await flowSyncAlert.UpdateAsync(mgmId, managementData.Name, skipReport, hadBlockingCausesBefore);

            // update normalized rules with flow mappings
            if (newFlowMappings.Count != 0)
            {
                var updates = new List<object>();
                foreach (var mapping in newFlowMappings.Values.SelectMany(m => m))
                {
                    updates.Add(new
                    {
                        where = new { rule_id = new { _eq = mapping.Id } },
                        _set = new { flow_access_id = mapping.FlowId }
                    });
                }

                var updateCount = await SendUpdateManyAsync(FlowQueries.updateRuleFlowMappings, updates);

                Log.WriteInfo(LogMessageTitle, $"Updated flow mappings for {updateCount} rules in management {mgmId}");
            }
        }

        /// <summary>
        /// Get the hash for a network object by first checking if it has technical properties (IP) to calculate the
        /// hash, and if not, looking up a stored hash in flow data. Returns false if no hash can be determined, which
        /// indicates that the object should be skipped (e.g. non-technical objects that need manual creation).
        /// </summary>
        /// <returns></returns>
        internal static bool TryGetFlowNwObjectHash(NetworkObject obj, FlowSyncFlowData flowData, out string hash)
        {
            hash = "";
            if (string.IsNullOrWhiteSpace(obj.IP))
            {
                if (flowData.NwObjectHashes.TryGetValue(obj.Id, out var storedHash) && !string.IsNullOrWhiteSpace(storedHash))
                {
                    hash = storedHash;
                    return true;
                }
                return false; // Skip non-IP objects (e.g. FQDNs) - they need to be manually created
            }

            hash = FlowHashGenerator.GenerateNwObjectHash(obj.IP, NormalizeNwObjectIpEnd(obj));
            return true;
        }

        /// <summary>
        /// Returns the range end of a network object, treating a missing end as a single host address.
        /// obj_ip_end is only mandatory for network, host and machines_range objects, so any other type
        /// carrying an IP would otherwise fail hash generation.
        /// </summary>
        private static string NormalizeNwObjectIpEnd(NetworkObject obj)
        {
            return string.IsNullOrWhiteSpace(obj.IpEnd) ? obj.IP ?? "" : obj.IpEnd;
        }

        /// <summary>
        /// Resolves or calculates the hash for a service object when protocol and ports are available.
        /// </summary>
        internal static bool TryGetFlowSvcObjectHash(NetworkService svc, FlowSyncFlowData flowData, out string hash)
        {
            hash = "";
            if (!svc.ProtoId.HasValue)
            {
                // objects without protocol are not supported - flow svcobjects require a protocol to be meaningful
                return false;
            }
            var portEnd = NormalizeSvcObjectPortEnd(svc);
            if (svc.ProtoId.Value == GlobalConst.kAnyIpProtocolId
                && !svc.DestinationPort.HasValue
                && !portEnd.HasValue)
            {
                hash = FlowHashGenerator.GenerateSvcObjectHash(svc.ProtoId.Value, null, null);
                return true;
            }
            if (!svc.DestinationPort.HasValue || !portEnd.HasValue)
            {
                if (flowData.SvcObjectHashes.TryGetValue(svc.Id, out var storedHash) && !string.IsNullOrWhiteSpace(storedHash))
                {
                    hash = storedHash;
                    return true;
                }
                return false;
            }

            hash = FlowHashGenerator.GenerateSvcObjectHash(svc.ProtoId.Value, svc.DestinationPort.Value, portEnd.Value);
            return true;
        }

        /// <summary>
        /// Returns the port range end of a service, treating a missing end as a single port.
        /// Most importers leave svc_port_end empty for single-port services, which would otherwise
        /// exclude the service and every rule referencing it from the flow data.
        /// </summary>
        private static int? NormalizeSvcObjectPortEnd(NetworkService svc)
        {
            return svc.DestinationPortEnd ?? svc.DestinationPort;
        }

        /// <summary>
        /// Resolves or calculates the hash for a time object when start or end is present.
        /// </summary>
        internal static bool TryGetFlowTimeObjectHash(TimeObject timeObj, FlowSyncFlowData flowData, out string hash)
        {
            hash = "";
            if (!timeObj.StartTime.HasValue && !timeObj.EndTime.HasValue)
            {
                if (flowData.TimeObjectHashes.TryGetValue(timeObj.Id, out var storedHash) && !string.IsNullOrWhiteSpace(storedHash))
                {
                    hash = storedHash;
                    return true;
                }
                return false;
            }

            hash = FlowHashGenerator.GenerateTimeObjectHash(timeObj.StartTime, timeObj.EndTime);
            return true;
        }

        /// <summary>
        /// Builds a list of member hashes for a network group by looking up each flat member's object hash. If any
        /// member is non-technical (no IP) and does not have a stored hash the method returns false indicating that
        /// the group should be skipped. Otherwise, it returns true and outputs the list of member hashes.
        /// </summary>
        private static bool TryBuildNwGroupMemberHashes(NetworkObject group, FlowSyncFlowData flowData, out HashSet<string> memberHashes)
        {
            memberHashes = [];
            if (group.ObjectGroupFlats == null || group.ObjectGroupFlats.Length == 0)
            {
                return false;
            }

            foreach (var member in group.ObjectGroupFlats)
            {
                if (member.Object == null)
                {
                    throw new InvalidOperationException($"Network group member {member.Id} does not have the object included in the query result");
                }
                if (member.Object.Type.Name == ObjectType.Group)
                {
                    continue;
                }
                if (!TryGetFlowNwObjectHash(member.Object, flowData, out var memberHash))
                {
                    return false;
                }
                if (!flowData.NwObjects.ContainsKey(memberHash))
                {
                    // technical member objects should have been previously inserted
                    throw new InvalidOperationException($"Network group member {member.Id} expected to have a corresponding flow object, but it was not found. Hash: {memberHash}");
                }
                memberHashes.Add(memberHash);
            }

            return memberHashes.Count > 0;
        }

        /// <summary>
        /// Builds a list of member hashes for a service group based on flat service members.
        /// </summary>
        private static bool TryBuildSvcGroupMemberHashes(NetworkService group, FlowSyncFlowData flowData, out HashSet<string> memberHashes)
        {
            memberHashes = [];
            if (group.ServiceGroupFlats == null || group.ServiceGroupFlats.Length == 0)
            {
                return false;
            }

            foreach (var member in group.ServiceGroupFlats)
            {
                if (member.Object == null)
                {
                    throw new InvalidOperationException($"Service group member {member.Id} does not have the service included in the query result");
                }
                if (member.Object.Type.Name == ServiceType.Group)
                {
                    continue;
                }
                if (!TryGetFlowSvcObjectHash(member.Object, flowData, out var memberHash))
                {
                    return false;
                }
                if (!flowData.SvcObjects.ContainsKey(memberHash))
                {
                    // technical member services should have been previously inserted; skip the group
                    // rather than aborting the whole management sync
                    Log.WriteWarning(LogMessageTitle, $"Skipping service group {group.Id} because member {member.Id} has no corresponding flow object. Hash: {memberHash}");
                    return false;
                }
                memberHashes.Add(memberHash);
            }

            return memberHashes.Count > 0;
        }

        /// <summary>
        /// Calculates all relevant hashes and collects the ids of all flow objects that technically define the rule
        /// access (src/dst/service), as well as time objects and group ids of any groups used in the rule. If any
        /// non-technical object is encountered that does not have a stored hash the method returns false indicating
        /// that the rule should be skipped. Otherwise, it returns true and outputs a FlowAccessInsert object if the
        /// access does not already exist, along with a flag indicating whether the access is new or already exists.
        /// The flow access insert object can then be used to insert a new flow access if needed, and the mapping
        /// updates can be used to link the rule to the flow access.
        /// </summary>
        private static bool TryBuildRuleAccess(
            Rule rule,
            FlowSyncFlowData flowData,
            Dictionary<string, FlowAccessInsert> pendingAccessInserts,
            Dictionary<string, List<FlowRuleMappingUpdate>> newFlowMappings)
        {
            var sourceIds = new HashSet<long>();
            var sourceGroupIds = new HashSet<long>();
            var destinationIds = new HashSet<long>();
            var destinationGroupIds = new HashSet<long>();
            var serviceIds = new HashSet<long>();
            var serviceGroupIds = new HashSet<long>();
            var timeIds = new HashSet<long>();

            var sourceHashes = new HashSet<string>();
            var destinationHashes = new HashSet<string>();
            var serviceHashes = new HashSet<string>();
            var timeObjectHashes = new HashSet<string>();

            foreach (var location in rule.Froms)
            {
                if (!TryAddRuleNetworkLocation(location.Object, flowData, sourceIds, sourceGroupIds, sourceHashes))
                {
                    Log.WriteDebug(LogMessageTitle, $"Skipping rule {rule.Id} because source object {location.Object.Id} does not have a valid hash and cannot be added to the flow access.");
                    return false;
                }
            }

            foreach (var location in rule.Tos)
            {
                if (!TryAddRuleNetworkLocation(location.Object, flowData, destinationIds, destinationGroupIds, destinationHashes))
                {
                    Log.WriteDebug(LogMessageTitle, $"Skipping rule {rule.Id} because destination object {location.Object.Id} does not have a valid hash and cannot be added to the flow access.");
                    return false;
                }
            }

            foreach (var wrapper in rule.Services)
            {
                if (!TryAddRuleService(wrapper.Content, flowData, serviceIds, serviceGroupIds, serviceHashes))
                {
                    Log.WriteDebug(LogMessageTitle, $"Skipping rule {rule.Id} because service object {wrapper.Content.Id} does not have a valid hash and cannot be added to the flow access.");
                    return false;
                }
            }

            if (sourceHashes.Count == 0 || destinationHashes.Count == 0 || serviceHashes.Count == 0)
            {
                Log.WriteDebug(LogMessageTitle, $"Skipping rule {rule.Id} because one or more required objects do not have valid hashes.");
                return false;
            }

            if (!TryAddRuleTimeObjects(rule.RuleTimes, flowData, timeIds, timeObjectHashes))
            {
                Log.WriteDebug(LogMessageTitle, $"Skipping rule {rule.Id} because time objects do not have valid hashes and cannot be added to the flow access.");
                return false;
            }

            bool allowsTraffic = !rule.IsDropRule();
            string accessHash = FlowHashGenerator.GenerateAccessHash(sourceHashes, destinationHashes, serviceHashes, timeObjectHashes, allowsTraffic);
            var alreadyExists = flowData.Accesses.TryGetValue(accessHash, out var existingAccess);
            var alreadyBeingInserted = pendingAccessInserts.ContainsKey(accessHash);

            if (!newFlowMappings.TryGetValue(accessHash, out var mappingUpdates))
            {
                mappingUpdates = [];
                newFlowMappings.Add(accessHash, mappingUpdates);
            }
            mappingUpdates.Add(new FlowRuleMappingUpdate
            {
                Id = rule.Id,
                FlowId = existingAccess?.Id
            });

            if (!alreadyExists && !alreadyBeingInserted)
            {
                var accessInsert = new FlowAccessInsert
                {
                    AccessHash = accessHash,
                    RequesterId = null,
                    OwnerId = rule.OwnerId,
                    State = FlowState.Implemented,
                    RemovedDate = null,
                    AllowsTraffic = allowsTraffic,
                    AccessSources = FlowAccessInsertHelper.BuildMembersContainer(sourceIds.Select(id => new NwRef { NwObjId = id })),
                    AccessSourceGroups = FlowAccessInsertHelper.BuildMembersContainer(sourceGroupIds.Select(id => new NwGroupRef { NwGroupId = id })),
                    AccessDestinations = FlowAccessInsertHelper.BuildMembersContainer(destinationIds.Select(id => new NwRef { NwObjId = id })),
                    AccessDestinationGroups = FlowAccessInsertHelper.BuildMembersContainer(destinationGroupIds.Select(id => new NwGroupRef { NwGroupId = id })),
                    AccessServices = FlowAccessInsertHelper.BuildMembersContainer(serviceIds.Select(id => new SvcRef { SvcObjId = id })),
                    AccessServiceGroups = FlowAccessInsertHelper.BuildMembersContainer(serviceGroupIds.Select(id => new SvcGroupRef { SvcGroupId = id })),
                    AccessTimeObjects = FlowAccessInsertHelper.BuildMembersContainer(timeIds.Select(id => new TimeRef { TimeObjId = id }))
                };

                pendingAccessInserts.Add(accessHash, accessInsert);
            }

            return true;
        }

        /// <summary>
        /// Collects the flow nwobj ids of the network objects that technically define the rule src/dst, as well as the
        /// flow nwgroup ids of groups used in the rule. If obj is a group, all non-group members' ids are added.
        /// Hashes of all involved non-group objects are added to the provided hash set for later access hash generation
        /// Returns false if any non-technical object is encountered that does not have a stored hash.
        /// An empty group in src/dst is not supported and will also lead to a false return value. An empty group
        /// within a group in src/dst is supported, as long as the top-level group has at least one technical member.
        /// </summary>
        private static bool TryAddRuleNetworkLocation(
            NetworkObject obj,
            FlowSyncFlowData flowData,
            HashSet<long> objectIds,
            HashSet<long> groupIds,
            HashSet<string> hashes)
        {
            if (obj.Type.Name == ObjectType.Group)
            {
                if (!TryBuildNwGroupMemberHashes(obj, flowData, out var memberHashes))
                {
                    return false;
                }
                var groupHash = FlowHashGenerator.GenerateGroupHash(memberHashes);
                if (!flowData.NwGroups.TryGetValue(groupHash, out var flowGroup))
                {
                    return false;
                }
                objectIds.UnionWith(flowGroup.NwGroupMembers.Select(m => m.NwObjectId));
                groupIds.Add(flowGroup.Id);
                hashes.UnionWith(memberHashes);
            }
            else
            {
                if (!TryGetFlowNwObjectHash(obj, flowData, out var objHash))
                {
                    return false;
                }
                if (!flowData.NwObjects.TryGetValue(objHash, out FlowNwObject? flowNwObj))
                {
                    // technical objects should have been previously inserted
                    throw new InvalidOperationException($"Network object {obj.Id} expected to have a corresponding flow object, but it was not found. Hash: {objHash}");
                }
                objectIds.Add(flowNwObj.Id);
                hashes.Add(objHash);
            }

            return true;
        }

        /// <summary>
        /// Collects the flow svcobj ids of the services that technically define the rule service, as well as the
        /// flow svcgroup ids of groups used in the rule. If a group is used, all non-group members' ids are added.
        /// Hashes of all involved non-group services are added to the provided hash set for later access hash
        /// generation. Returns false if any non-technical service is encountered that does not have a stored hash.
        /// An empty group in services is not supported and will also lead to a false return value. An empty group
        /// within a group in services is supported, as long as the top-level group has at least one technical member.
        /// </summary>
        private static bool TryAddRuleService(
            NetworkService svc,
            FlowSyncFlowData flowData,
            HashSet<long> serviceIds,
            HashSet<long> serviceGroupIds,
            HashSet<string> hashes)
        {
            if (svc.Type.Name == ServiceType.Group)
            {
                if (!TryBuildSvcGroupMemberHashes(svc, flowData, out var memberHashes))
                {
                    return false;
                }
                var groupHash = FlowHashGenerator.GenerateGroupHash(memberHashes);
                if (!flowData.SvcGroups.TryGetValue(groupHash, out var flowGroup))
                {
                    return false;
                }
                serviceIds.UnionWith(flowGroup.SvcGroupMembers.Select(m => m.SvcObjectId));
                serviceGroupIds.Add(flowGroup.Id);
                hashes.UnionWith(memberHashes);
            }
            else
            {
                if (!TryGetFlowSvcObjectHash(svc, flowData, out var svcHash))
                {
                    return false;
                }
                if (!flowData.SvcObjects.TryGetValue(svcHash, out FlowSvcObject? flowSvcObj))
                {
                    // technical services should have been previously inserted
                    throw new InvalidOperationException($"Service {svc.Id} expected to have a corresponding flow object, but it was not found. Hash: {svcHash}");
                }
                serviceIds.Add(flowSvcObj.Id);
                hashes.Add(svcHash);
            }

            return true;
        }

        /// <summary>
        /// Collects the flow timeobj ids of the time objects used in the rule.
        /// </summary>
        private static bool TryAddRuleTimeObjects(
            IEnumerable<RuleTime> ruleTimes,
            FlowSyncFlowData flowData,
            HashSet<long> timeIds,
            HashSet<string> timeObjectHashes)
        {
            foreach (var ruleTime in ruleTimes)
            {
                if (ruleTime.TimeObj == null)
                {
                    throw new InvalidOperationException($"RuleTime {ruleTime.Id} does not have the time object included in the query result");
                }
                if (!TryGetFlowTimeObjectHash(ruleTime.TimeObj, flowData, out var timeHash))
                {
                    return false;
                }
                if (!flowData.TimeObjects.TryGetValue(timeHash, out FlowTimeObject? flowTimeObj))
                {
                    // technical time objects should have been previously inserted
                    throw new InvalidOperationException($"Time object {ruleTime.TimeObj.Id} expected to have a corresponding flow object, but it was not found. Hash: {timeHash}");
                }
                timeIds.Add(flowTimeObj.Id);
                timeObjectHashes.Add(timeHash);
            }

            return true;
        }

        /// <summary>
        /// Reports how many entries were left out of the flow data and why. Logged outside the insert branches
        /// so that a management whose entries were all skipped is still visible in the log.
        /// </summary>
        private static void LogSkipped(int mgmId, int skippedCount, string entryType, string reason)
        {
            if (skippedCount > 0)
            {
                Log.WriteInfo(LogMessageTitle, $"Skipped {skippedCount} {entryType} for management {mgmId} ({reason}).");
            }
        }

        /// <summary>
        /// Batch sends update mutations to the database.
        /// </summary>
        private async Task<int> SendUpdateManyAsync(string query, List<object> updates)
        {
            if (updates.Count == 0)
                return 0;
            var result = await apiConnection.SendQueryAsync<List<MutationResult>>(query, new { updates });
            return result?.Sum(r => r.AffectedRows) ?? 0;
        }

    }
}
