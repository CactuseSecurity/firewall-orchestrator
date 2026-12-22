using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Services;
using FWO.Services.Flow;
using NUnit.Framework;
using System.Reflection;

namespace FWO.Test
{
    [TestFixture]
    internal class FlowCustomObjectMappingsTest
    {
        private static readonly List<string> MappingsOfManagementQueries =
        [
            FlowQueries.getFlowSvcObjectMappingsOfManagement, FlowQueries.getFlowSvcGroupMappingsOfManagement,
            FlowQueries.getFlowNwObjectMappingsOfManagement, FlowQueries.getFlowNwGroupMappingsOfManagement,
            FlowQueries.getFlowTimeObjectMappingsOfManagement
        ];

        private sealed class MappingApiConn : SimulatedApiConnection
        {
            public List<(string Query, Dictionary<string, object?> Variables)> Calls { get; } = [];
            public List<Management> Dependents { get; set; } = [];

            /// <summary>Current mappings in the database per management and flow object (or flow group).</summary>
            public Dictionary<(int ManagementId, long FlowObjectId), List<Management>> CurrentMappings { get; } = [];

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                Dictionary<string, object?> values = variables?.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public)
                    .ToDictionary(property => property.Name, property => property.GetValue(variables)) ?? [];
                Calls.Add((query, values));
                if (MappingsOfManagementQueries.Contains(query))
                {
                    (int, long) key = ((int)values["mgmId"]!, (long)values["flowObjectId"]!);
                    return Task.FromResult((T)(object)CurrentMappings.GetValueOrDefault(key, []));
                }
                if (typeof(T) == typeof(List<Management>))
                {
                    return Task.FromResult((T)(object)Dependents);
                }
                return Task.FromResult((T)new object());
            }

