using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Test.Mocks;
using System.Linq;
using System.Reflection;


namespace FWO.Test
{
    internal sealed class FlowNetworkObjectsNamingApiConn : SimulatedApiConnection
    {
        public List<string> Queries { get; } = [];
        public List<string> UpdatedFlowObjectNames { get; } = [];
        public List<string> FailedQueries { get; } = [];
        public int CustomObjectCandidateQueryCount { get; private set; }
        public int? BatchAffectedRowsOverride { get; set; }
        public string? FailingQuery { get; set; }
        public bool ReturnEmptyInsertResult { get; set; }
        public List<FlowSyncSkipCauseEntry> SkipCauses { get; set; } = [];
        public bool OfferGlobalManagementForCustomObjects { get; set; }

        /// <summary>
        /// Naming candidates per naming query of FlowNaming. By default flow object 100 has no name and the leading object
        /// of the global management gives it one.
        /// </summary>
        public Dictionary<string, List<FlowNamingCandidate>> NamingCandidatesByQuery { get; } = new()
        {
            [FlowQueries.getFlowNwObjectNamingCandidates] =
            [
                new FlowNamingCandidate
                {
                    Id = 100,
                    Name = null,
                    Mappings = [new() { ManagementId = 20, Name = "Global Object Name", FlowActive = true }]
                }
            ]
        };

        private static readonly HashSet<string> kNamingCandidateQueries =
        [
            FlowQueries.getFlowNwObjectNamingCandidates,
            FlowQueries.getFlowNwGroupNamingCandidates,
            FlowQueries.getFlowSvcObjectNamingCandidates,
            FlowQueries.getFlowSvcGroupNamingCandidates,
            FlowQueries.getFlowTimeObjectNamingCandidates
        ];

        private readonly FlowNwObject flowNwObject = new()
        {
            Id = 100,
            Name = "",
            IpStart = "192.0.2.10/32",
            IpEnd = "192.0.2.20/32",
            Hash = "hash-100",
            State = FlowState.Requested,
            ShowInRequestModule = false,
            Objects = []
        };

        private readonly Management localManagement = new()
        {
            Id = 10,
            Name = "A Management",
            Objects =
            [
                new NetworkObject
                {
                    Id = 1,
                    Name = "",
                    IP = null!,
                    IpEnd = null!,
                    Uid = "local-1",
                    Active = true,
                    FlowNetworkObjectId = null,
                    FlowActive = false,
                    Type = new NetworkObjectType { Id = 1, Name = "host" }
                },
                new NetworkObject
                {
                    Id = 3,
                    Name = "Second Local Object",
                    IP = null!,
                    IpEnd = null!,
                    Uid = "local-2",
                    Active = true,
                    FlowNetworkObjectId = null,
                    FlowActive = false,
                    Type = new NetworkObjectType { Id = 1, Name = "host" }
                }
            ]
        };

