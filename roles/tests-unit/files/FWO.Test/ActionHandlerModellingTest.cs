using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Modelling;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;
using System.Reflection;
using System.Security.Claims;

namespace FWO.Test
{
    /// <summary>
    /// Covers the modelling actions of <see cref="ActionHandler"/>: the request tasks in scope, the roles used, the fallbacks of
    /// the modelling state update, error handling of the connection actions and the display of a requested connection.
    /// </summary>
    [TestFixture]
    internal class ActionHandlerModellingTest
    {
        private const int kOwnerId = 7;
        private const long kTicketId = 77;
        private const string kState = "Implemented";
        private static readonly List<string> kModellingRoles = [Roles.Modeller, Roles.Admin];
        private static readonly List<string> kModellingRolesWithAuditor = [Roles.Modeller, Roles.Admin, Roles.Auditor];

        private sealed class ModellingApiConn : SimulatedApiConnection
        {
            public List<ModellingConnection> ConnectionsByTicket { get; init; } = [];
            public Dictionary<int, ModellingConnection> ConnectionsById { get; init; } = [];
            public List<ModellingConnection> AppConnections { get; init; } = [];
            public string? FailingQuery { get; init; }
            public List<string> Queries { get; } = [];
            public List<object?> Variables { get; } = [];
            public List<string> Roles { get; } = [];
            public List<List<string>> BestRoleLists { get; } = [];

            public int Count(string query)
            {
                return Queries.Count(sentQuery => sentQuery == query);
            }

            public override void SetRole(string role)
            {
                Roles.Add(role);
            }

            public override void SetBestRole(ClaimsPrincipal user, List<string> targetRoleList)
            {
                BestRoleLists.Add(targetRoleList);
            }

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                Queries.Add(query);
                Variables.Add(variables);
                if (query == FailingQuery)
                {
                    throw new HttpRequestException("query failed");
                }
                if (query == ModellingQueries.getWorkflowConnectionsByTicketId)
                {
                    return Task.FromResult((T)(object)new List<ModellingConnection>(ConnectionsByTicket));
                }
                if (query == ModellingQueries.getWorkflowConnectionById)
                {
                    int id = Convert.ToInt32(variables?.GetType().GetProperty("id")?.GetValue(variables));
                    List<ModellingConnection> connections = ConnectionsById.TryGetValue(id, out ModellingConnection? connection) ? [connection] : [];
                    return Task.FromResult((T)(object)connections);
                }
                if (query == ModellingQueries.getConnections)
                {
                    return Task.FromResult((T)(object)new List<ModellingConnection>(AppConnections));
                }
                if (query == ModellingQueries.getAppRoleById || query == ModellingQueries.getServiceGroupById)
                {
                    // the modelling object is not stored
                    return Task.FromResult(default(T)!);
                }
                if (typeof(T) == typeof(ReturnId))
                {
                    return Task.FromResult((T)(object)new ReturnId { AffectedRows = 1 });
                }
                if (typeof(T) == typeof(ReturnIdWrapper))
                {
                    return Task.FromResult((T)(object)new ReturnIdWrapper { ReturnIds = [new ReturnId { NewIdLong = 1 }] });
                }
                if (typeof(T).IsArray)
                {
                    return Task.FromResult((T)(object)Array.CreateInstance(typeof(T).GetElementType()!, 0));
                }
                // the remaining reads, e.g. those of the connection handler initialization, find nothing
                return Task.FromResult(typeof(T).GetConstructor(Type.EmptyTypes) != null ? Activator.CreateInstance<T>() : default!);
            }
        }

        private static List<FwoOwnerDataHelper> TaskOwners()
        {
            return [new FwoOwnerDataHelper { Owner = new FwoOwner { Id = kOwnerId } }];
        }

        private static WfReqTask CreateAccessTask(long id, int? connId = null)
        {
            WfReqTask reqTask = new() { Id = id, TicketId = kTicketId, TaskType = WfTaskType.access.ToString(), Owners = TaskOwners() };
            if (connId != null)
            {
                reqTask.SetAddInfo(AdditionalInfoKeys.ConnId, connId.Value.ToString());
            }
            return reqTask;
        }

        private static WfHandler CreateWfHandler()
        {
            return new WfHandler { AuthUser = new ClaimsPrincipal() };
        }

        private static T GetVariable<T>(object? variables, string name)
        {
            return (T)(variables?.GetType().GetProperty(name)?.GetValue(variables) ?? throw new AssertionException($"Variable {name} not set."));
        }

