using FWO.Api.Client;
using FWO.Api.Client.Queries;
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

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                Dictionary<string, object?> values = variables?.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public)
                    .ToDictionary(property => property.Name, property => property.GetValue(variables)) ?? [];
                Calls.Add((query, values));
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

            await FlowCustomObjectMappings.SetMappingAsync(apiConn, FlowSyncSkipCauseKind.NetworkObject, 1, 5, true);
            await FlowCustomObjectMappings.SetMappingAsync(apiConn, FlowSyncSkipCauseKind.Service, 2, 5, false);
            await FlowCustomObjectMappings.SetMappingAsync(apiConn, FlowSyncSkipCauseKind.TimeObject, 3, 5, true);

            Assert.That(apiConn.Calls.Select(call => call.Query), Is.EqualTo(new List<string>
            {
                FlowMutations.upsertFlowNwObjectMapping, FlowMutations.upsertFlowSvcObjectMapping, FlowMutations.upsertFlowTimeObjectMapping
            }));
            Assert.That(apiConn.Calls[0].Variables, Is.EqualTo(new Dictionary<string, object?> { ["objId"] = 1L, ["flowNwobjId"] = 5L, ["activeOnMgm"] = true }));
            Assert.That(apiConn.Calls[1].Variables, Is.EqualTo(new Dictionary<string, object?> { ["svcId"] = 2L, ["flowSvcobjId"] = 5L, ["activeOnMgm"] = false }));
            Assert.That(apiConn.Calls[2].Variables, Is.EqualTo(new Dictionary<string, object?> { ["timeObjId"] = 3L, ["flowTimeobjId"] = 5L, ["activeOnMgm"] = true }));
        }

        [Test]
        public async Task RemoveMappingAsync_UsesTheMutationAndVariablesOfTheKind()
        {
            MappingApiConn apiConn = new();

            await FlowCustomObjectMappings.RemoveMappingAsync(apiConn, FlowSyncSkipCauseKind.NetworkObject, 1);
            await FlowCustomObjectMappings.RemoveMappingAsync(apiConn, FlowSyncSkipCauseKind.Service, 2);
            await FlowCustomObjectMappings.RemoveMappingAsync(apiConn, FlowSyncSkipCauseKind.TimeObject, 3);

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

            await FlowCustomObjectMappings.MakeLeadingAsync(apiConn, FlowSyncSkipCauseKind.Service, row, next);

            Assert.That(apiConn.Calls.Select(call => (call.Variables["svcId"], call.Variables["activeOnMgm"])),
                Is.EqualTo(new List<(object?, object?)> { (11L, false), (12L, true) }));
        }

        [Test]
        public async Task MakeLeadingAsync_OnlySetsTheObjectWhenTheManagementHasNoLeadingObject()
        {
            MappingApiConn apiConn = new();
            FlowObjectMappingRow mapping = Mapping(12, 10, false);
            FlowCustomObjectRow row = new() { FlowObjectId = 5, Mappings = [mapping] };

            await FlowCustomObjectMappings.MakeLeadingAsync(apiConn, FlowSyncSkipCauseKind.TimeObject, row, mapping);

            Assert.That(apiConn.Calls.Single().Variables["activeOnMgm"], Is.EqualTo(true));
        }

        [Test]
        public async Task RemoveAsync_MakesTheNextObjectOfTheManagementLeadingWhenTheLeadingOneIsRemoved()
        {
            MappingApiConn apiConn = new();
            FlowObjectMappingRow leading = Mapping(11, 10, true);
            FlowCustomObjectRow row = new() { FlowObjectId = 5, Mappings = [leading, Mapping(12, 10, false)] };

            await FlowCustomObjectMappings.RemoveAsync(apiConn, FlowSyncSkipCauseKind.NetworkObject, row, leading);

            Assert.That(apiConn.Calls.Select(call => call.Query), Is.EqualTo(new List<string>
            {
                FlowMutations.removeFlowNwObjectMapping, FlowMutations.upsertFlowNwObjectMapping
            }));
            Assert.That(apiConn.Calls[1].Variables["objId"], Is.EqualTo(12L));
            Assert.That(apiConn.Calls[1].Variables["activeOnMgm"], Is.EqualTo(true));
        }

        [Test]
        public async Task RemoveAsync_OfAnAdditionalObjectOnlyRemovesItsMapping()
        {
            MappingApiConn apiConn = new();
            FlowObjectMappingRow additional = Mapping(12, 10, false);
            FlowCustomObjectRow row = new() { FlowObjectId = 5, Mappings = [Mapping(11, 10, true), additional] };

            await FlowCustomObjectMappings.RemoveAsync(apiConn, FlowSyncSkipCauseKind.NetworkObject, row, additional);

            Assert.That(apiConn.Calls.Select(call => call.Query), Is.EqualTo(new List<string> { FlowMutations.removeFlowNwObjectMapping }));
        }
    }
}
