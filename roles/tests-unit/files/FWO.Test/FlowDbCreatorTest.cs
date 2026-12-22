using System.Globalization;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using FWO.Middleware.Server.Services;
using NUnit.Framework;
using Bunit;
using FWO.Config.Api;
using FWO.Ui.Pages.Request;
using GraphQL;
using GraphQL.Client.Abstractions.Websocket;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;

namespace FWO.Test
{
    [TestFixture]
    internal class FlowDbCreatorTest
    {
        private static readonly DateTime kObjectTimeStart = new(2026, 11, 1, 8, 0, 0, DateTimeKind.Local);
        private static readonly DateTime kObjectTimeEnd = new(2026, 11, 30, 18, 0, 0, DateTimeKind.Local);
        private static readonly string[] kExpectedServiceObjectNames = ["HTTPS", "8443-8444/tcp"];
        private static readonly int[] kExpectedQueriedManagementIds = [2, 3];

        private sealed class FlowDbCreatorTestApiConn : SimulatedApiConnection
        {
            private long nextNetworkObjectId = 100;
            private long nextNetworkGroupId = 400;
            private long nextServiceObjectId = 200;
            private long nextTimeObjectId = 250;
            private const long InsertedAccessId = 300;

            public WfTicket? SavedTicket { get; set; }
            public List<FlowNwObject> ExistingNetworkObjects { get; } = [];
            public List<FlowNwGroup> ExistingNetworkGroups { get; } = [];
            public List<FlowSvcObject> ExistingServiceObjects { get; } = [];
            public List<FlowSvcGroup> ExistingServiceGroups { get; } = [];
            public List<FlowTimeObject> ExistingTimeObjects { get; } = [];
            public List<FlowAccess> ExistingAccesses { get; } = [];
            public Dictionary<int, List<FlowNwObject>> ExistingNetworkObjectsByManagement { get; } = [];
            public Dictionary<int, List<FlowNwGroup>> ExistingNetworkGroupsByManagement { get; } = [];
            public Dictionary<int, List<FlowSvcObject>> ExistingServiceObjectsByManagement { get; } = [];
            public Dictionary<int, List<FlowSvcGroup>> ExistingServiceGroupsByManagement { get; } = [];
            public Dictionary<int, List<FlowTimeObject>> ExistingTimeObjectsByManagement { get; } = [];
            public Dictionary<int, List<FlowAccess>> ExistingAccessesByManagement { get; } = [];
            public List<IpProtocol> IpProtocols { get; } = [new() { Id = 6, Name = "tcp" }, new() { Id = 17, Name = "udp" }];
            public List<RuleAction> AvailableRuleActions { get; } = [];
            public List<int> QueriedManagementIds { get; } = [];
            public List<long> UpdatedRequestTaskIds { get; } = [];
            public List<RequestElementFlowUpdate> UpdatedRequestElements { get; } = [];
            public Dictionary<long, long?> UpdatedRequestElementTimeObjectIds { get; } = [];
            public FlowAccessInsert? InsertedAccess { get; private set; }
            public List<FlowAccessInsert> InsertedAccesses { get; } = [];
            public int InsertedAccessCount { get; private set; }
            public List<FlowNwObject> InsertedNetworkObjects { get; } = [];
            public List<FlowNwGroup> InsertedNetworkGroups { get; } = [];
            public List<FlowSvcObject> InsertedServiceObjects { get; } = [];
            public List<FlowSvcGroup> InsertedServiceGroups { get; } = [];
            public List<FlowTimeObject> InsertedTimeObjects { get; } = [];
            public List<long> HiddenNetworkGroupIds { get; } = [];
            public List<long> HiddenServiceGroupIds { get; } = [];
            public List<(long Id, string State)> RestoredNetworkGroups { get; } = [];
            public List<(long Id, string State)> RestoredServiceGroups { get; } = [];

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == RequestQueries.getTicketById)
                {
                    long id = GetValue<long>(variables, "id");
                    return Task.FromResult(SavedTicket?.Id == id ? (T)(object)SavedTicket : default!);
                }
                if (query == FlowQueries.getFlowSyncNwObjects)
                {
                    int mgmId = GetValue<int>(variables, "mgmId");
                    QueriedManagementIds.Add(mgmId);
                    return Task.FromResult((T)(object)GetManagementData(ExistingNetworkObjectsByManagement, ExistingNetworkObjects, mgmId));
                }
                if (query == FlowQueries.getFlowSyncNwGroups)
                {
                    int mgmId = GetValue<int>(variables, "mgmId");
                    QueriedManagementIds.Add(mgmId);
                    return Task.FromResult((T)(object)GetManagementData(ExistingNetworkGroupsByManagement, ExistingNetworkGroups, mgmId));
                }
                if (query == FlowQueries.getFlowSyncSvcObjects)
                {
                    int mgmId = GetValue<int>(variables, "mgmId");
                    QueriedManagementIds.Add(mgmId);
                    return Task.FromResult((T)(object)GetManagementData(ExistingServiceObjectsByManagement, ExistingServiceObjects, mgmId));
                }
                if (query == FlowQueries.getFlowSyncSvcGroups)
                {
                    int mgmId = GetValue<int>(variables, "mgmId");
                    QueriedManagementIds.Add(mgmId);
                    return Task.FromResult((T)(object)GetManagementData(ExistingServiceGroupsByManagement, ExistingServiceGroups, mgmId));
                }
                if (query == FlowQueries.getFlowSyncTimeObjects)
                {
                    int mgmId = GetValue<int>(variables, "mgmId");
                    QueriedManagementIds.Add(mgmId);
                    return Task.FromResult((T)(object)GetManagementData(ExistingTimeObjectsByManagement, ExistingTimeObjects, mgmId));
                }
                if (query == FlowQueries.getFlowSyncAccesses)
                {
                    int mgmId = GetValue<int>(variables, "mgmId");
                    QueriedManagementIds.Add(mgmId);
                    return Task.FromResult((T)(object)GetManagementData(ExistingAccessesByManagement, ExistingAccesses, mgmId));
                }
                if (query == StmQueries.getIpProtocols)
                {
                    return Task.FromResult((T)(object)IpProtocols);
                }
                if (query == StmQueries.getRuleActions)
                {
                    return Task.FromResult((T)(object)AvailableRuleActions);
                }
                if (query == FlowQueries.insertFlowNwObjects)
                {
                    FlowNwObjectInsert insert = GetObjects<FlowNwObjectInsert>(variables).Single();
                    FlowNwObject inserted = new()
                    {
                        Id = ++nextNetworkObjectId,
                        Name = insert.Name,
                        IpStart = insert.IpStart,
                        IpEnd = insert.IpEnd,
                        Hash = insert.NwObjHash ?? "",
                        State = insert.State ?? "",
                        RemovedDate = insert.RemovedDate,
                        ShowInRequestModule = insert.ShowInRequestModule
                    };
                    InsertedNetworkObjects.Add(inserted);
                    return Task.FromResult((T)(object)new FlowNwObjectInsertResult { Returning = [inserted] });
                }
                if (query == FlowQueries.insertFlowNwGroups)
                {
                    FlowNwGroupInsert insert = GetObjects<FlowNwGroupInsert>(variables).Single();
                    long groupId = ++nextNetworkGroupId;
                    FlowNwGroup inserted = new()
                    {
                        Id = groupId,
                        Name = insert.Name ?? "",
                        Hash = insert.NwGrpHash ?? "",
                        State = insert.State ?? "",
                        RemovedDate = insert.RemovedDate,
                        ShowInRequestModule = insert.ShowInRequestModule,
                        NwGroupMembers = insert.NwGroupMembers?.Data.Select(member => new FlowNwGroupMember
                        {
                            NwGroupId = groupId,
                            NwObjectId = member.NwObjId
                        }).ToList() ?? []
                    };
                    InsertedNetworkGroups.Add(inserted);
                    // insertFlowNwGroups.graphql returns nwgrp_id and nwgrp_hash only
                    return Task.FromResult((T)(object)new FlowNwGroupInsertResult
                    {
                        Returning = [new FlowNwGroup { Id = groupId, Hash = inserted.Hash }]
                    });
                }
                if (query == FlowQueries.insertFlowSvcObjects)
                {
                    FlowSvcObjectInsert insert = GetObjects<FlowSvcObjectInsert>(variables).Single();
                    FlowSvcObject inserted = new()
                    {
                        Id = ++nextServiceObjectId,
                        Name = insert.Name ?? "",
                        PortStart = insert.PortStart,
                        PortEnd = insert.PortEnd,
                        ProtoId = insert.IpProtoId,
                        Hash = insert.SvcObjHash ?? "",
                        State = insert.State ?? "",
                        RemovedDate = insert.RemovedDate,
                        ShowInRequestModule = insert.ShowInRequestModule
                    };
                    InsertedServiceObjects.Add(inserted);
                    return Task.FromResult((T)(object)new FlowSvcObjectInsertResult { Returning = [inserted] });
                }
                if (query == FlowQueries.insertFlowSvcGroups)
                {
                    FlowSvcGroupInsert insert = GetObjects<FlowSvcGroupInsert>(variables).Single();
                    FlowSvcGroup inserted = new()
                    {
                        Id = ++nextServiceObjectId,
                        Name = insert.Name ?? "",
                        Hash = insert.SvcGrpHash ?? "",
                        State = insert.State ?? "",
                        RemovedDate = insert.RemovedDate,
                        ShowInRequestModule = insert.ShowInRequestModule,
                        SvcGroupMembers = insert.SvcGroupMembers?.Data.Select(member => new FlowSvcGroupMember
                        {
                            SvcGroupId = nextServiceObjectId,
                            SvcObjectId = member.SvcObjId
                        }).ToList() ?? []
                    };
                    InsertedServiceGroups.Add(inserted);
                    // insertFlowSvcGroups.graphql returns svcgrp_id and svcgrp_hash only
                    return Task.FromResult((T)(object)new FlowSvcGroupInsertResult
                    {
                        Returning = [new FlowSvcGroup { Id = inserted.Id, Hash = inserted.Hash }]
                    });
                }
                if (query == FlowQueries.insertFlowTimeObjects)
                {
                    FlowTimeObjectInsert insert = GetObjects<FlowTimeObjectInsert>(variables).Single();
                    FlowTimeObject inserted = new()
                    {
                        Id = ++nextTimeObjectId,
                        Name = insert.Name ?? "",
                        StartTime = insert.StartTime,
                        EndTime = insert.EndTime,
                        Hash = insert.TimeObjHash ?? "",
                        State = insert.State ?? "",
                        RemovedDate = insert.RemovedDate,
                        ShowInRequestModule = insert.ShowInRequestModule
                    };
                    InsertedTimeObjects.Add(inserted);
                    return Task.FromResult((T)(object)new FlowTimeObjectInsertResult { Returning = [inserted] });
                }
                if (query == FlowQueries.insertFlowAccesses)
                {
                    InsertedAccessCount++;
                    InsertedAccess = GetObjects<FlowAccessInsert>(variables).Single();
                    InsertedAccesses.Add(InsertedAccess);
                    FlowAccess inserted = new()
                    {
                        Id = InsertedAccessId,
                        Hash = InsertedAccess.AccessHash ?? "",
                        OwnerId = InsertedAccess.OwnerId,
                        State = InsertedAccess.State ?? "",
                        AllowsTraffic = InsertedAccess.AllowsTraffic
                    };
                    return Task.FromResult((T)(object)new FlowAccessInsertResult { Returning = [inserted] });
                }
                if (query == FlowMutations.updateFlowNwGroupVisibility)
                {
                    Assert.That(GetValue<bool>(variables, "showInRequestModule"), Is.False);
                    HiddenNetworkGroupIds.Add(GetValue<long>(variables, "nwgroupId"));
                    return Task.FromResult((T)(object)new FlowNwGroup { Id = GetValue<long>(variables, "nwgroupId") });
                }
                if (query == FlowMutations.updateFlowSvcGroupVisibility)
                {
                    Assert.That(GetValue<bool>(variables, "showInRequestModule"), Is.False);
                    HiddenServiceGroupIds.Add(GetValue<long>(variables, "svcgroupId"));
                    return Task.FromResult((T)(object)new FlowSvcGroup { Id = GetValue<long>(variables, "svcgroupId") });
                }
                if (query == FlowMutations.restoreFlowNwGroup)
                {
                    RestoredNetworkGroups.Add((GetValue<long>(variables, "nwgroupId"), GetValue<string>(variables, "state")));
                    return Task.FromResult((T)(object)new FlowNwGroup { Id = GetValue<long>(variables, "nwgroupId") });
                }
                if (query == FlowMutations.restoreFlowSvcGroup)
                {
                    RestoredServiceGroups.Add((GetValue<long>(variables, "svcgroupId"), GetValue<string>(variables, "state")));
                    return Task.FromResult((T)(object)new FlowSvcGroup { Id = GetValue<long>(variables, "svcgroupId") });
                }
                if (query == RequestQueries.updateRequestTaskFlowId)
                {
                    UpdatedRequestTaskIds.Add(GetValue<long>(variables, "id"));
                    return Task.FromResult((T)(object)new ReturnId { UpdatedIdLong = GetValue<long>(variables, "id") });
                }
                if (query == RequestQueries.updateRequestElementFlowIds)
                {
                    UpdatedRequestElements.Add(new RequestElementFlowUpdate
                    {
                        Id = GetValue<long>(variables, "id"),
                        FlowNetworkObjectId = GetValue<long?>(variables, "flowNwObjId"),
                        FlowNetworkGroupId = GetValue<long?>(variables, "flowNwGrpId"),
                        FlowServiceObjectId = GetValue<long?>(variables, "flowSvcObjId"),
                        FlowServiceGroupId = GetValue<long?>(variables, "flowSvcGrpId")
                    });
                    return Task.FromResult((T)(object)new ReturnId { UpdatedIdLong = GetValue<long>(variables, "id") });
                }

                if (query == RequestQueries.updateRequestElementFlowTimeObjId)
                {
                    UpdatedRequestElementTimeObjectIds[GetValue<long>(variables, "id")] = GetValue<long?>(variables, "flowTimeObjId");
                    return Task.FromResult((T)(object)new ReturnId { UpdatedIdLong = GetValue<long>(variables, "id") });
                }

                throw new AssertionException($"Unexpected query: {query}");
            }

            private static List<TObject> GetManagementData<TObject>(Dictionary<int, List<TObject>> dataByManagement, List<TObject> fallbackData, int managementId)
            {
                return dataByManagement.TryGetValue(managementId, out List<TObject>? managementData) ? managementData : fallbackData;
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

            private static TValue GetValue<TValue>(object? variables, string propertyName)
            {
                object? value = variables?.GetType().GetProperty(propertyName)?.GetValue(variables);
                return value == null ? default! : (TValue)value;
            }
        }

        [Test]
        public void BuildFlowCreationPayloads_CreatesPayloadForEachTicketTask()
        {
            WfTicket ticket = new()
            {
                Id = 7,
                Tasks =
                [
                    CreateAccessTask(1, "10.0.0.1", "10.0.1.1", 443),
                    CreateAccessTask(2, "10.0.0.2", "10.0.1.2", 8443),
                    new WfReqTask { Id = 3, TicketId = 7, TaskType = WfTaskType.new_interface.ToString() }
                ]
            };

            List<FlowCreationPayload> payloads = FlowDbCreator.BuildFlowCreationPayloads(ticket, WfObjectScopes.Ticket, null, null);

            Assert.That(payloads, Has.Count.EqualTo(2));
            Assert.That(payloads.Select(payload => payload.TicketId), Is.All.EqualTo(7));
            Assert.That(payloads.SelectMany(payload => payload.OriginRequestTaskIds), Is.EquivalentTo(new long[] { 1, 2 }));
            Assert.That(payloads[0].Sources, Has.Count.EqualTo(1));
            Assert.That(payloads[0].Destinations, Has.Count.EqualTo(1));
            Assert.That(payloads[0].Services, Has.Count.EqualTo(1));
            Assert.That(payloads[0].OwnerId, Is.EqualTo(5));
        }