        private static object? InvokePrivate(ActionHandler handler, string methodName, params object?[] arguments)
        {
            MethodInfo method = typeof(ActionHandler).GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(typeof(ActionHandler).FullName, methodName);
            return method.Invoke(handler, arguments);
        }

        [Test]
        public async Task UpdateModelling_WithConfiguredMarkerAndProposedApp_UpdatesConnectionOfTaskOwner()
        {
            ModellingApiConn apiConn = new()
            {
                ConnectionsById = { [41] = new ModellingConnection { Id = 41, AppId = null, ProposedAppId = kOwnerId, Properties = null } }
            };
            WfHandler wfHandler = CreateWfHandler();
            wfHandler.userConfig.ModIntegrationStateMarker = " IntegrationState ";
            ActionHandler handler = new(apiConn, wfHandler);

            int updated = await handler.UpdateModelling($" {kState} ", CreateAccessTask(1, 41), WfObjectScopes.RequestTask, null);

            object? connectionVars = apiConn.Variables[apiConn.Queries.IndexOf(ModellingQueries.updateConnectionProperties)];
            Assert.Multiple(() =>
            {
                Assert.That(updated, Is.EqualTo(1));
                Assert.That(apiConn.Count(ModellingQueries.getWorkflowConnectionsByTicketId), Is.EqualTo(0));
                Assert.That(GetVariable<string>(connectionVars, "connProp"), Does.Contain($"\"IntegrationState\":\"{kState} | "));
                Assert.That(apiConn.BestRoleLists.Single(), Is.EqualTo(kModellingRoles));
            });
        }

        [Test]
        public async Task UpdateModelling_TicketWithoutConnectionIdsInMiddleware_UpdatesStoredConnectionsOfTicket()
        {
            ModellingApiConn apiConn = new()
            {
                ConnectionsByTicket = [new ModellingConnection { Id = 41 }, new ModellingConnection { Id = 0 }]
            };
            ActionHandler handler = new(apiConn, CreateWfHandler(), null, true);
            WfTicket ticket = new() { Id = kTicketId, Tasks = [CreateAccessTask(1)] };

            int updated = await handler.UpdateModelling(kState, ticket, WfObjectScopes.Ticket, kTicketId);

            Assert.Multiple(() =>
            {
                Assert.That(updated, Is.EqualTo(1));
                Assert.That(apiConn.Count(ModellingQueries.updateConnectionProperties), Is.EqualTo(1));
                Assert.That(apiConn.Roles.Single(), Is.EqualTo(Roles.MiddlewareServer));
                Assert.That(apiConn.BestRoleLists, Is.Empty);
            });
        }

        [Test]
        public async Task UpdateModelling_TicketWithoutConnectionIdsAndTicketId_UpdatesNothing()
        {
            ModellingApiConn apiConn = new() { ConnectionsByTicket = [new ModellingConnection { Id = 41 }] };
            ActionHandler handler = new(apiConn, CreateWfHandler());
            WfTicket ticket = new() { Id = kTicketId, Tasks = [CreateAccessTask(1)] };

            int updated = await handler.UpdateModelling(kState, ticket, WfObjectScopes.Ticket, null);

            Assert.Multiple(() =>
            {
                Assert.That(updated, Is.EqualTo(0));
                Assert.That(apiConn.Queries, Is.Empty);
            });
        }

        [Test]
        public async Task UpdateModelling_WithUnknownConnectionAndUnstoredGroups_UpdatesNothing()
        {
            ModellingApiConn apiConn = new();
            ActionHandler handler = new(apiConn, CreateWfHandler());
            WfReqTask groupTask = new() { Id = 2, TaskType = WfTaskType.group_modify.ToString(), Owners = TaskOwners() };
            groupTask.SetAddInfo(AdditionalInfoKeys.AppRoleId, "503");
            groupTask.SetAddInfo(AdditionalInfoKeys.SvcGrpId, "603");
            WfTicket ticket = new() { Id = kTicketId, Tasks = [CreateAccessTask(1, 44), groupTask] };

            int updated = await handler.UpdateModelling(kState, ticket, WfObjectScopes.Ticket, kTicketId);

            Assert.Multiple(() =>
            {
                Assert.That(updated, Is.EqualTo(0));
                Assert.That(apiConn.Count(ModellingQueries.getWorkflowConnectionById), Is.EqualTo(1));
                Assert.That(apiConn.Count(ModellingQueries.getAppRoleById), Is.EqualTo(1));
                Assert.That(apiConn.Count(ModellingQueries.getServiceGroupById), Is.EqualTo(1));
                Assert.That(apiConn.Queries, Has.No.Member(ModellingQueries.updateConnectionProperties));
                Assert.That(apiConn.Queries, Has.No.Member(ModellingQueries.updateNwGroupComment));
                Assert.That(apiConn.Queries, Has.No.Member(ModellingQueries.updateServiceGroupComment));
            });
        }