            public List<string> Queries => [.. Calls.Select(call => call.Query)];
        }

        private static List<Management> Managements(params int[] ids)
        {
            return [.. ids.Select(id => new Management { Id = id })];
        }

        /// <summary>
        /// A management whose services, network objects and time objects with the given ids are mapped; the service
        /// returns whichever list belongs to the kind.
        /// </summary>
        private static List<Management> Current(int managementId, params (long Id, bool Leading)[] objects)
        {
            return
            [
                new Management
                {
                    Id = managementId,
                    Services = [.. objects.Select(mapped => new NetworkService { Id = mapped.Id, FlowActive = mapped.Leading })],
                    Objects = [.. objects.Select(mapped => new NetworkObject { Id = mapped.Id, FlowActive = mapped.Leading })],
                    TimeObjects = [.. objects.Select(mapped => new TimeObject { Id = mapped.Id, FlowActive = mapped.Leading })]
                }
            ];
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

        private static FlowCustomObjectRow Row(params FlowObjectMappingRow[] mappings)
        {
            return new FlowCustomObjectRow { FlowObjectId = 5, Mappings = [.. mappings] };
        }

        [Test]
        public async Task SetMappingAsync_UsesTheMutationAndVariablesOfTheKind()
        {
            MappingApiConn apiConn = new();

            await FlowCustomObjectMappings.SetMappingAsync(apiConn, FlowObjectMappingKind.NetworkObject, 1, 5, true);
            await FlowCustomObjectMappings.SetMappingAsync(apiConn, FlowObjectMappingKind.Service, 2, 5, false);
            await FlowCustomObjectMappings.SetMappingAsync(apiConn, FlowObjectMappingKind.TimeObject, 3, 5, true);

            Assert.That(apiConn.Queries, Is.EqualTo(new List<string>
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

            Assert.That(apiConn.Queries, Is.EqualTo(new List<string>
            {
                FlowMutations.upsertFlowNwGroupMapping, FlowMutations.upsertFlowSvcGroupMapping
            }));
            Assert.That(apiConn.Calls[0].Variables, Is.EqualTo(new Dictionary<string, object?> { ["objId"] = 1L, ["flowNwgrpId"] = 5L, ["activeOnMgm"] = true }));
            Assert.That(apiConn.Calls[1].Variables, Is.EqualTo(new Dictionary<string, object?> { ["svcId"] = 2L, ["flowSvcgrpId"] = 5L, ["activeOnMgm"] = false }));
        }

        [Test]
        public async Task AssignAsync_MakesTheObjectLeadingOnlyIfItsManagementHasNoLeadingObjectInTheDatabase()
        {
            MappingApiConn apiConn = new();
            apiConn.CurrentMappings[(10, 5)] = Current(10, (1, true));
            apiConn.CurrentMappings[(20, 5)] = Current(20, (2, false));
            // the page still shows management 30 without a mapping, but another admin made object 7 leading meanwhile
            apiConn.CurrentMappings[(30, 5)] = Current(30, (7, true));
            FlowCustomObjectRow row = Row(Mapping(1, 10, true), Mapping(2, 20, false));

            await FlowCustomObjectMappings.AssignAsync(apiConn, FlowObjectMappingKind.NetworkObject, 3, 10, row);
            await FlowCustomObjectMappings.AssignAsync(apiConn, FlowObjectMappingKind.NetworkObject, 4, 20, row);
            await FlowCustomObjectMappings.AssignAsync(apiConn, FlowObjectMappingKind.NetworkObject, 6, 30, row);
            await FlowCustomObjectMappings.AssignAsync(apiConn, FlowObjectMappingKind.NetworkObject, 8, 40, row);

            List<(string Query, Dictionary<string, object?> Variables)> upserts = [.. apiConn.Calls.Where(call => call.Query == FlowMutations.upsertFlowNwObjectMapping)];
            Assert.That(upserts.Select(call => (call.Variables["objId"], call.Variables["flowNwobjId"], call.Variables["activeOnMgm"])),
                Is.EqualTo(new List<(object?, object?, object?)> { (3L, 5L, false), (4L, 5L, true), (6L, 5L, false), (8L, 5L, true) }));
        }

        [Test]
        public async Task HasOtherLeadingAsync_DoesNotCountTheObjectItself()
        {
            MappingApiConn apiConn = new();
            apiConn.CurrentMappings[(10, 5)] = Current(10, (1, true), (2, false));

            Assert.That(await FlowCustomObjectMappings.HasOtherLeadingAsync(apiConn, FlowObjectMappingKind.Service, 10, 5, 1), Is.False);
            Assert.That(await FlowCustomObjectMappings.HasOtherLeadingAsync(apiConn, FlowObjectMappingKind.Service, 10, 5, 2), Is.True);
            Assert.That(await FlowCustomObjectMappings.HasOtherLeadingAsync(apiConn, FlowObjectMappingKind.Service, 20, 5, 2), Is.False);
            Assert.That(apiConn.Calls[0].Query, Is.EqualTo(FlowQueries.getFlowSvcObjectMappingsOfManagement));
            Assert.That(apiConn.Calls[0].Variables, Is.EqualTo(new Dictionary<string, object?> { ["mgmId"] = 10, ["flowObjectId"] = 5L }));
        }

        [TestCase(FlowObjectMappingKind.Service)]
        [TestCase(FlowObjectMappingKind.ServiceGroup)]
        [TestCase(FlowObjectMappingKind.NetworkObject)]
        [TestCase(FlowObjectMappingKind.NetworkGroup)]
        [TestCase(FlowObjectMappingKind.TimeObject)]
        public async Task MakeLeadingAsync_SendsResetAndSetInOneMutationOfTheKind(FlowObjectMappingKind kind)
        {
            MappingApiConn apiConn = new();
            apiConn.CurrentMappings[(10, 5)] = Current(10, (1, true), (2, false));
            FlowObjectMappingRow next = Mapping(2, 10, false);

            await FlowCustomObjectMappings.MakeLeadingAsync(apiConn, kind, Row(Mapping(1, 10, true), next), next);

            (string Query, Dictionary<string, object?> Variables) mutation = apiConn.Calls.Single(call => !MappingsOfManagementQueries.Contains(call.Query));
            Assert.That(mutation.Query, Does.StartWith("mutation setFlow").And.Contain("_set: { flow_active: false }").And.Contain("leading:"));
            Assert.That(mutation.Variables, Is.EqualTo(new Dictionary<string, object?> { ["mgmId"] = 10, ["objectId"] = 2L, ["flowObjectId"] = 5L }));
        }

        [Test]
        public async Task MakeLeadingAsync_UsesTheLeadingMutationOfEachKind()
        {
            MappingApiConn apiConn = new();
            apiConn.CurrentMappings[(10, 5)] = Current(10, (2, false));
            FlowObjectMappingRow mapping = Mapping(2, 10, false);

            foreach (FlowObjectMappingKind kind in Enum.GetValues<FlowObjectMappingKind>())
            {
                await FlowCustomObjectMappings.MakeLeadingAsync(apiConn, kind, Row(mapping), mapping);
            }

            List<string> expected =
            [
                FlowMutations.setFlowSvcObjectLeading, FlowMutations.setFlowSvcGroupLeading, FlowMutations.setFlowNwObjectLeading,
                FlowMutations.setFlowNwGroupLeading, FlowMutations.setFlowTimeObjectLeading
            ];
            Assert.That(apiConn.Queries.Where(query => !MappingsOfManagementQueries.Contains(query)), Is.EquivalentTo(expected));
        }

        [Test]
        public async Task MakeLeadingAsync_ChangesNothingWhenTheObjectIsNoLongerMapped()
        {
            MappingApiConn apiConn = new();
            // another admin removed object 2 after the page was loaded
            apiConn.CurrentMappings[(10, 5)] = Current(10, (1, true));
            FlowObjectMappingRow stale = Mapping(2, 10, false);

            await FlowCustomObjectMappings.MakeLeadingAsync(apiConn, FlowObjectMappingKind.NetworkObject, Row(Mapping(1, 10, true), stale), stale);

            Assert.That(apiConn.Queries, Is.EqualTo(new List<string> { FlowQueries.getFlowNwObjectMappingsOfManagement }));
        }

        [Test]
        public void LeadingMutations_ResetThePreviousLeadingObjectBeforeTheNewOneAndOnlyIfStillMapped()
        {
            Assert.Multiple(() =>
            {
                List<(string Mutation, string FlowColumn)> leadingMutations =
                [
                    (FlowMutations.setFlowSvcObjectLeading, "flow_svcobj_id"), (FlowMutations.setFlowSvcGroupLeading, "flow_svcgrp_id"),
                    (FlowMutations.setFlowNwObjectLeading, "flow_nwobj_id"), (FlowMutations.setFlowNwGroupLeading, "flow_nwgrp_id"),
                    (FlowMutations.setFlowTimeObjectLeading, "flow_timeobj_id")
                ];
                foreach ((string mutation, string flowColumn) in leadingMutations)
                {
                    int resetPosition = mutation.IndexOf("flow_active: false", StringComparison.Ordinal);
                    int setPosition = mutation.IndexOf("flow_active: true", StringComparison.Ordinal);
                    Assert.That(resetPosition, Is.GreaterThan(0).And.LessThan(setPosition), mutation);
                    Assert.That(mutation[resetPosition..], Does.Contain($"{flowColumn}: {{ _eq: $flowObjectId }}"), mutation);
                    Assert.That(mutation, Does.Not.Contain("_by_pk"), mutation);
                }
            });
        }

        [TestCase(FlowObjectMappingKind.NetworkGroup)]
        [TestCase(FlowObjectMappingKind.ServiceGroup)]
        public async Task RemoveMappingAsync_RefusesGroups(FlowObjectMappingKind kind)
        {
            MappingApiConn apiConn = new();

            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => FlowCustomObjectMappings.RemoveMappingAsync(apiConn, kind, 1));
            Assert.That(apiConn.Calls, Is.Empty);
        }

        [Test]
        public async Task RemoveMappingAsync_UsesTheMutationAndVariablesOfTheKind()
        {
            MappingApiConn apiConn = new();

            await FlowCustomObjectMappings.RemoveMappingAsync(apiConn, FlowObjectMappingKind.NetworkObject, 1);
            await FlowCustomObjectMappings.RemoveMappingAsync(apiConn, FlowObjectMappingKind.Service, 2);
            await FlowCustomObjectMappings.RemoveMappingAsync(apiConn, FlowObjectMappingKind.TimeObject, 3);

            Assert.That(apiConn.Queries, Is.EqualTo(new List<string>
            {
                FlowMutations.removeFlowNwObjectMapping, FlowMutations.removeFlowSvcObjectMapping, FlowMutations.removeFlowTimeObjectMapping
            }));
            Assert.That(apiConn.Calls.Select(call => call.Variables.Single().Value), Is.EqualTo(new List<object?> { 1L, 2L, 3L }));
        }

        [Test]
        public async Task GetDependentsAsync_UsesTheQueryAndVariablesOfTheKind()
        {
            MappingApiConn apiConn = new() { Dependents = Managements(10, 20) };

            List<Management> dependents = await FlowCustomObjectMappings.GetDependentsAsync(apiConn, FlowObjectMappingKind.NetworkObject, 1);
            await FlowCustomObjectMappings.GetDependentsAsync(apiConn, FlowObjectMappingKind.Service, 2);
            await FlowCustomObjectMappings.GetDependentsAsync(apiConn, FlowObjectMappingKind.TimeObject, 3);

            Assert.That(dependents.Select(management => management.Id), Is.EqualTo(new List<int> { 10, 20 }));
            Assert.That(apiConn.Queries, Is.EqualTo(new List<string>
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
        public async Task GetDependentsAsync_RefusesGroups(FlowObjectMappingKind kind)
        {
            MappingApiConn apiConn = new();

            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => FlowCustomObjectMappings.GetDependentsAsync(apiConn, kind, 1));
            Assert.That(apiConn.Calls, Is.Empty);
        }

        [Test]
        public void ManagementQueries_UseTheFieldNamesOfManagement()
        {
            // Management reads "id", "serviceObjects", "networkObjects" and "timeObjects"; plain mgm_id, services, objects or
            // time_objects would be lost, e.g. every management id would arrive as 0 and break the sync request
            Assert.Multiple(() =>
            {
                Assert.That(FlowQueries.getFlowNwObjectMappingDependents, Does.Contain("id: mgm_id").And.Contain("networkObjects: objects("));
                Assert.That(FlowQueries.getFlowSvcObjectMappingDependents, Does.Contain("id: mgm_id").And.Contain("serviceObjects: services("));
                Assert.That(FlowQueries.getFlowTimeObjectMappingDependents, Does.Contain("id: mgm_id"));
                Assert.That(FlowQueries.getFlowNwGroupMappingsOfManagement, Does.Contain("id: mgm_id").And.Contain("networkObjects: objects("));
                Assert.That(FlowQueries.getFlowSvcGroupMappingsOfManagement, Does.Contain("id: mgm_id").And.Contain("serviceObjects: services("));
                Assert.That(FlowQueries.getFlowNwObjectMappingsOfManagement, Does.Contain("id: mgm_id").And.Contain("networkObjects: objects("));
                Assert.That(FlowQueries.getFlowSvcObjectMappingsOfManagement, Does.Contain("id: mgm_id").And.Contain("serviceObjects: services("));
                Assert.That(FlowQueries.getFlowTimeObjectMappingsOfManagement, Does.Contain("id: mgm_id").And.Contain("timeObjects: time_objects("));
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
            apiConn.CurrentMappings[(10, 5)] = Current(10, (11, true), (12, false));
            FlowObjectMappingRow leading = Mapping(11, 10, true);

            await FlowCustomObjectMappings.RemoveAsync(apiConn, FlowObjectMappingKind.NetworkObject, Row(leading, Mapping(12, 10, false)), leading);

            Assert.That(apiConn.Queries, Is.EqualTo(new List<string>
            {
                FlowQueries.getFlowNwObjectMappingsOfManagement, FlowQueries.getFlowNwObjectMappingDependents,
                FlowMutations.removeFlowNwObjectMapping, FlowMutations.setFlowNwObjectLeading
            }));
            Assert.That(apiConn.Calls[3].Variables, Is.EqualTo(new Dictionary<string, object?> { ["mgmId"] = 10, ["objectId"] = 12L, ["flowObjectId"] = 5L }));
        }

        [Test]
        public async Task RemoveAsync_ChoosesTheSuccessorFromTheDatabaseNotFromThePage()
        {
            MappingApiConn apiConn = new();
            // the page still shows 12 as additional object, but it was removed meanwhile and 13 was mapped
            apiConn.CurrentMappings[(10, 5)] = Current(10, (11, true), (13, false));
            FlowObjectMappingRow leading = Mapping(11, 10, true);

            await FlowCustomObjectMappings.RemoveAsync(apiConn, FlowObjectMappingKind.Service, Row(leading, Mapping(12, 10, false)), leading);

            Assert.That(apiConn.Calls.Single(call => call.Query == FlowMutations.setFlowSvcObjectLeading).Variables["objectId"], Is.EqualTo(13L));
        }

        [Test]
        public async Task RemoveAsync_ChangesNothingWhenTheObjectIsNoLongerMapped()
        {
            MappingApiConn apiConn = new() { Dependents = Managements(20) };
            // another admin removed object 11 after the page was loaded; 12 is leading now
            apiConn.CurrentMappings[(10, 5)] = Current(10, (12, true));
            FlowObjectMappingRow stale = Mapping(11, 10, true);

            List<int> managementIds = await FlowCustomObjectMappings.RemoveAsync(apiConn, FlowObjectMappingKind.TimeObject, Row(stale, Mapping(12, 10, false)), stale);

            Assert.That(managementIds, Is.Empty);
            Assert.That(apiConn.Queries, Is.EqualTo(new List<string> { FlowQueries.getFlowTimeObjectMappingsOfManagement }));
        }

        [Test]
        public async Task RemoveAsync_ReturnsTheManagementOfTheObjectAndThoseOfTheAffectedRulesAndGroups()
        {
            MappingApiConn apiConn = new() { Dependents = Managements(30, 10, 20) };
            apiConn.CurrentMappings[(10, 5)] = Current(10, (12, true), (11, false));
            FlowObjectMappingRow mapping = Mapping(11, 10, false);

            List<int> managementIds = await FlowCustomObjectMappings.RemoveAsync(apiConn, FlowObjectMappingKind.Service, Row(Mapping(12, 10, true), mapping), mapping);

            Assert.That(managementIds, Is.EqualTo(new List<int> { 10, 30, 20 }));
        }

        [Test]
        public async Task RemoveAsync_OfAnAdditionalObjectOnlyRemovesItsMapping()
        {
            MappingApiConn apiConn = new();
            apiConn.CurrentMappings[(10, 5)] = Current(10, (11, true), (12, false));
            FlowObjectMappingRow additional = Mapping(12, 10, false);

            await FlowCustomObjectMappings.RemoveAsync(apiConn, FlowObjectMappingKind.NetworkObject, Row(Mapping(11, 10, true), additional), additional);

            Assert.That(apiConn.Queries, Is.EqualTo(new List<string>
            {
                FlowQueries.getFlowNwObjectMappingsOfManagement, FlowQueries.getFlowNwObjectMappingDependents, FlowMutations.removeFlowNwObjectMapping
            }));
        }

        [Test]
        public async Task RemoveAsync_MakesTheOnlyRemainingGroupLeadingWhenTheLeadingGroupWasReset()
        {
            MappingApiConn apiConn = new() { Dependents = [WithServiceGroups(10, 7, (40, true))] };
            apiConn.CurrentMappings[(10, 5)] = Current(10, (11, true));
            apiConn.CurrentMappings[(10, 7)] = [WithServiceGroups(10, 7, (41, false))];
            FlowObjectMappingRow mapping = Mapping(11, 10, true);

            await FlowCustomObjectMappings.RemoveAsync(apiConn, FlowObjectMappingKind.Service, Row(mapping), mapping);

            Assert.That(apiConn.Queries, Is.EqualTo(new List<string>
            {
                FlowQueries.getFlowSvcObjectMappingsOfManagement, FlowQueries.getFlowSvcObjectMappingDependents, FlowMutations.removeFlowSvcObjectMapping,
                FlowQueries.getFlowSvcGroupMappingsOfManagement, FlowMutations.setFlowSvcGroupLeading
            }));
            Assert.That(apiConn.Calls[3].Variables, Is.EqualTo(new Dictionary<string, object?> { ["mgmId"] = 10, ["flowObjectId"] = 7L }));
            Assert.That(apiConn.Calls[4].Variables, Is.EqualTo(new Dictionary<string, object?> { ["mgmId"] = 10, ["objectId"] = 41L, ["flowObjectId"] = 7L }));
        }

        [Test]
        public async Task RemoveAsync_LeavesSeveralRemainingGroupsAsDuplicate()
        {
            MappingApiConn apiConn = new() { Dependents = [WithNetworkGroups(10, 8, (50, true))] };
            apiConn.CurrentMappings[(10, 5)] = Current(10, (11, false));
            apiConn.CurrentMappings[(10, 8)] = [WithNetworkGroups(10, 8, (51, false), (52, false))];
            FlowObjectMappingRow mapping = Mapping(11, 10, false);

            await FlowCustomObjectMappings.RemoveAsync(apiConn, FlowObjectMappingKind.NetworkObject, Row(mapping), mapping);

            Assert.That(apiConn.Queries, Is.EqualTo(new List<string>
            {
                FlowQueries.getFlowNwObjectMappingsOfManagement, FlowQueries.getFlowNwObjectMappingDependents, FlowMutations.removeFlowNwObjectMapping,
                FlowQueries.getFlowNwGroupMappingsOfManagement
            }));
        }

        [Test]
        public async Task RemoveAsync_OfATimeObjectDoesNotLookForGroups()
        {
            MappingApiConn apiConn = new() { Dependents = Managements(10) };
            apiConn.CurrentMappings[(10, 5)] = Current(10, (11, false));
            FlowObjectMappingRow mapping = Mapping(11, 10, false);

            await FlowCustomObjectMappings.RemoveAsync(apiConn, FlowObjectMappingKind.TimeObject, Row(mapping), mapping);

            Assert.That(apiConn.Queries, Is.EqualTo(new List<string>
            {
                FlowQueries.getFlowTimeObjectMappingsOfManagement, FlowQueries.getFlowTimeObjectMappingDependents, FlowMutations.removeFlowTimeObjectMapping
            }));
        }

        [Test]
        [NonParallelizable] // the log is captured by redirecting the process global console output
        public async Task MappingChanges_AreWrittenToTheAuditLog()
        {
            MappingApiConn apiConn = new();
            apiConn.CurrentMappings[(10, 5)] = Current(10, (11, true), (12, false));
            FlowObjectMappingRow leading = Mapping(11, 10, true);
            FlowObjectMappingRow additional = Mapping(12, 10, false);
            FlowCustomObjectRow row = new() { FlowObjectId = 5, Name = "flow-web", Mappings = [leading, additional] };
            UiUser actingUser = new() { Name = "jdoe", Dn = "uid=jdoe,ou=users,dc=fworch,dc=internal" };

            string log = await CaptureLog(async () =>
            {
                await FlowCustomObjectMappings.AssignAsync(apiConn, FlowObjectMappingKind.NetworkObject, 13, 10, row, actingUser);
                await FlowCustomObjectMappings.MakeLeadingAsync(apiConn, FlowObjectMappingKind.NetworkObject, row, additional, actingUser);
                await FlowCustomObjectMappings.RemoveAsync(apiConn, FlowObjectMappingKind.NetworkObject, row, leading);
            });

            Assert.Multiple(() =>
            {
                Assert.That(log, Does.Contain($"Audit - {FlowCustomObjectMappings.kAuditTitle}"));
                Assert.That(log, Does.Contain("Mapped NetworkObject id=13 of management id=10 to flow object flow-web (id=5) as additional object " +
                    "by User: jdoe (DN: uid=jdoe,ou=users,dc=fworch,dc=internal)"));
                Assert.That(log, Does.Contain("Made NetworkObject obj-12 (id=12) of management id=10 the leading object of flow object flow-web (id=5) " +
                    "by User: jdoe (DN: uid=jdoe,ou=users,dc=fworch,dc=internal)"));
                // without an acting user the entry is still written, without a user
                string removeEntry = log.Split("Audit - ").Single(entry => entry.Contains("Removed mapping"));
                Assert.That(removeEntry, Does.Contain("Removed mapping of NetworkObject obj-11 (id=11) of management id=10 to flow object flow-web (id=5)"));
                Assert.That(removeEntry, Does.Not.Contain("by User:"));
            });
        }

        [Test]
        [NonParallelizable] // the log is captured by redirecting the process global console output
        public async Task UnchangedMappings_AreNotWrittenToTheAuditLog()
        {
            MappingApiConn apiConn = new();
            // another admin removed object 2 after the page was loaded
            apiConn.CurrentMappings[(10, 5)] = Current(10, (1, true));
            FlowObjectMappingRow stale = Mapping(2, 10, false);
            FlowCustomObjectRow row = Row(Mapping(1, 10, true), stale);

            string log = await CaptureLog(async () =>
            {
                await FlowCustomObjectMappings.MakeLeadingAsync(apiConn, FlowObjectMappingKind.NetworkObject, row, stale);
                await FlowCustomObjectMappings.RemoveAsync(apiConn, FlowObjectMappingKind.NetworkObject, row, stale);
            });

            Assert.That(log, Does.Not.Contain(FlowCustomObjectMappings.kAuditTitle));
        }

        /// <summary>
        /// Runs the action and returns everything written to the console meanwhile, which includes the log.
        /// </summary>
        private static async Task<string> CaptureLog(Func<Task> action)
        {
            TextWriter originalOut = Console.Out;
            using StringWriter capturedOut = new();
            Console.SetOut(capturedOut);
            try
            {
                await action();
            }
            finally
            {
                Console.SetOut(originalOut);
            }
            return capturedOut.ToString();
        }
    }
}