        [Test]
        public async Task CreateFlowInFlowDb_IgnoresNonFlowTicketTasks()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask accessTask = CreateAccessTask(21, "10.0.0.1", "10.0.1.1", 443);
            WfTicket ticket = new()
            {
                Id = 7,
                Tasks =
                [
                    new WfReqTask { Id = 20, TicketId = 7, TaskType = WfTaskType.new_interface.ToString() },
                    accessTask
                ]
            };

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, ticket, WfObjectScopes.Ticket, null, ticket.Id);

            Assert.That(result, Is.True);
            Assert.That(apiConn.UpdatedRequestTaskIds, Is.EqualTo(new List<long> { 21 }));
        }

        [Test]
        public void BuildFlowCreationPayloads_UsesRequestTaskOverrides()
        {
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);

            List<FlowCreationPayload> payloads = FlowDbCreator.BuildFlowCreationPayloads(task, WfObjectScopes.RequestTask, new FwoOwner { Id = 99 }, 77);

            Assert.That(payloads, Has.Count.EqualTo(1));
            Assert.That(payloads[0].TicketId, Is.EqualTo(77));
            Assert.That(payloads[0].OwnerId, Is.EqualTo(99));
            Assert.That(payloads[0].OriginRequestTaskIds, Is.EqualTo(new List<long> { 11 }));
        }

        [Test]
        public void BuildFlowCreationPayloads_UsesTargetDatesAsFlowTime()
        {
            DateTime targetBegin = new(2026, 6, 8, 0, 0, 0, DateTimeKind.Utc);
            DateTime targetEnd = new(2026, 7, 9, 23, 59, 0, DateTimeKind.Utc);
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            task.TargetBeginDate = targetBegin;
            task.TargetEndDate = targetEnd;

            List<FlowCreationPayload> payloads = FlowDbCreator.BuildFlowCreationPayloads(task, WfObjectScopes.RequestTask, null, null);

            Assert.That(payloads, Has.Count.EqualTo(1));
            Assert.That(payloads[0].TimeStart, Is.EqualTo(targetBegin));
            Assert.That(payloads[0].TimeEnd, Is.EqualTo(targetEnd));
            Assert.That(payloads[0].TimeName, Is.EqualTo("2026-06-08 00:00:00 - 2026-07-09 23:59:00"));
        }

        [Test]
        public void BuildFlowCreationPayloads_UsesRequestTaskTimeObjectNameWhenAvailable()
        {
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            task.TargetBeginDate = new DateTime(2026, 6, 8, 0, 0, 0, DateTimeKind.Utc);
            task.TargetEndDate = new DateTime(2026, 7, 9, 23, 59, 0, DateTimeKind.Utc);
            task.Elements.Add(new WfReqElement
            {
                Field = ElemFieldType.time.ToString(),
                Name = "maintenance-window"
            });

            FlowCreationPayload payload = FlowDbCreator.BuildFlowCreationPayloads(task, WfObjectScopes.RequestTask, null, null).Single();

            Assert.That(payload.TimeName, Is.EqualTo("maintenance-window"));
        }

        [Test]
        public void BuildFlowCreationPayloads_UsesCurrentReferencedTicketTimeObjectData()
        {
            DateTime currentBegin = new(2026, 8, 1, 8, 0, 0, DateTimeKind.Utc);
            DateTime currentEnd = new(2026, 8, 1, 17, 0, 0, DateTimeKind.Utc);
            WfReqTask accessTask = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            accessTask.TargetBeginDate = currentBegin.AddDays(-1);
            accessTask.TargetEndDate = currentEnd.AddDays(-1);
            accessTask.Elements.Add(new WfReqElement
            {
                Field = ElemFieldType.time.ToString(),
                ObjectTaskId = 12,
                Name = "old-name",
                StartTime = accessTask.TargetBeginDate,
                EndTime = accessTask.TargetEndDate
            });
            WfReqTask objectTask = CreateObjectTask(12, WfTaskType.object_create,
                new WfReqElement
                {
                    Id = 120,
                    Field = ElemFieldType.time.ToString(),
                    Name = "current-name",
                    StartTime = currentBegin,
                    EndTime = currentEnd
                });
            WfTicket ticket = new() { Id = 7, Tasks = [accessTask, objectTask] };

            FlowCreationPayload payload = FlowDbCreator.BuildFlowCreationPayloads(
                ticket, WfObjectScopes.Ticket, null, ticket.Id).Single(item => item.TaskType == WfTaskType.access.ToString());

            Assert.Multiple(() =>
            {
                Assert.That(payload.TimeStart, Is.EqualTo(currentBegin));
                Assert.That(payload.TimeEnd, Is.EqualTo(currentEnd));
                Assert.That(payload.TimeName, Is.EqualTo("current-name"));
            });
        }

        [TestCase(FlowIntegrationTimePrecisionOptions.Date, "2026-06-08 - 2026-07-09")]
        [TestCase(FlowIntegrationTimePrecisionOptions.Hours, "2026-06-08 00 h - 2026-07-09 23 h")]
        [TestCase(FlowIntegrationTimePrecisionOptions.Minutes, "2026-06-08 00:00 - 2026-07-09 23:59")]
        [TestCase(FlowIntegrationTimePrecisionOptions.Seconds, "2026-06-08 00:00:00 - 2026-07-09 23:59:59")]
        public void BuildFlowCreationPayloads_KeepsTargetInstantsAndNamesThemOnTheConfiguredClock(string precision, string expectedName)
        {
            // Berlin 2026-06-08 00:00 and 2026-07-09 23:59:59: on the UTC clock the start is still June 7
            DateTime targetBegin = new(2026, 6, 7, 22, 0, 0, DateTimeKind.Utc);
            DateTime targetEnd = new(2026, 7, 9, 21, 59, 59, DateTimeKind.Utc);
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            task.TargetBeginDate = targetBegin;
            task.TargetEndDate = targetEnd;
            FlowTimeObjectSettings settings = new() { Precision = precision, NameZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin") };

            FlowCreationPayload payload = FlowDbCreator.BuildFlowCreationPayloads(task, WfObjectScopes.RequestTask, null, null, settings).Single();

            Assert.Multiple(() =>
            {
                Assert.That(payload.TimeStart, Is.EqualTo(targetBegin));
                Assert.That(payload.TimeStart!.Value.Kind, Is.EqualTo(DateTimeKind.Utc));
                Assert.That(payload.TimeEnd, Is.EqualTo(targetEnd));
                Assert.That(payload.TimeName, Is.EqualTo(expectedName));
            });
        }

        [Test]
        public void BuildFlowCreationPayloads_TreatsBoundsWithoutZoneAsUtcAndFallsBackToSecondsPrecision()
        {
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            task.TargetBeginDate = new DateTime(2026, 6, 8, 8, 15, 30, DateTimeKind.Unspecified);
            task.TargetEndDate = new DateTime(2026, 7, 9, 17, 45, 15, DateTimeKind.Unspecified);

            FlowCreationPayload payload = FlowDbCreator.BuildFlowCreationPayloads(task, WfObjectScopes.RequestTask, null, null,
                new FlowTimeObjectSettings { Precision = "fortnights" }).Single();

            Assert.Multiple(() =>
            {
                Assert.That(payload.TimeStart, Is.EqualTo(new DateTime(2026, 6, 8, 8, 15, 30, DateTimeKind.Utc)));
                Assert.That(payload.TimeStart!.Value.Kind, Is.EqualTo(DateTimeKind.Utc));
                Assert.That(payload.TimeEnd, Is.EqualTo(new DateTime(2026, 7, 9, 17, 45, 15, DateTimeKind.Utc)));
                Assert.That(payload.TimeName, Is.EqualTo("2026-06-08 08:15:30 - 2026-07-09 17:45:15"));
            });
        }

        [Test]
        public async Task CreateFlowInFlowDb_ReturnsFalseForUnsupportedScope()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, new WfTicket(), WfObjectScopes.ImplementationTask, null, null);

            Assert.That(result, Is.False);
            Assert.That(apiConn.InsertedAccess, Is.Null);
        }

        [Test]
        public async Task CreateFlowInFlowDb_PersistsAccessAndUpdatesRequestFlowIds()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedAccess, Is.Not.Null);
            FlowAccessInsert insertedAccess = apiConn.InsertedAccess!;
            Assert.That(insertedAccess.OwnerId, Is.EqualTo(5));
            Assert.That(insertedAccess.State, Is.EqualTo(FlowState.Requested));
            Assert.That(insertedAccess.AllowsTraffic, Is.True);
            Assert.That(apiConn.UpdatedRequestTaskIds, Is.EqualTo(new List<long> { 11 }));
            Assert.That(apiConn.UpdatedRequestElements.Select(update => update.Id), Is.EquivalentTo(new long[] { 111, 112, 113 }));
            Assert.That(apiConn.UpdatedRequestElements.Single(update => update.Id == 111).FlowNetworkObjectId, Is.EqualTo(101));
            Assert.That(apiConn.UpdatedRequestElements.Single(update => update.Id == 112).FlowNetworkObjectId, Is.EqualTo(102));
            Assert.That(apiConn.UpdatedRequestElements.Single(update => update.Id == 113).FlowServiceObjectId, Is.EqualTo(201));
            Assert.That(apiConn.InsertedServiceObjects.Single().Name, Is.EqualTo("443/tcp"));
        }

        [Test]
        public async Task CreateFlowInFlowDb_ReusesExistingNameOnlyNetworkObject()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            apiConn.ExistingNetworkObjects.Add(new FlowNwObject
            {
                Id = 55,
                Name = "app-server-1",
                Hash = "randomhashofapreviouslycreatedobject",
                State = FlowState.Requested,
                ShowInRequestModule = true
            });
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            WfReqElement source = task.Elements.Single(element => element.Field == ElemFieldType.source.ToString());
            source.IpString = null;
            source.IpEnd = null;
            source.Name = "app-server-1";

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedNetworkObjects.Select(nwObject => nwObject.Name), Does.Not.Contain("app-server-1"));
            Assert.That(apiConn.UpdatedRequestElements.Single(update => update.Id == source.Id).FlowNetworkObjectId, Is.EqualTo(55));
        }

        [TestCase(FlowState.Denied, null)]
        [TestCase(FlowState.Removed, null)]
        [TestCase(FlowState.Implemented, "2026-01-01")]
        public async Task CreateFlowInFlowDb_DoesNotReuseUnavailableNameOnlyNetworkObject(string state, string? removedDate)
        {
            FlowDbCreatorTestApiConn apiConn = new();
            apiConn.ExistingNetworkObjects.Add(new FlowNwObject
            {
                Id = 55,
                Name = "app-server-1",
                Hash = "randomhashofapreviouslycreatedobject",
                State = state,
                RemovedDate = removedDate == null ? null : DateTime.Parse(removedDate, CultureInfo.InvariantCulture),
                ShowInRequestModule = true
            });
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            WfReqElement source = task.Elements.Single(element => element.Field == ElemFieldType.source.ToString());
            source.IpString = null;
            source.IpEnd = null;
            source.Name = "app-server-1";

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedNetworkObjects.Count(nwObject => nwObject.Name == "app-server-1"), Is.EqualTo(1));
            Assert.That(apiConn.UpdatedRequestElements.Single(update => update.Id == source.Id).FlowNetworkObjectId, Is.Not.EqualTo(55));
        }

        [Test]
        public async Task CreateFlowInFlowDb_DoesNotReuseDeniedPortLessServiceObject()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            apiConn.ExistingServiceObjects.Add(new FlowSvcObject
            {
                Id = 66,
                Name = "icmp-echo",
                ProtoId = 1,
                Hash = "randomhashofapreviouslycreatedservice",
                State = FlowState.Denied,
                ShowInRequestModule = true
            });
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            WfReqElement service = task.Elements.Single(element => element.Field == ElemFieldType.service.ToString());
            service.ProtoId = 1;
            service.Port = null;
            service.PortEnd = null;
            service.Name = "icmp-echo";

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedServiceObjects, Has.Count.EqualTo(1));
            Assert.That(apiConn.UpdatedRequestElements.Single(update => update.Id == service.Id).FlowServiceObjectId, Is.Not.EqualTo(66));
        }

        [Test]
        public async Task CreateFlowInFlowDb_CreatesNameOnlyNetworkObjectOnlyOnce()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfTicket ticket = new()
            {
                Id = 7,
                Tasks =
                [
                    CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443),
                    CreateAccessTask(12, "10.0.0.2", "10.0.1.2", 8443)
                ]
            };
            foreach (WfReqElement source in ticket.Tasks.Select(task => task.Elements.Single(element => element.Field == ElemFieldType.source.ToString())))
            {
                source.IpString = null;
                source.IpEnd = null;
                source.Name = "app-server-1";
            }

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, ticket, WfObjectScopes.Ticket, null, ticket.Id);

            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedNetworkObjects.Count(nwObject => nwObject.Name == "app-server-1"), Is.EqualTo(1));
            List<long?> sourceFlowIds = [.. ticket.Tasks
                .Select(task => task.Elements.Single(element => element.Field == ElemFieldType.source.ToString()).Id)
                .Select(elementId => apiConn.UpdatedRequestElements.Single(update => update.Id == elementId).FlowNetworkObjectId)];
            Assert.That(sourceFlowIds.Distinct().Count(), Is.EqualTo(1));
        }

        [Test]
        public async Task CreateFlowInFlowDb_ReusesExistingPortLessServiceObject()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            apiConn.ExistingServiceObjects.Add(new FlowSvcObject
            {
                Id = 66,
                Name = "icmp-echo",
                ProtoId = 1,
                Hash = "randomhashofapreviouslycreatedservice",
                State = FlowState.Requested,
                ShowInRequestModule = true
            });
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            WfReqElement service = task.Elements.Single(element => element.Field == ElemFieldType.service.ToString());
            service.ProtoId = 1;
            service.Port = null;
            service.PortEnd = null;
            service.Name = "icmp-echo";

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedServiceObjects, Is.Empty);
            Assert.That(apiConn.UpdatedRequestElements.Single(update => update.Id == service.Id).FlowServiceObjectId, Is.EqualTo(66));
        }

        [Test]
        public async Task CreateFlowInFlowDb_ReusesCanonicalAnyServiceObjectRegardlessOfName()
        {
            string anyServiceHash = FlowHashGenerator.GenerateSvcObjectHash(GlobalConst.kAnyIpProtocolId, null, null);
            FlowDbCreatorTestApiConn apiConn = new();
            apiConn.ExistingServiceObjects.Add(new FlowSvcObject
            {
                Id = 66,
                Name = "ANY",
                ProtoId = GlobalConst.kAnyIpProtocolId,
                Hash = anyServiceHash,
                State = FlowState.Implemented,
                ShowInRequestModule = true
            });
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            WfReqElement service = task.Elements.Single(element => element.Field == ElemFieldType.service.ToString());
            service.ProtoId = GlobalConst.kAnyIpProtocolId;
            service.Port = null;
            service.PortEnd = null;
            service.Name = "ALL";

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedServiceObjects, Is.Empty);
            Assert.That(apiConn.UpdatedRequestElements.Single(update => update.Id == service.Id).FlowServiceObjectId, Is.EqualTo(66));
        }

        [Test]
        public async Task CreateFlowInFlowDb_CreatesCanonicalAnyServiceObjectAsImplemented()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            WfReqElement service = task.Elements.Single(element => element.Field == ElemFieldType.service.ToString());
            service.ProtoId = GlobalConst.kAnyIpProtocolId;
            service.Port = null;
            service.PortEnd = null;
            service.Name = "ALL";

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.That(result, Is.True);
            FlowSvcObject insertedService = apiConn.InsertedServiceObjects.Single();
            Assert.That(insertedService.State, Is.EqualTo(FlowState.Implemented));
            Assert.That(insertedService.Hash, Is.EqualTo(FlowHashGenerator.GenerateSvcObjectHash(GlobalConst.kAnyIpProtocolId, null, null)));
            Assert.That(insertedService.RemovedDate, Is.Null);
        }

        [Test]
        public async Task CreateFlowInFlowDb_UsesPortRangeAndProtocolNameForFallbackServiceName()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            WfReqElement service = task.Elements.Single(element => element.Field == ElemFieldType.service.ToString());
            service.PortEnd = 8443;

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedServiceObjects.Single().Name, Is.EqualTo("443-8443/tcp"));
        }

        [Test]
        public async Task CreateFlowInFlowDb_CreatesTimeObjectFromTargetDates()
        {
            DateTime targetBegin = new(2026, 6, 8, 0, 0, 0, DateTimeKind.Utc);
            DateTime targetEnd = new(2026, 7, 9, 23, 59, 0, DateTimeKind.Utc);
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            task.TargetBeginDate = targetBegin;
            task.TargetEndDate = targetEnd;

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedTimeObjects, Has.Count.EqualTo(1));
            FlowTimeObject insertedTimeObject = apiConn.InsertedTimeObjects.Single();
            Assert.That(insertedTimeObject.Name, Is.EqualTo("2026-06-08 00:00:00 - 2026-07-09 23:59:00"));
            Assert.That(insertedTimeObject.StartTime, Is.EqualTo(targetBegin));
            Assert.That(insertedTimeObject.EndTime, Is.EqualTo(targetEnd));
            Assert.That(insertedTimeObject.State, Is.EqualTo(FlowState.Requested));
            Assert.That(insertedTimeObject.ShowInRequestModule, Is.True);
            TimeRef timeRef = (TimeRef)apiConn.InsertedAccess!.AccessTimeObjects!.Data.Single();
            Assert.That(timeRef.TimeObjId, Is.EqualTo(insertedTimeObject.Id));
            string expectedAccessHash = FlowHashGenerator.GenerateAccessHash(
                [FlowHashGenerator.GenerateNwObjectHash("10.0.0.1/32", "10.0.0.1/32")],
                [FlowHashGenerator.GenerateNwObjectHash("10.0.1.1/32", "10.0.1.1/32")],
                [FlowHashGenerator.GenerateSvcObjectHash(6, 443, 443)],
                [insertedTimeObject.Hash],
                true);
            Assert.That(apiConn.InsertedAccess.AccessHash, Is.EqualTo(expectedAccessHash));
        }

        /// <summary>
        /// Carries the bounds a requester enters in the editor through request persistence (GraphQL variables and the
        /// timestamptz answer read back) to the Flow insert, and checks that the Flow time object keeps the period the
        /// approver saw. UTC is the control: there the UTC clock and the requester's clock agree.
        /// </summary>
        [TestCase("Europe/Berlin", FlowIntegrationTimePrecisionOptions.Date, "", "", "2026-07-15 - 2026-07-20")]
        [TestCase("America/New_York", FlowIntegrationTimePrecisionOptions.Date, "", "", "2026-07-15 - 2026-07-20")]
        [TestCase("Asia/Kolkata", FlowIntegrationTimePrecisionOptions.Hours, "10", "18", "2026-07-15 10 h - 2026-07-20 18 h")]
        [TestCase("Europe/Berlin", FlowIntegrationTimePrecisionOptions.Minutes, "10:15", "18:45", "2026-07-15 10:15 - 2026-07-20 18:45")]
        [TestCase("UTC", FlowIntegrationTimePrecisionOptions.Date, "", "", "2026-07-15 - 2026-07-20")]
        public async Task CreateFlowInFlowDb_KeepsThePeriodEnteredInTheEditor(string zoneName, string precision,
            string beginTime, string endTime, string expectedName)
        {
            TimeZoneInfo zone = TimeZoneInfo.FindSystemTimeZoneById(zoneName);
            UiRequestWorkflowTest.RequestWorkflowUserConfig userConfig = new()
            {
                InstallationTimeZone = zoneName,
                ReqFlowIntegration = new FlowIntegrationConfig
                {
                    SelectTimeObjects = FlowIntegrationObjectSelectionOptions.Both,
                    TimeObjectPrecision = precision
                }.ToConfigValue()
            };
            (DateTime? enteredBegin, DateTime? enteredEnd, string approvedBegin, string approvedEnd) =
                await EnterTargetDates(userConfig, precision, beginTime, endTime);
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            task.TargetBeginDate = await PersistAndReadBack(enteredBegin);
            task.TargetEndDate = await PersistAndReadBack(enteredEnd);
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn, new FlowTimeObjectSettings { Precision = precision, NameZone = zone });

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            FlowTimeObject inserted = apiConn.InsertedTimeObjects.Single();
            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(approvedBegin, Does.StartWith("2026-07-15"));
                Assert.That(approvedEnd, Does.StartWith("2026-07-20"));
                Assert.That(inserted.StartTime, Is.EqualTo(enteredBegin));
                Assert.That(inserted.EndTime, Is.EqualTo(enteredEnd));
                Assert.That(TimeObjectDisplayHelper.FormatInstant(inserted.StartTime, precision, false, "yyyy-MM-dd", zone), Is.EqualTo(approvedBegin));
                Assert.That(TimeObjectDisplayHelper.FormatInstant(inserted.EndTime, precision, true, "yyyy-MM-dd", zone), Is.EqualTo(approvedEnd));
                Assert.That(inserted.Name, Is.EqualTo(expectedName));
                Assert.That(inserted.Hash, Is.EqualTo(FlowHashGenerator.GenerateTimeObjectHash(enteredBegin, enteredEnd)));
            });
        }

        /// <summary>
        /// An existing Flow time object whose bounds are the approved instants is reused, also when those instants are
        /// not whole hours on the UTC clock (Kolkata is UTC+05:30).
        /// </summary>
        [Test]
        public async Task CreateFlowInFlowDb_ReusesTheTimeObjectOfTheApprovedBounds()
        {
            DateTime approvedBegin = new(2026, 7, 15, 4, 30, 0, DateTimeKind.Utc);
            DateTime approvedEnd = new(2026, 7, 20, 12, 30, 0, DateTimeKind.Utc);
            FlowDbCreatorTestApiConn apiConn = new();
            apiConn.ExistingTimeObjects.Add(new FlowTimeObject
            {
                Id = 77,
                Name = "2026-07-15 10 h - 2026-07-20 18 h",
                StartTime = approvedBegin,
                EndTime = approvedEnd,
                Hash = FlowHashGenerator.GenerateTimeObjectHash(approvedBegin, approvedEnd)
            });
            FlowDbCreator flowDbCreator = new(apiConn, new FlowTimeObjectSettings
            {
                Precision = FlowIntegrationTimePrecisionOptions.Hours,
                NameZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata")
            });
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            task.TargetBeginDate = approvedBegin;
            task.TargetEndDate = approvedEnd;

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedTimeObjects, Is.Empty);
            TimeRef timeRef = (TimeRef)apiConn.InsertedAccess!.AccessTimeObjects!.Data.Single();
            Assert.That(timeRef.TimeObjId, Is.EqualTo(77));
        }

        /// <summary>
        /// Enters 2026-07-15 and 2026-07-20 (with the given times) in the request editor and returns the instants it
        /// passes on together with the bounds the read-only view shows the approver.
        /// </summary>
        private async Task<(DateTime? Begin, DateTime? End, string ApprovedBegin, string ApprovedEnd)> EnterTargetDates(
            UserConfig userConfig, string precision, string beginTime, string endTime)
        {
            DateTime? begin = null;
            DateTime? end = null;
            await using BunitContext context = new();
            context.Services.AddSingleton<ApiConnection>(new UiRequestWorkflowTest.RequestWorkflowApiConn());
            context.Services.AddSingleton(userConfig);
            IRenderedComponent<DisplayTaskTargetDates> editor = context.Render<DisplayTaskTargetDates>(parameters => parameters
                .Add(p => p.TargetBeginDateChanged, EventCallback.Factory.Create<DateTime?>(this, value => begin = value))
                .Add(p => p.TargetEndDateChanged, EventCallback.Factory.Create<DateTime?>(this, value => end = value))
                .Add(p => p.CanEditTargetBeginDate, true)
                .Add(p => p.CanEditTargetEndDate, true));
            await editor.FindAll("input[type=date]")[0].InputAsync(new ChangeEventArgs { Value = "2026-07-15" });
            await editor.FindAll("input[type=date]")[1].InputAsync(new ChangeEventArgs { Value = "2026-07-20" });
            string timeSelector = precision == FlowIntegrationTimePrecisionOptions.Hours ? "input[type=number]" : "input[type=time]";
            if (beginTime.Length > 0)
            {
                await editor.FindAll(timeSelector)[0].InputAsync(new ChangeEventArgs { Value = beginTime });
                await editor.FindAll(timeSelector)[1].InputAsync(new ChangeEventArgs { Value = endTime });
            }

            IRenderedComponent<DisplayTaskTargetDates> approvalView = context.Render<DisplayTaskTargetDates>(parameters => parameters
                .Add(p => p.TargetBeginDate, begin)
                .Add(p => p.TargetEndDate, end));
            IReadOnlyList<string> shownBounds = [.. approvalView.FindAll("label.bg-secondary").Select(label => label.TextContent.Trim())];
            return (begin, end, shownBounds[0], shownBounds[1]);
        }

        /// <summary>
        /// Sends an instant as GraphQL variable and reads it back as Hasura answers a timestamptz column (UTC with
        /// offset), through the transport and model serializers of the API connection.
        /// </summary>
        private static async Task<DateTime?> PersistAndReadBack(DateTime? instant)
        {
            IGraphQLWebsocketJsonSerializer transport = GraphQlApiConnection.CreateJsonSerializer();
            string request = transport.SerializeToString(new GraphQLRequest { Query = "", Variables = new { validFrom = instant } });
            DateTimeOffset stored = DateTimeOffset.Parse(JObject.Parse(request)["variables"]!["validFrom"]!.ToString(Newtonsoft.Json.Formatting.None).Trim('"'),
                CultureInfo.InvariantCulture);
            string storedText = stored.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) + "+00:00";
            string response = "{\"data\":{\"reqtask\":{\"target_begin_date\":\"" + storedText + "\"}}}";
            await using MemoryStream stream = new(System.Text.Encoding.UTF8.GetBytes(response));
            GraphQLResponse<dynamic> answer = await transport.DeserializeFromUtf8StreamAsync<dynamic>(stream, CancellationToken.None);
            WfReqTask readBack = ((JObject)answer.Data)["reqtask"]!.ToObject<WfReqTask>(GraphQlApiConnection.CreateModelSerializer())!;
            return readBack.TargetBeginDate;
        }

        [Test]
        public async Task CreateFlowInFlowDb_WritesUnspecifiedTargetDatesAsUtc()
        {
            DateTime targetBegin = new(2026, 6, 8, 8, 15, 30, DateTimeKind.Unspecified);
            DateTime targetEnd = new(2026, 7, 9, 17, 45, 15, DateTimeKind.Unspecified);
            // bounds without zone are UTC, independent of the host clock (FwoTime.Utc)
            DateTime expectedBegin = DateTime.SpecifyKind(targetBegin, DateTimeKind.Utc);
            DateTime expectedEnd = DateTime.SpecifyKind(targetEnd, DateTimeKind.Utc);
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            task.TargetBeginDate = targetBegin;
            task.TargetEndDate = targetEnd;

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.That(result, Is.True);
            FlowTimeObject insertedTimeObject = apiConn.InsertedTimeObjects.Single();
            Assert.That(insertedTimeObject.StartTime, Is.EqualTo(expectedBegin));
            Assert.That(insertedTimeObject.EndTime, Is.EqualTo(expectedEnd));
            Assert.That(insertedTimeObject.StartTime!.Value.Kind, Is.EqualTo(DateTimeKind.Utc));
            Assert.That(insertedTimeObject.EndTime!.Value.Kind, Is.EqualTo(DateTimeKind.Utc));
            Assert.That(insertedTimeObject.Hash, Is.EqualTo(FlowHashGenerator.GenerateTimeObjectHash(expectedBegin, expectedEnd)));
        }

        [Test]
        public async Task CreateFlowInFlowDb_ReusesExistingTimeObjectForTargetDates()
        {
            DateTime targetBegin = new(2026, 6, 8, 0, 0, 0, DateTimeKind.Utc);
            DateTime targetEnd = new(2026, 7, 9, 23, 59, 0, DateTimeKind.Utc);
            FlowDbCreatorTestApiConn apiConn = new();
            apiConn.ExistingTimeObjects.Add(new FlowTimeObject
            {
                Id = 77,
                Name = "Existing time",
                StartTime = targetBegin,
                EndTime = targetEnd,
                Hash = FlowHashGenerator.GenerateTimeObjectHash(targetBegin, targetEnd)
            });
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            task.TargetBeginDate = targetBegin;
            task.TargetEndDate = targetEnd;

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedTimeObjects, Is.Empty);
            TimeRef timeRef = (TimeRef)apiConn.InsertedAccess!.AccessTimeObjects!.Data.Single();
            Assert.That(timeRef.TimeObjId, Is.EqualTo(77));
        }

        [Test]
        public async Task CreateFlowInFlowDb_KeepsBoundsThatAreNotAlignedToThePrecision()
        {
            // e.g. from the REST API: the zone the bounds were meant in is unknown, so Flow creation keeps them
            DateTime rawBegin = new(2026, 6, 8, 8, 15, 30, DateTimeKind.Utc);
            DateTime rawEnd = new(2026, 6, 8, 17, 45, 15, DateTimeKind.Utc);
            DateTime hourBegin = new(2026, 6, 8, 8, 0, 0, DateTimeKind.Utc);
            DateTime hourEnd = new(2026, 6, 8, 17, 0, 0, DateTimeKind.Utc);
            FlowDbCreatorTestApiConn apiConn = new();
            apiConn.ExistingTimeObjects.Add(new FlowTimeObject
            {
                Id = 77,
                Name = "Existing hourly time",
                StartTime = hourBegin,
                EndTime = hourEnd,
                Hash = FlowHashGenerator.GenerateTimeObjectHash(hourBegin, hourEnd)
            });
            FlowDbCreator flowDbCreator = new(apiConn, new FlowTimeObjectSettings { Precision = FlowIntegrationTimePrecisionOptions.Hours });
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            task.TargetBeginDate = rawBegin;
            task.TargetEndDate = rawEnd;

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            FlowTimeObject inserted = apiConn.InsertedTimeObjects.Single();
            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(inserted.StartTime, Is.EqualTo(rawBegin));
                Assert.That(inserted.EndTime, Is.EqualTo(rawEnd));
                Assert.That(inserted.Name, Is.EqualTo("2026-06-08 08 h - 2026-06-08 17 h"));
                Assert.That(((TimeRef)apiConn.InsertedAccess!.AccessTimeObjects!.Data.Single()).TimeObjId, Is.EqualTo(inserted.Id));
            });
        }

        [Test]
        public async Task CreateFlowInFlowDb_UpdatesAllBundledRequestTasks()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask first = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            WfReqTask second = CreateAccessTask(12, "10.0.0.1", "10.0.1.2", 443);
            first.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-11-12");
            second.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-11-12");
            WfTicket ticket = new()
            {
                Id = 7,
                Tasks = [first, second]
            };

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, ticket, WfObjectScopes.Ticket, null, ticket.Id);

            Assert.That(result, Is.True);
            Assert.That(apiConn.UpdatedRequestTaskIds, Is.EquivalentTo(new long[] { 11, 12 }));
            Assert.That(apiConn.UpdatedRequestElements.Select(update => update.Id), Is.EquivalentTo(new long[] { 111, 112, 113, 121, 122, 123 }));
            FlowAccessInsert insertedAccess = apiConn.InsertedAccess!;
            Assert.That(insertedAccess.AccessSources!.Data, Has.Count.EqualTo(1));
            Assert.That(insertedAccess.AccessDestinations!.Data, Has.Count.EqualTo(2));
            Assert.That(insertedAccess.AccessServices!.Data, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task CreateFlowInFlowDb_DoesNotMergeBundledRequestTasksWithDifferentTimeObjects()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask first = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            WfReqTask second = CreateAccessTask(12, "10.0.0.1", "10.0.1.1", 443);
            first.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-11-12");
            second.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "bundle-11-12");
            first.TargetEndDate = new DateTime(2026, 7, 9, 23, 59, 0, DateTimeKind.Utc);
            second.TargetEndDate = new DateTime(2026, 8, 9, 23, 59, 0, DateTimeKind.Utc);
            WfTicket ticket = new()
            {
                Id = 7,
                Tasks = [first, second]
            };

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, ticket, WfObjectScopes.Ticket, null, ticket.Id);

            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedAccesses, Has.Count.EqualTo(2));
            Assert.That(apiConn.InsertedTimeObjects, Has.Count.EqualTo(2));
            Assert.That(apiConn.UpdatedRequestTaskIds, Is.EquivalentTo(new long[] { 11, 12 }));
            Assert.That(apiConn.InsertedAccesses.Select(access => ((TimeRef)access.AccessTimeObjects!.Data.Single()).TimeObjId),
                Is.EquivalentTo(apiConn.InsertedTimeObjects.Select(timeObject => timeObject.Id)));
        }

        [Test]
        public async Task CreateFlowInFlowDb_DoesNotResolveConcreteNetworkElementAsGroupReference()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask groupTask = CreateNetworkGroupTask(20, "AR-Test", "10.0.0.1");
            WfReqTask accessTask = CreateAccessTask(21, "10.0.0.1", "10.0.1.1", 443);
            accessTask.Elements.Single(element => element.Field == ElemFieldType.source.ToString()).GroupName = "AR-Test";
            WfTicket ticket = new()
            {
                Id = 7,
                Tasks = [groupTask, accessTask]
            };

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, ticket, WfObjectScopes.Ticket, null, ticket.Id);

            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedNetworkGroups, Has.Count.EqualTo(1));
            Assert.That(apiConn.UpdatedRequestElements.Select(update => update.Id), Is.EquivalentTo(new long[] { 201, 211, 212, 213 }));
            RequestElementFlowUpdate groupMemberUpdate = apiConn.UpdatedRequestElements.Single(update => update.Id == 201);
            Assert.That(groupMemberUpdate.FlowNetworkObjectId, Is.EqualTo(101));
            Assert.That(groupMemberUpdate.FlowNetworkGroupId, Is.EqualTo(401));
            Assert.That(apiConn.InsertedAccess!.AccessSources!.Data, Has.Count.EqualTo(1));
            Assert.That(apiConn.InsertedAccess.AccessSourceGroups!.Data, Is.Empty);
        }

        [Test]
        public async Task CreateFlowInFlowDb_UsesCreatedGroupAsAccessReference()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask groupTask = CreateNetworkGroupTask(20, "AR-Test", "10.0.0.1");
            WfReqTask accessTask = CreateAccessTask(21, "10.0.0.2", "10.0.1.1", 443);
            WfReqElement source = accessTask.Elements.Single(element => element.Field == ElemFieldType.source.ToString());
            source.IpString = "";
            source.IpEnd = "";
            source.GroupName = "AR-Test";
            WfTicket ticket = new()
            {
                Id = 7,
                Tasks = [groupTask, accessTask]
            };

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, ticket, WfObjectScopes.Ticket, null, ticket.Id);

            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedNetworkGroups, Has.Count.EqualTo(1));
            long memberObjectId = apiConn.InsertedNetworkGroups[0].NwGroupMembers.Single().NwObjectId;
            Assert.That(((NwRef)apiConn.InsertedAccess!.AccessSources!.Data.Single()).NwObjId, Is.EqualTo(memberObjectId));
            Assert.That(apiConn.InsertedAccess.AccessSourceGroups!.Data, Has.Count.EqualTo(1));
            Assert.That(((NwGroupRef)apiConn.InsertedAccess.AccessSourceGroups.Data[0]).NwGroupId, Is.EqualTo(apiConn.InsertedNetworkGroups[0].Id));
        }

        [Test]
        public async Task CreateFlowInFlowDb_ReturnsFalseWhenTicketPartiallyPersists()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask validAccessTask = CreateAccessTask(21, "10.0.0.1", "10.0.1.1", 443);
            WfReqTask invalidGroupTask = CreateNetworkGroupTask(20, "AR-Test", "10.0.0.1");
            invalidGroupTask.AdditionalInfo = null;
            WfTicket ticket = new()
            {
                Id = 7,
                Tasks = [invalidGroupTask, validAccessTask]
            };

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, ticket, WfObjectScopes.Ticket, null, ticket.Id);

            Assert.That(result, Is.False);
            Assert.That(apiConn.InsertedAccess, Is.Not.Null);
            Assert.That(apiConn.InsertedNetworkGroups, Is.Empty);
            Assert.That(apiConn.UpdatedRequestTaskIds, Is.EqualTo(new List<long> { 21 }));
        }

        [Test]
        public async Task CreateFlowInFlowDb_SkipsGroupDeletePayload()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask groupTask = CreateNetworkGroupTask(20, "AR-Test", "10.0.0.1");
            groupTask.TaskType = WfTaskType.group_delete.ToString();

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, groupTask, WfObjectScopes.RequestTask, null, groupTask.TicketId);

            Assert.That(result, Is.False);
            Assert.That(apiConn.InsertedNetworkGroups, Is.Empty);
            Assert.That(apiConn.UpdatedRequestElements, Is.Empty);
        }

        [Test]
        public async Task CreateFlowInFlowDb_DoesNotCreateGroupFromElementGroupName()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask groupTask = CreateNetworkGroupTask(20, "AR-Test", "10.0.0.1");
            groupTask.AdditionalInfo = null;

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, groupTask, WfObjectScopes.RequestTask, null, groupTask.TicketId);

            Assert.That(result, Is.False);
            Assert.That(apiConn.InsertedNetworkGroups, Is.Empty);
        }

        [Test]
        public async Task CreateFlowInFlowDb_SkipsNetworkGroupWithPartiallyResolvedMembers()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask groupTask = CreateNetworkGroupTask(20, "AR-Test", "10.0.0.1");
            groupTask.Elements.Add(CreateNetworkElement(202, groupTask.Id, ElemFieldType.source, ""));
            groupTask.Elements[1].FlowNetworkObjectId = 999;
            groupTask.Elements[1].GroupName = "AR-Test";

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, groupTask, WfObjectScopes.RequestTask, null, groupTask.TicketId);

            Assert.That(result, Is.False);
            Assert.That(apiConn.InsertedNetworkGroups, Is.Empty);
            Assert.That(apiConn.UpdatedRequestElements, Is.Empty);
        }

        [Test]
        public async Task CreateFlowInFlowDb_ReusesExistingNetworkGroup()
        {
            string memberHash = FlowHashGenerator.GenerateNwObjectHash("10.0.0.1/32", "10.0.0.1/32");
            string groupHash = FlowHashGenerator.GenerateGroupHash([memberHash]);
            FlowDbCreatorTestApiConn apiConn = new();
            apiConn.ExistingNetworkObjects.Add(new FlowNwObject { Id = 10, Hash = memberHash });
            apiConn.ExistingNetworkGroups.Add(new FlowNwGroup
            {
                Id = 55,
                Name = "AR-Test",
                Hash = groupHash,
                NwGroupMembers = [new FlowNwGroupMember { NwGroupId = 55, NwObjectId = 10 }]
            });
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask groupTask = CreateNetworkGroupTask(20, "AR-Test", "10.0.0.1");

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, groupTask, WfObjectScopes.RequestTask, null, groupTask.TicketId);

            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedNetworkGroups, Is.Empty);
            RequestElementFlowUpdate update = apiConn.UpdatedRequestElements.Single();
            Assert.That(update.FlowNetworkObjectId, Is.EqualTo(10));
            Assert.That(update.FlowNetworkGroupId, Is.EqualTo(55));
        }

        [Test]
        public async Task CreateFlowInFlowDb_KeepsAccessSourcesWhenNetworkGroupWasCreatedEarlierInTheSameRun()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask accessTask = CreateAccessTask(22, "", "10.0.1.1", 443);
            WfReqElement source = accessTask.Elements.Single(element => element.Field == ElemFieldType.source.ToString());
            source.GroupName = "AR-Second";
            WfTicket ticket = new()
            {
                Id = 7,
                // both group tasks resolve the same member and therefore the same group hash, so the second
                // one reuses the group the first one just created
                Tasks =
                [
                    CreateNetworkGroupTask(20, "AR-First", "10.0.0.1"),
                    CreateNetworkGroupTask(21, "AR-Second", "10.0.0.1"),
                    accessTask
                ]
            };

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, ticket, WfObjectScopes.Ticket, null, ticket.Id);

            long memberObjectId = apiConn.InsertedNetworkGroups.Single().NwGroupMembers.Single().NwObjectId;
            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(apiConn.InsertedNetworkGroups, Has.Count.EqualTo(1));
                Assert.That(apiConn.InsertedAccess!.AccessSources!.Data, Has.Count.EqualTo(1));
                Assert.That(((NwRef)apiConn.InsertedAccess.AccessSources.Data.Single()).NwObjId, Is.EqualTo(memberObjectId));
            });
        }

        [Test]
        public async Task CreateFlowInFlowDb_KeepsAccessServicesWhenServiceGroupWasCreatedEarlierInTheSameRun()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask accessTask = CreateAccessTask(22, "10.0.0.1", "10.0.1.1", 443);
            WfReqElement service = accessTask.Elements.Single(element => element.Field == ElemFieldType.service.ToString());
            service.GroupName = "SG-Second";
            service.ProtoId = null;
            WfTicket ticket = new()
            {
                Id = 7,
                Tasks =
                [
                    CreateServiceGroupTask(20, "SG-First", 443),
                    CreateServiceGroupTask(21, "SG-Second", 443),
                    accessTask
                ]
            };

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, ticket, WfObjectScopes.Ticket, null, ticket.Id);

            long memberObjectId = apiConn.InsertedServiceGroups.Single().SvcGroupMembers.Single().SvcObjectId;
            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(apiConn.InsertedServiceGroups, Has.Count.EqualTo(1));
                Assert.That(apiConn.InsertedAccess!.AccessServices!.Data, Has.Count.EqualTo(1));
                Assert.That(((SvcRef)apiConn.InsertedAccess.AccessServices.Data.Single()).SvcObjId, Is.EqualTo(memberObjectId));
            });
        }

        [Test]
        public async Task CreateFlowInFlowDb_SkipsServiceGroupWithPartiallyResolvedMembers()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask groupTask = CreateServiceGroupTask(20, "SG-Test", 443);
            groupTask.Elements.Add(CreateServiceElement(202, groupTask.Id, 8443));
            groupTask.Elements[1].FlowServiceObjectId = 999;
            groupTask.Elements[1].GroupName = "SG-Test";

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, groupTask, WfObjectScopes.RequestTask, null, groupTask.TicketId);

            Assert.That(result, Is.False);
            Assert.That(apiConn.InsertedServiceGroups, Is.Empty);
            Assert.That(apiConn.UpdatedRequestElements, Is.Empty);
        }

        [Test]
        public async Task CreateFlowInFlowDb_PersistsServiceGroupAndUpdatesElementFlowIds()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask groupTask = CreateServiceGroupTask(20, "SG-Test", 443);

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, groupTask, WfObjectScopes.RequestTask, null, groupTask.TicketId);

            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedServiceGroups, Has.Count.EqualTo(1));
            RequestElementFlowUpdate update = apiConn.UpdatedRequestElements.Single();
            Assert.That(update.Id, Is.EqualTo(201));
            Assert.That(update.FlowServiceObjectId, Is.EqualTo(201));
            Assert.That(update.FlowServiceGroupId, Is.EqualTo(apiConn.InsertedServiceGroups[0].Id));
        }

        [Test]
        public async Task CreateFlowInFlowDb_SkipsAccessWithIncompleteDimensions()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            task.Elements.RemoveAll(element => element.Field == ElemFieldType.service.ToString());

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.That(result, Is.False);
            Assert.That(apiConn.InsertedAccess, Is.Null);
            Assert.That(apiConn.UpdatedRequestTaskIds, Is.Empty);
        }

        [Test]
        public async Task CreateFlowInFlowDb_CreatesSeparateAccessWhenOnlyTimeObjectDiffers()
        {
            const string sourceHash = "source-hash";
            const string destinationHash = "destination-hash";
            const string serviceHash = "service-hash";
            DateTime targetEnd = new(2026, 7, 9, 23, 59, 0, DateTimeKind.Utc);
            FlowDbCreatorTestApiConn apiConn = new();
            apiConn.ExistingNetworkObjects.Add(new FlowNwObject { Id = 10, Hash = sourceHash, ShowInRequestModule = true });
            apiConn.ExistingNetworkObjects.Add(new FlowNwObject { Id = 11, Hash = destinationHash, ShowInRequestModule = true });
            apiConn.ExistingServiceObjects.Add(new FlowSvcObject { Id = 20, Hash = serviceHash, ShowInRequestModule = true });
            apiConn.ExistingAccesses.Add(new FlowAccess
            {
                Id = 900,
                Hash = FlowHashGenerator.GenerateAccessHash([sourceHash], [destinationHash], [serviceHash], [], true)
            });
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            task.Elements.Single(element => element.Field == ElemFieldType.source.ToString()).FlowNetworkObjectId = 10;
            task.Elements.Single(element => element.Field == ElemFieldType.destination.ToString()).FlowNetworkObjectId = 11;
            task.Elements.Single(element => element.Field == ElemFieldType.service.ToString()).FlowServiceObjectId = 20;
            task.TargetEndDate = targetEnd;

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedAccessCount, Is.EqualTo(1));
            FlowTimeObject insertedTimeObject = apiConn.InsertedTimeObjects.Single();
            TimeRef timeRef = (TimeRef)apiConn.InsertedAccess!.AccessTimeObjects!.Data.Single();
            Assert.That(timeRef.TimeObjId, Is.EqualTo(insertedTimeObject.Id));
            Assert.That(apiConn.InsertedAccess.AccessHash, Is.EqualTo(FlowHashGenerator.GenerateAccessHash([sourceHash], [destinationHash], [serviceHash], [insertedTimeObject.Hash], true)));
            Assert.That(apiConn.UpdatedRequestTaskIds, Is.EqualTo(new List<long> { 11 }));
            Assert.That(apiConn.UpdatedRequestElements.Select(update => update.Id), Is.EquivalentTo(new long[] { 111, 112, 113 }));
        }

        [Test]
        public async Task CreateFlowInFlowDb_SetsAllowsTrafficFalseForBlockingRuleActions()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            apiConn.AvailableRuleActions.Add(new RuleAction { Id = 99, Name = "block", Allowed = false });
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            task.RuleAction = 99;

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedAccess!.AllowsTraffic, Is.False);
            string expectedAccessHash = FlowHashGenerator.GenerateAccessHash(
                [FlowHashGenerator.GenerateNwObjectHash("10.0.0.1/32", "10.0.0.1/32")],
                [FlowHashGenerator.GenerateNwObjectHash("10.0.1.1/32", "10.0.1.1/32")],
                [FlowHashGenerator.GenerateSvcObjectHash(6, 443, 443)],
                [],
                false);
            Assert.That(apiConn.InsertedAccess.AccessHash, Is.EqualTo(expectedAccessHash));
        }

        [Test]
        public async Task CreateFlowInFlowDb_ResolvesSelectedObjectsAndServicesThroughFlowSyncMappings()
        {
            const string sourceHash = "source-hash";
            const string destinationHash = "destination-hash";
            const string serviceHash = "service-hash";
            FlowDbCreatorTestApiConn apiConn = new();
            apiConn.ExistingNetworkObjects.Add(new FlowNwObject { Id = 10, Hash = sourceHash, Objects = [new NetworkObject { Id = 501 }] });
            apiConn.ExistingNetworkObjects.Add(new FlowNwObject { Id = 11, Hash = destinationHash, Objects = [new NetworkObject { Id = 502 }] });
            apiConn.ExistingServiceObjects.Add(new FlowSvcObject { Id = 20, Hash = serviceHash, Services = [new NetworkService { Id = 601 }] });
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            WfReqElement source = task.Elements.Single(element => element.Field == ElemFieldType.source.ToString());
            source.NetworkId = 501;
            source.IpString = "";
            source.IpEnd = "";
            WfReqElement destination = task.Elements.Single(element => element.Field == ElemFieldType.destination.ToString());
            destination.NetworkId = 502;
            destination.IpString = "";
            destination.IpEnd = "";
            WfReqElement service = task.Elements.Single(element => element.Field == ElemFieldType.service.ToString());
            service.ServiceId = 601;
            service.ProtoId = null;
            service.Port = null;
            service.PortEnd = null;

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedNetworkObjects, Is.Empty);
            Assert.That(apiConn.InsertedServiceObjects, Is.Empty);
            Assert.That(((NwRef)apiConn.InsertedAccess!.AccessSources!.Data.Single()).NwObjId, Is.EqualTo(10));
            Assert.That(((NwRef)apiConn.InsertedAccess.AccessDestinations!.Data.Single()).NwObjId, Is.EqualTo(11));
            Assert.That(((SvcRef)apiConn.InsertedAccess.AccessServices!.Data.Single()).SvcObjId, Is.EqualTo(20));
            Assert.That(apiConn.UpdatedRequestTaskIds, Is.EqualTo(new List<long> { 11 }));
            Assert.That(apiConn.UpdatedRequestElements.Single(update => update.Id == 111).FlowNetworkObjectId, Is.EqualTo(10));
            Assert.That(apiConn.UpdatedRequestElements.Single(update => update.Id == 112).FlowNetworkObjectId, Is.EqualTo(11));
            Assert.That(apiConn.UpdatedRequestElements.Single(update => update.Id == 113).FlowServiceObjectId, Is.EqualTo(20));
        }

        [Test]
        public async Task CreateFlowInFlowDb_LoadsFlowSyncDataPerManagement()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            apiConn.ExistingNetworkObjectsByManagement[2] =
            [
                new FlowNwObject { Id = 10, Hash = "mgm-2-source", Objects = [new NetworkObject { Id = 501 }] },
                new FlowNwObject { Id = 11, Hash = "mgm-2-destination", Objects = [new NetworkObject { Id = 502 }] }
            ];
            apiConn.ExistingServiceObjectsByManagement[2] =
            [
                new FlowSvcObject { Id = 20, Hash = "mgm-2-service", Services = [new NetworkService { Id = 601 }] }
            ];
            apiConn.ExistingNetworkObjectsByManagement[3] =
            [
                new FlowNwObject { Id = 30, Hash = "mgm-3-source", Objects = [new NetworkObject { Id = 701 }] },
                new FlowNwObject { Id = 31, Hash = "mgm-3-destination", Objects = [new NetworkObject { Id = 702 }] }
            ];
            apiConn.ExistingServiceObjectsByManagement[3] =
            [
                new FlowSvcObject { Id = 40, Hash = "mgm-3-service", Services = [new NetworkService { Id = 801 }] }
            ];
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask first = CreateAccessTask(11, "", "", 443);
            SetSelectedObjectAndServiceIds(first, 501, 502, 601);
            WfReqTask second = CreateAccessTask(12, "", "", 8443);
            second.ManagementId = 3;
            SetSelectedObjectAndServiceIds(second, 701, 702, 801);
            WfTicket ticket = new()
            {
                Id = 7,
                Tasks = [first, second]
            };

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, ticket, WfObjectScopes.Ticket, null, ticket.Id);

            Assert.That(result, Is.True);
            Assert.That(apiConn.QueriedManagementIds.Distinct(), Is.EquivalentTo(kExpectedQueriedManagementIds));
            Assert.That(apiConn.InsertedAccesses, Has.Count.EqualTo(2));
            Assert.That(((NwRef)apiConn.InsertedAccesses[0].AccessSources!.Data.Single()).NwObjId, Is.EqualTo(10));
            Assert.That(((NwRef)apiConn.InsertedAccesses[1].AccessSources!.Data.Single()).NwObjId, Is.EqualTo(30));
            Assert.That(((SvcRef)apiConn.InsertedAccesses[1].AccessServices!.Data.Single()).SvcObjId, Is.EqualTo(40));
            Assert.That(apiConn.UpdatedRequestTaskIds, Is.EquivalentTo(new long[] { 11, 12 }));
            Assert.That(apiConn.InsertedNetworkObjects, Is.Empty);
            Assert.That(apiConn.InsertedServiceObjects, Is.Empty);
        }

        [Test]
        public async Task CreateFlowInFlowDb_UsesFallbackNamesForInsertedObjects()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            WfReqElement source = task.Elements.Single(element => element.Field == ElemFieldType.source.ToString());
            source.Name = "Src Host";
            source.IpEnd = "10.0.0.9";
            WfReqElement service = task.Elements.Single(element => element.Field == ElemFieldType.service.ToString());
            service.Name = "HTTPS";
            task.Elements.Add(CreateServiceElement(114, task.Id, 8443));
            task.Elements.Last().PortEnd = 8444;

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedNetworkObjects.First().Name, Is.EqualTo("Src Host"));
            Assert.That(apiConn.InsertedNetworkObjects.Last().Name, Is.EqualTo("10.0.1.1"));
            Assert.That(apiConn.InsertedServiceObjects.Select(serviceObject => serviceObject.Name), Is.EquivalentTo(kExpectedServiceObjectNames));
        }

        [Test]
        public void BuildFlowCreationPayloads_UsesOneSidedTargetDateNames()
        {
            WfReqTask beginOnlyTask = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            beginOnlyTask.TargetBeginDate = new DateTime(2026, 6, 8, 0, 0, 0, DateTimeKind.Utc);
            WfReqTask endOnlyTask = CreateAccessTask(12, "10.0.0.1", "10.0.1.1", 443);
            endOnlyTask.TargetEndDate = new DateTime(2026, 7, 9, 23, 59, 0, DateTimeKind.Utc);

            List<FlowCreationPayload> beginPayloads = FlowDbCreator.BuildFlowCreationPayloads(beginOnlyTask, WfObjectScopes.RequestTask, null, null);
            List<FlowCreationPayload> endPayloads = FlowDbCreator.BuildFlowCreationPayloads(endOnlyTask, WfObjectScopes.RequestTask, null, null);

            Assert.That(beginPayloads[0].TimeName, Is.EqualTo(">= 2026-06-08 00:00:00"));
            Assert.That(endPayloads[0].TimeName, Is.EqualTo("< 2026-07-09 23:59:00"));
        }

        [Test]
        public async Task CreateFlowInFlowDb_ReusesGeneratedNetworkAndServiceObjects()
        {
            string sourceHash = FlowHashGenerator.GenerateNwObjectHash("10.0.0.1/32", "10.0.0.1/32");
            string destinationHash = FlowHashGenerator.GenerateNwObjectHash("10.0.1.1/32", "10.0.1.1/32");
            string serviceHash = FlowHashGenerator.GenerateSvcObjectHash(6, 443, 443);
            FlowDbCreatorTestApiConn apiConn = new();
            apiConn.ExistingNetworkObjects.Add(new FlowNwObject { Id = 10, Hash = sourceHash });
            apiConn.ExistingNetworkObjects.Add(new FlowNwObject { Id = 11, Hash = destinationHash });
            apiConn.ExistingServiceObjects.Add(new FlowSvcObject { Id = 20, Hash = serviceHash });
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedNetworkObjects, Is.Empty);
            Assert.That(apiConn.InsertedServiceObjects, Is.Empty);
            Assert.That(((NwRef)apiConn.InsertedAccess!.AccessSources!.Data.Single()).NwObjId, Is.EqualTo(10));
            Assert.That(((NwRef)apiConn.InsertedAccess.AccessDestinations!.Data.Single()).NwObjId, Is.EqualTo(11));
            Assert.That(((SvcRef)apiConn.InsertedAccess.AccessServices!.Data.Single()).SvcObjId, Is.EqualTo(20));
        }

        [Test]
        public async Task CreateFlowInFlowDb_UsesSelectedFlowGroupsAsAccessReferences()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            apiConn.ExistingNetworkObjects.Add(new FlowNwObject { Id = 10, Hash = "src-member", ShowInRequestModule = true });
            apiConn.ExistingNetworkObjects.Add(new FlowNwObject { Id = 11, Hash = "dst-member", ShowInRequestModule = true });
            apiConn.ExistingServiceObjects.Add(new FlowSvcObject { Id = 20, Hash = "svc-member", ShowInRequestModule = true });
            apiConn.ExistingNetworkGroups.Add(new FlowNwGroup
            {
                Id = 101,
                Name = "AR-Source",
                Hash = "src-group",
                ShowInRequestModule = true,
                NwGroupMembers = [new FlowNwGroupMember { NwGroupId = 101, NwObjectId = 10 }]
            });
            apiConn.ExistingNetworkGroups.Add(new FlowNwGroup
            {
                Id = 102,
                Name = "AR-Destination",
                Hash = "dst-group",
                ShowInRequestModule = true,
                NwGroupMembers = [new FlowNwGroupMember { NwGroupId = 102, NwObjectId = 11 }]
            });
            apiConn.ExistingServiceGroups.Add(new FlowSvcGroup
            {
                Id = 201,
                Name = "SG-Service",
                Hash = "svc-group",
                ShowInRequestModule = true,
                SvcGroupMembers = [new FlowSvcGroupMember { SvcGroupId = 201, SvcObjectId = 20 }]
            });
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "", "", 443);
            WfReqElement source = task.Elements.Single(element => element.Field == ElemFieldType.source.ToString());
            source.FlowNetworkGroupId = 101;
            WfReqElement destination = task.Elements.Single(element => element.Field == ElemFieldType.destination.ToString());
            destination.FlowNetworkGroupId = 102;
            WfReqElement service = task.Elements.Single(element => element.Field == ElemFieldType.service.ToString());
            service.FlowServiceGroupId = 201;
            service.ProtoId = null;

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedNetworkObjects, Is.Empty);
            Assert.That(apiConn.InsertedServiceObjects, Is.Empty);
            Assert.That(((NwRef)apiConn.InsertedAccess!.AccessSources!.Data.Single()).NwObjId, Is.EqualTo(10));
            Assert.That(((NwRef)apiConn.InsertedAccess.AccessDestinations!.Data.Single()).NwObjId, Is.EqualTo(11));
            Assert.That(((SvcRef)apiConn.InsertedAccess.AccessServices!.Data.Single()).SvcObjId, Is.EqualTo(20));
            Assert.That(((NwGroupRef)apiConn.InsertedAccess.AccessSourceGroups!.Data.Single()).NwGroupId, Is.EqualTo(101));
            Assert.That(((NwGroupRef)apiConn.InsertedAccess.AccessDestinationGroups!.Data.Single()).NwGroupId, Is.EqualTo(102));
            Assert.That(((SvcGroupRef)apiConn.InsertedAccess.AccessServiceGroups!.Data.Single()).SvcGroupId, Is.EqualTo(201));
        }

        [TestCase(true, false, false, true)]
        [TestCase(false, false, false, false)]
        [TestCase(true, true, false, false)]
        [TestCase(true, false, true, false)]
        public async Task CreateFlowInFlowDb_ResolvesGroupNameOnlyForAUniqueLiveGroup(bool showInRequestModule, bool removed, bool duplicateName, bool expectResolved)
        {
            FlowDbCreatorTestApiConn apiConn = new();
            apiConn.ExistingNetworkObjects.Add(new FlowNwObject { Id = 10, Hash = "src-member", ShowInRequestModule = true });
            apiConn.ExistingNetworkGroups.Add(new FlowNwGroup
            {
                Id = 101,
                Name = "AR-Source",
                Hash = "src-group",
                ShowInRequestModule = showInRequestModule,
                RemovedDate = removed ? new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) : null,
                NwGroupMembers = [new FlowNwGroupMember { NwGroupId = 101, NwObjectId = 10 }]
            });
            if (duplicateName)
            {
                apiConn.ExistingNetworkGroups.Add(new FlowNwGroup
                {
                    Id = 103,
                    Name = "ar-source",
                    Hash = "other-src-group",
                    ShowInRequestModule = true,
                    NwGroupMembers = [new FlowNwGroupMember { NwGroupId = 103, NwObjectId = 10 }]
                });
            }
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "", "10.0.1.1", 443);
            WfReqElement source = task.Elements.Single(element => element.Field == ElemFieldType.source.ToString());
            source.GroupName = "AR-Source";

            await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            List<long> sourceGroupIds = apiConn.InsertedAccess?.AccessSourceGroups?.Data.Select(groupRef => ((NwGroupRef)groupRef).NwGroupId).ToList() ?? [];
            Assert.That(sourceGroupIds.Contains(101), Is.EqualTo(expectResolved));
            Assert.That(sourceGroupIds, Does.Not.Contain(103));
        }

        [Test]
        public async Task CreateFlowInFlowDb_DeduplicatesDirectAndGroupMemberDestinations()
        {
            string destinationHash = FlowHashGenerator.GenerateNwObjectHash("10.0.1.1/32", "10.0.1.1/32");
            FlowDbCreatorTestApiConn apiConn = new();
            apiConn.ExistingNetworkObjects.Add(new FlowNwObject { Id = 11, Hash = destinationHash, ShowInRequestModule = true });
            FlowNwGroup destinationGroup = new()
            {
                Id = 102,
                Name = "AR-Destination",
                Hash = "dst-group",
                ShowInRequestModule = true,
                NwGroupMembers = []
            };
            destinationGroup.NwGroupMembers.Add(new FlowNwGroupMember { NwGroupId = 102, NwObjectId = 11 });
            apiConn.ExistingNetworkGroups.Add(destinationGroup);
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "", 443);
            WfReqElement groupDestination = task.Elements.Single(element => element.Field == ElemFieldType.destination.ToString());
            groupDestination.FlowNetworkGroupId = 102;
            WfReqElement directDestination = CreateNetworkElement(114, task.Id, ElemFieldType.destination, "");
            directDestination.FlowNetworkObjectId = 11;
            task.Elements.Add(directDestination);

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.That(result, Is.True);
            Assert.That(((NwRef)apiConn.InsertedAccess!.AccessDestinations!.Data.Single()).NwObjId, Is.EqualTo(11));
            Assert.That(((NwGroupRef)apiConn.InsertedAccess.AccessDestinationGroups!.Data.Single()).NwGroupId, Is.EqualTo(102));
        }

        [Test]
        public async Task CreateFlowInFlowDb_SkipsAccessWithInvalidSelectedFlowIds()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            task.Elements.Single(element => element.Field == ElemFieldType.source.ToString()).FlowNetworkObjectId = 999;

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.That(result, Is.False);
            Assert.That(apiConn.InsertedAccess, Is.Null);
            Assert.That(apiConn.UpdatedRequestElements, Is.Empty);
        }

        /// <summary>
        /// A request element names its Flow object by an id the requesting user writes, so an id pointing
        /// at an object the request module no longer offers is refused instead of followed (SEC-09).
        /// </summary>
        [Test]
        public async Task CreateFlowInFlowDb_RefusesSelectedFlowObjectHiddenFromTheRequestModule()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            apiConn.ExistingNetworkObjects.Add(new FlowNwObject { Id = 10, Name = "hidden-source", Hash = "src", ShowInRequestModule = false });
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            task.Elements.Single(element => element.Field == ElemFieldType.source.ToString()).FlowNetworkObjectId = 10;

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.False);
                Assert.That(apiConn.InsertedAccess, Is.Null);
                Assert.That(flowDbCreator.Refusals.Single().ReasonTextKey, Is.EqualTo("flow_creation_ineligible_flow_object"));
                Assert.That(flowDbCreator.Refusals.Single().RefusedValue, Is.EqualTo("hidden-source"));
            });
        }

        /// <summary>
        /// The same refusal applies to a retired Flow service object, so that an id stored before the
        /// object was withdrawn cannot bring it back into a flow (SEC-09).
        /// </summary>
        [Test]
        public async Task CreateFlowInFlowDb_RefusesSelectedRetiredFlowServiceObject()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            apiConn.ExistingServiceObjects.Add(new FlowSvcObject
            {
                Id = 20,
                Name = "retired-service",
                Hash = "svc",
                ShowInRequestModule = true,
                RemovedDate = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            });
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            task.Elements.Single(element => element.Field == ElemFieldType.service.ToString()).FlowServiceObjectId = 20;

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.False);
                Assert.That(apiConn.InsertedAccess, Is.Null);
                Assert.That(flowDbCreator.Refusals.Single().ReasonTextKey, Is.EqualTo("flow_creation_ineligible_flow_object"));
                Assert.That(flowDbCreator.Refusals.Single().RefusedValue, Is.EqualTo("retired-service"));
            });
        }

        /// <summary>
        /// A Flow group an administrator withdrew from the request module is refused as well, so a stored
        /// group id cannot re-attach it to a new flow (SEC-09).
        /// </summary>
        [Test]
        public async Task CreateFlowInFlowDb_RefusesSelectedFlowGroupHiddenFromTheRequestModule()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            apiConn.ExistingNetworkObjects.Add(new FlowNwObject { Id = 11, Hash = "dst-member", ShowInRequestModule = true });
            apiConn.ExistingNetworkGroups.Add(new FlowNwGroup
            {
                Id = 102,
                Name = "AR-Hidden",
                Hash = "dst-group",
                ShowInRequestModule = false,
                NwGroupMembers = [new FlowNwGroupMember { NwGroupId = 102, NwObjectId = 11 }]
            });
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "", 443);
            task.Elements.Single(element => element.Field == ElemFieldType.destination.ToString()).FlowNetworkGroupId = 102;

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.False);
                Assert.That(apiConn.InsertedAccess, Is.Null);
                Assert.That(flowDbCreator.Refusals.Single().ReasonTextKey, Is.EqualTo("flow_creation_ineligible_flow_object"));
                Assert.That(flowDbCreator.Refusals.Single().RefusedValue, Is.EqualTo("AR-Hidden"));
            });
        }

        /// <summary>
        /// A Flow group without a name, as synchronized without management names, is not offered either. The
        /// refusal names it by its id, because an empty name would not tell the user which group was refused.
        /// </summary>
        [Test]
        public async Task CreateFlowInFlowDb_RefusesSelectedUnnamedFlowGroupByItsId()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            apiConn.ExistingNetworkObjects.Add(new FlowNwObject { Id = 11, Hash = "dst-member", ShowInRequestModule = true });
            apiConn.ExistingNetworkGroups.Add(new FlowNwGroup
            {
                Id = 103,
                Name = "",
                Hash = "dst-group",
                State = FlowState.Implemented,
                ShowInRequestModule = true,
                NwGroupMembers = [new FlowNwGroupMember { NwGroupId = 103, NwObjectId = 11 }]
            });
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "", 443);
            task.Elements.Single(element => element.Field == ElemFieldType.destination.ToString()).FlowNetworkGroupId = 103;

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.False);
                Assert.That(apiConn.InsertedAccess, Is.Null);
                Assert.That(flowDbCreator.Refusals.Single().ReasonTextKey, Is.EqualTo("flow_creation_ineligible_flow_object"));
                Assert.That(flowDbCreator.Refusals.Single().RefusedValue, Is.EqualTo("#103"));
            });
        }

        /// <summary>
        /// The recheck of a group change names why its target group can no longer be changed: gone, no longer live
        /// with every failed condition, or renamed since the request was built.
        /// </summary>
        [Test]
        public void DescribeRefusedReplacementTarget_NamesTheReason()
        {
            FlowNwGroup hidden = new() { Id = 500, Name = "grp-app", State = FlowState.Implemented, ShowInRequestModule = false };
            FlowNwGroup unnamed = new() { Id = 501, Name = "", State = FlowState.Implemented, ShowInRequestModule = true };
            FlowSvcGroup renamed = new() { Id = 600, Name = "svc-new", State = FlowState.Implemented, ShowInRequestModule = true };

            Assert.Multiple(() =>
            {
                Assert.That(FlowDbCreator.DescribeRefusedReplacementTarget(null, "grp-app"), Is.EqualTo("it no longer exists"));
                Assert.That(FlowDbCreator.DescribeRefusedReplacementTarget(hidden, "grp-app"), Is.EqualTo("it is hidden from the request module"));
                Assert.That(FlowDbCreator.DescribeRefusedReplacementTarget(unnamed, "grp-app"), Is.EqualTo("it has no name"));
                Assert.That(FlowDbCreator.DescribeRefusedReplacementTarget(renamed, "svc-old"),
                    Is.EqualTo("its name changed from 'svc-old' to 'svc-new'"));
            });
        }

        /// <summary>
        /// The canonical any-IP-protocol service is attached by the flow creation itself, so an element
        /// already pointing at it stays resolvable; only user roles are kept away from it, by the Hasura
        /// permissions on request.reqelement (SEC-09).
        /// </summary>
        [Test]
        public async Task CreateFlowInFlowDb_ResolvesSelectedCanonicalAnyServiceObject()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            apiConn.ExistingServiceObjects.Add(new FlowSvcObject
            {
                Id = 20,
                Name = "ANY",
                Hash = "any-svc",
                ProtoId = GlobalConst.kAnyIpProtocolId,
                State = FlowState.Implemented,
                ShowInRequestModule = true
            });
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            task.Elements.Single(element => element.Field == ElemFieldType.service.ToString()).FlowServiceObjectId = 20;

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(flowDbCreator.Refusals, Is.Empty);
                Assert.That(((SvcRef)apiConn.InsertedAccess!.AccessServices!.Data.Single()).SvcObjId, Is.EqualTo(20));
            });
        }

        [Test]
        public async Task CreateFlowInFlowDb_ReusesExistingServiceGroup()
        {
            string memberHash = FlowHashGenerator.GenerateSvcObjectHash(6, 443, 443);
            string groupHash = FlowHashGenerator.GenerateGroupHash([memberHash]);
            FlowDbCreatorTestApiConn apiConn = new();
            apiConn.ExistingServiceObjects.Add(new FlowSvcObject { Id = 20, Hash = memberHash });
            apiConn.ExistingServiceGroups.Add(new FlowSvcGroup
            {
                Id = 55,
                Name = "SG-Test",
                Hash = groupHash,
                SvcGroupMembers = [new FlowSvcGroupMember { SvcGroupId = 55, SvcObjectId = 20 }]
            });
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask groupTask = CreateServiceGroupTask(20, "SG-Test", 443);

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, groupTask, WfObjectScopes.RequestTask, null, groupTask.TicketId);

            Assert.That(result, Is.True);
            Assert.That(apiConn.InsertedServiceGroups, Is.Empty);
            RequestElementFlowUpdate update = apiConn.UpdatedRequestElements.Single();
            Assert.That(update.FlowServiceObjectId, Is.EqualTo(20));
            Assert.That(update.FlowServiceGroupId, Is.EqualTo(55));
        }

        [TestCase("10.0.0.0/24", "10.0.0.0/32", "10.0.0.255/32")]
        [TestCase("10.0.0.0/31", "10.0.0.0/32", "10.0.0.1/32")]
        [TestCase("2001:db8::/126", "2001:db8::/128", "2001:db8::3/128")]
        public async Task CreateFlowInFlowDb_WidensNetworkEndpointToHostAddresses(string requestedIp, string expectedIpStart, string expectedIpEnd)
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, requestedIp, "10.0.1.1", 443);

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.That(result, Is.True);
            FlowNwObject inserted = apiConn.InsertedNetworkObjects.Single(nwObject => nwObject.IpStart == expectedIpStart);
            Assert.Multiple(() =>
            {
                Assert.That(inserted.IpEnd, Is.EqualTo(expectedIpEnd));
                Assert.That(inserted.Hash, Is.EqualTo(FlowHashGenerator.GenerateNwObjectHash(expectedIpStart, expectedIpEnd)));
            });
        }

        [Test]
        public async Task CreateFlowInFlowDb_WidensBothEndpointsOfARequestedNetworkRange()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            WfReqElement source = task.Elements.Single(element => element.Field == ElemFieldType.source.ToString());
            source.IpString = "10.0.0.0/24";
            source.IpEnd = "10.0.1.0/24";

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.That(result, Is.True);
            FlowNwObject inserted = apiConn.InsertedNetworkObjects.Single(nwObject => nwObject.IpStart == "10.0.0.0/32");
            Assert.That(inserted.IpEnd, Is.EqualTo("10.0.1.255/32"));
        }

        [TestCase("10.0.0.1", "10.0.0.1/32")]
        [TestCase("10.0.0.1/32", "10.0.0.1/32")]
        [TestCase("2001:db8::1", "2001:db8::1/128")]
        [TestCase("2001:db8::1/128", "2001:db8::1/128")]
        public async Task CreateFlowInFlowDb_StoresHostEndpointInCidrNotation(string requestedIp, string expectedIp)
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, requestedIp, "10.0.1.1", 443);

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.That(result, Is.True);
            FlowNwObject inserted = apiConn.InsertedNetworkObjects.Single(nwObject => nwObject.IpStart == expectedIp);
            Assert.Multiple(() =>
            {
                Assert.That(inserted.IpEnd, Is.EqualTo(expectedIp));
                Assert.That(inserted.Hash, Is.EqualTo(FlowHashGenerator.GenerateNwObjectHash(expectedIp, expectedIp)));
            });
        }

        /// <summary>
        /// The flow sync recalculates the hash of every flow object from the endpoints the cidr columns return, and
        /// reports two objects recalculating to one hash as a conflict it refuses to resolve. A request-created
        /// object must therefore carry the hash of its own stored endpoints, or it is inserted a second time by the
        /// import of the same address and stalls the flow sync for that management.
        /// </summary>
        [TestCase("10.0.0.1", "10.0.0.1")]
        [TestCase("10.0.0.0/24", "10.0.0.0/24")]
        [TestCase("2001:db8::1", "2001:db8::1")]
        public async Task CreateFlowInFlowDb_StoresHashMatchingTheHashRecalculatedFromTheStoredEndpoints(string requestedIpStart, string requestedIpEnd)
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "10.0.0.9", "10.0.1.1", 443);
            WfReqElement source = task.Elements.Single(element => element.Field == ElemFieldType.source.ToString());
            source.IpString = requestedIpStart;
            source.IpEnd = requestedIpEnd;

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.That(result, Is.True);
            FlowNwObject inserted = apiConn.InsertedNetworkObjects.Single(nwObject => nwObject.Id == apiConn.UpdatedRequestElements.Single(update => update.Id == source.Id).FlowNetworkObjectId);
            Assert.That(inserted.TryCalculateHash(), Is.EqualTo(inserted.Hash));
        }

        [Test]
        public async Task CreateFlowInFlowDb_ReusesNetworkObjectMatchingTheWidenedEndpoints()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            apiConn.ExistingNetworkObjects.Add(new FlowNwObject
            {
                Id = 77,
                IpStart = "10.0.0.0/32",
                IpEnd = "10.0.0.255/32",
                Hash = FlowHashGenerator.GenerateNwObjectHash("10.0.0.0/32", "10.0.0.255/32"),
                State = FlowState.Requested,
                ShowInRequestModule = true
            });
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "10.0.0.0/24", "10.0.1.1", 443);
            WfReqElement source = task.Elements.Single(element => element.Field == ElemFieldType.source.ToString());

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.That(result, Is.True);
            Assert.Multiple(() =>
            {
                Assert.That(apiConn.InsertedNetworkObjects.Select(nwObject => nwObject.IpStart), Does.Not.Contain("10.0.0.0/32"));
                Assert.That(apiConn.UpdatedRequestElements.Single(update => update.Id == source.Id).FlowNetworkObjectId, Is.EqualTo(77));
            });
        }

        /// <summary>
        /// The 9.4.7 upgrade rewrites the endpoints of a network object but leaves its hash for the next flow sync
        /// to repair. A request reaching the flow database in that window must reuse the rewritten object instead
        /// of inserting the same range again, because the repair refuses to resolve two objects on one range.
        /// </summary>
        [Test]
        public async Task CreateFlowInFlowDb_ReusesNetworkObjectOnTheSameRangeWithAnOutdatedHash()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            apiConn.ExistingNetworkObjects.Add(new FlowNwObject
            {
                Id = 88,
                IpStart = "10.0.0.0/32",
                IpEnd = "10.0.0.255/32",
                Hash = FlowHashGenerator.GenerateNwObjectHash("10.0.0.0/24", "10.0.0.0/24"),
                State = FlowState.Requested,
                ShowInRequestModule = true
            });
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "10.0.0.0/24", "10.0.1.1", 443);
            WfReqElement source = task.Elements.Single(element => element.Field == ElemFieldType.source.ToString());

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.That(result, Is.True);
            Assert.Multiple(() =>
            {
                Assert.That(apiConn.InsertedNetworkObjects.Select(nwObject => nwObject.IpStart), Does.Not.Contain("10.0.0.0/32"));
                Assert.That(apiConn.UpdatedRequestElements.Single(update => update.Id == source.Id).FlowNetworkObjectId, Is.EqualTo(88));
            });
        }

        [Test]
        public async Task CreateFlowInFlowDb_ReusesHostObjectStillCarryingItsMasklessHash()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            apiConn.ExistingNetworkObjects.Add(new FlowNwObject
            {
                Id = 89,
                IpStart = "10.0.0.1/32",
                IpEnd = "10.0.0.1/32",
                Hash = FlowHashGenerator.GenerateNwObjectHash("10.0.0.1", "10.0.0.1"),
                State = FlowState.Requested,
                ShowInRequestModule = true
            });
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            WfReqElement source = task.Elements.Single(element => element.Field == ElemFieldType.source.ToString());

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.That(result, Is.True);
            Assert.Multiple(() =>
            {
                Assert.That(apiConn.InsertedNetworkObjects.Select(nwObject => nwObject.IpStart), Does.Not.Contain("10.0.0.1/32"));
                Assert.That(apiConn.UpdatedRequestElements.Single(update => update.Id == source.Id).FlowNetworkObjectId, Is.EqualTo(89));
            });
        }

        [Test]
        public async Task CreateFlowInFlowDb_ReadsAnEndpointGivenInRangeNotation()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "10.0.0.1-10.0.0.5", "10.0.1.1", 443);

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.That(result, Is.True);
            FlowNwObject inserted = apiConn.InsertedNetworkObjects.Single(nwObject => nwObject.IpStart == "10.0.0.1/32");
            Assert.That(inserted.IpEnd, Is.EqualTo("10.0.0.5/32"));
        }

        [TestCase("not-an-ip", "10.0.0.5")]
        [TestCase("10.0.0.1", "not-an-ip")]
        [TestCase("10.0.0.1/33", "10.0.0.5")]
        public async Task CreateFlowInFlowDb_SkipsNetworkObjectWithUnreadableEndpoint(string requestedIpStart, string requestedIpEnd)
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "10.0.0.9", "10.0.1.1", 443);
            WfReqElement source = task.Elements.Single(element => element.Field == ElemFieldType.source.ToString());
            source.IpString = requestedIpStart;
            source.IpEnd = requestedIpEnd;

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.That(result, Is.False);
            Assert.Multiple(() =>
            {
                Assert.That(apiConn.InsertedNetworkObjects.Select(nwObject => nwObject.IpStart), Does.Not.Contain(requestedIpStart));
                Assert.That(apiConn.InsertedAccess, Is.Null);
                Assert.That(flowDbCreator.Refusals.Single().ReasonTextKey, Is.EqualTo("flow_creation_unreadable_address"));
            });
        }

        [TestCase("10.0.0.1", "2001:db8::1")]
        [TestCase("2001:db8::1", "10.0.0.1")]
        public async Task CreateFlowInFlowDb_SkipsNetworkObjectWithMixedAddressFamilies(string requestedIpStart, string requestedIpEnd)
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            WfReqElement source = task.Elements.Single(element => element.Field == ElemFieldType.source.ToString());
            source.IpString = requestedIpStart;
            source.IpEnd = requestedIpEnd;

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.That(result, Is.False);
            Assert.Multiple(() =>
            {
                Assert.That(apiConn.InsertedNetworkObjects.Select(nwObject => nwObject.IpStart), Does.Not.Contain(requestedIpStart));
                Assert.That(apiConn.InsertedAccess, Is.Null);
                Assert.That(flowDbCreator.Refusals.Select(refusal => refusal.ReasonTextKey), Is.EqualTo(new List<string> { "flow_creation_mixed_address_families" }));
            });
        }

        [Test]
        public async Task CreateFlowInFlowDb_CreatesNetworkObjectWithinOneAddressFamily()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            WfReqElement source = task.Elements.Single(element => element.Field == ElemFieldType.source.ToString());
            source.IpString = "2001:db8::1";
            source.IpEnd = "2001:db8::5";

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.That(result, Is.True);
            FlowNwObject inserted = apiConn.InsertedNetworkObjects.Single(nwObject => nwObject.IpStart == "2001:db8::1/128");
            Assert.That(inserted.IpEnd, Is.EqualTo("2001:db8::5/128"));
        }

        private static void SetSelectedObjectAndServiceIds(WfReqTask task, long sourceObjectId, long destinationObjectId, long serviceId)
        {
            WfReqElement source = task.Elements.Single(element => element.Field == ElemFieldType.source.ToString());
            source.NetworkId = sourceObjectId;
            source.IpString = "";
            source.IpEnd = "";
            WfReqElement destination = task.Elements.Single(element => element.Field == ElemFieldType.destination.ToString());
            destination.NetworkId = destinationObjectId;
            destination.IpString = "";
            destination.IpEnd = "";
            WfReqElement service = task.Elements.Single(element => element.Field == ElemFieldType.service.ToString());
            service.ServiceId = serviceId;
            service.ProtoId = null;
            service.Port = null;
            service.PortEnd = null;
        }

        [Test]
        public async Task CreateFlowInFlowDb_PersistsObjectCreateNetworkObjectAsRequested()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask objectTask = CreateObjectTask(30, WfTaskType.object_create, CreateNetworkElement(301, 30, ElemFieldType.source, "10.0.0.9"));

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, objectTask, WfObjectScopes.RequestTask, null, objectTask.TicketId);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(apiConn.InsertedNetworkObjects.Single().State, Is.EqualTo(FlowState.Requested));
                Assert.That(apiConn.UpdatedRequestElements.Single().Id, Is.EqualTo(301));
                Assert.That(apiConn.UpdatedRequestElements.Single().FlowNetworkObjectId, Is.EqualTo(apiConn.InsertedNetworkObjects.Single().Id));
                Assert.That(apiConn.UpdatedRequestElements.Single().FlowNetworkGroupId, Is.Null);
                Assert.That(apiConn.InsertedAccess, Is.Null);
                Assert.That(apiConn.UpdatedRequestTaskIds, Is.Empty);
            });
        }

        [Test]
        public async Task CreateFlowInFlowDb_PersistsObjectCreateServiceObjectAsRequested()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask objectTask = CreateObjectTask(31, WfTaskType.object_create, CreateServiceElement(311, 31, 8443));

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, objectTask, WfObjectScopes.RequestTask, null, objectTask.TicketId);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(apiConn.InsertedServiceObjects.Single().State, Is.EqualTo(FlowState.Requested));
                Assert.That(apiConn.UpdatedRequestElements.Single().Id, Is.EqualTo(311));
                Assert.That(apiConn.UpdatedRequestElements.Single().FlowServiceObjectId, Is.EqualTo(apiConn.InsertedServiceObjects.Single().Id));
                Assert.That(apiConn.InsertedAccess, Is.Null);
            });
        }

        [Test]
        public async Task CreateFlowInFlowDb_BindsObjectCreateToExistingFlowObjectOfTheSameValues()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            apiConn.ExistingNetworkObjects.Add(new FlowNwObject
            {
                Id = 10,
                Hash = FlowHashGenerator.GenerateNwObjectHash("10.0.0.1/32", "10.0.0.1/32"),
                State = FlowState.Implemented,
                ShowInRequestModule = true
            });
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask objectTask = CreateObjectTask(32, WfTaskType.object_create, CreateNetworkElement(321, 32, ElemFieldType.source, "10.0.0.1"));

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, objectTask, WfObjectScopes.RequestTask, null, objectTask.TicketId);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(apiConn.InsertedNetworkObjects, Is.Empty);
                Assert.That(apiConn.UpdatedRequestElements.Single().FlowNetworkObjectId, Is.EqualTo(10));
            });
        }

        [Test]
        public async Task CreateFlowInFlowDb_SkipsObjectModifyPayload()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqElement original = CreateNetworkElement(331, 33, ElemFieldType.source, "10.0.0.1");
            original.RequestAction = RequestAction.unchanged.ToString();
            WfReqElement requested = CreateNetworkElement(332, 33, ElemFieldType.source, "10.0.0.2");
            requested.RequestAction = RequestAction.modify.ToString();
            WfReqTask objectTask = CreateObjectTask(33, WfTaskType.object_modify, original, requested);

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, objectTask, WfObjectScopes.RequestTask, null, objectTask.TicketId);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.False);
                Assert.That(apiConn.InsertedNetworkObjects, Is.Empty);
                Assert.That(apiConn.InsertedAccess, Is.Null);
                Assert.That(apiConn.UpdatedRequestElements, Is.Empty);
            });
        }

        [Test]
        public async Task CreateFlowInFlowDb_TakesObjectCreateButNotObjectModifyFromTheTicket()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask createTask = CreateObjectTask(34, WfTaskType.object_create, CreateNetworkElement(341, 34, ElemFieldType.source, "10.0.0.9"));
            WfReqTask modifyTask = CreateObjectTask(35, WfTaskType.object_modify, CreateNetworkElement(351, 35, ElemFieldType.source, "10.0.0.8"));
            WfTicket ticket = new() { Id = 7, Tasks = [createTask, modifyTask] };

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, ticket, WfObjectScopes.Ticket, null, ticket.Id);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(apiConn.UpdatedRequestElements.Single().Id, Is.EqualTo(341));
            });
        }

        [Test]
        public async Task CreateFlowInFlowDb_RejectsObjectCreateWithoutExactlyOneObject()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask objectTask = CreateObjectTask(36, WfTaskType.object_create,
                CreateNetworkElement(361, 36, ElemFieldType.source, "10.0.0.1"), CreateServiceElement(362, 36, 443));

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, objectTask, WfObjectScopes.RequestTask, null, objectTask.TicketId);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.False);
                Assert.That(apiConn.InsertedNetworkObjects, Is.Empty);
                Assert.That(apiConn.InsertedServiceObjects, Is.Empty);
                Assert.That(apiConn.UpdatedRequestElements, Is.Empty);
            });
        }

        [Test]
        public async Task CreateFlowInFlowDb_PersistsObjectCreateTimeObjectAsRequested()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask objectTask = CreateObjectTask(37, WfTaskType.object_create, CreateTimeElement(371, 37, "maintenance"));

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, objectTask, WfObjectScopes.RequestTask, null, objectTask.TicketId);

            FlowTimeObject inserted = apiConn.InsertedTimeObjects.Single();
            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(inserted.Name, Is.EqualTo("maintenance"));
                Assert.That(inserted.State, Is.EqualTo(FlowState.Requested));
                Assert.That(inserted.StartTime, Is.EqualTo(kObjectTimeStart.ToUniversalTime()));
                Assert.That(inserted.EndTime, Is.EqualTo(kObjectTimeEnd.ToUniversalTime()));
                Assert.That(inserted.Hash, Is.EqualTo(FlowHashGenerator.GenerateTimeObjectHash(kObjectTimeStart.ToUniversalTime(), kObjectTimeEnd.ToUniversalTime())));
                Assert.That(apiConn.UpdatedRequestElementTimeObjectIds[371], Is.EqualTo(inserted.Id));
                Assert.That(apiConn.UpdatedRequestElements, Is.Empty);
                Assert.That(apiConn.InsertedAccess, Is.Null);
            });
        }

        [Test]
        public async Task CreateFlowInFlowDb_BindsObjectCreateTimeObjectToExistingFlowTimeObjectOfTheSameBounds()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            apiConn.ExistingTimeObjects.Add(new FlowTimeObject
            {
                Id = 20,
                Hash = FlowHashGenerator.GenerateTimeObjectHash(kObjectTimeStart.ToUniversalTime(), kObjectTimeEnd.ToUniversalTime()),
                State = FlowState.Implemented,
                ShowInRequestModule = true
            });
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask objectTask = CreateObjectTask(38, WfTaskType.object_create, CreateTimeElement(381, 38, "other_name"));

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, objectTask, WfObjectScopes.RequestTask, null, objectTask.TicketId);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(apiConn.InsertedTimeObjects, Is.Empty);
                Assert.That(apiConn.UpdatedRequestElementTimeObjectIds[381], Is.EqualTo(20));
            });
        }

        [Test]
        public async Task CreateFlowInFlowDb_RejectsObjectCreateWithTimeObjectAndNetworkObject()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask objectTask = CreateObjectTask(39, WfTaskType.object_create,
                CreateTimeElement(391, 39, "maintenance"), CreateNetworkElement(392, 39, ElemFieldType.source, "10.0.0.1"));

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, objectTask, WfObjectScopes.RequestTask, null, objectTask.TicketId);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.False);
                Assert.That(apiConn.InsertedTimeObjects, Is.Empty);
                Assert.That(apiConn.UpdatedRequestElementTimeObjectIds, Is.Empty);
            });
        }

        [Test]
        public void BuildFlowCreationPayloads_TakesTheTimeElementOfAnObjectTask()
        {
            WfReqTask objectTask = CreateObjectTask(40, WfTaskType.object_create, CreateTimeElement(401, 40, "maintenance"));

            FlowCreationPayload payload = FlowDbCreator.BuildFlowCreationPayloads(objectTask, WfObjectScopes.RequestTask, null, objectTask.TicketId).Single();
            FlowCreationPayload copy = new(payload);

            Assert.Multiple(() =>
            {
                Assert.That(payload.TimeObjects.Single().WorkflowElementId, Is.EqualTo(401));
                Assert.That(payload.TimeObjects.Single().Name, Is.EqualTo("maintenance"));
                Assert.That(payload.TimeObjects.Single().StartTime, Is.EqualTo(kObjectTimeStart));
                Assert.That(payload.Sources, Is.Empty);
                Assert.That(copy.TimeObjects, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public void BuildFlowCreationPayloads_DropsTargetBeginDateWhenTimeObjectsAreEndOnly()
        {
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            task.TargetBeginDate = new DateTime(2026, 6, 8, 0, 0, 0, DateTimeKind.Utc);
            task.TargetEndDate = new DateTime(2026, 7, 9, 23, 59, 0, DateTimeKind.Utc);

            FlowCreationPayload payload = FlowDbCreator.BuildFlowCreationPayloads(task, WfObjectScopes.RequestTask, null, null,
                new FlowTimeObjectSettings { EndOnly = true }).Single();

            Assert.Multiple(() =>
            {
                Assert.That(payload.TimeStart, Is.Null);
                Assert.That(payload.TimeEnd, Is.EqualTo(task.TargetEndDate));
                Assert.That(payload.TimeName, Is.EqualTo("< 2026-07-09 23:59:00"));
            });
        }

        // The editor ends a date-precision period at 23:59 of the last day on the installation clock
        [TestCase("Europe/Berlin", 2026, 7, 20, 21)]
        [TestCase("America/New_York", 2026, 7, 21, 3)]
        public void BuildFlowCreationPayloads_NamesAnEndOnlyDatePeriodAfterItsLastValidDay(string zoneId, int year, int month, int day, int utcHour)
        {
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            task.TargetEndDate = new DateTime(year, month, day, utcHour, 59, 0, DateTimeKind.Utc);
            FlowTimeObjectSettings settings = new()
            {
                Precision = FlowIntegrationTimePrecisionOptions.Date,
                EndOnly = true,
                NameZone = TimeZoneInfo.FindSystemTimeZoneById(zoneId)
            };

            FlowCreationPayload payload = FlowDbCreator.BuildFlowCreationPayloads(task, WfObjectScopes.RequestTask, null, null, settings).Single();

            Assert.Multiple(() =>
            {
                Assert.That(payload.TimeEnd, Is.EqualTo(task.TargetEndDate));
                Assert.That(payload.TimeName, Is.EqualTo("<= 2026-07-20"));
            });
        }

        [Test]
        public void BuildFlowCreationPayloads_DropsStartOfObjectTaskTimeElementWhenTimeObjectsAreEndOnly()
        {
            WfReqTask objectTask = CreateObjectTask(41, WfTaskType.object_create, CreateTimeElement(411, 41, "maintenance"));

            FlowTimeSnapshot snapshot = FlowDbCreator.BuildFlowCreationPayloads(objectTask, WfObjectScopes.RequestTask, null,
                objectTask.TicketId, new FlowTimeObjectSettings { EndOnly = true }).Single().TimeObjects.Single();

            Assert.Multiple(() =>
            {
                Assert.That(snapshot.StartTime, Is.Null);
                Assert.That(snapshot.EndTime, Is.EqualTo(kObjectTimeEnd));
                Assert.That(snapshot.Name, Is.EqualTo("maintenance"));
            });
        }

        [Test]
        public async Task CreateFlowInFlowDb_CreatesEndOnlyTimeObjectFromTargetDates()
        {
            DateTime targetEnd = new(2026, 7, 9, 23, 59, 0, DateTimeKind.Utc);
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn, new FlowTimeObjectSettings { EndOnly = true });
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            task.TargetBeginDate = new DateTime(2026, 6, 8, 0, 0, 0, DateTimeKind.Utc);
            task.TargetEndDate = targetEnd;

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            FlowTimeObject insertedTimeObject = apiConn.InsertedTimeObjects.Single();
            TimeRef timeRef = (TimeRef)apiConn.InsertedAccess!.AccessTimeObjects!.Data.Single();
            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(insertedTimeObject.StartTime, Is.Null);
                Assert.That(insertedTimeObject.EndTime, Is.EqualTo(targetEnd));
                Assert.That(insertedTimeObject.Name, Is.EqualTo("< 2026-07-09 23:59:00"));
                Assert.That(insertedTimeObject.Hash, Is.EqualTo(FlowHashGenerator.GenerateTimeObjectHash(null, targetEnd)));
                Assert.That(timeRef.TimeObjId, Is.EqualTo(insertedTimeObject.Id));
                Assert.That(flowDbCreator.Refusals, Is.Empty);
            });
        }

        [Test]
        public async Task CreateFlowInFlowDb_PersistsEndOnlyObjectCreateTimeObject()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn, new FlowTimeObjectSettings { EndOnly = true });
            WfReqTask objectTask = CreateObjectTask(42, WfTaskType.object_create, CreateTimeElement(421, 42, "maintenance"));

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, objectTask, WfObjectScopes.RequestTask, null, objectTask.TicketId);

            FlowTimeObject inserted = apiConn.InsertedTimeObjects.Single();
            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(inserted.StartTime, Is.Null);
                Assert.That(inserted.EndTime, Is.EqualTo(kObjectTimeEnd.ToUniversalTime()));
                Assert.That(inserted.Hash, Is.EqualTo(FlowHashGenerator.GenerateTimeObjectHash(null, kObjectTimeEnd.ToUniversalTime())));
                Assert.That(apiConn.UpdatedRequestElementTimeObjectIds[421], Is.EqualTo(inserted.Id));
            });
        }

        [Test]
        public async Task CreateFlowInFlowDb_RefusesStartOnlyTargetDatesWhenTimeObjectsAreEndOnly()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn, new FlowTimeObjectSettings { EndOnly = true });
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            task.Title = "start only access";
            task.TargetBeginDate = new DateTime(2026, 6, 8, 0, 0, 0, DateTimeKind.Utc);

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.False);
                Assert.That(flowDbCreator.Refusals.Single().ReasonTextKey, Is.EqualTo("flow_creation_time_object_end_required"));
                Assert.That(flowDbCreator.Refusals.Single().RefusedValue, Is.EqualTo("start only access"));
                Assert.That(apiConn.QueriedManagementIds, Is.Empty);
                Assert.That(apiConn.InsertedAccess, Is.Null);
                Assert.That(apiConn.InsertedTimeObjects, Is.Empty);
                Assert.That(apiConn.UpdatedRequestTaskIds, Is.Empty);
            });
        }

        [Test]
        public async Task CreateFlowInFlowDb_RefusesWholeTicketWithStartOnlyTimeElementWhenTimeObjectsAreEndOnly()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn, new FlowTimeObjectSettings { EndOnly = true });
            WfReqElement startOnlyElement = CreateTimeElement(431, 43, "open end");
            startOnlyElement.EndTime = null;
            WfTicket ticket = new()
            {
                Id = 7,
                Tasks =
                [
                    CreateObjectTask(43, WfTaskType.object_create, startOnlyElement),
                    CreateAccessTask(44, "10.0.0.1", "10.0.1.1", 443)
                ]
            };

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, ticket, WfObjectScopes.Ticket, null, ticket.Id);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.False);
                Assert.That(flowDbCreator.Refusals.Single().ReasonTextKey, Is.EqualTo("flow_creation_time_object_end_required"));
                Assert.That(flowDbCreator.Refusals.Single().RefusedValue, Is.EqualTo("open end"));
                Assert.That(apiConn.InsertedTimeObjects, Is.Empty);
                Assert.That(apiConn.InsertedAccess, Is.Null);
                Assert.That(apiConn.UpdatedRequestElementTimeObjectIds, Is.Empty);
            });
        }

        [Test]
        public async Task CreateFlowInFlowDb_ChecksEndOnlyBoundsAfterSynchronizingTheReferencedTimeObject()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn, new FlowTimeObjectSettings { EndOnly = true });
            WfReqTask accessTask = CreateStartOnlyAccessTaskReferencing(44, 43);
            WfReqTask objectTask = CreateObjectTask(43, WfTaskType.object_create, CreateTimeElement(431, 43, "maintenance"));
            WfTicket ticket = new() { Id = 7, Tasks = [accessTask, objectTask] };

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, ticket, WfObjectScopes.Ticket, null, ticket.Id);

            FlowTimeObject insertedTimeObject = apiConn.InsertedTimeObjects.Single();
            TimeRef timeRef = (TimeRef)apiConn.InsertedAccess!.AccessTimeObjects!.Data.Single();
            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(flowDbCreator.Refusals, Is.Empty);
                Assert.That(insertedTimeObject.StartTime, Is.Null);
                Assert.That(insertedTimeObject.EndTime, Is.EqualTo(kObjectTimeEnd.ToUniversalTime()));
                Assert.That(timeRef.TimeObjId, Is.EqualTo(insertedTimeObject.Id));
                Assert.That(apiConn.UpdatedRequestTaskIds, Is.EqualTo(new List<long> { 44 }));
            });
        }

        [Test]
        public async Task CreateFlowInFlowDb_RefusesStartOnlyBoundsTakenOverFromAReferencedObjectModifyTimeElement()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn, new FlowTimeObjectSettings { EndOnly = true });
            WfReqTask accessTask = CreateStartOnlyAccessTaskReferencing(44, 43);
            accessTask.TargetEndDate = kObjectTimeEnd;
            accessTask.Elements.Single(element => element.Field == ElemFieldType.time.ToString()).EndTime = kObjectTimeEnd;
            WfReqElement startOnlyElement = CreateTimeElement(431, 43, "open end");
            startOnlyElement.EndTime = null;
            WfReqTask objectTask = CreateObjectTask(43, WfTaskType.object_modify, startOnlyElement);
            WfTicket ticket = new() { Id = 7, Tasks = [accessTask, objectTask] };

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, ticket, WfObjectScopes.Ticket, null, ticket.Id);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.False);
                Assert.That(flowDbCreator.Refusals.Select(refusal => refusal.ReasonTextKey),
                    Has.All.EqualTo("flow_creation_time_object_end_required"));
                Assert.That(flowDbCreator.Refusals, Is.Not.Empty);
                Assert.That(apiConn.InsertedTimeObjects, Is.Empty);
                Assert.That(apiConn.InsertedAccess, Is.Null);
                Assert.That(apiConn.UpdatedRequestTaskIds, Is.Empty);
            });
        }

        [Test]
        public async Task CreateFlowInFlowDb_IgnoresStartOnlyDatesOfNonFlowTicketTasksWhenTimeObjectsAreEndOnly()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn, new FlowTimeObjectSettings { EndOnly = true });
            WfReqTask nonFlowTask = new()
            {
                Id = 45,
                TicketId = 7,
                TaskType = WfTaskType.new_interface.ToString(),
                TargetBeginDate = new DateTime(2026, 6, 8, 0, 0, 0, DateTimeKind.Utc)
            };
            WfTicket ticket = new() { Id = 7, Tasks = [nonFlowTask, CreateAccessTask(46, "10.0.0.1", "10.0.1.1", 443)] };

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, ticket, WfObjectScopes.Ticket, null, ticket.Id);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(flowDbCreator.Refusals, Is.Empty);
                Assert.That(apiConn.UpdatedRequestTaskIds, Is.EqualTo(new List<long> { 46 }));
            });
        }

        [Test]
        public async Task CreateFlowInFlowDb_AcceptsUnboundedAccessWhenTimeObjectsAreEndOnly()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn, new FlowTimeObjectSettings { EndOnly = true });
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(flowDbCreator.Refusals, Is.Empty);
                Assert.That(apiConn.InsertedTimeObjects, Is.Empty);
                Assert.That(apiConn.InsertedAccess, Is.Not.Null);
            });
        }

        [Test]
        public async Task CreateFlowInFlowDb_KeepsStartOnlyTargetDatesWhenTimeObjectsHaveStartAndEnd()
        {
            DateTime targetBegin = new(2026, 6, 8, 0, 0, 0, DateTimeKind.Utc);
            FlowDbCreatorTestApiConn apiConn = new();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask task = CreateAccessTask(11, "10.0.0.1", "10.0.1.1", 443);
            task.TargetBeginDate = targetBegin;

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, task, WfObjectScopes.RequestTask, null, task.TicketId);

            FlowTimeObject insertedTimeObject = apiConn.InsertedTimeObjects.Single();
            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(flowDbCreator.Refusals, Is.Empty);
                Assert.That(insertedTimeObject.StartTime, Is.EqualTo(targetBegin));
                Assert.That(insertedTimeObject.EndTime, Is.Null);
            });
        }

        private static WfReqElement CreateTimeElement(long elementId, long taskId, string name)
        {
            return new()
            {
                Id = elementId,
                TaskId = taskId,
                Field = ElemFieldType.time.ToString(),
                RequestAction = RequestAction.create.ToString(),
                Name = name,
                StartTime = kObjectTimeStart,
                EndTime = kObjectTimeEnd
            };
        }

        [Test]
        public async Task CreateFlowInFlowDb_GroupModifyStoresAccessVersionsWithNewNetworkGroup()
        {
            FlowDbCreatorTestApiConn apiConn = CreateGroupReplacementApiConn();
            apiConn.ExistingAccesses.Add(CreateAccessUsingNetworkGroup(70, kReplacedNetworkGroupId, FlowState.Implemented, null));
            apiConn.ExistingAccesses.Add(CreateAccessUsingNetworkGroup(71, kReplacedNetworkGroupId, FlowState.Removed, DateTime.UtcNow));
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask groupTask = CreateNetworkGroupModifyTask(30, kReplacedNetworkGroupId, (10, RequestAction.unchanged), (11, RequestAction.create));

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, groupTask, WfObjectScopes.RequestTask, null, groupTask.TicketId);

            FlowNwGroup newGroup = apiConn.InsertedNetworkGroups.Single();
            FlowAccessInsert version = apiConn.InsertedAccesses.Single();
            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(newGroup.Name, Is.EqualTo("AR-Test"));
                Assert.That(newGroup.NwGroupMembers.Select(member => member.NwObjectId), Is.EquivalentTo(new long[] { 10, 11 }));
                Assert.That(version.State, Is.EqualTo(FlowState.Requested));
                Assert.That(version.OwnerId, Is.EqualTo(5));
                Assert.That(version.AllowsTraffic, Is.True);
                Assert.That(version.AccessSources!.Data.Cast<NwRef>().Select(member => member.NwObjId), Is.EquivalentTo(new long[] { 13, 10, 11 }));
                Assert.That(version.AccessSourceGroups!.Data.Cast<NwGroupRef>().Select(member => member.NwGroupId), Is.EqualTo(new[] { newGroup.Id }));
                Assert.That(version.AccessDestinations!.Data.Cast<NwRef>().Select(member => member.NwObjId), Is.EqualTo(new long[] { 12 }));
                Assert.That(version.AccessServices!.Data.Cast<SvcRef>().Select(member => member.SvcObjId), Is.EqualTo(new long[] { 20 }));
                Assert.That(version.AccessHash, Is.EqualTo(FlowHashGenerator.GenerateAccessHash(
                    [NwHash("10.0.0.9"), NwHash("10.0.0.1"), NwHash("10.0.0.2")], [NwHash("10.0.1.1")], [SvcHash(443)], [], true)));
                Assert.That(apiConn.HiddenNetworkGroupIds, Is.EqualTo(new[] { kReplacedNetworkGroupId }));
            });
        }

        [Test]
        public async Task CreateFlowInFlowDb_GroupModifyLetsSameTicketAccessUseNewNetworkGroup()
        {
            FlowDbCreatorTestApiConn apiConn = CreateGroupReplacementApiConn();
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask accessTask = CreateAccessTask(40, "", "10.0.1.1", 443);
            WfReqElement source = accessTask.Elements.Single(element => element.Field == ElemFieldType.source.ToString());
            source.IpString = null;
            source.IpEnd = null;
            source.FlowNetworkGroupId = kReplacedNetworkGroupId;
            WfTicket ticket = new()
            {
                Id = 7,
                Tasks = [CreateNetworkGroupModifyTask(30, kReplacedNetworkGroupId, (10, RequestAction.unchanged), (11, RequestAction.create)), accessTask]
            };

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, ticket, WfObjectScopes.Ticket, null, ticket.Id);

            long newGroupId = apiConn.InsertedNetworkGroups.Single().Id;
            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(apiConn.InsertedAccess!.AccessSourceGroups!.Data.Cast<NwGroupRef>().Single().NwGroupId, Is.EqualTo(newGroupId));
                Assert.That(apiConn.InsertedAccess.AccessSources!.Data.Cast<NwRef>().Select(member => member.NwObjId), Is.EquivalentTo(new long[] { 10, 11 }));
                Assert.That(apiConn.UpdatedRequestElements.Single(update => update.Id == source.Id).FlowNetworkGroupId, Is.EqualTo(newGroupId));
                Assert.That(apiConn.HiddenNetworkGroupIds, Is.EqualTo(new[] { kReplacedNetworkGroupId }));
            });
        }

        [Test]
        public async Task CreateFlowInFlowDb_GroupModifyStoresAccessVersionsWithNewServiceGroup()
        {
            FlowDbCreatorTestApiConn apiConn = CreateGroupReplacementApiConn();
            apiConn.ExistingAccesses.Add(new FlowAccess
            {
                Id = 75,
                Hash = "access-75",
                OwnerId = 5,
                State = FlowState.Implemented,
                Sources = [new FlowAccessSource { AccessId = 75, NwObjectId = 13 }],
                Destinations = [new FlowAccessDestination { AccessId = 75, NwObjectId = 12 }],
                Services = [new FlowAccessService { AccessId = 75, SvcObjectId = 20 }],
                ServiceGroups = [new FlowAccessServiceGroup { AccessId = 75, SvcGroupId = kReplacedServiceGroupId }]
            });
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask groupTask = CreateServiceGroupModifyTask(31, kReplacedServiceGroupId, (20, RequestAction.unchanged), (21, RequestAction.create));

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, groupTask, WfObjectScopes.RequestTask, null, groupTask.TicketId);

            FlowSvcGroup newGroup = apiConn.InsertedServiceGroups.Single();
            FlowAccessInsert version = apiConn.InsertedAccesses.Single();
            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(version.AccessServiceGroups!.Data.Cast<SvcGroupRef>().Single().SvcGroupId, Is.EqualTo(newGroup.Id));
                Assert.That(version.AccessServices!.Data.Cast<SvcRef>().Select(member => member.SvcObjId), Is.EquivalentTo(new long[] { 20, 21 }));
                Assert.That(version.AccessSources!.Data.Cast<NwRef>().Single().NwObjId, Is.EqualTo(13));
                Assert.That(version.AccessSourceGroups!.Data, Is.Empty);
                Assert.That(apiConn.HiddenServiceGroupIds, Is.EqualTo(new[] { kReplacedServiceGroupId }));
                Assert.That(apiConn.HiddenNetworkGroupIds, Is.Empty);
            });
        }

        [Test]
        public async Task CreateFlowInFlowDb_GroupModifyLeadingToSameGroupReplacesNothing()
        {
            FlowDbCreatorTestApiConn apiConn = CreateGroupReplacementApiConn();
            apiConn.ExistingAccesses.Add(CreateAccessUsingNetworkGroup(70, kReplacedNetworkGroupId, FlowState.Implemented, null));
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask groupTask = CreateNetworkGroupModifyTask(30, kReplacedNetworkGroupId, (10, RequestAction.unchanged), (11, RequestAction.delete));

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, groupTask, WfObjectScopes.RequestTask, null, groupTask.TicketId);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(apiConn.InsertedNetworkGroups, Is.Empty);
                Assert.That(apiConn.InsertedAccesses, Is.Empty);
                Assert.That(apiConn.HiddenNetworkGroupIds, Is.Empty);
            });
        }

        [TestCase(FlowState.Implemented, false, FlowState.Implemented)]
        [TestCase(FlowState.Removed, true, FlowState.Requested)]
        public async Task CreateFlowInFlowDb_GroupModifyUndoingAChangeOffersTheEarlierGroupAgain(string earlierState, bool earlierRemoved, string restoredState)
        {
            FlowDbCreatorTestApiConn apiConn = CreateGroupReplacementApiConn();
            apiConn.ExistingNetworkGroups.Add(CreateNetworkGroup(kEarlierNetworkGroupId, "AR-Test", earlierState, earlierRemoved ? DateTime.UtcNow : null, false, 10, 11));
            apiConn.ExistingAccesses.Add(CreateAccessUsingNetworkGroup(70, kReplacedNetworkGroupId, FlowState.Implemented, null));
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask groupTask = CreateNetworkGroupModifyTask(30, kReplacedNetworkGroupId, (10, RequestAction.unchanged), (11, RequestAction.create));

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, groupTask, WfObjectScopes.RequestTask, null, groupTask.TicketId);

            FlowAccessInsert version = apiConn.InsertedAccesses.Single();
            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(apiConn.InsertedNetworkGroups, Is.Empty);
                Assert.That(apiConn.RestoredNetworkGroups, Is.EqualTo(new[] { (kEarlierNetworkGroupId, restoredState) }));
                Assert.That(version.AccessSourceGroups!.Data.Cast<NwGroupRef>().Single().NwGroupId, Is.EqualTo(kEarlierNetworkGroupId));
                Assert.That(apiConn.HiddenNetworkGroupIds, Is.EqualTo(new[] { kReplacedNetworkGroupId }));
                Assert.That(flowDbCreator.Refusals, Is.Empty);
            });
        }

        [Test]
        public async Task CreateFlowInFlowDb_GroupModifyUsesOfferedGroupOfSameNameWithoutRestoring()
        {
            FlowDbCreatorTestApiConn apiConn = CreateGroupReplacementApiConn();
            apiConn.ExistingNetworkGroups.Add(CreateNetworkGroup(kEarlierNetworkGroupId, "ar-test", FlowState.Requested, null, true, 10, 11));
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask groupTask = CreateNetworkGroupModifyTask(30, kReplacedNetworkGroupId, (10, RequestAction.unchanged), (11, RequestAction.create));

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, groupTask, WfObjectScopes.RequestTask, null, groupTask.TicketId);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(apiConn.InsertedNetworkGroups, Is.Empty);
                Assert.That(apiConn.RestoredNetworkGroups, Is.Empty);
                Assert.That(apiConn.HiddenNetworkGroupIds, Is.EqualTo(new[] { kReplacedNetworkGroupId }));
            });
        }

        [Test]
        public async Task CreateFlowInFlowDb_GroupModifyMatchingGroupOfOtherNameIsRefused()
        {
            FlowDbCreatorTestApiConn apiConn = CreateGroupReplacementApiConn();
            apiConn.ExistingNetworkGroups.Add(CreateNetworkGroup(kEarlierNetworkGroupId, "Other", FlowState.Implemented, null, true, 10, 11));
            apiConn.ExistingAccesses.Add(CreateAccessUsingNetworkGroup(70, kReplacedNetworkGroupId, FlowState.Implemented, null));
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask groupTask = CreateNetworkGroupModifyTask(30, kReplacedNetworkGroupId, (10, RequestAction.unchanged), (11, RequestAction.create));

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, groupTask, WfObjectScopes.RequestTask, null, groupTask.TicketId);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.False);
                Assert.That(apiConn.InsertedNetworkGroups, Is.Empty);
                Assert.That(apiConn.InsertedAccesses, Is.Empty);
                Assert.That(apiConn.RestoredNetworkGroups, Is.Empty);
                Assert.That(apiConn.HiddenNetworkGroupIds, Is.Empty);
                Assert.That(apiConn.UpdatedRequestElements, Is.Empty);
                Assert.That(flowDbCreator.Refusals.Single().ReasonTextKey, Is.EqualTo("flow_creation_group_matches_other_group"));
                Assert.That(flowDbCreator.Refusals.Single().RefusedValue, Is.EqualTo("AR-Test = Other"));
            });
        }

        /// <summary>
        /// A Flow group imported without a management name has no name: a change that leads to its members is refused
        /// like one that leads to a group of another name, instead of failing.
        /// </summary>
        [TestCase(null)]
        [TestCase("")]
        [TestCase("  ")]
        public async Task CreateFlowInFlowDb_GroupModifyMatchingGroupWithoutNameIsRefused(string? matchingGroupName)
        {
            FlowDbCreatorTestApiConn apiConn = CreateGroupReplacementApiConn();
            FlowNwGroup unnamedGroup = CreateNetworkGroup(kEarlierNetworkGroupId, "", FlowState.Implemented, null, true, 10, 11);
            unnamedGroup.Name = matchingGroupName!;
            apiConn.ExistingNetworkGroups.Add(unnamedGroup);
            apiConn.ExistingAccesses.Add(CreateAccessUsingNetworkGroup(70, kReplacedNetworkGroupId, FlowState.Implemented, null));
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask groupTask = CreateNetworkGroupModifyTask(30, kReplacedNetworkGroupId, (10, RequestAction.unchanged), (11, RequestAction.create));

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, groupTask, WfObjectScopes.RequestTask, null, groupTask.TicketId);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.False);
                Assert.That(apiConn.InsertedNetworkGroups, Is.Empty);
                Assert.That(apiConn.InsertedAccesses, Is.Empty);
                Assert.That(apiConn.RestoredNetworkGroups, Is.Empty);
                Assert.That(apiConn.HiddenNetworkGroupIds, Is.Empty);
                Assert.That(flowDbCreator.Refusals.Single().ReasonTextKey, Is.EqualTo("flow_creation_group_matches_other_group"));
                Assert.That(flowDbCreator.Refusals.Single().RefusedValue, Is.EqualTo($"AR-Test = #{kEarlierNetworkGroupId}"));
            });
        }

        [Test]
        public async Task CreateFlowInFlowDb_ServiceGroupModifyUndoingAChangeOffersTheEarlierGroupAgain()
        {
            FlowDbCreatorTestApiConn apiConn = CreateGroupReplacementApiConn();
            apiConn.ExistingServiceGroups.Add(new FlowSvcGroup
            {
                Id = kEarlierServiceGroupId,
                Name = "SG-Test",
                Hash = FlowHashGenerator.GenerateGroupHash([SvcHash(443), SvcHash(8443)]),
                State = FlowState.Implemented,
                ShowInRequestModule = false,
                SvcGroupMembers = [new FlowSvcGroupMember { SvcGroupId = kEarlierServiceGroupId, SvcObjectId = 20 },
                    new FlowSvcGroupMember { SvcGroupId = kEarlierServiceGroupId, SvcObjectId = 21 }]
            });
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask groupTask = CreateServiceGroupModifyTask(31, kReplacedServiceGroupId, (20, RequestAction.unchanged), (21, RequestAction.create));

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, groupTask, WfObjectScopes.RequestTask, null, groupTask.TicketId);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(apiConn.InsertedServiceGroups, Is.Empty);
                Assert.That(apiConn.RestoredServiceGroups, Is.EqualTo(new[] { (kEarlierServiceGroupId, FlowState.Implemented) }));
                Assert.That(apiConn.HiddenServiceGroupIds, Is.EqualTo(new[] { kReplacedServiceGroupId }));
            });
        }

        [Test]
        public async Task CreateFlowInFlowDb_ServiceGroupModifyMatchingGroupOfOtherNameIsRefused()
        {
            FlowDbCreatorTestApiConn apiConn = CreateGroupReplacementApiConn();
            apiConn.ExistingServiceGroups.Add(new FlowSvcGroup
            {
                Id = kEarlierServiceGroupId,
                Name = "Other",
                Hash = FlowHashGenerator.GenerateGroupHash([SvcHash(443), SvcHash(8443)]),
                State = FlowState.Implemented,
                ShowInRequestModule = true,
                SvcGroupMembers = [new FlowSvcGroupMember { SvcGroupId = kEarlierServiceGroupId, SvcObjectId = 20 },
                    new FlowSvcGroupMember { SvcGroupId = kEarlierServiceGroupId, SvcObjectId = 21 }]
            });
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask groupTask = CreateServiceGroupModifyTask(31, kReplacedServiceGroupId, (20, RequestAction.unchanged), (21, RequestAction.create));

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, groupTask, WfObjectScopes.RequestTask, null, groupTask.TicketId);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.False);
                Assert.That(apiConn.RestoredServiceGroups, Is.Empty);
                Assert.That(apiConn.HiddenServiceGroupIds, Is.Empty);
                Assert.That(flowDbCreator.Refusals.Single().RefusedValue, Is.EqualTo("SG-Test = Other"));
            });
        }

        [Test]
        public async Task CreateFlowInFlowDb_ServiceGroupModifyMatchingGroupWithoutNameIsRefused()
        {
            FlowDbCreatorTestApiConn apiConn = CreateGroupReplacementApiConn();
            apiConn.ExistingServiceGroups.Add(new FlowSvcGroup
            {
                Id = kEarlierServiceGroupId,
                Name = null!,
                Hash = FlowHashGenerator.GenerateGroupHash([SvcHash(443), SvcHash(8443)]),
                State = FlowState.Implemented,
                ShowInRequestModule = true,
                SvcGroupMembers = [new FlowSvcGroupMember { SvcGroupId = kEarlierServiceGroupId, SvcObjectId = 20 },
                    new FlowSvcGroupMember { SvcGroupId = kEarlierServiceGroupId, SvcObjectId = 21 }]
            });
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask groupTask = CreateServiceGroupModifyTask(31, kReplacedServiceGroupId, (20, RequestAction.unchanged), (21, RequestAction.create));

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, groupTask, WfObjectScopes.RequestTask, null, groupTask.TicketId);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.False);
                Assert.That(apiConn.RestoredServiceGroups, Is.Empty);
                Assert.That(apiConn.HiddenServiceGroupIds, Is.Empty);
                Assert.That(flowDbCreator.Refusals.Single().RefusedValue, Is.EqualTo($"SG-Test = #{kEarlierServiceGroupId}"));
            });
        }

        /// <summary>
        /// Pins the known limitation of issue #6005: an object the access uses directly and through the changed group
        /// is dropped from the new version when the change removes it from the group.
        /// </summary>
        [Test]
        public async Task CreateFlowInFlowDb_GroupModifyDropsDirectObjectRemovedFromGroup()
        {
            FlowDbCreatorTestApiConn apiConn = CreateGroupReplacementApiConn();
            FlowNwGroup replacedGroup = apiConn.ExistingNetworkGroups.Single(group => group.Id == kReplacedNetworkGroupId);
            replacedGroup.Hash = FlowHashGenerator.GenerateGroupHash([NwHash("10.0.0.1"), NwHash("10.0.0.9")]);
            replacedGroup.NwGroupMembers.Add(new FlowNwGroupMember { NwGroupId = kReplacedNetworkGroupId, NwObjectId = 13 });
            apiConn.ExistingAccesses.Add(CreateAccessUsingNetworkGroup(70, kReplacedNetworkGroupId, FlowState.Implemented, null));
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask groupTask = CreateNetworkGroupModifyTask(30, kReplacedNetworkGroupId, (10, RequestAction.unchanged), (13, RequestAction.delete));

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, groupTask, WfObjectScopes.RequestTask, null, groupTask.TicketId);

            FlowAccessInsert version = apiConn.InsertedAccesses.Single();
            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(version.AccessSources!.Data.Cast<NwRef>().Select(member => member.NwObjId), Is.EqualTo(new long[] { 10 }));
            });
        }

        /// <summary>
        /// The new version of access 70 (sources 13, 10, 11) has the hash of a stored access that cannot stand for it,
        /// because it is removed or denied, has another owner, or does not use the new group: the change is refused before
        /// anything is stored, so the old group stays offered.
        /// </summary>
        [TestCase(FlowState.Removed, true, 5)]
        [TestCase(FlowState.Denied, false, 5)]
        [TestCase(FlowState.Implemented, false, 6)]
        [TestCase(FlowState.Requested, false, 5)]
        public async Task CreateFlowInFlowDb_GroupModifyWhoseAccessVersionHashIsTakenIsRefused(string state, bool removed, int ownerId)
        {
            FlowDbCreatorTestApiConn apiConn = CreateGroupReplacementApiConn();
            apiConn.ExistingAccesses.Add(CreateAccessUsingNetworkGroup(70, kReplacedNetworkGroupId, FlowState.Implemented, null));
            FlowAccess matchingAccess = CreateAccessWithNetworkVersionContent(80, state, removed ? DateTime.UtcNow : null);
            matchingAccess.OwnerId = ownerId;
            apiConn.ExistingAccesses.Add(matchingAccess);
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask groupTask = CreateNetworkGroupModifyTask(30, kReplacedNetworkGroupId, (10, RequestAction.unchanged), (11, RequestAction.create));

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, groupTask, WfObjectScopes.RequestTask, null, groupTask.TicketId);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.False);
                Assert.That(apiConn.InsertedNetworkGroups, Is.Empty);
                Assert.That(apiConn.InsertedAccesses, Is.Empty);
                Assert.That(apiConn.HiddenNetworkGroupIds, Is.Empty);
                Assert.That(apiConn.UpdatedRequestElements, Is.Empty);
                Assert.That(flowDbCreator.Refusals.Single().ReasonTextKey, Is.EqualTo("flow_creation_group_access_version_refused"));
                Assert.That(flowDbCreator.Refusals.Single().RefusedValue, Is.EqualTo("AR-Test: #70 = #80"));
            });
        }

        /// <summary>
        /// A change that brings back the members of an offered group of the same name finds the stored access with the
        /// hash of its version unusable, because that access is removed: nothing is restored, stored or hidden.
        /// </summary>
        [Test]
        public async Task CreateFlowInFlowDb_GroupModifyToExistingGroupWhoseAccessVersionIsRemovedIsRefused()
        {
            FlowDbCreatorTestApiConn apiConn = CreateGroupReplacementApiConn();
            apiConn.ExistingNetworkGroups.Add(CreateNetworkGroup(kEarlierNetworkGroupId, "AR-Test", FlowState.Removed, DateTime.UtcNow, false, 10, 11));
            apiConn.ExistingAccesses.Add(CreateAccessUsingNetworkGroup(70, kReplacedNetworkGroupId, FlowState.Implemented, null));
            FlowAccess earlierAccess = CreateAccessWithNetworkVersionContent(80, FlowState.Removed, DateTime.UtcNow);
            earlierAccess.SourceGroups = [new FlowAccessSourceGroup { AccessId = 80, NwGroupId = kEarlierNetworkGroupId }];
            apiConn.ExistingAccesses.Add(earlierAccess);
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask groupTask = CreateNetworkGroupModifyTask(30, kReplacedNetworkGroupId, (10, RequestAction.unchanged), (11, RequestAction.create));

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, groupTask, WfObjectScopes.RequestTask, null, groupTask.TicketId);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.False);
                Assert.That(apiConn.RestoredNetworkGroups, Is.Empty);
                Assert.That(apiConn.InsertedAccesses, Is.Empty);
                Assert.That(apiConn.HiddenNetworkGroupIds, Is.Empty);
                Assert.That(flowDbCreator.Refusals.Single().RefusedValue, Is.EqualTo("AR-Test: #70 = #80"));
            });
        }

        /// <summary>
        /// A live access of the same owner that already uses the new group with the content of the version is the version:
        /// nothing new is stored, and the old group is hidden.
        /// </summary>
        [Test]
        public async Task CreateFlowInFlowDb_GroupModifyAcceptsLiveAccessVersionUsingTheNewGroup()
        {
            FlowDbCreatorTestApiConn apiConn = CreateGroupReplacementApiConn();
            apiConn.ExistingNetworkGroups.Add(CreateNetworkGroup(kEarlierNetworkGroupId, "AR-Test", FlowState.Requested, null, true, 10, 11));
            apiConn.ExistingAccesses.Add(CreateAccessUsingNetworkGroup(70, kReplacedNetworkGroupId, FlowState.Implemented, null));
            FlowAccess existingVersion = CreateAccessWithNetworkVersionContent(80, FlowState.Requested, null);
            existingVersion.SourceGroups = [new FlowAccessSourceGroup { AccessId = 80, NwGroupId = kEarlierNetworkGroupId }];
            apiConn.ExistingAccesses.Add(existingVersion);
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask groupTask = CreateNetworkGroupModifyTask(30, kReplacedNetworkGroupId, (10, RequestAction.unchanged), (11, RequestAction.create));

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, groupTask, WfObjectScopes.RequestTask, null, groupTask.TicketId);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(apiConn.InsertedAccesses, Is.Empty);
                Assert.That(apiConn.HiddenNetworkGroupIds, Is.EqualTo(new[] { kReplacedNetworkGroupId }));
                Assert.That(flowDbCreator.Refusals, Is.Empty);
            });
        }

        /// <summary>
        /// Two live accesses whose versions have the same content: one version is stored when both have the same owner,
        /// the change is refused when the owners differ, because one version cannot stand for both. The group changes
        /// from 10 and 12 to 10 and 11, access 70 uses 13 directly, access 71 uses 13 and 11 directly.
        /// </summary>
        [TestCase(5, true)]
        [TestCase(6, false)]
        public async Task CreateFlowInFlowDb_GroupModifyWithAccessesLeadingToTheSameVersion(int secondOwnerId, bool accepted)
        {
            FlowDbCreatorTestApiConn apiConn = CreateGroupReplacementApiConn();
            FlowNwGroup replacedGroup = apiConn.ExistingNetworkGroups.Single(group => group.Id == kReplacedNetworkGroupId);
            replacedGroup.Hash = FlowHashGenerator.GenerateGroupHash([NwHash("10.0.0.1"), NwHash("10.0.1.1")]);
            replacedGroup.NwGroupMembers.Add(new FlowNwGroupMember { NwGroupId = kReplacedNetworkGroupId, NwObjectId = 12 });
            FlowAccess firstAccess = CreateAccessUsingNetworkGroup(70, kReplacedNetworkGroupId, FlowState.Implemented, null);
            firstAccess.Sources!.Add(new FlowAccessSource { AccessId = 70, NwObjectId = 12 });
            FlowAccess secondAccess = CreateAccessUsingNetworkGroup(71, kReplacedNetworkGroupId, FlowState.Implemented, null);
            secondAccess.Sources!.Add(new FlowAccessSource { AccessId = 71, NwObjectId = 12 });
            secondAccess.Sources.Add(new FlowAccessSource { AccessId = 71, NwObjectId = 11 });
            secondAccess.OwnerId = secondOwnerId;
            apiConn.ExistingAccesses.AddRange([firstAccess, secondAccess]);
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask groupTask = CreateNetworkGroupModifyTask(30, kReplacedNetworkGroupId,
                (10, RequestAction.unchanged), (12, RequestAction.delete), (11, RequestAction.create));

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, groupTask, WfObjectScopes.RequestTask, null, groupTask.TicketId);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.EqualTo(accepted));
                Assert.That(apiConn.InsertedAccesses, Has.Count.EqualTo(accepted ? 1 : 0));
                List<long> expectedHiddenGroupIds = accepted ? [kReplacedNetworkGroupId] : [];
                List<string> expectedRefusedValues = accepted ? [] : ["AR-Test: #71 = #70"];
                Assert.That(apiConn.HiddenNetworkGroupIds, Is.EqualTo(expectedHiddenGroupIds));
                Assert.That(flowDbCreator.Refusals.Select(refusal => refusal.RefusedValue), Is.EqualTo(expectedRefusedValues));
            });
        }

        /// <summary>
        /// Access 71 already uses 11 directly, so the change that adds 11 to its group leaves its content, and so its
        /// hash, unchanged: no version with the new group can be stored next to it, and the change is refused instead of
        /// hiding the group the access still uses.
        /// </summary>
        [Test]
        public async Task CreateFlowInFlowDb_GroupModifyNotChangingTheContentOfAnAccessIsRefused()
        {
            FlowDbCreatorTestApiConn apiConn = CreateGroupReplacementApiConn();
            FlowAccess access = CreateAccessUsingNetworkGroup(71, kReplacedNetworkGroupId, FlowState.Implemented, null);
            access.Hash = FlowHashGenerator.GenerateAccessHash([NwHash("10.0.0.9"), NwHash("10.0.0.1"), NwHash("10.0.0.2")], [NwHash("10.0.1.1")], [SvcHash(443)], [], true);
            access.Sources!.Add(new FlowAccessSource { AccessId = 71, NwObjectId = 11 });
            apiConn.ExistingAccesses.Add(access);
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask groupTask = CreateNetworkGroupModifyTask(30, kReplacedNetworkGroupId, (10, RequestAction.unchanged), (11, RequestAction.create));

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, groupTask, WfObjectScopes.RequestTask, null, groupTask.TicketId);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.False);
                Assert.That(apiConn.InsertedNetworkGroups, Is.Empty);
                Assert.That(apiConn.HiddenNetworkGroupIds, Is.Empty);
                Assert.That(flowDbCreator.Refusals.Single().RefusedValue, Is.EqualTo("AR-Test: #71 = #71"));
            });
        }

        /// <summary>
        /// The version of an access whose time object has no usable hash cannot be hashed: the change is refused instead
        /// of hiding the old group without a version of that access.
        /// </summary>
        [Test]
        public async Task CreateFlowInFlowDb_GroupModifyWithUnhashableAccessVersionIsRefused()
        {
            FlowDbCreatorTestApiConn apiConn = CreateGroupReplacementApiConn();
            apiConn.ExistingTimeObjects.Add(new FlowTimeObject { Id = 90, Name = "broken", Hash = " ", State = FlowState.Implemented });
            FlowAccess access = CreateAccessUsingNetworkGroup(70, kReplacedNetworkGroupId, FlowState.Implemented, null);
            access.TimeObjects = [new FlowAccessTimeObject { AccessId = 70, TimeObjectId = 90 }];
            apiConn.ExistingAccesses.Add(access);
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask groupTask = CreateNetworkGroupModifyTask(30, kReplacedNetworkGroupId, (10, RequestAction.unchanged), (11, RequestAction.create));

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, groupTask, WfObjectScopes.RequestTask, null, groupTask.TicketId);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.False);
                Assert.That(apiConn.InsertedNetworkGroups, Is.Empty);
                Assert.That(apiConn.HiddenNetworkGroupIds, Is.Empty);
                Assert.That(flowDbCreator.Refusals.Single().RefusedValue, Is.EqualTo("AR-Test: #70"));
            });
        }

        /// <summary>
        /// The service group variant: a removed access holds the hash of the version of access 75 (service 20 and 21).
        /// </summary>
        [Test]
        public async Task CreateFlowInFlowDb_ServiceGroupModifyWhoseAccessVersionHashIsTakenIsRefused()
        {
            FlowDbCreatorTestApiConn apiConn = CreateGroupReplacementApiConn();
            apiConn.ExistingAccesses.Add(new FlowAccess
            {
                Id = 75,
                Hash = "access-75",
                OwnerId = 5,
                State = FlowState.Implemented,
                Sources = [new FlowAccessSource { AccessId = 75, NwObjectId = 13 }],
                Destinations = [new FlowAccessDestination { AccessId = 75, NwObjectId = 12 }],
                Services = [new FlowAccessService { AccessId = 75, SvcObjectId = 20 }],
                ServiceGroups = [new FlowAccessServiceGroup { AccessId = 75, SvcGroupId = kReplacedServiceGroupId }]
            });
            apiConn.ExistingAccesses.Add(new FlowAccess
            {
                Id = 85,
                Hash = FlowHashGenerator.GenerateAccessHash([NwHash("10.0.0.9")], [NwHash("10.0.1.1")], [SvcHash(443), SvcHash(8443)], [], true),
                OwnerId = 5,
                State = FlowState.Removed,
                RemovedDate = DateTime.UtcNow,
                Sources = [new FlowAccessSource { AccessId = 85, NwObjectId = 13 }],
                Destinations = [new FlowAccessDestination { AccessId = 85, NwObjectId = 12 }],
                Services = [new FlowAccessService { AccessId = 85, SvcObjectId = 20 }, new FlowAccessService { AccessId = 85, SvcObjectId = 21 }]
            });
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask groupTask = CreateServiceGroupModifyTask(31, kReplacedServiceGroupId, (20, RequestAction.unchanged), (21, RequestAction.create));

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, groupTask, WfObjectScopes.RequestTask, null, groupTask.TicketId);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.False);
                Assert.That(apiConn.InsertedServiceGroups, Is.Empty);
                Assert.That(apiConn.InsertedAccesses, Is.Empty);
                Assert.That(apiConn.HiddenServiceGroupIds, Is.Empty);
                Assert.That(flowDbCreator.Refusals.Single().ReasonTextKey, Is.EqualTo("flow_creation_group_access_version_refused"));
                Assert.That(flowDbCreator.Refusals.Single().RefusedValue, Is.EqualTo("SG-Test: #75 = #85"));
            });
        }

        /// <summary>
        /// One ticket changes the source group 55 (adds 11) and the destination group 57 (adds 13) of access 70: the access
        /// gets one version that uses both new groups, instead of one version per change that keeps the other old group.
        /// </summary>
        [Test]
        public async Task CreateFlowInFlowDb_GroupModifiesOfOneAccessLeadToOneVersionWithAllNewGroups()
        {
            FlowDbCreatorTestApiConn apiConn = CreateGroupReplacementApiConn();
            apiConn.ExistingNetworkGroups.Add(new FlowNwGroup
            {
                Id = kSecondNetworkGroupId,
                Name = "AR-Other",
                Hash = FlowHashGenerator.GenerateGroupHash([NwHash("10.0.1.1")]),
                State = FlowState.Implemented,
                ShowInRequestModule = true,
                NwGroupMembers = [new FlowNwGroupMember { NwGroupId = kSecondNetworkGroupId, NwObjectId = 12 }]
            });
            FlowAccess access = CreateAccessUsingNetworkGroup(70, kReplacedNetworkGroupId, FlowState.Implemented, null);
            access.DestinationGroups = [new FlowAccessDestinationGroup { AccessId = 70, NwGroupId = kSecondNetworkGroupId }];
            apiConn.ExistingAccesses.Add(access);
            FlowDbCreator flowDbCreator = new(apiConn);
            WfReqTask secondGroupTask = CreateGroupModifyTask(32, kSecondNetworkGroupId, "AR-Other",
            [
                new WfReqElement { Id = 321, TaskId = 32, Field = ElemFieldType.source.ToString(), FlowNetworkObjectId = 12, RequestAction = RequestAction.unchanged.ToString() },
                new WfReqElement { Id = 322, TaskId = 32, Field = ElemFieldType.source.ToString(), FlowNetworkObjectId = 13, RequestAction = RequestAction.create.ToString() }
            ]);
            WfTicket ticket = new()
            {
                Id = 7,
                Tasks = [CreateNetworkGroupModifyTask(30, kReplacedNetworkGroupId, (10, RequestAction.unchanged), (11, RequestAction.create)), secondGroupTask]
            };

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, ticket, WfObjectScopes.Ticket, null, ticket.Id);

            long newSourceGroupId = apiConn.InsertedNetworkGroups.Single(group => group.Name == "AR-Test").Id;
            long newDestinationGroupId = apiConn.InsertedNetworkGroups.Single(group => group.Name == "AR-Other").Id;
            FlowAccessInsert version = apiConn.InsertedAccesses.Single();
            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(version.AccessSourceGroups!.Data.Cast<NwGroupRef>().Select(member => member.NwGroupId), Is.EqualTo(new[] { newSourceGroupId }));
                Assert.That(version.AccessSources!.Data.Cast<NwRef>().Select(member => member.NwObjId), Is.EquivalentTo(new long[] { 13, 10, 11 }));
                Assert.That(version.AccessDestinationGroups!.Data.Cast<NwGroupRef>().Select(member => member.NwGroupId), Is.EqualTo(new[] { newDestinationGroupId }));
                Assert.That(version.AccessDestinations!.Data.Cast<NwRef>().Select(member => member.NwObjId), Is.EquivalentTo(new long[] { 12, 13 }));
                Assert.That(apiConn.HiddenNetworkGroupIds, Is.EquivalentTo(new[] { kReplacedNetworkGroupId, kSecondNetworkGroupId }));
                Assert.That(flowDbCreator.Refusals, Is.Empty);
            });
        }

        /// <summary>
        /// One ticket changes the network group 55 (adds 11) and the service group 65 (adds 21) of one access: one version
        /// uses both new groups.
        /// </summary>
        [Test]
        public async Task CreateFlowInFlowDb_NetworkAndServiceGroupModifiesOfOneAccessLeadToOneVersion()
        {
            FlowDbCreatorTestApiConn apiConn = CreateGroupReplacementApiConn();
            FlowAccess access = CreateAccessUsingNetworkGroup(70, kReplacedNetworkGroupId, FlowState.Implemented, null);
            access.ServiceGroups = [new FlowAccessServiceGroup { AccessId = 70, SvcGroupId = kReplacedServiceGroupId }];
            apiConn.ExistingAccesses.Add(access);
            FlowDbCreator flowDbCreator = new(apiConn);
            WfTicket ticket = new()
            {
                Id = 7,
                Tasks =
                [
                    CreateNetworkGroupModifyTask(30, kReplacedNetworkGroupId, (10, RequestAction.unchanged), (11, RequestAction.create)),
                    CreateServiceGroupModifyTask(31, kReplacedServiceGroupId, (20, RequestAction.unchanged), (21, RequestAction.create))
                ]
            };

            bool? result = await flowDbCreator.CreateFlowInFlowDb(new WfStateAction { Name = "Create flow" }, ticket, WfObjectScopes.Ticket, null, ticket.Id);

            FlowAccessInsert version = apiConn.InsertedAccesses.Single();
            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(version.AccessSourceGroups!.Data.Cast<NwGroupRef>().Single().NwGroupId, Is.EqualTo(apiConn.InsertedNetworkGroups.Single().Id));
                Assert.That(version.AccessServiceGroups!.Data.Cast<SvcGroupRef>().Single().SvcGroupId, Is.EqualTo(apiConn.InsertedServiceGroups.Single().Id));
                Assert.That(version.AccessServices!.Data.Cast<SvcRef>().Select(member => member.SvcObjId), Is.EquivalentTo(new long[] { 20, 21 }));
                Assert.That(version.AccessHash, Is.EqualTo(FlowHashGenerator.GenerateAccessHash(
                    [NwHash("10.0.0.9"), NwHash("10.0.0.1"), NwHash("10.0.0.2")], [NwHash("10.0.1.1")], [SvcHash(443), SvcHash(8443)], [], true)));
                Assert.That(apiConn.HiddenNetworkGroupIds, Is.EqualTo(new[] { kReplacedNetworkGroupId }));
                Assert.That(apiConn.HiddenServiceGroupIds, Is.EqualTo(new[] { kReplacedServiceGroupId }));
            });
        }

        /// <summary>Each invocation sees the previous task's saved links, as it would after reloading the ticket.</summary>
        [TestCase(false, false)]
        [TestCase(false, true)]
        [TestCase(true, false)]
        [TestCase(true, true)]
        public async Task SplitGroupChangeContinuesAcrossRequestTasks(bool service, bool removeFirst)
        {
            FlowDbCreatorTestApiConn api = CreateGroupReplacementApiConn();
            WfReqTask change = service
                ? CreateServiceGroupModifyTask(30, kReplacedServiceGroupId, (21, RequestAction.create), (20, RequestAction.delete))
                : CreateNetworkGroupModifyTask(30, kReplacedNetworkGroupId, (11, RequestAction.create), (10, RequestAction.delete));
            WfReqTask rule = CreateAccessTask(40, "10.0.0.9", "10.0.1.1", 443);
            WfReqElement reference = rule.Elements.Single(e => e.Field == (service ? ElemFieldType.service : ElemFieldType.destination).ToString());
            reference.FlowNetworkGroupId = service ? null : kReplacedNetworkGroupId;
            reference.FlowServiceGroupId = service ? kReplacedServiceGroupId : null;
            CreateRequestTaskSortConfig config = new() { GroupModifyAddPriority = removeFirst ? 5 : 1, GroupModifyRemovePriority = removeFirst ? 1 : 5 };
            List<WfReqTask> tasks = CreateRequestTaskSorter.OrderForSave([change, rule], true, config);
            foreach (WfReqTask task in tasks)
            {
                task.Id = 30 + task.TaskNumber;
                task.TicketId = 7;
                int index = 0;
                foreach (WfReqElement element in task.Elements)
                {
                    element.Id = task.Id * 10 + ++index;
                    element.TaskId = task.Id;
                }
            }
            api.SavedTicket = new WfTicket { Id = 7, Tasks = tasks };
            Assert.That(await RunRequestTask(api, tasks[0]), Is.True);
            SaveGroupLinks(api, tasks[0]);

            Assert.That(await RunRequestTask(api, tasks[1]), Is.True);
            Assert.That(await RunRequestTask(api, tasks[2]), Is.True);
            long groupId = service ? api.InsertedServiceGroups.Single().Id : api.InsertedNetworkGroups.Single().Id;
            FlowAccessInsert access = api.InsertedAccesses.Single();
            long? linkedId = service ? access.AccessServiceGroups!.Data.Cast<SvcGroupRef>().Single().SvcGroupId
                : access.AccessDestinationGroups!.Data.Cast<NwGroupRef>().Single().NwGroupId;
            Assert.Multiple(() =>
            {
                Assert.That(linkedId, Is.EqualTo(groupId));
                Assert.That(api.HiddenNetworkGroupIds.Count + api.HiddenServiceGroupIds.Count, Is.EqualTo(1));
                Assert.That(api.UpdatedRequestTaskIds, Is.EqualTo(new[] { tasks[1].Id }));
                Assert.That(api.UpdatedRequestElements.Count(e => (service ? e.FlowServiceGroupId : e.FlowNetworkGroupId) == groupId), Is.EqualTo(3));
                Assert.That(api.RestoredNetworkGroups, Is.Empty);
                Assert.That(api.RestoredServiceGroups, Is.Empty);
            });
        }

        /// <summary>Incomplete, stale or unrelated links cannot authorize another modification.</summary>
        [TestCase("other-ticket")]
        [TestCase("other-target")]
        [TestCase("other-name")]
        [TestCase("mixed-kinds")]
        [TestCase("partial")]
        [TestCase("different-members")]
        [TestCase("hidden")]
        [TestCase("retired-original")]
        [TestCase("conflicting-links")]
        [TestCase("different-result")]
        public async Task SplitGroupChangeRequiresVerifiedReplacement(string mismatch)
        {
            FlowDbCreatorTestApiConn api = CreateGroupReplacementApiConn();
            FlowNwGroup original = api.ExistingNetworkGroups.Single();
            original.ShowInRequestModule = false;
            FlowNwGroup replacement = CreateNetworkGroup(56, original.Name, FlowState.Requested, null, true, 10, 11);
            api.ExistingNetworkGroups.Add(replacement);
            WfReqTask sibling = CreateNetworkGroupModifyTask(30, original.Id, (10, RequestAction.unchanged), (11, RequestAction.create));
            foreach (WfReqElement element in sibling.Elements)
            {
                element.FlowNetworkGroupId = replacement.Id;
            }
            WfReqTask task = CreateNetworkGroupModifyTask(31, original.Id, (10, RequestAction.unchanged), (11, RequestAction.unchanged));
            api.SavedTicket = new WfTicket { Id = 7, Tasks = [sibling, task] };
            switch (mismatch)
            {
                case "other-ticket": sibling.TicketId++; break;
                case "other-target": sibling.SetAddInfo(AdditionalInfoKeys.GroupId, "57"); break;
                case "other-name": replacement.Name = "other"; break;
                case "mixed-kinds": sibling.Elements[1].Field = ElemFieldType.service.ToString(); break;
                case "partial": sibling.Elements[1].FlowNetworkGroupId = null; break;
                case "different-members": sibling.Elements[1].FlowNetworkObjectId = 12; break;
                case "hidden": replacement.ShowInRequestModule = false; break;
                case "retired-original": original.RemovedDate = DateTime.UtcNow; break;
                case "conflicting-links": sibling.Elements[1].FlowNetworkGroupId = 57; break;
                case "different-result": task.Elements[1].FlowNetworkObjectId = 12; break;
            }

            Assert.That(await RunRequestTask(api, task), Is.False);
            AssertNoGroupWrites(api);
        }

        /// <summary>Two valid but different replacements must be rejected regardless of task order.</summary>
        [TestCase(false)]
        [TestCase(true)]
        public async Task SplitGroupChangeRejectsAmbiguousReplacements(bool reverseOrder)
        {
            FlowDbCreatorTestApiConn api = CreateGroupReplacementApiConn();
            FlowNwGroup original = api.ExistingNetworkGroups.Single();
            original.ShowInRequestModule = false;
            api.ExistingNetworkGroups.Add(CreateNetworkGroup(56, original.Name, FlowState.Requested, null, true, 10, 11));
            api.ExistingNetworkGroups.Add(CreateNetworkGroup(57, original.Name, FlowState.Requested, null, true, 11));
            WfReqTask first = CreateNetworkGroupModifyTask(30, original.Id, (10, RequestAction.unchanged), (11, RequestAction.create));
            first.Elements[0].FlowNetworkGroupId = 56;
            first.Elements[1].FlowNetworkGroupId = 56;
            WfReqTask second = CreateNetworkGroupModifyTask(31, original.Id, (11, RequestAction.create));
            second.Elements[0].FlowNetworkGroupId = 57;
            WfReqTask task = CreateNetworkGroupModifyTask(32, original.Id, (10, RequestAction.unchanged), (11, RequestAction.unchanged));
            api.SavedTicket = new WfTicket { Id = 7, Tasks = reverseOrder ? [second, first, task] : [first, second, task] };

            Assert.That(await RunRequestTask(api, task), Is.False);
            AssertNoGroupWrites(api);
        }

        /// <summary>A later rule must still pass access ownership and group-link checks before any writes.</summary>
        [Test]
        public async Task ContinuedRuleRejectsConflictingAccess()
        {
            FlowDbCreatorTestApiConn api = CreateGroupReplacementApiConn();
            WfTicket ticket = CreateGroupChangeWithRule();
            api.SavedTicket = ticket;
            Assert.That(await RunRequestTask(api, ticket.Tasks[0]), Is.True);
            SaveGroupLinks(api, ticket.Tasks[0]);
            FlowAccess conflict = CreateAccessWithNetworkVersionContent(80, FlowState.Implemented, null);
            conflict.OwnerId = 6;
            conflict.SourceGroups = [new FlowAccessSourceGroup { AccessId = 80, NwGroupId = api.InsertedNetworkGroups.Single().Id }];
            api.ExistingAccesses.Add(conflict);
            api.UpdatedRequestElements.Clear();
            FlowDbCreator creator = new(api);
            bool? result = await creator.CreateFlowInFlowDb(new WfStateAction(), ticket.Tasks[1], WfObjectScopes.RequestTask, null, ticket.Id);

            Assert.That(result, Is.False);
            Assert.That(creator.Refusals.Single().ReasonTextKey, Is.EqualTo("flow_creation_group_access_version_refused"));
            Assert.That(api.UpdatedRequestElements, Is.Empty);
            Assert.That(api.UpdatedRequestTaskIds, Is.Empty);
            Assert.That(api.InsertedAccesses, Is.Empty);
        }

        /// <summary>Run each task with a fresh creator, as the workflow action does.</summary>
        private static Task<bool?> RunRequestTask(FlowDbCreatorTestApiConn api, WfReqTask task)
        {
            return new FlowDbCreator(api).CreateFlowInFlowDb(new WfStateAction(), task, WfObjectScopes.RequestTask, null, task.TicketId);
        }

        /// <summary>Carry the simulated catalog inserts and element updates forward to the next action.</summary>
        private static void SaveGroupLinks(FlowDbCreatorTestApiConn api, WfReqTask task)
        {
            api.ExistingNetworkGroups.AddRange(api.InsertedNetworkGroups);
            api.ExistingServiceGroups.AddRange(api.InsertedServiceGroups);
            foreach (RequestElementFlowUpdate update in api.UpdatedRequestElements)
            {
                WfReqElement element = task.Elements.Single(e => e.Id == update.Id);
                element.FlowNetworkGroupId = update.FlowNetworkGroupId;
                element.FlowServiceGroupId = update.FlowServiceGroupId;
                element.FlowNetworkObjectId = update.FlowNetworkObjectId;
                element.FlowServiceObjectId = update.FlowServiceObjectId;
            }
        }

        /// <summary>Recheck the original group at execution, even if the request was valid when saved.</summary>
        [TestCase(false, "hidden")]
        [TestCase(true, "hidden")]
        [TestCase(false, "removed")]
        [TestCase(true, "removed")]
        [TestCase(false, "denied")]
        [TestCase(true, "renamed")]
        [TestCase(false, "unnamed")]
        [TestCase(true, "missing")]
        [TestCase(false, "missing")]
        public async Task GroupModifyRefusesStaleTargetBeforeWrites(bool service, string change)
        {
            FlowDbCreatorTestApiConn api = CreateGroupReplacementApiConn();
            FlowGroup target = service ? api.ExistingServiceGroups.Single() : api.ExistingNetworkGroups.Single();
            WfReqTask task = service
                ? CreateServiceGroupModifyTask(31, target.Id, (20, RequestAction.unchanged), (21, RequestAction.create))
                : CreateNetworkGroupModifyTask(30, target.Id, (10, RequestAction.unchanged), (11, RequestAction.create));
            switch (change)
            {
                case "hidden": target.ShowInRequestModule = false; break;
                case "removed": target.RemovedDate = DateTime.UtcNow; break;
                case "denied": target.State = FlowState.Denied; break;
                case "renamed": target.Name = "changed"; break;
                case "unnamed": target.Name = null!; break;
                case "missing": target.Id++; break;
            }
            FlowDbCreator creator = new(api);
            bool? result = await creator.CreateFlowInFlowDb(new WfStateAction(), task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.That(result, Is.False);
            Assert.That(creator.Refusals.Single().ReasonTextKey, Is.EqualTo("flow_creation_ineligible_flow_object"));
            AssertNoGroupWrites(api);
        }

        /// <summary>Only the final combination of all replacements must be representable.</summary>
        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(true, true)]
        public async Task GroupModifyChecksFinalVersionBeforeWritingEitherGroup(bool serviceFirst, bool finalCollision)
        {
            FlowDbCreatorTestApiConn api = CreateGroupReplacementApiConn();
            FlowAccess access = CreateAccessUsingNetworkGroup(70, kReplacedNetworkGroupId, FlowState.Implemented, null);
            access.ServiceGroups = [new FlowAccessServiceGroup { AccessId = 70, SvcGroupId = kReplacedServiceGroupId }];
            FlowAccess conflict = CreateAccessWithNetworkVersionContent(80, FlowState.Removed, DateTime.UtcNow);
            if (finalCollision)
            {
                conflict.Services!.Add(new FlowAccessService { AccessId = 80, SvcObjectId = 21 });
                conflict.Hash = FlowHashGenerator.GenerateAccessHash(
                    [NwHash("10.0.0.9"), NwHash("10.0.0.1"), NwHash("10.0.0.2")], [NwHash("10.0.1.1")], [SvcHash(443), SvcHash(8443)], [], true);
            }
            api.ExistingAccesses.AddRange([access, conflict]);
            WfReqTask network = CreateNetworkGroupModifyTask(30, kReplacedNetworkGroupId, (10, RequestAction.unchanged), (11, RequestAction.create));
            WfReqTask service = CreateServiceGroupModifyTask(31, kReplacedServiceGroupId, (20, RequestAction.unchanged), (21, RequestAction.create));
            WfTicket ticket = new() { Id = 7, Tasks = serviceFirst ? [service, network] : [network, service] };
            FlowDbCreator creator = new(api);

            bool? result = await creator.CreateFlowInFlowDb(new WfStateAction(), ticket, WfObjectScopes.Ticket, null, ticket.Id);

            Assert.That(result, Is.EqualTo(!finalCollision));
            if (finalCollision)
            {
                Assert.That(creator.Refusals.Single().ReasonTextKey, Is.EqualTo("flow_creation_group_access_version_refused"));
                AssertNoGroupWrites(api);
                return;
            }
            FlowAccessInsert version = api.InsertedAccesses.Single();
            Assert.That(version.AccessSourceGroups!.Data.Cast<NwGroupRef>().Single().NwGroupId, Is.EqualTo(api.InsertedNetworkGroups.Single().Id));
            Assert.That(version.AccessServiceGroups!.Data.Cast<SvcGroupRef>().Single().SvcGroupId, Is.EqualTo(api.InsertedServiceGroups.Single().Id));
            Assert.That(api.HiddenNetworkGroupIds.Single(), Is.EqualTo(kReplacedNetworkGroupId));
            Assert.That(api.HiddenServiceGroupIds.Single(), Is.EqualTo(kReplacedServiceGroupId));
        }

        /// <summary>A same-ticket rule must match the replacement's owner, lifecycle and exact group links.</summary>
        [TestCase(FlowState.Removed, 5, true, false)]
        [TestCase(FlowState.Denied, 5, true, false)]
        [TestCase(FlowState.Implemented, 6, true, false)]
        [TestCase(FlowState.Implemented, 5, false, false)]
        [TestCase(FlowState.Implemented, 5, true, true)]
        public async Task GroupModifyChecksSameTicketRuleBeforeRestoringGroup(string state, int ownerId, bool linked, bool accepted)
        {
            FlowDbCreatorTestApiConn api = CreateGroupReplacementApiConn();
            api.ExistingNetworkGroups.Add(CreateNetworkGroup(kEarlierNetworkGroupId, "AR-Test", FlowState.Implemented, null, false, 10, 11));
            FlowAccess matching = CreateAccessWithNetworkVersionContent(80, state, state == FlowState.Removed ? DateTime.UtcNow : null);
            matching.OwnerId = ownerId;
            if (linked)
            {
                matching.SourceGroups = [new FlowAccessSourceGroup { AccessId = 80, NwGroupId = kEarlierNetworkGroupId }];
            }
            api.ExistingAccesses.Add(matching);
            WfTicket ticket = CreateGroupChangeWithRule();
            FlowDbCreator creator = new(api);

            bool? result = await creator.CreateFlowInFlowDb(new WfStateAction(), ticket, WfObjectScopes.Ticket, null, ticket.Id);

            Assert.That(result, Is.EqualTo(accepted));
            if (!accepted)
            {
                Assert.That(creator.Refusals.Single().ReasonTextKey, Is.EqualTo("flow_creation_group_access_version_refused"));
                AssertNoGroupWrites(api);
                return;
            }
            Assert.That(api.InsertedAccesses, Is.Empty);
            Assert.That(api.UpdatedRequestTaskIds.Single(), Is.EqualTo(40));
            Assert.That(api.RestoredNetworkGroups.Single().Id, Is.EqualTo(kEarlierNetworkGroupId));
            Assert.That(api.HiddenNetworkGroupIds.Single(), Is.EqualTo(kReplacedNetworkGroupId));
        }

        /// <summary>Rules and replacement versions must agree even when neither has been inserted yet.</summary>
        [TestCase(5, true)]
        [TestCase(6, false)]
        public async Task GroupModifyChecksSameTicketRuleAgainstPlannedVersion(int owner, bool accepted)
        {
            FlowDbCreatorTestApiConn api = CreateGroupReplacementApiConn();
            FlowAccess access = CreateAccessUsingNetworkGroup(70, kReplacedNetworkGroupId, FlowState.Implemented, null);
            access.OwnerId = owner;
            api.ExistingAccesses.Add(access);
            WfTicket ticket = CreateGroupChangeWithRule();
            FlowDbCreator creator = new(api);

            bool? result = await creator.CreateFlowInFlowDb(new WfStateAction(), ticket, WfObjectScopes.Ticket, null, ticket.Id);

            Assert.That(result, Is.EqualTo(accepted));
            if (accepted)
            {
                Assert.That(api.InsertedAccesses, Has.Count.EqualTo(1));
                Assert.That(api.UpdatedRequestTaskIds.Single(), Is.EqualTo(40));
            }
            else
            {
                AssertNoGroupWrites(api);
            }
        }

        /// <summary>A late conflict must leave newly declared objects and their ticket links untouched.</summary>
        [Test]
        public async Task GroupModifyRefusalDoesNotPersistObjectTasks()
        {
            FlowDbCreatorTestApiConn api = CreateGroupReplacementApiConn();
            api.ExistingAccesses.Add(CreateAccessWithNetworkVersionContent(80, FlowState.Removed, DateTime.UtcNow));
            WfTicket ticket = CreateGroupChangeWithRule();
            ticket.Tasks.Add(CreateObjectTask(50, WfTaskType.object_create, CreateNetworkElement(501, 50, ElemFieldType.source, "10.1.1.1")));
            ticket.Tasks.Add(CreateObjectTask(51, WfTaskType.object_create, CreateServiceElement(511, 51, 1234)));
            ticket.Tasks.Add(CreateObjectTask(52, WfTaskType.object_create, CreateTimeElement(521, 52, "maintenance")));

            bool? result = await new FlowDbCreator(api).CreateFlowInFlowDb(new WfStateAction(), ticket, WfObjectScopes.Ticket, null, ticket.Id);

            Assert.That(result, Is.False);
            AssertNoGroupWrites(api);
        }

        /// <summary>Original ids of another management resolve alongside a ticket-wide group replacement.</summary>
        [Test]
        public async Task GroupModifyResolvesRuleFromAnotherManagement()
        {
            FlowDbCreatorTestApiConn api = CreateGroupReplacementApiConn();
            api.ExistingNetworkObjectsByManagement[3] =
            [
                new FlowNwObject { Id = 13, Objects = [new NetworkObject { Id = 501 }] },
                new FlowNwObject { Id = 12, Objects = [new NetworkObject { Id = 502 }] }
            ];
            api.ExistingServiceObjectsByManagement[3] =
            [
                new FlowSvcObject { Id = 20, Services = [new NetworkService { Id = 601 }] }
            ];
            WfReqTask group = CreateNetworkGroupModifyTask(30, kReplacedNetworkGroupId, (10, RequestAction.unchanged), (11, RequestAction.create));
            WfReqTask rule = CreateAccessTask(40, "", "", 443);
            rule.ManagementId = 3;
            SetSelectedObjectAndServiceIds(rule, 501, 502, 601);
            rule.Elements.Add(new WfReqElement { Id = 404, TaskId = 40, Field = ElemFieldType.source.ToString(), FlowNetworkGroupId = kReplacedNetworkGroupId });
            WfTicket ticket = new() { Id = 7, Tasks = [group, rule] };

            bool? result = await new FlowDbCreator(api).CreateFlowInFlowDb(new WfStateAction(), ticket, WfObjectScopes.Ticket, null, ticket.Id);

            Assert.That(result, Is.True);
            FlowAccessInsert inserted = api.InsertedAccesses.Single();
            Assert.That(inserted.AccessSourceGroups!.Data.Cast<NwGroupRef>().Single().NwGroupId, Is.EqualTo(api.InsertedNetworkGroups.Single().Id));
            Assert.That(inserted.AccessSources!.Data.Cast<NwRef>().Select(item => item.NwObjId), Is.EquivalentTo(new long[] { 10, 11, 13 }));
            Assert.That(inserted.AccessDestinations!.Data.Cast<NwRef>().Single().NwObjId, Is.EqualTo(12));
            Assert.That(inserted.AccessServices!.Data.Cast<SvcRef>().Single().SvcObjId, Is.EqualTo(20));
        }

        /// <summary>Builds a rule whose new content matches CreateAccessWithNetworkVersionContent.</summary>
        private static WfTicket CreateGroupChangeWithRule()
        {
            WfReqTask rule = CreateAccessTask(40, "10.0.0.9", "10.0.1.1", 443);
            rule.Elements.Add(new WfReqElement
            {
                Id = 404,
                TaskId = 40,
                Field = ElemFieldType.source.ToString(),
                FlowNetworkGroupId = kReplacedNetworkGroupId
            });
            WfReqTask group = CreateNetworkGroupModifyTask(30, kReplacedNetworkGroupId, (10, RequestAction.unchanged), (11, RequestAction.create));
            return new WfTicket { Id = 7, Tasks = [group, rule] };
        }

        /// <summary>A refused replacement must not leave mutations in the Flow catalog or ticket.</summary>
        private static void AssertNoGroupWrites(FlowDbCreatorTestApiConn api)
        {
            Assert.Multiple(() =>
            {
                Assert.That(api.InsertedNetworkObjects, Is.Empty);
                Assert.That(api.InsertedServiceObjects, Is.Empty);
                Assert.That(api.InsertedTimeObjects, Is.Empty);
                Assert.That(api.UpdatedRequestElementTimeObjectIds, Is.Empty);
                Assert.That(api.InsertedNetworkGroups, Is.Empty);
                Assert.That(api.InsertedServiceGroups, Is.Empty);
                Assert.That(api.RestoredNetworkGroups, Is.Empty);
                Assert.That(api.RestoredServiceGroups, Is.Empty);
                Assert.That(api.HiddenNetworkGroupIds, Is.Empty);
                Assert.That(api.HiddenServiceGroupIds, Is.Empty);
                Assert.That(api.InsertedAccesses, Is.Empty);
                Assert.That(api.UpdatedRequestElements, Is.Empty);
                Assert.That(api.UpdatedRequestTaskIds, Is.Empty);
            });
        }

        [Test]
        public void BuildFlowCreationPayloads_SetsReplacedGroupIdOnlyForGroupModify()
        {
            WfReqTask modifyTask = CreateNetworkGroupModifyTask(30, kReplacedNetworkGroupId, (10, RequestAction.unchanged));
            WfReqTask createTask = CreateNetworkGroupTask(31, "AR-New", "10.0.0.1");
            createTask.SetAddInfo(AdditionalInfoKeys.GroupId, "-3");
            WfTicket ticket = new() { Id = 7, Tasks = [modifyTask, createTask] };

            List<FlowCreationPayload> payloads = FlowDbCreator.BuildFlowCreationPayloads(ticket, WfObjectScopes.Ticket, null, null);

            Assert.That(payloads.Select(payload => payload.ReplacedGroupId), Is.EqualTo(new long?[] { kReplacedNetworkGroupId, null }));
        }

        private const long kReplacedNetworkGroupId = 55;
        private const long kReplacedServiceGroupId = 65;
        private const long kEarlierNetworkGroupId = 56;
        private const long kEarlierServiceGroupId = 66;
        private const long kSecondNetworkGroupId = 57;

        private static string NwHash(string ip)
        {
            return FlowHashGenerator.GenerateNwObjectHash($"{ip}/32", $"{ip}/32");
        }

        private static string SvcHash(int port)
        {
            return FlowHashGenerator.GenerateSvcObjectHash(6, port, port);
        }

        /// <summary>
        /// Flow data with the network group 55 (member 10) and the service group 65 (member 20), both offered,
        /// and the objects the group changes and accesses of the replacement tests use.
        /// </summary>
        private static FlowDbCreatorTestApiConn CreateGroupReplacementApiConn()
        {
            FlowDbCreatorTestApiConn apiConn = new();
            foreach ((long id, string ip) in new[] { (10L, "10.0.0.1"), (11L, "10.0.0.2"), (12L, "10.0.1.1"), (13L, "10.0.0.9") })
            {
                apiConn.ExistingNetworkObjects.Add(new FlowNwObject
                {
                    Id = id,
                    Name = $"host-{id}",
                    IpStart = $"{ip}/32",
                    IpEnd = $"{ip}/32",
                    Hash = NwHash(ip),
                    State = FlowState.Implemented,
                    ShowInRequestModule = true
                });
            }
            foreach ((long id, int port) in new[] { (20L, 443), (21L, 8443) })
            {
                apiConn.ExistingServiceObjects.Add(new FlowSvcObject
                {
                    Id = id,
                    Name = $"tcp-{port}",
                    ProtoId = 6,
                    PortStart = port,
                    PortEnd = port,
                    Hash = SvcHash(port),
                    State = FlowState.Implemented,
                    ShowInRequestModule = true
                });
            }
            apiConn.ExistingNetworkGroups.Add(new FlowNwGroup
            {
                Id = kReplacedNetworkGroupId,
                Name = "AR-Test",
                Hash = FlowHashGenerator.GenerateGroupHash([NwHash("10.0.0.1")]),
                State = FlowState.Implemented,
                ShowInRequestModule = true,
                NwGroupMembers = [new FlowNwGroupMember { NwGroupId = kReplacedNetworkGroupId, NwObjectId = 10 }]
            });
            apiConn.ExistingServiceGroups.Add(new FlowSvcGroup
            {
                Id = kReplacedServiceGroupId,
                Name = "SG-Test",
                Hash = FlowHashGenerator.GenerateGroupHash([SvcHash(443)]),
                State = FlowState.Implemented,
                ShowInRequestModule = true,
                SvcGroupMembers = [new FlowSvcGroupMember { SvcGroupId = kReplacedServiceGroupId, SvcObjectId = 20 }]
            });
            return apiConn;
        }

        /// <summary>
        /// A network group of the objects of <see cref="CreateGroupReplacementApiConn"/> (10: 10.0.0.1, 11: 10.0.0.2).
        /// </summary>
        private static FlowNwGroup CreateNetworkGroup(long groupId, string name, string state, DateTime? removedDate, bool shown, params long[] memberIds)
        {
            Dictionary<long, string> ips = new() { [10] = "10.0.0.1", [11] = "10.0.0.2" };
            return new FlowNwGroup
            {
                Id = groupId,
                Name = name,
                Hash = FlowHashGenerator.GenerateGroupHash([.. memberIds.Select(id => NwHash(ips[id]))]),
                State = state,
                RemovedDate = removedDate,
                ShowInRequestModule = shown,
                NwGroupMembers = [.. memberIds.Select(id => new FlowNwGroupMember { NwGroupId = groupId, NwObjectId = id })]
            };
        }

        /// <summary>
        /// An access from 13 and the group (member 10) to 12 on service 20.
        /// </summary>
        private static FlowAccess CreateAccessUsingNetworkGroup(long accessId, long groupId, string state, DateTime? removedDate)
        {
            return new FlowAccess
            {
                Id = accessId,
                Hash = $"access-{accessId}",
                OwnerId = 5,
                State = state,
                RemovedDate = removedDate,
                Sources = [new FlowAccessSource { AccessId = accessId, NwObjectId = 13 }, new FlowAccessSource { AccessId = accessId, NwObjectId = 10 }],
                SourceGroups = [new FlowAccessSourceGroup { AccessId = accessId, NwGroupId = groupId }],
                Destinations = [new FlowAccessDestination { AccessId = accessId, NwObjectId = 12 }],
                Services = [new FlowAccessService { AccessId = accessId, SvcObjectId = 20 }]
            };
        }

        /// <summary>
        /// An access with the content of the version of <see cref="CreateAccessUsingNetworkGroup"/> after adding 11 to the
        /// group: from 13, 10 and 11 to 12 on service 20, with the matching hash and no groups.
        /// </summary>
        private static FlowAccess CreateAccessWithNetworkVersionContent(long accessId, string state, DateTime? removedDate)
        {
            return new FlowAccess
            {
                Id = accessId,
                Hash = FlowHashGenerator.GenerateAccessHash([NwHash("10.0.0.9"), NwHash("10.0.0.1"), NwHash("10.0.0.2")], [NwHash("10.0.1.1")], [SvcHash(443)], [], true),
                OwnerId = 5,
                State = state,
                RemovedDate = removedDate,
                Sources = [new FlowAccessSource { AccessId = accessId, NwObjectId = 13 }, new FlowAccessSource { AccessId = accessId, NwObjectId = 10 },
                    new FlowAccessSource { AccessId = accessId, NwObjectId = 11 }],
                Destinations = [new FlowAccessDestination { AccessId = accessId, NwObjectId = 12 }],
                Services = [new FlowAccessService { AccessId = accessId, SvcObjectId = 20 }]
            };
        }

        private static WfReqTask CreateNetworkGroupModifyTask(long taskId, long groupId, params (long FlowObjectId, RequestAction Action)[] members)
        {
            return CreateGroupModifyTask(taskId, groupId, "AR-Test", members.Select((member, index) => new WfReqElement
            {
                Id = taskId * 10 + index + 1,
                TaskId = taskId,
                Field = ElemFieldType.source.ToString(),
                FlowNetworkObjectId = member.FlowObjectId,
                RequestAction = member.Action.ToString()
            }));
        }

        private static WfReqTask CreateServiceGroupModifyTask(long taskId, long groupId, params (long FlowObjectId, RequestAction Action)[] members)
        {
            return CreateGroupModifyTask(taskId, groupId, "SG-Test", members.Select((member, index) => new WfReqElement
            {
                Id = taskId * 10 + index + 1,
                TaskId = taskId,
                Field = ElemFieldType.service.ToString(),
                FlowServiceObjectId = member.FlowObjectId,
                RequestAction = member.Action.ToString()
            }));
        }

        private static WfReqTask CreateGroupModifyTask(long taskId, long groupId, string groupName, IEnumerable<WfReqElement> elements)
        {
            WfReqTask task = new()
            {
                Id = taskId,
                TicketId = 7,
                TaskType = WfTaskType.group_modify.ToString(),
                RequestAction = RequestAction.modify.ToString(),
                ManagementId = 2,
                Elements = [.. elements]
            };
            task.SetAddInfo(AdditionalInfoKeys.GrpName, groupName);
            task.SetAddInfo(AdditionalInfoKeys.GroupId, groupId.ToString(CultureInfo.InvariantCulture));
            return task;
        }

        private static WfReqTask CreateObjectTask(long taskId, WfTaskType taskType, params WfReqElement[] elements)
        {
            WfReqTask task = new()
            {
                Id = taskId,
                TicketId = 7,
                TaskType = taskType.ToString(),
                RequestAction = (taskType == WfTaskType.object_modify ? RequestAction.modify : RequestAction.create).ToString(),
                ManagementId = 2
            };
            task.Elements.AddRange(elements);
            return task;
        }

        private static WfReqTask CreateAccessTask(long taskId, string sourceIp, string destinationIp, int port)
        {
            return new()
            {
                Id = taskId,
                TicketId = 7,
                TaskType = WfTaskType.access.ToString(),
                RequestAction = RequestAction.create.ToString(),
                RuleAction = 1,
                ManagementId = 2,
                Owners = [new FwoOwnerDataHelper { Owner = new FwoOwner { Id = 5 } }],
                Elements =
                [
                    CreateNetworkElement(taskId * 10 + 1, taskId, ElemFieldType.source, sourceIp),
                    CreateNetworkElement(taskId * 10 + 2, taskId, ElemFieldType.destination, destinationIp),
                    CreateServiceElement(taskId * 10 + 3, taskId, port)
                ]
            };
        }

        private static WfReqTask CreateStartOnlyAccessTaskReferencing(long taskId, long timeObjectTaskId)
        {
            WfReqTask accessTask = CreateAccessTask(taskId, "10.0.0.1", "10.0.1.1", 443);
            accessTask.Title = "access with stale dates";
            accessTask.TargetBeginDate = kObjectTimeStart;
            accessTask.Elements.Add(new WfReqElement
            {
                Field = ElemFieldType.time.ToString(),
                TaskId = taskId,
                ObjectTaskId = timeObjectTaskId,
                Name = "stale",
                StartTime = kObjectTimeStart
            });
            return accessTask;
        }

        private static WfReqTask CreateNetworkGroupTask(long taskId, string groupName, string memberIp)
        {
            WfReqTask task = new()
            {
                Id = taskId,
                TicketId = 7,
                TaskType = WfTaskType.group_create.ToString(),
                RequestAction = RequestAction.create.ToString(),
                ManagementId = 2,
                Elements =
                [
                    CreateNetworkElement(taskId * 10 + 1, taskId, ElemFieldType.source, memberIp)
                ]
            };
            task.Elements[0].GroupName = groupName;
            task.SetAddInfo(AdditionalInfoKeys.GrpName, groupName);
            return task;
        }

        private static WfReqTask CreateServiceGroupTask(long taskId, string groupName, int port)
        {
            WfReqTask task = new()
            {
                Id = taskId,
                TicketId = 7,
                TaskType = WfTaskType.group_create.ToString(),
                RequestAction = RequestAction.create.ToString(),
                ManagementId = 2,
                Elements =
                [
                    CreateServiceElement(taskId * 10 + 1, taskId, port)
                ]
            };
            task.Elements[0].GroupName = groupName;
            task.SetAddInfo(AdditionalInfoKeys.GrpName, groupName);
            return task;
        }

        private static WfReqElement CreateNetworkElement(long id, long taskId, ElemFieldType field, string ip)
        {
            return new()
            {
                Id = id,
                TaskId = taskId,
                Field = field.ToString(),
                IpString = ip,
                IpEnd = ip,
                RequestAction = RequestAction.create.ToString()
            };
        }

        private static WfReqElement CreateServiceElement(long id, long taskId, int port)
        {
            return new()
            {
                Id = id,
                TaskId = taskId,
                Field = ElemFieldType.service.ToString(),
                ProtoId = 6,
                Port = port,
                PortEnd = port,
                RequestAction = RequestAction.create.ToString()
            };
        }

        internal sealed class RequestElementFlowUpdate
        {
            public long Id { get; set; }
            public long? FlowNetworkObjectId { get; set; }
            public long? FlowNetworkGroupId { get; set; }
            public long? FlowServiceObjectId { get; set; }
            public long? FlowServiceGroupId { get; set; }
        }
    }
}
