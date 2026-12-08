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
            public List<int> DependentManagementIds { get; set; } = [];

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                Dictionary<string, object?> values = variables?.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public)
                    .ToDictionary(property => property.Name, property => property.GetValue(variables)) ?? [];
                Calls.Add((query, values));
                if (typeof(T) == typeof(List<Management>))
                {
                    return Task.FromResult((T)(object)DependentManagementIds.Select(id => new Management { Id = id }).ToList());
                }
                return Task.FromResult((T)new object());
            }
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
        public async Task GetDependentManagementIdsAsync_UsesTheQueryAndVariablesOfTheKind()
        {
            MappingApiConn apiConn = new() { DependentManagementIds = [10, 20] };

            List<int> managementIds = await FlowCustomObjectMappings.GetDependentManagementIdsAsync(apiConn, FlowObjectMappingKind.NetworkObject, 1);
            await FlowCustomObjectMappings.GetDependentManagementIdsAsync(apiConn, FlowObjectMappingKind.Service, 2);
            await FlowCustomObjectMappings.GetDependentManagementIdsAsync(apiConn, FlowObjectMappingKind.TimeObject, 3);

            Assert.That(managementIds, Is.EqualTo(new List<int> { 10, 20 }));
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
        public void GetDependentManagementIdsAsync_RefusesGroups(FlowObjectMappingKind kind)
        {
            MappingApiConn apiConn = new();

            Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => FlowCustomObjectMappings.GetDependentManagementIdsAsync(apiConn, kind, 1));
            Assert.That(apiConn.Calls, Is.Empty);
        }

        [Test]
        public void DependentsQueries_ReturnTheManagementIdUnderTheNameOfManagementId()
        {
            // Management.Id is read from "id"; a plain mgm_id would arrive as 0 and break the sync request
            Assert.Multiple(() =>
            {
                Assert.That(FlowQueries.getFlowNwObjectMappingDependents, Does.Contain("id: mgm_id"));
                Assert.That(FlowQueries.getFlowSvcObjectMappingDependents, Does.Contain("id: mgm_id"));
                Assert.That(FlowQueries.getFlowTimeObjectMappingDependents, Does.Contain("id: mgm_id"));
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
            MappingApiConn apiConn = new() { DependentManagementIds = [30, 10, 20] };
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
    }
}
