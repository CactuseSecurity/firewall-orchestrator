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
    internal sealed class FlowServiceObjectsCustomCreateApiConn : SimulatedApiConnection
    {
        private static readonly List<IpProtocol> kIpProtocols =
        [
            new() { Id = 1, Name = "ICMP" },
            new() { Id = 6, Name = "TCP" },
            new() { Id = 17, Name = "UDP" }
        ];

        public List<string> Queries { get; } = [];
        public string? FailingQuery { get; set; }
        public FlowSvcObjectInsert? InsertedServiceObject { get; private set; }
        public List<(long ServiceId, long FlowSvcobjId, bool ActiveOnMgm)> MappingCalls { get; } = [];
        public List<long> RemovedMappingServiceIds { get; } = [];
        public List<int> DependentManagementIds { get; set; } = [];
        public List<int> RequestedSyncManagementIds { get; } = [];
        public List<FlowSyncSkipCauseEntry> SkipCauses { get; set; } = [];
        public List<FlowSyncRequest> Requests { get; set; } = [];
        public List<FlowSyncStatus> Statuses { get; set; } = [];
        public List<string> FlowSyncRequestMutations { get; } = [];

        private readonly FlowSvcObject flowSvcObject;

        private readonly Management managementOne = new()
        {
            Id = 10,
            Name = "Management",
            Services =
            [
                new()
                {
                    Id = 11,
                    Name = "Service A",
                    Uid = "svc-a",
                    DestinationPort = null,
                    DestinationPortEnd = null,
                    ProtoId = 6,
                    FlowServiceObjectId = null,
                    Type = new NetworkServiceType { Name = ServiceType.SimpleService },
                    FlowActive = false
                },
                new()
                {
                    Id = 12,
                    Name = "Service Group Candidate",
                    Uid = "svc-group",
                    Type = new NetworkServiceType { Name = ServiceType.Group },
                    FlowServiceGroupId = null,
                    FlowActive = false
                },
                new()
                {
                    Id = 13,
                    Name = "Mapped Service",
                    Uid = "svc-mapped",
                    DestinationPort = null,
                    DestinationPortEnd = null,
                    ProtoId = 6,
                    FlowServiceObjectId = 123,
                    Type = new NetworkServiceType { Name = ServiceType.SimpleService },
                    FlowActive = false
                },
                new()
                {
                    Id = 14,
                    Name = "Port Service",
                    Uid = "svc-port",
                    DestinationPort = 8080,
                    DestinationPortEnd = 8080,
                    ProtoId = 6,
                    FlowServiceObjectId = null,
                    Type = new NetworkServiceType { Name = ServiceType.SimpleService },
                    FlowActive = false
                }
            ]
        };

        private readonly Management managementTwo = new()
        {
            Id = 20,
            Name = "Management 2",
            Services =
            [
                new()
                {
                    Id = 21,
                    Name = "Service B",
                    Uid = "svc-b",
                    DestinationPort = null,
                    DestinationPortEnd = null,
                    ProtoId = 17,
                    FlowServiceObjectId = null,
                    Type = new NetworkServiceType { Name = ServiceType.SimpleService },
                    FlowActive = false
                }
            ]
        };

        /// <summary>Places extra services before the original candidates for pagination tests.</summary>
        public void AddServicesBeforeFirstManagementServices(IEnumerable<NetworkService> services)
        {
            managementOne.Services = [.. services, .. managementOne.Services];
        }

        public FlowServiceObjectsCustomCreateApiConn(
            FlowSvcObject? existingFlowSvcObject = null,
            NetworkService? customServiceCandidate = null)
        {
            flowSvcObject = existingFlowSvcObject ?? new FlowSvcObject
            {
                Id = 100,
                Name = "Flow Service Object",
                PortStart = 8080,
                PortEnd = 8080,
                ProtoId = 6,
                Hash = FlowHashGenerator.GenerateSvcObjectHash(6, 8080, 8080),
                State = FlowState.Requested,
                ShowInRequestModule = true
            };
            if (customServiceCandidate != null)
            {
                managementOne.Services[0] = customServiceCandidate;
            }
        }

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            Queries.Add(query);
            if (query == FailingQuery)
            {
                throw new InvalidOperationException($"Simulated failure for {query}");
            }
            if (SimulatedFlowMappings.GetCurrentMappings(query, variables, [managementOne, managementTwo]) is List<Management> currentMappings)
            {
                return Task.FromResult((QueryResponseType)(object)currentMappings);
            }
            if (SimulatedFlowMappings.GetLeadingCall(query, variables) is (long leadingObjectId, long leadingFlowObjectId))
            {
                MappingCalls.Add((leadingObjectId, leadingFlowObjectId, true));
                return Task.FromResult((QueryResponseType)new object());
            }
            if (query == FlowQueries.getFlowServiceObjects)
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowSvcObject> { flowSvcObject });
            }
            if (query == FlowQueries.getFlowSelectableManagements)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Management>
                {
                    new() { Id = 10, Name = "Management" },
                    new() { Id = 20, Name = "Management 2" }
                });
            }
            if (query == StmQueries.getIpProtocols)
            {
                return Task.FromResult((QueryResponseType)(object)new List<IpProtocol>(kIpProtocols));
            }
            if (query == FlowQueries.getFlowCustomServiceCandidates || query == FlowQueries.getFlowCustomServiceNamingCandidates)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Management> { managementOne, managementTwo });
            }
            if (query == FlowQueries.getFlowSyncSkipCauses)
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowSyncSkipCauseEntry>(SkipCauses));
            }
            if (query == FlowQueries.getFlowSyncRequests)
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowSyncRequest>(Requests));
            }
            if (query == FlowQueries.getFlowSyncStatus)
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowSyncStatus>(Statuses));
            }
            if (query == FlowMutations.requestFlowSync || query == FlowMutations.requestFlowSyncNow)
            {
                FlowSyncRequestMutations.Add(query);
                IEnumerable<object> requests = (IEnumerable<object>)GetAnonymousProperty<object>(variables, "requests");
                RequestedSyncManagementIds.AddRange(requests.Select(request => GetAnonymousProperty<int>(request, "mgm_id")));
                return Task.FromResult((QueryResponseType)(object)new MutationResult { AffectedRows = 1 });
            }
            if (query == FlowQueries.getFlowSvcObjectMappingDependents)
            {
                return Task.FromResult((QueryResponseType)(object)DependentManagementIds.Select(id => new Management { Id = id }).ToList());
            }
            if (query == FlowQueries.insertFlowSvcObjects && typeof(QueryResponseType) == typeof(FlowSvcObjectInsertResult))
            {
                object?[] insertedObjects = GetAnonymousArray(variables, "objects");
                object? firstObject = insertedObjects.FirstOrDefault();
                InsertedServiceObject = new FlowSvcObjectInsert
                {
                    Name = GetAnonymousProperty<string>(firstObject, "Name"),
                    PortStart = GetAnonymousNullableProperty<int>(firstObject, "PortStart"),
                    PortEnd = GetAnonymousNullableProperty<int>(firstObject, "PortEnd"),
                    IpProtoId = GetAnonymousProperty<int>(firstObject, "IpProtoId"),
                    SvcObjHash = GetAnonymousProperty<string>(firstObject, "SvcObjHash"),
                    State = GetAnonymousProperty<string>(firstObject, "State"),
                    RemovedDate = null,
                    ShowInRequestModule = GetAnonymousProperty<bool>(firstObject, "ShowInRequestModule")
                };
                return Task.FromResult((QueryResponseType)(object)new FlowSvcObjectInsertResult
                {
                    Returning =
                    [
                        new FlowSvcObject
                        {
                            Id = 900,
                            Name = InsertedServiceObject.Name ?? "",
                            PortStart = InsertedServiceObject.PortStart,
                            PortEnd = InsertedServiceObject.PortEnd,
                            ProtoId = InsertedServiceObject.IpProtoId,
                            Hash = InsertedServiceObject.SvcObjHash ?? "",
                            State = InsertedServiceObject.State ?? FlowState.Implemented,
                            ShowInRequestModule = InsertedServiceObject.ShowInRequestModule
                        }
                    ]
                });
            }
            if (query == FlowMutations.removeFlowSvcObjectMapping)
            {
                RemovedMappingServiceIds.Add(GetAnonymousProperty<long>(variables, "svcId"));
                return Task.FromResult((QueryResponseType)(object)new NetworkService());
            }
            if (query == FlowMutations.upsertFlowSvcObjectMapping && (typeof(QueryResponseType) == typeof(NetworkService) || typeof(QueryResponseType) == typeof(object)))
            {
                long serviceId = GetAnonymousProperty<long>(variables, "svcId");
                long flowSvcobjId = GetAnonymousProperty<long>(variables, "flowSvcobjId");
                bool activeOnMgm = GetAnonymousProperty<bool>(variables, "activeOnMgm");
                MappingCalls.Add((serviceId, flowSvcobjId, activeOnMgm));
                return Task.FromResult((QueryResponseType)(object)new NetworkService
                {
                    Id = serviceId,
                    Name = serviceId == 11 ? "Service A" : "Service B",
                    Uid = serviceId == 11 ? "svc-a" : "svc-b",
                    DestinationPort = null,
                    DestinationPortEnd = null,
                    ProtoId = serviceId == 11 ? 6 : 17,
                    Active = true,
                    Removed = null,
                    FlowServiceObjectId = flowSvcobjId,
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

        private static T? GetAnonymousNullableProperty<T>(object? variables, string propertyName)
            where T : struct
        {
            if (variables == null)
            {
                throw new InvalidOperationException($"Missing variables for {propertyName}");
            }

            object? value = variables.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase)?.GetValue(variables);
            return value == null ? null : (T)value;
        }

        private static object?[] GetAnonymousArray(object? variables, string propertyName)
        {
            if (variables == null)
            {
                throw new InvalidOperationException($"Missing variables for {propertyName}");
            }

            return (object?[])(variables.GetType().GetProperty(propertyName)?.GetValue(variables)
                ?? throw new InvalidOperationException($"Missing property {propertyName}"));
        }
    }

    internal sealed class FlowServiceObjectsProtocolOnlyApiConn : SimulatedApiConnection
    {
        private static readonly List<IpProtocol> kIpProtocols =
        [
            new() { Id = 1, Name = "ICMP" },
            new() { Id = 6, Name = "TCP" },
            new() { Id = 17, Name = "UDP" }
        ];

        public List<string> Queries { get; } = [];
        public FlowSvcObjectInsert? InsertedServiceObject { get; private set; }
        public List<(long ServiceId, long FlowSvcobjId, bool ActiveOnMgm)> MappingCalls { get; } = [];

        private readonly FlowSvcObject flowSvcObject = new()
        {
            Id = 100,
            Name = "Flow Service Object",
            State = FlowState.Requested,
            ShowInRequestModule = true
        };

        private readonly Management management = new()
        {
            Id = 10,
            Name = "Management",
            Services =
            [
                new()
                {
                    Id = 11,
                    Name = "Protocol Only Service",
                    Uid = "svc-proto-only",
                    DestinationPort = null,
                    DestinationPortEnd = null,
                    ProtoId = 1,
                    FlowServiceObjectId = null,
                    FlowActive = false
                }
            ]
        };

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            Queries.Add(query);
            if (SimulatedFlowMappings.GetCurrentMappings(query, variables, [management]) is List<Management> currentMappings)
            {
                return Task.FromResult((QueryResponseType)(object)currentMappings);
            }
            if (SimulatedFlowMappings.GetLeadingCall(query, variables) is (long leadingObjectId, long leadingFlowObjectId))
            {
                MappingCalls.Add((leadingObjectId, leadingFlowObjectId, true));
                return Task.FromResult((QueryResponseType)new object());
            }
            if (query == FlowQueries.getFlowServiceObjects)
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowSvcObject> { flowSvcObject });
            }
            if (query == FlowQueries.getFlowSelectableManagements)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Management> { new() { Id = 10, Name = "Management" } });
            }
            if (query == StmQueries.getIpProtocols)
            {
                return Task.FromResult((QueryResponseType)(object)new List<IpProtocol>(kIpProtocols));
            }
            if (query == FlowQueries.getFlowCustomServiceCandidates || query == FlowQueries.getFlowCustomServiceNamingCandidates)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Management> { management });
            }
            if (query == FlowQueries.insertFlowSvcObjects && typeof(QueryResponseType) == typeof(FlowSvcObjectInsertResult))
            {
                object?[] insertedObjects = GetAnonymousArray(variables, "objects");
                object? firstObject = insertedObjects.FirstOrDefault();
                InsertedServiceObject = new FlowSvcObjectInsert
                {
                    Name = GetAnonymousProperty<string>(firstObject, "Name"),
                    PortStart = GetAnonymousNullableProperty<int>(firstObject, "PortStart"),
                    PortEnd = GetAnonymousNullableProperty<int>(firstObject, "PortEnd"),
                    IpProtoId = GetAnonymousProperty<int>(firstObject, "IpProtoId"),
                    SvcObjHash = GetAnonymousProperty<string>(firstObject, "SvcObjHash"),
                    State = GetAnonymousProperty<string>(firstObject, "State"),
                    RemovedDate = null,
                    ShowInRequestModule = GetAnonymousProperty<bool>(firstObject, "ShowInRequestModule")
                };
                return Task.FromResult((QueryResponseType)(object)new FlowSvcObjectInsertResult
                {
                    Returning =
                    [
                        new FlowSvcObject
                        {
                            Id = 900,
                            Name = InsertedServiceObject.Name ?? "",
                            PortStart = InsertedServiceObject.PortStart,
                            PortEnd = InsertedServiceObject.PortEnd,
                            ProtoId = InsertedServiceObject.IpProtoId,
                            Hash = InsertedServiceObject.SvcObjHash ?? "",
                            State = InsertedServiceObject.State ?? FlowState.Implemented,
                            ShowInRequestModule = InsertedServiceObject.ShowInRequestModule
                        }
                    ]
                });
            }
            if (query == FlowMutations.upsertFlowSvcObjectMapping && typeof(QueryResponseType) == typeof(NetworkService))
            {
                long serviceId = GetAnonymousProperty<long>(variables, "svcId");
                long flowSvcobjId = GetAnonymousProperty<long>(variables, "flowSvcobjId");
                bool activeOnMgm = GetAnonymousProperty<bool>(variables, "activeOnMgm");
                MappingCalls.Add((serviceId, flowSvcobjId, activeOnMgm));
                return Task.FromResult((QueryResponseType)(object)new NetworkService
                {
                    Id = serviceId,
                    Name = "Protocol Only Service",
                    Uid = "svc-proto-only",
                    DestinationPort = null,
                    DestinationPortEnd = null,
                    Active = true,
                    Removed = null,
                    FlowServiceObjectId = flowSvcobjId,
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

        private static T? GetAnonymousNullableProperty<T>(object? variables, string propertyName)
            where T : struct
        {
            if (variables == null)
            {
                throw new InvalidOperationException($"Missing variables for {propertyName}");
            }

            object? value = variables.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase)?.GetValue(variables);
            return value == null ? null : (T)value;
        }

        private static object?[] GetAnonymousArray(object? variables, string propertyName)
        {
            if (variables == null)
            {
                throw new InvalidOperationException($"Missing variables for {propertyName}");
            }

            return (object?[])(variables.GetType().GetProperty(propertyName)?.GetValue(variables)
                ?? throw new InvalidOperationException($"Missing property {propertyName}"));
        }
    }

    internal sealed class FlowServiceObjectsDuplicateResolverApiConn : SimulatedApiConnection
    {
        private static readonly List<IpProtocol> kIpProtocols =
        [
            new() { Id = 1, Name = "ICMP" },
            new() { Id = 6, Name = "TCP" },
            new() { Id = 17, Name = "UDP" }
        ];

        public List<string> Queries { get; } = [];
        public List<(long ServiceId, long FlowSvcobjId, bool ActiveOnMgm)> MappingCalls { get; } = [];
        public FlowSvcObjectInsert? InsertedServiceObject { get; private set; }

        private readonly FlowSvcObject flowSvcObject = new()
        {
            Id = 100,
            Name = "Flow Service Object",
            PortStart = 80,
            PortEnd = 80,
            ProtoId = 6,
            State = FlowState.Requested,
            ShowInRequestModule = true
        };

        private readonly Management management = new()
        {
            Id = 10,
            Name = "Management",
            Services =
            [
                new()
                {
                    Id = 11,
                    Name = "Service A",
                    Uid = "svc-a",
                    DestinationPort = 80,
                    DestinationPortEnd = 80,
                    ProtoId = 6,
                    FlowServiceObjectId = 100,
                    FlowActive = false
                },
                new()
                {
                    Id = 12,
                    Name = "Service B",
                    Uid = "svc-b",
                    DestinationPort = 80,
                    DestinationPortEnd = 80,
                    ProtoId = 6,
                    FlowServiceObjectId = 100,
                    FlowActive = false
                }
            ]
        };

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            Queries.Add(query);
            if (SimulatedFlowMappings.GetCurrentMappings(query, variables, [management]) is List<Management> currentMappings)
            {
                return Task.FromResult((QueryResponseType)(object)currentMappings);
            }
            if (SimulatedFlowMappings.GetLeadingCall(query, variables) is (long leadingObjectId, long leadingFlowObjectId))
            {
                MappingCalls.Add((leadingObjectId, leadingFlowObjectId, true));
                return Task.FromResult((QueryResponseType)new object());
            }
            if (query == FlowQueries.getFlowServiceObjects)
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowSvcObject> { flowSvcObject });
            }
            if (query == FlowQueries.getFlowSelectableManagements)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Management> { new() { Id = 10, Name = "Management" } });
            }
            if (query == StmQueries.getIpProtocols)
            {
                return Task.FromResult((QueryResponseType)(object)new List<IpProtocol>(kIpProtocols));
            }
            if (query == FlowQueries.getFlowCustomServiceCandidates || query == FlowQueries.getFlowCustomServiceNamingCandidates)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Management> { management });
            }
            if (query == FlowQueries.insertFlowSvcObjects && typeof(QueryResponseType) == typeof(FlowSvcObjectInsertResult))
            {
                object?[] insertedObjects = GetAnonymousArray(variables, "objects");
                object? firstObject = insertedObjects.FirstOrDefault();
                InsertedServiceObject = new FlowSvcObjectInsert
                {
                    Name = GetAnonymousProperty<string>(firstObject, "Name"),
                    PortStart = GetAnonymousNullableProperty<int>(firstObject, "PortStart"),
                    PortEnd = GetAnonymousNullableProperty<int>(firstObject, "PortEnd"),
                    IpProtoId = GetAnonymousProperty<int>(firstObject, "IpProtoId"),
                    SvcObjHash = GetAnonymousProperty<string>(firstObject, "SvcObjHash"),
                    State = GetAnonymousProperty<string>(firstObject, "State"),
                    RemovedDate = null,
                    ShowInRequestModule = GetAnonymousProperty<bool>(firstObject, "ShowInRequestModule")
                };
                return Task.FromResult((QueryResponseType)(object)new FlowSvcObjectInsertResult
                {
                    Returning =
                    [
                        new FlowSvcObject
                        {
                            Id = 900,
                            Name = InsertedServiceObject.Name ?? "",
                            PortStart = InsertedServiceObject.PortStart,
                            PortEnd = InsertedServiceObject.PortEnd,
                            ProtoId = InsertedServiceObject.IpProtoId,
                            Hash = InsertedServiceObject.SvcObjHash ?? "",
                            State = InsertedServiceObject.State ?? FlowState.Implemented,
                            ShowInRequestModule = InsertedServiceObject.ShowInRequestModule
                        }
                    ]
                });
            }
            if (query == FlowMutations.upsertFlowSvcObjectMapping)
            {
                long serviceId = GetAnonymousProperty<long>(variables, "svcId");
                long flowSvcobjId = GetAnonymousProperty<long>(variables, "flowSvcobjId");
                bool activeOnMgm = GetAnonymousProperty<bool>(variables, "activeOnMgm");
                MappingCalls.Add((serviceId, flowSvcobjId, activeOnMgm));
                if (typeof(QueryResponseType) != typeof(NetworkService))
                {
                    // the mapping service of the custom objects and the catalog does not read the result
                    return Task.FromResult((QueryResponseType)new object());
                }
                return Task.FromResult((QueryResponseType)(object)new NetworkService
                {
                    Id = serviceId,
                    Name = serviceId == 11 ? "Service A" : "Service B",
                    Uid = serviceId == 11 ? "svc-a" : "svc-b",
                    DestinationPort = 80,
                    DestinationPortEnd = 80,
                    Active = true,
                    Removed = null,
                    FlowServiceObjectId = flowSvcobjId,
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

        private static T? GetAnonymousNullableProperty<T>(object? variables, string propertyName)
            where T : struct
        {
            if (variables == null)
            {
                throw new InvalidOperationException($"Missing variables for {propertyName}");
            }

            object? value = variables.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase)?.GetValue(variables);
            return value == null ? null : (T)value;
        }

        private static object?[] GetAnonymousArray(object? variables, string propertyName)
        {
            if (variables == null)
            {
                throw new InvalidOperationException($"Missing variables for {propertyName}");
            }

            return (object?[])(variables.GetType().GetProperty(propertyName)?.GetValue(variables)
                ?? throw new InvalidOperationException($"Missing property {propertyName}"));
        }
    }

    internal sealed class FlowServiceObjectsUnnamedDuplicateResolverApiConn : SimulatedApiConnection
    {
        private static readonly List<IpProtocol> kIpProtocols =
        [
            new() { Id = 1, Name = "ICMP" },
            new() { Id = 6, Name = "TCP" },
            new() { Id = 17, Name = "UDP" }
        ];

        public List<string> Queries { get; } = [];
        public List<(long ServiceId, long FlowSvcobjId, bool ActiveOnMgm)> MappingCalls { get; } = [];
        public string? UpdatedFlowObjectName { get; private set; }

        private readonly FlowSvcObject flowSvcObject = new()
        {
            Id = 100,
            Name = "",
            PortStart = 80,
            PortEnd = 80,
            ProtoId = 6,
            State = FlowState.Requested,
            ShowInRequestModule = true
        };

        private readonly Management management = new()
        {
            Id = 10,
            Name = "Management",
            Services =
            [
                new()
                {
                    Id = 11,
                    Name = "Service A",
                    Uid = "svc-a",
                    DestinationPort = 80,
                    DestinationPortEnd = 80,
                    ProtoId = 6,
                    FlowServiceObjectId = 100,
                    FlowActive = false
                },
                new()
                {
                    Id = 12,
                    Name = "Service B",
                    Uid = "svc-b",
                    DestinationPort = 80,
                    DestinationPortEnd = 80,
                    ProtoId = 6,
                    FlowServiceObjectId = 100,
                    FlowActive = false
                }
            ]
        };

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            Queries.Add(query);
            if (SimulatedFlowMappings.GetCurrentMappings(query, variables, [management]) is List<Management> currentMappings)
            {
                return Task.FromResult((QueryResponseType)(object)currentMappings);
            }
            if (SimulatedFlowMappings.GetLeadingCall(query, variables) is (long leadingObjectId, long leadingFlowObjectId))
            {
                MappingCalls.Add((leadingObjectId, leadingFlowObjectId, true));
                return Task.FromResult((QueryResponseType)new object());
            }
            if (query == FlowQueries.getFlowServiceObjects)
            {
                return Task.FromResult((QueryResponseType)(object)new List<FlowSvcObject> { flowSvcObject });
            }
            if (query == FlowQueries.getFlowSelectableManagements)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Management> { new() { Id = 10, Name = "Management" } });
            }
            if (query == StmQueries.getIpProtocols)
            {
                return Task.FromResult((QueryResponseType)(object)new List<IpProtocol>(kIpProtocols));
            }
            if (query == FlowQueries.getFlowCustomServiceCandidates || query == FlowQueries.getFlowCustomServiceNamingCandidates)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Management> { management });
            }
            if (query == FlowMutations.upsertFlowSvcObjectMapping && typeof(QueryResponseType) == typeof(NetworkService))
            {
                long serviceId = GetAnonymousProperty<long>(variables, "svcId");
                long flowSvcobjId = GetAnonymousProperty<long>(variables, "flowSvcobjId");
                bool activeOnMgm = GetAnonymousProperty<bool>(variables, "activeOnMgm");
                MappingCalls.Add((serviceId, flowSvcobjId, activeOnMgm));
                return Task.FromResult((QueryResponseType)(object)new NetworkService
                {
                    Id = serviceId,
                    Name = serviceId == 11 ? "Service A" : "Service B",
                    Uid = serviceId == 11 ? "svc-a" : "svc-b",
                    DestinationPort = 80,
                    DestinationPortEnd = 80,
                    Active = true,
                    Removed = null,
                    FlowServiceObjectId = flowSvcobjId,
                    FlowActive = activeOnMgm
                });
            }
            if (query == FlowQueries.getFlowSvcObjectNamingCandidates)
            {
                // the flow object as the database holds it after the mapping calls of the duplicate resolver
                List<FlowNamingCandidate> candidates =
                [
                    new()
                    {
                        Id = flowSvcObject.Id,
                        Name = flowSvcObject.Name,
                        Mappings = [.. management.Services.Select(service => new FlowNamingMapping
                        {
                            ManagementId = management.Id,
                            Name = service.Name,
                            FlowActive = MappingCalls.LastOrDefault(call => call.ServiceId == service.Id).ActiveOnMgm
                        })]
                    }
                ];
                return Task.FromResult((QueryResponseType)(object)candidates);
            }
            if (query == FlowMutations.updateFlowSvcObjects)
            {
                List<object> updates = GetAnonymousProperty<List<object>>(variables, "updates");
                object set = updates[0].GetType().GetProperty("_set")?.GetValue(updates[0]) ?? throw new InvalidOperationException("Missing _set");
                UpdatedFlowObjectName = (string?)set.GetType().GetProperty("name")?.GetValue(set);
                return Task.FromResult((QueryResponseType)(object)new List<MutationResult> { new() { AffectedRows = updates.Count } });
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
