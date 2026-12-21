using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Services.Flow;
using NUnit.Framework;
using System.Reflection;

namespace FWO.Test
{
    [TestFixture]
    internal class FlowSyncTest
    {
        private const int kCentralEuropeanOffsetHours = 1;
        private const string kStaleHash = "1111111111111111111111111111111111111111111111111111111111111111";
        private const string kOtherStaleHash = "2222222222222222222222222222222222222222222222222222222222222222";

        private sealed class FlowSyncTestApiConn : SimulatedApiConnection
        {
            private long nextFlowNetworkObjectId = 100;
            private long nextFlowNetworkGroupId = 150;
            private long nextFlowServiceObjectId = 200;
            private long nextFlowServiceGroupId = 240;
            private long nextFlowTimeObjectId = 250;
            private long nextFlowAccessId = 300;

            public List<FlowNwObject> FlowNetworkObjects { get; } = [];
            public List<FlowNwGroup> FlowNetworkGroups { get; } = [];
            public List<FlowSvcObject> FlowServiceObjects { get; } = [];
            public List<FlowSvcGroup> FlowServiceGroups { get; } = [];
            public List<FlowTimeObject> FlowTimeObjects { get; } = [];
            public List<FlowAccess> FlowAccesses { get; } = [];
            public List<FlowNamingCandidate> NetworkNamingCandidates { get; } = [];
            public List<FlowNamingCandidate> NetworkGroupNamingCandidates { get; } = [];
            public List<FlowNamingCandidate> ServiceNamingCandidates { get; } = [];
            public List<FlowNamingCandidate> ServiceGroupNamingCandidates { get; } = [];
            public List<FlowNamingCandidate> TimeNamingCandidates { get; } = [];
            public bool FailsNaming { get; set; }
            public List<(long Id, string Name)> UpdatedFlowObjectNames { get; } = [];
            public List<(string Mutation, string Name)> UpdatedFlowNames { get; } = [];
            public List<FlowNwObjectInsert> InsertedNetworkObjects { get; } = [];
            public List<FlowNwGroupInsert> InsertedNetworkGroups { get; } = [];
            public List<FlowSvcObjectInsert> InsertedServiceObjects { get; } = [];
            public List<FlowSvcGroupInsert> InsertedServiceGroups { get; } = [];
            public List<FlowTimeObjectInsert> InsertedTimeObjects { get; } = [];
            public List<FlowAccessInsert> InsertedAccesses { get; } = [];
            public List<object> NetworkObjectMappingUpdates { get; } = [];
            public List<object> ServiceObjectMappingUpdates { get; } = [];
            public List<object> TimeObjectMappingUpdates { get; } = [];
            public List<object> RuleMappingUpdates { get; } = [];
            public List<object?> HashUpdates { get; } = [];
            public bool RemovedMappingsCleared { get; private set; }
            public long? CompletedImportControlId { get; private set; }

            public FlowSyncManagementData ManagementData { get; set; } = new();
            public Dictionary<int, FlowSyncManagementData> ManagementDataById { get; set; } = [];
            public HashSet<int> ManagementIdsWithoutData { get; } = [];
            public List<ImportControl> PendingImports { get; set; } = [];
            public List<SuperMgmToMgmsMapping> SuperMgmToMgmsMappings { get; set; } = [];
            public bool ReturnsNullSuperManagementMappings { get; set; }
            public List<int> ManagementDataRequests { get; } = [];
            public List<(long ControlId, int MgmId)> CompletedImportControlUpdates { get; } = [];
            public Action? OnRemovedMappingsCleared { get; set; }
            public List<Alert> Alerts { get; } = [];
            public Dictionary<int, List<FlowSyncSkipCauseInsert>> StoredSkipCauses { get; } = [];
            public List<FlowSyncRequest> Requests { get; set; } = [];
            public List<(List<int> MgmIds, DateTime HandledUntil)> CompletedRequests { get; } = [];
            public List<(int MgmId, bool? Succeeded)> StatusUpdates { get; } = [];

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == FlowQueries.getPendingFlowSyncImports)
                {
                    return Task.FromResult((T)(object)PendingImports);
                }
                if (query == DeviceQueries.getMgmIdsBySuperMgmId)
                {
                    if (ReturnsNullSuperManagementMappings)
                    {
                        return Task.FromResult<T>(default!);
                    }

                    return Task.FromResult((T)(object)SuperMgmToMgmsMappings);
                }
                if (query == FlowQueries.getFlowSyncManagementData)
                {
                    int mgmId = GetVariable<int>(variables, "mgmId");
                    ManagementDataRequests.Add(mgmId);
                    if (ManagementIdsWithoutData.Contains(mgmId))
                    {
                        return Task.FromResult((T)(object)new List<FlowSyncManagementData>());
                    }
                    if (ManagementDataById.TryGetValue(mgmId, out FlowSyncManagementData? managementData))
                    {
                        return Task.FromResult((T)(object)new List<FlowSyncManagementData> { managementData });
                    }

                    return Task.FromResult((T)(object)new List<FlowSyncManagementData> { ManagementData });
                }
                if (query == FlowQueries.getFlowSyncNwObjects)
                {
                    return Task.FromResult((T)(object)FlowNetworkObjects);
                }
                if (query == FlowQueries.getFlowSyncNwGroups)
                {
                    return Task.FromResult((T)(object)FlowNetworkGroups);
                }
                if (query == FlowQueries.getFlowSyncSvcObjects)
                {
                    return Task.FromResult((T)(object)FlowServiceObjects);
                }
                if (query == FlowQueries.getFlowSyncSvcGroups)
                {
                    return Task.FromResult((T)(object)FlowServiceGroups);
                }
                if (query == FlowQueries.getFlowSyncTimeObjects)
                {
                    return Task.FromResult((T)(object)FlowTimeObjects);
                }
                if (query == FlowQueries.getFlowSyncAccesses)
                {
                    return Task.FromResult((T)(object)FlowAccesses);
                }
                if (query == FlowQueries.getFlowNwObjectNamingCandidates)
                {
                    if (FailsNaming)
                    {
                        throw new InvalidOperationException("naming query failed");
                    }
                    return Task.FromResult((T)(object)NetworkNamingCandidates);
                }
                if (query == FlowQueries.getFlowNwGroupNamingCandidates)
                {
                    return Task.FromResult((T)(object)NetworkGroupNamingCandidates);
                }
                if (query == FlowQueries.getFlowSvcObjectNamingCandidates)
                {
                    return Task.FromResult((T)(object)ServiceNamingCandidates);
                }
                if (query == FlowQueries.getFlowSvcGroupNamingCandidates)
                {
                    return Task.FromResult((T)(object)ServiceGroupNamingCandidates);
                }
                if (query == FlowQueries.getFlowTimeObjectNamingCandidates)
                {
                    return Task.FromResult((T)(object)TimeNamingCandidates);
                }
                if (query == FlowQueries.insertFlowNwObjects)
                {
                    List<FlowNwObjectInsert> inserts = GetObjects<FlowNwObjectInsert>(variables);
                    InsertedNetworkObjects.AddRange(inserts);
                    List<FlowNwObject> inserted = [.. inserts.Select(insert => new FlowNwObject
                    {
                        Id = ++nextFlowNetworkObjectId,
                        Name = insert.Name,
                        IpStart = insert.IpStart,
                        IpEnd = insert.IpEnd,
                        Hash = insert.NwObjHash ?? "",
                        State = insert.State ?? "",
                        RemovedDate = insert.RemovedDate,
                        ShowInRequestModule = insert.ShowInRequestModule
                    })];
                    FlowNetworkObjects.AddRange(inserted);
                    return Task.FromResult((T)(object)new FlowNwObjectInsertResult { Returning = inserted });
                }
                if (query == FlowQueries.insertFlowNwGroups)
                {
                    List<FlowNwGroupInsert> inserts = GetObjects<FlowNwGroupInsert>(variables);
                    InsertedNetworkGroups.AddRange(inserts);
                    List<FlowNwGroup> inserted = [.. inserts.Select(insert => new FlowNwGroup
                    {
                        Id = ++nextFlowNetworkGroupId,
                        Name = insert.Name ?? "",
                        Hash = insert.NwGrpHash ?? "",
                        State = insert.State ?? "",
                        RemovedDate = insert.RemovedDate,
                        ShowInRequestModule = insert.ShowInRequestModule,
                        NwGroupMembers = [.. (insert.NwGroupMembers?.Data ?? []).Select(member => new FlowNwGroupMember
                        {
                            NwGroupId = nextFlowNetworkGroupId,
                            NwObjectId = member.NwObjId
                        })]
                    })];
                    FlowNetworkGroups.AddRange(inserted);
                    return Task.FromResult((T)(object)new FlowNwGroupInsertResult { Returning = inserted });
                }
                if (query == FlowQueries.insertFlowSvcObjects)
                {
                    List<FlowSvcObjectInsert> inserts = GetObjects<FlowSvcObjectInsert>(variables);
                    InsertedServiceObjects.AddRange(inserts);
                    List<FlowSvcObject> inserted = [.. inserts.Select(insert => new FlowSvcObject
                    {
                        Id = ++nextFlowServiceObjectId,
                        Name = insert.Name ?? "",
                        PortStart = insert.PortStart,
                        PortEnd = insert.PortEnd,
                        ProtoId = insert.IpProtoId,
                        Hash = insert.SvcObjHash ?? "",
                        State = insert.State ?? "",
                        RemovedDate = insert.RemovedDate,
                        ShowInRequestModule = insert.ShowInRequestModule
                    })];
                    FlowServiceObjects.AddRange(inserted);
                    return Task.FromResult((T)(object)new FlowSvcObjectInsertResult { Returning = inserted });
                }
                if (query == FlowQueries.insertFlowSvcGroups)
                {
                    List<FlowSvcGroupInsert> inserts = GetObjects<FlowSvcGroupInsert>(variables);
                    InsertedServiceGroups.AddRange(inserts);
                    List<FlowSvcGroup> inserted = [.. inserts.Select(insert => new FlowSvcGroup
                    {
                        Id = ++nextFlowServiceGroupId,
                        Name = insert.Name ?? "",
                        Hash = insert.SvcGrpHash ?? "",
                        State = insert.State ?? "",
                        RemovedDate = insert.RemovedDate,
                        ShowInRequestModule = insert.ShowInRequestModule,
                        SvcGroupMembers = [.. (insert.SvcGroupMembers?.Data ?? []).Select(member => new FlowSvcGroupMember
                        {
                            SvcGroupId = nextFlowServiceGroupId,
                            SvcObjectId = member.SvcObjId
                        })]
                    })];
                    FlowServiceGroups.AddRange(inserted);
                    return Task.FromResult((T)(object)new FlowSvcGroupInsertResult { Returning = inserted });
                }
                if (query == FlowQueries.insertFlowTimeObjects)
                {
                    List<FlowTimeObjectInsert> inserts = GetObjects<FlowTimeObjectInsert>(variables);
                    InsertedTimeObjects.AddRange(inserts);
                    List<FlowTimeObject> inserted = [.. inserts.Select(insert => new FlowTimeObject
                    {
                        Id = ++nextFlowTimeObjectId,
                        Name = insert.Name ?? "",
                        StartTime = insert.StartTime,
                        EndTime = insert.EndTime,
                        Hash = insert.TimeObjHash ?? "",
                        State = insert.State ?? "",
                        RemovedDate = insert.RemovedDate,
                        ShowInRequestModule = insert.ShowInRequestModule
                    })];
                    FlowTimeObjects.AddRange(inserted);
                    return Task.FromResult((T)(object)new FlowTimeObjectInsertResult { Returning = inserted });
                }
                if (query == FlowQueries.insertFlowAccesses)
                {
                    List<FlowAccessInsert> inserts = GetObjects<FlowAccessInsert>(variables);
                    InsertedAccesses.AddRange(inserts);
                    List<FlowAccess> inserted = [.. inserts.Select(insert => new FlowAccess
                    {
                        Id = ++nextFlowAccessId,
                        Hash = insert.AccessHash ?? "",
                        OwnerId = insert.OwnerId,
                        State = insert.State ?? "",
                        RemovedDate = insert.RemovedDate,
                        AllowsTraffic = insert.AllowsTraffic
                    })];
                    FlowAccesses.AddRange(inserted);
                    return Task.FromResult((T)(object)new FlowAccessInsertResult { Returning = inserted });
                }
                if (query == FlowQueries.updateObjectFlowMappings)
                {
                    NetworkObjectMappingUpdates.AddRange(GetUpdates(variables));
                    return Task.FromResult((T)(object)new List<MutationResult> { new() { AffectedRows = NetworkObjectMappingUpdates.Count } });
                }
                if (query == FlowQueries.updateServiceFlowMappings)
                {
                    ServiceObjectMappingUpdates.AddRange(GetUpdates(variables));
                    return Task.FromResult((T)(object)new List<MutationResult> { new() { AffectedRows = ServiceObjectMappingUpdates.Count } });
                }
                if (query == FlowQueries.updateTimeObjectFlowMappings)
                {
                    TimeObjectMappingUpdates.AddRange(GetUpdates(variables));
                    return Task.FromResult((T)(object)new List<MutationResult> { new() { AffectedRows = TimeObjectMappingUpdates.Count } });
                }
                if (query == FlowQueries.updateRuleFlowMappings)
                {
                    RuleMappingUpdates.AddRange(GetUpdates(variables));
                    return Task.FromResult((T)(object)new List<MutationResult> { new() { AffectedRows = RuleMappingUpdates.Count } });
                }
                if (query == FlowQueries.updateFlowHashes)
                {
                    HashUpdates.Add(variables);
                    ApplyHashUpdates(variables);
                    return Task.FromResult((T)(object)new List<MutationResult> { new() { AffectedRows = 1 } });
                }
                if (query == FlowQueries.updateFlowMappingsForRemoved)
                {
                    RemovedMappingsCleared = true;
                    OnRemovedMappingsCleared?.Invoke();
                    return Task.FromResult((T)(object)new MutationResult { AffectedRows = 0 });
                }
                if (query == FlowQueries.updateImportControlForFlowSync)
                {
                    CompletedImportControlId = GetVariable<long>(variables, "controlId");
                    CompletedImportControlUpdates.Add((CompletedImportControlId.Value, GetVariable<int>(variables, "mgmId")));
                    return Task.FromResult((T)(object)new MutationResult { AffectedRows = 1 });
                }
                if (query == FlowMutations.updateFlowNwObjects)
                {
                    foreach (object update in GetUpdates(variables))
                    {
                        Dictionary<string, object> where = update.GetType().GetProperty("where")?.GetValue(update) as Dictionary<string, object>
                            ?? throw new AssertionException("Missing where payload.");
                        object nwObjectId = where.GetValueOrDefault("nwobj_id") ?? throw new AssertionException("Missing nwobj_id payload.");
                        object equals = nwObjectId.GetType().GetProperty("_eq")?.GetValue(nwObjectId) ?? throw new AssertionException("Missing _eq payload.");
                        object set = update.GetType().GetProperty("_set")?.GetValue(update) ?? throw new AssertionException("Missing _set payload.");
                        string name = (string)(set.GetType().GetProperty("name")?.GetValue(set) ?? throw new AssertionException("Missing name payload."));
                        UpdatedFlowObjectNames.Add(((long)equals, name));
                        UpdatedFlowNames.Add((query, name));
                    }

                    return Task.FromResult((T)(object)new List<MutationResult>());
                }
                if (query == FlowMutations.updateFlowNwGroups ||
                    query == FlowMutations.updateFlowSvcObjects ||
                    query == FlowMutations.updateFlowSvcGroups ||
                    query == FlowMutations.updateFlowTimeObjects)
                {
                    foreach (object update in GetUpdates(variables))
                    {
                        object set = update.GetType().GetProperty("_set")?.GetValue(update) ?? throw new AssertionException("Missing _set payload.");
                        string name = (string)(set.GetType().GetProperty("name")?.GetValue(set) ?? throw new AssertionException("Missing name payload."));
                        UpdatedFlowNames.Add((query, name));
                    }

                    return Task.FromResult((T)(object)new List<MutationResult>());
                }
                if (query == FlowQueries.getFlowSyncRequests)
                {
                    return Task.FromResult((T)(object)Requests);
                }
                if (query == FlowQueries.setFlowSyncStarted)
                {
                    StatusUpdates.Add((GetVariable<int>(variables, "mgmId"), null));
                    return Task.FromResult((T)new object());
                }
                if (query == FlowQueries.setFlowSyncFinished)
                {
                    StatusUpdates.Add((GetVariable<int>(variables, "mgmId"), GetVariable<bool>(variables, "succeeded")));
                    return Task.FromResult((T)new object());
                }
                if (query == FlowQueries.deleteFlowSyncRequests)
                {
                    CompletedRequests.Add((GetVariable<List<int>>(variables, "mgmIds"), GetVariable<DateTime>(variables, "handledUntil")));
                    return Task.FromResult((T)(object)new MutationResult { AffectedRows = 1 });
                }
                if (query == FlowQueries.replaceFlowSyncSkipCauses)
                {
                    int mgmId = GetVariable<int>(variables, "mgmId");
                    // like the mutation, the result counts the deleted rows that blocked rules
                    int previousBlockingCount = StoredSkipCauses.GetValueOrDefault(mgmId, []).Count(cause => cause.BlockedRuleCount > 0);
                    StoredSkipCauses[mgmId] = GetVariable<List<FlowSyncSkipCauseInsert>>(variables, "causes");
                    return Task.FromResult((T)(object)new MutationResult { AffectedRows = previousBlockingCount });
                }
                if (query == MonitorQueries.getLatestAlertByManagement)
                {
                    int mgmId = GetVariable<int>(variables, "mgmId");
                    int alertCode = GetVariable<int>(variables, "alertCode");
                    List<Alert> latest = [.. Alerts.Where(alert => alert.ManagementId == mgmId && (int?)alert.AlertCode == alertCode)
                        .OrderByDescending(alert => alert.Id).Take(1)];
                    return Task.FromResult((T)(object)latest);
                }
                if (query == MonitorQueries.getOpenAlerts)
                {
                    return Task.FromResult((T)(object)Alerts.Where(alert => alert.AckTimestamp == null).ToList());
                }
                if (query == MonitorQueries.addAlert)
                {
                    long alertId = Alerts.Count + 1;
                    Alerts.Add(new Alert
                    {
                        Id = alertId,
                        Source = GetVariable<string>(variables, "source"),
                        Title = GetVariable<string>(variables, "title"),
                        Description = GetVariable<string>(variables, "description"),
                        ManagementId = GetVariable<int?>(variables, "mgmId"),
                        AlertCode = (AlertCode)GetVariable<int>(variables, "alertCode")
                    });
                    return Task.FromResult((T)(object)new ReturnIdWrapper { ReturnIds = [new ReturnId { NewIdLong = alertId }] });
                }
                if (query == MonitorQueries.acknowledgeAlert)
                {
                    long alertId = GetVariable<long>(variables, "id");
                    Alerts.Single(alert => alert.Id == alertId).AckTimestamp = GetVariable<DateTime>(variables, "ackTime");
                    return Task.FromResult((T)(object)new ReturnId { AffectedRows = 1 });
                }

