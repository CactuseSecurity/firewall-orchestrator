using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Services;
using NUnit.Framework;
using System.Reflection;

namespace FWO.Test
{
    [TestFixture]
    internal class FlowCustomObjectMappingsTest
    {
        private sealed class MappingApiConn : SimulatedApiConnection
        {
            public List<(string Query, Dictionary<string, object?> Variables)> Calls { get; } = [];
            public List<Management> Dependents { get; set; } = [];
            public Dictionary<(int ManagementId, long FlowGroupId), List<Management>> GroupMappings { get; } = [];

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                Dictionary<string, object?> values = variables?.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public)
                    .ToDictionary(property => property.Name, property => property.GetValue(variables)) ?? [];
                Calls.Add((query, values));
                if (query == FlowQueries.getFlowSvcGroupMappingsOfManagement || query == FlowQueries.getFlowNwGroupMappingsOfManagement)
                {
                    (int, long) key = ((int)values["mgmId"]!, (long)values["flowGroupId"]!);
                    return Task.FromResult((T)(object)GroupMappings.GetValueOrDefault(key, []));
                }
                if (typeof(T) == typeof(List<Management>))
                {
                    return Task.FromResult((T)(object)Dependents);
                }
                return Task.FromResult((T)new object());
            }
        }

        private static List<Management> Managements(params int[] ids)
        {
            return [.. ids.Select(id => new Management { Id = id })];
        }

        private static Management WithServiceGroups(int managementId, long flowGroupId, params (long Id, bool Leading)[] groups)
        {
            return new Management
            {
                Id = managementId,
                Services = [.. groups.Select(group => new NetworkService { Id = group.Id, FlowServiceGroupId = flowGroupId, FlowActive = group.Leading })]
            };
        }

        private static Management WithNetworkGroups(int managementId, long flowGroupId, params (long Id, bool Leading)[] groups)
        {
            return new Management
            {
                Id = managementId,
                Objects = [.. groups.Select(group => new NetworkObject { Id = group.Id, FlowNetworkGroupId = flowGroupId, FlowActive = group.Leading })]
            };
        }

        private static FlowObjectMappingRow Mapping(long objectId, int managementId, bool isLeading)
        {
            return new FlowObjectMappingRow { FlowObjectId = 5, ManagementId = managementId, ObjectId = objectId, ObjectName = $"obj-{objectId}", IsLeading = isLeading };
        }

        [Test]
        public async Task SetMappingAsync_UsesTheMutationAndVariablesOfTheKind()
        {
            MappingApiConn apiConn = new();

            await FlowCustomObjectMappings.SetMappingAsync(apiConn, FlowObjectMappingKind.NetworkObject, 1, 5, true);
            await FlowCustomObjectMappings.SetMappingAsync(apiConn, FlowObjectMappingKind.Service, 2, 5, false);
            await FlowCustomObjectMappings.SetMappingAsync(apiConn, FlowObjectMappingKind.TimeObject, 3, 5, true);

            Assert.That(apiConn.Calls.Select(call => call.Query), Is.EqualTo(new List<string>
            {
                FlowMutations.upsertFlowNwObjectMapping, FlowMutations.upsertFlowSvcObjectMapping, FlowMutations.upsertFlowTimeObjectMapping
            }));
            Assert.That(apiConn.Calls[0].Variables, Is.EqualTo(new Dictionary<string, object?> { ["objId"] = 1L, ["flowNwobjId"] = 5L, ["activeOnMgm"] = true }));
            Assert.That(apiConn.Calls[1].Variables, Is.EqualTo(new Dictionary<string, object?> { ["svcId"] = 2L, ["flowSvcobjId"] = 5L, ["activeOnMgm"] = false }));
            Assert.That(apiConn.Calls[2].Variables, Is.EqualTo(new Dictionary<string, object?> { ["timeObjId"] = 3L, ["flowTimeobjId"] = 5L, ["activeOnMgm"] = true }));
        }

        [Test]
        public async Task SetMappingAsync_UsesTheGroupMutationsForGroups()
        {
            MappingApiConn apiConn = new();

            await FlowCustomObjectMappings.SetMappingAsync(apiConn, FlowObjectMappingKind.NetworkGroup, 1, 5, true);
            await FlowCustomObjectMappings.SetMappingAsync(apiConn, FlowObjectMappingKind.ServiceGroup, 2, 5, false);

            Assert.That(apiConn.Calls.Select(call => call.Query), Is.EqualTo(new List<string>
            {
                FlowMutations.upsertFlowNwGroupMapping, FlowMutations.upsertFlowSvcGroupMapping
            }));
            Assert.That(apiConn.Calls[0].Variables, Is.EqualTo(new Dictionary<string, object?> { ["objId"] = 1L, ["flowNwgrpId"] = 5L, ["activeOnMgm"] = true }));
            Assert.That(apiConn.Calls[1].Variables, Is.EqualTo(new Dictionary<string, object?> { ["svcId"] = 2L, ["flowSvcgrpId"] = 5L, ["activeOnMgm"] = false }));
        }

        [Test]
        public async Task AssignAsync_MakesTheObjectLeadingOnlyIfItsManagementHasNoLeadingObjectYet()
        {
            MappingApiConn apiConn = new();
            FlowCustomObjectRow row = new() { FlowObjectId = 5, Mappings = [Mapping(1, 10, true), Mapping(2, 20, false)] };

            await FlowCustomObjectMappings.AssignAsync(apiConn, FlowObjectMappingKind.NetworkObject, 3, 10, row);
            await FlowCustomObjectMappings.AssignAsync(apiConn, FlowObjectMappingKind.NetworkObject, 4, 20, row);
            await FlowCustomObjectMappings.AssignAsync(apiConn, FlowObjectMappingKind.NetworkObject, 6, 30, row);

            Assert.That(apiConn.Calls.Select(call => (call.Variables["objId"], call.Variables["flowNwobjId"], call.Variables["activeOnMgm"])),
                Is.EqualTo(new List<(object?, object?, object?)> { (3L, 5L, false), (4L, 5L, true), (6L, 5L, true) }));
        }

        [Test]
        public async Task MakeLeadingAsync_ForAServiceGroupResetsThePreviousLeadingGroupFirst()
        {
            MappingApiConn apiConn = new();
            FlowObjectMappingRow previous = Mapping(1, 10, true);
            FlowObjectMappingRow next = Mapping(2, 10, false);
            FlowCustomObjectRow row = new() { FlowObjectId = 5, Mappings = [previous, next] };

            await FlowCustomObjectMappings.MakeLeadingAsync(apiConn, FlowObjectMappingKind.ServiceGroup, row, next);

            Assert.That(apiConn.Calls.Select(call => (call.Query, call.Variables["svcId"], call.Variables["activeOnMgm"])), Is.EqualTo(new List<(string, object?, object?)>
            {
                (FlowMutations.upsertFlowSvcGroupMapping, 1L, false),
                (FlowMutations.upsertFlowSvcGroupMapping, 2L, true)
            }));
        }

        [TestCase(FlowObjectMappingKind.NetworkGroup)]
        [TestCase(FlowObjectMappingKind.ServiceGroup)]
        public void RemoveMappingAsync_RefusesGroups(FlowObjectMappingKind kind)
        {
            MappingApiConn apiConn = new();

            Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => FlowCustomObjectMappings.RemoveMappingAsync(apiConn, kind, 1));
            Assert.That(apiConn.Calls, Is.Empty);
        }

        [Test]
        public async Task RemoveMappingAsync_UsesTheMutationAndVariablesOfTheKind()
        {
            MappingApiConn apiConn = new();

            await FlowCustomObjectMappings.RemoveMappingAsync(apiConn, FlowObjectMappingKind.NetworkObject, 1);
            await FlowCustomObjectMappings.RemoveMappingAsync(apiConn, FlowObjectMappingKind.Service, 2);
            await FlowCustomObjectMappings.RemoveMappingAsync(apiConn, FlowObjectMappingKind.TimeObject, 3);

            Assert.That(apiConn.Calls.Select(call => call.Query), Is.EqualTo(new List<string>
            {
                FlowMutations.removeFlowNwObjectMapping, FlowMutations.removeFlowSvcObjectMapping, FlowMutations.removeFlowTimeObjectMapping
            }));
            Assert.That(apiConn.Calls.Select(call => call.Variables.Single().Value), Is.EqualTo(new List<object?> { 1L, 2L, 3L }));
        }

        [Test]
        public async Task MakeLeadingAsync_ResetsThePreviousLeadingObjectOfTheManagementFirst()
        {
            MappingApiConn apiConn = new();
            FlowObjectMappingRow previous = Mapping(11, 10, true);
            FlowObjectMappingRow next = Mapping(12, 10, false);
            FlowCustomObjectRow row = new() { FlowObjectId = 5, Mappings = [previous, next, Mapping(21, 20, true)] };

            await FlowCustomObjectMappings.MakeLeadingAsync(apiConn, FlowObjectMappingKind.Service, row, next);

            Assert.That(apiConn.Calls.Select(call => (call.Variables["svcId"], call.Variables["activeOnMgm"])),
                Is.EqualTo(new List<(object?, object?)> { (11L, false), (12L, true) }));
        }

        [Test]
        public async Task MakeLeadingAsync_OnlySetsTheObjectWhenTheManagementHasNoLeadingObject()
        {
            MappingApiConn apiConn = new();
            FlowObjectMappingRow mapping = Mapping(12, 10, false);
            FlowCustomObjectRow row = new() { FlowObjectId = 5, Mappings = [mapping] };

            await FlowCustomObjectMappings.MakeLeadingAsync(apiConn, FlowObjectMappingKind.TimeObject, row, mapping);

            Assert.That(apiConn.Calls.Single().Variables["activeOnMgm"], Is.EqualTo(true));
        }

        [Test]
        public async Task GetDependentsAsync_UsesTheQueryAndVariablesOfTheKind()
        {
            MappingApiConn apiConn = new() { Dependents = Managements(10, 20) };

            List<Management> dependents = await FlowCustomObjectMappings.GetDependentsAsync(apiConn, FlowObjectMappingKind.NetworkObject, 1);
            await FlowCustomObjectMappings.GetDependentsAsync(apiConn, FlowObjectMappingKind.Service, 2);
            await FlowCustomObjectMappings.GetDependentsAsync(apiConn, FlowObjectMappingKind.TimeObject, 3);

            Assert.That(dependents.Select(management => management.Id), Is.EqualTo(new List<int> { 10, 20 }));
            Assert.That(apiConn.Calls.Select(call => call.Query), Is.EqualTo(new List<string>
            {
                FlowQueries.getFlowNwObjectMappingDependents, FlowQueries.getFlowSvcObjectMappingDependents, FlowQueries.getFlowTimeObjectMappingDependents
            }));
            Assert.That(apiConn.Calls.Select(call => call.Variables.Single()), Is.EqualTo(new List<KeyValuePair<string, object?>>
            {
                new("objId", 1L), new("svcId", 2L), new("timeObjId", 3L)
            }));
        }

        [TestCase(FlowObjectMappingKind.NetworkGroup)]
        [TestCase(FlowObjectMappingKind.ServiceGroup)]
        public void GetDependentsAsync_RefusesGroups(FlowObjectMappingKind kind)
        {
            MappingApiConn apiConn = new();

            Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => FlowCustomObjectMappings.GetDependentsAsync(apiConn, kind, 1));
            Assert.That(apiConn.Calls, Is.Empty);
        }

        [Test]
        public void ManagementQueries_UseTheFieldNamesOfManagement()
        {
            // Management reads "id", "serviceObjects" and "networkObjects"; plain mgm_id, services or objects would be lost,
            // e.g. every management id would arrive as 0 and break the sync request
            Assert.Multiple(() =>
            {
                Assert.That(FlowQueries.getFlowNwObjectMappingDependents, Does.Contain("id: mgm_id").And.Contain("networkObjects: objects("));
                Assert.That(FlowQueries.getFlowSvcObjectMappingDependents, Does.Contain("id: mgm_id").And.Contain("serviceObjects: services("));
                Assert.That(FlowQueries.getFlowTimeObjectMappingDependents, Does.Contain("id: mgm_id"));
                Assert.That(FlowQueries.getFlowNwGroupMappingsOfManagement, Does.Contain("id: mgm_id").And.Contain("networkObjects: objects("));
                Assert.That(FlowQueries.getFlowSvcGroupMappingsOfManagement, Does.Contain("id: mgm_id").And.Contain("serviceObjects: services("));
            });
        }

        [Test]
        public void RemoveMutations_AlsoResetTheRulesAndGroupsThatUseTheObject()
        {
            Assert.Multiple(() =>
            {
                Assert.That(FlowMutations.removeFlowNwObjectMapping, Does.Contain("update_firewall_rule").And.Contain("rule_nwobj_resolveds")
                    .And.Contain("update_firewall_nw_object(").And.Contain("objgrp_flats"));
                Assert.That(FlowMutations.removeFlowSvcObjectMapping, Does.Contain("update_firewall_rule").And.Contain("rule_svc_resolveds")
                    .And.Contain("update_firewall_nw_service(").And.Contain("svcgrp_flats"));
                Assert.That(FlowMutations.removeFlowTimeObjectMapping, Does.Contain("update_firewall_rule").And.Contain("rule_times"));
            });
        }

        [Test]
        public async Task RemoveAsync_MakesTheNextObjectOfTheManagementLeadingWhenTheLeadingOneIsRemoved()
        {
            MappingApiConn apiConn = new();
            FlowObjectMappingRow leading = Mapping(11, 10, true);
            FlowCustomObjectRow row = new() { FlowObjectId = 5, Mappings = [leading, Mapping(12, 10, false)] };

            await FlowCustomObjectMappings.RemoveAsync(apiConn, FlowObjectMappingKind.NetworkObject, row, leading);

            Assert.That(apiConn.Calls.Select(call => call.Query), Is.EqualTo(new List<string>
            {
                FlowQueries.getFlowNwObjectMappingDependents, FlowMutations.removeFlowNwObjectMapping, FlowMutations.upsertFlowNwObjectMapping
            }));
            Assert.That(apiConn.Calls[2].Variables["objId"], Is.EqualTo(12L));
            Assert.That(apiConn.Calls[2].Variables["activeOnMgm"], Is.EqualTo(true));
        }

        [Test]
        public async Task RemoveAsync_ReturnsTheManagementOfTheObjectAndThoseOfTheAffectedRulesAndGroups()
        {
            MappingApiConn apiConn = new() { Dependents = Managements(30, 10, 20) };
            FlowObjectMappingRow mapping = Mapping(11, 10, false);
            FlowCustomObjectRow row = new() { FlowObjectId = 5, Mappings = [Mapping(12, 10, true), mapping] };

            List<int> managementIds = await FlowCustomObjectMappings.RemoveAsync(apiConn, FlowObjectMappingKind.Service, row, mapping);

            Assert.That(managementIds, Is.EqualTo(new List<int> { 10, 30, 20 }));
        }

        [Test]
        public async Task RemoveAsync_OfAnAdditionalObjectOnlyRemovesItsMapping()
        {
            MappingApiConn apiConn = new();
            FlowObjectMappingRow additional = Mapping(12, 10, false);
            FlowCustomObjectRow row = new() { FlowObjectId = 5, Mappings = [Mapping(11, 10, true), additional] };

            await FlowCustomObjectMappings.RemoveAsync(apiConn, FlowObjectMappingKind.NetworkObject, row, additional);

            Assert.That(apiConn.Calls.Select(call => call.Query), Is.EqualTo(new List<string>
            {
                FlowQueries.getFlowNwObjectMappingDependents, FlowMutations.removeFlowNwObjectMapping
            }));
        }

        [Test]
        public async Task RemoveAsync_MakesTheOnlyRemainingGroupLeadingWhenTheLeadingGroupWasReset()
        {
            MappingApiConn apiConn = new() { Dependents = [WithServiceGroups(10, 7, (40, true))] };
            apiConn.GroupMappings[(10, 7)] = [WithServiceGroups(10, 7, (41, false))];
            FlowObjectMappingRow mapping = Mapping(11, 10, true);

            await FlowCustomObjectMappings.RemoveAsync(apiConn, FlowObjectMappingKind.Service, new FlowCustomObjectRow { FlowObjectId = 5, Mappings = [mapping] }, mapping);

            Assert.That(apiConn.Calls.Select(call => call.Query), Is.EqualTo(new List<string>
            {
                FlowQueries.getFlowSvcObjectMappingDependents, FlowMutations.removeFlowSvcObjectMapping,
                FlowQueries.getFlowSvcGroupMappingsOfManagement, FlowMutations.upsertFlowSvcGroupMapping
            }));
            Assert.That(apiConn.Calls[2].Variables, Is.EqualTo(new Dictionary<string, object?> { ["mgmId"] = 10, ["flowGroupId"] = 7L }));
            Assert.That(apiConn.Calls[3].Variables, Is.EqualTo(new Dictionary<string, object?> { ["svcId"] = 41L, ["flowSvcgrpId"] = 7L, ["activeOnMgm"] = true }));
        }

        [Test]
        public async Task RemoveAsync_LeavesSeveralRemainingGroupsAsDuplicate()
        {
            MappingApiConn apiConn = new() { Dependents = [WithNetworkGroups(10, 8, (50, true))] };
            apiConn.GroupMappings[(10, 8)] = [WithNetworkGroups(10, 8, (51, false), (52, false))];
            FlowObjectMappingRow mapping = Mapping(11, 10, false);

            await FlowCustomObjectMappings.RemoveAsync(apiConn, FlowObjectMappingKind.NetworkObject, new FlowCustomObjectRow { FlowObjectId = 5, Mappings = [mapping] }, mapping);

            Assert.That(apiConn.Calls.Select(call => call.Query), Is.EqualTo(new List<string>
            {
                FlowQueries.getFlowNwObjectMappingDependents, FlowMutations.removeFlowNwObjectMapping, FlowQueries.getFlowNwGroupMappingsOfManagement
            }));
        }

        [Test]
        public async Task RemoveAsync_OfATimeObjectDoesNotLookForGroups()
        {
            MappingApiConn apiConn = new() { Dependents = Managements(10) };
            FlowObjectMappingRow mapping = Mapping(11, 10, false);

            await FlowCustomObjectMappings.RemoveAsync(apiConn, FlowObjectMappingKind.TimeObject, new FlowCustomObjectRow { FlowObjectId = 5, Mappings = [mapping] }, mapping);

            Assert.That(apiConn.Calls.Select(call => call.Query), Is.EqualTo(new List<string>
            {
                FlowQueries.getFlowTimeObjectMappingDependents, FlowMutations.removeFlowTimeObjectMapping
            }));
        }
    }
}