        private readonly Management globalManagement = new()
        {
            Id = 20,
            Name = "Global Management",
            Objects =
            [
                new NetworkObject
                {
                    Id = 2,
                    Name = "Global Object Name",
                    IP = "",
                    IpEnd = "",
                    Uid = "global-1",
                    Active = true,
                    FlowNetworkObjectId = 100,
                    FlowActive = false,
                    Type = new NetworkObjectType { Id = 1, Name = "host" }
                }
            ]
        };

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            Queries.Add(query);
            if (query == FailingQuery)
            {
                FailedQueries.Add(query);
                throw new InvalidOperationException($"Simulated failure for {query}");
            }
            if (SimulatedFlowMappings.GetCurrentMappings(query, variables, [localManagement, globalManagement]) is List<Management> currentMappings)
            {
                return Task.FromResult((QueryResponseType)(object)currentMappings);
            }
            if (query == FlowQueries.getFlowSelectableManagements)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Management>
                {
                    localManagement,
                    globalManagement
                });
            }
            if (query == FlowQueries.getFlowNwObjectCatalog)
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowNwObject> { flowNwObject });
            }
            if (query == FlowQueries.getFlowAddressGroups)
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowNwGroup>());
            }
            if (query == FlowQueries.getFlowServiceObjects)
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowSvcObject>());
            }
            if (query == FlowQueries.getFlowServiceGroups)
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowSvcGroup>());
            }
            if (query == FlowQueries.getFlowTimeObjects)
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowTimeObject>());
            }
            if (kNamingCandidateQueries.Contains(query))
            {
                return Task.FromResult((QueryResponseType)(object)NamingCandidatesByQuery.GetValueOrDefault(query, []));
            }
            if (query == FlowQueries.getFlowCustomObjectCandidates)
            {
                CustomObjectCandidateQueryCount++;
                List<Management> candidates = OfferGlobalManagementForCustomObjects
                    ? [localManagement, globalManagement] : [localManagement];
                return Task.FromResult((QueryResponseType)(object)candidates);
            }
            if (query == FlowQueries.getFlowSyncSkipCauses)
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowSyncSkipCauseEntry>(SkipCauses));
            }
            if (query == FlowQueries.getFlowCustomObjectNamingCandidates)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Management>
                {
                    localManagement,
                    globalManagement
                });
            }
            if (query == FlowQueries.getFlowCustomServiceCandidates)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Management>());
            }
            if (query == FlowQueries.getFlowCustomServiceNamingCandidates)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Management>());
            }
            if (query == FlowQueries.getFlowCustomTimeObjectCandidates)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Management>());
            }
            if (query == FlowQueries.getFlowCustomTimeObjectNamingCandidates)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Management>());
            }
            if (query == FlowMutations.updateFlowNwObject)
            {
                return Task.FromResult((QueryResponseType)(object)new FlowNwObject
                {
                    Id = GetAnonymousProperty<long>(variables, "nwobjId"),
                    Name = GetAnonymousProperty<string>(variables, "name"),
                    ShowInRequestModule = GetAnonymousProperty<bool>(variables, "showInRequestModule"),
                    State = FlowState.Requested
                });
            }
            if (query == FlowMutations.updateFlowNwObjectVisibility)
            {
                return Task.FromResult((QueryResponseType)(object)new FlowNwObject
                {
                    Id = GetAnonymousProperty<long>(variables, "nwobjId"),
                    Name = flowNwObject.Name,
                    ShowInRequestModule = GetAnonymousProperty<bool>(variables, "showInRequestModule"),
                    State = flowNwObject.State
                });
            }
            if (query == FlowMutations.insertFlowNwObject)
            {
                FlowNwObjectInsertResult result = new();
                if (!ReturnEmptyInsertResult)
                {
                    result.Returning.Add(new FlowNwObject
                    {
                        Id = 900,
                        Name = GetAnonymousProperty<string>(variables, "name"),
                        ShowInRequestModule = GetAnonymousProperty<bool>(variables, "showInRequestModule")
                    });
                }
                return Task.FromResult((QueryResponseType)(object)result);
            }
            if (query == FlowMutations.upsertFlowNwObjectMapping)
            {
                long objectId = GetAnonymousProperty<long>(variables, "objId");
                return Task.FromResult((QueryResponseType)(object)new NetworkObject
                {
                    Id = objectId,
                    Name = objectId == 1 ? "" : "Second Local Object",
                    Uid = $"local-{objectId}",
                    FlowNetworkObjectId = GetAnonymousProperty<long>(variables, "flowNwobjId"),
                    FlowActive = GetAnonymousProperty<bool>(variables, "activeOnMgm"),
                    Type = new NetworkObjectType { Id = 1, Name = "host" }
                });
            }
            if ((query == FlowMutations.updateFlowNwObjects || query == FlowMutations.updateFlowNwGroups ||
                query == FlowMutations.updateFlowSvcObjects || query == FlowMutations.updateFlowSvcGroups ||
                query == FlowMutations.updateFlowTimeObjects) && typeof(QueryResponseType) == typeof(List<MutationResult>))
            {
                List<object> updates = GetAnonymousProperty<List<object>>(variables, "updates");
                foreach (object update in updates)
                {
                    object setObject = update.GetType().GetProperty("_set", BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase)?.GetValue(update)
                        ?? throw new InvalidOperationException("Missing _set payload.");
                    string name = (string)(setObject.GetType().GetProperty("name", BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase)?.GetValue(setObject)
                        ?? throw new InvalidOperationException("Missing name payload."));
                    UpdatedFlowObjectNames.Add(name);
                }

                return Task.FromResult((QueryResponseType)(object)new List<MutationResult>
                {
                    new()
                    {
                        AffectedRows = BatchAffectedRowsOverride ?? updates.Count
                    }
                });
            }
            if (query == ConfigQueries.upsertConfigItems)
            {
                return Task.FromResult((QueryResponseType)(object)new object());
            }
            if (query == FlowMutations.resetFlowDB)
            {
                return Task.FromResult((QueryResponseType)(object)new MutationResult { AffectedRows = 1 });
            }

            throw new InvalidOperationException($"Unexpected query: {query}");
        }

        private static T GetAnonymousProperty<T>(object? variables, string propertyName)
        {
            if (variables == null)
            {
                throw new InvalidOperationException($"Missing variables for {propertyName}");
            }

            return (T)(variables.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase)?.GetValue(variables)
                ?? throw new InvalidOperationException($"Missing property {propertyName}"));
        }
    }

    internal sealed class FlowNetworkObjectsDuplicateResolverApiConn : SimulatedApiConnection
    {
        public List<string> Queries { get; } = [];
        public List<(long ObjectId, long FlowNwobjId, bool ActiveOnMgm)> MappingCalls { get; } = [];
        public string? FailingQuery { get; set; }
        /// <summary>Naming candidates per naming query of FlowNaming; a naming query without an entry finds none.</summary>
        public Dictionary<string, List<FlowNamingCandidate>> NamingCandidatesByQuery { get; } = [];
        /// <summary>Names written by FlowNaming: mutation, flow object id, new name.</summary>
        public List<(string Mutation, long Id, string Name)> RenamedFlowObjects { get; } = [];
        private readonly Management customObjectManagement;

        private readonly FlowNwObject flowNwObject = new()
        {
            Id = 100,
            Name = "Flow Object",
            IpStart = null,
            IpEnd = null,
            Hash = "hash-100",
            State = FlowState.Implemented,
            ShowInRequestModule = false
        };

        private readonly Management management = new()
        {
            Id = 10,
            Name = "Management",
            Objects =
            [
                new NetworkObject
                {
                    Id = 11,
                    Name = "Object A",
                    IP = "",
                    IpEnd = "",
                    Uid = "obj-a",
                    Active = true,
                    Type = new NetworkObjectType { Id = 1, Name = "host" },
                    FlowNetworkObjectId = 100,
                    FlowActive = false
                },
                new NetworkObject
                {
                    Id = 12,
                    Name = "Object B",
                    IP = "",
                    IpEnd = "",
                    Uid = "obj-b",
                    Active = true,
                    Type = new NetworkObjectType { Id = 1, Name = "host" },
                    FlowNetworkObjectId = 100,
                    FlowActive = false
                },
                new NetworkObject
                {
                    Id = 13,
                    Name = "Object C",
                    IP = null!,
                    IpEnd = null!,
                    Uid = "obj-c",
                    Active = true,
                    Type = new NetworkObjectType { Id = 1, Name = "host" },
                    FlowNetworkObjectId = null,
                    FlowActive = false
                },
                new NetworkObject
                {
                    Id = 14,
                    Name = "Object D",
                    IP = null!,
                    IpEnd = null!,
                    Uid = "obj-d",
                    Active = true,
                    Type = new NetworkObjectType { Id = 1, Name = "host" },
                    FlowNetworkObjectId = null,
                    FlowActive = false
                },
                new NetworkObject
                {
                    Id = 15,
                    Name = "Group Candidate",
                    IP = null!,
                    IpEnd = null!,
                    Uid = "group-candidate",
                    Active = true,
                    Type = new NetworkObjectType { Id = 2, Name = ObjectType.Group },
                    FlowNetworkObjectId = null,
                    FlowActive = false
                },
                new NetworkObject
                {
                    Id = 16,
                    Name = "Technical Candidate",
                    IP = "192.0.2.16",
                    IpEnd = "",
                    Uid = "technical-candidate",
                    Active = true,
                    Type = new NetworkObjectType { Id = 1, Name = "host" },
                    FlowNetworkObjectId = null,
                    FlowActive = false
                }
            ]
        };

        public FlowNetworkObjectsDuplicateResolverApiConn()
        {
            customObjectManagement = new Management
            {
                Id = management.Id,
                Name = management.Name,
                Objects = management.Objects.Where(nwObject => nwObject.FlowNetworkObjectId == null).ToArray()
            };
        }

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            Queries.Add(query);
            if (query == FailingQuery)
            {
                throw new InvalidOperationException($"Simulated failure for {query}");
            }
            if (SimulatedFlowNamingApiConn.AnswerNaming(query, variables, NamingCandidatesByQuery, RenamedFlowObjects) is object namingResult)
            {
                return Task.FromResult((QueryResponseType)namingResult);
            }
            if (SimulatedFlowMappings.GetCurrentMappings(query, variables, [customObjectManagement, management]) is List<Management> currentMappings)
            {
                return Task.FromResult((QueryResponseType)(object)currentMappings);
            }
            if (SimulatedFlowMappings.GetLeadingCall(query, variables) is (long leadingObjectId, long leadingFlowObjectId))
            {
                MappingCalls.Add((leadingObjectId, leadingFlowObjectId, true));
                return Task.FromResult((QueryResponseType)new object());
            }
            if (query == FlowMutations.updateFlowNwObject)
            {
                return Task.FromResult((QueryResponseType)(object)new FlowNwObject
                {
                    Id = GetAnonymousProperty<long>(variables, "nwobjId"),
                    Name = GetAnonymousProperty<string>(variables, "name"),
                    ShowInRequestModule = GetAnonymousProperty<bool>(variables, "showInRequestModule")
                });
            }
            if (query == FlowQueries.getFlowSelectableManagements)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Management> { new() { Id = 10, Name = "Management" } });
            }
            if (query == FlowQueries.getFlowNwObjectCatalog)
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowNwObject> { flowNwObject });
            }
            if (query == FlowQueries.getFlowCustomObjectCandidates)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Management> { customObjectManagement });
            }
            if (query == FlowQueries.getFlowCustomObjectNamingCandidates)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Management> { management });
            }
            if (query == FlowMutations.upsertFlowNwObjectMapping && typeof(QueryResponseType) == typeof(NetworkObject))
            {
                long objectId = GetAnonymousProperty<long>(variables, "objId");
                long flowNwobjId = GetAnonymousProperty<long>(variables, "flowNwobjId");
                bool activeOnMgm = GetAnonymousProperty<bool>(variables, "activeOnMgm");
                MappingCalls.Add((objectId, flowNwobjId, activeOnMgm));
                return Task.FromResult((QueryResponseType)(object)new NetworkObject
                {
                    Id = objectId,
                    Name = objectId == 11 ? "Object A" : "Object B",
                    IP = "",
                    IpEnd = "",
                    Uid = objectId == 11 ? "obj-a" : "obj-b",
                    Active = true,
                    Removed = null,
                    FlowNetworkObjectId = flowNwobjId,
                    FlowActive = activeOnMgm
                });
            }

            throw new InvalidOperationException($"Unexpected query: {query}");
        }

        private static T GetAnonymousProperty<T>(object? variables, string propertyName)
        {
            if (variables == null)
            {
                throw new InvalidOperationException($"Missing variables for {propertyName}");
            }

            return (T)(variables.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase)?.GetValue(variables)
                ?? throw new InvalidOperationException($"Missing property {propertyName}"));
        }
    }
}