                throw new AssertionException($"Unexpected query: {query}");
            }

            /// <summary>
            /// Applies the recalculated hashes to the stored flow entries so that a subsequent fetch
            /// returns the repaired flow data, like the database would.
            /// </summary>
            private void ApplyHashUpdates(object? variables)
            {
                foreach ((long id, string hash) in ReadHashUpdates(variables, "nwObjectHashes", "nwobj_id", "nwobj_hash"))
                {
                    FlowNetworkObjects.Single(entry => entry.Id == id).Hash = hash;
                }
                foreach ((long id, string hash) in ReadHashUpdates(variables, "nwGroupHashes", "nwgrp_id", "nwgrp_hash"))
                {
                    FlowNetworkGroups.Single(entry => entry.Id == id).Hash = hash;
                }
                foreach ((long id, string hash) in ReadHashUpdates(variables, "svcObjectHashes", "svcobj_id", "svcobj_hash"))
                {
                    FlowServiceObjects.Single(entry => entry.Id == id).Hash = hash;
                }
                foreach ((long id, string hash) in ReadHashUpdates(variables, "svcGroupHashes", "svcgrp_id", "svcgrp_hash"))
                {
                    FlowServiceGroups.Single(entry => entry.Id == id).Hash = hash;
                }
                foreach ((long id, string hash) in ReadHashUpdates(variables, "timeObjectHashes", "timeobj_id", "timeobj_hash"))
                {
                    FlowTimeObjects.Single(entry => entry.Id == id).Hash = hash;
                }
                foreach ((long id, string hash) in ReadHashUpdates(variables, "accessHashes", "access_id", "access_hash"))
                {
                    FlowAccesses.Single(entry => entry.Id == id).Hash = hash;
                }
            }

            private static List<(long Id, string Hash)> ReadHashUpdates(object? variables, string propertyName, string idField, string hashField)
            {
                List<object> updates = GetVariable<List<object>>(variables, propertyName) ?? [];
                List<(long Id, string Hash)> hashUpdates = [];

                foreach (object update in updates)
                {
                    object idFilter = GetVariable<object>(GetVariable<object>(update, "where"), idField);
                    hashUpdates.Add((GetVariable<long>(idFilter, "_eq"), GetVariable<string>(GetVariable<object>(update, "_set"), hashField)));
                }

                return hashUpdates;
            }

            private static List<TObject> GetObjects<TObject>(object? variables)
            {
                object? objects = variables?.GetType().GetProperty("objects")?.GetValue(variables);
                return objects switch
                {
                    IEnumerable<TObject> typedObjects => [.. typedObjects],
                    _ => throw new AssertionException("Mutation variables did not contain the expected objects list.")
                };
            }

