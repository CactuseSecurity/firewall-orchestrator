using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Config.Api.Data;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.RulePositioning;
using FWO.Data.RulePositioning.CheckPoint;
using FWO.Data.Workflow;
using FWO.Data.Modelling;
using FWO.Services;
using FWO.Services.Workflow;
using FWO.Test.Mocks;
using GraphQL;
using GraphQL.Client.Serializer.Newtonsoft;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using System.Reflection;

namespace FWO.Test
{
    [TestFixture]
    internal class WfDbAccessTest
    {
        private sealed class WfDbAccessTestApiConn : SimulatedApiConnection
        {
            public List<long> RegisteredTicketIds { get; set; } = [];
            public List<WfTicket> Tickets { get; set; } = [];
            public WfTicket Ticket { get; set; } = new();
            public bool FindRuleUidHasMatch { get; set; }
            public long NewTicketId { get; set; } = 101;
            public long UpdatedTicketId { get; set; } = 101;
            public long UpdatedApprovalId { get; set; } = 301;
            public bool ThrowOnNewTicket { get; set; }
            public string ActRole { get; set; } = "";

            public override string GetActRole()
            {
                return ActRole;
            }
            public bool ReturnNullNewTicketIds { get; set; }
            public long NewCommentId { get; set; } = 601;
            public long NewImplTaskId { get; set; } = 401;
            public long UpdatedImplTaskId { get; set; } = 402;
            public long DeletedImplTaskId { get; set; } = 403;

            /// <summary>Implementation tasks the read of the stored rule position returns, none by default.</summary>
            public List<WfImplTask> StoredRulePositioning { get; set; } = [];
            public bool ThrowOnRulePositioningRead { get; set; }
            public List<object?> RulePositioningReadVariables { get; } = [];
            public bool ReturnNullNewImplTaskIds { get; set; }
            public long NewImplElementId { get; set; } = 501;
            public long UpdatedImplElementId { get; set; } = 502;
            public long DeletedImplElementId { get; set; } = 503;
            public bool ReturnNullNewImplElementIds { get; set; }
            public long NewReqTaskId { get; set; } = 201;
            public long UpdatedReqTaskId { get; set; } = 202;
            public long UpdatedReqTaskAdditionalInfoId { get; set; } = 203;
            public long UpdatedImplTaskAdditionalInfoId { get; set; } = 300;
            public string? LastImplTaskAdditionalInfo { get; private set; }
            public bool ImplTaskAdditionalInfoUpdateFails { get; set; }
            public long DeletedReqTaskId { get; set; } = 204;
            public bool ReturnNullNewReqTaskIds { get; set; }
            public long NewReqElementId { get; set; } = 301;
            public long UpdatedReqElementId { get; set; } = 302;
            public long DeletedReqElementId { get; set; } = 303;
            public bool ReturnNullNewReqElementIds { get; set; }
            public List<FlowNwObject> LiveFlowNwObjects { get; set; } = [];
            public List<FlowSvcObject> LiveFlowSvcObjects { get; set; } = [];

            /// <summary>
            /// Lets the Flow catalog lookup fail the way a transient api or permission error would.
            /// </summary>
            public bool FlowCatalogQueryFails { get; set; }
            public int NewReqTaskCallCount { get; private set; }
            public int UpdateReqTaskCallCount { get; private set; }
            public int UpdateReqTaskStateCallCount { get; private set; }
            public int UpdateReqTaskAdditionalInfoCallCount { get; private set; }
            public int UpdateImplTaskAdditionalInfoCallCount { get; private set; }
            public int DeleteReqTaskCallCount { get; private set; }
            public int NewReqElementCallCount { get; private set; }
            public int UpdateReqElementCallCount { get; private set; }
            public int UpdateReqElementObjectTaskIdCallCount { get; private set; }
            public object? LastUpdateReqElementObjectTaskIdVariables { get; private set; }
            public bool ThrowOnUpdateReqElementObjectTaskId { get; set; }
            public bool ReturnWrongUpdateReqElementObjectTaskId { get; set; }
            public int DeleteReqElementCallCount { get; private set; }
            public int NewImplTaskCallCount { get; private set; }
            public int UpdateImplTaskCallCount { get; private set; }
            public int UpdateImplTaskStateCallCount { get; private set; }
            public int DeleteImplTaskCallCount { get; private set; }
            public int NewImplElementCallCount { get; private set; }
            public int UpdateImplElementCallCount { get; private set; }
            public int DeleteImplElementCallCount { get; private set; }
            public int NewCommentCallCount { get; private set; }
            public int AssignImplCommentCallCount { get; private set; }
            public int UpdateTicketStateCallCount { get; private set; }

            /// <summary>
            /// Rows the guarded ticket state write reports as changed; 0 simulates a ticket that has left the expected state.
            /// </summary>
            public int TicketStateAffectedRows { get; set; } = 1;
            public List<object?> TicketStateWriteVariables { get; } = [];
            public int AddHistoryEntryCallCount { get; private set; }
            public object? LastUpdateTicketVariables { get; private set; }
            public object? LastHistoryVariables { get; private set; }
            public List<object?> HistoryVariables { get; } = [];
            public string? LastHistoryQuery { get; private set; }
            public string? LastTicketQuery { get; private set; }
            public object? LastTicketQueryVariables { get; private set; }

            /// <summary>Returns only the tickets in the state range of the query, as the database does.</summary>
            public bool FilterTicketsByStateRange { get; init; }