        [Test]
        public async Task UpdateModelling_RequestTaskWithoutConnectionIdAndWithBlankMarker_UpdatesNothing()
        {
            ModellingApiConn apiConn = new() { ConnectionsByTicket = [new ModellingConnection { Id = 41 }] };
            WfHandler wfHandler = CreateWfHandler();
            wfHandler.userConfig.ModIntegrationStateMarker = " ";
            ActionHandler handler = new(apiConn, wfHandler);

            // Only a ticket falls back to the connections stored for the ticket.
            int updated = await handler.UpdateModelling(kState, CreateAccessTask(1), WfObjectScopes.RequestTask, kTicketId);

            Assert.Multiple(() =>
            {
                Assert.That(updated, Is.EqualTo(0));
                Assert.That(apiConn.Queries, Is.Empty);
            });
        }

        [Test]
        public async Task UpdateModelling_WithoutAuthenticatedUser_UpdatesNothing()
        {
            ModellingApiConn apiConn = new() { ConnectionsById = { [41] = new ModellingConnection { Id = 41, AppId = kOwnerId } } };
            ActionHandler handler = new(apiConn, new WfHandler { AuthUser = null });

            int updated = await handler.UpdateModelling(kState, CreateAccessTask(1, 41), WfObjectScopes.RequestTask, null);

            Assert.Multiple(() =>
            {
                Assert.That(updated, Is.EqualTo(0));
                Assert.That(apiConn.Queries, Is.Empty);
            });
        }

        [Test]
        public void GetScopedRequestTasks_UsesScopeOrActiveObjectsOfWorkflowHandler()
        {
            WfHandler wfHandler = CreateWfHandler();
            ActionHandler handler = new(new ModellingApiConn(), wfHandler);
            WfReqTask actReqTask = CreateAccessTask(1);
            WfReqTask otherTask = CreateAccessTask(2);
            wfHandler.ActReqTask = actReqTask;
            wfHandler.ActTicket = new WfTicket { Id = kTicketId, Tasks = [actReqTask, otherTask] };

            List<WfReqTask> GetScopedTasks(WfStatefulObject statefulObject, WfObjectScopes scope)
            {
                return (List<WfReqTask>)InvokePrivate(handler, "GetScopedRequestTasks", statefulObject, scope)!;
            }

            List<WfReqTask> implTaskScope = GetScopedTasks(new WfImplTask(), WfObjectScopes.ImplementationTask);
            List<WfReqTask> approvalScope = GetScopedTasks(new WfApproval(), WfObjectScopes.Approval);
            List<WfReqTask> mismatchedTicketScope = GetScopedTasks(new WfReqTask(), WfObjectScopes.Ticket);
            wfHandler.ActReqTask = new WfReqTask();
            List<WfReqTask> implTaskScopeWithoutReqTask = GetScopedTasks(new WfImplTask(), WfObjectScopes.ImplementationTask);
            List<WfReqTask> approvalScopeWithoutReqTask = GetScopedTasks(new WfApproval(), WfObjectScopes.Approval);
            wfHandler.ActTicket = new WfTicket();
            List<WfReqTask> withoutAnyTask = GetScopedTasks(new WfImplTask(), WfObjectScopes.ImplementationTask);

            Assert.Multiple(() =>
            {
                Assert.That(implTaskScope.Single(), Is.SameAs(actReqTask));
                Assert.That(approvalScope.Single(), Is.SameAs(actReqTask));
                Assert.That(mismatchedTicketScope, Is.EqualTo(new List<WfReqTask> { actReqTask, otherTask }));
                Assert.That(implTaskScopeWithoutReqTask, Is.EqualTo(new List<WfReqTask> { actReqTask, otherTask }));
                Assert.That(approvalScopeWithoutReqTask, Is.EqualTo(new List<WfReqTask> { actReqTask, otherTask }));
                Assert.That(withoutAnyTask, Is.Empty);
            });
        }

        [Test]
        public async Task LoadWorkflowConnectionsByTicketId_WithoutTicketId_ReturnsNoConnections()
        {
            ModellingApiConn apiConn = new() { ConnectionsByTicket = [new ModellingConnection { Id = 41 }] };
            ActionHandler handler = new(apiConn, CreateWfHandler());

            List<ModellingConnection> connections = await (Task<List<ModellingConnection>>)InvokePrivate(handler, "LoadWorkflowConnectionsByTicketId", [null])!;

            Assert.Multiple(() =>
            {
                Assert.That(connections, Is.Empty);
                Assert.That(apiConn.Queries, Is.Empty);
            });
        }