            private static List<object> GetUpdates(object? variables)
            {
                object? updates = variables?.GetType().GetProperty("updates")?.GetValue(variables);
                return updates switch
                {
                    IEnumerable<object> typedUpdates => [.. typedUpdates],
                    _ => throw new AssertionException("Mutation variables did not contain the expected updates list.")
                };
            }
        }

        [Test]
        public async Task Run_ReturnsFalseWhenNoPendingImportsExist()
        {
            FlowSyncTestApiConn apiConn = new();
            FlowSync flowSync = new(apiConn, new GlobalConfig());

            bool result = await flowSync.Run();

            Assert.That(result, Is.False);
            Assert.That(apiConn.InsertedNetworkObjects, Is.Empty);
            Assert.That(apiConn.CompletedImportControlId, Is.Null);
        }

        [Test]
        public async Task Run_ReturnsFalseWhenPendingImportsHaveNoManagementId()
        {
            FlowSyncTestApiConn apiConn = new()
            {
                PendingImports = [new ImportControl { ControlId = 9, MgmId = null }]
            };
            FlowSync flowSync = new(apiConn, new GlobalConfig());

            bool result = await flowSync.Run();

            Assert.That(result, Is.False);
            Assert.That(apiConn.InsertedNetworkObjects, Is.Empty);
            Assert.That(apiConn.CompletedImportControlId, Is.Null);
        }

        [Test]
        public async Task Run_ReturnsFalseWhenNoManagementDataIsReturned()
        {
            FlowSyncTestApiConn apiConn = new()
            {
                PendingImports = [new ImportControl { ControlId = 9, MgmId = 7 }]
            };
            apiConn.ManagementIdsWithoutData.Add(7);
            FlowSync flowSync = new(apiConn, new GlobalConfig());

            bool result = await flowSync.Run();

            Assert.That(result, Is.False);
            Assert.That(apiConn.InsertedNetworkObjects, Is.Empty);
            Assert.That(apiConn.RemovedMappingsCleared, Is.False);
            Assert.That(apiConn.CompletedImportControlId, Is.Null);
        }

        [Test]
        [TestCase(false)]
        [TestCase(true)]
        public async Task Run_SynchronizesManagementWithoutSuperManagementMappings(bool returnsNullMappings)
        {
            FlowSyncTestApiConn apiConn = new()
            {
                PendingImports = [new ImportControl { ControlId = 9, MgmId = 7 }],
                ReturnsNullSuperManagementMappings = returnsNullMappings
            };
            FlowSync flowSync = new(apiConn, new GlobalConfig());

            bool result = await flowSync.Run();

            List<int> expectedManagementDataRequests = [7];
            List<(long ControlId, int MgmId)> expectedCompletedImportControlUpdates = [(9, 7)];
            Assert.That(result, Is.True);
            Assert.That(apiConn.ManagementDataRequests, Is.EqualTo(expectedManagementDataRequests));
            Assert.That(apiConn.CompletedImportControlUpdates, Is.EqualTo(expectedCompletedImportControlUpdates));
        }

        [Test]
        public async Task Run_CanceledAfterFirstManagement_CompletesOnlyItsImport()
        {
            using CancellationTokenSource cancellationTokenSource = new();
            FlowSyncTestApiConn apiConn = new()
            {
                PendingImports = [new ImportControl { ControlId = 9, MgmId = 7 }, new ImportControl { ControlId = 10, MgmId = 8 }],
                OnRemovedMappingsCleared = cancellationTokenSource.Cancel
            };
            FlowSync flowSync = new(apiConn, new GlobalConfig());

            await Assert.ThrowsAsync<OperationCanceledException>(async () => await flowSync.Run(cancellationTokenSource.Token));

            List<int> expectedManagementDataRequests = [7];
            List<(long ControlId, int MgmId)> expectedCompletedImportControlUpdates = [(9, 7)];
            Assert.That(apiConn.ManagementDataRequests, Is.EqualTo(expectedManagementDataRequests));
            Assert.That(apiConn.CompletedImportControlUpdates, Is.EqualTo(expectedCompletedImportControlUpdates));
        }

        [Test]
        public async Task Run_SynchronizesSubManagementsWithoutCompletingArtificialImports()
        {
            FlowSyncTestApiConn apiConn = new();
            apiConn.PendingImports.Add(new ImportControl { ControlId = 9, MgmId = 1 });
            SuperMgmToMgmsMapping superMgmToMgmsMapping = new()
            {
                SuperMgmId = 1
            };
            superMgmToMgmsMapping.SubMgmIds.Add(new SubMgmId { MgmId = 2 });
            superMgmToMgmsMapping.SubMgmIds.Add(new SubMgmId { MgmId = 3 });
            apiConn.SuperMgmToMgmsMappings.Add(superMgmToMgmsMapping);
            apiConn.ManagementDataById.Add(1, new FlowSyncManagementData { Id = 1 });
            apiConn.ManagementDataById.Add(2, new FlowSyncManagementData { Id = 2 });
            apiConn.ManagementDataById.Add(3, new FlowSyncManagementData { Id = 3 });
            FlowSync flowSync = new(apiConn, new GlobalConfig());

            bool result = await flowSync.Run();

            List<int> expectedManagementDataRequests = [1, 2, 3];
            List<(long ControlId, int MgmId)> expectedCompletedImportControlUpdates = [(9, 1)];
            Assert.That(result, Is.True);
            Assert.That(apiConn.ManagementDataRequests, Is.EqualTo(expectedManagementDataRequests));
            Assert.That(apiConn.CompletedImportControlUpdates, Is.EqualTo(expectedCompletedImportControlUpdates));
        }

        [Test]
        public async Task Run_CompletesPendingSubManagementImportsWhenSuperManagementSyncFails()
        {
            FlowSyncTestApiConn apiConn = new();
            apiConn.PendingImports.Add(new ImportControl { ControlId = 9, MgmId = 1 });
            apiConn.PendingImports.Add(new ImportControl { ControlId = 10, MgmId = 2 });
            apiConn.PendingImports.Add(new ImportControl { ControlId = 11, MgmId = 3 });
            SuperMgmToMgmsMapping superMgmToMgmsMapping = new()
            {
                SuperMgmId = 1
            };
            superMgmToMgmsMapping.SubMgmIds.Add(new SubMgmId { MgmId = 2 });
            superMgmToMgmsMapping.SubMgmIds.Add(new SubMgmId { MgmId = 3 });
            apiConn.SuperMgmToMgmsMappings.Add(superMgmToMgmsMapping);
            apiConn.ManagementIdsWithoutData.Add(1);
            FlowSync flowSync = new(apiConn, new GlobalConfig());

            bool result = await flowSync.Run();

            List<int> expectedManagementDataRequests = [1, 2, 3];
            List<(long ControlId, int MgmId)> expectedCompletedImportControlUpdates = [(10, 2), (11, 3)];
            Assert.That(result, Is.True);
            Assert.That(apiConn.ManagementDataRequests, Is.EqualTo(expectedManagementDataRequests));
            Assert.That(apiConn.CompletedImportControlUpdates, Is.EqualTo(expectedCompletedImportControlUpdates));
        }

        [Test]
        public async Task Run_DoesNotCompleteSuperManagementImportWhenSubManagementSyncFails()
        {
            FlowSyncTestApiConn apiConn = new();
            apiConn.PendingImports.Add(new ImportControl { ControlId = 9, MgmId = 1 });
            SuperMgmToMgmsMapping superMgmToMgmsMapping = new()
            {
                SuperMgmId = 1
            };
            superMgmToMgmsMapping.SubMgmIds.Add(new SubMgmId { MgmId = 2 });
            superMgmToMgmsMapping.SubMgmIds.Add(new SubMgmId { MgmId = 3 });
            apiConn.SuperMgmToMgmsMappings.Add(superMgmToMgmsMapping);
            apiConn.ManagementDataById.Add(1, new FlowSyncManagementData { Id = 1 });
            apiConn.ManagementDataById.Add(2, new FlowSyncManagementData { Id = 2 });
            apiConn.ManagementIdsWithoutData.Add(3);
            FlowSync flowSync = new(apiConn, new GlobalConfig());

            bool result = await flowSync.Run();

            List<int> expectedManagementDataRequests = [1, 2, 3];
            Assert.That(result, Is.True);
            Assert.That(apiConn.ManagementDataRequests, Is.EqualTo(expectedManagementDataRequests));
            List<(long ControlId, int MgmId)> expectedCompletedImportControlUpdates = [];
            Assert.That(apiConn.CompletedImportControlUpdates, Is.EqualTo(expectedCompletedImportControlUpdates));
        }

        [Test]
        public async Task Run_SynchronizesSuperManagementBeforeHigherRankedSubManagement()
        {
            FlowSyncTestApiConn apiConn = new();
            apiConn.PendingImports.Add(new ImportControl { ControlId = 1, MgmId = 1 });
            apiConn.PendingImports.Add(new ImportControl { ControlId = 3, MgmId = 3 });
            SuperMgmToMgmsMapping superMgmToMgmsMapping = new()
            {
                SuperMgmId = 1
            };
            superMgmToMgmsMapping.SubMgmIds.Add(new SubMgmId { MgmId = 2 });
            apiConn.SuperMgmToMgmsMappings.Add(superMgmToMgmsMapping);
            FlowSync flowSync = new(apiConn, new GlobalConfig { FlowNamingSourceManagementRanking = "[2,3,1]" });

            await flowSync.Run();

            List<int> expectedManagementDataRequests = [1, 3, 2];
            Assert.That(apiConn.ManagementDataRequests, Is.EqualTo(expectedManagementDataRequests));
        }

        [Test]
        public async Task Run_SynchronizesSuperManagementBeforeOlderSubManagementImport()
        {
            FlowSyncTestApiConn apiConn = new();
            apiConn.PendingImports.Add(new ImportControl { ControlId = 1, MgmId = 2 });
            apiConn.PendingImports.Add(new ImportControl { ControlId = 2, MgmId = 1 });
            SuperMgmToMgmsMapping superMgmToMgmsMapping = new()
            {
                SuperMgmId = 1
            };
            superMgmToMgmsMapping.SubMgmIds.Add(new SubMgmId { MgmId = 2 });
            apiConn.SuperMgmToMgmsMappings.Add(superMgmToMgmsMapping);
            FlowSync flowSync = new(apiConn, new GlobalConfig());

            await flowSync.Run();

            List<int> expectedManagementDataRequests = [1, 2];
            Assert.That(apiConn.ManagementDataRequests, Is.EqualTo(expectedManagementDataRequests));
        }

        [Test]
        public async Task Run_InsertsMissingFlowObjectsAccessAndUpdatesMappings()
        {
            NetworkObject source = CreateNetworkObject(1, "src", "10.0.0.1", "10.0.0.1");
            NetworkObject destination = CreateNetworkObject(2, "dst", "10.0.1.1", "10.0.1.1");
            NetworkService service = CreateService(3, "https", 6, 443, 443);
            Rule rule = new()
            {
                Id = 4,
                OwnerId = 5,
                Froms = [new NetworkLocation(new NetworkUser(), source)],
                Tos = [new NetworkLocation(new NetworkUser(), destination)],
                Services = [new ServiceWrapper { Content = service }]
            };
            FlowSyncTestApiConn apiConn = new()
            {
                PendingImports = [new ImportControl { ControlId = 9, MgmId = 7 }],
                ManagementData = new FlowSyncManagementData
                {
                    Id = 7,
                    NetworkObjects = [source, destination],
                    ServiceObjects = [service],
                    Rules = [rule]
                }
            };
            FlowSync flowSync = new(apiConn, new GlobalConfig());

            bool result = await flowSync.Run();

            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedNetworkObjects, Has.Count.EqualTo(2));
            Assert.That(apiConn.InsertedNetworkObjects.Select(insert => insert.State), Is.All.EqualTo(FlowState.Implemented));
            Assert.That(apiConn.InsertedServiceObjects, Has.Count.EqualTo(1));
            Assert.That(apiConn.InsertedServiceObjects[0].State, Is.EqualTo(FlowState.Implemented));
            Assert.That(apiConn.InsertedAccesses, Has.Count.EqualTo(1));
            Assert.That(apiConn.InsertedAccesses[0].OwnerId, Is.EqualTo(5));
            Assert.That(apiConn.InsertedAccesses[0].State, Is.EqualTo(FlowState.Implemented));
            Assert.That(apiConn.InsertedAccesses[0].AllowsTraffic, Is.True);
            Assert.That(apiConn.NetworkObjectMappingUpdates, Has.Count.EqualTo(2));
            Assert.That(apiConn.ServiceObjectMappingUpdates, Has.Count.EqualTo(1));
            Assert.That(apiConn.RuleMappingUpdates, Has.Count.EqualTo(1));
            Assert.That(apiConn.RemovedMappingsCleared, Is.True);
            Assert.That(apiConn.CompletedImportControlId, Is.EqualTo(9));
        }

        [Test]
        public async Task Run_SyncsServiceAndRuleWhenPortEndIsMissing()
        {
            NetworkObject source = CreateNetworkObject(1, "src", "10.0.0.1", "10.0.0.1");
            NetworkObject destination = CreateNetworkObject(2, "dst", "10.0.1.1", "10.0.1.1");
            NetworkService service = CreateService(3, "https", 6, 443, 443);
            service.DestinationPortEnd = null;
            FlowSyncTestApiConn apiConn = new()
            {
                PendingImports = [new ImportControl { ControlId = 9, MgmId = 7 }],
                ManagementData = new FlowSyncManagementData
                {
                    Id = 7,
                    NetworkObjects = [source, destination],
                    ServiceObjects = [service],
                    Rules = [CreateRule(4, source, destination, service)]
                }
            };
            FlowSync flowSync = new(apiConn, new GlobalConfig());

            bool result = await flowSync.Run();

            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedServiceObjects, Has.Count.EqualTo(1));
            Assert.Multiple(() =>
            {
                Assert.That(apiConn.InsertedServiceObjects[0].PortStart, Is.EqualTo(443));
                Assert.That(apiConn.InsertedServiceObjects[0].PortEnd, Is.EqualTo(443));
                Assert.That(apiConn.InsertedServiceObjects[0].SvcObjHash, Is.EqualTo(FlowHashGenerator.GenerateSvcObjectHash(6, 443, 443)));
                Assert.That(apiConn.InsertedAccesses, Has.Count.EqualTo(1));
                Assert.That(apiConn.RuleMappingUpdates, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task Run_SkipsServiceGroupWithoutFailingWhenMemberHasNoFlowObject()
        {
            NetworkObject source = CreateNetworkObject(1, "src", "10.0.0.1", "10.0.0.1");
            NetworkObject destination = CreateNetworkObject(2, "dst", "10.0.1.1", "10.0.1.1");
            NetworkService service = CreateService(3, "https", 6, 443, 443);
            // the group member is never offered as a service object, so no flow object is created for it
            NetworkService unsyncedMember = CreateService(5, "ssh", 6, 22, 22);
            NetworkService serviceGroup = CreateServiceGroup(6, "web-and-ssh", unsyncedMember);
            FlowSyncTestApiConn apiConn = new()
            {
                PendingImports = [new ImportControl { ControlId = 9, MgmId = 7 }],
                ManagementData = new FlowSyncManagementData
                {
                    Id = 7,
                    NetworkObjects = [source, destination],
                    ServiceObjects = [service, serviceGroup],
                    Rules = [CreateRule(4, source, destination, service)]
                }
            };
            FlowSync flowSync = new(apiConn, new GlobalConfig());

            bool result = await flowSync.Run();

            Assert.That(result, Is.True);
            Assert.Multiple(() =>
            {
                Assert.That(apiConn.InsertedServiceGroups, Is.Empty);
                Assert.That(apiConn.InsertedAccesses, Has.Count.EqualTo(1));
                Assert.That(apiConn.CompletedImportControlId, Is.EqualTo(9));
            });
        }

        [Test]
        public async Task Run_SyncsNetworkObjectAndRuleWhenIpEndIsMissing()
        {
            NetworkObject source = CreateNetworkObject(1, "src", "10.0.0.1", "10.0.0.1");
            source.IpEnd = "";
            source.Type = new NetworkObjectType { Name = "gateway" };
            NetworkObject destination = CreateNetworkObject(2, "dst", "10.0.1.1", "10.0.1.1");
            NetworkService service = CreateService(3, "https", 6, 443, 443);
            FlowSyncTestApiConn apiConn = new()
            {
                PendingImports = [new ImportControl { ControlId = 9, MgmId = 7 }],
                ManagementData = new FlowSyncManagementData
                {
                    Id = 7,
                    NetworkObjects = [source, destination],
                    ServiceObjects = [service],
                    Rules = [CreateRule(4, source, destination, service)]
                }
            };
            FlowSync flowSync = new(apiConn, new GlobalConfig());

            bool result = await flowSync.Run();

            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedNetworkObjects, Has.Count.EqualTo(2));
            FlowNwObjectInsert insertedSource = apiConn.InsertedNetworkObjects.Single(insert => insert.IpStart == "10.0.0.1");
            Assert.Multiple(() =>
            {
                Assert.That(insertedSource.IpEnd, Is.EqualTo("10.0.0.1"));
                Assert.That(insertedSource.NwObjHash, Is.EqualTo(FlowHashGenerator.GenerateNwObjectHash("10.0.0.1", "10.0.0.1")));
                Assert.That(apiConn.InsertedAccesses, Has.Count.EqualTo(1));
                Assert.That(apiConn.RuleMappingUpdates, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task Run_AutoMapsAnyIpProtocolServiceToCanonicalFlowObject()
        {
            NetworkService anyService = new()
            {
                Id = 3,
                Name = "ANY",
                ProtoId = GlobalConst.kAnyIpProtocolId,
                Type = new NetworkServiceType { Name = "simple" }
            };
            FlowSyncTestApiConn apiConn = new();
            apiConn.PendingImports.Add(new ImportControl { ControlId = 9, MgmId = 7 });
            apiConn.ManagementData = new FlowSyncManagementData { Id = 7 };
            apiConn.ManagementData.ServiceObjects.Add(anyService);
            FlowSync flowSync = new(apiConn, new GlobalConfig());

            bool result = await flowSync.Run();

            string expectedHash = FlowHashGenerator.GenerateSvcObjectHash(GlobalConst.kAnyIpProtocolId, null, null);
            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedServiceObjects, Has.Count.EqualTo(1));
            Assert.That(apiConn.InsertedServiceObjects[0].IpProtoId, Is.EqualTo(GlobalConst.kAnyIpProtocolId));
            Assert.That(apiConn.InsertedServiceObjects[0].PortStart, Is.Null);
            Assert.That(apiConn.InsertedServiceObjects[0].PortEnd, Is.Null);
            Assert.That(apiConn.InsertedServiceObjects[0].SvcObjHash, Is.EqualTo(expectedHash));
            Assert.That(apiConn.ServiceObjectMappingUpdates, Has.Count.EqualTo(1));
            Assert.That(apiConn.FlowServiceObjects.Single().Hash, Is.EqualTo(expectedHash));
        }

        [Test]
        public async Task Run_SkipsRuleWithUnmappedProtocolOnlyServiceAndCompletesImport()
        {
            NetworkObject source = CreateNetworkObject(1, "src", "10.0.0.1", "10.0.0.1");
            NetworkObject destination = CreateNetworkObject(2, "dst", "10.0.1.1", "10.0.1.1");
            NetworkService icmp = new()
            {
                Id = 3,
                Name = "icmp-echo",
                ProtoId = 1,
                Type = new NetworkServiceType { Name = "simple" }
            };
            FlowSyncTestApiConn apiConn = new()
            {
                PendingImports = [new ImportControl { ControlId = 9, MgmId = 7 }],
                ManagementData = new FlowSyncManagementData
                {
                    Id = 7,
                    Name = "Branch-HAM",
                    NetworkObjects = [source, destination],
                    ServiceObjects = [icmp],
                    Rules = [CreateRule(4, source, destination, icmp)]
                }
            };
            FlowSync flowSync = new(apiConn, new GlobalConfig());

            bool result = await flowSync.Run();

            Assert.That(result, Is.True);
            Assert.Multiple(() =>
            {
                Assert.That(apiConn.InsertedServiceObjects, Is.Empty);
                Assert.That(apiConn.InsertedAccesses, Is.Empty);
                Assert.That(apiConn.RuleMappingUpdates, Is.Empty);
                Assert.That(apiConn.CompletedImportControlId, Is.EqualTo(9));
                Assert.That(apiConn.Alerts, Has.Count.EqualTo(1));
                Assert.That(apiConn.Alerts[0].Source, Is.EqualTo(GlobalConst.kFlowSync));
                Assert.That(apiConn.Alerts[0].AlertCode, Is.EqualTo(AlertCode.FlowSyncSkippedRules));
                Assert.That(apiConn.Alerts[0].ManagementId, Is.EqualTo(7));
                Assert.That(apiConn.Alerts[0].Description, Does.StartWith("1 rule of management \"Branch-HAM\" cannot be added"));
                Assert.That(apiConn.Alerts[0].Description, Does.Contain("service \"icmp-echo\" (1 rule)"));
                Assert.That(apiConn.StoredSkipCauses[7].Single().ServiceId, Is.EqualTo(3));
                Assert.That(apiConn.StoredSkipCauses[7].Single().Rules.Data.Single().RuleId, Is.EqualTo(4));
            });
        }

        [Test]
        public async Task Run_WritesAlertOnlyWhenSkippedObjectsChangeAndAcknowledgesItWhenResolved()
        {
            NetworkObject source = CreateNetworkObject(1, "src", "10.0.0.1", "10.0.0.1");
            NetworkObject destination = CreateNetworkObject(2, "dst", "10.0.1.1", "10.0.1.1");
            NetworkService icmp = new() { Id = 3, Name = "icmp-echo", ProtoId = 1, Type = new NetworkServiceType { Name = "simple" } };
            FlowSyncTestApiConn apiConn = new()
            {
                ManagementData = new FlowSyncManagementData
                {
                    Id = 7,
                    Name = "Branch-HAM",
                    NetworkObjects = [source, destination],
                    ServiceObjects = [icmp],
                    Rules = [CreateRule(4, source, destination, icmp)]
                }
            };
            FlowSync flowSync = new(apiConn, new GlobalConfig());

            apiConn.PendingImports = [new ImportControl { ControlId = 9, MgmId = 7 }];
            await flowSync.Run();
            apiConn.PendingImports = [new ImportControl { ControlId = 10, MgmId = 7 }];
            await flowSync.Run();
            apiConn.ManagementData.Rules = [];
            apiConn.PendingImports = [new ImportControl { ControlId = 11, MgmId = 7 }];
            await flowSync.Run();
            apiConn.PendingImports = [new ImportControl { ControlId = 12, MgmId = 7 }];
            await flowSync.Run();

            Assert.That(apiConn.Alerts, Has.Count.EqualTo(1));
            Assert.That(apiConn.Alerts[0].Description, Does.StartWith("1 rule of management \"Branch-HAM\" cannot be added to the flow data,"));
            Assert.That(apiConn.Alerts[0].AckTimestamp, Is.Not.Null);
            // the unmapped service stays listed, without blocked rules
            FlowSyncSkipCauseInsert storedCause = apiConn.StoredSkipCauses[7].Single();
            Assert.That(storedCause.ServiceId, Is.EqualTo(3));
            Assert.That(storedCause.BlockedRuleCount, Is.Zero);
            Assert.That(storedCause.Rules.Data, Is.Empty);
        }

        [Test]
        public async Task Run_StoresMappableObjectsThatNoRuleUsesWithoutAlert()
        {
            NetworkObject withoutIp = new() { Id = 5, Name = "dyn-object", Uid = "dyn-1", Type = new NetworkObjectType { Name = "dynamic_net_obj" } };
            NetworkObject host = CreateNetworkObject(1, "host", "10.0.0.1", "10.0.0.1");
            NetworkObject emptyGroup = new() { Id = 6, Name = "empty-group", Uid = "grp-1", Type = new NetworkObjectType { Name = ObjectType.Group }, ObjectGroupFlats = [] };
            NetworkService icmp = new() { Id = 3, Name = "icmp-echo", ProtoId = 1, Type = new NetworkServiceType { Name = "simple" } };
            NetworkService http = new() { Id = 4, Name = "http", ProtoId = 6, DestinationPort = 80, DestinationPortEnd = 80, Type = new NetworkServiceType { Name = "simple" } };
            TimeObject recurring = new() { Id = 8, Name = "weekdays", Uid = "time-1" };
            FlowSyncTestApiConn apiConn = new()
            {
                PendingImports = [new ImportControl { ControlId = 9, MgmId = 7 }],
                ManagementData = new FlowSyncManagementData
                {
                    Id = 7,
                    Name = "Branch-HAM",
                    NetworkObjects = [withoutIp, host, emptyGroup],
                    ServiceObjects = [icmp, http],
                    TimeObjects = [recurring]
                }
            };
            FlowSync flowSync = new(apiConn, new GlobalConfig());

            await flowSync.Run();

            List<FlowSyncSkipCauseInsert> stored = apiConn.StoredSkipCauses[7];
            Assert.Multiple(() =>
            {
                // the empty group cannot be mapped and blocks no rule, so it is not listed
                Assert.That(stored.Select(cause => cause.NetworkObjectId).OfType<long>(), Is.EquivalentTo(new List<long> { 5 }));
                Assert.That(stored.Select(cause => cause.ServiceId).OfType<long>(), Is.EquivalentTo(new List<long> { 3 }));
                Assert.That(stored.Select(cause => cause.TimeObjectId).OfType<long>(), Is.EquivalentTo(new List<long> { 8 }));
                Assert.That(stored.All(cause => cause.BlockedRuleCount == 0), Is.True);
                Assert.That(apiConn.Alerts, Is.Empty);
            });
        }

        [Test]
        public async Task Run_WritesAlertAgainWhenAResolvedSituationReturns()
        {
            NetworkObject source = CreateNetworkObject(1, "src", "10.0.0.1", "10.0.0.1");
            NetworkObject destination = CreateNetworkObject(2, "dst", "10.0.1.1", "10.0.1.1");
            NetworkService icmp = new() { Id = 3, Name = "icmp-echo", ProtoId = 1, Type = new NetworkServiceType { Name = "simple" } };
            Rule rule = CreateRule(4, source, destination, icmp);
            FlowSyncTestApiConn apiConn = new()
            {
                ManagementData = new FlowSyncManagementData
                {
                    Id = 7,
                    Name = "Branch-HAM",
                    NetworkObjects = [source, destination],
                    ServiceObjects = [icmp],
                    Rules = [rule]
                }
            };
            FlowSync flowSync = new(apiConn, new GlobalConfig());

            apiConn.PendingImports = [new ImportControl { ControlId = 9, MgmId = 7 }];
            await flowSync.Run();
            apiConn.ManagementData.Rules = [];
            apiConn.PendingImports = [new ImportControl { ControlId = 10, MgmId = 7 }];
            await flowSync.Run();
            apiConn.ManagementData.Rules = [rule];
            apiConn.PendingImports = [new ImportControl { ControlId = 11, MgmId = 7 }];
            await flowSync.Run();

            Assert.That(apiConn.Alerts, Has.Count.EqualTo(2));
            Assert.That(apiConn.Alerts[1].Description, Is.EqualTo(apiConn.Alerts[0].Description));
            Assert.That(apiConn.Alerts[1].AckTimestamp, Is.Null);
        }

        [Test]
        public async Task Run_SynchronizesDueRequestedManagementWithoutPendingImportAndCompletesTheRequest()
        {
            FlowSyncTestApiConn apiConn = new()
            {
                ManagementData = new FlowSyncManagementData { Id = 7, Name = "Branch-HAM" },
                Requests = [new FlowSyncRequest { ManagementId = 7, FirstRequestedAt = DateTime.UtcNow, LastRequestedAt = DateTime.UtcNow, RunNow = true }]
            };
            FlowSync flowSync = new(apiConn, new GlobalConfig());

            bool result = await flowSync.Run(FlowSyncRunMode.RequestsOnly);

            Assert.That(result, Is.True);
            Assert.That(apiConn.ManagementDataRequests, Is.EqualTo(new List<int> { 7 }));
            Assert.That(apiConn.CompletedImportControlUpdates, Is.Empty);
            Assert.That(apiConn.CompletedRequests.Single().MgmIds, Is.EqualTo(new List<int> { 7 }));
        }

        [Test]
        public async Task Run_RecordsStartAndEndOfEachManagementSync()
        {
            FlowSyncTestApiConn apiConn = new()
            {
                ManagementDataById = { [7] = new FlowSyncManagementData { Id = 7, Name = "Branch-HAM" } },
                Requests =
                [
                    new FlowSyncRequest { ManagementId = 7, FirstRequestedAt = DateTime.UtcNow, LastRequestedAt = DateTime.UtcNow, RunNow = true },
                    new FlowSyncRequest { ManagementId = 8, FirstRequestedAt = DateTime.UtcNow, LastRequestedAt = DateTime.UtcNow, RunNow = true }
                ]
            };
            apiConn.ManagementIdsWithoutData.Add(8);
            FlowSync flowSync = new(apiConn, new GlobalConfig());

            await flowSync.Run(FlowSyncRunMode.RequestsOnly);

            Assert.That(apiConn.StatusUpdates, Is.EqualTo(new List<(int, bool?)> { (7, null), (7, true), (8, null), (8, false) }));
        }

        [Test]
        public async Task Run_InRequestsOnlyModeDoesNothingWithoutDueRequests()
        {
            FlowSyncTestApiConn apiConn = new()
            {
                PendingImports = [new ImportControl { ControlId = 9, MgmId = 7 }],
                Requests = [new FlowSyncRequest { ManagementId = 7, FirstRequestedAt = DateTime.UtcNow, LastRequestedAt = DateTime.UtcNow }]
            };
            FlowSync flowSync = new(apiConn, new GlobalConfig());

            bool result = await flowSync.Run(FlowSyncRunMode.RequestsOnly);

            Assert.That(result, Is.False);
            Assert.That(apiConn.ManagementDataRequests, Is.Empty);
            Assert.That(apiConn.CompletedImportControlUpdates, Is.Empty);
        }

        [Test]
        public async Task Run_InRequestsOnlyModeCompletesOnlyPendingImportsOfRequestedManagements()
        {
            FlowSyncTestApiConn apiConn = new()
            {
                PendingImports = [new ImportControl { ControlId = 9, MgmId = 7 }, new ImportControl { ControlId = 10, MgmId = 8 }],
                Requests = [new FlowSyncRequest { ManagementId = 8, FirstRequestedAt = DateTime.UtcNow, LastRequestedAt = DateTime.UtcNow, RunNow = true }]
            };
            FlowSync flowSync = new(apiConn, new GlobalConfig());

            await flowSync.Run(FlowSyncRunMode.RequestsOnly);

            Assert.That(apiConn.ManagementDataRequests, Is.EqualTo(new List<int> { 8 }));
            Assert.That(apiConn.CompletedImportControlUpdates, Is.EqualTo(new[] { (10L, 8) }));
        }

        [Test]
        public async Task Run_CreatesBlockingFlowAccessForDenyRule()
        {
            NetworkObject source = CreateNetworkObject(1, "src", "10.0.0.1", "10.0.0.1");
            NetworkObject destination = CreateNetworkObject(2, "dst", "10.0.1.1", "10.0.1.1");
            NetworkService service = CreateService(3, "https", 6, 443, 443);
            Rule rule = new()
            {
                Id = 4,
                OwnerId = 5,
                Action = "deny",
                Froms = [new NetworkLocation(new NetworkUser(), source)],
                Tos = [new NetworkLocation(new NetworkUser(), destination)],
                Services = [new ServiceWrapper { Content = service }]
            };
            FlowSyncTestApiConn apiConn = new()
            {
                PendingImports = [new ImportControl { ControlId = 9, MgmId = 7 }],
                ManagementData = new FlowSyncManagementData
                {
                    Id = 7,
                    NetworkObjects = [source, destination],
                    ServiceObjects = [service],
                    Rules = [rule]
                }
            };
            FlowSync flowSync = new(apiConn, new GlobalConfig());

            bool result = await flowSync.Run();

            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedAccesses, Has.Count.EqualTo(1));
            Assert.That(apiConn.InsertedAccesses[0].AllowsTraffic, Is.False);
        }

        [Test]
        public async Task Run_InsertsTimeObjectAndCreatesTimedAccess()
        {
            NetworkObject source = CreateNetworkObject(1, "src", "10.0.0.1", "10.0.0.1");
            NetworkObject destination = CreateNetworkObject(2, "dst", "10.0.1.1", "10.0.1.1");
            NetworkService service = CreateService(3, "https", 6, 443, 443);
            DateTime endTime = new(2026, 7, 31, 23, 59, 0, DateTimeKind.Utc);
            TimeObject timeObj = new() { Id = 4, Name = "july", EndTime = endTime };
            Rule rule = new()
            {
                Id = 5,
                OwnerId = 6,
                Froms = [new NetworkLocation(new NetworkUser(), source)],
                Tos = [new NetworkLocation(new NetworkUser(), destination)],
                Services = [new ServiceWrapper { Content = service }],
                RuleTimes = [new RuleTime { Id = 7, TimeObjId = timeObj.Id, TimeObj = timeObj }]
            };
            FlowSyncTestApiConn apiConn = new()
            {
                PendingImports = [new ImportControl { ControlId = 9, MgmId = 7 }],
                ManagementData = new FlowSyncManagementData
                {
                    Id = 7,
                    NetworkObjects = [source, destination],
                    ServiceObjects = [service],
                    TimeObjects = [timeObj],
                    Rules = [rule]
                }
            };
            FlowSync flowSync = new(apiConn, new GlobalConfig());

            bool result = await flowSync.Run();

            string timeHash = FlowHashGenerator.GenerateTimeObjectHash(null, endTime);
            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedTimeObjects, Has.Count.EqualTo(1));
            Assert.That(apiConn.InsertedTimeObjects[0].TimeObjHash, Is.EqualTo(timeHash));
            Assert.That(apiConn.TimeObjectMappingUpdates, Has.Count.EqualTo(1));
            Assert.That(apiConn.InsertedAccesses, Has.Count.EqualTo(1));
            Assert.That(apiConn.InsertedAccesses[0].AccessTimeObjects!.Data.OfType<TimeRef>().Single().TimeObjId, Is.EqualTo(apiConn.FlowTimeObjects.Single().Id));
            Assert.That(apiConn.RuleMappingUpdates, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task Run_InsertsGroupsCreatesGroupedAccessAndCompletesLatestImport()
        {
            NetworkObject source = CreateNetworkObject(1, "src", "10.0.0.1", "10.0.0.1");
            NetworkObject destination = CreateNetworkObject(2, "dst", "10.0.1.1", "10.0.1.1");
            NetworkObject sourceGroup = CreateNetworkGroup(10, "source-group", source);
            NetworkService service = CreateService(3, "https", 6, 443, 443);
            NetworkService serviceGroup = CreateServiceGroup(20, "service-group", service);
            Rule rule = CreateRule(30, sourceGroup, destination, serviceGroup);
            FlowSyncTestApiConn apiConn = new()
            {
                PendingImports =
                [
                    new ImportControl { ControlId = 8, MgmId = 7 },
                    new ImportControl { ControlId = 9, MgmId = 7 }
                ],
                ManagementData = new FlowSyncManagementData
                {
                    Id = 7,
                    NetworkObjects = [source, destination, sourceGroup],
                    ServiceObjects = [service, serviceGroup],
                    Rules = [rule]
                }
            };
            FlowSync flowSync = new(apiConn, new GlobalConfig { FlowNamingSourceManagementRanking = "[7]" });

            bool result = await flowSync.Run();

            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedNetworkObjects, Has.Count.EqualTo(2));
            Assert.That(apiConn.InsertedServiceObjects, Has.Count.EqualTo(1));
            Assert.That(apiConn.InsertedNetworkGroups, Has.Count.EqualTo(1));
            Assert.That(apiConn.InsertedNetworkGroups[0].Name, Is.Null);
            Assert.That(apiConn.InsertedServiceGroups, Has.Count.EqualTo(1));
            Assert.That(apiConn.InsertedServiceGroups[0].Name, Is.Null);
            Assert.That(apiConn.InsertedAccesses, Has.Count.EqualTo(1));
            Assert.That(apiConn.InsertedAccesses[0].AccessSourceGroups!.Data.OfType<NwGroupRef>().Single().NwGroupId, Is.EqualTo(apiConn.FlowNetworkGroups.Single().Id));
            Assert.That(apiConn.InsertedAccesses[0].AccessServiceGroups!.Data.OfType<SvcGroupRef>().Single().SvcGroupId, Is.EqualTo(apiConn.FlowServiceGroups.Single().Id));
            Assert.That(apiConn.NetworkObjectMappingUpdates, Has.Count.EqualTo(3));
            Assert.That(apiConn.ServiceObjectMappingUpdates, Has.Count.EqualTo(2));
            Assert.That(apiConn.RuleMappingUpdates, Has.Count.EqualTo(1));
            Assert.That(apiConn.CompletedImportControlId, Is.EqualTo(9));
        }

        [Test]
        public async Task Run_MapsNetworkGroupAgainWhenItsMembersChanged()
        {
            // the importer replaced the member (new IP) but kept the group and its mapping to the old flow group
            NetworkObject oldMember = CreateNetworkObject(1, "src", "10.0.0.1", "10.0.0.1");
            NetworkObject newMember = CreateNetworkObject(11, "src", "10.0.0.5", "10.0.0.5");
            NetworkObject destination = CreateNetworkObject(2, "dst", "10.0.1.1", "10.0.1.1");
            NetworkObject group = CreateNetworkGroup(10, "source-group", newMember);
            FlowNwObject oldFlowMember = CreateFlowNwObject(91, oldMember);
            FlowNwGroup oldFlowGroup = CreateFlowNwGroup(301, group, oldFlowMember);
            group.FlowNetworkGroupId = oldFlowGroup.Id;
            NetworkService service = CreateService(3, "https", 6, 443, 443);
            FlowSyncTestApiConn apiConn = new()
            {
                PendingImports = [new ImportControl { ControlId = 8, MgmId = 7 }],
                ManagementData = new FlowSyncManagementData
                {
                    Id = 7,
                    NetworkObjects = [newMember, destination, group],
                    ServiceObjects = [service],
                    Rules = [CreateRule(30, group, destination, service)]
                }
            };
            apiConn.FlowNetworkObjects.Add(oldFlowMember);
            apiConn.FlowNetworkGroups.Add(oldFlowGroup);
            FlowSync flowSync = new(apiConn, new GlobalConfig { FlowNamingSourceManagementRanking = "[7]" });

            bool result = await flowSync.Run();

            long newFlowGroupId = apiConn.FlowNetworkGroups.Single(flowGroup => flowGroup.Id != oldFlowGroup.Id).Id;
            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedNetworkGroups, Has.Count.EqualTo(1));
            Assert.That(GetMappingUpdates(apiConn.NetworkObjectMappingUpdates, "obj_id", "flow_nwgrp_id"), Does.Contain((10L, (long?)newFlowGroupId)));
            Assert.That(apiConn.InsertedAccesses.Single().AccessSourceGroups!.Data.OfType<NwGroupRef>().Single().NwGroupId, Is.EqualTo(newFlowGroupId));
            Assert.That(apiConn.StoredSkipCauses[7], Is.Empty);
        }

        [Test]
        public async Task Run_LeavesMappedNetworkGroupWhoseMembersAreUnchanged()
        {
            NetworkObject member = CreateNetworkObject(1, "src", "10.0.0.1", "10.0.0.1");
            NetworkObject destination = CreateNetworkObject(2, "dst", "10.0.1.1", "10.0.1.1");
            NetworkObject group = CreateNetworkGroup(10, "source-group", member);
            FlowNwObject flowMember = CreateFlowNwObject(91, member);
            FlowNwGroup flowGroup = CreateFlowNwGroup(301, group, flowMember);
            group.FlowNetworkGroupId = flowGroup.Id;
            NetworkService service = CreateService(3, "https", 6, 443, 443);
            FlowSyncTestApiConn apiConn = new()
            {
                PendingImports = [new ImportControl { ControlId = 8, MgmId = 7 }],
                ManagementData = new FlowSyncManagementData
                {
                    Id = 7,
                    NetworkObjects = [destination, group],
                    ServiceObjects = [service],
                    Rules = [CreateRule(30, group, destination, service)]
                }
            };
            apiConn.FlowNetworkObjects.Add(flowMember);
            apiConn.FlowNetworkGroups.Add(flowGroup);
            FlowSync flowSync = new(apiConn, new GlobalConfig { FlowNamingSourceManagementRanking = "[7]" });

            bool result = await flowSync.Run();

            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedNetworkGroups, Is.Empty);
            Assert.That(GetMappingUpdates(apiConn.NetworkObjectMappingUpdates, "obj_id", "flow_nwgrp_id").Select(update => update.Id), Does.Not.Contain(10L));
            Assert.That(apiConn.InsertedAccesses.Single().AccessSourceGroups!.Data.OfType<NwGroupRef>().Single().NwGroupId, Is.EqualTo(301));
            Assert.That(apiConn.StoredSkipCauses[7], Is.Empty);
        }

        [Test]
        public async Task Run_MapsServiceGroupAgainWhenItsMembersChanged()
        {
            NetworkObject source = CreateNetworkObject(1, "src", "10.0.0.1", "10.0.0.1");
            NetworkObject destination = CreateNetworkObject(2, "dst", "10.0.1.1", "10.0.1.1");
            NetworkService oldMember = CreateService(3, "https", 6, 443, 443);
            NetworkService newMember = CreateService(4, "https", 6, 8443, 8443);
            NetworkService group = CreateServiceGroup(20, "service-group", newMember);
            FlowSvcObject oldFlowMember = CreateFlowSvcObject(191, oldMember);
            FlowSvcGroup oldFlowGroup = CreateFlowSvcGroup(401, group, oldFlowMember);
            group.FlowServiceGroupId = oldFlowGroup.Id;
            FlowSyncTestApiConn apiConn = new()
            {
                PendingImports = [new ImportControl { ControlId = 8, MgmId = 7 }],
                ManagementData = new FlowSyncManagementData
                {
                    Id = 7,
                    NetworkObjects = [source, destination],
                    ServiceObjects = [newMember, group],
                    Rules = [CreateRule(30, source, destination, group)]
                }
            };
            apiConn.FlowServiceObjects.Add(oldFlowMember);
            apiConn.FlowServiceGroups.Add(oldFlowGroup);
            FlowSync flowSync = new(apiConn, new GlobalConfig { FlowNamingSourceManagementRanking = "[7]" });

            bool result = await flowSync.Run();

            long newFlowGroupId = apiConn.FlowServiceGroups.Single(flowGroup => flowGroup.Id != oldFlowGroup.Id).Id;
            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedServiceGroups, Has.Count.EqualTo(1));
            Assert.That(GetMappingUpdates(apiConn.ServiceObjectMappingUpdates, "svc_id", "flow_svcgrp_id"), Does.Contain((20L, (long?)newFlowGroupId)));
            Assert.That(apiConn.InsertedAccesses.Single().AccessServiceGroups!.Data.OfType<SvcGroupRef>().Single().SvcGroupId, Is.EqualTo(newFlowGroupId));
        }

        [Test]
        public async Task Run_LeavesMappedServiceGroupWhoseMembersAreUnchanged()
        {
            NetworkObject source = CreateNetworkObject(1, "src", "10.0.0.1", "10.0.0.1");
            NetworkObject destination = CreateNetworkObject(2, "dst", "10.0.1.1", "10.0.1.1");
            NetworkService member = CreateService(3, "https", 6, 443, 443);
            NetworkService group = CreateServiceGroup(20, "service-group", member);
            FlowSvcObject flowMember = CreateFlowSvcObject(191, member);
            FlowSvcGroup flowGroup = CreateFlowSvcGroup(401, group, flowMember);
            group.FlowServiceGroupId = flowGroup.Id;
            FlowSyncTestApiConn apiConn = new()
            {
                PendingImports = [new ImportControl { ControlId = 8, MgmId = 7 }],
                ManagementData = new FlowSyncManagementData
                {
                    Id = 7,
                    NetworkObjects = [source, destination],
                    ServiceObjects = [group],
                    Rules = [CreateRule(30, source, destination, group)]
                }
            };
            apiConn.FlowServiceObjects.Add(flowMember);
            apiConn.FlowServiceGroups.Add(flowGroup);
            FlowSync flowSync = new(apiConn, new GlobalConfig { FlowNamingSourceManagementRanking = "[7]" });

            bool result = await flowSync.Run();

            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedServiceGroups, Is.Empty);
            Assert.That(GetMappingUpdates(apiConn.ServiceObjectMappingUpdates, "svc_id", "flow_svcgrp_id").Select(update => update.Id), Does.Not.Contain(20L));
            Assert.That(apiConn.InsertedAccesses.Single().AccessServiceGroups!.Data.OfType<SvcGroupRef>().Single().SvcGroupId, Is.EqualTo(401));
            Assert.That(apiConn.StoredSkipCauses[7], Is.Empty);
        }

        [Test]
        [NonParallelizable] // the log is captured by redirecting the process global console output
        public async Task Run_LogsRemappedGroupsThatBecomeDuplicates()
        {
            // two groups with the same members share one flow group; a member change moves both to a new flow group
            NetworkObject oldMember = CreateNetworkObject(1, "src", "10.0.0.1", "10.0.0.1");
            NetworkObject newMember = CreateNetworkObject(11, "src", "10.0.0.5", "10.0.0.5");
            NetworkObject destination = CreateNetworkObject(2, "dst", "10.0.1.1", "10.0.1.1");
            NetworkObject leadingGroup = CreateNetworkGroup(10, "group-a", newMember);
            NetworkObject otherGroup = CreateNetworkGroup(12, "group-b", newMember);
            FlowNwObject oldFlowMember = CreateFlowNwObject(91, oldMember);
            FlowNwGroup oldFlowGroup = CreateFlowNwGroup(301, leadingGroup, oldFlowMember);
            leadingGroup.FlowNetworkGroupId = oldFlowGroup.Id;
            otherGroup.FlowNetworkGroupId = oldFlowGroup.Id;
            NetworkService service = CreateService(3, "https", 6, 443, 443);
            FlowSyncTestApiConn apiConn = new()
            {
                PendingImports = [new ImportControl { ControlId = 8, MgmId = 7 }],
                ManagementData = new FlowSyncManagementData
                {
                    Id = 7,
                    NetworkObjects = [newMember, destination, leadingGroup, otherGroup],
                    ServiceObjects = [service],
                    Rules = [CreateRule(30, leadingGroup, destination, service)]
                }
            };
            apiConn.FlowNetworkObjects.Add(oldFlowMember);
            apiConn.FlowNetworkGroups.Add(oldFlowGroup);
            FlowSync flowSync = new(apiConn, new GlobalConfig { FlowNamingSourceManagementRanking = "[7]" });

            TextWriter originalOut = Console.Out;
            using StringWriter capturedOut = new();
            Console.SetOut(capturedOut);
            bool result;
            try
            {
                result = await flowSync.Run();
            }
            finally
            {
                Console.SetOut(originalOut);
            }

            long newFlowGroupId = apiConn.FlowNetworkGroups.Single(flowGroup => flowGroup.Id != oldFlowGroup.Id).Id;
            List<object> groupUpdates = [.. apiConn.NetworkObjectMappingUpdates.Where(update =>
                GetVariable<object>(update, "_set").GetType().GetProperty("flow_nwgrp_id") != null)];
            string log = capturedOut.ToString();
            Assert.That(result, Is.True);
            Assert.That(GetMappingUpdates(groupUpdates, "obj_id", "flow_nwgrp_id"),
                Is.EquivalentTo(new[] { (10L, (long?)newFlowGroupId), (12L, (long?)newFlowGroupId) }));
            Assert.That(groupUpdates.Select(update => GetVariable<bool>(GetVariable<object>(update, "_set"), "flow_active")), Is.All.False);
            Assert.That(log, Does.Contain($"network group group-a (10) of management 7 changed its members and was mapped from flow group 301 to flow group {newFlowGroupId}"));
            Assert.That(log, Does.Contain($"network group group-b (12) of management 7 changed its members and was mapped from flow group 301 to flow group {newFlowGroupId}"));
        }

        [Test]
        public void FlowSyncFlowData_IndexesExistingFlowObjectsAndReverseMappings()
        {
            string nwHash = FlowHashGenerator.GenerateNwObjectHash("10.0.0.1", "10.0.0.1");
            string svcHash = FlowHashGenerator.GenerateSvcObjectHash(6, 443, 443);
            DateTime timeEnd = new(2026, 7, 9, 23, 59, 0, DateTimeKind.Utc);
            string timeHash = FlowHashGenerator.GenerateTimeObjectHash(null, timeEnd);
            FlowNwObject nwObject = new()
            {
                Id = 10,
                Hash = nwHash,
                Objects = [CreateNetworkObject(1, "src", "10.0.0.1", "10.0.0.1")]
            };
            FlowSvcObject svcObject = new()
            {
                Id = 20,
                Hash = svcHash,
                Services = [CreateService(2, "https", 6, 443, 443)]
            };
            FlowTimeObject timeObject = new()
            {
                Id = 30,
                EndTime = timeEnd,
                Hash = timeHash,
                TimeObjects = [new TimeObject { Id = 3 }]
            };
            RuleAction blockedAction = new() { Id = 99, Name = "block", Allowed = false };

            FlowSyncFlowData flowData = CreateFlowData(nwObjects: [nwObject], svcObjects: [svcObject], timeObjects: [timeObject], ruleActions: [blockedAction]);

            Assert.That(flowData.NwObjects[nwHash].Id, Is.EqualTo(10));
            Assert.That(flowData.NwObjectsById[10].Hash, Is.EqualTo(nwHash));
            Assert.That(flowData.NwObjectHashes[1], Is.EqualTo(nwHash));
            Assert.That(flowData.SvcObjects[svcHash].Id, Is.EqualTo(20));
            Assert.That(flowData.SvcObjectsById[20].Hash, Is.EqualTo(svcHash));
            Assert.That(flowData.SvcObjectHashes[2], Is.EqualTo(svcHash));
            Assert.That(flowData.TimeObjects[timeHash].Id, Is.EqualTo(30));
            Assert.That(flowData.TimeObjectsById[30].Hash, Is.EqualTo(timeHash));
            Assert.That(flowData.TimeObjectHashes[3], Is.EqualTo(timeHash));
            Assert.That(flowData.RuleActionsById[99].Allowed, Is.False);
        }

        [Test]
        public void FlowSyncFlowData_AddTimeObject_UpdatesHashAndIdIndexes()
        {
            DateTime timeEnd = new(2026, 7, 9, 23, 59, 0, DateTimeKind.Utc);
            string timeHash = FlowHashGenerator.GenerateTimeObjectHash(null, timeEnd);
            FlowSyncFlowData flowData = CreateFlowData();
            FlowTimeObject timeObject = new()
            {
                Id = 30,
                EndTime = timeEnd,
                Hash = timeHash
            };

            flowData.Add(timeObject);

            Assert.That(flowData.TimeObjects[timeHash], Is.SameAs(timeObject));
            Assert.That(flowData.TimeObjectsById[30], Is.SameAs(timeObject));
        }

        [Test]
        public void FlowAccess_TryCalculateHash_IncludesTimeObjectAndAllowsTraffic()
        {
            string sourceHash = FlowHashGenerator.GenerateNwObjectHash("10.0.0.1", "10.0.0.1");
            string destinationHash = FlowHashGenerator.GenerateNwObjectHash("10.0.1.1", "10.0.1.1");
            string serviceHash = FlowHashGenerator.GenerateSvcObjectHash(6, 443, 443);
            DateTime timeEnd = new(2026, 7, 9, 23, 59, 0, DateTimeKind.Utc);
            string timeHash = FlowHashGenerator.GenerateTimeObjectHash(null, timeEnd);
            FlowAccess access = new()
            {
                AllowsTraffic = false,
                Sources = [new FlowAccessSource { NwObject = new FlowNwObject { Hash = sourceHash } }],
                Destinations = [new FlowAccessDestination { NwObject = new FlowNwObject { Hash = destinationHash } }],
                Services = [new FlowAccessService { SvcObject = new FlowSvcObject { Hash = serviceHash } }],
                TimeObjects = [new FlowAccessTimeObject { TimeObject = new FlowTimeObject { Hash = timeHash } }]
            };

            string? hash = access.TryCalculateHash();

            Assert.That(hash, Is.EqualTo(FlowHashGenerator.GenerateAccessHash([sourceHash], [destinationHash], [serviceHash], [timeHash], false)));
            Assert.That(hash, Is.Not.EqualTo(FlowHashGenerator.GenerateAccessHash([sourceHash], [destinationHash], [serviceHash], [], true)));
        }

        [Test]
        public void FlowAccess_TryCalculateHash_ReturnsNullForIncompleteAccess()
        {
            FlowAccess access = new()
            {
                Sources = [new FlowAccessSource { NwObject = new FlowNwObject { Hash = "source" } }]
            };

            string? hash = access.TryCalculateHash();

            Assert.That(hash, Is.Null);
        }

        [Test]
        public void TryBuildFlowNwObj_UsesStoredHashForNonTechnicalExistingObject()
        {
            string storedHash = "manual-hash";
            FlowNwObject existingFlowObject = new()
            {
                Id = 10,
                Hash = storedHash,
                Objects = [new NetworkObject { Id = 1 }]
            };
            FlowSyncFlowData flowData = CreateFlowData(nwObjects: [existingFlowObject]);
            Dictionary<string, FlowNwObjectInsert> pendingInserts = [];
            Dictionary<string, List<FlowMappingUpdate>> mappings = [];
            NetworkObject nonTechnical = new()
            {
                Id = 1,
                Name = "fqdn-object",
                IP = "",
                Type = new NetworkObjectType { Name = "host" }
            };

            bool result = InvokePrivateStatic<bool>("TryBuildFlowNwObj", nonTechnical, flowData, pendingInserts, mappings, false);

            Assert.That(result, Is.True);
            Assert.That(pendingInserts, Is.Empty);
            Assert.That(mappings[storedHash].Single().FlowId, Is.EqualTo(10));
            Assert.That(mappings[storedHash].Single().FlowActive, Is.False);
        }

        [Test]
        public void TryBuildFlowSvcObj_MarksDuplicatePendingMappingsInactive()
        {
            FlowSyncFlowData flowData = CreateFlowData();
            Dictionary<string, FlowSvcObjectInsert> pendingInserts = [];
            Dictionary<string, List<FlowMappingUpdate>> mappings = [];
            NetworkService first = CreateService(1, "https-a", 6, 443, 443);
            NetworkService second = CreateService(2, "https-b", 6, 443, 443);

            bool firstResult = InvokePrivateStatic<bool>("TryBuildFlowSvcObj", first, flowData, pendingInserts, mappings, true);
            bool secondResult = InvokePrivateStatic<bool>("TryBuildFlowSvcObj", second, flowData, pendingInserts, mappings, true);

            string hash = FlowHashGenerator.GenerateSvcObjectHash(6, 443, 443);
            Assert.That(firstResult, Is.True);
            Assert.That(secondResult, Is.True);
            Assert.That(pendingInserts, Has.Count.EqualTo(1));
            Assert.That(pendingInserts[hash].Name, Is.Null);
            Assert.That(mappings[hash].Select(mapping => mapping.Id), Is.EqualTo(new long[] { 1, 2 }));
            Assert.That(mappings[hash].Last().FlowActive, Is.False);
        }

        [Test]
        public void TryBuildFlowTimeObj_CreatesInsertAndMapping()
        {
            DateTime startTime = new(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc);
            DateTime endTime = new(2026, 7, 31, 23, 59, 0, DateTimeKind.Utc);
            TimeObject timeObj = new() { Id = 7, Name = "maintenance-window", StartTime = startTime, EndTime = endTime };
            FlowSyncFlowData flowData = CreateFlowData();
            Dictionary<string, FlowTimeObjectInsert> pendingInserts = [];
            Dictionary<string, List<FlowMappingUpdate>> mappings = [];

            bool result = InvokePrivateStatic<bool>("TryBuildFlowTimeObj", timeObj, flowData, pendingInserts, mappings, true);

            string hash = FlowHashGenerator.GenerateTimeObjectHash(startTime, endTime);
            Assert.That(result, Is.True);
            Assert.That(pendingInserts, Has.Count.EqualTo(1));
            Assert.That(pendingInserts[hash].Name, Is.Null);
            Assert.That(pendingInserts[hash].StartTime, Is.EqualTo(startTime));
            Assert.That(pendingInserts[hash].EndTime, Is.EqualTo(endTime));
            Assert.That(pendingInserts[hash].State, Is.EqualTo(FlowState.Implemented));
            Assert.That(pendingInserts[hash].ShowInRequestModule, Is.True);
            Assert.That(mappings[hash].Single().Id, Is.EqualTo(7));
            Assert.That(mappings[hash].Single().FlowId, Is.Null);
            Assert.That(mappings[hash].Single().FlowActive, Is.True);
        }

        [Test]
        public void TryBuildFlowTimeObj_WritesTimeBoundsAsUtc()
        {
            DateTime expectedStartTime = new(2026, 1, 15, 14, 0, 0, DateTimeKind.Utc);
            DateTime expectedEndTime = new(2026, 1, 15, 15, 0, 0, DateTimeKind.Utc);
            DateTime localStartTime = new DateTimeOffset(2026, 1, 15, 15, 0, 0, TimeSpan.FromHours(kCentralEuropeanOffsetHours)).LocalDateTime;
            DateTime localEndTime = new DateTimeOffset(2026, 1, 15, 16, 0, 0, TimeSpan.FromHours(kCentralEuropeanOffsetHours)).LocalDateTime;
            TimeObject timeObj = new() { Id = 7, Name = "maintenance-window", StartTime = localStartTime, EndTime = localEndTime };
            FlowSyncFlowData flowData = CreateFlowData();
            Dictionary<string, FlowTimeObjectInsert> pendingInserts = [];
            Dictionary<string, List<FlowMappingUpdate>> mappings = [];

            bool result = InvokePrivateStatic<bool>("TryBuildFlowTimeObj", timeObj, flowData, pendingInserts, mappings, true);

            FlowTimeObjectInsert insertedTimeObject = pendingInserts.Values.Single();
            Assert.That(result, Is.True);
            Assert.That(insertedTimeObject.StartTime, Is.EqualTo(expectedStartTime));
            Assert.That(insertedTimeObject.EndTime, Is.EqualTo(expectedEndTime));
            Assert.That(insertedTimeObject.StartTime!.Value.Kind, Is.EqualTo(DateTimeKind.Utc));
            Assert.That(insertedTimeObject.EndTime!.Value.Kind, Is.EqualTo(DateTimeKind.Utc));
        }

        [Test]
        public void TryBuildFlowTimeObj_UsesStoredHashForExistingNonTechnicalTimeObject()
        {
            TimeObject timeObj = new() { Id = 7, Name = "vendor-calendar" };
            FlowTimeObject existingFlowObject = new()
            {
                Id = 30,
                Hash = "stored-time-hash",
                TimeObjects = [timeObj]
            };
            FlowSyncFlowData flowData = CreateFlowData(timeObjects: [existingFlowObject]);
            Dictionary<string, FlowTimeObjectInsert> pendingInserts = [];
            Dictionary<string, List<FlowMappingUpdate>> mappings = [];

            bool result = InvokePrivateStatic<bool>("TryBuildFlowTimeObj", timeObj, flowData, pendingInserts, mappings, false);

            Assert.That(result, Is.True);
            Assert.That(pendingInserts, Is.Empty);
            Assert.That(mappings["stored-time-hash"].Single().FlowId, Is.EqualTo(30));
            Assert.That(mappings["stored-time-hash"].Single().FlowActive, Is.False);
        }

        [Test]
        public void TryBuildFlowTimeObj_ReturnsFalseForUnmappedTimeObjectWithoutBounds()
        {
            TimeObject timeObj = new() { Id = 7, Name = "vendor-calendar" };
            FlowSyncFlowData flowData = CreateFlowData();
            Dictionary<string, FlowTimeObjectInsert> pendingInserts = [];
            Dictionary<string, List<FlowMappingUpdate>> mappings = [];

            bool result = InvokePrivateStatic<bool>("TryBuildFlowTimeObj", timeObj, flowData, pendingInserts, mappings, true);

            Assert.That(result, Is.False);
            Assert.That(pendingInserts, Is.Empty);
            Assert.That(mappings, Is.Empty);
        }

        [Test]
        public void TryBuildFlowTimeObj_MarksDuplicatePendingMappingsInactive()
        {
            DateTime endTime = new(2026, 7, 31, 23, 59, 0, DateTimeKind.Utc);
            TimeObject first = new() { Id = 7, Name = "first", EndTime = endTime };
            TimeObject second = new() { Id = 8, Name = "second", EndTime = endTime };
            FlowSyncFlowData flowData = CreateFlowData();
            Dictionary<string, FlowTimeObjectInsert> pendingInserts = [];
            Dictionary<string, List<FlowMappingUpdate>> mappings = [];

            bool firstResult = InvokePrivateStatic<bool>("TryBuildFlowTimeObj", first, flowData, pendingInserts, mappings, true);
            bool secondResult = InvokePrivateStatic<bool>("TryBuildFlowTimeObj", second, flowData, pendingInserts, mappings, true);

            string hash = FlowHashGenerator.GenerateTimeObjectHash(null, endTime);
            Assert.That(firstResult, Is.True);
            Assert.That(secondResult, Is.True);
            Assert.That(pendingInserts, Has.Count.EqualTo(1));
            Assert.That(pendingInserts[hash].Name, Is.Null);
            Assert.That(mappings[hash].Select(mapping => mapping.Id), Is.EqualTo(new long[] { 7, 8 }));
            Assert.That(mappings[hash].Last().FlowActive, Is.False);
        }

        [Test]
        public void TryBuildNwGroup_CreatesInsertForTechnicalMembers()
        {
            NetworkObject first = CreateNetworkObject(1, "src-a", "10.0.0.1", "10.0.0.1");
            NetworkObject second = CreateNetworkObject(2, "src-b", "10.0.0.2", "10.0.0.2");
            FlowNwObject firstFlowObject = CreateFlowNwObject(101, first);
            FlowNwObject secondFlowObject = CreateFlowNwObject(102, second);
            NetworkObject group = CreateNetworkGroup(10, "source-group", first, second);
            FlowSyncFlowData flowData = CreateFlowData(nwObjects: [firstFlowObject, secondFlowObject]);
            Dictionary<string, FlowNwGroupInsert> pendingInserts = [];
            Dictionary<string, List<FlowMappingUpdate>> mappings = [];

            bool result = InvokePrivateStatic<bool>("TryBuildNwGroup", group, flowData, pendingInserts, mappings, true);

            string hash = FlowHashGenerator.GenerateGroupHash([firstFlowObject.Hash, secondFlowObject.Hash]);
            Assert.That(result, Is.True);
            Assert.That(pendingInserts, Has.Count.EqualTo(1));
            Assert.That(pendingInserts[hash].Name, Is.Null);
            Assert.That(pendingInserts[hash].NwGroupMembers!.Data.Select(member => member.NwObjId), Is.EquivalentTo(new long[] { 101, 102 }));
            Assert.That(mappings[hash].Single().Id, Is.EqualTo(10));
            Assert.That(mappings[hash].Single().FlowActive, Is.True);
        }

        [Test]
        public void TryBuildNwGroup_ReturnsFalseForNonTechnicalMemberWithoutStoredHash()
        {
            NetworkObject nonTechnical = new()
            {
                Id = 1,
                Name = "fqdn-source",
                IP = "",
                Type = new NetworkObjectType { Name = "host" }
            };
            NetworkObject group = CreateNetworkGroup(10, "source-group", nonTechnical);
            FlowSyncFlowData flowData = CreateFlowData();
            Dictionary<string, FlowNwGroupInsert> pendingInserts = [];
            Dictionary<string, List<FlowMappingUpdate>> mappings = [];

            bool result = InvokePrivateStatic<bool>("TryBuildNwGroup", group, flowData, pendingInserts, mappings, true);

            Assert.That(result, Is.False);
            Assert.That(pendingInserts, Is.Empty);
            Assert.That(mappings, Is.Empty);
        }

        [Test]
        public void TryBuildSvcGroup_CreatesInsertForTechnicalMembers()
        {
            NetworkService first = CreateService(1, "https", 6, 443, 443);
            NetworkService second = CreateService(2, "http-alt", 6, 8080, 8080);
            FlowSvcObject firstFlowObject = CreateFlowSvcObject(201, first);
            FlowSvcObject secondFlowObject = CreateFlowSvcObject(202, second);
            NetworkService group = CreateServiceGroup(10, "web-services", first, second);
            FlowSyncFlowData flowData = CreateFlowData(svcObjects: [firstFlowObject, secondFlowObject]);
            Dictionary<string, FlowSvcGroupInsert> pendingInserts = [];
            Dictionary<string, List<FlowMappingUpdate>> mappings = [];

            bool result = InvokePrivateStatic<bool>("TryBuildSvcGroup", group, flowData, pendingInserts, mappings, true);

            string hash = FlowHashGenerator.GenerateGroupHash([firstFlowObject.Hash, secondFlowObject.Hash]);
            Assert.That(result, Is.True);
            Assert.That(pendingInserts, Has.Count.EqualTo(1));
            Assert.That(pendingInserts[hash].Name, Is.Null);
            Assert.That(pendingInserts[hash].SvcGroupMembers!.Data.Select(member => member.SvcObjId), Is.EquivalentTo(new long[] { 201, 202 }));
            Assert.That(mappings[hash].Single().Id, Is.EqualTo(10));
            Assert.That(mappings[hash].Single().FlowActive, Is.True);
        }

        [Test]
        public void TryBuildSvcGroup_ReturnsFalseForEmptyGroup()
        {
            NetworkService group = CreateServiceGroup(10, "empty-services");
            FlowSyncFlowData flowData = CreateFlowData();
            Dictionary<string, FlowSvcGroupInsert> pendingInserts = [];
            Dictionary<string, List<FlowMappingUpdate>> mappings = [];

            bool result = InvokePrivateStatic<bool>("TryBuildSvcGroup", group, flowData, pendingInserts, mappings, true);

            Assert.That(result, Is.False);
            Assert.That(pendingInserts, Is.Empty);
            Assert.That(mappings, Is.Empty);
        }

        [Test]
        public void TryBuildRuleAccess_IncludesTimeObjectsInAccessInsert()
        {
            NetworkObject source = CreateNetworkObject(1, "src", "10.0.0.1", "10.0.0.1");
            NetworkObject destination = CreateNetworkObject(2, "dst", "10.0.1.1", "10.0.1.1");
            NetworkService service = CreateService(3, "https", 6, 443, 443);
            DateTime endTime = new(2026, 7, 31, 23, 59, 0, DateTimeKind.Utc);
            TimeObject timeObj = new() { Id = 4, Name = "july", EndTime = endTime };
            FlowNwObject sourceFlowObject = CreateFlowNwObject(101, source);
            FlowNwObject destinationFlowObject = CreateFlowNwObject(102, destination);
            FlowSvcObject serviceFlowObject = CreateFlowSvcObject(201, service);
            FlowTimeObject timeFlowObject = CreateFlowTimeObject(301, timeObj);
            FlowSyncFlowData flowData = CreateFlowData(
                nwObjects: [sourceFlowObject, destinationFlowObject],
                svcObjects: [serviceFlowObject],
                timeObjects: [timeFlowObject]);
            Rule rule = new()
            {
                Id = 99,
                OwnerId = 5,
                Froms = [new NetworkLocation(new NetworkUser(), source)],
                Tos = [new NetworkLocation(new NetworkUser(), destination)],
                Services = [new ServiceWrapper { Content = service }],
                RuleTimes = [new RuleTime { Id = 8, TimeObjId = timeObj.Id, TimeObj = timeObj }]
            };
            Dictionary<string, FlowAccessInsert> pendingInserts = [];
            Dictionary<string, List<FlowRuleMappingUpdate>> mappings = [];

            bool result = InvokePrivateStatic<bool>("TryBuildRuleAccess", rule, flowData, pendingInserts, mappings);

            string accessHash = FlowHashGenerator.GenerateAccessHash([sourceFlowObject.Hash], [destinationFlowObject.Hash], [serviceFlowObject.Hash], [timeFlowObject.Hash], true);
            Assert.That(result, Is.True);
            Assert.That(pendingInserts, Has.Count.EqualTo(1));
            Assert.That(pendingInserts[accessHash].OwnerId, Is.EqualTo(5));
            Assert.That(pendingInserts[accessHash].AllowsTraffic, Is.True);
            Assert.That(pendingInserts[accessHash].AccessSources!.Data.OfType<NwRef>().Single().NwObjId, Is.EqualTo(101));
            Assert.That(pendingInserts[accessHash].AccessDestinations!.Data.OfType<NwRef>().Single().NwObjId, Is.EqualTo(102));
            Assert.That(pendingInserts[accessHash].AccessServices!.Data.OfType<SvcRef>().Single().SvcObjId, Is.EqualTo(201));
            Assert.That(pendingInserts[accessHash].AccessTimeObjects!.Data.OfType<TimeRef>().Single().TimeObjId, Is.EqualTo(301));
            Assert.That(mappings[accessHash].Single().Id, Is.EqualTo(99));
        }

        [Test]
        public void TryBuildRuleAccess_ReusesExistingAccessWithoutInsert()
        {
            NetworkObject source = CreateNetworkObject(1, "src", "10.0.0.1", "10.0.0.1");
            NetworkObject destination = CreateNetworkObject(2, "dst", "10.0.1.1", "10.0.1.1");
            NetworkService service = CreateService(3, "https", 6, 443, 443);
            FlowNwObject sourceFlowObject = CreateFlowNwObject(101, source);
            FlowNwObject destinationFlowObject = CreateFlowNwObject(102, destination);
            FlowSvcObject serviceFlowObject = CreateFlowSvcObject(201, service);
            string accessHash = FlowHashGenerator.GenerateAccessHash([sourceFlowObject.Hash], [destinationFlowObject.Hash], [serviceFlowObject.Hash], [], true);
            FlowAccess existingAccess = new() { Id = 401, Hash = accessHash };
            FlowSyncFlowData flowData = CreateFlowData(
                nwObjects: [sourceFlowObject, destinationFlowObject],
                svcObjects: [serviceFlowObject],
                accesses: [existingAccess]);
            Rule rule = CreateRule(99, source, destination, service);
            Dictionary<string, FlowAccessInsert> pendingInserts = [];
            Dictionary<string, List<FlowRuleMappingUpdate>> mappings = [];

            bool result = InvokePrivateStatic<bool>("TryBuildRuleAccess", rule, flowData, pendingInserts, mappings);

            Assert.That(result, Is.True);
            Assert.That(pendingInserts, Is.Empty);
            Assert.That(mappings[accessHash].Single().FlowId, Is.EqualTo(401));
        }

        [Test]
        public void TryBuildRuleAccess_ExpandsNetworkAndServiceGroups()
        {
            NetworkObject source = CreateNetworkObject(1, "src", "10.0.0.1", "10.0.0.1");
            NetworkObject destination = CreateNetworkObject(2, "dst", "10.0.1.1", "10.0.1.1");
            NetworkService service = CreateService(3, "https", 6, 443, 443);
            NetworkObject sourceGroup = CreateNetworkGroup(10, "source-group", source);
            NetworkService serviceGroup = CreateServiceGroup(20, "service-group", service);
            FlowNwObject sourceFlowObject = CreateFlowNwObject(101, source);
            FlowNwObject destinationFlowObject = CreateFlowNwObject(102, destination);
            FlowSvcObject serviceFlowObject = CreateFlowSvcObject(201, service);
            FlowNwGroup sourceFlowGroup = CreateFlowNwGroup(301, sourceGroup, sourceFlowObject);
            FlowSvcGroup serviceFlowGroup = CreateFlowSvcGroup(401, serviceGroup, serviceFlowObject);
            FlowSyncFlowData flowData = CreateFlowData(
                nwObjects: [sourceFlowObject, destinationFlowObject],
                nwGroups: [sourceFlowGroup],
                svcObjects: [serviceFlowObject],
                svcGroups: [serviceFlowGroup]);
            Rule rule = CreateRule(99, sourceGroup, destination, serviceGroup);
            Dictionary<string, FlowAccessInsert> pendingInserts = [];
            Dictionary<string, List<FlowRuleMappingUpdate>> mappings = [];

            bool result = InvokePrivateStatic<bool>("TryBuildRuleAccess", rule, flowData, pendingInserts, mappings);

            string accessHash = FlowHashGenerator.GenerateAccessHash([sourceFlowObject.Hash], [destinationFlowObject.Hash], [serviceFlowObject.Hash], [], true);
            Assert.That(result, Is.True);
            Assert.That(pendingInserts, Has.Count.EqualTo(1));
            Assert.That(pendingInserts[accessHash].AccessSources!.Data.OfType<NwRef>().Single().NwObjId, Is.EqualTo(101));
            Assert.That(pendingInserts[accessHash].AccessSourceGroups!.Data.OfType<NwGroupRef>().Single().NwGroupId, Is.EqualTo(301));
            Assert.That(pendingInserts[accessHash].AccessServices!.Data.OfType<SvcRef>().Single().SvcObjId, Is.EqualTo(201));
            Assert.That(pendingInserts[accessHash].AccessServiceGroups!.Data.OfType<SvcGroupRef>().Single().SvcGroupId, Is.EqualTo(401));
            Assert.That(mappings[accessHash].Single().Id, Is.EqualTo(99));
        }

        [Test]
        public async Task Run_NamesImportedObjectsAfterAllManagementsHaveSynced()
        {
            string sharedHash = FlowHashGenerator.GenerateNwObjectHash("10.0.0.1", "10.0.0.1");
            NetworkObject firstManagementObject = CreateNetworkObject(1, "first-name", "10.0.0.1", "10.0.0.1");
            NetworkObject secondManagementObject = CreateNetworkObject(2, "second-name", "10.0.0.1", "10.0.0.1");
            FlowSyncTestApiConn apiConn = new()
            {
                PendingImports =
                [
                    new ImportControl { ControlId = 10, MgmId = 1 },
                    new ImportControl { ControlId = 20, MgmId = 2 }
                ],
                ManagementDataById =
                {
                    [1] = new FlowSyncManagementData { Id = 1, NetworkObjects = [firstManagementObject] },
                    [2] = new FlowSyncManagementData { Id = 2, NetworkObjects = [secondManagementObject] }
                }
            };
            apiConn.NetworkNamingCandidates.Add(new FlowNamingCandidate
            {
                Id = 101,
                Name = null,
                Mappings =
                [
                    new FlowNamingMapping { ManagementId = 1, Name = "first-name", FlowActive = true },
                    new FlowNamingMapping { ManagementId = 2, Name = "inactive-second-name", FlowActive = false },
                    new FlowNamingMapping { ManagementId = 2, Name = "second-name", FlowActive = true }
                ]
            });
            apiConn.NetworkGroupNamingCandidates.Add(CreateNamingCandidate(151, "network-group"));
            apiConn.ServiceNamingCandidates.Add(CreateNamingCandidate(201, "service-object"));
            apiConn.ServiceGroupNamingCandidates.Add(CreateNamingCandidate(241, "service-group"));
            apiConn.TimeNamingCandidates.Add(CreateNamingCandidate(251, "time-object"));
            FlowSync flowSync = new(apiConn, new GlobalConfig { FlowNamingSourceManagementRanking = "[2,1]" });

            bool result = await flowSync.Run();

            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedNetworkObjects, Has.Count.EqualTo(1));
            Assert.That(apiConn.InsertedNetworkObjects[0].NwObjHash, Is.EqualTo(sharedHash));
            Assert.That(apiConn.InsertedNetworkObjects[0].Name, Is.Null);
            Assert.That(apiConn.UpdatedFlowObjectNames, Is.EqualTo(new List<(long Id, string Name)> { (101, "second-name") }));
            Assert.That(apiConn.UpdatedFlowNames, Is.EqualTo(new List<(string Mutation, string Name)>
            {
                (FlowMutations.updateFlowNwObjects, "second-name"),
                (FlowMutations.updateFlowNwGroups, "network-group"),
                (FlowMutations.updateFlowSvcObjects, "service-object"),
                (FlowMutations.updateFlowSvcGroups, "service-group"),
                (FlowMutations.updateFlowTimeObjects, "time-object")
            }));
        }

        [Test]
        public async Task Run_NamesByLowestManagementIdWhenNoRankingIsSaved()
        {
            FlowSyncTestApiConn apiConn = new()
            {
                PendingImports = [new ImportControl { ControlId = 10, MgmId = 2 }],
                ManagementDataById =
                {
                    [2] = new FlowSyncManagementData
                    {
                        Id = 2,
                        NetworkObjects = [CreateNetworkObject(1, "second-name", "10.0.0.1", "10.0.0.1")]
                    }
                }
            };
            apiConn.NetworkNamingCandidates.Add(new FlowNamingCandidate
            {
                Id = 101,
                Name = null,
                Mappings =
                [
                    new FlowNamingMapping { ManagementId = 2, Name = "second-name", FlowActive = true },
                    new FlowNamingMapping { ManagementId = 1, Name = "first-name", FlowActive = true }
                ]
            });
            FlowSync flowSync = new(apiConn, new GlobalConfig { FlowNamingSourceManagementRanking = "[]" });

            bool result = await flowSync.Run();

            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedNetworkObjects[0].Name, Is.Null);
            Assert.That(apiConn.UpdatedFlowObjectNames, Is.EqualTo(new List<(long Id, string Name)> { (101, "first-name") }));
        }

        [Test]
        public async Task Run_CompletesImportsWhenNamingFails()
        {
            FlowSyncTestApiConn apiConn = new()
            {
                PendingImports = [new ImportControl { ControlId = 10, MgmId = 1 }],
                ManagementDataById =
                {
                    [1] = new FlowSyncManagementData
                    {
                        Id = 1,
                        NetworkObjects = [CreateNetworkObject(1, "source-name", "10.0.0.1", "10.0.0.1")]
                    }
                },
                FailsNaming = true
            };
            FlowSync flowSync = new(apiConn, new GlobalConfig());

            bool result = await flowSync.Run();

            Assert.That(result, Is.True);
            Assert.That(apiConn.CompletedImportControlUpdates, Is.EqualTo(new List<(long ControlId, int MgmId)> { (10, 1) }));
        }

        [Test]
        public async Task Run_KeepsNamesMissingWhenHighestPrecedenceMappingsAreInactive()
        {
            FlowSyncTestApiConn apiConn = new()
            {
                PendingImports =
                [
                    new ImportControl { ControlId = 10, MgmId = 1 }
                ],
                ManagementDataById =
                {
                    [1] = new FlowSyncManagementData
                    {
                        Id = 1,
                        NetworkObjects = [CreateNetworkObject(1, "source-name", "10.0.0.1", "10.0.0.1")]
                    }
                }
            };
            apiConn.NetworkNamingCandidates.Add(new FlowNamingCandidate
            {
                Id = 101,
                Name = null,
                Mappings =
                [
                    new FlowNamingMapping { ManagementId = 2, Name = "inactive-first", FlowActive = false },
                    new FlowNamingMapping { ManagementId = 2, Name = "inactive-second", FlowActive = false },
                    new FlowNamingMapping { ManagementId = 1, Name = "lower-active", FlowActive = true }
                ]
            });
            FlowSync flowSync = new(apiConn, new GlobalConfig { FlowNamingSourceManagementRanking = "[2,1]" });

            bool result = await flowSync.Run();

            Assert.That(result, Is.True);
            Assert.That(apiConn.UpdatedFlowNames, Is.Empty);
        }

        [Test]
        public async Task Run_RecalculatesInconsistentFlowHashesAndContinuesSync()
        {
            NetworkObject source = CreateNetworkObject(1, "src", "10.0.0.1", "10.0.0.1");
            NetworkObject destination = CreateNetworkObject(2, "dst", "10.0.1.1", "10.0.1.1");
            NetworkService service = CreateService(3, "https", 6, 443, 443);
            FlowNwObject staleFlowObject = CreateFlowNwObject(100, source);
            staleFlowObject.Hash = kStaleHash;
            FlowSyncTestApiConn apiConn = new()
            {
                PendingImports = [new ImportControl { ControlId = 9, MgmId = 7 }],
                ManagementData = new FlowSyncManagementData
                {
                    Id = 7,
                    NetworkObjects = [source, destination],
                    ServiceObjects = [service],
                    Rules = [CreateRule(4, source, destination, service)]
                }
            };
            apiConn.FlowNetworkObjects.Add(staleFlowObject);
            FlowSync flowSync = new(apiConn, new GlobalConfig());

            bool result = await flowSync.Run();

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(apiConn.HashUpdates, Has.Count.EqualTo(1));
                Assert.That(staleFlowObject.Hash, Is.EqualTo(FlowHashGenerator.GenerateNwObjectHash(source.IP, source.IpEnd)));
                // the repaired object is reused instead of being inserted again
                Assert.That(apiConn.InsertedNetworkObjects.Select(insert => insert.IpStart), Does.Not.Contain(source.IP));
                Assert.That(apiConn.InsertedAccesses, Has.Count.EqualTo(1));
                Assert.That(apiConn.CompletedImportControlId, Is.EqualTo(9));
            });
        }

        [Test]
        public async Task Run_SkipsManagementWhenRecalculatedHashesAreNotUnique()
        {
            NetworkObject source = CreateNetworkObject(1, "src", "10.0.0.1", "10.0.0.1");
            FlowNwObject firstStaleObject = CreateFlowNwObject(100, source);
            firstStaleObject.Hash = kStaleHash;
            FlowNwObject secondStaleObject = CreateFlowNwObject(101, source);
            secondStaleObject.Hash = kOtherStaleHash;
            FlowSyncTestApiConn apiConn = new()
            {
                PendingImports = [new ImportControl { ControlId = 9, MgmId = 7 }],
                ManagementData = new FlowSyncManagementData
                {
                    Id = 7,
                    NetworkObjects = [source]
                }
            };
            apiConn.FlowNetworkObjects.Add(firstStaleObject);
            apiConn.FlowNetworkObjects.Add(secondStaleObject);
            FlowSync flowSync = new(apiConn, new GlobalConfig());

            bool result = await flowSync.Run();

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.False);
                Assert.That(apiConn.HashUpdates, Is.Empty);
                Assert.That(apiConn.InsertedNetworkObjects, Is.Empty);
                Assert.That(apiConn.CompletedImportControlId, Is.Null);
            });
        }

        private static T InvokePrivateStatic<T>(string methodName, params object[] parameters)
        {
            MethodInfo method = typeof(FlowSync).GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new MissingMethodException(typeof(FlowSync).FullName, methodName);
            object[] requiredParameters = parameters.Take(method.GetParameters().Length).ToArray();
            return (T)method.Invoke(null, requiredParameters)!;
        }

        private static FlowNamingCandidate CreateNamingCandidate(long id, string name)
        {
            return new FlowNamingCandidate
            {
                Id = id,
                Name = null,
                Mappings =
                [
                    new() { ManagementId = 1, Name = name, FlowActive = true }
                ]
            };
        }

        private static FlowSyncFlowData CreateFlowData(List<FlowNwObject>? nwObjects = null, List<FlowNwGroup>? nwGroups = null,
            List<FlowSvcObject>? svcObjects = null, List<FlowSvcGroup>? svcGroups = null, List<FlowTimeObject>? timeObjects = null,
            List<FlowAccess>? accesses = null, List<RuleAction>? ruleActions = null)
        {
            return new(new FlowSyncFlowDataInput
            {
                NwObjects = nwObjects ?? [],
                NwGroups = nwGroups ?? [],
                SvcObjects = svcObjects ?? [],
                SvcGroups = svcGroups ?? [],
                TimeObjects = timeObjects ?? [],
                Accesses = accesses ?? [],
                RuleActions = ruleActions
            });
        }

        private static NetworkObject CreateNetworkObject(long id, string name, string ip, string ipEnd)
        {
            return new()
            {
                Id = id,
                Name = name,
                IP = ip,
                IpEnd = ipEnd,
                Type = new NetworkObjectType { Name = "host" }
            };
        }

        private static NetworkObject CreateNetworkGroup(long id, string name, params NetworkObject[] members)
        {
            return new()
            {
                Id = id,
                Name = name,
                Type = new NetworkObjectType { Name = ObjectType.Group },
                ObjectGroupFlats = [.. members.Select(member => new GroupFlat<NetworkObject> { Id = member.Id, Object = member })]
            };
        }

        private static NetworkService CreateService(long id, string name, int protoId, int port, int portEnd)
        {
            return new()
            {
                Id = id,
                Name = name,
                ProtoId = protoId,
                DestinationPort = port,
                DestinationPortEnd = portEnd,
                Type = new NetworkServiceType { Name = "tcp" }
            };
        }

        private static NetworkService CreateServiceGroup(long id, string name, params NetworkService[] members)
        {
            return new()
            {
                Id = id,
                Name = name,
                Type = new NetworkServiceType { Name = ServiceType.Group },
                ServiceGroupFlats = [.. members.Select(member => new GroupFlat<NetworkService> { Id = member.Id, Object = member })]
            };
        }

        private static Rule CreateRule(long id, NetworkObject source, NetworkObject destination, NetworkService service)
        {
            return new()
            {
                Id = id,
                OwnerId = 5,
                Froms = [new NetworkLocation(new NetworkUser(), source)],
                Tos = [new NetworkLocation(new NetworkUser(), destination)],
                Services = [new ServiceWrapper { Content = service }]
            };
        }

        private static FlowNwObject CreateFlowNwObject(long id, NetworkObject nwObject)
        {
            string hash = FlowHashGenerator.GenerateNwObjectHash(nwObject.IP, nwObject.IpEnd);
            return new()
            {
                Id = id,
                Name = nwObject.Name,
                IpStart = nwObject.IP,
                IpEnd = nwObject.IpEnd,
                Hash = hash,
                Objects = [nwObject]
            };
        }

        private static FlowNwGroup CreateFlowNwGroup(long id, NetworkObject group, params FlowNwObject[] members)
        {
            string hash = FlowHashGenerator.GenerateGroupHash(members.Select(member => member.Hash));
            return new()
            {
                Id = id,
                Name = group.Name,
                Hash = hash,
                NwGroupMembers = [.. members.Select(member => new FlowNwGroupMember { NwGroupId = id, NwObjectId = member.Id })],
                Objects = [group]
            };
        }

        private static FlowSvcObject CreateFlowSvcObject(long id, NetworkService service)
        {
            int protoId = service.ProtoId ?? throw new ArgumentException("Service protocol is required.", nameof(service));
            int portStart = service.DestinationPort ?? throw new ArgumentException("Service destination port is required.", nameof(service));
            int portEnd = service.DestinationPortEnd ?? throw new ArgumentException("Service destination port end is required.", nameof(service));
            string hash = FlowHashGenerator.GenerateSvcObjectHash(protoId, portStart, portEnd);
            return new()
            {
                Id = id,
                Name = service.Name,
                ProtoId = protoId,
                PortStart = portStart,
                PortEnd = portEnd,
                Hash = hash,
                Services = [service]
            };
        }

        private static FlowSvcGroup CreateFlowSvcGroup(long id, NetworkService group, params FlowSvcObject[] members)
        {
            string hash = FlowHashGenerator.GenerateGroupHash(members.Select(member => member.Hash));
            return new()
            {
                Id = id,
                Name = group.Name,
                Hash = hash,
                SvcGroupMembers = [.. members.Select(member => new FlowSvcGroupMember { SvcGroupId = id, SvcObjectId = member.Id })],
                Services = [group]
            };
        }

        private static FlowTimeObject CreateFlowTimeObject(long id, TimeObject timeObj)
        {
            string hash = FlowHashGenerator.GenerateTimeObjectHash(timeObj.StartTime, timeObj.EndTime);
            return new()
            {
                Id = id,
                Name = timeObj.Name,
                StartTime = timeObj.StartTime,
                EndTime = timeObj.EndTime,
                Hash = hash,
                TimeObjects = [timeObj]
            };
        }

        private static TValue GetVariable<TValue>(object? variables, string propertyName)
        {
            PropertyInfo? property = variables?.GetType().GetProperty(propertyName);
            return property != null ? (TValue)property.GetValue(variables)! : default!;
        }

        /// <summary>
        /// Reads the id and the new flow id of mapping updates (<c>where: { idField: { _eq } }, _set: { flowField }</c>).
        /// </summary>
        private static List<(long Id, long? FlowId)> GetMappingUpdates(List<object> updates, string idField, string flowField)
        {
            return [.. updates.Select(update =>
            {
                object idFilter = GetVariable<object>(GetVariable<object>(update, "where"), idField);
                object set = GetVariable<object>(update, "_set");
                PropertyInfo? flowProperty = set.GetType().GetProperty(flowField);
                return (GetVariable<long>(idFilter, "_eq"), flowProperty != null ? (long?)flowProperty.GetValue(set) : null);
            })];
        }
    }
}