            private List<WfTicket> TicketsInStateRange(object? variables)
            {
                JToken stateRange = JObject.FromObject(variables!)["stateRange"]!;
                int? lowerBound = (int?)stateRange["_gte"];
                int? upperBound = (int?)stateRange["_lt"];
                return [.. Tickets.Where(ticket => (lowerBound == null || ticket.StateId >= lowerBound) && (upperBound == null || ticket.StateId < upperBound))];
            }
            public long NewApprovalId { get; set; } = 301;
            public int GetTicketByIdCallCount { get; private set; }
            public bool ThrowOnGetTicketById { get; set; }
            public bool ThrowOnAddHistoryEntry { get; set; }
            public List<object?> AlertVariables { get; } = [];

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, FWO.Api.Client.QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == RequestQueries.getOwnerTicketIds)
                {
                    List<TicketId> ids = RegisteredTicketIds.ConvertAll(id => new TicketId { Id = id });
                    return Task.FromResult((T)(object)ids);
                }
                if (query == MonitorQueries.getOpenAlerts)
                {
                    return Task.FromResult((T)(object)new List<Alert>());
                }
                if (query == MonitorQueries.addAlert)
                {
                    AlertVariables.Add(variables);
                    return Task.FromResult((T)(object)new ReturnIdWrapper { ReturnIds = [new ReturnId { NewIdLong = 1 }] });
                }
                if (query == ModellingQueries.addHistoryEntry || query == ModellingQueries.addHistoryEntryAsService)
                {
                    AddHistoryEntryCallCount++;
                    LastHistoryVariables = variables;
                    HistoryVariables.Add(variables);
                    LastHistoryQuery = query;
                    if (ThrowOnAddHistoryEntry)
                    {
                        throw new InvalidOperationException("field 'insert_change_history' not found in type: 'mutation_root'");
                    }
                    return Task.FromResult((T)(object)new ReturnIdWrapper());
                }
                if (query == RequestQueries.getTicketById)
                {
                    GetTicketByIdCallCount++;
                    if (ThrowOnGetTicketById)
                    {
                        throw new InvalidOperationException("ticket could not be read");
                    }
                    return Task.FromResult((T)(object)Ticket);
                }
                if (query == RequestQueries.newTicket)
                {
                    if (ThrowOnNewTicket)
                    {
                        throw new InvalidOperationException("ticket creation failed");
                    }

                    if (ReturnNullNewTicketIds)
                    {
                        return Task.FromResult((T)(object)new ReturnIdWrapper
                        {
                            ReturnIds = null!
                        });
                    }

                    return Task.FromResult((T)(object)new ReturnIdWrapper
                    {
                        ReturnIds = new ReturnId[] { new ReturnId { NewIdLong = NewTicketId } }
                    });
                }
                if (query == RequestQueries.updateTicket)
                {
                    LastUpdateTicketVariables = variables;
                    return Task.FromResult((T)(object)new ReturnId { UpdatedIdLong = UpdatedTicketId });
                }
                if (query == RequestQueries.updateApproval)
                {
                    return Task.FromResult((T)(object)new ReturnId { UpdatedIdLong = UpdatedApprovalId });
                }
                if (query == RequestQueries.newApproval)
                {
                    return Task.FromResult((T)(object)new ReturnIdWrapper
                    {
                        ReturnIds = new ReturnId[] { new ReturnId { NewIdLong = NewApprovalId } }
                    });
                }
                if (query == RequestQueries.updateTicketStateIfUnchanged)
                {
                    UpdateTicketStateCallCount++;
                    TicketStateWriteVariables.Add(variables);
                    return Task.FromResult((T)(object)new ReturnId { AffectedRows = TicketStateAffectedRows });
                }
                if (query == RequestQueries.newImplementationTask)
                {
                    NewImplTaskCallCount++;
                    if (ReturnNullNewImplTaskIds)
                    {
                        return Task.FromResult((T)(object)new ReturnIdWrapper { ReturnIds = null! });
                    }

                    return Task.FromResult((T)(object)new ReturnIdWrapper
                    {
                        ReturnIds = [new ReturnId { NewIdLong = NewImplTaskId, NestedIds = [new ReturnId { NewIdLong = NewImplElementId }] }]
                    });
                }
                if (query == RequestQueries.recordStateChangeExecution)
                {
                    return Task.FromResult((T)(object)new ReturnId { AffectedRows = 1 });
                }
                if (query == RequestQueries.updateImplementationTask)
                {
                    UpdateImplTaskCallCount++;
                    return Task.FromResult((T)(object)new ReturnId { UpdatedIdLong = UpdatedImplTaskId });
                }
                if (query == RequestQueries.getImplTasksRulePositioning)
                {
                    RulePositioningReadVariables.Add(variables);
                    if (ThrowOnRulePositioningRead)
                    {
                        throw new InvalidOperationException("rule position could not be read");
                    }
                    return Task.FromResult((T)(object)StoredRulePositioning);
                }
                if (query == RequestQueries.updateImplementationTaskState)
                {
                    UpdateImplTaskStateCallCount++;
                    return Task.FromResult((T)(object)new ReturnId { UpdatedIdLong = UpdatedImplTaskId });
                }
                if (query == RequestQueries.deleteImplementationTask)
                {
                    DeleteImplTaskCallCount++;
                    return Task.FromResult((T)(object)new ReturnId { DeletedIdLong = DeletedImplTaskId });
                }
                if (query == RequestQueries.newImplementationElement)
                {
                    NewImplElementCallCount++;
                    if (ReturnNullNewImplElementIds)
                    {
                        return Task.FromResult((T)(object)new ReturnIdWrapper { ReturnIds = null! });
                    }

                    return Task.FromResult((T)(object)new ReturnIdWrapper
                    {
                        ReturnIds = new ReturnId[] { new ReturnId { NewIdLong = NewImplElementId } }
                    });
                }
                if (query == RequestQueries.updateImplementationElement)
                {
                    UpdateImplElementCallCount++;
                    return Task.FromResult((T)(object)new ReturnId { UpdatedIdLong = UpdatedImplElementId });
                }
                if (query == RequestQueries.deleteImplementationElement)
                {
                    DeleteImplElementCallCount++;
                    return Task.FromResult((T)(object)new ReturnId { DeletedIdLong = DeletedImplElementId });
                }
                if (query == RequestQueries.newComment)
                {
                    NewCommentCallCount++;
                    return Task.FromResult((T)(object)new ReturnIdWrapper
                    {
                        ReturnIds = new ReturnId[] { new ReturnId { NewIdLong = NewCommentId } }
                    });
                }
                if (query == RequestQueries.addCommentToImplTask)
                {
                    AssignImplCommentCallCount++;
                    return Task.FromResult((T)(object)new ReturnIdWrapper
                    {
                        ReturnIds = []
                    });
                }
                if (query == RequestQueries.newRequestTask)
                {
                    NewReqTaskCallCount++;
                    if (ReturnNullNewReqTaskIds)
                    {
                        return Task.FromResult((T)(object)new ReturnIdWrapper { ReturnIds = null! });
                    }

                    return Task.FromResult((T)(object)new ReturnIdWrapper
                    {
                        ReturnIds = new ReturnId[] { new ReturnId { NewIdLong = NewReqTaskId } }
                    });
                }
                if (query == RequestQueries.updateRequestTask)
                {
                    UpdateReqTaskCallCount++;
                    return Task.FromResult((T)(object)new ReturnId { UpdatedIdLong = UpdatedReqTaskId });
                }
                if (query == RequestQueries.updateRequestTaskState)
                {
                    UpdateReqTaskStateCallCount++;
                    return Task.FromResult((T)(object)new ReturnId { UpdatedIdLong = UpdatedReqTaskId });
                }
                if (query == RequestQueries.updateRequestTaskAdditionalInfo)
                {
                    UpdateReqTaskAdditionalInfoCallCount++;
                    return Task.FromResult((T)(object)new ReturnId { UpdatedIdLong = UpdatedReqTaskAdditionalInfoId });
                }
                if (query == RequestQueries.updateImplementationTaskAdditionalInfo)
                {
                    UpdateImplTaskAdditionalInfoCallCount++;
                    if (ImplTaskAdditionalInfoUpdateFails)
                    {
                        throw new InvalidOperationException("api error");
                    }
                    LastImplTaskAdditionalInfo = variables?.GetType().GetProperty("additionalInfo")?.GetValue(variables) as string;
                    return Task.FromResult((T)(object)new ReturnId { UpdatedIdLong = UpdatedImplTaskAdditionalInfoId });
                }
                if (query == RequestQueries.deleteRequestTask)
                {
                    DeleteReqTaskCallCount++;
                    return Task.FromResult((T)(object)new ReturnId { DeletedIdLong = DeletedReqTaskId });
                }
                if (query == RequestQueries.newRequestElement)
                {
                    NewReqElementCallCount++;
                    if (ReturnNullNewReqElementIds)
                    {
                        return Task.FromResult((T)(object)new ReturnIdWrapper { ReturnIds = null! });
                    }

                    return Task.FromResult((T)(object)new ReturnIdWrapper
                    {
                        ReturnIds = new ReturnId[] { new ReturnId { NewIdLong = NewReqElementId } }
                    });
                }
                if (query == RequestQueries.updateRequestElement)
                {
                    UpdateReqElementCallCount++;
                    return Task.FromResult((T)(object)new ReturnId { UpdatedIdLong = UpdatedReqElementId });
                }
                if (query == RequestQueries.updateRequestElementObjectTaskId)
                {
                    UpdateReqElementObjectTaskIdCallCount++;
                    LastUpdateReqElementObjectTaskIdVariables = variables;
                    if (ThrowOnUpdateReqElementObjectTaskId)
                    {
                        throw new InvalidOperationException("object task reference update failed");
                    }
                    long updatedId = Convert.ToInt64(variables?.GetType().GetProperty("id")?.GetValue(variables));
                    if (ReturnWrongUpdateReqElementObjectTaskId)
                    {
                        updatedId++;
                    }
                    return Task.FromResult((T)(object)new ReturnId { UpdatedIdLong = updatedId });
                }
                if (query == RequestQueries.deleteRequestElement)
                {
                    DeleteReqElementCallCount++;
                    return Task.FromResult((T)(object)new ReturnId { DeletedIdLong = DeletedReqElementId });
                }
                if (query == RequestQueries.getTickets || query == RequestQueries.getTicketsByTicketState
                    || query == RequestQueries.getFullTickets || query == RequestQueries.getFullTicketsByTicketState
                    || query == RequestQueries.getTicketsByParameters)
                {
                    LastTicketQuery = query;
                    LastTicketQueryVariables = variables;
                    return Task.FromResult((T)(object)(FilterTicketsByStateRange ? TicketsInStateRange(variables) : Tickets));
                }
                if (query == ConfigQueries.getConfigItemsByUser)
                {
                    return Task.FromResult((T)(object)Array.Empty<ConfigItem>());
                }
                if (query == RuleQueries.getRuleByUid)
                {
                    List<Rule> rules = FindRuleUidHasMatch ? [new Rule()] : [];
                    return Task.FromResult((T)(object)rules);
                }
                if (query == FlowQueries.getLiveFlowNwObjectIds || query == FlowQueries.getLiveFlowSvcObjectIds)
                {
                    if (FlowCatalogQueryFails)
                    {
                        throw new InvalidOperationException("Flow catalog lookup failed.");
                    }
                    return query == FlowQueries.getLiveFlowNwObjectIds
                        ? Task.FromResult((T)(object)LiveFlowNwObjects)
                        : Task.FromResult((T)(object)LiveFlowSvcObjects);
                }
                throw new AssertionException($"Unexpected query: {query}");
            }
        }

        [TestCase(PhaseVisibilityMode.TicketState, true)]
        [TestCase(PhaseVisibilityMode.TicketState, false)]
        [TestCase(PhaseVisibilityMode.AnyTask, true)]
        public async Task FetchTickets_StateRange_IsOnlyLimitedWithoutAllStates(PhaseVisibilityMode visibilityMode, bool allStates)
        {
            WfDbAccessTestApiConn apiConn = new() { FilterTicketsByStateRange = true };
            apiConn.Tickets.AddRange([new WfTicket { Id = 1, StateId = 5 }, new WfTicket { Id = 2, StateId = int.MaxValue }]);
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 100, false);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, new ActionHandler(apiConn, new WfHandler()), false, WorkflowPhases.request);
            StateMatrix matrix = new() { LowestInputState = 1, LowestEndState = 10, VisibilityMode = visibilityMode };

            List<WfTicket> tickets = await dbAccess.FetchTickets(matrix, allStates: allStates);

            Assert.That(tickets.ConvertAll(ticket => ticket.Id), Is.EqualTo(allStates ? new List<long> { 1, 2 } : [1]));
        }

        [Test]
        public async Task FetchTickets_UsesTicketQuery_WhenVisibilityModeIsTicket()
        {
            WfDbAccessTestApiConn apiConn = new();
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 100, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);
            StateMatrix matrix = new() { LowestInputState = 1, LowestEndState = 10, VisibilityMode = PhaseVisibilityMode.TicketState };

            await dbAccess.FetchTickets(matrix);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.LastTicketQuery, Is.EqualTo(RequestQueries.getTicketsByTicketState));
                Assert.That(apiConn.LastTicketQueryVariables, Is.Not.Null);
                Assert.That(JsonConvert.SerializeObject(apiConn.LastTicketQueryVariables), Is.EqualTo("{\"stateRange\":{\"_gte\":1,\"_lt\":10}}"));
            });
        }

        [Test]
        public async Task FetchTickets_UsesAnyTaskQuery_ByDefault()
        {
            WfDbAccessTestApiConn apiConn = new();
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 100, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);
            StateMatrix matrix = new() { LowestInputState = 1, LowestEndState = 10 };

            await dbAccess.FetchTickets(matrix);

            Assert.That(apiConn.LastTicketQuery, Is.EqualTo(RequestQueries.getTickets));
        }

        [Test]
        public async Task FetchTickets_UsesFullTicketStateQuery_WhenFullTicketsAndTicketStateAreRequested()
        {
            WfDbAccessTestApiConn apiConn = new();
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 100, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);
            StateMatrix matrix = new() { LowestInputState = 1, LowestEndState = 10, VisibilityMode = PhaseVisibilityMode.TicketState };

            await dbAccess.FetchTickets(matrix, null, false, true);

            Assert.That(apiConn.LastTicketQuery, Is.EqualTo(RequestQueries.getFullTicketsByTicketState));
        }

        [Test]
        public async Task FilterWrongOwnersOut_FiltersTickets_AndFlagsNotEditable()
        {
            WfDbAccessTestApiConn apiConn = new() { RegisteredTicketIds = [1] };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 100, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            WfTicket ticket1 = new() { Id = 1, Requester = new UiUser { DbId = 200 } };
            WfTicket ticket2 = new() { Id = 2, Requester = new UiUser { DbId = 201 } };
            WfTicket ticket3 = new() { Id = 3, Requester = new UiUser { DbId = 202 } };
            ticket3.Tasks.Add(new WfReqTask
            {
                Owners = [new FwoOwnerDataHelper { Owner = new FwoOwner { Id = 7 } }]
            });
            List<WfTicket> tickets = [ticket1, ticket2, ticket3];
            List<int> ownerIds = [7];

            MethodInfo? filterMethod = typeof(WfDbAccess).GetMethod("FilterWrongOwnersOut", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(filterMethod, Is.Not.Null);
            Task<List<WfTicket>> filterTask = (Task<List<WfTicket>>)filterMethod!.Invoke(dbAccess, new object?[] { tickets, ownerIds, null })!;
            List<WfTicket> filtered = await filterTask;

            Assert.That(filtered.Select(t => t.Id), Is.EquivalentTo(new long[] { 1, 3 }));
            Assert.That(ticket2.Editable, Is.False);
        }

        [Test]
        public async Task FilterWrongOwnersOut_ReturnsEmpty_WhenOwnerIdsEmpty()
        {
            WfDbAccessTestApiConn apiConn = new();
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 100, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            List<WfTicket> tickets = [new WfTicket { Id = 1 }];

            MethodInfo? filterMethod = typeof(WfDbAccess).GetMethod("FilterWrongOwnersOut", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(filterMethod, Is.Not.Null);
            Task<List<WfTicket>> filterTask = (Task<List<WfTicket>>)filterMethod!.Invoke(dbAccess, new object?[] { tickets, new List<int>(), null })!;
            List<WfTicket> filtered = await filterTask;

            Assert.That(filtered, Is.Empty);
        }

        [Test]
        public async Task FilterWrongOwnersOut_AllowsRequesterTicket()
        {
            WfDbAccessTestApiConn apiConn = new();
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            WfTicket ticket = new() { Id = 1, Requester = new UiUser { DbId = 42 } };
            List<WfTicket> tickets = [ticket];

            MethodInfo? filterMethod = typeof(WfDbAccess).GetMethod("FilterWrongOwnersOut", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(filterMethod, Is.Not.Null);
            Task<List<WfTicket>> filterTask = (Task<List<WfTicket>>)filterMethod!.Invoke(dbAccess, new object?[] { tickets, new List<int> { 7 }, null })!;
            List<WfTicket> filtered = await filterTask;

            Assert.That(filtered, Has.Count.EqualTo(1));
            Assert.That(filtered[0].Id, Is.EqualTo(1));
        }

        [Test]
        public async Task AddTicketToDb_ReportsWorkflowActionFailuresExplicitly()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                NewTicketId = 101,
                Ticket = new WfTicket
                {
                    Id = 101,
                    StateId = 1,
                    Requester = new UiUser { DbId = 42 }
                }
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            await actionHandler.Init(
            [
                new()
                {
                    Id = 1,
                    Name = "requested",
                    Actions =
                    [
                        new()
                        {
                            SortOrder = 1,
                            Action = new WfStateAction
                            {
                                Name = "broken add approval",
                                ActionType = StateActionTypes.AddApproval.ToString(),
                                Scope = WfObjectScopes.Ticket.ToString(),
                                Event = StateActionEvents.OnSet.ToString(),
                                ExternalParams = "{invalid"
                            }
                        }
                    ]
                }
            ]);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            WfTicket ticket = new()
            {
                Id = 0,
                StateId = 1,
                Requester = new UiUser { DbId = 42 },
                Tasks = []
            };

            WfTicketCreationResult result = await dbAccess.AddTicketToDb(ticket);

            // SEC-26: the ticket stays saved, but the failed initial actions are reported, alerted and audited
            string historyEntry = JsonConvert.SerializeObject(apiConn.HistoryVariables.Last());
            Assert.Multiple(() =>
            {
                Assert.That(result.Ticket.Id, Is.EqualTo(101));
                Assert.That(result.Ticket.StateId, Is.EqualTo(1));
                Assert.That(result.InitialActionsFailed, Is.True);
                Assert.That(result.ActionsStatus, Is.EqualTo(WfTicketCreationResult.kActionsFailed));
                Assert.That(apiConn.AlertVariables, Has.Count.EqualTo(1));
                Assert.That(JsonConvert.SerializeObject(apiConn.AlertVariables[0]), Does.Contain("Ticket 101 was saved"));
                Assert.That(historyEntry, Does.Contain("Initial workflow actions failed"));
                Assert.That(historyEntry, Does.Contain(WfTicketCreationResult.kActionsFailed));
            });
        }

        [Test]
        public async Task LinkTicketTimeObjectTasks_UsesBuilderCorrelationInsteadOfMatchingValues()
        {
            WfDbAccessTestApiConn apiConnection = new();
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConnection, WorkflowPhases.request);
            WfReqTask sourceAccessTask = new()
            {
                TaskNumber = 1,
                TaskType = WfTaskType.access.ToString(),
                Elements = [new WfReqElement
                {
                    Field = ElemFieldType.time.ToString(),
                    TimeObjectEntityId = -8,
                    Name = "selected-time"
                }]
            };
            WfReqTask sourceObjectTask = new()
            {
                TaskNumber = 2,
                TaskType = WfTaskType.object_create.ToString(),
                Elements = [new WfReqElement
                {
                    Field = ElemFieldType.time.ToString(),
                    TimeObjectEntityId = -8,
                    Name = "selected-time"
                }]
            };
            WfReqTask savedAccessTask = new()
            {
                Id = 110,
                TaskNumber = 1,
                TaskType = WfTaskType.access.ToString(),
                Elements = [new WfReqElement { Id = 111, Field = ElemFieldType.time.ToString() }]
            };
            WfReqTask savedObjectTask = new() { Id = 210, TaskNumber = 2, TaskType = WfTaskType.object_create.ToString() };

            MethodInfo method = typeof(WfDbAccess).GetMethod("LinkTicketTimeObjectTasks", BindingFlags.NonPublic | BindingFlags.Instance)!;
            await (Task)method.Invoke(dbAccess,
                [new WfTicket { Tasks = [sourceAccessTask, sourceObjectTask] },
                 new WfTicket { Tasks = [savedAccessTask, savedObjectTask] }])!;

            Assert.Multiple(() =>
            {
                Assert.That(TimeObjectElementHelper.Find(savedAccessTask.Elements)?.ObjectTaskId, Is.EqualTo(210));
                Assert.That(apiConnection.UpdateReqElementObjectTaskIdCallCount, Is.EqualTo(1));
            });
        }

        [Test]
        public async Task LinkTicketObjectTasks_UsesLocalEntityCorrelationForAccessElements()
        {
            WfDbAccessTestApiConn apiConnection = new();
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConnection, WorkflowPhases.request);
            WfReqTask sourceObjectTask = new()
            {
                WorkflowEntityId = -8,
                TaskNumber = 1,
                TaskType = WfTaskType.object_create.ToString(),
                Elements = [new WfReqElement
                {
                    Field = ElemFieldType.source.ToString(),
                    ObjectTaskEntityId = -8
                }]
            };
            WfReqTask sourceAccessTask = new()
            {
                TaskNumber = 2,
                TaskType = WfTaskType.access.ToString(),
                Elements =
                [
                    new WfReqElement { Field = ElemFieldType.source.ToString(), FlowNetworkObjectId = 17 },
                    new WfReqElement { Field = ElemFieldType.source.ToString(), ObjectTaskEntityId = -8 }
                ]
            };
            WfReqTask savedObjectTask = new() { Id = 210, TaskNumber = 1, TaskType = WfTaskType.object_create.ToString() };
            WfReqTask savedAccessTask = new()
            {
                Id = 110,
                TaskNumber = 2,
                TaskType = WfTaskType.access.ToString(),
                Elements =
                [
                    new WfReqElement { Id = 111, Field = ElemFieldType.source.ToString(), FlowNetworkObjectId = 17 },
                    new WfReqElement { Id = 112, Field = ElemFieldType.source.ToString() }
                ]
            };

            MethodInfo method = typeof(WfDbAccess).GetMethod("LinkTicketObjectTasks", BindingFlags.NonPublic | BindingFlags.Instance)!;
            await (Task)method.Invoke(dbAccess,
                [new WfTicket { Tasks = [sourceObjectTask, sourceAccessTask] },
                 new WfTicket { Tasks = [savedObjectTask, savedAccessTask] }])!;

            Assert.Multiple(() =>
            {
                Assert.That(savedAccessTask.Elements[0].ObjectTaskId, Is.Null);
                Assert.That(savedAccessTask.Elements[1].ObjectTaskId, Is.EqualTo(210));
                Assert.That(apiConnection.UpdateReqElementObjectTaskIdCallCount, Is.EqualTo(1));
            });
        }

        [TestCase(WfTaskType.group_create, ElemFieldType.source)]
        [TestCase(WfTaskType.group_create, ElemFieldType.service)]
        [TestCase(WfTaskType.group_modify, ElemFieldType.source)]
        [TestCase(WfTaskType.group_modify, ElemFieldType.service)]
        public async Task LinkTicketObjectTasks_UsesLocalEntityCorrelationForGroupMembers(
            WfTaskType groupTaskType, ElemFieldType memberField)
        {
            WfDbAccessTestApiConn apiConnection = new();
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConnection, WorkflowPhases.request);
            string field = memberField.ToString();
            string requestAction = groupTaskType == WfTaskType.group_modify
                ? RequestAction.addAfterCreation.ToString()
                : RequestAction.create.ToString();
            WfReqElement sourceExistingMember = new() { Field = field, RequestAction = requestAction };
            WfReqElement savedExistingMember = new() { Id = 111, Field = field, RequestAction = requestAction };
            if (memberField == ElemFieldType.service)
            {
                sourceExistingMember.FlowServiceObjectId = 17;
                savedExistingMember.FlowServiceObjectId = 17;
            }
            else
            {
                sourceExistingMember.FlowNetworkObjectId = 17;
                savedExistingMember.FlowNetworkObjectId = 17;
            }
            WfReqTask sourceObjectTask = new()
            {
                WorkflowEntityId = -8,
                TaskNumber = 1,
                TaskType = WfTaskType.object_create.ToString()
            };
            WfReqTask sourceGroupTask = new()
            {
                WorkflowEntityId = -9,
                TaskNumber = 2,
                TaskType = groupTaskType.ToString(),
                Elements =
                [
                    sourceExistingMember,
                    new WfReqElement
                    {
                        Field = field,
                        RequestAction = requestAction,
                        ObjectTaskEntityId = -8
                    }
                ]
            };
            WfReqTask savedObjectTask = new()
            {
                Id = 210,
                TaskNumber = 1,
                TaskType = WfTaskType.object_create.ToString()
            };
            WfReqTask savedGroupTask = new()
            {
                Id = 110,
                TaskNumber = 2,
                TaskType = groupTaskType.ToString(),
                Elements =
                [
                    savedExistingMember,
                    new WfReqElement { Id = 112, Field = field, RequestAction = requestAction }
                ]
            };

            MethodInfo method = typeof(WfDbAccess).GetMethod("LinkTicketObjectTasks", BindingFlags.NonPublic | BindingFlags.Instance)!;
            await (Task)method.Invoke(dbAccess,
                [new WfTicket { Tasks = [sourceObjectTask, sourceGroupTask] },
                 new WfTicket { Tasks = [savedObjectTask, savedGroupTask] }])!;

            object? updateVariables = apiConnection.LastUpdateReqElementObjectTaskIdVariables;
            Assert.That(updateVariables, Is.Not.Null);
            Assert.Multiple(() =>
            {
                Assert.That(savedGroupTask.Elements[0].ObjectTaskId, Is.Null);
                Assert.That(savedGroupTask.Elements[1].ObjectTaskId, Is.EqualTo(210));
                Assert.That(apiConnection.UpdateReqElementObjectTaskIdCallCount, Is.EqualTo(1));
                Assert.That(updateVariables!.GetType().GetProperty("id")?.GetValue(updateVariables), Is.EqualTo(112L));
                Assert.That(updateVariables.GetType().GetProperty("objectTaskId")?.GetValue(updateVariables), Is.EqualTo(210L));
            });
        }

        [Test]
        public async Task LinkTicketObjectTasks_DoesNotCorrelateUnknownGroupMemberEntityId()
        {
            WfDbAccessTestApiConn apiConnection = new();
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConnection, WorkflowPhases.request);
            WfReqTask sourceObjectTask = new()
            {
                WorkflowEntityId = -8,
                Title = "same-name",
                TaskNumber = 1,
                TaskType = WfTaskType.object_create.ToString(),
                Elements =
                [
                    new WfReqElement
                    {
                        Field = ElemFieldType.source.ToString(),
                        Name = "same-name",
                        IpString = "192.0.2.10"
                    }
                ]
            };
            WfReqTask sourceGroupTask = new()
            {
                WorkflowEntityId = -9,
                TaskNumber = 2,
                TaskType = WfTaskType.group_create.ToString(),
                Elements =
                [
                    new WfReqElement
                    {
                        Field = ElemFieldType.source.ToString(),
                        Name = "same-name",
                        IpString = "192.0.2.10",
                        ObjectTaskEntityId = -99
                    }
                ]
            };
            WfReqTask savedObjectTask = new()
            {
                Id = 210,
                Title = "same-name",
                TaskNumber = 1,
                TaskType = WfTaskType.object_create.ToString()
            };
            WfReqTask savedGroupTask = new()
            {
                Id = 110,
                TaskNumber = 2,
                TaskType = WfTaskType.group_create.ToString(),
                Elements =
                [
                    new WfReqElement
                    {
                        Id = 112,
                        Field = ElemFieldType.source.ToString(),
                        Name = "same-name",
                        IpString = "192.0.2.10"
                    }
                ]
            };

            MethodInfo method = typeof(WfDbAccess).GetMethod("LinkTicketObjectTasks", BindingFlags.NonPublic | BindingFlags.Instance)!;
            await (Task)method.Invoke(dbAccess,
                [new WfTicket { Tasks = [sourceObjectTask, sourceGroupTask] },
                 new WfTicket { Tasks = [savedObjectTask, savedGroupTask] }])!;

            Assert.Multiple(() =>
            {
                Assert.That(savedGroupTask.Elements.Single().ObjectTaskId, Is.Null);
                Assert.That(apiConnection.UpdateReqElementObjectTaskIdCallCount, Is.EqualTo(0));
            });
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task AddTicketToDb_ReportsReferencePersistenceFailure(bool mutationThrows)
        {
            WfDbAccessTestApiConn apiConnection = new()
            {
                NewTicketId = 101,
                Ticket = CreateSavedTicketWithGroupMemberCorrelation(),
                ThrowOnUpdateReqElementObjectTaskId = mutationThrows,
                ReturnWrongUpdateReqElementObjectTaskId = !mutationThrows
            };
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConnection, WorkflowPhases.request);

            WfTicketCreationResult creation = await dbAccess.AddTicketToDb(CreateSourceTicketWithGroupMemberCorrelation());

            Assert.Multiple(() =>
            {
                Assert.That(creation.Ticket.Id, Is.EqualTo(101));
                Assert.That(creation.InitialActionsFailed, Is.True);
                Assert.That(creation.ReloadFailed, Is.False);
                Assert.That(creation.ActionsStatus, Is.EqualTo(WfTicketCreationResult.kActionsFailed));
                Assert.That(apiConnection.AlertVariables, Has.Count.EqualTo(1));
                Assert.That(apiConnection.HistoryVariables, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task LinkTicketObjectTasks_IgnoresMemberEntityIdsOfGroupTasks()
        {
            WfDbAccessTestApiConn apiConnection = new();
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConnection, WorkflowPhases.request);
            WfReqTask sourceObjectTask = new()
            {
                WorkflowEntityId = -8,
                TaskNumber = 1,
                TaskType = WfTaskType.object_create.ToString(),
                Elements = [new WfReqElement { Field = ElemFieldType.source.ToString(), ObjectTaskEntityId = -8 }]
            };
            // a group_modify task of an existing Flow group has no entity id of its own; its new member refers to -8
            WfReqTask sourceGroupTask = new()
            {
                TaskNumber = 2,
                TaskType = WfTaskType.group_modify.ToString(),
                Elements = [new WfReqElement { Field = ElemFieldType.source.ToString(), ObjectTaskEntityId = -8 }]
            };
            WfReqTask sourceAccessTask = new()
            {
                TaskNumber = 3,
                TaskType = WfTaskType.access.ToString(),
                Elements = [new WfReqElement { Field = ElemFieldType.source.ToString(), ObjectTaskEntityId = -8 }]
            };
            WfReqTask savedObjectTask = new() { Id = 210, TaskNumber = 1, TaskType = WfTaskType.object_create.ToString() };
            WfReqTask savedGroupTask = new() { Id = 220, TaskNumber = 2, TaskType = WfTaskType.group_modify.ToString() };
            WfReqTask savedAccessTask = new()
            {
                Id = 110,
                TaskNumber = 3,
                TaskType = WfTaskType.access.ToString(),
                Elements = [new WfReqElement { Id = 112, Field = ElemFieldType.source.ToString() }]
            };

            MethodInfo method = typeof(WfDbAccess).GetMethod("LinkTicketObjectTasks", BindingFlags.NonPublic | BindingFlags.Instance)!;
            await (Task)method.Invoke(dbAccess,
                [new WfTicket { Tasks = [sourceObjectTask, sourceGroupTask, sourceAccessTask] },
                 new WfTicket { Tasks = [savedObjectTask, savedGroupTask, savedAccessTask] }])!;

            Assert.That(savedAccessTask.Elements[0].ObjectTaskId, Is.EqualTo(210));
        }

        [Test]
        public async Task AddTicketToDb_DoesNotWrapTicketCreationFailures()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                ThrowOnNewTicket = true
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            WfTicket ticket = new()
            {
                Id = 0,
                StateId = 1,
                Requester = new UiUser { DbId = 42 },
                Tasks = []
            };

            WfTicketCreationResult creation = await dbAccess.AddTicketToDb(ticket);
            WfTicket result = creation.Ticket;
            Assert.That(creation.InitialActionsFailed, Is.False);

            Assert.That(result, Is.SameAs(ticket));
        }

        /// <summary>
        /// Review finding F5: a ticket that was saved but cannot be read back must not be reported as unsaved - a
        /// caller would create it a second time. It keeps its new id, its initial actions are not executed on the
        /// incomplete copy, and the failure is alerted and recorded.
        /// </summary>
        [Test]
        public async Task AddTicketToDb_ReportsSavedTicketWhenItCannotBeReadBack()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                NewTicketId = 101,
                ThrowOnGetTicketById = true
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            ActionHandler actionHandler = new(apiConn, new WfHandler());
            await actionHandler.Init([]);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            WfTicketCreationResult creation = await dbAccess.AddTicketToDb(new WfTicket
            {
                StateId = 1,
                Requester = new UiUser { DbId = 42 },
                Tasks = []
            });

            string historyEntry = JsonConvert.SerializeObject(apiConn.HistoryVariables.Last());
            Assert.Multiple(() =>
            {
                Assert.That(creation.Ticket.Id, Is.EqualTo(101));
                Assert.That(creation.InitialActionsFailed, Is.True);
                Assert.That(creation.ReloadFailed, Is.True);
                Assert.That(creation.ActionsStatus, Is.EqualTo(WfTicketCreationResult.kActionsFailed));
                Assert.That(apiConn.AlertVariables, Has.Count.EqualTo(1));
                Assert.That(historyEntry, Does.Contain("could not be read back"));
            });
        }

        [Test]
        public async Task AddTicketToDb_ReturnsOriginalTicket_WhenInsertReturnsNoIds()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                ReturnNullNewTicketIds = true
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            WfTicket ticket = new()
            {
                Id = 0,
                StateId = 1,
                Requester = new UiUser { DbId = 42 },
                Tasks = []
            };

            WfTicketCreationResult creation = await dbAccess.AddTicketToDb(ticket);
            WfTicket result = creation.Ticket;
            Assert.That(creation.InitialActionsFailed, Is.False);

            Assert.That(result, Is.SameAs(ticket));
        }

        [Test]
        public async Task AddTicketToDb_TriggersTaskActionsForCreatedTicket()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                NewTicketId = 101,
                Ticket = new WfTicket
                {
                    Id = 101,
                    StateId = 1,
                    Requester = new UiUser { DbId = 42 },
                    Tasks =
                    [
                        new WfReqTask
                        {
                            Id = 5,
                            TicketId = 101,
                            StateId = 2
                        }
                    ]
                }
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            await actionHandler.Init(
            [
                new() { Id = 1, Name = "requested" },
                new() { Id = 2, Name = "approval" }
            ]);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            WfTicketCreationResult creation = await dbAccess.AddTicketToDb(new WfTicket
            {
                Id = 0,
                StateId = 1,
                Requester = new UiUser { DbId = 42 },
                Tasks = []
            });
            WfTicket result = creation.Ticket;
            Assert.That(creation.InitialActionsFailed, Is.False);

            Assert.That(result.Id, Is.EqualTo(101));
            Assert.That(result.Tasks, Has.Count.EqualTo(1));
            Assert.That(result.Tasks[0].StateId, Is.EqualTo(2));
        }

        [Test]
        public async Task AddTicketToDb_ProcessesAllCreatedRequestTasksWhenTaskActionsPromoteState()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                NewTicketId = 101,
                UpdatedTicketId = 101,
                Ticket = new WfTicket
                {
                    Id = 101,
                    StateId = 48,
                    Requester = new UiUser { DbId = 42 },
                    Tasks =
                    [
                        new WfReqTask
                        {
                            Id = 11,
                            TicketId = 101,
                            StateId = 48,
                            TaskType = WfTaskType.group_create.ToString()
                        },
                        new WfReqTask
                        {
                            Id = 12,
                            TicketId = 101,
                            StateId = 48,
                            TaskType = WfTaskType.group_create.ToString()
                        },
                        new WfReqTask
                        {
                            Id = 13,
                            TicketId = 101,
                            StateId = 48,
                            TaskType = WfTaskType.group_create.ToString()
                        }
                    ]
                }
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            StateMatrix requestTaskMatrix = CreateStateMatrix(48, 60, 100);
            WfHandler wfHandler = new()
            {
                MasterStateMatrix = requestTaskMatrix,
                ActStateMatrix = requestTaskMatrix
            };
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);
            SetWorkflowContext(wfHandler, dbAccess);
            SetRequestTaskStateMatrix(wfHandler, requestTaskMatrix);
            await actionHandler.Init(
            [
                CreatePromotingState(48),
                new() { Id = 60, Name = "in work" },
                new() { Id = 100, Name = "done" }
            ]);

            WfTicketCreationResult creation = await dbAccess.AddTicketToDb(CreatePromotingTicket());
            WfTicket result = creation.Ticket;
            Assert.That(creation.InitialActionsFailed, Is.False);

            Assert.Multiple(() =>
            {
                Assert.That(result.Id, Is.EqualTo(101));
                Assert.That(result.Tasks, Has.Count.EqualTo(3));
                Assert.That(result.Tasks.All(task => task.StateId == 100), Is.True);
                Assert.That(apiConn.UpdateReqTaskStateCallCount, Is.EqualTo(3));
                Assert.That(apiConn.UpdateTicketStateCallCount, Is.EqualTo(3));
            });
        }

        [Test]
        public async Task AddTicketToDb_LogsInsertForEachCreatedRequestTask()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                NewTicketId = 101,
                Ticket = new WfTicket
                {
                    Id = 101,
                    StateId = 1,
                    Requester = new UiUser { DbId = 42 },
                    Tasks =
                    [
                        new WfReqTask { Id = 11, TicketId = 101, StateId = 1, Title = "First task" },
                        new WfReqTask { Id = 12, TicketId = 101, StateId = 1, Title = "Second task" }
                    ]
                }
            };
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConn, WorkflowPhases.request);

            await dbAccess.AddTicketToDb(new WfTicket { Id = 0, StateId = 1, Requester = new UiUser { DbId = 42 } });

            List<object?> insertEntries = apiConn.HistoryVariables
                .Where(entry => HistoryEntryValue(entry, "changeType") == ((int)ModellingTypes.ChangeType.Insert).ToString())
                .ToList();
            Assert.Multiple(() =>
            {
                Assert.That(insertEntries, Has.Count.EqualTo(2));
                Assert.That(insertEntries.Select(entry => HistoryEntryValue(entry, "objectType")),
                    Is.All.EqualTo(((int)ChangeHistoryObjectType.RequestTask).ToString()));
                Assert.That(insertEntries.Select(entry => HistoryEntryValue(entry, "objectId")), Is.EqualTo(ExpectedCreatedTaskIds));
                Assert.That(insertEntries.Select(entry => HistoryEntryValue(entry, "ticketId")), Is.All.EqualTo("101"));
                // created by the requester, so the insert is not audit-proof critical
                Assert.That(insertEntries.Select(entry => HistoryEntryValue(entry, "auditProofCritical")), Is.All.EqualTo(bool.FalseString));
                Assert.That(insertEntries.Select(entry => JsonConvert.SerializeObject(HistoryEntryProperty(entry, "oldData"))), Is.All.EqualTo("null"));
            });
        }

        [Test]
        public async Task UpdateTicketInDb_ReturnsTicket_WhenUpdateIdMatches()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedTicketId = 101
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            await actionHandler.Init(
            [
                new() { Id = 1, Name = "requested" }
            ]);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            WfTicket ticket = new()
            {
                Id = 101,
                StateId = 1
            };
            ticket.MarkCreatedStateChanged(1);

            WfTicket result = await dbAccess.UpdateTicketInDb(ticket);

            Assert.That(result, Is.SameAs(ticket));
        }

        [Test]
        public async Task UpdateTicketInDb_DoesNotPersistCreateOnlyPreWorkflowTicketReference()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedTicketId = 101
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            await actionHandler.Init([]);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            await dbAccess.UpdateTicketInDb(new WfTicket
            {
                Id = 101,
                PreWorkflowTicketReference = "Changed reference"
            });

            Dictionary<string, object?> variables = (Dictionary<string, object?>)apiConn.LastUpdateTicketVariables!;
            Assert.Multiple(() =>
            {
                Assert.That(variables.ContainsKey("preWorkflowTicketReference"), Is.False);
                Assert.That(RequestQueries.updateTicket, Does.Not.Contain("pre_workflow_ticket_reference"));
            });
        }

        [Test]
        public async Task UpdateTicketInDb_ReportsMismatchWhenReturnedIdDiffers()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedTicketId = 999
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            await actionHandler.Init(
            [
                new() { Id = 1, Name = "requested" }
            ]);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            WfTicket ticket = new()
            {
                Id = 101,
                StateId = 1
            };
            ticket.MarkCreatedStateChanged(1);

            WfTicket result = await dbAccess.UpdateTicketInDb(ticket);

            Assert.That(result, Is.SameAs(ticket));
        }

        [Test]
        public async Task UpdateTicketInDb_LogsPostRequestChangeByDifferentUser()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedTicketId = 101,
                Ticket = new WfTicket
                {
                    Id = 101,
                    Title = "Old title",
                    StateId = 2,
                    Requester = new UiUser { DbId = 7 }
                }
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            await actionHandler.Init([]);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.approval);
            WfTicket ticket = new()
            {
                Id = 101,
                Title = "Corrected title",
                StateId = 2
            };

            await dbAccess.UpdateTicketInDb(ticket);

            Assert.That(apiConn.AddHistoryEntryCallCount, Is.EqualTo(1));
            Assert.That(apiConn.LastHistoryVariables, Is.Not.Null);
            Assert.That(HistoryStringValue(apiConn, "changeSource"), Is.EqualTo(GlobalConst.kModuleWorkflow));
            Assert.That(HistoryCriticalFlag(apiConn), Is.True);
        }

        [Test]
        public async Task UpdateTicketInDb_LogsRequesterChangeAsNonCritical()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedTicketId = 101,
                Ticket = new WfTicket
                {
                    Id = 101,
                    Title = "Old title",
                    StateId = 2,
                    Requester = new UiUser { DbId = 42 }
                }
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            await actionHandler.Init([]);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.approval);
            WfTicket ticket = new()
            {
                Id = 101,
                Title = "Corrected title",
                StateId = 2
            };

            await dbAccess.UpdateTicketInDb(ticket);

            Assert.That(apiConn.AddHistoryEntryCallCount, Is.EqualTo(1));
            Assert.That(HistoryCriticalFlag(apiConn), Is.False);
        }

        [Test]
        public async Task UpdateTicketInDb_LogsOtherUserChangeDuringRequestPhase()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedTicketId = 101,
                Ticket = new WfTicket
                {
                    Id = 101,
                    Title = "Original title",
                    Requester = new UiUser { DbId = 7 }
                }
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            await actionHandler.Init([]);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            await dbAccess.UpdateTicketInDb(new WfTicket { Id = 101, Title = "Corrected title" });

            Assert.That(apiConn.AddHistoryEntryCallCount, Is.EqualTo(1));
        }

        [Test]
        public async Task UpdateTicketInDb_DoesNotLogStateOnlyChange()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedTicketId = 101,
                Ticket = new WfTicket
                {
                    Id = 101,
                    Title = "Same title",
                    StateId = 1,
                    Requester = new UiUser { DbId = 7 }
                }
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            await actionHandler.Init([]);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.approval);

            await dbAccess.UpdateTicketInDb(new WfTicket { Id = 101, Title = "Same title", StateId = 2 });

            Assert.That(apiConn.AddHistoryEntryCallCount, Is.Zero);
        }

        [Test]
        public async Task UpdateTicketInDb_LogsMiddlewareChangeAsNonCritical()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedTicketId = 101,
                Ticket = new WfTicket
                {
                    Id = 101,
                    Title = "Original title",
                    Requester = new UiUser { DbId = 7 }
                }
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            await actionHandler.Init([]);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.approval, false);

            await dbAccess.UpdateTicketInDb(new WfTicket { Id = 101, Title = "Corrected title" });

            Assert.That(apiConn.AddHistoryEntryCallCount, Is.EqualTo(1));
            Assert.That(HistoryCriticalFlag(apiConn), Is.False);
        }

        [Test]
        public async Task UpdateReqTaskInDb_LogsContentChangeByOtherUser()
        {
            WfReqTask previousTask = new() { Id = 100, TicketId = 101, Title = "Original task" };
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedReqTaskId = 100,
                Ticket = new WfTicket
                {
                    Id = 101,
                    Requester = new UiUser { DbId = 7 },
                    Tasks = [previousTask]
                }
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            await actionHandler.Init([]);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);
            WfReqTask changedTask = new() { Id = 100, TicketId = 101, Title = "Corrected task" };

            await dbAccess.UpdateReqTaskInDb(changedTask);

            Assert.That(apiConn.AddHistoryEntryCallCount, Is.EqualTo(1));
        }

        [Test]
        public async Task UpdateTicketStateInDb_LogsStandardChangeAsNonCritical()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedTicketId = 101,
                Ticket = new WfTicket
                {
                    Id = 101,
                    StateId = 1,
                    Requester = new UiUser { DbId = 7 }
                }
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            await actionHandler.Init([]);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.approval);
            WfTicket changedTicket = new() { Id = 101, StateId = 2 };

            await dbAccess.UpdateTicketStateInDb(changedTicket, false);

            Assert.That(apiConn.AddHistoryEntryCallCount, Is.EqualTo(1));
            Assert.That(HistoryCriticalFlag(apiConn), Is.False);
        }

        [Test]
        public async Task UpdateApprovalInDb_LogsStandardChangeAsNonCritical()
        {
            WfApproval previousApproval = new() { Id = 301, TaskId = 100, StateId = 1 };
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedApprovalId = 301,
                Ticket = new WfTicket
                {
                    Id = 101,
                    Requester = new UiUser { DbId = 7 },
                    Tasks =
                    [
                        new() { Id = 100, Approvals = [previousApproval] }
                    ]
                }
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            await actionHandler.Init([]);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.approval);
            WfApproval changedApproval = new() { Id = 301, TaskId = 100, StateId = 2 };

            await dbAccess.UpdateApprovalInDb(changedApproval, 101, apiConn.Ticket.Requester, false);

            Assert.That(apiConn.AddHistoryEntryCallCount, Is.EqualTo(1));
            Assert.That(HistoryCriticalFlag(apiConn), Is.False);
        }

        [Test]
        public async Task UpdateImplTaskInDb_LogsContentChangeByOtherUser()
        {
            WfImplTask previousImplTask = new() { Id = 200, TicketId = 101, Title = "Original implementation" };
            WfReqTask previousReqTask = new()
            {
                Id = 100,
                TicketId = 101,
                ImplementationTasks = [previousImplTask]
            };
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedImplTaskId = 200,
                Ticket = new WfTicket
                {
                    Id = 101,
                    Requester = new UiUser { DbId = 7 },
                    Tasks = [previousReqTask]
                }
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            await actionHandler.Init([]);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.implementation);
            WfImplTask changedTask = new() { Id = 200, TicketId = 101, Title = "Corrected implementation" };
            WfReqTask reqTask = new() { Id = 100, TicketId = 101 };

            await dbAccess.UpdateImplTaskInDb(changedTask, reqTask);

            Assert.That(apiConn.AddHistoryEntryCallCount, Is.EqualTo(1));
        }

        [TestCase(22, 11, true)]
        [TestCase(21, 12, true)]
        [TestCase(21, 11, false)]
        public async Task UpdateImplTaskInDb_RecalculatesTheRulePositionOnlyAfterAChangedTarget(int newGatewayId, int newManagementId,
            bool recalculated)
        {
            WfReqTask previousReqTask = NewAccessRuleRequestTask();
            previousReqTask.ImplementationTasks = [NewAccessRuleImplTask(21, 11)];
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedImplTaskId = 200,
                Ticket = new WfTicket { Id = 101, Requester = new UiUser { DbId = 7 }, Tasks = [previousReqTask] }
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new() { TicketList = [apiConn.Ticket] };
            RecordingRulePositioningWorkflowCaller caller = new();
            ActionHandler actionHandler = new(apiConn, wfHandler, null, true, null, null, caller);
            await actionHandler.Init([]);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.planning);
            WfImplTask changedTask = WithPreviousPosition(NewAccessRuleImplTask(newGatewayId, newManagementId));

            await dbAccess.UpdateImplTaskInDb(changedTask, NewAccessRuleRequestTask());

            // the edited copy of the task still holds the position of the previous gateway, which must not stop the calculation
            Assert.Multiple(() =>
            {
                Assert.That(caller.CalculationCount, Is.EqualTo(recalculated ? 1 : 0));
                Assert.That(changedTask.RulePosition, recalculated ? Is.Null : Is.Not.Null);
                Assert.That(apiConn.RulePositioningReadVariables, Has.Count.EqualTo(recalculated ? 1 : 0));
            });
        }

        [Test]
        public async Task UpdateImplTaskInDb_ShowsThePositionCalculatedForTheNewGateway()
        {
            CheckPointRulePosition newPosition = new("new layer", CheckPointPositionAnchorKind.Top, null,
                ProvisioningPositioningAlgorithm.DefaultEndOfRulebase);
            DateTime positioningTime = new(2026, 12, 29, 10, 0, 0, DateTimeKind.Utc);
            (WfDbAccessTestApiConn apiConn, WfDbAccess dbAccess) = await NewRecalculatingDbAccess();
            apiConn.StoredRulePositioning =
            [
                new WfImplTask
                {
                    Id = 200,
                    RulePosition = newPosition,
                    RulePositioningStatus = RulePositioningTaskStatus.kStored,
                    RulePositioningAttempts = 1,
                    RulePositioningTime = positioningTime
                }
            ];
            WfImplTask changedTask = WithPreviousPosition(NewAccessRuleImplTask(22, 11));

            await dbAccess.UpdateImplTaskInDb(changedTask, NewAccessRuleRequestTask());

            object? readVariables = apiConn.RulePositioningReadVariables.Single();
            List<long> readIds = [200];
            Assert.Multiple(() =>
            {
                Assert.That(readVariables?.GetType().GetProperty("ids")?.GetValue(readVariables), Is.EqualTo(readIds));
                Assert.That(changedTask.RulePosition, Is.InstanceOf<CheckPointRulePosition>());
                Assert.That(changedTask.RulePosition, Is.Not.SameAs(newPosition), "the read copy is not shared");
                Assert.That(((CheckPointRulePosition)changedTask.RulePosition!).LayerUid, Is.EqualTo("new layer"));
                Assert.That(changedTask.RulePositioningStatus, Is.EqualTo(RulePositioningTaskStatus.kStored));
                Assert.That(changedTask.RulePositioningAttempts, Is.EqualTo(1));
                Assert.That(changedTask.RulePositioningTime, Is.EqualTo(positioningTime));
            });
        }

        [Test]
        public async Task UpdateImplTaskInDb_ShowsAPendingCalculationAfterAFailedRecalculationRequest()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedImplTaskId = 200,
                Ticket = new WfTicket
                {
                    Id = 101,
                    Requester = new UiUser { DbId = 7 },
                    Tasks = [new WfReqTask { Id = 100, TicketId = 101, ImplementationTasks = [NewAccessRuleImplTask(21, 11)] }]
                },
                // the database marked the task for a new calculation with the change of its gateway
                StoredRulePositioning = [new WfImplTask { Id = 200, RulePositioningStatus = RulePositioningTaskStatus.kPending }]
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            using TestMiddlewareClient middlewareClient = new();
            WfHandler wfHandler = new((_, _, _, _) => { }, new SimulatedUserConfig(), new System.Security.Claims.ClaimsPrincipal(),
                apiConn, middlewareClient, WorkflowPhases.planning);
            ActionHandler actionHandler = new(apiConn, wfHandler);
            await actionHandler.Init([]);
            WfDbAccess dbAccess = new((_, _, _, _) => { }, userConfig, apiConn, actionHandler, false, WorkflowPhases.planning);
            WfImplTask changedTask = WithPreviousPosition(NewAccessRuleImplTask(22, 11));

            await dbAccess.UpdateImplTaskInDb(changedTask, NewAccessRuleRequestTask());

            Assert.Multiple(() =>
            {
                Assert.That(changedTask.RulePosition, Is.Null);
                Assert.That(changedTask.RulePositioningStatus, Is.EqualTo(RulePositioningTaskStatus.kPending));
            });
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task UpdateImplTaskInDb_KeepsTheClearedPositionIfTheNewOneCannotBeRead(bool readFails)
        {
            (WfDbAccessTestApiConn apiConn, WfDbAccess dbAccess, List<string> displayedErrors) = await NewRecalculatingDbAccessWithErrors();
            apiConn.ThrowOnRulePositioningRead = readFails;
            WfImplTask changedTask = WithPreviousPosition(NewAccessRuleImplTask(22, 11));

            await dbAccess.UpdateImplTaskInDb(changedTask, NewAccessRuleRequestTask());

            // a failed read is only logged, as the save itself succeeded
            Assert.Multiple(() =>
            {
                Assert.That(apiConn.RulePositioningReadVariables, Has.Count.EqualTo(1));
                Assert.That(changedTask.HasRulePositioning(), Is.False);
                Assert.That(displayedErrors, Is.Empty);
            });
        }

        /// <summary>Creates a database access that calculates rule positions inside the middleware server.</summary>
        private static async Task<(WfDbAccessTestApiConn ApiConn, WfDbAccess DbAccess)> NewRecalculatingDbAccess()
        {
            (WfDbAccessTestApiConn apiConn, WfDbAccess dbAccess, _) = await NewRecalculatingDbAccessWithErrors();
            return (apiConn, dbAccess);
        }

        /// <summary>
        /// Creates a database access that calculates rule positions inside the middleware server, with the titles of the
        /// errors it displays.
        /// </summary>
        private static async Task<(WfDbAccessTestApiConn ApiConn, WfDbAccess DbAccess, List<string> DisplayedErrors)> NewRecalculatingDbAccessWithErrors()
        {
            WfReqTask previousReqTask = NewAccessRuleRequestTask();
            previousReqTask.ImplementationTasks = [NewAccessRuleImplTask(21, 11)];
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedImplTaskId = 200,
                Ticket = new WfTicket { Id = 101, Requester = new UiUser { DbId = 7 }, Tasks = [previousReqTask] }
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new() { TicketList = [apiConn.Ticket] };
            ActionHandler actionHandler = new(apiConn, wfHandler, null, true, null, null, new RecordingRulePositioningWorkflowCaller());
            await actionHandler.Init([]);
            List<string> displayedErrors = [];
            WfDbAccess dbAccess = new((_, title, _, isError) => { if (isError) displayedErrors.Add(title); }, userConfig, apiConn,
                actionHandler, false, WorkflowPhases.planning);
            return (apiConn, dbAccess, displayedErrors);
        }

        [Test]
        public void NeedsRulePositionRecalculation_OnlyForAChangedTargetOfATaskWithPosition()
        {
            WfReqTask accessRequest = NewAccessRuleRequestTask();
            WfImplTask previousTask = NewAccessRuleImplTask(21, 11);
            WfReqTask modifyRequest = new() { Id = 100, TaskType = WfTaskType.access.ToString(), RequestAction = RequestAction.modify.ToString() };
            WfImplTask previousModifyTask = new()
            {
                Id = 200,
                DeviceId = 21,
                ManagementId = 11,
                TaskType = WfTaskType.access.ToString(),
                ImplAction = RequestAction.modify.ToString()
            };
            WfImplTask changedModifyTask = new(previousModifyTask) { DeviceId = 22 };
            WfImplTask previousPositionedModifyTask = new(previousModifyTask) { RulePositioningStatus = RulePositioningTaskStatus.kStored };
            WfImplTask previousObjectTask = new()
            {
                Id = 200,
                ManagementId = 11,
                TaskType = WfTaskType.group_create.ToString(),
                ImplAction = RequestAction.create.ToString()
            };
            WfReqTask objectRequest = new() { Id = 100, TaskType = WfTaskType.group_create.ToString(), RequestAction = RequestAction.create.ToString() };

            Assert.Multiple(() =>
            {
                Assert.That(WfDbAccess.NeedsRulePositionRecalculation(null, previousTask, accessRequest), Is.True, "unknown target");
                Assert.That(WfDbAccess.NeedsRulePositionRecalculation(previousTask, NewAccessRuleImplTask(22, 11), accessRequest), Is.True, "gateway");
                Assert.That(WfDbAccess.NeedsRulePositionRecalculation(previousTask, NewAccessRuleImplTask(21, 12), accessRequest), Is.True, "management");
                Assert.That(WfDbAccess.NeedsRulePositionRecalculation(previousTask, NewAccessRuleImplTask(21, 11), accessRequest), Is.False, "unchanged");
                Assert.That(WfDbAccess.NeedsRulePositionRecalculation(previousModifyTask, changedModifyTask, modifyRequest), Is.False, "modify rule");
                Assert.That(WfDbAccess.NeedsRulePositionRecalculation(previousPositionedModifyTask, changedModifyTask, modifyRequest), Is.True,
                    "a stored position is removed");
                Assert.That(WfDbAccess.NeedsRulePositionRecalculation(previousObjectTask, new WfImplTask(previousObjectTask) { ManagementId = 12 },
                    objectRequest), Is.False, "object task");
                Assert.That(WfDbAccess.NeedsRulePositionRecalculation(null, previousObjectTask, objectRequest), Is.False, "unknown object task");
            });
        }

        /// <summary>Gives a task the stored position of its gateway before the change, as the edited copy holds it.</summary>
        private static WfImplTask WithPreviousPosition(WfImplTask implTask)
        {
            implTask.RulePosition = new CheckPointRulePosition("previous layer", CheckPointPositionAnchorKind.Bottom, null,
                ProvisioningPositioningAlgorithm.DefaultEndOfRulebase);
            implTask.RulePositioningStatus = RulePositioningTaskStatus.kStored;
            return implTask;
        }

        private static WfReqTask NewAccessRuleRequestTask() => new()
        {
            Id = 100,
            TicketId = 101,
            TaskType = WfTaskType.access.ToString(),
            RequestAction = RequestAction.create.ToString()
        };

        private static WfImplTask NewAccessRuleImplTask(int gatewayId, int managementId) => new()
        {
            Id = 200,
            TicketId = 101,
            ReqTaskId = 100,
            DeviceId = gatewayId,
            ManagementId = managementId,
            TaskType = WfTaskType.access.ToString(),
            ImplAction = RequestAction.create.ToString()
        };

        [Test]
        public async Task UpdateImplTaskInDb_FailedRecalculationRequestDoesNotStopTheSave()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedImplTaskId = 200,
                Ticket = new WfTicket
                {
                    Id = 101,
                    Requester = new UiUser { DbId = 7 },
                    Tasks = [new WfReqTask { Id = 100, TicketId = 101, ImplementationTasks = [NewAccessRuleImplTask(21, 11)] }]
                }
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            using TestMiddlewareClient middlewareClient = new();
            List<string> displayedErrors = [];
            WfHandler wfHandler = new((_, title, _, isError) => { if (isError) displayedErrors.Add(title); }, new SimulatedUserConfig(),
                new System.Security.Claims.ClaimsPrincipal(), apiConn, middlewareClient, WorkflowPhases.planning);
            ActionHandler actionHandler = new(apiConn, wfHandler);
            await actionHandler.Init([]);
            WfDbAccess dbAccess = new((_, title, _, isError) => { if (isError) displayedErrors.Add(title); }, userConfig, apiConn,
                actionHandler, false, WorkflowPhases.planning);
            WfImplTask changedTask = WithPreviousPosition(NewAccessRuleImplTask(22, 11));
            changedTask.StateId = 4;
            changedTask.ResetStateChanged();
            changedTask.StateId = 5;

            await dbAccess.UpdateImplTaskInDb(changedTask, NewAccessRuleRequestTask());

            // the unreachable middleware refuses the recalculation and then the delegated state change actions,
            // which are still attempted; the position of the previous gateway is gone nevertheless, as the database
            // discards it with the change itself (probe test-rule-positioning-target-change.sql)
            Assert.Multiple(() =>
            {
                Assert.That(displayedErrors, Has.Count.EqualTo(2));
                Assert.That(apiConn.AddHistoryEntryCallCount, Is.EqualTo(1));
                Assert.That(changedTask.RulePosition, Is.Null);
                Assert.That(changedTask.HasRulePositioning(), Is.False);
            });
        }

        [Test]
        public async Task AddReqTaskToDb_LogsInsertWithNewTaskId()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                NewReqTaskId = 201,
                Ticket = new WfTicket { Id = 101, Requester = new UiUser { DbId = 7 } }
            };
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConn, WorkflowPhases.request);
            WfReqTask reqTask = new() { Id = 0, TicketId = 101, Title = "New task" };

            await dbAccess.AddReqTaskToDb(reqTask);

            Assert.That(apiConn.AddHistoryEntryCallCount, Is.EqualTo(1));
            Assert.That(HistoryStringValue(apiConn, "changeType"), Is.EqualTo(((int)ModellingTypes.ChangeType.Insert).ToString()));
            Assert.That(HistoryStringValue(apiConn, "objectType"), Is.EqualTo(((int)ChangeHistoryObjectType.RequestTask).ToString()));
            // the logged object id has to be the id assigned by the insert, not the transient zero
            Assert.That(HistoryStringValue(apiConn, "objectId"), Is.EqualTo("201"));
        }

        [Test]
        public async Task DeleteReqTaskFromDb_LogsDeleteWithPreviousContent()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                DeletedReqTaskId = 100,
                Ticket = new WfTicket { Id = 101, Requester = new UiUser { DbId = 7 } }
            };
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConn, WorkflowPhases.request);

            await dbAccess.DeleteReqTaskFromDb(new WfReqTask { Id = 100, TicketId = 101, Title = "Removed task" });

            Assert.That(apiConn.AddHistoryEntryCallCount, Is.EqualTo(1));
            Assert.That(HistoryStringValue(apiConn, "changeType"), Is.EqualTo(((int)ModellingTypes.ChangeType.Delete).ToString()));
            Assert.That(HistoryRawValue(apiConn, "newData"), Is.EqualTo("null"));
        }

        [Test]
        public async Task AddImplTaskToDb_LogsInsertWithNewTaskId()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                NewImplTaskId = 200,
                Ticket = new WfTicket { Id = 101, Requester = new UiUser { DbId = 7 } }
            };
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConn, WorkflowPhases.implementation);

            await dbAccess.AddImplTaskToDb(
                new WfImplTask { Id = 0, TicketId = 101, Title = "New implementation" },
                new WfReqTask());

            Assert.That(apiConn.AddHistoryEntryCallCount, Is.EqualTo(1));
            Assert.That(HistoryStringValue(apiConn, "objectType"), Is.EqualTo(((int)ChangeHistoryObjectType.ImplementationTask).ToString()));
            Assert.That(HistoryStringValue(apiConn, "objectId"), Is.EqualTo("200"));
        }

        [Test]
        public async Task DeleteImplTaskFromDb_LogsDeleteWithPreviousContent()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                DeletedImplTaskId = 200,
                Ticket = new WfTicket { Id = 101, Requester = new UiUser { DbId = 7 } }
            };
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConn, WorkflowPhases.implementation);

            await dbAccess.DeleteImplTaskFromDb(new WfImplTask { Id = 200, TicketId = 101, Title = "Removed implementation" });

            Assert.That(apiConn.AddHistoryEntryCallCount, Is.EqualTo(1));
            Assert.That(HistoryStringValue(apiConn, "changeType"), Is.EqualTo(((int)ModellingTypes.ChangeType.Delete).ToString()));
            Assert.That(HistoryRawValue(apiConn, "newData"), Is.EqualTo("null"));
        }

        [Test]
        public async Task AddApprovalToDb_LogsInsertForApproval()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                Ticket = new WfTicket { Id = 101, Requester = new UiUser { DbId = 7 } }
            };
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConn, WorkflowPhases.approval);

            await dbAccess.AddApprovalToDb(new WfApproval { Id = 0, TaskId = 100, StateId = 1 }, 101, apiConn.Ticket.Requester);

            Assert.That(apiConn.AddHistoryEntryCallCount, Is.EqualTo(1));
            Assert.That(HistoryStringValue(apiConn, "objectType"), Is.EqualTo(((int)ChangeHistoryObjectType.Approval).ToString()));
        }

        [Test]
        public async Task UpdateTicketInDb_DoesNotLogWhenPreviousTicketCannotBeRead()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedTicketId = 101,
                ThrowOnGetTicketById = true,
                Ticket = new WfTicket { Id = 101, Title = "Old title", Requester = new UiUser { DbId = 7 } }
            };
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConn, WorkflowPhases.approval);

            await dbAccess.UpdateTicketInDb(new WfTicket { Id = 101, Title = "Corrected title" });

            // a failed read must not be recorded as an empty previous state
            Assert.That(apiConn.AddHistoryEntryCallCount, Is.Zero);
        }

        [Test]
        public async Task UpdateTicketStateInDb_DoesNotLogWhenPreviousTicketCannotBeRead()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedTicketId = 101,
                ThrowOnGetTicketById = true,
                Ticket = new WfTicket { Id = 101, StateId = 1, Requester = new UiUser { DbId = 7 } }
            };
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConn, WorkflowPhases.approval);

            await dbAccess.UpdateTicketStateInDb(new WfTicket { Id = 101, StateId = 2 }, false);

            Assert.That(apiConn.AddHistoryEntryCallCount, Is.Zero);
            Assert.That(apiConn.UpdateTicketStateCallCount, Is.EqualTo(1));
        }

        [Test]
        public async Task UpdateTicketStateInDb_ReusesSuppliedPreviousTicketWithoutReadingItAgain()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedTicketId = 101,
                Ticket = new WfTicket { Id = 101, StateId = 1, Requester = new UiUser { DbId = 7 } }
            };
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConn, WorkflowPhases.approval);
            WfTicket? storedTicket = await dbAccess.LoadPreviousTicket(101);
            int readsAfterLoad = apiConn.GetTicketByIdCallCount;

            await dbAccess.UpdateTicketStateInDb(new WfTicket { Id = 101, StateId = 2 }, false, storedTicket);

            Assert.That(apiConn.GetTicketByIdCallCount, Is.EqualTo(readsAfterLoad));
            Assert.That(apiConn.AddHistoryEntryCallCount, Is.EqualTo(1));
        }

        [Test]
        public async Task UpdateTicketInDb_TagsEntryWithWorkflowModule()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedTicketId = 101,
                Ticket = new WfTicket { Id = 101, Title = "Old title", Requester = new UiUser { DbId = 7 } }
            };
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConn, WorkflowPhases.approval);

            await dbAccess.UpdateTicketInDb(new WfTicket { Id = 101, Title = "Corrected title" });

            // module, not change_source, is what separates the two producers of this table
            Assert.That(HistoryStringValue(apiConn, "module"), Is.EqualTo(GlobalConst.kModuleWorkflow));
            Assert.That(HistoryStringValue(apiConn, "changeSource"), Is.EqualTo(GlobalConst.kModuleWorkflow));
        }

        [Test]
        public async Task LoadPreviousTicket_ReturnsNullWhenTicketCannotBeRead()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                ThrowOnGetTicketById = true,
                Ticket = new WfTicket { Id = 101 }
            };
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConn, WorkflowPhases.request);

            Assert.That(await dbAccess.LoadPreviousTicket(101), Is.Null);
        }

        [Test]
        public async Task UpdateTicketStateInDb_RunsStateActionsWhenHistoryInsertIsRejected()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedTicketId = 101,
                ThrowOnAddHistoryEntry = true,
                Ticket = new WfTicket { Id = 101, StateId = 1, Requester = new UiUser { DbId = 7 } }
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            await actionHandler.Init([]);
            bool errorShown = false;
            WfDbAccess dbAccess = new((_, _, _, isError) => errorShown |= isError, userConfig, apiConn,
                actionHandler, false, WorkflowPhases.approval);

            await dbAccess.UpdateTicketStateInDb(new WfTicket { Id = 101, StateId = 2 }, false);

            // a rejected history insert must neither surface as an error nor abort the state change
            Assert.That(apiConn.AddHistoryEntryCallCount, Is.EqualTo(1));
            Assert.That(apiConn.UpdateTicketStateCallCount, Is.EqualTo(1));
            Assert.That(errorShown, Is.False);
        }

        [Test]
        public async Task AddReqTaskToDb_ReturnsZero_WhenInsertReturnsNoIds()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                ReturnNullNewReqTaskIds = true
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            WfReqTask reqTask = new()
            {
                Id = 0,
                TicketId = 77,
                StateId = 1,
                TaskNumber = 1,
                TaskType = WfTaskType.access.ToString(),
                Elements = [],
                Approvals =
                [
                    new() { StateId = 1, InitialApproval = true }
                ],
                Owners = []
            };

            long newId = await dbAccess.AddReqTaskToDb(reqTask);

            Assert.That(newId, Is.EqualTo(0));
            Assert.That(apiConn.NewReqTaskCallCount, Is.EqualTo(1));
        }

        [Test]
        public async Task AddReqTaskToDb_StoresInsertedTaskId()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                NewReqTaskId = 201
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            await actionHandler.Init(
            [
                new() { Id = 1, Name = "requested" }
            ]);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            WfReqTask reqTask = new()
            {
                Id = 0,
                TicketId = 77,
                StateId = 1,
                TaskNumber = 1,
                TaskType = WfTaskType.access.ToString(),
                Elements = [],
                Approvals =
                [
                    new() { StateId = 1, InitialApproval = true }
                ],
                Owners = []
            };

            long newId = await dbAccess.AddReqTaskToDb(reqTask);

            Assert.That(newId, Is.EqualTo(201));
            Assert.That(reqTask.Id, Is.EqualTo(201));
            Assert.That(reqTask.Approvals.Single().Id, Is.EqualTo(apiConn.NewApprovalId));
            Assert.That(apiConn.NewReqTaskCallCount, Is.EqualTo(1));
        }

        [Test]
        public async Task UpdateReqTaskInDb_SkipsLockedTask()
        {
            WfDbAccessTestApiConn apiConn = new();
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            WfReqTask reqTask = new()
            {
                Id = 100,
                Locked = true
            };

            await dbAccess.UpdateReqTaskInDb(reqTask);

            Assert.That(apiConn.UpdateReqTaskCallCount, Is.EqualTo(0));
        }

        [Test]
        public async Task UpdateReqTaskInDb_AllowsMetadataUpdateWhenTaskAlreadyReferencesFlowDb()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedReqTaskId = 100,
                Ticket = new WfTicket
                {
                    Id = 77,
                    Tasks =
                    [
                        new WfReqTask
                        {
                            Id = 100,
                            FlowAccessId = 901,
                            Elements = [new WfReqElement { FlowNetworkObjectId = 902 }]
                        }
                    ]
                }
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            await dbAccess.UpdateReqTaskInDb(new WfReqTask
            {
                Id = 100,
                TicketId = 77,
                Title = "stale editor value"
            });

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.UpdateReqTaskCallCount, Is.EqualTo(1));
                Assert.That(apiConn.UpdateReqElementCallCount, Is.EqualTo(0));
            });
        }

        [Test]
        public async Task UpdateReqTaskInDb_UpdatesNestedRequestElements()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedReqTaskId = 100,
                UpdatedReqElementId = 22,
                DeletedReqElementId = 11,
                NewReqElementId = 301
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            await actionHandler.Init(
            [
                new() { Id = 1, Name = "requested" }
            ]);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);
            apiConn.LiveFlowSvcObjects = [new FlowSvcObject { Id = 7 }];

            WfReqTask reqTask = new()
            {
                Id = 100,
                TicketId = 77,
                StateId = 1,
                Locked = true,
                Elements =
                [
                    new() { Id = 0, Field = ElemFieldType.service.ToString(), RequestAction = RequestAction.create.ToString(), FlowServiceObjectId = 7 },
                    new() { Id = 22, Field = ElemFieldType.rule.ToString(), RequestAction = RequestAction.modify.ToString(), RuleUid = "abc" }
                ],
                RemovedElements =
                [
                    new() { Id = 11 }
                ],
                Owners = []
            };

            await dbAccess.UpdateReqTaskInDb(reqTask, allowLockedApprovalUpdate: true);

            Assert.That(apiConn.UpdateReqTaskCallCount, Is.EqualTo(1));
            Assert.That(apiConn.NewReqElementCallCount, Is.EqualTo(1));
            Assert.That(apiConn.UpdateReqElementCallCount, Is.EqualTo(1));
            Assert.That(apiConn.DeleteReqElementCallCount, Is.EqualTo(1));
            Assert.That(reqTask.Elements[0].Id, Is.EqualTo(301));
            Assert.That(reqTask.Elements[1].Id, Is.EqualTo(22));
        }

        /// <summary>
        /// The Flow id columns of a request element are writable by the requesting user, so a task naming
        /// a Flow object the request module does not offer is refused before anything is written (SEC-09).
        /// </summary>
        [Test]
        public async Task UpdateReqTaskInDb_RefusesTaskAttachingAFlowObjectThatIsNotRequestable()
        {
            WfDbAccessTestApiConn apiConn = new();
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);
            apiConn.LiveFlowNwObjects = [];

            WfReqTask reqTask = new()
            {
                Id = 100,
                TicketId = 77,
                StateId = 1,
                Elements =
                [
                    new() { Id = 0, Field = ElemFieldType.source.ToString(), RequestAction = RequestAction.create.ToString(), FlowNetworkObjectId = 4711 }
                ],
                Owners = []
            };

            await dbAccess.UpdateReqTaskInDb(reqTask);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.UpdateReqTaskCallCount, Is.EqualTo(0));
                Assert.That(apiConn.NewReqElementCallCount, Is.EqualTo(0));
            });
        }

        /// <summary>
        /// A negative protocol id is an internal representation and may not be requested, so a task
        /// carrying one is refused without asking the API for the Flow catalog at all (SEC-09).
        /// </summary>
        [Test]
        public async Task AddReqTaskToDb_RefusesTaskCarryingAnInternalProtocolId()
        {
            WfDbAccessTestApiConn apiConn = new();
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            WfReqTask reqTask = new()
            {
                TicketId = 77,
                StateId = 1,
                Elements =
                [
                    new() { Field = ElemFieldType.service.ToString(), RequestAction = RequestAction.create.ToString(), ProtoId = GlobalConst.kAnyIpProtocolId }
                ],
                Owners = []
            };

            long newId = await dbAccess.AddReqTaskToDb(reqTask);

            Assert.Multiple(() =>
            {
                Assert.That(newId, Is.EqualTo(0));
                Assert.That(apiConn.NewReqTaskCallCount, Is.EqualTo(0));
            });
        }

        /// <summary>
        /// The canonical ANY service is a live catalog entry the platform attaches itself for a
        /// protocol-agnostic request, so an element that already carries it has to stay saveable - it is
        /// written back with the values it holds, and none of them were authored by the user.
        /// </summary>
        [Test]
        public async Task UpdateReqTaskInDb_AcceptsStoredElementCarryingTheCanonicalAnyService()
        {
            WfDbAccessTestApiConn apiConn = new() { UpdatedReqTaskId = 100, UpdatedReqElementId = 302 };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            await actionHandler.Init(
            [
                new() { Id = 1, Name = "requested" }
            ]);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);
            apiConn.LiveFlowSvcObjects = [new FlowSvcObject { Id = 4712, ProtoId = GlobalConst.kAnyIpProtocolId }];

            WfReqTask reqTask = new()
            {
                Id = 100,
                TicketId = 77,
                StateId = 1,
                Elements =
                [
                    new()
                    {
                        Id = 302,
                        Field = ElemFieldType.service.ToString(),
                        RequestAction = RequestAction.create.ToString(),
                        ProtoId = GlobalConst.kAnyIpProtocolId,
                        FlowServiceObjectId = 4712
                    }
                ],
                Owners = []
            };

            await dbAccess.UpdateReqTaskInDb(reqTask);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.UpdateReqTaskCallCount, Is.EqualTo(1));
                Assert.That(apiConn.UpdateReqElementCallCount, Is.EqualTo(1));
            });
        }

        /// <summary>
        /// Picking the canonical ANY service is a different matter from keeping it: the request module
        /// never offers it, so an element authored now may not name it (SEC-09).
        /// </summary>
        [Test]
        public async Task UpdateReqTaskInDb_RefusesNewElementAttachingTheCanonicalAnyService()
        {
            WfDbAccessTestApiConn apiConn = new();
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);
            apiConn.LiveFlowSvcObjects = [new FlowSvcObject { Id = 4712, ProtoId = GlobalConst.kAnyIpProtocolId }];

            WfReqTask reqTask = new()
            {
                Id = 100,
                TicketId = 77,
                StateId = 1,
                Elements =
                [
                    new() { Id = 0, Field = ElemFieldType.service.ToString(), RequestAction = RequestAction.create.ToString(), FlowServiceObjectId = 4712 }
                ],
                Owners = []
            };

            await dbAccess.UpdateReqTaskInDb(reqTask);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.UpdateReqTaskCallCount, Is.EqualTo(0));
                Assert.That(apiConn.NewReqElementCallCount, Is.EqualTo(0));
            });
        }

        /// <summary>
        /// The eligibility check asks the api, so a transient failure has to reach the user the way every
        /// other failure of the save does instead of escaping as an unhandled exception.
        /// </summary>
        [Test]
        public async Task UpdateReqTaskInDb_ReportsAFailingFlowCatalogLookupInsteadOfThrowing()
        {
            WfDbAccessTestApiConn apiConn = new() { FlowCatalogQueryFails = true };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            WfReqTask reqTask = new()
            {
                Id = 100,
                TicketId = 77,
                StateId = 1,
                Elements =
                [
                    new() { Id = 0, Field = ElemFieldType.source.ToString(), RequestAction = RequestAction.create.ToString(), FlowNetworkObjectId = 4711 }
                ],
                Owners = []
            };

            await Assert.DoesNotThrowAsync(async () => await dbAccess.UpdateReqTaskInDb(reqTask));
            Assert.That(apiConn.UpdateReqTaskCallCount, Is.EqualTo(0));
        }

        /// <summary>
        /// Same for the insert path, which runs the check against the same api.
        /// </summary>
        [Test]
        public async Task AddReqTaskToDb_ReportsAFailingFlowCatalogLookupInsteadOfThrowing()
        {
            WfDbAccessTestApiConn apiConn = new() { FlowCatalogQueryFails = true };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            WfReqTask reqTask = new()
            {
                TicketId = 77,
                StateId = 1,
                Elements =
                [
                    new() { Field = ElemFieldType.source.ToString(), RequestAction = RequestAction.create.ToString(), FlowNetworkObjectId = 4711 }
                ],
                Owners = []
            };

            long newId = 0;
            await Assert.DoesNotThrowAsync(async () => newId = await dbAccess.AddReqTaskToDb(reqTask));
            Assert.Multiple(() =>
            {
                Assert.That(newId, Is.EqualTo(0));
                Assert.That(apiConn.NewReqTaskCallCount, Is.EqualTo(0));
            });
        }

        /// <summary>
        /// Creating a task inserts every element it carries, whatever id the element happens to hold, so
        /// the request-module strictness has to follow the operation rather than the element id. An
        /// element arriving with an id from somewhere else must not slip past it (SEC-09).
        /// </summary>
        [Test]
        public async Task AddReqTaskToDb_RefusesTaskCarryingAnInternalProtocolIdOnAnElementWithAnId()
        {
            WfDbAccessTestApiConn apiConn = new();
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            WfReqTask reqTask = new()
            {
                TicketId = 77,
                StateId = 1,
                Elements =
                [
                    new()
                    {
                        Id = 4711,
                        Field = ElemFieldType.service.ToString(),
                        RequestAction = RequestAction.create.ToString(),
                        ProtoId = GlobalConst.kAnyIpProtocolId
                    }
                ],
                Owners = []
            };

            long newId = await dbAccess.AddReqTaskToDb(reqTask);

            Assert.Multiple(() =>
            {
                Assert.That(newId, Is.EqualTo(0));
                Assert.That(apiConn.NewReqTaskCallCount, Is.EqualTo(0));
            });
        }

        /// <summary>
        /// The same for a Flow service entry the request module does not offer.
        /// </summary>
        [Test]
        public async Task AddReqTaskToDb_RefusesTaskAttachingTheCanonicalAnyServiceOnAnElementWithAnId()
        {
            WfDbAccessTestApiConn apiConn = new();
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);
            apiConn.LiveFlowSvcObjects = [new FlowSvcObject { Id = 4712, ProtoId = GlobalConst.kAnyIpProtocolId }];

            WfReqTask reqTask = new()
            {
                TicketId = 77,
                StateId = 1,
                Elements =
                [
                    new()
                    {
                        Id = 302,
                        Field = ElemFieldType.service.ToString(),
                        RequestAction = RequestAction.create.ToString(),
                        FlowServiceObjectId = 4712
                    }
                ],
                Owners = []
            };

            long newId = await dbAccess.AddReqTaskToDb(reqTask);

            Assert.Multiple(() =>
            {
                Assert.That(newId, Is.EqualTo(0));
                Assert.That(apiConn.NewReqTaskCallCount, Is.EqualTo(0));
            });
        }

        /// <summary>
        /// A task whose Flow ids all name requestable entries passes the check and is written.
        /// </summary>
        [Test]
        public async Task AddReqTaskToDb_AcceptsTaskAttachingRequestableFlowObjects()
        {
            WfDbAccessTestApiConn apiConn = new();
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            await actionHandler.Init(
            [
                new() { Id = 1, Name = "requested" }
            ]);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);
            apiConn.LiveFlowNwObjects = [new FlowNwObject { Id = 4711 }];

            WfReqTask reqTask = new()
            {
                TicketId = 77,
                StateId = 1,
                Elements =
                [
                    new() { Field = ElemFieldType.source.ToString(), RequestAction = RequestAction.create.ToString(), FlowNetworkObjectId = 4711 }
                ],
                Owners = []
            };

            long newId = await dbAccess.AddReqTaskToDb(reqTask);

            Assert.Multiple(() =>
            {
                Assert.That(newId, Is.EqualTo(201));
                Assert.That(apiConn.NewReqElementCallCount, Is.EqualTo(1));
            });
        }

        [Test]
        public async Task UpdateReqTaskInDb_ReportsMismatchWhenReturnedIdDiffers()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedReqTaskId = 999
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            WfReqTask reqTask = new()
            {
                Id = 100,
                TicketId = 77,
                StateId = 1,
                Elements = [],
                Owners = []
            };

            await dbAccess.UpdateReqTaskInDb(reqTask);

            Assert.That(apiConn.UpdateReqTaskCallCount, Is.EqualTo(1));
        }

        [Test]
        public async Task UpdateReqTaskAdditionalInfo_ReportsMismatchWhenReturnedIdDiffers()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedReqTaskAdditionalInfoId = 999
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            WfReqTask reqTask = new()
            {
                Id = 100,
                AdditionalInfo = "{}"
            };

            await dbAccess.UpdateReqTaskAdditionalInfo(reqTask);

            Assert.That(apiConn.UpdateReqTaskAdditionalInfoCallCount, Is.EqualTo(1));
        }

        [Test]
        public async Task DeleteReqTaskFromDb_ReportsMismatchWhenReturnedIdDiffers()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                DeletedReqTaskId = 999
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            WfReqTask reqTask = new()
            {
                Id = 100
            };

            await dbAccess.DeleteReqTaskFromDb(reqTask);

            Assert.That(apiConn.DeleteReqTaskCallCount, Is.EqualTo(1));
        }

        [Test]
        public async Task AddReqElementToDb_ReturnsZero_WhenInsertReturnsNoIds()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                ReturnNullNewReqElementIds = true
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            WfReqElement element = new()
            {
                TaskId = 100,
                Field = ElemFieldType.service.ToString(),
                RequestAction = RequestAction.create.ToString(),
                FlowServiceObjectId = 7
            };

            MethodInfo? method = typeof(WfDbAccess).GetMethod("AddReqElementToDb", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(method, Is.Not.Null);
            long result = (long)await (Task<long>)method!.Invoke(dbAccess, new object[] { element })!;

            Assert.That(result, Is.EqualTo(0));
            Assert.That(apiConn.NewReqElementCallCount, Is.EqualTo(1));
        }

        [Test]
        public async Task UpdateReqElementInDb_ReportsMismatchWhenReturnedIdDiffers()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedReqElementId = 999
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            WfReqElement element = new()
            {
                Id = 100,
                Field = ElemFieldType.service.ToString(),
                RequestAction = RequestAction.modify.ToString(),
                FlowServiceObjectId = 7
            };

            MethodInfo? method = typeof(WfDbAccess).GetMethod("UpdateReqElementInDb", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(method, Is.Not.Null);
            await (Task)method!.Invoke(dbAccess, new object[] { element })!;

            Assert.That(apiConn.UpdateReqElementCallCount, Is.EqualTo(1));
        }

        [Test]
        public async Task DeleteReqElementFromDb_ReportsMismatchWhenReturnedIdDiffers()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                DeletedReqElementId = 999
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            MethodInfo? method = typeof(WfDbAccess).GetMethod("DeleteReqElementFromDb", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(method, Is.Not.Null);
            await (Task)method!.Invoke(dbAccess, new object[] { 100L })!;

            Assert.That(apiConn.DeleteReqElementCallCount, Is.EqualTo(1));
        }

        [Test]
        public async Task AddImplTaskToDb_ReturnsZero_WhenInsertReturnsNoIds()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                ReturnNullNewImplTaskIds = true
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            WfImplTask implTask = new()
            {
                Id = 0,
                ReqTaskId = 77,
                StateId = 1,
                TaskNumber = 1,
                TaskType = WfTaskType.access.ToString(),
                ImplElements = [],
                RemovedElements = []
            };

            long newId = await dbAccess.AddImplTaskToDb(implTask, new WfReqTask { Id = 77 });

            Assert.That(newId, Is.EqualTo(0));
            Assert.That(apiConn.NewImplTaskCallCount, Is.EqualTo(1));
        }

        [Test]
        public async Task AddImplTaskToDb_StoresInsertedTaskId()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                NewImplTaskId = 401
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            await actionHandler.Init(
            [
                new() { Id = 1, Name = "requested" }
            ]);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            WfImplTask implTask = new()
            {
                Id = 0,
                ReqTaskId = 77,
                StateId = 1,
                TaskNumber = 1,
                TaskType = WfTaskType.access.ToString(),
                ImplElements = [],
                RemovedElements = []
            };

            long newId = await dbAccess.AddImplTaskToDb(implTask, new WfReqTask { Id = 77 });

            Assert.That(newId, Is.EqualTo(401));
            Assert.That(implTask.Id, Is.EqualTo(401));
            Assert.That(apiConn.NewImplTaskCallCount, Is.EqualTo(1));
        }

        [Test]
        public async Task AddImplTaskToDb_PersistsInsertedComments()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                NewImplTaskId = 401,
                NewCommentId = 777
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            await actionHandler.Init(
            [
                new() { Id = 1, Name = "requested" }
            ]);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            WfImplTask implTask = new()
            {
                Id = 0,
                ReqTaskId = 77,
                StateId = 1,
                TaskNumber = 1,
                TaskType = WfTaskType.access.ToString(),
                Comments =
                [
                    new(new WfComment { CommentText = "comment" })
                ],
                ImplElements = [],
                RemovedElements = []
            };

            long newId = await dbAccess.AddImplTaskToDb(implTask, new WfReqTask { Id = 77 });

            Assert.That(newId, Is.EqualTo(401));
            Assert.That(implTask.Comments[0].Comment.Id, Is.EqualTo(777));
            Assert.That(apiConn.NewCommentCallCount, Is.EqualTo(1));
            Assert.That(apiConn.AssignImplCommentCallCount, Is.EqualTo(1));
        }

        [Test]
        public async Task AddImplTaskToDb_ActivatesAfterDurableNestedPersistenceWithExactParent()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                NewImplTaskId = 401,
                NewImplElementId = 501,
                NewCommentId = 601,
                Ticket = new WfTicket { Id = 101 }
            };
            WfReqTask requestTask = new()
            {
                Id = 77,
                TicketId = 101,
                ManagementId = 11,
                TaskType = WfTaskType.access.ToString(),
                RequestAction = RequestAction.create.ToString()
            };
            requestTask.SetDeviceList([21]);
            WfImplTask implementationTask = new()
            {
                TicketId = 101,
                ReqTaskId = 77,
                DeviceId = 21,
                StateId = 1,
                TaskType = WfTaskType.access.ToString(),
                ImplAction = RequestAction.create.ToString(),
                ImplElements = [new WfImplElement()],
                Comments = [new WfCommentDataHelper(new WfComment { CommentText = "persist first" })]
            };
            RecordingRulePositioningWorkflowCaller caller = new()
            {
                Applicability = (parent, createdTask) =>
                {
                    Assert.Multiple(() =>
                    {
                        Assert.That(parent, Is.SameAs(requestTask));
                        Assert.That(createdTask, Is.SameAs(implementationTask));
                        Assert.That(createdTask!.Id, Is.EqualTo(401));
                        Assert.That(createdTask.ImplElements[0].Id, Is.EqualTo(501));
                        Assert.That(createdTask.Comments[0].Comment.Id, Is.EqualTo(601));
                        Assert.That(apiConn.AddHistoryEntryCallCount, Is.EqualTo(1));
                    });
                    return true;
                }
            };
            WfDbAccess dbAccess = await CreatePositioningDbAccess(apiConn, caller);

            long newId = await dbAccess.AddImplTaskToDb(implementationTask, requestTask);

            Assert.Multiple(() =>
            {
                Assert.That(newId, Is.EqualTo(401));
                Assert.That(caller.CalculationCount, Is.EqualTo(1));
                Assert.That(caller.LastRequestTask, Is.SameAs(requestTask));
            });
        }

        [Test]
        public async Task AddImplTaskToDb_MissingInsertResultDoesNotActivateRulePositioning()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                ReturnNullNewImplTaskIds = true,
                Ticket = new WfTicket { Id = 101 }
            };
            RecordingRulePositioningWorkflowCaller caller = new();
            WfDbAccess dbAccess = await CreatePositioningDbAccess(apiConn, caller);
            WfReqTask requestTask = new() { Id = 77, TicketId = 101 };

            long newId = await dbAccess.AddImplTaskToDb(
                new WfImplTask { TicketId = 101, ReqTaskId = 77, StateId = 1 },
                requestTask);

            Assert.Multiple(() =>
            {
                Assert.That(newId, Is.Zero);
                Assert.That(caller.ApplicabilityCount, Is.Zero);
                Assert.That(caller.CalculationCount, Is.Zero);
            });
        }

        [Test]
        public async Task UpdateImplTaskInDb_UpdatesNestedImplementationElements()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedImplTaskId = 100,
                UpdatedImplElementId = 52,
                DeletedImplElementId = 51,
                NewImplElementId = 501
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            await actionHandler.Init(
            [
                new() { Id = 1, Name = "requested" }
            ]);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            WfImplTask implTask = new()
            {
                Id = 100,
                ReqTaskId = 77,
                StateId = 1,
                ImplElements =
                [
                    new() { Id = 0, Field = ElemFieldType.service.ToString(), ImplAction = RequestAction.create.ToString(), FlowServiceObjectId = 7 },
                    new() { Id = 52, Field = ElemFieldType.rule.ToString(), ImplAction = RequestAction.modify.ToString(), RuleUid = "abc" }
                ],
                RemovedElements =
                [
                    new() { Id = 51 }
                ]
            };
            WfReqTask reqTask = new()
            {
                Id = 77,
                Owners = []
            };

            await dbAccess.UpdateImplTaskInDb(implTask, reqTask);

            Assert.That(apiConn.UpdateImplTaskCallCount, Is.EqualTo(1));
            Assert.That(apiConn.NewImplElementCallCount, Is.EqualTo(1));
            Assert.That(apiConn.UpdateImplElementCallCount, Is.EqualTo(1));
            Assert.That(apiConn.DeleteImplElementCallCount, Is.EqualTo(1));
            Assert.That(implTask.ImplElements[0].Id, Is.EqualTo(501));
            Assert.That(implTask.ImplElements[1].Id, Is.EqualTo(52));
        }

        [Test]
        public async Task UpdateImplTaskInDb_ReportsMismatchWhenReturnedIdDiffers()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedImplTaskId = 999
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            WfImplTask implTask = new()
            {
                Id = 100,
                ReqTaskId = 77,
                StateId = 1,
                ImplElements = [],
                Comments = [],
                RemovedElements = []
            };
            WfReqTask reqTask = new()
            {
                Id = 77,
                Owners = []
            };

            await dbAccess.UpdateImplTaskInDb(implTask, reqTask);

            Assert.That(apiConn.UpdateImplTaskCallCount, Is.EqualTo(1));
        }

        [Test]
        public async Task DeleteImplTaskFromDb_ReportsMismatchWhenReturnedIdDiffers()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                DeletedImplTaskId = 999
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            WfImplTask implTask = new()
            {
                Id = 100
            };

            await dbAccess.DeleteImplTaskFromDb(implTask);

            Assert.That(apiConn.DeleteImplTaskCallCount, Is.EqualTo(1));
        }

        [Test]
        public async Task AddImplElementToDb_ReturnsZero_WhenInsertReturnsNoIds()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                ReturnNullNewImplElementIds = true
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            WfImplElement element = new()
            {
                ImplTaskId = 100,
                Field = ElemFieldType.service.ToString(),
                ImplAction = RequestAction.create.ToString(),
                FlowServiceObjectId = 7
            };

            MethodInfo? method = typeof(WfDbAccess).GetMethod("AddImplElementToDb", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(method, Is.Not.Null);
            long result = (long)await (Task<long>)method!.Invoke(dbAccess, new object[] { element })!;

            Assert.That(result, Is.EqualTo(0));
            Assert.That(apiConn.NewImplElementCallCount, Is.EqualTo(1));
        }

        [Test]
        public async Task UpdateImplElementInDb_ReportsMismatchWhenReturnedIdDiffers()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedImplElementId = 999
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            WfImplElement element = new()
            {
                Id = 100,
                Field = ElemFieldType.service.ToString(),
                ImplAction = RequestAction.modify.ToString(),
                FlowServiceObjectId = 7
            };

            MethodInfo? method = typeof(WfDbAccess).GetMethod("UpdateImplElementInDb", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(method, Is.Not.Null);
            await (Task)method!.Invoke(dbAccess, new object[] { element })!;

            Assert.That(apiConn.UpdateImplElementCallCount, Is.EqualTo(1));
        }

        [Test]
        public async Task DeleteImplElementFromDb_ReportsMismatchWhenReturnedIdDiffers()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                DeletedImplElementId = 999
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 42, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            MethodInfo? method = typeof(WfDbAccess).GetMethod("DeleteImplElementFromDb", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(method, Is.Not.Null);
            await (Task)method!.Invoke(dbAccess, new object[] { 100L })!;

            Assert.That(apiConn.DeleteImplElementCallCount, Is.EqualTo(1));
        }

        [Test]
        public async Task FilterWrongOwnersOut_DropsNonOwnerVisibleTickets()
        {
            WfDbAccessTestApiConn apiConn = new() { RegisteredTicketIds = [1] };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 100, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            WfTicket ticket = new() { Id = 2, Requester = new UiUser { DbId = 201 } };
            List<WfTicket> tickets = [ticket];

            MethodInfo? filterMethod = typeof(WfDbAccess).GetMethod("FilterWrongOwnersOut", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(filterMethod, Is.Not.Null);
            Task<List<WfTicket>> filterTask = (Task<List<WfTicket>>)filterMethod!.Invoke(dbAccess, new object?[] { tickets, new List<int> { 7 }, null })!;
            List<WfTicket> filtered = await filterTask;

            Assert.That(filtered, Is.Empty);
        }

        [Test]
        public async Task FetchTicket_ReturnsNull_WhenTicketIsNotOwnerVisible()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                RegisteredTicketIds = [1],
                Ticket = new WfTicket
                {
                    Id = 2,
                    Requester = new UiUser { DbId = 201 }
                }
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 100, false);
            userConfig.ReqOwnerBased = true;
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            WfTicket? ticket = await dbAccess.FetchTicket(2, [7], _ => true);

            Assert.That(ticket, Is.Null);
        }

        [TestCase(true, TestName = "FetchTicket_ReturnsNull_WhenTheTicketQueryFails")]
        [TestCase(false, TestName = "FetchTicket_ReturnsNull_WhenTheQueryReturnsAnotherTicket")]
        public async Task FetchTicket_ReturnsNull_WhenTheTicketCanNotBeRead(bool queryFails)
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                ThrowOnGetTicketById = queryFails,
                // like the empty ticket GetTicket returns after a failed query
                Ticket = new WfTicket()
            };
            UserConfig userConfig = new();
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            WfTicket? ticket = await dbAccess.FetchTicket(2, null, _ => true);

            Assert.That(ticket, Is.Null);
        }

        [Test]
        public async Task FetchTicket_ReturnsNull_WhenTicketFilterRejectsTicket()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                Ticket = new WfTicket
                {
                    Id = 2,
                    Requester = new UiUser { DbId = 201 }
                }
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 100, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            WfTicket? ticket = await dbAccess.FetchTicket(2, null, _ => false);

            Assert.That(ticket, Is.Null);
        }

        [Test]
        public async Task FetchTickets_AppliesOwnerFilterBeforeVisibilityFilter()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                RegisteredTicketIds = [1],
                Tickets =
                [
                    new WfTicket { Id = 1, Requester = new UiUser { DbId = 200 } },
                    new WfTicket { Id = 2, Requester = new UiUser { DbId = 201 } }
                ]
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 100, false);
            userConfig.ReqOwnerBased = true;
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);
            StateMatrix matrix = new() { LowestInputState = 0, LowestEndState = 10 };

            List<WfTicket> tickets = await dbAccess.FetchTickets(matrix, [7], false, false, _ => true);

            Assert.That(tickets, Has.Count.EqualTo(1));
            Assert.That(tickets[0].Id, Is.EqualTo(1));
        }

        [Test]
        public async Task FetchTickets_DoesNotApplyOwnerFilteringForAdmin()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                RegisteredTicketIds = [],
                Tickets =
                [
                    new WfTicket { Id = 1, Requester = new UiUser { DbId = 200 } }
                ]
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 100, false);
            userConfig.ReqOwnerBased = true;
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, true, WorkflowPhases.request);
            StateMatrix matrix = new() { LowestInputState = 0, LowestEndState = 10 };

            List<WfTicket> tickets = await dbAccess.FetchTickets(matrix, [7], false, false, _ => true);

            Assert.That(tickets, Has.Count.EqualTo(1));
            Assert.That(tickets[0].Id, Is.EqualTo(1));
            Assert.That(tickets[0].Editable, Is.True);
        }

        [Test]
        public async Task FetchTicket_ReturnsNull_WhenOwnerListIsEmpty()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                Ticket = new WfTicket
                {
                    Id = 2,
                    Requester = new UiUser { DbId = 201 }
                }
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 100, false);
            userConfig.ReqOwnerBased = true;
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            WfTicket? ticket = await dbAccess.FetchTicket(2, [], _ => true);

            Assert.That(ticket, Is.Null);
        }

        [Test]
        public async Task GetTicket_UpdatesCidrsAndResetsStateTracking()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                Ticket = new WfTicket
                {
                    Id = 2,
                    StateId = 5,
                    Tasks =
                    [
                        new WfReqTask
                        {
                            Id = 11,
                            StateId = 7,
                            Elements =
                            [
                                new WfReqElement
                                {
                                    Id = 21,
                                    IpString = "10.0.0.1"
                                }
                            ]
                        }
                    ]
                }
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 100, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            WfTicket ticket = await dbAccess.GetTicket(2);

            Assert.Multiple(() =>
            {
                Assert.That(ticket.Id, Is.EqualTo(2));
                Assert.That(ticket.StateChanged(), Is.False);
                Assert.That(ticket.Tasks[0].StateChanged(), Is.False);
                Assert.That(ticket.Tasks[0].Elements[0].Cidr, Is.Not.Null);
            });
        }

        [Test]
        public async Task FetchTickets_WithFullTicketsUpdatesCidrsAndResetsStateTracking()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                Tickets =
                [
                    new WfTicket
                    {
                        Id = 1,
                        StateId = 5,
                        Tasks =
                        [
                            new WfReqTask
                            {
                                Id = 11,
                                StateId = 7,
                                Elements =
                                [
                                    new WfReqElement
                                    {
                                        Id = 21,
                                        IpString = "10.0.0.2"
                                    }
                                ]
                            }
                        ]
                    }
                ]
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 100, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);
            StateMatrix matrix = new() { LowestInputState = 0, LowestEndState = 10 };

            List<WfTicket> tickets = await dbAccess.FetchTickets(matrix, null, false, true, null);

            Assert.Multiple(() =>
            {
                Assert.That(tickets, Has.Count.EqualTo(1));
                Assert.That(tickets[0].StateChanged(), Is.False);
                Assert.That(tickets[0].Tasks[0].StateChanged(), Is.False);
                Assert.That(tickets[0].Tasks[0].Elements[0].Cidr, Is.Not.Null);
            });
        }

        [Test]
        public async Task GetTicketsByParameters_AppliesTicketFilter()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                Tickets =
                [
                    new WfTicket { Id = 1 },
                    new WfTicket { Id = 2 }
                ]
            };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 100, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            List<WfTicket> tickets = await dbAccess.GetTicketsByParameters(
                WfTaskType.access.ToString(),
                0,
                10,
                DateTime.UtcNow.AddDays(-7),
                DateTime.UtcNow,
                ticket => ticket.Id == 2);

            Assert.That(tickets, Has.Count.EqualTo(1));
            Assert.That(tickets[0].Id, Is.EqualTo(2));
        }

        [Test]
        public void GetTicketsByParameters_UsesLowerBoundForCutoffDate()
        {
            Assert.That(RequestQueries.getTicketsByParameters, Does.Contain("date_created: { _gte: $createdFrom, _lte: $createdUntil }"));
            Assert.That(RequestQueries.getTicketsByParameters, Does.Contain("owner_responsibles"));
        }

        [Test]
        public async Task FindRuleUid_ReturnsTrue_WhenRuleFound()
        {
            WfDbAccessTestApiConn apiConn = new() { FindRuleUidHasMatch = true };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 100, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            bool found = await dbAccess.FindRuleUid(1, "uid");

            Assert.That(found, Is.True);
        }

        [Test]
        public async Task FindRuleUid_ReturnsFalse_WhenRuleMissing()
        {
            WfDbAccessTestApiConn apiConn = new() { FindRuleUidHasMatch = false };
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConn, 100, false);
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConn, wfHandler);
            WfDbAccess dbAccess = new(DefaultInit.DoNothing, userConfig, apiConn, actionHandler, false, WorkflowPhases.request);

            bool found = await dbAccess.FindRuleUid(1, "uid");

            Assert.That(found, Is.False);
        }

        [Test]
        public void BuildReqTaskUpdateVariables_DoesNotIncludeCreationOnlyFields()
        {
            WfReqTask reqTask = new()
            {
                Title = "Access request",
                TaskNumber = 3,
                StateId = 0,
                TaskType = WfTaskType.access.ToString(),
                RequestAction = RequestAction.create.ToString(),
                RuleAction = 1,
                Tracking = 1,
                Reason = "test",
                AdditionalInfo = "{}",
                FreeText = "text",
                ManagementId = 5
            };

            MethodInfo? buildMethod = typeof(WfDbAccess).GetMethod("BuildReqTaskUpdateVariables", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.That(buildMethod, Is.Not.Null);

            Dictionary<string, object?> variables = (Dictionary<string, object?>)buildMethod!.Invoke(null, [reqTask])!;

            Assert.That(variables.ContainsKey("taskType"), Is.False);
            Assert.That(variables.ContainsKey("taskNumber"), Is.False);
            Assert.That(variables["title"], Is.EqualTo("Access request"));
            Assert.That(variables["state"], Is.EqualTo(0));
            Assert.That(variables["managementId"], Is.EqualTo(5));
        }

        [Test]
        public void BuildReqTaskInsertVariables_IncludesCreationOnlyFields()
        {
            WfReqTask reqTask = new()
            {
                Title = "Access request",
                TaskNumber = 3,
                TaskType = WfTaskType.access.ToString(),
                Locked = true
            };

            MethodInfo? buildMethod = typeof(WfDbAccess).GetMethod("BuildReqTaskInsertVariables", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.That(buildMethod, Is.Not.Null);

            Dictionary<string, object?> variables = (Dictionary<string, object?>)buildMethod!.Invoke(null, [reqTask])!;

            Assert.That(variables["taskNumber"], Is.EqualTo(3));
            Assert.That(variables["taskType"], Is.EqualTo(WfTaskType.access.ToString()));
            Assert.That(variables["locked"], Is.True);
        }

        [Test]
        public void BuildReqElementVariables_ClearsManualPortFieldsForFlowServiceReference()
        {
            WfReqElement element = new()
            {
                Field = ElemFieldType.service.ToString(),
                FlowServiceObjectId = 5,
                Name = "https",
                Port = 0,
                PortEnd = null,
                ProtoId = 0
            };
            MethodInfo? buildMethod = typeof(WfDbAccess).GetMethod("BuildReqElementVariables", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.That(buildMethod, Is.Not.Null);

            Dictionary<string, object?> variables = (Dictionary<string, object?>)buildMethod!.Invoke(null, [element])!;

            Assert.Multiple(() =>
            {
                Assert.That(variables["flowSvcObjId"], Is.EqualTo(5));
                Assert.That(variables["port"], Is.Null);
                Assert.That(variables["portEnd"], Is.Null);
                Assert.That(variables["proto"], Is.Null);
            });
        }

        [Test]
        public void BuildReqElementVariables_KeepsResolvedPortFieldsForFlowServiceReference()
        {
            WfReqElement element = new()
            {
                Field = ElemFieldType.service.ToString(),
                FlowServiceObjectId = 5,
                Name = "https",
                Port = 443,
                PortEnd = null,
                ProtoId = 6
            };
            MethodInfo? buildMethod = typeof(WfDbAccess).GetMethod("BuildReqElementVariables", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.That(buildMethod, Is.Not.Null);

            Dictionary<string, object?> variables = (Dictionary<string, object?>)buildMethod!.Invoke(null, [element])!;

            Assert.Multiple(() =>
            {
                Assert.That(variables["flowSvcObjId"], Is.EqualTo(5));
                Assert.That(variables["port"], Is.EqualTo(443));
                Assert.That(variables["portEnd"], Is.Null);
                Assert.That(variables["proto"], Is.EqualTo(6));
            });
        }

        [Test]
        public void BuildImplTaskUpdateVariables_DoesNotIncludeTaskTypeOrRulePosition()
        {
            WfImplTask implTask = new()
            {
                Title = "Implementation task",
                ReqTaskId = 11,
                TaskNumber = 2,
                StateId = 4,
                TaskType = WfTaskType.group_create.ToString(),
                DeviceId = 7,
                ImplAction = RequestAction.create.ToString(),
                RuleAction = 1,
                Tracking = 1,
                FreeText = "impl text"
            };

            MethodInfo? buildMethod = typeof(WfDbAccess).GetMethod("BuildImplTaskUpdateVariables", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.That(buildMethod, Is.Not.Null);

            Dictionary<string, object?> variables = (Dictionary<string, object?>)buildMethod!.Invoke(null, [implTask])!;

            Assert.That(variables.ContainsKey("taskType"), Is.False);
            Assert.That(variables["title"], Is.EqualTo("Implementation task"));
            Assert.That(variables["reqTaskId"], Is.EqualTo((long)11));
            Assert.That(variables["state"], Is.EqualTo(4));
            Assert.That(variables["device"], Is.EqualTo(7));
            Assert.That(variables.ContainsKey("rulePosition"), Is.False);
        }

        [Test]
        public async Task LogWorkflowChange_WritesPayloadThatSurvivesTheTransportSerializer()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedTicketId = 101,
                Ticket = new WfTicket { Id = 101, Title = "Old title", Requester = new UiUser { DbId = 7 } }
            };
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConn, WorkflowPhases.approval);

            await dbAccess.UpdateTicketInDb(new WfTicket { Id = 101, Title = "Corrected title" });

            // the variables are serialized by the same serializer GraphQlApiConnection uses, so a payload
            // type Json.NET cannot handle would reach the database as wrapper metadata instead of data
            GraphQLRequest request = new() { Query = ModellingQueries.addHistoryEntry, Variables = apiConn.LastHistoryVariables };
            string payload = new NewtonsoftJsonSerializer().SerializeToString(request);
            Assert.Multiple(() =>
            {
                Assert.That(payload, Does.Contain("Old title"));
                Assert.That(payload, Does.Contain("Corrected title"));
                Assert.That(payload, Does.Not.Contain("ValueKind"));
            });
        }

        [Test]
        public async Task UpdateTicketStateInDb_RecordsCompletionDateWithoutStateChange()
        {
            DateTime completion = new(2026, 9, 5, 10, 30, 0, DateTimeKind.Unspecified);
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedTicketId = 101,
                Ticket = new WfTicket { Id = 101, StateId = 60, Requester = new UiUser { DbId = 7 } }
            };
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConn, WorkflowPhases.approval);

            await dbAccess.UpdateTicketStateInDb(new WfTicket { Id = 101, StateId = 60, CompletionDate = completion }, false);

            // the mutation writes closed, deadline and priority, so a change to one of them is a change
            Assert.That(apiConn.AddHistoryEntryCallCount, Is.EqualTo(1));
            Assert.That(HistoryRawValue(apiConn, "newData"), Does.Contain("CompletionDate"));
            Assert.That(HistoryRawValue(apiConn, "oldData"), Does.Contain("null"));
        }

        [Test]
        public async Task UpdateReqTaskStateInDb_RecordsStopTimeWithoutStateChange()
        {
            DateTime stop = new(2026, 9, 5, 11, 0, 0, DateTimeKind.Unspecified);
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedReqTaskId = 100,
                Ticket = new WfTicket
                {
                    Id = 101,
                    Requester = new UiUser { DbId = 7 },
                    Tasks = { new WfReqTask { Id = 100, TicketId = 101, StateId = 60 } }
                }
            };
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConn, WorkflowPhases.implementation);

            await dbAccess.UpdateReqTaskStateInDb(new WfReqTask { Id = 100, TicketId = 101, StateId = 60, Stop = stop }, false);

            Assert.That(apiConn.AddHistoryEntryCallCount, Is.EqualTo(1));
            Assert.That(HistoryRawValue(apiConn, "newData"), Does.Contain("Stop"));
        }

        [Test]
        public async Task UpdateImplTaskStateInDb_RecordsStartTimeWithoutStateChange()
        {
            DateTime start = new(2026, 9, 5, 12, 0, 0, DateTimeKind.Unspecified);
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedImplTaskId = 200,
                Ticket = new WfTicket
                {
                    Id = 101,
                    Requester = new UiUser { DbId = 7 },
                    Tasks = { new WfReqTask { Id = 100, TicketId = 101, ImplementationTasks = { new WfImplTask { Id = 200, TicketId = 101, StateId = 60 } } } }
                }
            };
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConn, WorkflowPhases.implementation);

            await dbAccess.UpdateImplTaskStateInDb(new WfImplTask { Id = 200, TicketId = 101, StateId = 60, Start = start }, false);

            Assert.That(apiConn.AddHistoryEntryCallCount, Is.EqualTo(1));
            Assert.That(HistoryRawValue(apiConn, "newData"), Does.Contain("Start"));
        }

        [Test]
        public async Task UpdateReqTaskAdditionalInfo_IsNeverAuditProofCritical()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedReqTaskAdditionalInfoId = 100,
                Ticket = new WfTicket
                {
                    Id = 101,
                    Requester = new UiUser { DbId = 7 },
                    Tasks = { new WfReqTask { Id = 100, TicketId = 101 } }
                }
            };
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConn, WorkflowPhases.approval);
            WfReqTask reqTask = new() { Id = 100, TicketId = 101 };
            reqTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "77");

            await dbAccess.UpdateReqTaskAdditionalInfo(reqTask);

            // additional info is written by workflow actions, not typed by the user acting on the ticket
            Assert.That(apiConn.AddHistoryEntryCallCount, Is.EqualTo(1));
            Assert.That(HistoryCriticalFlag(apiConn), Is.False);
        }

        [Test]
        public async Task UpdateImplTaskAdditionalInfo_StoresTheRuleUidsWithNonCriticalHistory()
        {
            WfImplTask storedImplTask = new() { Id = 300, TicketId = 101 };
            WfDbAccessTestApiConn apiConn = new()
            {
                Ticket = new WfTicket
                {
                    Id = 101,
                    Requester = new UiUser { DbId = 7 },
                    Tasks = { new WfReqTask { Id = 100, TicketId = 101, ImplementationTasks = [storedImplTask] } }
                }
            };
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConn, WorkflowPhases.implementation);
            WfImplTask implTask = new(storedImplTask);
            implTask.SetImplementedRuleUids(["uid-1", "uid-2"]);

            bool stored = await dbAccess.UpdateImplTaskAdditionalInfo(implTask);

            Assert.Multiple(() =>
            {
                Assert.That(stored, Is.True);
                Assert.That(apiConn.UpdateImplTaskAdditionalInfoCallCount, Is.EqualTo(1));
                Assert.That(apiConn.LastImplTaskAdditionalInfo, Is.EqualTo(implTask.AdditionalInfo));
                Assert.That(apiConn.AddHistoryEntryCallCount, Is.EqualTo(1));
                Assert.That(HistoryRawValue(apiConn, "newData"), Does.Contain("uid-1,uid-2"));
                Assert.That(HistoryCriticalFlag(apiConn), Is.False);
            });
        }

        [Test]
        public async Task UpdateImplTaskAdditionalInfo_StoresWithoutHistoryIfThePreviousStateIsMissing()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                Ticket = new WfTicket { Id = 101, Requester = new UiUser { DbId = 7 }, Tasks = { new WfReqTask { Id = 100, TicketId = 101 } } }
            };
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConn, WorkflowPhases.implementation);
            WfImplTask implTask = new() { Id = 300, TicketId = 101 };
            implTask.SetImplementedRuleUids(["uid-1"]);

            bool stored = await dbAccess.UpdateImplTaskAdditionalInfo(implTask);

            Assert.Multiple(() =>
            {
                Assert.That(stored, Is.True);
                Assert.That(apiConn.UpdateImplTaskAdditionalInfoCallCount, Is.EqualTo(1));
                Assert.That(apiConn.AddHistoryEntryCallCount, Is.Zero);
            });
        }

        [Test]
        public async Task UpdateImplTaskAdditionalInfo_ReportsApiErrorsWithoutThrowing()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                ImplTaskAdditionalInfoUpdateFails = true,
                Ticket = new WfTicket
                {
                    Id = 101,
                    Requester = new UiUser { DbId = 7 },
                    Tasks = { new WfReqTask { Id = 100, TicketId = 101, ImplementationTasks = [new WfImplTask { Id = 300, TicketId = 101 }] } }
                }
            };
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConn, WorkflowPhases.implementation);
            WfImplTask implTask = new() { Id = 300, TicketId = 101 };
            implTask.SetImplementedRuleUids(["uid-1"]);

            bool stored = await dbAccess.UpdateImplTaskAdditionalInfo(implTask);

            Assert.Multiple(() =>
            {
                Assert.That(stored, Is.False);
                Assert.That(apiConn.AddHistoryEntryCallCount, Is.Zero);
            });
        }

        [Test]
        public async Task UpdateImplTaskAdditionalInfo_ReportsMismatchWithoutHistory()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedImplTaskAdditionalInfoId = 999,
                Ticket = new WfTicket
                {
                    Id = 101,
                    Requester = new UiUser { DbId = 7 },
                    Tasks = { new WfReqTask { Id = 100, TicketId = 101, ImplementationTasks = [new WfImplTask { Id = 300, TicketId = 101 }] } }
                }
            };
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConn, WorkflowPhases.implementation);
            WfImplTask implTask = new() { Id = 300, TicketId = 101 };
            implTask.SetImplementedRuleUids(["uid-1"]);

            bool stored = await dbAccess.UpdateImplTaskAdditionalInfo(implTask);

            Assert.Multiple(() =>
            {
                Assert.That(stored, Is.False);
                Assert.That(apiConn.UpdateImplTaskAdditionalInfoCallCount, Is.EqualTo(1));
                Assert.That(apiConn.AddHistoryEntryCallCount, Is.Zero);
            });
        }

        [Test]
        public async Task ReqTaskWrites_ReuseSuppliedPreviousTicketWithoutReadingItAgain()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                NewReqTaskId = 201,
                DeletedReqTaskId = 100,
                UpdatedReqTaskAdditionalInfoId = 100,
                Ticket = new WfTicket
                {
                    Id = 101,
                    Requester = new UiUser { DbId = 7 },
                    Tasks = { new WfReqTask { Id = 100, TicketId = 101 } }
                }
            };
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConn, WorkflowPhases.request);
            WfTicket? storedTicket = await dbAccess.LoadPreviousTicket(101);
            int readsAfterLoad = apiConn.GetTicketByIdCallCount;
            WfReqTask changedTask = new() { Id = 100, TicketId = 101 };
            changedTask.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "77");

            await dbAccess.AddReqTaskToDb(new WfReqTask { Id = 0, TicketId = 101, Title = "New task" }, storedTicket);
            await dbAccess.UpdateReqTaskAdditionalInfo(changedTask, storedTicket);
            await dbAccess.DeleteReqTaskFromDb(new WfReqTask { Id = 100, TicketId = 101, Title = "Removed task" }, storedTicket);

            Assert.That(apiConn.GetTicketByIdCallCount, Is.EqualTo(readsAfterLoad));
            Assert.That(apiConn.AddHistoryEntryCallCount, Is.EqualTo(3));
        }

        [Test]
        public async Task ImplTaskWrites_ReuseSuppliedPreviousTicketWithoutReadingItAgain()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                NewImplTaskId = 200,
                DeletedImplTaskId = 200,
                Ticket = new WfTicket { Id = 101, Requester = new UiUser { DbId = 7 } }
            };
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConn, WorkflowPhases.implementation);
            WfTicket? storedTicket = await dbAccess.LoadPreviousTicket(101);
            int readsAfterLoad = apiConn.GetTicketByIdCallCount;

            await dbAccess.AddImplTaskToDb(
                new WfImplTask { Id = 0, TicketId = 101, Title = "New implementation" },
                new WfReqTask(),
                storedTicket);
            await dbAccess.DeleteImplTaskFromDb(new WfImplTask { Id = 200, TicketId = 101, Title = "Removed implementation" }, storedTicket);

            Assert.That(apiConn.GetTicketByIdCallCount, Is.EqualTo(readsAfterLoad));
            Assert.That(apiConn.AddHistoryEntryCallCount, Is.EqualTo(2));
        }

        [Test]
        public async Task ConfCleanupImplTasks_ReadsPreviousTicketOnceForAllTasks()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                DeletedImplTaskId = 200,
                Ticket = new WfTicket { Id = 101, Requester = new UiUser { DbId = 7 } }
            };
            WfHandler wfHandler = new();
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConn, WorkflowPhases.implementation);
            SetWorkflowContext(wfHandler, dbAccess);
            wfHandler.ActReqTask = new WfReqTask { Id = 100, TicketId = 101 };
            wfHandler.ActReqTask.ImplementationTasks.Add(new WfImplTask { Id = 200, TicketId = 101 });
            wfHandler.ActReqTask.ImplementationTasks.Add(new WfImplTask { Id = 201, TicketId = 101 });
            wfHandler.ActReqTask.ImplementationTasks.Add(new WfImplTask { Id = 202, TicketId = 101 });

            await wfHandler.ConfCleanupImplTasks();

            Assert.That(apiConn.DeleteImplTaskCallCount, Is.EqualTo(3));
            Assert.That(apiConn.GetTicketByIdCallCount, Is.EqualTo(1));
        }

        [Test]
        public async Task SetAddInfoInReqTasks_ReadsPreviousTicketOncePerTicket()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedReqTaskAdditionalInfoId = 100,
                Ticket = new WfTicket
                {
                    Id = 101,
                    Requester = new UiUser { DbId = 7 },
                    Tasks = { new WfReqTask { Id = 100, TicketId = 101 } }
                }
            };
            WfHandler wfHandler = new();
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConn, WorkflowPhases.approval);
            SetWorkflowContext(wfHandler, dbAccess);
            List<WfReqTask> reqTasks =
            [
                new WfReqTask { Id = 100, TicketId = 101 },
                new WfReqTask { Id = 101, TicketId = 101 },
                new WfReqTask { Id = 102, TicketId = 101 }
            ];

            await wfHandler.SetAddInfoInReqTasks(reqTasks, "PolicyCheck", "true");

            Assert.That(apiConn.UpdateReqTaskAdditionalInfoCallCount, Is.EqualTo(3));
            Assert.That(apiConn.GetTicketByIdCallCount, Is.EqualTo(1));
        }

        [Test]
        public async Task UpdateActReqTaskStateFromApprovals_ReadsPreviousTicketOnceForAllImplTasks()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedReqTaskId = 100,
                UpdatedImplTaskId = 200,
                Ticket = new WfTicket
                {
                    Id = 101,
                    Requester = new UiUser { DbId = 7 },
                    Tasks = { new WfReqTask { Id = 100, TicketId = 101 } }
                }
            };
            WfHandler wfHandler = new()
            {
                ActStateMatrix = new StateMatrix { LowestInputState = 0, LowestStartedState = 2, LowestEndState = 5 },
                MasterStateMatrix = new StateMatrix { LowestInputState = 0, LowestStartedState = 2, LowestEndState = 5 }
            };
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConn, WorkflowPhases.approval);
            SetWorkflowContext(wfHandler, dbAccess);
            wfHandler.ActReqTask = new WfReqTask { Id = 100, TicketId = 101 };
            wfHandler.ActTicket = new WfTicket { Id = 101, Tasks = { wfHandler.ActReqTask } };
            wfHandler.ActReqTask.ImplementationTasks.Add(new WfImplTask { Id = 200, TicketId = 101 });
            wfHandler.ActReqTask.ImplementationTasks.Add(new WfImplTask { Id = 201, TicketId = 101 });
            wfHandler.ActReqTask.ImplementationTasks.Add(new WfImplTask { Id = 202, TicketId = 101 });

            MethodInfo? method = typeof(WfHandler).GetMethod("UpdateActReqTaskStateFromApprovals", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(method, Is.Not.Null);
            await (Task)method!.Invoke(wfHandler, WithoutTriggerActions)!;

            // one read for the request task state update, one hoisted read shared by all impl tasks
            Assert.That(apiConn.UpdateImplTaskStateCallCount, Is.EqualTo(3));
            Assert.That(apiConn.GetTicketByIdCallCount, Is.EqualTo(2));
        }

        [Test]
        public async Task LogWorkflowChange_NamesTheAutomation_WhenThereIsNoUserSession()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedTicketId = 101,
                Ticket = new WfTicket { Id = 101, Title = "Old title", Requester = new UiUser { DbId = 7 } }
            };
            // the middleware server writes with a UserConfig that has no user, see UserConfig.ForGlobalSettings
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConn, WorkflowPhases.approval, "");

            await dbAccess.UpdateTicketInDb(new WfTicket { Id = 101, Title = "Corrected title" });

            // changer_id is already null for that role, so an empty changer would leave the row unattributable
            Assert.That(HistoryRawValue(apiConn, "changer"), Does.Contain(Roles.MiddlewareServer));
        }

        [Test]
        public async Task LogWorkflowChange_KeepsTheUserName_WhenThereIsAUserSession()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedTicketId = 101,
                Ticket = new WfTicket { Id = 101, Title = "Old title", Requester = new UiUser { DbId = 7 } }
            };
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConn, WorkflowPhases.approval, "alice");

            await dbAccess.UpdateTicketInDb(new WfTicket { Id = 101, Title = "Corrected title" });

            Assert.Multiple(() =>
            {
                Assert.That(HistoryRawValue(apiConn, "changer"), Does.Contain("alice"));
                Assert.That(HistoryRawValue(apiConn, "changer"), Does.Not.Contain(Roles.MiddlewareServer));
            });
        }

        [Test]
        public async Task LogWorkflowChange_NamesTheCallerId_WhenTheMiddlewareActsForAUser()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedTicketId = 101,
                Ticket = new WfTicket { Id = 101, Title = "Old title", Requester = new UiUser { DbId = 7 } }
            };
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConn, WorkflowPhases.approval, "alice", false, kCallerUserId);

            await dbAccess.UpdateTicketInDb(new WfTicket { Id = 101, Title = "Corrected title" });

            Assert.Multiple(() =>
            {
                // the middleware-server role has no changer_id preset, so only the service mutation may write it
                Assert.That(apiConn.LastHistoryQuery, Is.EqualTo(ModellingQueries.addHistoryEntryAsService));
                Assert.That(HistoryRawValue(apiConn, "changerId"), Is.EqualTo($"{kCallerUserId}"));
            });
        }

        [Test]
        public async Task LogWorkflowChange_LeavesTheChangerIdEmpty_WhenTheMiddlewareActsForAutomation()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedTicketId = 101,
                Ticket = new WfTicket { Id = 101, Title = "Old title", Requester = new UiUser { DbId = 7 } }
            };
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConn, WorkflowPhases.approval, "", false, null);

            await dbAccess.UpdateTicketInDb(new WfTicket { Id = 101, Title = "Corrected title" });

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.LastHistoryQuery, Is.EqualTo(ModellingQueries.addHistoryEntryAsService));
                // a background job has no user record, so changer alone identifies the writer
                Assert.That(HistoryRawValue(apiConn, "changerId"), Is.EqualTo("null"));
                Assert.That(HistoryRawValue(apiConn, "changer"), Does.Contain(Roles.MiddlewareServer));
            });
        }

        [Test]
        public async Task LogWorkflowChange_KeepsTheChangerIdPresetMutation_InTheUiContext()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedTicketId = 101,
                Ticket = new WfTicket { Id = 101, Title = "Old title", Requester = new UiUser { DbId = 7 } }
            };
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConn, WorkflowPhases.approval, "alice", true, kCallerUserId);

            await dbAccess.UpdateTicketInDb(new WfTicket { Id = 101, Title = "Corrected title" });

            // the user roles fill changer_id from the session preset, which removes the column from their
            // insert input - naming it in the mutation would make every UI history insert fail
            Assert.Multiple(() =>
            {
                Assert.That(apiConn.LastHistoryQuery, Is.EqualTo(ModellingQueries.addHistoryEntry));
                Assert.That(apiConn.LastHistoryVariables?.GetType().GetProperty("changerId"), Is.Null);
            });
        }

        [Test]
        public async Task LogWorkflowChange_PassesTheAdminsOwnId_InAnAdminUiSession()
        {
            WfDbAccessTestApiConn apiConn = new()
            {
                UpdatedTicketId = 101,
                Ticket = new WfTicket { Id = 101, Title = "Old title", Requester = new UiUser { DbId = 7 } },
                ActRole = Roles.Admin
            };
            WfDbAccess dbAccess = await CreateHistoryDbAccess(apiConn, WorkflowPhases.approval, "admin-user", true, kCallerUserId);

            await dbAccess.UpdateTicketInDb(new WfTicket { Id = 101, Title = "Corrected title" });

            // Hasura applies no changer_id preset to the admin role: without the id the row could neither be
            // attributed nor confirmed as audit-proof critical, and ChangerId of a middleware caller is ignored
            Assert.Multiple(() =>
            {
                Assert.That(apiConn.LastHistoryQuery, Is.EqualTo(ModellingQueries.addHistoryEntryAsService));
                Assert.That(HistoryRawValue(apiConn, "changerId"), Is.EqualTo("42"));
                Assert.That(HistoryRawValue(apiConn, "auditProofCritical"), Is.EqualTo("true"));
            });
        }

        private static WfState CreatePromotingState(int stateId)
        {
            return new WfState
            {
                Id = stateId,
                Name = "requested",
                Actions =
                [
                    new()
                    {
                        SortOrder = 1,
                        Action = new WfStateAction
                        {
                            Name = "promote created task",
                            ActionType = StateActionTypes.AutoPromote.ToString(),
                            Scope = WfObjectScopes.RequestTask.ToString(),
                            TaskType = WfTaskType.group_create.ToString(),
                            Event = StateActionEvents.OnSet.ToString(),
                            ExternalParams = "100"
                        }
                    }
                ]
            };
        }

        private static WfTicket CreatePromotingTicket()
        {
            return new WfTicket
            {
                Id = 0,
                StateId = 48,
                Requester = new UiUser { DbId = 42 },
                Tasks =
                [
                    new()
                    {
                        StateId = 48,
                        TaskType = WfTaskType.group_create.ToString()
                    },
                    new()
                    {
                        StateId = 48,
                        TaskType = WfTaskType.group_create.ToString()
                    },
                    new()
                    {
                        StateId = 48,
                        TaskType = WfTaskType.group_create.ToString()
                    }
                ]
            };
        }

        private static StateMatrix CreateStateMatrix(int lowestInputState, int lowestStartedState, int lowestEndState)
        {
            return new StateMatrix
            {
                LowestInputState = lowestInputState,
                LowestStartedState = lowestStartedState,
                LowestEndState = lowestEndState
            };
        }

        private static string? HistoryStringValue(WfDbAccessTestApiConn apiConnection, string name)
        {
            PropertyInfo? property = apiConnection.LastHistoryVariables?.GetType().GetProperty(name);
            Assert.That(property, Is.Not.Null);
            return property!.GetValue(apiConnection.LastHistoryVariables)?.ToString();
        }

        private static async Task<WfDbAccess> CreateHistoryDbAccess(WfDbAccessTestApiConn apiConnection, WorkflowPhases phase, string? userName = null)
        {
            return await CreateHistoryDbAccess(apiConnection, phase, userName, true, null);
        }

        private static async Task<WfDbAccess> CreateHistoryDbAccess(WfDbAccessTestApiConn apiConnection, WorkflowPhases phase, string? userName,
            bool isUiContext, int? changerId)
        {
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConnection, 42, false);
            if (userName != null)
            {
                userConfig.User.Name = userName;
            }
            WfHandler wfHandler = new();
            ActionHandler actionHandler = new(apiConnection, wfHandler);
            await actionHandler.Init([]);
            return new WfDbAccess(DefaultInit.DoNothing, userConfig, apiConnection, actionHandler, false, phase, isUiContext) { ChangerId = changerId };
        }

        private static WfTicket CreateSourceTicketWithGroupMemberCorrelation()
        {
            return new WfTicket
            {
                StateId = 1,
                Requester = new UiUser { DbId = 42 },
                Tasks =
                [
                    new WfReqTask
                    {
                        WorkflowEntityId = -8,
                        TaskNumber = 1,
                        TaskType = WfTaskType.object_create.ToString()
                    },
                    new WfReqTask
                    {
                        TaskNumber = 2,
                        TaskType = WfTaskType.group_create.ToString(),
                        Elements =
                        [
                            new WfReqElement
                            {
                                Field = ElemFieldType.source.ToString(),
                                ObjectTaskEntityId = -8
                            }
                        ]
                    }
                ]
            };
        }

        private static WfTicket CreateSavedTicketWithGroupMemberCorrelation()
        {
            return new WfTicket
            {
                Id = 101,
                StateId = 1,
                Requester = new UiUser { DbId = 42 },
                Tasks =
                [
                    new WfReqTask { Id = 210, TaskNumber = 1, TaskType = WfTaskType.object_create.ToString() },
                    new WfReqTask
                    {
                        Id = 110,
                        TaskNumber = 2,
                        TaskType = WfTaskType.group_create.ToString(),
                        Elements = [new WfReqElement { Id = 112, Field = ElemFieldType.source.ToString() }]
                    }
                ]
            };
        }

        private static async Task<WfDbAccess> CreatePositioningDbAccess(
            WfDbAccessTestApiConn apiConnection,
            RecordingRulePositioningWorkflowCaller caller)
        {
            UserConfig userConfig = new();
            await userConfig.InitWithUserId(apiConnection, 42, false);
            ActionHandler actionHandler = new(apiConnection, new WfHandler(), null, true, null, null, caller);
            await actionHandler.Init([]);
            return new WfDbAccess(
                DefaultInit.DoNothing,
                userConfig,
                apiConnection,
                actionHandler,
                false,
                WorkflowPhases.implementation,
                false);
        }

        private static object? HistoryEntryProperty(object? entry, string name)
        {
            PropertyInfo? property = entry?.GetType().GetProperty(name);
            Assert.That(property, Is.Not.Null);
            return property!.GetValue(entry);
        }

        private static string? HistoryEntryValue(object? entry, string name)
        {
            return HistoryEntryProperty(entry, name)?.ToString();
        }

        private static string? HistoryRawValue(WfDbAccessTestApiConn apiConnection, string name)
        {
            PropertyInfo? property = apiConnection.LastHistoryVariables?.GetType().GetProperty(name);
            Assert.That(property, Is.Not.Null);
            // The payload fields are handed to the transport serializer unchanged, so read them back the
            // way that serializer would write them instead of calling ToString on the CLR object.
            return JsonConvert.SerializeObject(property!.GetValue(apiConnection.LastHistoryVariables));
        }

        private static bool HistoryCriticalFlag(WfDbAccessTestApiConn apiConnection)
        {
            PropertyInfo? property = apiConnection.LastHistoryVariables?.GetType().GetProperty("auditProofCritical");
            Assert.That(property, Is.Not.Null);
            return (bool)property!.GetValue(apiConnection.LastHistoryVariables)!;
        }

        private static void SetRequestTaskStateMatrix(WfHandler wfHandler, StateMatrix requestTaskMatrix)
        {
            FieldInfo? stateMatrixField = typeof(WfHandler).GetField("stateMatrixDict", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(stateMatrixField, Is.Not.Null);

            StateMatrixDict stateMatrixDict = new()
            {
                Matrices = new Dictionary<string, StateMatrix>
                {
                    { WfTaskType.group_create.ToString(), requestTaskMatrix }
                }
            };

            stateMatrixField!.SetValue(wfHandler, stateMatrixDict);
        }

        // reflection argument list, kept in a field so no inline array argument is introduced
        private static readonly object[] WithoutTriggerActions = [false];
        private static readonly List<string> ExpectedCreatedTaskIds = ["11", "12"];
        private const int kCallerUserId = 93;

        private static void SetWorkflowContext(WfHandler wfHandler, WfDbAccess dbAccess)
        {
            FieldInfo? dbAccField = typeof(WfHandler).GetField("dbAcc", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(dbAccField, Is.Not.Null);
            dbAccField!.SetValue(wfHandler, dbAccess);
        }
    }
}