        [Test]
        public async Task ConnectionActions_WithoutOwnerOrTicket_DoNothing()
        {
            ModellingApiConn apiConn = new() { ConnectionsByTicket = [new ModellingConnection { Id = 41, IsRequested = true }] };
            ActionHandler handler = new(apiConn, CreateWfHandler());
            FwoOwner owner = new() { Id = kOwnerId };

            await handler.UpdateConnectionOwner(null, kTicketId);
            await handler.UpdateConnectionOwner(owner, null);
            await handler.UpdateConnectionPublish(null, kTicketId);
            await handler.UpdateConnectionPublish(owner, null);
            await handler.UpdateConnectionReject(null, kTicketId);
            await handler.UpdateConnectionReject(owner, null);

            Assert.That(apiConn.Queries, Is.Empty);
        }

        [Test]
        public async Task ConnectionActions_WhenConnectionsCannotBeRead_DoNotThrow()
        {
            ModellingApiConn apiConn = new() { FailingQuery = ModellingQueries.getWorkflowConnectionsByTicketId };
            ActionHandler handler = new(apiConn, CreateWfHandler());
            FwoOwner owner = new() { Id = kOwnerId };

            await handler.UpdateConnectionOwner(owner, kTicketId);
            await handler.UpdateConnectionPublish(owner, kTicketId);
            await handler.UpdateConnectionReject(owner, kTicketId);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.Count(ModellingQueries.getWorkflowConnectionsByTicketId), Is.EqualTo(3));
                Assert.That(apiConn.Queries, Has.No.Member(ModellingQueries.updateProposedConnectionOwner));
                Assert.That(apiConn.Queries, Has.No.Member(ModellingQueries.updateConnectionPublish));
                Assert.That(apiConn.Queries, Has.No.Member(ModellingQueries.updateConnectionProperties));
            });
        }

        [Test]
        public async Task ConnectionActions_OnRequestedInterface_UpdateItAndWriteHistory()
        {
            ModellingApiConn apiConn = new()
            {
                ConnectionsByTicket = [new ModellingConnection { Id = 41, Name = "Interface", IsInterface = true, IsRequested = true, AppId = 5, ProposedAppId = kOwnerId }]
            };
            ActionHandler handler = new(apiConn, CreateWfHandler());
            FwoOwner owner = new() { Id = kOwnerId };

            await handler.UpdateConnectionOwner(owner, kTicketId);
            await handler.UpdateConnectionReject(owner, kTicketId);
            await handler.UpdateConnectionPublish(owner, kTicketId);

            object? publishVars = apiConn.Variables[apiConn.Queries.IndexOf(ModellingQueries.updateConnectionPublish)];
            Assert.Multiple(() =>
            {
                Assert.That(apiConn.Count(ModellingQueries.updateProposedConnectionOwner), Is.EqualTo(1));
                Assert.That(apiConn.Count(ModellingQueries.updateConnectionProperties), Is.EqualTo(1));
                Assert.That(apiConn.Count(ModellingQueries.updateConnectionPublish), Is.EqualTo(1));
                Assert.That(apiConn.Count(ModellingQueries.addHistoryEntry), Is.EqualTo(3));
                // An interface that already has an app keeps it and its proposed app.
                Assert.That(GetVariable<int?>(publishVars, "appId"), Is.EqualTo(5));
                Assert.That(GetVariable<int?>(publishVars, "proposedAppId"), Is.EqualTo(kOwnerId));
            });
        }

        [Test]
        public async Task PublishInterface_WithoutAnyApp_PublishesWithoutApp()
        {
            ModellingApiConn apiConn = new()
            {
                ConnectionsByTicket = [new ModellingConnection { Id = 41, Name = "Connection", IsRequested = true, AppId = null, ProposedAppId = null }]
            };
            ActionHandler handler = new(apiConn, CreateWfHandler());

            await handler.UpdateConnectionPublish(new FwoOwner { Id = kOwnerId }, kTicketId);

            object? publishVars = apiConn.Variables[apiConn.Queries.IndexOf(ModellingQueries.updateConnectionPublish)];
            Assert.Multiple(() =>
            {
                Assert.That(publishVars?.GetType().GetProperty("appId")?.GetValue(publishVars), Is.Null);
                Assert.That(publishVars?.GetType().GetProperty("proposedAppId")?.GetValue(publishVars), Is.Null);
            });
        }

        private static (WfHandler WfHandler, WfTicket Ticket, WfReqTask InterfaceTask) CreateInterfaceRequest(int? connId)
        {
            WfHandler wfHandler = CreateWfHandler();
            WfHandlerTestAccess.SetMatrix(wfHandler, WfTaskType.new_interface.ToString(), new StateMatrix());
            WfReqTask interfaceTask = new() { Id = 3, TicketId = kTicketId, TaskType = WfTaskType.new_interface.ToString(), Owners = TaskOwners() };
            if (connId != null)
            {
                interfaceTask.SetAddInfo(AdditionalInfoKeys.ConnId, connId.Value.ToString());
            }
            WfTicket ticket = new() { Id = kTicketId, Tasks = [CreateAccessTask(1), interfaceTask] };
            return (wfHandler, ticket, interfaceTask);
        }

        [Test]
        public async Task DisplayConnection_OfRequestedInterface_InitializesConnectionHandler()
        {
            ModellingApiConn apiConn = new()
            {
                AppConnections = [new ModellingConnection { Id = 40 }, new ModellingConnection { Id = 41, Name = "Interface", IsInterface = true }]
            };
            (WfHandler wfHandler, WfTicket ticket, WfReqTask interfaceTask) = CreateInterfaceRequest(41);
            ActionHandler handler = new(apiConn, wfHandler);

            await handler.DisplayConnection(ticket, WfObjectScopes.Ticket);

            Assert.Multiple(() =>
            {
                Assert.That(handler.DisplayConnectionMode, Is.True);
                Assert.That(handler.ConnHandler, Is.Not.Null);
                Assert.That(handler.ConnHandler!.ActConn.Id, Is.EqualTo(41));
                Assert.That(wfHandler.ActReqTask.Id, Is.EqualTo(interfaceTask.Id));
                Assert.That(GetVariable<int>(apiConn.Variables[apiConn.Queries.IndexOf(ModellingQueries.getConnections)], "appId"), Is.EqualTo(kOwnerId));
                Assert.That(apiConn.BestRoleLists.First(), Is.EqualTo(kModellingRolesWithAuditor));
            });
        }

        [Test]
        public async Task DisplayConnection_WithConnectionNotOfOwner_DoesNotDisplay()
        {
            ModellingApiConn apiConn = new() { AppConnections = [new ModellingConnection { Id = 40 }] };
            (WfHandler wfHandler, WfTicket ticket, _) = CreateInterfaceRequest(41);
            ActionHandler handler = new(apiConn, wfHandler);

            await handler.DisplayConnection(ticket, WfObjectScopes.Ticket);

            Assert.Multiple(() =>
            {
                Assert.That(handler.DisplayConnectionMode, Is.False);
                Assert.That(handler.ConnHandler, Is.Null);
                Assert.That(apiConn.Count(ModellingQueries.getConnections), Is.EqualTo(1));
            });
        }

        [Test]
        public async Task DisplayConnection_WithoutConnectionIdOrOwner_DoesNotReadConnections()
        {
            ModellingApiConn apiConn = new();
            (WfHandler wfHandler, WfTicket ticketWithoutConnId, _) = CreateInterfaceRequest(null);
            ActionHandler handler = new(apiConn, wfHandler);
            WfReqTask taskWithoutOwner = CreateAccessTask(1, 41);
            taskWithoutOwner.Owners = [];
            WfTicket ticketWithoutOwner = new() { Id = kTicketId, Tasks = [taskWithoutOwner] };

            await handler.DisplayConnection(ticketWithoutConnId, WfObjectScopes.Ticket);
            // Without an interface task the active request task is used.
            wfHandler.ActReqTask = taskWithoutOwner;
            await handler.DisplayConnection(ticketWithoutOwner, WfObjectScopes.Ticket);
            wfHandler.ActReqTask = CreateAccessTask(1, 41);
            wfHandler.ActReqTask.Owners = null!;
            await handler.DisplayConnection(new WfTicket { Id = kTicketId }, WfObjectScopes.Ticket);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.Queries, Is.Empty);
                Assert.That(handler.DisplayConnectionMode, Is.False);
            });
        }

        [Test]
        public async Task DisplayConnection_WithObjectNotMatchingScope_DoesNotThrow()
        {
            ModellingApiConn apiConn = new();
            ActionHandler handler = new(apiConn, CreateWfHandler());

            await handler.DisplayConnection(new WfReqTask(), WfObjectScopes.Ticket);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.Queries, Is.Empty);
                Assert.That(handler.DisplayConnectionMode, Is.False);
            });
        }
    }
}
