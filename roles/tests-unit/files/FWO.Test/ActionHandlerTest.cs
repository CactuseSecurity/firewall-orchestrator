using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Data.Middleware;
using FWO.Data.Modelling;
using FWO.Data.RulePositioning;
using FWO.Data.Workflow;
using FWO.Middleware.Client;
using FWO.Services;
using FWO.Services.RulePositioning;
using FWO.Services.Workflow;
using FWO.Test.Mocks;
using NetTools;
using NUnit.Framework;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace FWO.Test
{
    [TestFixture]
    [NonParallelizable]
    internal partial class ActionHandlerTest
    {
        private static readonly int[] kExpectedNotificationIds = [3, 5];

        private sealed class ActionHandlerTestApiConn : SimulatedApiConnection
        {
            public List<WfState> States { get; set; } = [];
            public List<FwoNotification> Notifications { get; set; } = [];
            public WfTicket FullTicket { get; set; } = new();
            public List<ModellingConnection> ConnectionsByTicket { get; set; } = [];
            public Dictionary<int, ModellingConnection> ConnectionsById { get; set; } = [];
            public Dictionary<long, ModellingAppRole> AppRolesById { get; set; } = [];
            public Dictionary<int, ModellingServiceGroup> ServiceGroupsById { get; set; } = [];
            public List<NetworkZone> MatrixNetworkZones { get; set; } = [];
            public List<int> MatrixIdsQueried { get; } = [];
            public int UpdateNotificationsLastSentAffectedRows { get; set; }
            public List<int> UpdatedNotificationLastSentIds { get; private set; } = [];
            public bool ThrowOnAddAlert { get; set; }
            public List<Alert> OpenAlerts { get; set; } = [];

            /// <summary>
            /// Lets the record of the executed state change fail the way a transient api error would.
            /// </summary>
            public bool ThrowOnRecordStateChangeExecution { get; set; }

            /// <summary>
            /// Variables of every recorded state change, so a test can check what was written.
            /// </summary>
            public List<object?> RecordedStateChangeVariables { get; } = [];
            public bool ThrowOnGetTicketById { get; set; }
            public bool ThrowOnUpdateNotificationsLastSent { get; set; }
            public List<string> Queries { get; } = [];
            public List<object?> Variables { get; } = [];
            private readonly List<Management> managements = [new() { Id = 1, Name = "Mgmt1" }];
            private readonly List<Rule> rules =
            [
                new Rule
                {
                    Id = 1,
                    Uid = "rule-1",
                    MgmtId = 1,
                    Action = "accept",
                    Services = [new ServiceWrapper { Content = new NetworkService { Uid = "svc-pass", Name = "SvcPass" } }]
                }
            ];
            private readonly CompliancePolicy compliantPolicy = new()
            {
                Id = 5,
                Criteria =
                [
                    new ComplianceCriterionWrapper
                    {
                        Content = new ComplianceCriterion { Id = 1, Name = "PassPolicy", CriterionType = nameof(CriterionType.ForbiddenService), Content = "svc-deny" }
                    }
                ]
            };
            private readonly CompliancePolicy nonCompliantPolicy = new()
            {
                Id = 9,
                Criteria =
                [
                    new ComplianceCriterionWrapper
                    {
                        Content = new ComplianceCriterion { Id = 2, Name = "FailPolicy", CriterionType = nameof(CriterionType.ForbiddenService), Content = "svc-pass" }
                    }
                ]
            };

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, FWO.Api.Client.QueryChunkingOptions? chunkingOptions = null)
            {
                Queries.Add(query);
                Variables.Add(variables);
                return HandleRequestQueries<T>(query, variables)
                    ?? HandleModellingQueries<T>(query, variables)
                    ?? HandleReferenceQueries<T>(query, variables)
                    ?? HandleStmQueries<T>(query)
                    ?? throw new AssertionException($"Unexpected query: {query}");
            }

            private Task<T>? HandleRequestQueries<T>(string query, object? variables)
            {
                if (query == RequestQueries.getStates)
                {
                    return Task.FromResult((T)(object)States);
                }
                if (query == RequestQueries.recordStateChangeExecution)
                {
                    if (ThrowOnRecordStateChangeExecution)
                    {
                        throw new InvalidOperationException("recording the executed state change failed");
                    }
                    RecordedStateChangeVariables.Add(variables);
                    return Task.FromResult((T)(object)new ReturnId { AffectedRows = 1 });
                }
                if (query == MonitorQueries.getOpenAlerts)
                {
                    return Task.FromResult((T)(object)OpenAlerts);
                }
                if (query == MonitorQueries.addAlert)
                {
                    if (ThrowOnAddAlert)
                    {
                        throw new InvalidOperationException("alert failed");
                    }
                    return Task.FromResult((T)(object)new ReturnIdWrapper());
                }
                if (query == NotificationQueries.getNotifications)
                {
                    return Task.FromResult((T)(object)Notifications);
                }
                if (query == NotificationQueries.updateNotificationsLastSent)
                {
                    if (ThrowOnUpdateNotificationsLastSent)
                    {
                        throw new InvalidOperationException("last_sent update failed");
                    }
                    UpdatedNotificationLastSentIds = GetVariable<List<int>>(variables, "ids");
                    return Task.FromResult((T)(object)new ReturnId { AffectedRows = UpdateNotificationsLastSentAffectedRows });
                }
                if (query == NotificationQueries.insertNotificationLog)
                {
                    return Task.FromResult((T)(object)new ReturnIdWrapper
                    {
                        ReturnIds = [new ReturnId { Id = 1 }]
                    });
                }
                if (query == NotificationQueries.updateNotificationLog)
                {
                    return Task.FromResult((T)(object)new ReturnId { AffectedRows = 1 });
                }
                if (query == OwnerQueries.getOwnerResponsibleTypes)
                {
                    return Task.FromResult((T)(object)new List<OwnerResponsibleType>());
                }
                if (query == AuthQueries.getUserEmails)
                {
                    return Task.FromResult((T)(object)new List<UiUser>());
                }
                if (query == RequestQueries.updateTicketStateIfUnchanged)
                {
                    return Task.FromResult((T)(object)new ReturnId { AffectedRows = 1 });
                }
                if (query == RequestQueries.updateRequestTaskState)
                {
                    long id = GetVariable<long>(variables, "id");
                    return Task.FromResult((T)(object)new ReturnId { UpdatedIdLong = id });
                }
                if (query == RequestQueries.getTicketById)
                {
                    if (ThrowOnGetTicketById)
                    {
                        throw new InvalidOperationException("ticket loading failed");
                    }
                    return Task.FromResult((T)(object)FullTicket);
                }
                return null;
            }

            private Task<T>? HandleModellingQueries<T>(string query, object? variables)
            {
                if (query == ModellingQueries.getConnectionsByTicketId
                    || query == ModellingQueries.getWorkflowConnectionsByTicketId)
                {
                    return Task.FromResult((T)(object)ConnectionsByTicket);
                }
                if (query == ModellingQueries.getConnectionById
                    || query == ModellingQueries.getWorkflowConnectionById)
                {
                    int id = GetVariable<int>(variables, "id");
                    List<ModellingConnection> connections = ConnectionsById.TryGetValue(id, out ModellingConnection? connection)
                        ? [connection]
                        : [];
                    return Task.FromResult((T)(object)connections);
                }
                if (query == ModellingQueries.getAppRoleById)
                {
                    long id = GetVariable<long>(variables, "id");
                    return Task.FromResult((T)(object)(AppRolesById.TryGetValue(id, out ModellingAppRole? appRole) ? appRole : new ModellingAppRole()));
                }
                if (query == ModellingQueries.getServiceGroupById)
                {
                    int id = GetVariable<int>(variables, "id");
                    return Task.FromResult((T)(object)(ServiceGroupsById.TryGetValue(id, out ModellingServiceGroup? serviceGroup) ? serviceGroup : new ModellingServiceGroup()));
                }
                if (query == ModellingQueries.updateConnectionProperties
                    || query == ModellingQueries.updateProposedConnectionOwner
                    || query == ModellingQueries.updateConnectionPublish
                    || query == ModellingQueries.updateNwGroupComment
                    || query == ModellingQueries.updateServiceGroupComment)
                {
                    return Task.FromResult((T)(object)new ReturnId());
                }
                if (query == ModellingQueries.addHistoryEntry)
                {
                    return Task.FromResult((T)(object)new ReturnIdWrapper());
                }
                return null;
            }

            private Task<T>? HandleReferenceQueries<T>(string query, object? variables)
            {
                if (query == DeviceQueries.getManagementNames)
                {
                    return Task.FromResult((T)(object)managements);
                }
                if (query == RuleQueries.countActiveRules)
                {
                    return Task.FromResult((T)(object)new AggregateCount { Aggregate = new Aggregate { Count = rules.Count } });
                }
                if (query == RuleQueries.getRulesForSelectedManagements || query == RuleQueries.getRuleDetailsById)
                {
                    return Task.FromResult((T)(object)rules);
                }
                if (query == ImportQueries.getMaxImportId)
                {
                    return Task.FromResult((T)(object)new Import());
                }
                if (query == ComplianceQueries.getPolicyById)
                {
                    int policyId = GetVariable<int>(variables, "id");
                    return Task.FromResult((T)(object)(policyId == compliantPolicy.Id ? compliantPolicy : nonCompliantPolicy));
                }
                if (query == NetworkZoneQueries.getNetworkZonesForMatrix)
                {
                    MatrixIdsQueried.Add(GetVariable<int>(variables, "criterionId"));
                    return Task.FromResult((T)(object)MatrixNetworkZones);
                }
                if (query == FlowQueries.getFlowSyncNwObjects)
                {
                    return Task.FromResult((T)(object)new List<FlowNwObject>());
                }
                if (query == FlowQueries.getFlowSyncNwGroups)
                {
                    return Task.FromResult((T)(object)new List<FlowNwGroup>());
                }
                if (query == FlowQueries.getFlowSyncSvcObjects)
                {
                    return Task.FromResult((T)(object)new List<FlowSvcObject>());
                }
                if (query == FlowQueries.getFlowSyncSvcGroups)
                {
                    return Task.FromResult((T)(object)new List<FlowSvcGroup>());
                }
                if (query == FlowQueries.getFlowSyncTimeObjects)
                {
                    return Task.FromResult((T)(object)new List<FlowTimeObject>());
                }
                if (query == FlowQueries.getFlowSyncAccesses)
                {
                    return Task.FromResult((T)(object)new List<FlowAccess>());
                }
                return null;
            }

            private static Task<T>? HandleStmQueries<T>(string query)
            {
                if (query == StmQueries.getIpProtocols)
                {
                    return Task.FromResult((T)(object)new List<IpProtocol> { new() { Id = 6, Name = "tcp" }, new() { Id = 17, Name = "udp" } });
                }
                if (query == StmQueries.getRuleActions)
                {
                    return Task.FromResult((T)(object)new List<RuleAction> { new() { Id = 1, Name = "accept", Allowed = true } });
                }
                return null;
            }

            private static TValue GetVariable<TValue>(object? variables, string propertyName)
            {
                PropertyInfo? property = variables?.GetType().GetProperty(propertyName);
                return property != null ? (TValue)property.GetValue(variables)! : default!;
            }
        }

        private sealed class RecordingMiddlewareActionsHandler : HttpMessageHandler
        {
            public int RequestCount { get; private set; }
            public string? LastPath { get; private set; }
            public string? LastBody { get; private set; }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                RequestCount++;
                LastPath = request.RequestUri?.AbsolutePath;
                LastBody = request.Content != null ? await request.Content.ReadAsStringAsync(cancellationToken) : null;

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"success\":true,\"messages\":[],\"errorMessage\":\"\"}", Encoding.UTF8, "application/json")
                };
            }
        }

        private static MethodInfo GetPrivateMethod(string name)
        {
            return typeof(ActionHandler).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(typeof(ActionHandler).FullName, name);
        }

        private static void SetPrivateProperty<TValue>(object instance, string name, TValue value)
        {
            PropertyInfo property = instance.GetType().GetProperty(name, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMemberException(instance.GetType().FullName, name);
            property.SetValue(instance, value);
        }

        private static Task<WorkflowEmailContent?> InvokeCreateWorkflowEmailContent(ActionHandler handler,
            EmailActionParams emailActionParams, WfStatefulObject statefulObject, WfObjectScopes scope)
        {
            object?[] arguments = new object?[3];
            arguments[0] = emailActionParams;
            arguments[1] = statefulObject;
            arguments[2] = scope;

            return (Task<WorkflowEmailContent?>)GetPrivateMethod("CreateWorkflowEmailContent").Invoke(handler, arguments)!;
        }

        private static MethodInfo GetPrivateStaticMethod(string name)
        {
            return typeof(ActionHandler).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new MissingMethodException(typeof(ActionHandler).FullName, name);
        }

        private static string? GetScopedUser(ActionHandler handler, string propertyName)
        {
            PropertyInfo? property = typeof(ActionHandler).GetProperty(propertyName, BindingFlags.NonPublic | BindingFlags.Instance);
            return property != null ? (string?)property.GetValue(handler) : throw new MissingMemberException(typeof(ActionHandler).FullName, propertyName);
        }

        private static void SetMatrix(WfHandler handler, string taskType)
        {
            FieldInfo? field = typeof(WfHandler).GetField("stateMatrixDict", BindingFlags.NonPublic | BindingFlags.Instance);
            StateMatrixDict dict = (StateMatrixDict)(field?.GetValue(handler) ?? new StateMatrixDict());
            dict.Matrices[taskType] = new StateMatrix();
        }

        /// <summary>
        /// Sets a matrix for every task type, like the initialized handler. The request tasks following an auto-promoted
        /// ticket need them.
        /// </summary>
        private static void SetAllMatrices(WfHandler handler)
        {
            foreach (WfTaskType taskType in Enum.GetValues<WfTaskType>())
            {
                SetMatrix(handler, taskType.ToString());
            }
        }

        private static TValue GetVariable<TValue>(object? variables, string propertyName)
        {
            PropertyInfo? property = variables?.GetType().GetProperty(propertyName);
            return property != null ? (TValue)property.GetValue(variables)! : default!;
        }

        private sealed class ActionHandlerTestPolicyChecker : IRequestedRulePolicyChecker
        {
            public bool Result { get; set; }
            public bool ThrowOnCheck { get; set; }
            public List<int>? PolicyIds { get; private set; }
            public List<long>? RequestTaskIds { get; private set; }

            public Task<bool> AreRequestTasksCompliant(IEnumerable<int> policyIds, IEnumerable<WfReqTask> requestTasks)
            {
                if (ThrowOnCheck)
                {
                    throw new InvalidOperationException("policy check failed");
                }
                PolicyIds = policyIds.ToList();
                RequestTaskIds = requestTasks.Select(task => task.Id).ToList();
                return Task.FromResult(Result);
            }

            public Task<IReadOnlyDictionary<long, RequestTaskComplianceResult>> CheckRequestTasks(IEnumerable<int> policyIds, IEnumerable<WfReqTask> requestTasks)
            {
                if (ThrowOnCheck)
                {
                    throw new InvalidOperationException("policy check failed");
                }
                PolicyIds = policyIds.ToList();
                RequestTaskIds = requestTasks.Select(task => task.Id).ToList();
                return Task.FromResult<IReadOnlyDictionary<long, RequestTaskComplianceResult>>(RequestTaskIds
                    .ToDictionary(id => id, id => new RequestTaskComplianceResult(id, Result, Result ? kNoCheckReasons : kCheckReasons)));
            }
        }

        private sealed class ActionHandlerTestPolicyCheckerFactory : IRequestedRulePolicyCheckerFactory
        {
            public ActionHandlerTestPolicyChecker Checker { get; } = new() { Result = true };
            public int CreateCount { get; private set; }

            public IRequestedRulePolicyChecker Create(UserConfig userConfig, ApiConnection apiConnection, MiddlewareClient? middlewareClient = null)
            {
                CreateCount++;
                return Checker;
            }
        }

        private static WfStateActionDataHelper CreateAction(string eventName, string actionType, string scope, string phase = "")
        {
            return new WfStateActionDataHelper
            {
                Action = new WfStateAction
                {
                    Event = eventName,
                    ActionType = actionType,
                    Scope = scope,
                    Phase = phase
                }
            };
        }

        private static WfTicket CreateTicket(params WfReqTask[] tasks)
        {
            return new WfTicket
            {
                Id = 1,
                StateId = 1,
                Tasks = [.. tasks]
            };
        }

        private static WfReqTask CreateEligibleRequestTask(long id, int managementId = 1, string title = "Allow request")
        {
            return new WfReqTask
            {
                Id = id,
                ManagementId = managementId,
                Title = title,
                Elements =
                [
                    new WfReqElement { Field = ElemFieldType.source.ToString(), IpString = "10.0.0.1/32", Name = "src" },
                    new WfReqElement { Field = ElemFieldType.destination.ToString(), IpString = "10.0.1.1/32", Name = "dst" },
                    new WfReqElement { Field = ElemFieldType.service.ToString(), Port = 443, ProtoId = 6, Name = "https" },
                    new WfReqElement { Field = ElemFieldType.rule.ToString(), RuleUid = $"rule-{id}" }
                ]
            };
        }

        private static WfReqTask CreateBundleRequestTask(long id, string sourceIp, string destinationIp, int port = 443)
        {
            return new()
            {
                Id = id,
                TicketId = 7,
                TaskType = WfTaskType.access.ToString(),
                RequestAction = RequestAction.create.ToString(),
                RuleAction = 1,
                ManagementId = 2,
                Owners = [new FwoOwnerDataHelper { Owner = new FwoOwner { Id = 5 } }],
                Elements =
                [
                    CreateBundleNetworkElement(id, ElemFieldType.source, sourceIp),
                    CreateBundleNetworkElement(id, ElemFieldType.destination, destinationIp),
                    new()
                    {
                        TaskId = id,
                        Field = ElemFieldType.service.ToString(),
                        ProtoId = 6,
                        Port = port,
                        PortEnd = port,
                        RequestAction = RequestAction.create.ToString()
                    }
                ]
            };
        }

        private static WfReqElement CreateBundleNetworkElement(long taskId, ElemFieldType field, string ip)
        {
            return new()
            {
                TaskId = taskId,
                Field = field.ToString(),
                Cidr = new(ip),
                CidrEnd = new(ip),
                IpString = ip,
                IpEnd = ip,
                RequestAction = RequestAction.create.ToString()
            };
        }

        private static List<NetworkZone> CreateBundleNetworkZones()
        {
            return
            [
                new()
                {
                    Id = 1,
                    Name = "Source Zone",
                    IPRanges = [IPAddressRange.Parse("10.0.0.0/24")]
                },
                new()
                {
                    Id = 2,
                    Name = "Destination Zone",
                    IPRanges = [IPAddressRange.Parse("10.0.1.0/24")]
                },
                new()
                {
                    Id = 3,
                    Name = "Other Destination Zone",
                    IPRanges = [IPAddressRange.Parse("10.0.2.0/24")]
                }
            ];
        }

        private static WfImplTask CreateEligibleImplementationTask(long id, string title = "Implement request")
        {
            return new WfImplTask
            {
                Id = id,
                TaskNumber = 4,
                Title = title,
                ImplAction = RequestAction.create.ToString(),
                ImplElements =
                [
                    new WfImplElement { Field = ElemFieldType.source.ToString(), IpString = "10.0.0.1/32", Name = "impl-src" },
                    new WfImplElement { Field = ElemFieldType.destination.ToString(), IpString = "10.0.1.1/32", Name = "impl-dst" },
                    new WfImplElement { Field = ElemFieldType.service.ToString(), Port = 8443, ProtoId = 6, Name = "impl-https" }
                ]
            };
        }

        [Test]
        public async Task CreateWorkflowEmailContent_ReloadsFullTicketForTicketScope()
        {
            WfReqTask overviewTask = new()
            {
                Id = 12,
                TaskNumber = 2,
                Title = "Open web",
                RequestAction = RequestAction.create.ToString()
            };
            WfReqTask fullTask = CreateEligibleRequestTask(12, title: "Open web");
            fullTask.TaskNumber = overviewTask.TaskNumber;
            WfTicket overviewTicket = CreateTicket(overviewTask);
            overviewTicket.Id = 42;
            WfTicket fullTicket = CreateTicket(fullTask);
            fullTicket.Id = overviewTicket.Id;
            ActionHandlerTestApiConn apiConn = new()
            {
                FullTicket = fullTicket
            };
            WfHandler wfHandler = new()
            {
                userConfig = new SimulatedUserConfig()
            };
            ActionHandler handler = new(apiConn, wfHandler);

            Task<WorkflowEmailContent?> task = InvokeCreateWorkflowEmailContent(handler,
                new EmailActionParams { AttachedContent = EmailAttachedContent.RequestedConnections }, overviewTicket, WfObjectScopes.Ticket);
            WorkflowEmailContent? content = await task;

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.Queries, Has.Member(RequestQueries.getTicketById));
                Assert.That(content?.PlainText, Does.Contain("Requested Connections"));
                Assert.That(content?.PlainText, Does.Contain("2 | Open web | create | src | dst | https"));
            });
        }

        [Test]
        public async Task CreateWorkflowEmailContent_ReturnsNull_WhenNoAttachedContentIsConfigured()
        {
            ActionHandler handler = new(new ActionHandlerTestApiConn(), new WfHandler { userConfig = new SimulatedUserConfig() });

            Task<WorkflowEmailContent?> task = InvokeCreateWorkflowEmailContent(handler,
                new EmailActionParams { AttachedContent = EmailAttachedContent.None }, CreateTicket(CreateEligibleRequestTask(12)), WfObjectScopes.Ticket);
            WorkflowEmailContent? content = await task;

            Assert.That(content, Is.Null);
        }

        [Test]
        public async Task CreateWorkflowEmailContent_FallsBackToCurrentTicket_WhenFullTicketReloadFails()
        {
            WfReqTask overviewTask = CreateEligibleRequestTask(12, title: "Fallback task");
            overviewTask.TaskNumber = 3;
            WfTicket overviewTicket = CreateTicket(overviewTask);
            overviewTicket.Id = 42;
            ActionHandlerTestApiConn apiConn = new()
            {
                ThrowOnGetTicketById = true
            };
            ActionHandler handler = new(apiConn, new WfHandler { userConfig = new SimulatedUserConfig() });

            Task<WorkflowEmailContent?> task = InvokeCreateWorkflowEmailContent(handler,
                new EmailActionParams { AttachedContent = EmailAttachedContent.RequestedConnections }, overviewTicket, WfObjectScopes.Ticket);
            WorkflowEmailContent? content = await task;

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.Queries, Has.Member(RequestQueries.getTicketById));
                Assert.That(content?.PlainText, Does.Contain("3 | Fallback task |"));
            });
        }

        [Test]
        public async Task CreateWorkflowEmailContent_UsesRequestTaskForRequestTaskScope()
        {
            WfReqTask reqTask = CreateEligibleRequestTask(12, title: "Request scope task");
            reqTask.TaskNumber = 5;
            ActionHandler handler = new(new ActionHandlerTestApiConn(), new WfHandler { userConfig = new SimulatedUserConfig() });

            Task<WorkflowEmailContent?> task = InvokeCreateWorkflowEmailContent(handler,
                new EmailActionParams { AttachedContent = EmailAttachedContent.RequestedConnections }, reqTask, WfObjectScopes.RequestTask);
            WorkflowEmailContent? content = await task;

            Assert.That(content?.PlainText, Does.Contain("5 | Request scope task |"));
        }

        [Test]
        public async Task CreateWorkflowEmailContent_UsesCollectedRequestTaskBundle()
        {
            WfReqTask firstTask = CreateEligibleRequestTask(12, title: "First bundled task");
            firstTask.Id = 11;
            firstTask.TicketId = 7;
            firstTask.TaskNumber = 1;
            firstTask.StateId = 60;
            WfReqTask secondTask = CreateEligibleRequestTask(13, title: "Second bundled task");
            secondTask.Id = 12;
            secondTask.TicketId = 7;
            secondTask.TaskNumber = 2;
            secondTask.StateId = 60;
            ActionHandlerTestApiConn apiConn = new()
            {
                FullTicket = CreateTicket(firstTask)
            };
            apiConn.FullTicket.Id = 7;
            ActionHandler handler = new(apiConn, new WfHandler { userConfig = new SimulatedUserConfig() });
            List<WfReqTask> bundledTasks = [firstTask, secondTask];
            SetPrivateProperty(handler, "RequestTaskEmailBundle", bundledTasks);
            EmailActionParams actionParams = new()
            {
                AttachedContent = EmailAttachedContent.RequestedConnections,
                RequestTaskBundleMode = EmailRequestTaskBundleMode.SameTaskType
            };
            Task<WorkflowEmailContent?> task = InvokeCreateWorkflowEmailContent(handler, actionParams, firstTask, WfObjectScopes.RequestTask);
            WorkflowEmailContent? content = await task;

            Assert.Multiple(() =>
            {
                Assert.That(content?.PlainText, Does.Contain("1 | First bundled task |"));
                Assert.That(content?.PlainText, Does.Contain("2 | Second bundled task |"));
                Assert.That(apiConn.Queries, Has.No.Member(RequestQueries.getTicketById));
            });
        }

        [Test]
        public async Task CreateWorkflowEmailContent_BundlesMatchingRequestTasksFromFullTicket()
        {
            WfReqTask firstTask = CreateEligibleRequestTask(12, title: "First matching task");
            firstTask.Id = 11;
            firstTask.TicketId = 7;
            firstTask.TaskNumber = 1;
            firstTask.StateId = 60;
            firstTask.TaskType = WfTaskType.access.ToString();
            WfReqTask secondTask = CreateEligibleRequestTask(13, title: "Second matching task");
            secondTask.Id = 12;
            secondTask.TicketId = 7;
            secondTask.TaskNumber = 2;
            secondTask.StateId = 60;
            secondTask.TaskType = WfTaskType.access.ToString();
            WfReqTask wrongTypeTask = CreateEligibleRequestTask(14, title: "Wrong type task");
            wrongTypeTask.Id = 13;
            wrongTypeTask.TicketId = 7;
            wrongTypeTask.TaskNumber = 3;
            wrongTypeTask.StateId = 60;
            wrongTypeTask.TaskType = WfTaskType.rule_delete.ToString();
            WfReqTask wrongStateTask = CreateEligibleRequestTask(15, title: "Wrong state task");
            wrongStateTask.Id = 14;
            wrongStateTask.TicketId = 7;
            wrongStateTask.TaskNumber = 4;
            wrongStateTask.StateId = 61;
            wrongStateTask.TaskType = WfTaskType.access.ToString();
            ActionHandlerTestApiConn apiConn = new()
            {
                FullTicket = CreateTicket(firstTask, secondTask, wrongTypeTask, wrongStateTask)
            };
            apiConn.FullTicket.Id = 7;
            ActionHandler handler = new(apiConn, new WfHandler { userConfig = new SimulatedUserConfig() });
            EmailActionParams actionParams = new()
            {
                AttachedContent = EmailAttachedContent.RequestedConnections,
                RequestTaskBundleMode = EmailRequestTaskBundleMode.SameTaskType
            };

            Task<WorkflowEmailContent?> task = InvokeCreateWorkflowEmailContent(handler, actionParams, firstTask, WfObjectScopes.RequestTask);
            WorkflowEmailContent? content = await task;

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.Queries, Has.Member(RequestQueries.getTicketById));
                Assert.That(content?.PlainText, Does.Contain("1 | First matching task |"));
                Assert.That(content?.PlainText, Does.Contain("2 | Second matching task |"));
                Assert.That(content?.PlainText, Does.Not.Contain("Wrong type task"));
                Assert.That(content?.PlainText, Does.Not.Contain("Wrong state task"));
            });
        }

        [Test]
        public async Task CreateWorkflowEmailContent_DoesNotBundleRequestTasksForDifferentAssignedGroups()
        {
            WfReqTask firstTask = CreateEligibleRequestTask(12, title: "First group task");
            firstTask.Id = 11;
            firstTask.TicketId = 7;
            firstTask.TaskNumber = 1;
            firstTask.StateId = 60;
            firstTask.TaskType = WfTaskType.access.ToString();
            firstTask.AssignedGroup = "cn=group-a";
            WfReqTask secondTask = CreateEligibleRequestTask(13, title: "Second group task");
            secondTask.Id = 12;
            secondTask.TicketId = 7;
            secondTask.TaskNumber = 2;
            secondTask.StateId = 60;
            secondTask.TaskType = WfTaskType.access.ToString();
            secondTask.AssignedGroup = "cn=group-b";
            ActionHandlerTestApiConn apiConn = new()
            {
                FullTicket = CreateTicket(firstTask, secondTask)
            };
            apiConn.FullTicket.Id = 7;
            ActionHandler handler = new(apiConn, new WfHandler { userConfig = new SimulatedUserConfig() });
            EmailActionParams actionParams = new()
            {
                AttachedContent = EmailAttachedContent.RequestedConnections,
                RequestTaskBundleMode = EmailRequestTaskBundleMode.SameTaskType
            };

            WorkflowEmailContent? content = await InvokeCreateWorkflowEmailContent(handler, actionParams, firstTask, WfObjectScopes.RequestTask);

            Assert.Multiple(() =>
            {
                Assert.That(content?.PlainText, Does.Contain("1 | First group task |"));
                Assert.That(content?.PlainText, Does.Not.Contain("Second group task"));
            });
        }

        [Test]
        public async Task CreateWorkflowEmailContent_DoesNotBundleRequestTasksOfDifferentOwners()
        {
            WfReqTask firstTask = CreateEligibleRequestTask(12, title: "Owner A task");
            firstTask.Id = 11;
            firstTask.TicketId = 7;
            firstTask.TaskNumber = 1;
            firstTask.StateId = 60;
            firstTask.TaskType = WfTaskType.access.ToString();
            firstTask.Owners = [new FwoOwnerDataHelper { Owner = new FwoOwner { Id = 101 } }];
            WfReqTask secondTask = CreateEligibleRequestTask(13, title: "Owner B task");
            secondTask.Id = 12;
            secondTask.TicketId = 7;
            secondTask.TaskNumber = 2;
            secondTask.StateId = 60;
            secondTask.TaskType = WfTaskType.access.ToString();
            secondTask.Owners = [new FwoOwnerDataHelper { Owner = new FwoOwner { Id = 202 } }];
            ActionHandlerTestApiConn apiConn = new()
            {
                FullTicket = CreateTicket(firstTask, secondTask)
            };
            apiConn.FullTicket.Id = 7;
            ActionHandler handler = new(apiConn, new WfHandler { userConfig = new SimulatedUserConfig() });
            EmailActionParams actionParams = new()
            {
                AttachedContent = EmailAttachedContent.RequestedConnections,
                RequestTaskBundleMode = EmailRequestTaskBundleMode.SameTaskType
            };

            WorkflowEmailContent? content = await InvokeCreateWorkflowEmailContent(handler, actionParams, firstTask, WfObjectScopes.RequestTask);

            Assert.Multiple(() =>
            {
                Assert.That(content?.PlainText, Does.Contain("1 | Owner A task |"));
                Assert.That(content?.PlainText, Does.Not.Contain("Owner B task"));
            });
        }

        [Test]
        public void BuildTaskBundleKey_DiffersForDifferentOwners()
        {
            WfReqTask ownerATask = CreateEligibleRequestTask(12, title: "Owner A task");
            ownerATask.TicketId = 7;
            ownerATask.StateId = 60;
            ownerATask.TaskType = WfTaskType.access.ToString();
            ownerATask.Owners = [new FwoOwnerDataHelper { Owner = new FwoOwner { Id = 101 } }];
            WfReqTask ownerBTask = new(ownerATask)
            {
                Owners = [new FwoOwnerDataHelper { Owner = new FwoOwner { Id = 202 } }]
            };
            WfReqTask sameOwnerReorderedTask = new(ownerATask)
            {
                Owners =
                [
                    new FwoOwnerDataHelper { Owner = new FwoOwner { Id = 101 } },
                    new FwoOwnerDataHelper { Owner = new FwoOwner { Id = 101 } }
                ]
            };

            Assert.Multiple(() =>
            {
                Assert.That(WorkflowEmailBundleItem.BuildTaskBundleKey(ownerATask),
                    Is.Not.EqualTo(WorkflowEmailBundleItem.BuildTaskBundleKey(ownerBTask)));
                Assert.That(WorkflowEmailBundleItem.BuildTaskBundleKey(sameOwnerReorderedTask),
                    Is.EqualTo(WorkflowEmailBundleItem.BuildTaskBundleKey(ownerATask)));
            });
        }

        [Test]
        public async Task CreateWorkflowEmailContent_FallsBackToRequestTaskWhenBundleHasNoMatches()
        {
            WfReqTask selectedTask = CreateEligibleRequestTask(12, title: "Selected task");
            selectedTask.Id = 11;
            selectedTask.TicketId = 7;
            selectedTask.TaskNumber = 1;
            selectedTask.StateId = 60;
            selectedTask.TaskType = WfTaskType.access.ToString();
            WfReqTask nonMatchingTask = CreateEligibleRequestTask(13, title: "Non matching task");
            nonMatchingTask.Id = 12;
            nonMatchingTask.TicketId = 7;
            nonMatchingTask.TaskNumber = 2;
            nonMatchingTask.StateId = 80;
            nonMatchingTask.TaskType = WfTaskType.rule_delete.ToString();
            ActionHandlerTestApiConn apiConn = new()
            {
                FullTicket = CreateTicket(nonMatchingTask)
            };
            apiConn.FullTicket.Id = 7;
            ActionHandler handler = new(apiConn, new WfHandler { userConfig = new SimulatedUserConfig() });
            EmailActionParams actionParams = new()
            {
                AttachedContent = EmailAttachedContent.RequestedConnections,
                RequestTaskBundleMode = EmailRequestTaskBundleMode.SameTaskType
            };

            Task<WorkflowEmailContent?> task = InvokeCreateWorkflowEmailContent(handler, actionParams, selectedTask, WfObjectScopes.RequestTask);
            WorkflowEmailContent? content = await task;

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.Queries, Has.Member(RequestQueries.getTicketById));
                Assert.That(content?.PlainText, Does.Contain("1 | Selected task |"));
                Assert.That(content?.PlainText, Does.Not.Contain("Non matching task"));
            });
        }

        [Test]
        public async Task CreateWorkflowEmailContent_UsesProtocolNameForUnnamedRequestService()
        {
            WfReqTask reqTask = CreateEligibleRequestTask(12, title: "Request scope task");
            reqTask.TaskNumber = 5;
            WfReqElement serviceElement = reqTask.Elements.First(element => element.Field == ElemFieldType.service.ToString());
            serviceElement.Name = null;
            serviceElement.Port = 443;
            serviceElement.ProtoId = 6;
            ActionHandler handler = new(new ActionHandlerTestApiConn(), new WfHandler { userConfig = new SimulatedUserConfig() });

            Task<WorkflowEmailContent?> task = InvokeCreateWorkflowEmailContent(handler,
                new EmailActionParams { AttachedContent = EmailAttachedContent.RequestedConnections }, reqTask, WfObjectScopes.RequestTask);
            WorkflowEmailContent? content = await task;

            Assert.That(content?.PlainText, Does.Contain("443/tcp"));
        }

        [Test]
        public async Task CreateWorkflowEmailContent_UsesImplementationTaskForImplementationTaskScope()
        {
            WfImplTask implTask = CreateEligibleImplementationTask(22, "Implementation scope task");
            ActionHandler handler = new(new ActionHandlerTestApiConn(), new WfHandler { userConfig = new SimulatedUserConfig() });

            Task<WorkflowEmailContent?> task = InvokeCreateWorkflowEmailContent(handler,
                new EmailActionParams { AttachedContent = EmailAttachedContent.RequestedConnections }, implTask, WfObjectScopes.ImplementationTask);
            WorkflowEmailContent? content = await task;

            Assert.That(content?.PlainText, Does.Contain("4 | Implementation scope task | create | impl-src | impl-dst | impl-https"));
        }

        [Test]
        public async Task CreateWorkflowEmailContent_UsesProtocolNameForUnnamedImplementationService()
        {
            WfImplTask implTask = CreateEligibleImplementationTask(22, "Implementation scope task");
            WfImplElement serviceElement = implTask.ImplElements.First(element => element.Field == ElemFieldType.service.ToString());
            serviceElement.Name = null;
            serviceElement.Port = 8443;
            serviceElement.ProtoId = 6;
            ActionHandler handler = new(new ActionHandlerTestApiConn(), new WfHandler { userConfig = new SimulatedUserConfig() });

            Task<WorkflowEmailContent?> task = InvokeCreateWorkflowEmailContent(handler,
                new EmailActionParams { AttachedContent = EmailAttachedContent.RequestedConnections }, implTask, WfObjectScopes.ImplementationTask);
            WorkflowEmailContent? content = await task;

            Assert.That(content?.PlainText, Does.Contain("8443/tcp"));
        }

        [Test]
        public async Task CreateWorkflowEmailContent_UsesActiveRequestTaskForApprovalScope()
        {
            WfReqTask reqTask = CreateEligibleRequestTask(12, title: "Approval scope task");
            reqTask.TaskNumber = 6;
            ActionHandler handler = new(new ActionHandlerTestApiConn(), new WfHandler
            {
                userConfig = new SimulatedUserConfig(),
                ActReqTask = reqTask
            });

            Task<WorkflowEmailContent?> task = InvokeCreateWorkflowEmailContent(handler,
                new EmailActionParams { AttachedContent = EmailAttachedContent.RequestedConnections }, new WfApproval { Id = 3 }, WfObjectScopes.Approval);
            WorkflowEmailContent? content = await task;

            Assert.That(content?.PlainText, Does.Contain("6 | Approval scope task |"));
        }

        [Test]
        public async Task CreateWorkflowEmailContent_ReturnsNull_ForUnsupportedScope()
        {
            ActionHandler handler = new(new ActionHandlerTestApiConn(), new WfHandler { userConfig = new SimulatedUserConfig() });

            Task<WorkflowEmailContent?> task = InvokeCreateWorkflowEmailContent(handler,
                new EmailActionParams { AttachedContent = EmailAttachedContent.RequestedConnections }, new WfTicket(), WfObjectScopes.None);
            WorkflowEmailContent? content = await task;

            Assert.That(content, Is.Null);
        }

        [Test]
        public void WorkflowPlaceholderObject_UsesActiveTicket_WhenAvailable()
        {
            WfTicket activeTicket = new() { Id = 77 };
            WfReqTask requestTask = new() { Id = 12 };
            ActionHandler handler = new(new ActionHandlerTestApiConn(), new WfHandler { ActTicket = activeTicket });

            WfStatefulObject placeholder = (WfStatefulObject)GetPrivateMethod("WorkflowPlaceholderObject").Invoke(handler, [requestTask])!;

            Assert.That(placeholder, Is.SameAs(activeTicket));
        }

        [Test]
        public void WorkflowPlaceholderObject_UsesStatefulObject_WhenNoActiveTicketExists()
        {
            WfReqTask requestTask = new() { Id = 12 };
            ActionHandler handler = new(new ActionHandlerTestApiConn(), new WfHandler());

            WfStatefulObject placeholder = (WfStatefulObject)GetPrivateMethod("WorkflowPlaceholderObject").Invoke(handler, [requestTask])!;

            Assert.That(placeholder, Is.SameAs(requestTask));
        }

        [Test]
        public async Task ResolveActionNotifications_ReturnsInlineNotification_WhenNoNotificationIdsAreConfigured()
        {
            ActionHandlerTestApiConn apiConn = new();
            ActionHandler handler = new(apiConn, new WfHandler());
            EmailActionParams actionParams = new()
            {
                RecipientTo = EmailRecipientOption.Requester,
                RecipientCC = EmailRecipientOption.CurrentHandler,
                Subject = "subject",
                Body = "body"
            };

            Task<List<FwoNotification>> task = (Task<List<FwoNotification>>)GetPrivateMethod("ResolveActionNotifications").Invoke(handler, [actionParams])!;
            List<FwoNotification> notifications = await task;

            Assert.Multiple(() =>
            {
                Assert.That(notifications, Has.Count.EqualTo(1));
                Assert.That(notifications[0].NotificationClient, Is.EqualTo(NotificationClient.WfAction));
                Assert.That(notifications[0].RecipientTo, Is.EqualTo(EmailRecipientOption.Requester));
                Assert.That(apiConn.Queries, Has.No.Member(NotificationQueries.getNotifications));
            });
        }

        [Test]
        public async Task ResolveActionNotifications_LoadsDistinctReferencedWorkflowNotifications()
        {
            ActionHandlerTestApiConn apiConn = new()
            {
                Notifications =
                [
                    new() { Id = 3, NotificationClient = NotificationClient.WfAction, EmailSubject = "third" },
                    new() { Id = 5, NotificationClient = NotificationClient.WfAction, EmailSubject = "fifth" },
                    new() { Id = 8, NotificationClient = NotificationClient.WfAction, EmailSubject = "ignored" }
                ]
            };
            ActionHandler handler = new(apiConn, new WfHandler());
            EmailActionParams actionParams = new()
            {
                NotificationIds = [5, 3, 5, 0, -1]
            };

            Task<List<FwoNotification>> task = (Task<List<FwoNotification>>)GetPrivateMethod("ResolveActionNotifications").Invoke(handler, [actionParams])!;
            List<FwoNotification> notifications = await task;

            Assert.Multiple(() =>
            {
                Assert.That(notifications.Select(notification => notification.Id), Is.EqualTo(kExpectedNotificationIds));
                Assert.That(apiConn.Queries, Has.Member(NotificationQueries.getNotifications));
            });
        }

        [Test]
        public async Task ResolveActionNotifications_Throws_WhenReferencedNotificationIsMissing()
        {
            ActionHandlerTestApiConn apiConn = new()
            {
                Notifications = [new() { Id = 3, NotificationClient = NotificationClient.WfAction }]
            };
            ActionHandler handler = new(apiConn, new WfHandler());
            EmailActionParams actionParams = new()
            {
                NotificationIds = [3, 7]
            };

            Task<List<FwoNotification>> task = (Task<List<FwoNotification>>)GetPrivateMethod("ResolveActionNotifications").Invoke(handler, [actionParams])!;

            JsonException? exception = await Assert.ThrowsAsync<JsonException>(async () => await task);
            Assert.That(exception?.Message, Does.Contain("7"));
        }

        [Test]
        public async Task SendEmail_DisplaysError_WhenReferencedNotificationIsMissingAndConfirmationIsEnabled()
        {
            List<(Exception? Exception, string Title, bool ErrorFlag)> messages = [];
            WfHandler wfHandler = new(new SimulatedUserConfig(), new ActionHandlerTestApiConn(), WorkflowPhases.request, null,
                displayMessage: (exception, title, _, errorFlag) => messages.Add((exception, title, errorFlag)));
            ActionHandler handler = new(new ActionHandlerTestApiConn(), wfHandler);
            WfStateAction action = new()
            {
                ExternalParams = JsonSerializer.Serialize(new EmailActionParams
                {
                    NotificationIds = [7],
                    ConfirmSentMail = true
                })
            };

            await handler.SendEmail(action, new WfTicket(), WfObjectScopes.Ticket, null);
            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Exception, Is.TypeOf<JsonException>());
                Assert.That(messages[0].Title, Is.EqualTo("Send Email"));
                Assert.That(messages[0].ErrorFlag, Is.True);
            });
        }

        [Test]
        public async Task SendEmail_LogOnlyWritesLogAndUpdatesTimestampWithoutConfirmingSend()
        {
            ActionHandlerTestApiConn apiConn = new()
            {
                Notifications =
                [
                    new FwoNotification
                    {
                        Id = 42,
                        NotificationClient = NotificationClient.WfAction,
                        RecipientTo = EmailRecipientOption.OtherAddresses,
                        EmailAddressTo = "recipient@example.test",
                        EmailSubject = "Interface requested",
                        EmailBody = "The interface was requested.",
                        Logging = NotificationLoggingMode.LogOnly
                    }
                ],
                UpdateNotificationsLastSentAffectedRows = 1
            };
            List<(Exception? Exception, string Title, string Message, bool ErrorFlag)> messages = [];
            WfHandler wfHandler = new(new SimulatedUserConfig(), apiConn, WorkflowPhases.request, null,
                displayMessage: (exception, title, message, errorFlag) => messages.Add((exception, title, message, errorFlag)));
            ActionHandler handler = new(apiConn, wfHandler, useInMwServer: true);
            WfStateAction action = new()
            {
                ExternalParams = JsonSerializer.Serialize(new EmailActionParams
                {
                    NotificationIds = [42],
                    ConfirmSentMail = true,
                    AttachedContent = EmailAttachedContent.RequestedConnections
                })
            };

            await handler.SendEmail(action, new WfTicket(), WfObjectScopes.Ticket, null);
            List<int> expectedUpdatedNotificationIds = [42];

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.Queries.Count(query => query == NotificationQueries.getNotifications), Is.EqualTo(1));
                Assert.That(apiConn.Queries.Count(query => query == NotificationQueries.insertNotificationLog), Is.EqualTo(1));
                Assert.That(apiConn.Queries.Count(query => query == StmQueries.getIpProtocols), Is.EqualTo(1));
                Assert.That(apiConn.UpdatedNotificationLastSentIds, Is.EqualTo(expectedUpdatedNotificationIds));
                Assert.That(apiConn.Queries.Count(query => query == NotificationQueries.updateNotificationLog), Is.EqualTo(1));
                Assert.That(messages, Is.Empty);
            });
        }

        [Test]
        public void DisplaySentEmailConfirmation_SuppressesZeroSentEmails()
        {
            List<(string Title, string Message, bool ErrorFlag)> messages = [];
            WfHandler wfHandler = new(new SimulatedUserConfig(), new ActionHandlerTestApiConn(), WorkflowPhases.request, null,
                displayMessage: (_, title, message, errorFlag) => messages.Add((title, message, errorFlag)));
            ActionHandler handler = new(new ActionHandlerTestApiConn(), wfHandler);
            EmailActionParams actionParams = new()
            {
                ConfirmSentMail = true
            };

            GetPrivateMethod("DisplaySentEmailConfirmation").Invoke(handler, [actionParams, 0]);

            Assert.That(messages, Is.Empty);
        }

        [Test]
        public void DisplaySentEmailConfirmation_ShowsPositiveSentEmails()
        {
            List<(string Title, string Message, bool ErrorFlag)> messages = [];
            WfHandler wfHandler = new(new SimulatedUserConfig(), new ActionHandlerTestApiConn(), WorkflowPhases.request, null,
                displayMessage: (_, title, message, errorFlag) => messages.Add((title, message, errorFlag)));
            ActionHandler handler = new(new ActionHandlerTestApiConn(), wfHandler);
            EmailActionParams actionParams = new()
            {
                ConfirmSentMail = true
            };

            GetPrivateMethod("DisplaySentEmailConfirmation").Invoke(handler, [actionParams, 2]);

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Title, Is.EqualTo("Send Email"));
                Assert.That(messages[0].Message, Is.EqualTo("2 emails sent"));
                Assert.That(messages[0].ErrorFlag, Is.False);
            });
        }

        [Test]
        public void DisplaySentEmailConfirmation_SuppressesConfirmationWhenDisabled()
        {
            List<(string Title, string Message, bool ErrorFlag)> messages = [];
            WfHandler wfHandler = new(new SimulatedUserConfig(), new ActionHandlerTestApiConn(), WorkflowPhases.request, null,
                displayMessage: (_, title, message, errorFlag) => messages.Add((title, message, errorFlag)));
            ActionHandler handler = new(new ActionHandlerTestApiConn(), wfHandler);
            EmailActionParams actionParams = new()
            {
                ConfirmSentMail = false
            };

            GetPrivateMethod("DisplaySentEmailConfirmation").Invoke(handler, [actionParams, 2]);

            Assert.That(messages, Is.Empty);
        }

        [Test]
        public async Task UpdateSentNotificationTimestamps_DeduplicatesPositiveNotificationIds()
        {
            ActionHandlerTestApiConn apiConn = new()
            {
                UpdateNotificationsLastSentAffectedRows = 2
            };
            ActionHandler handler = new(apiConn, new WfHandler());

            Task task = (Task)GetPrivateMethod("UpdateSentNotificationTimestamps").Invoke(handler, [new List<int> { 7, 0, 7, -1, 9 }])!;
            await task;

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.Queries.Count(query => query == NotificationQueries.updateNotificationsLastSent), Is.EqualTo(1));
                Assert.That(apiConn.UpdatedNotificationLastSentIds, Is.EqualTo(new List<int> { 7, 9 }));
            });
        }

        [Test]
        public async Task UpdateSentNotificationTimestamps_SkipsWhenNoPositiveNotificationIds()
        {
            ActionHandlerTestApiConn apiConn = new();
            ActionHandler handler = new(apiConn, new WfHandler());

            Task task = (Task)GetPrivateMethod("UpdateSentNotificationTimestamps").Invoke(handler, [new List<int> { 0, -1, 0 }])!;
            await task;

            Assert.That(apiConn.Queries, Has.No.Member(NotificationQueries.updateNotificationsLastSent));
        }

        [Test]
        public async Task UpdateSentNotificationTimestamps_SwallowsUpdateFailure()
        {
            ActionHandlerTestApiConn apiConn = new()
            {
                ThrowOnUpdateNotificationsLastSent = true
            };
            ActionHandler handler = new(apiConn, new WfHandler());

            await Assert.DoesNotThrowAsync(async () =>
            {
                Task task = (Task)GetPrivateMethod("UpdateSentNotificationTimestamps").Invoke(handler, [new List<int> { 7 }])!;
                await task;
            });
            Assert.That(apiConn.Queries.Count(query => query == NotificationQueries.updateNotificationsLastSent), Is.EqualTo(1));
        }

        [Test]
        public async Task SetScope_SetsRequesterForToCcAndBcc()
        {
            ActionHandler handler = new(new ActionHandlerTestApiConn(), new WfHandler());
            WfTicket ticket = new()
            {
                Requester = new UiUser { Dn = "uid=requester,ou=users,dc=example,dc=com" }
            };
            FwoNotification notification = new()
            {
                RecipientTo = EmailRecipientOption.Requester,
                RecipientCc = EmailRecipientOption.Requester,
                RecipientBcc = EmailRecipientOption.Requester
            };

            Task task = (Task)GetPrivateMethod("SetScope").Invoke(handler, [ticket, WfObjectScopes.Ticket, notification])!;
            await task;

            Assert.Multiple(() =>
            {
                Assert.That(GetScopedUser(handler, "ScopedUserTo"), Is.EqualTo("uid=requester,ou=users,dc=example,dc=com"));
                Assert.That(GetScopedUser(handler, "ScopedUserCc"), Is.EqualTo("uid=requester,ou=users,dc=example,dc=com"));
                Assert.That(GetScopedUser(handler, "ScopedUserBcc"), Is.EqualTo("uid=requester,ou=users,dc=example,dc=com"));
            });
        }

        [Test]
        public async Task GetOfferedActions_FiltersByEventAndPhase()
        {
            ActionHandlerTestApiConn apiConn = new();
            apiConn.States =
            [
                new WfState
                {
                    Id = 1,
                    Actions =
                    [
                        CreateAction(StateActionEvents.OfferButton.ToString(), StateActionTypes.DoNothing.ToString(), WfObjectScopes.Ticket.ToString()),
                        CreateAction(StateActionEvents.OfferButton.ToString(), StateActionTypes.DoNothing.ToString(), WfObjectScopes.Ticket.ToString(), WorkflowPhases.planning.ToString()),
                        CreateAction(StateActionEvents.OnSet.ToString(), StateActionTypes.DoNothing.ToString(), WfObjectScopes.Ticket.ToString())
                    ]
                }
            ];
            WfHandler wfHandler = new();
            ActionHandler handler = new(apiConn, wfHandler);
            await handler.Init();
            WfTicket ticket = new() { StateId = 1 };

            List<WfStateAction> actions = handler.GetOfferedActions(ticket, WfObjectScopes.Ticket, WorkflowPhases.request);

            Assert.That(actions, Has.Count.EqualTo(1));
            Assert.That(actions[0].Event, Is.EqualTo(StateActionEvents.OfferButton.ToString()));
        }

        [Test]
        public async Task GetOfferedActions_OffersBundleTasksOnlyOnTicketLevel()
        {
            ActionHandlerTestApiConn apiConn = new();
            apiConn.States =
            [
                new WfState
                {
                    Id = 1,
                    Actions =
                    [
                        CreateAction(StateActionEvents.OfferButton.ToString(), StateActionTypes.BundleTasks.ToString(), WfObjectScopes.Ticket.ToString()),
                        CreateAction(StateActionEvents.OfferButton.ToString(), StateActionTypes.BundleTasks.ToString(), WfObjectScopes.RequestTask.ToString()),
                        CreateAction(StateActionEvents.OfferButton.ToString(), StateActionTypes.DoNothing.ToString(), WfObjectScopes.RequestTask.ToString())
                    ]
                }
            ];
            ActionHandler handler = new(apiConn, new WfHandler());
            await handler.Init();

            List<WfStateAction> ticketActions = handler.GetOfferedActions(new WfTicket { StateId = 1 }, WfObjectScopes.Ticket, WorkflowPhases.approval);
            List<WfStateAction> taskActions = handler.GetOfferedActions(new WfReqTask { StateId = 1 }, WfObjectScopes.RequestTask, WorkflowPhases.approval);

            Assert.Multiple(() =>
            {
                Assert.That(ticketActions.Select(action => action.ActionType), Is.EqualTo(new[] { StateActionTypes.BundleTasks.ToString() }));
                Assert.That(taskActions.Select(action => action.ActionType), Is.EqualTo(new[] { StateActionTypes.DoNothing.ToString() }));
            });
        }

        [Test]
        public async Task InitWithPreloadedStates_DoesNotFetchStates()
        {
            ActionHandlerTestApiConn apiConn = new();
            ActionHandler handler = new(apiConn, new WfHandler());

            await handler.Init([new WfState { Id = 1 }]);

            Assert.That(apiConn.Queries, Does.Not.Contain(RequestQueries.getStates));
        }

        [Test]
        public async Task GetRelevantActions_FiltersRequestTaskTypeAndHandlesUnknownState()
        {
            ActionHandlerTestApiConn apiConn = new()
            {
                States =
                [
                    new WfState
                    {
                        Id = 1,
                        Actions =
                        [
                            new WfStateActionDataHelper
                            {
                                Action = new WfStateAction
                                {
                                    Scope = WfObjectScopes.RequestTask.ToString(),
                                    TaskType = WfTaskType.access.ToString()
                                }
                            },
                            new WfStateActionDataHelper
                            {
                                Action = new WfStateAction
                                {
                                    Scope = WfObjectScopes.RequestTask.ToString(),
                                    TaskType = WfTaskType.group_create.ToString()
                                }
                            }
                        ]
                    }
                ]
            };
            ActionHandler handler = new(apiConn, new WfHandler());
            await handler.Init();

            List<WfStateAction> matchingActions = (List<WfStateAction>)GetPrivateMethod("GetRelevantActions")
                .Invoke(handler, [new WfReqTask { StateId = 1, TaskType = WfTaskType.access.ToString() }, WfObjectScopes.RequestTask, true])!;
            List<WfStateAction> missingStateActions = (List<WfStateAction>)GetPrivateMethod("GetRelevantActions")
                .Invoke(handler, [new WfTicket { StateId = 99 }, WfObjectScopes.Ticket, true])!;

            Assert.Multiple(() =>
            {
                Assert.That(matchingActions, Has.Count.EqualTo(1));
                Assert.That(matchingActions[0].TaskType, Is.EqualTo(WfTaskType.access.ToString()));
                Assert.That(missingStateActions, Is.Empty);
            });
        }

        [Test]
        public async Task DoStateChangeActions_RunsOnSetAndOnLeave_AndResetsStateChanged()
        {
            ActionHandlerTestApiConn apiConn = new();
            apiConn.States =
            [
                new WfState
                {
                    Id = 1,
                    Actions =
                    [
                        CreateAction(StateActionEvents.OnSet.ToString(), StateActionTypes.SetAlert.ToString(), WfObjectScopes.Ticket.ToString())
                    ]
                },
                new WfState
                {
                    Id = 0,
                    Actions =
                    [
                        CreateAction(StateActionEvents.OnLeave.ToString(), StateActionTypes.SetAlert.ToString(), WfObjectScopes.Ticket.ToString())
                    ]
                }
            ];
            WfHandler wfHandler = new();
            ActionHandler handler = new(apiConn, wfHandler);
            await handler.Init();
            WfTicket ticket = new();
            ticket.StateId = 1;

            await handler.DoStateChangeActions(ticket, WfObjectScopes.Ticket);

            Assert.That(apiConn.Queries.Count(q => q == MonitorQueries.addAlert), Is.EqualTo(2));
            Assert.That(ticket.StateChanged(), Is.False);
        }

        [Test]
        public async Task DoStateChangeActions_DoesNothingWhenStateDidNotChange()
        {
            ActionHandlerTestApiConn apiConn = new();
            ActionHandler handler = new(apiConn, new WfHandler());
            WfTicket ticket = new() { StateId = 1 };

            await handler.DoStateChangeActions(ticket, WfObjectScopes.Ticket);

            Assert.That(apiConn.Queries, Is.Empty);
        }

        [Test]
        public async Task DoStateChangeActions_DelegatesToMiddlewareWhenMiddlewareClientIsConfigured()
        {
            ActionHandlerTestApiConn apiConn = new();
            using TestMiddlewareClient middlewareClient = new();
            RecordingMiddlewareActionsHandler middlewareHandler = new();
            middlewareClient.UseHandler(middlewareHandler);
            WfHandler wfHandler = new((_, _, _, _) => { }, new SimulatedUserConfig(), new System.Security.Claims.ClaimsPrincipal(), apiConn, middlewareClient, WorkflowPhases.request);
            ActionHandler handler = new(apiConn, wfHandler);
            WfTicket ticket = new() { Id = 42 };
            ticket.MarkCreatedStateChanged(1);

            await handler.DoStateChangeActions(ticket, WfObjectScopes.Ticket);

            Assert.Multiple(() =>
            {
                Assert.That(middlewareHandler.RequestCount, Is.EqualTo(1));
                Assert.That(middlewareHandler.LastPath, Does.EndWith("/Workflow/Actions"));
                Assert.That(middlewareHandler.LastBody, Is.Not.Null);
                Assert.That(ticket.StateChanged(), Is.False);
                Assert.That(apiConn.Queries, Is.Empty);
            });
        }

        /// <summary>
        /// SEC-06: the replay guard refuses a request naming the state an object's actions last ran for,
        /// so a state change executed inside the middleware has to write that state even though it never
        /// passes through the action endpoint. Otherwise the record lags behind the object and the next
        /// legitimate move back into the state is taken for a replay.
        /// </summary>
        [Test]
        public async Task DoStateChangeActions_RecordsTheExecutedStateChangeWhenRunningInTheMiddleware()
        {
            ActionHandlerTestApiConn apiConn = new();
            WfHandler wfHandler = new();
            ActionHandler handler = new(apiConn, wfHandler, null, true);
            WfReqTask task = CreateStateChangedReqTask(77, 200, 300);

            await handler.DoStateChangeActions(task, WfObjectScopes.RequestTask);

            Assert.That(apiConn.RecordedStateChangeVariables, Has.Count.EqualTo(1));
            object variables = apiConn.RecordedStateChangeVariables[0]!;
            Assert.Multiple(() =>
            {
                Assert.That(ReadVariable(variables, "objectScope"), Is.EqualTo(WfObjectScopes.RequestTask.ToString()));
                Assert.That(ReadVariable(variables, "objectId"), Is.EqualTo(77L));
                Assert.That(ReadVariable(variables, "fromStateId"), Is.EqualTo(200));
                Assert.That(ReadVariable(variables, "toStateId"), Is.EqualTo(300));
            });
        }

        /// <summary>
        /// Outside the middleware server the table is not writable at all, and a client that delegates to
        /// the action endpoint has its transition recorded by the claim there.
        /// </summary>
        [Test]
        public async Task DoStateChangeActions_DoesNotRecordTheStateChangeOutsideTheMiddleware()
        {
            ActionHandlerTestApiConn apiConn = new();
            ActionHandler handler = new(apiConn, new WfHandler());
            WfReqTask task = CreateStateChangedReqTask(77, 200, 300);

            await handler.DoStateChangeActions(task, WfObjectScopes.RequestTask);

            Assert.That(apiConn.Queries, Has.None.EqualTo(RequestQueries.recordStateChangeExecution));
        }

        /// <summary>
        /// The state is already persisted and the actions are about to run, so a failed bookkeeping write
        /// must not turn into a broken promote.
        /// </summary>
        [Test]
        public async Task DoStateChangeActions_StillRunsItsActionsWhenTheRecordFails()
        {
            ActionHandlerTestApiConn apiConn = new() { ThrowOnRecordStateChangeExecution = true };
            apiConn.States =
            [
                new WfState
                {
                    Id = 300,
                    Actions =
                    [
                        CreateAction(StateActionEvents.OnSet.ToString(), StateActionTypes.SetAlert.ToString(), WfObjectScopes.RequestTask.ToString())
                    ]
                }
            ];
            WfHandler wfHandler = new();
            ActionHandler handler = new(apiConn, wfHandler, null, true);
            await handler.Init();
            WfReqTask task = CreateStateChangedReqTask(77, 200, 300);

            await Assert.DoesNotThrowAsync(async () => await handler.DoStateChangeActions(task, WfObjectScopes.RequestTask));
            Assert.Multiple(() =>
            {
                Assert.That(apiConn.Queries.Count(query => query == MonitorQueries.addAlert), Is.EqualTo(1));
                Assert.That(task.StateChanged(), Is.False);
            });
        }

        [Test]
        public async Task DoStateChangeActions_MiddlewareCreationCallsRulePositioningOnceWithExactContext()
        {
            ActionHandlerTestApiConn apiConn = new();
            RecordingRulePositioningWorkflowCaller caller = new();
            WfReqTask requestTask = CreatePositioningRequestTask();
            WfImplTask implementationTask = CreatePositioningImplementationTask();
            ActionHandler handler = new(apiConn, new WfHandler(), null, true, null, null, caller);

            await handler.DoStateChangeActions(
                implementationTask,
                WfObjectScopes.ImplementationTask,
                creatingRequestTask: requestTask);

            Assert.Multiple(() =>
            {
                Assert.That(caller.CalculationCount, Is.EqualTo(1));
                Assert.That(caller.LastRequestTask, Is.SameAs(requestTask));
                Assert.That(caller.LastImplementationTask, Is.SameAs(implementationTask));
                Assert.That(caller.LastImplementationTask!.Id, Is.EqualTo(41));
                Assert.That(caller.LastCancellationToken.CanBeCanceled, Is.True);
            });
        }

        [Test]
        public async Task DoStateChangeActions_TimesOutRulePositioningWithoutFailingWorkflowActions()
        {
            RecordingRulePositioningWorkflowCaller caller = new()
            {
                Calculation = async cancellationToken =>
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                    return new RulePositioningWorkflowOutcome(RulePositioningWorkflowStatus.Stored);
                }
            };
            ActionHandler handler = new(new ActionHandlerTestApiConn(), new WfHandler(), null, true, null, null, caller)
            {
                RulePositioningTimeout = TimeSpan.FromMilliseconds(20)
            };

            await Assert.DoesNotThrowAsync(async () => await handler.DoStateChangeActions(
                CreatePositioningImplementationTask(),
                WfObjectScopes.ImplementationTask,
                creatingRequestTask: CreatePositioningRequestTask()));
            Assert.That(caller.LastCancellationToken.IsCancellationRequested, Is.True);
        }

        [Test]
        public async Task DoStateChangeActions_UiDelegationNeverCallsInjectedRulePositioningCaller()
        {
            ActionHandlerTestApiConn apiConn = new();
            using TestMiddlewareClient middlewareClient = new();
            middlewareClient.UseHandler(new RecordingMiddlewareActionsHandler());
            WfHandler wfHandler = new((_, _, _, _) => { }, new SimulatedUserConfig(),
                new System.Security.Claims.ClaimsPrincipal(), apiConn, middlewareClient, WorkflowPhases.request);
            RecordingRulePositioningWorkflowCaller caller = new();
            ActionHandler handler = new(apiConn, wfHandler, null, false, null, null, caller);

            await handler.DoStateChangeActions(
                CreatePositioningImplementationTask(),
                WfObjectScopes.ImplementationTask,
                creatingRequestTask: CreatePositioningRequestTask());

            Assert.Multiple(() =>
            {
                Assert.That(caller.ApplicabilityCount, Is.Zero);
                Assert.That(caller.CalculationCount, Is.Zero);
            });
        }

        [Test]
        public async Task DoStateChangeActions_NonCreationNeverCallsRulePositioning()
        {
            RecordingRulePositioningWorkflowCaller caller = new();
            ActionHandler handler = new(new ActionHandlerTestApiConn(), new WfHandler(), null, true, null, null, caller);
            WfImplTask implementationTask = CreatePositioningImplementationTask();
            implementationTask.ResetStateChanged();
            implementationTask.StateId = 2;

            await handler.DoStateChangeActions(
                implementationTask,
                WfObjectScopes.ImplementationTask,
                creatingRequestTask: CreatePositioningRequestTask());

            Assert.Multiple(() =>
            {
                Assert.That(caller.ApplicabilityCount, Is.Zero);
                Assert.That(caller.CalculationCount, Is.Zero);
            });
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task DoStateChangeActions_MissingOrMismatchedParentDoesNotCallRulePositioning(bool supplyMismatch)
        {
            RecordingRulePositioningWorkflowCaller caller = new();
            ActionHandler handler = new(new ActionHandlerTestApiConn(), new WfHandler(), null, true, null, null, caller);
            WfReqTask? requestTask = supplyMismatch ? CreatePositioningRequestTask() : null;
            if (requestTask != null)
            {
                requestTask.Id = 999;
            }

            await Assert.DoesNotThrowAsync(async () => await handler.DoStateChangeActions(
                CreatePositioningImplementationTask(),
                WfObjectScopes.ImplementationTask,
                creatingRequestTask: requestTask));

            Assert.Multiple(() =>
            {
                Assert.That(caller.ApplicabilityCount, Is.Zero);
                Assert.That(caller.CalculationCount, Is.Zero);
            });
        }

        [TestCase("non-persisted")]
        [TestCase("combined")]
        [TestCase("generic")]
        [TestCase("object")]
        [TestCase("update")]
        [TestCase("delete")]
        public async Task DoStateChangeActions_InapplicableCreationShapeNeverCalculates(string shape)
        {
            WfReqTask requestTask = CreatePositioningRequestTask();
            WfImplTask implementationTask = CreatePositioningImplementationTask();
            ApplyInapplicableShape(shape, requestTask, implementationTask);
            RulePositioningWorkflowCaller productionCaller = CreateApplicabilityCaller();
            RecordingRulePositioningWorkflowCaller caller = new()
            {
                Applicability = productionCaller.IsApplicable
            };
            ActionHandler handler = new(new ActionHandlerTestApiConn(), new WfHandler(), null, true, null, null, caller);

            await handler.DoStateChangeActions(
                implementationTask,
                WfObjectScopes.ImplementationTask,
                creatingRequestTask: requestTask);

            Assert.Multiple(() =>
            {
                Assert.That(caller.ApplicabilityCount, Is.EqualTo(1));
                Assert.That(caller.CalculationCount, Is.Zero);
            });
        }

        [TestCase(RulePositioningWorkflowStatus.Stored)]
        [TestCase(RulePositioningWorkflowStatus.ClearedAfterFailure)]
        [TestCase(RulePositioningWorkflowStatus.PersistenceFailed)]
        public async Task DoStateChangeActions_RulePositioningOutcomeAllowsFollowingStateAction(
            RulePositioningWorkflowStatus status)
        {
            ActionHandlerTestApiConn apiConn = PositioningActionApiConnection();
            RecordingRulePositioningWorkflowCaller caller = new() { Outcome = new(status) };
            ActionHandler handler = new(apiConn, new WfHandler(), null, true, null, null, caller);
            await handler.Init();

            await Assert.DoesNotThrowAsync(async () => await handler.DoStateChangeActions(
                CreatePositioningImplementationTask(),
                WfObjectScopes.ImplementationTask,
                creatingRequestTask: CreatePositioningRequestTask()));

            Assert.Multiple(() =>
            {
                Assert.That(caller.CalculationCount, Is.EqualTo(1));
                Assert.That(apiConn.Queries.Count(query => query == MonitorQueries.addAlert), Is.EqualTo(1));
            });
        }

        [TestCase(false)]
        [TestCase(true)]
        public async Task DoStateChangeActions_RulePositioningExceptionIsContainedAndStateActionContinues(
            bool cancellation)
        {
            ActionHandlerTestApiConn apiConn = PositioningActionApiConnection();
            RecordingRulePositioningWorkflowCaller caller = new()
            {
                ExceptionToThrow = cancellation
                    ? new OperationCanceledException("sensitive cancellation text")
                    : new InvalidOperationException("sensitive exception text")
            };
            ActionHandler handler = new(apiConn, new WfHandler(), null, true, null, null, caller);
            await handler.Init();
            StringWriter logOutput = new();
            TextWriter originalOutput = Console.Out;

            try
            {
                Console.SetOut(logOutput);
                await Assert.DoesNotThrowAsync(async () => await handler.DoStateChangeActions(
                    CreatePositioningImplementationTask(),
                    WfObjectScopes.ImplementationTask,
                    creatingRequestTask: CreatePositioningRequestTask()));
            }
            finally
            {
                Console.SetOut(originalOutput);
            }

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.Queries.Count(query => query == MonitorQueries.addAlert), Is.EqualTo(1));
                Assert.That(logOutput.ToString(), Does.Contain("Activation failed for implementation task 41"));
                Assert.That(logOutput.ToString(), Does.Not.Contain("sensitive"));
            });
        }

        private static WfReqTask CreatePositioningRequestTask()
        {
            WfReqTask requestTask = new()
            {
                Id = 31,
                ManagementId = 11,
                TaskType = WfTaskType.access.ToString(),
                RequestAction = RequestAction.create.ToString()
            };
            requestTask.SetDeviceList([21]);
            return requestTask;
        }

        private static WfImplTask CreatePositioningImplementationTask()
        {
            WfImplTask implementationTask = new()
            {
                Id = 41,
                ReqTaskId = 31,
                DeviceId = 21,
                TaskType = WfTaskType.access.ToString(),
                ImplAction = RequestAction.create.ToString()
            };
            implementationTask.MarkCreatedStateChanged(1);
            return implementationTask;
        }

        private static void ApplyInapplicableShape(
            string shape,
            WfReqTask requestTask,
            WfImplTask implementationTask)
        {
            switch (shape)
            {
                case "non-persisted":
                    implementationTask.Id = 0;
                    break;
                case "combined":
                    implementationTask.DeviceId = null;
                    break;
                case "generic":
                    requestTask.TaskType = WfTaskType.generic.ToString();
                    implementationTask.TaskType = WfTaskType.generic.ToString();
                    break;
                case "object":
                    requestTask.TaskType = WfTaskType.object_create.ToString();
                    implementationTask.TaskType = WfTaskType.object_create.ToString();
                    break;
                case "update":
                    implementationTask.ImplAction = RequestAction.modify.ToString();
                    break;
                case "delete":
                    requestTask.RequestAction = RequestAction.delete.ToString();
                    break;
            }
        }

        private static RulePositioningWorkflowCaller CreateApplicabilityCaller()
        {
            SimulatedApiConnection apiConnection = new();
            return new RulePositioningWorkflowCaller(
                apiConnection,
                new RulePositioningManager([]),
                new DeviceSpecificSettingsManager(apiConnection),
                new SimulatedGlobalConfig());
        }

        private static ActionHandlerTestApiConn PositioningActionApiConnection()
        {
            return new ActionHandlerTestApiConn
            {
                States =
                [
                    new WfState
                    {
                        Id = 1,
                        Actions =
                        [
                            CreateAction(
                                StateActionEvents.OnSet.ToString(),
                                StateActionTypes.SetAlert.ToString(),
                                WfObjectScopes.ImplementationTask.ToString())
                        ]
                    }
                ]
            };
        }

        /// <summary>
        /// Builds a request task that stands in one state having just left another, the way a persisted
        /// state change reaches the action handler.
        /// </summary>
        /// <param name="id">Id of the request task.</param>
        /// <param name="fromStateId">State the task left.</param>
        /// <param name="toStateId">State the task now stands in.</param>
        /// <returns>The task, marked as state changed.</returns>
        private static WfReqTask CreateStateChangedReqTask(long id, int fromStateId, int toStateId)
        {
            WfReqTask task = new() { Id = id, StateId = fromStateId };
            task.ResetStateChanged();
            task.StateId = toStateId;
            return task;
        }

        /// <summary>
        /// Reads one property of the anonymous variables object handed to the api connection.
        /// </summary>
        /// <param name="variables">The variables object of a recorded query.</param>
        /// <param name="name">Name of the property to read.</param>
        /// <returns>The property value, or null when the variables carry no such property.</returns>
        private static object? ReadVariable(object variables, string name)
        {
            return variables.GetType().GetProperty(name)?.GetValue(variables);
        }

        [Test]
        public async Task DoStateChangeActions_SetsTicketEnvironmentForTicketScope()
        {
            ActionHandlerTestApiConn apiConn = new();
            WfHandler wfHandler = new();
            ActionHandler handler = new(apiConn, wfHandler);
            WfTicket ticket = new() { Id = 42 };
            ticket.MarkCreatedStateChanged(1);

            await handler.DoStateChangeActions(ticket, WfObjectScopes.Ticket);

            Assert.That(wfHandler.ActTicket, Is.SameAs(ticket));
        }

        [Test]
        public void BuildWorkflowActionParameters_IncludesCreationStateChangeFlag()
        {
            ActionHandler handler = new(new ActionHandlerTestApiConn(), new WfHandler());
            WfTicket ticket = new() { Id = 42 };
            ticket.MarkCreatedStateChanged(1);

            WorkflowActionParameters parameters = (WorkflowActionParameters)GetPrivateMethod("BuildWorkflowActionParameters")
                .Invoke(handler, [ticket, WfObjectScopes.Ticket, null, 0, null])!;

            Assert.Multiple(() =>
            {
                Assert.That(parameters.OldStateId, Is.EqualTo(0));
                Assert.That(parameters.NewStateId, Is.EqualTo(1));
                Assert.That(parameters.StateChangedByCreation, Is.True);
            });
        }

        [Test]
        public void BuildWorkflowActionParameters_PropagatesNotificationPlaceholderData()
        {
            ActionHandler handler = new(new ActionHandlerTestApiConn(), new WfHandler());
            WfImplTask implTask = new() { Id = 12, TicketId = 42, StateId = 5 };
            NotificationPlaceholderData placeholderData = new() { Content = "Rejected because the interface is obsolete." };

            WorkflowActionParameters parameters = (WorkflowActionParameters)GetPrivateMethod("BuildWorkflowActionParameters")
                .Invoke(handler, [implTask, WfObjectScopes.ImplementationTask, null, 66, placeholderData])!;

            Assert.That(parameters.NotificationPlaceholders, Is.SameAs(placeholderData));
            Assert.That(parameters.NotificationPlaceholders!.Content, Is.EqualTo("Rejected because the interface is obsolete."));
        }

        [Test]
        public void BuildWorkflowActionParameters_AddsTheCurrentStateChangeComment()
        {
            WfHandler wfHandler = new();
            ActionHandler handler = new(new ActionHandlerTestApiConn(), wfHandler);
            WfImplTask implTask = new() { Id = 12, TicketId = 42, StateId = 5 };
            NotificationPlaceholderData placeholderData = new() { InterfaceName = "Interface 1" };
            using IDisposable commentScope = wfHandler.BeginStateChangeComment("Rejected because the interface is obsolete.");

            WorkflowActionParameters parameters = (WorkflowActionParameters)GetPrivateMethod("BuildWorkflowActionParameters")
                .Invoke(handler, [implTask, WfObjectScopes.ImplementationTask, null, 0, placeholderData])!;

            Assert.Multiple(() =>
            {
                Assert.That(parameters.NotificationPlaceholders!.StateChangeComment, Is.EqualTo("Rejected because the interface is obsolete."));
                Assert.That(parameters.NotificationPlaceholders.InterfaceName, Is.EqualTo("Interface 1"));
                Assert.That(placeholderData.StateChangeComment, Is.Empty);
            });
        }

        [Test]
        public void WithStateChangeComment_CreatesValuesWhenTheCallerHasNone()
        {
            WfHandler wfHandler = new();
            ActionHandler handler = new(new ActionHandlerTestApiConn(), wfHandler);
            using IDisposable commentScope = wfHandler.BeginStateChangeComment("approved with conditions");

            NotificationPlaceholderData? data = handler.WithStateChangeComment(null);

            Assert.That(data?.StateChangeComment, Is.EqualTo("approved with conditions"));
        }

        [Test]
        public void WithStateChangeComment_KeepsTheCallersValues()
        {
            WfHandler wfHandler = new();
            ActionHandler handler = new(new ActionHandlerTestApiConn(), wfHandler);
            NotificationPlaceholderData callerData = new() { StateChangeComment = "caller comment" };

            NotificationPlaceholderData? withoutScope = handler.WithStateChangeComment(callerData);
            NotificationPlaceholderData? noData = handler.WithStateChangeComment(null);
            using IDisposable commentScope = wfHandler.BeginStateChangeComment("handler comment");
            NotificationPlaceholderData? withScope = handler.WithStateChangeComment(callerData);

            Assert.Multiple(() =>
            {
                Assert.That(withoutScope, Is.SameAs(callerData));
                Assert.That(noData, Is.Null);
                Assert.That(withScope, Is.SameAs(callerData));
                Assert.That(withScope!.StateChangeComment, Is.EqualTo("caller comment"));
            });
        }

        [Test]
        public void BuildWorkflowActionParameters_IncludesWorkflowEmailBundleId()
        {
            WfHandler wfHandler = new();
            typeof(WfHandler).GetMethod("BeginWorkflowEmailBundle", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(wfHandler, null);
            ActionHandler handler = new(new ActionHandlerTestApiConn(), wfHandler);

            WorkflowActionParameters parameters = (WorkflowActionParameters)GetPrivateMethod("BuildWorkflowActionParameters")
                .Invoke(handler, [new WfTicket { Id = 42 }, WfObjectScopes.Ticket, null, 0, null])!;

            Assert.Multiple(() =>
            {
                Assert.That(parameters.EmailBundleId, Is.Not.Empty);
                // An action request never ends a bundle: only the dedicated flush-only request does.
                Assert.That(parameters.EmailBundleFlushOnly, Is.False);
            });
        }

        [Test]
        public void BuildWorkflowActionParameters_UsesScopeSpecificIds()
        {
            WfHandler wfHandler = new() { ActTicket = new WfTicket { Id = 400 } };
            ActionHandler handler = new(new ActionHandlerTestApiConn(), wfHandler);
            WfReqTask reqTask = new() { Id = 11, TicketId = 101, StateId = 2 };
            WfImplTask implTask = new() { Id = 12, TicketId = 102, StateId = 3 };
            WfApproval approval = new() { Id = 13, StateId = 4 };

            WorkflowActionParameters reqParams = (WorkflowActionParameters)GetPrivateMethod("BuildWorkflowActionParameters")
                .Invoke(handler, [reqTask, WfObjectScopes.RequestTask, null, 5, null])!;
            WorkflowActionParameters implParams = (WorkflowActionParameters)GetPrivateMethod("BuildWorkflowActionParameters")
                .Invoke(handler, [implTask, WfObjectScopes.ImplementationTask, null, 6, null])!;
            WorkflowActionParameters approvalParams = (WorkflowActionParameters)GetPrivateMethod("BuildWorkflowActionParameters")
                .Invoke(handler, [approval, WfObjectScopes.Approval, null, 7, null])!;
            WorkflowActionParameters explicitTicketParams = (WorkflowActionParameters)GetPrivateMethod("BuildWorkflowActionParameters")
                .Invoke(handler, [reqTask, WfObjectScopes.RequestTask, 999L, 8, null])!;

            Assert.Multiple(() =>
            {
                Assert.That(reqParams.ObjectId, Is.EqualTo(11));
                Assert.That(reqParams.TicketId, Is.EqualTo(101));
                Assert.That(reqParams.ActionId, Is.EqualTo(5));
                Assert.That(implParams.ObjectId, Is.EqualTo(12));
                Assert.That(implParams.TicketId, Is.EqualTo(102));
                Assert.That(approvalParams.ObjectId, Is.EqualTo(13));
                Assert.That(approvalParams.TicketId, Is.EqualTo(400));
                Assert.That(explicitTicketParams.TicketId, Is.EqualTo(999));
            });
        }

        [Test]
        public void DisplayWorkflowActionMessages_ForwardsMiddlewareMessagesToUi()
        {
            List<(string Title, string Message, bool ErrorFlag)> messages = [];
            WfHandler wfHandler = new(new SimulatedUserConfig(), new ActionHandlerTestApiConn(), WorkflowPhases.request, null,
                displayMessage: (_, title, message, errorFlag) => messages.Add((title, message, errorFlag)));
            ActionHandler handler = new(new ActionHandlerTestApiConn(), wfHandler);
            List<WorkflowActionMessage> middlewareMessages =
            [
                new() { Title = "Info", Message = "ok", ErrorFlag = false },
                new() { Title = "Warning", Message = "check", ErrorFlag = true },
                // resolved by the middleware in its default language; the keys have to win
                new() { Title = "Aktionen", Message = "Die Aktionen wurden nicht ausgeführt", ErrorFlag = true,
                    TitleTextKey = "actions", MessageTextKey = "E8018" }
            ];

            GetPrivateMethod("DisplayWorkflowActionMessages").Invoke(handler, [middlewareMessages]);
            GetPrivateMethod("DisplayWorkflowActionMessages").Invoke(handler, [null]);

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(3));
                Assert.That(messages[0].Title, Is.EqualTo("Info"));
                Assert.That(messages[0].Message, Is.EqualTo("ok"), "a message without a text key is shown as sent");
                Assert.That(messages[1].ErrorFlag, Is.True);
                Assert.That(messages[2].Title, Is.EqualTo("Actions"),
                    "a message with a text key is shown in the language of the ui user, not the middleware default");
                Assert.That(messages[2].Message, Is.EqualTo("The actions of this state change were not executed"));
                Assert.That(messages[2].ErrorFlag, Is.True);
            });
        }

        [Test]
        public void MiddlewareDelegationKey_UsesHasuraUuidIdentityOrFallback()
        {
            WorkflowActionParameters parameters = new()
            {
                Scope = WfObjectScopes.Ticket.ToString(),
                ActionId = 9,
                ObjectId = 10,
                TicketId = 11,
                OldStateId = 1,
                NewStateId = 2,
                Phase = WorkflowPhases.request.ToString()
            };
            System.Security.Claims.ClaimsPrincipal uuidUser = new(new System.Security.Claims.ClaimsIdentity(
                [new System.Security.Claims.Claim("x-hasura-uuid", "uuid-1")], "test"));
            System.Security.Claims.ClaimsPrincipal namedUser = new(new System.Security.Claims.ClaimsIdentity(
                [new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Name, "named-user")], "test"));

            string uuidKey = (string)GetPrivateMethod("BuildMiddlewareDelegationKey")
                .Invoke(new ActionHandler(new ActionHandlerTestApiConn(), new WfHandler { AuthUser = uuidUser }), [parameters])!;
            string namedKey = (string)GetPrivateMethod("BuildMiddlewareDelegationKey")
                .Invoke(new ActionHandler(new ActionHandlerTestApiConn(), new WfHandler { AuthUser = namedUser }), [parameters])!;
            string fallbackKey = (string)GetPrivateMethod("BuildMiddlewareDelegationKey")
                .Invoke(new ActionHandler(new ActionHandlerTestApiConn(), new WfHandler()), [parameters])!;

            Assert.Multiple(() =>
            {
                Assert.That(uuidKey, Does.StartWith("uuid-1|"));
                Assert.That(namedKey, Does.StartWith("named-user|"));
                Assert.That(fallbackKey, Does.StartWith("No Auth User|"));
            });
        }

        [Test]
        public void MiddlewareDelegationRegistration_DeduplicatesActiveKeys()
        {
            string key = $"test-{Guid.NewGuid()}";

            bool firstRegistration = (bool)GetPrivateStaticMethod("TryRegisterMiddlewareDelegation").Invoke(null, [key])!;
            bool secondRegistration = (bool)GetPrivateStaticMethod("TryRegisterMiddlewareDelegation").Invoke(null, [key])!;
            GetPrivateStaticMethod("MarkMiddlewareDelegationDone").Invoke(null, [key]);

            Assert.Multiple(() =>
            {
                Assert.That(firstRegistration, Is.True);
                Assert.That(secondRegistration, Is.False);
            });
        }

        [Test]
        public async Task DoOwnerChangeActions_ExecutesOwnerChangeActions()
        {
            ActionHandlerTestApiConn apiConn = new();
            apiConn.States =
            [
                new WfState
                {
                    Id = 1,
                    Actions =
                    [
                        CreateAction(StateActionEvents.OwnerChange.ToString(), StateActionTypes.SetAlert.ToString(), WfObjectScopes.None.ToString())
                    ]
                }
            ];
            WfHandler wfHandler = new();
            ActionHandler handler = new(apiConn, wfHandler);
            await handler.Init();
            WfTicket ticket = new() { StateId = 1 };

            await handler.DoOwnerChangeActions(ticket, new FwoOwner { Id = 1 }, 123);

            Assert.That(apiConn.Queries.Count(q => q == MonitorQueries.addAlert), Is.EqualTo(1));
        }

        [Test]
        public async Task DoOnAssignmentActions_ExecutesScopedAndLegacyAssignmentActions()
        {
            ActionHandlerTestApiConn apiConn = new();
            apiConn.States =
            [
                new WfState
                {
                    Id = 1,
                    Actions =
                    [
                        CreateAction(StateActionEvents.OnAssignment.ToString(), StateActionTypes.SetAlert.ToString(), WfObjectScopes.RequestTask.ToString()),
                        CreateAction(StateActionEvents.OnAssignment.ToString(), StateActionTypes.SetAlert.ToString(), WfObjectScopes.None.ToString())
                    ]
                }
            ];
            WfHandler wfHandler = new();
            ActionHandler handler = new(apiConn, wfHandler);
            await handler.Init();
            WfReqTask task = new() { StateId = 1 };

            await handler.DoOnAssignmentActions(task, WfObjectScopes.RequestTask, "dn=test");

            Assert.That(apiConn.Queries.Count(q => q == MonitorQueries.addAlert), Is.EqualTo(2));
        }

        [Test]
        public async Task DoOnAssignmentActions_DeduplicatesSamePersistedScopedAndLegacyAction()
        {
            ActionHandlerTestApiConn apiConn = new();
            apiConn.States =
            [
                new WfState
                {
                    Id = 1,
                    Actions =
                    [
                        new WfStateActionDataHelper
                        {
                            Action = new WfStateAction
                            {
                                Id = 77,
                                Event = StateActionEvents.OnAssignment.ToString(),
                                ActionType = StateActionTypes.SetAlert.ToString(),
                                Scope = WfObjectScopes.RequestTask.ToString()
                            }
                        },
                        new WfStateActionDataHelper
                        {
                            Action = new WfStateAction
                            {
                                Id = 77,
                                Event = StateActionEvents.OnAssignment.ToString(),
                                ActionType = StateActionTypes.SetAlert.ToString(),
                                Scope = WfObjectScopes.None.ToString()
                            }
                        }
                    ]
                }
            ];
            ActionHandler handler = new(apiConn, new WfHandler());
            await handler.Init();
            WfReqTask task = new() { StateId = 1 };

            await handler.DoOnAssignmentActions(task, WfObjectScopes.RequestTask, "dn=test");

            Assert.That(apiConn.Queries.Count(q => q == MonitorQueries.addAlert), Is.EqualTo(1));
        }

        [Test]
        public async Task DoStateChangeActions_WithEmailBundleCollector_CapturesBundledEmailAndRunsOtherStateActions()
        {
            ActionHandlerTestApiConn apiConn = new();
            apiConn.States =
            [
                new WfState
                {
                    Id = 60,
                    Actions =
                    [
                        new WfStateActionDataHelper
                        {
                            Action = new WfStateAction
                            {
                                Event = StateActionEvents.OnSet.ToString(),
                                ActionType = StateActionTypes.SetAlert.ToString(),
                                Scope = WfObjectScopes.RequestTask.ToString(),
                                TaskType = WfTaskType.access.ToString(),
                                ExternalParams = "entered approval"
                            }
                        },
                        new WfStateActionDataHelper
                        {
                            Action = new WfStateAction
                            {
                                Event = StateActionEvents.OnSet.ToString(),
                                ActionType = StateActionTypes.SendEmail.ToString(),
                                Scope = WfObjectScopes.RequestTask.ToString(),
                                TaskType = WfTaskType.access.ToString(),
                                ExternalParams = JsonSerializer.Serialize(new EmailActionParams
                                {
                                    NotificationIds = [7],
                                    AttachedContent = EmailAttachedContent.RequestedConnections,
                                    RequestTaskBundleMode = EmailRequestTaskBundleMode.SameTaskType
                                })
                            }
                        }
                    ]
                }
            ];
            WorkflowEmailBundleCollector collector = new();
            ActionHandler handler = new(apiConn, new WfHandler()) { EmailBundleCollector = collector };
            await handler.Init();
            WfReqTask task = new() { Id = 11, TicketId = 7, StateId = 49, TaskType = WfTaskType.access.ToString() };
            task.ResetStateChanged();
            task.StateId = 60;

            await handler.DoStateChangeActions(task, WfObjectScopes.RequestTask);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.Queries, Has.Member(MonitorQueries.addAlert));
                Assert.That(apiConn.Queries, Has.No.Member(NotificationQueries.getNotifications));
                Assert.That(collector.PendingItems, Has.Count.EqualTo(1));
                Assert.That(collector.PendingItems[0].RequestTask.Id, Is.EqualTo(11));
            });
        }

        [Test]
        public async Task SendEmail_WithFlushingCollector_DoesNotCaptureAgain()
        {
            ActionHandlerTestApiConn apiConn = new()
            {
                Notifications =
                [
                    new()
                    {
                        Id = 7,
                        NotificationClient = NotificationClient.WfAction,
                        EmailSubject = "subject",
                        EmailBody = "body",
                        RecipientTo = EmailRecipientOption.Requester
                    }
                ]
            };
            WorkflowEmailBundleCollector collector = new() { IsFlushing = true };
            ActionHandler handler = new(apiConn, new WfHandler { userConfig = new SimulatedUserConfig() }) { EmailBundleCollector = collector };
            await handler.Init();
            WfStateAction action = new()
            {
                ExternalParams = JsonSerializer.Serialize(new EmailActionParams
                {
                    NotificationIds = [7],
                    RequestTaskBundleMode = EmailRequestTaskBundleMode.SameTaskType
                })
            };

            await handler.SendEmail(action, new WfReqTask { Id = 11, TicketId = 7, TaskType = WfTaskType.access.ToString() }, WfObjectScopes.RequestTask, null);

            Assert.Multiple(() =>
            {
                Assert.That(collector.PendingItems, Is.Empty);
                Assert.That(apiConn.Queries.Count(query => query == NotificationQueries.getNotifications), Is.EqualTo(1));
            });
        }

        [Test]
        public async Task DoStateChangeActions_WithEmailBundleCollector_SendsNonBundledEmailImmediately()
        {
            ActionHandlerTestApiConn apiConn = new()
            {
                Notifications =
                [
                    new()
                    {
                        Id = 7,
                        NotificationClient = NotificationClient.WfAction,
                        EmailSubject = "subject",
                        EmailBody = "body",
                        RecipientTo = EmailRecipientOption.Requester
                    }
                ],
                States =
                [
                    new WfState
                    {
                        Id = 60,
                        Actions =
                        [
                            new WfStateActionDataHelper
                            {
                                Action = new WfStateAction
                                {
                                    Event = StateActionEvents.OnSet.ToString(),
                                    ActionType = StateActionTypes.SendEmail.ToString(),
                                    Scope = WfObjectScopes.RequestTask.ToString(),
                                    TaskType = WfTaskType.access.ToString(),
                                    ExternalParams = JsonSerializer.Serialize(new EmailActionParams
                                    {
                                        NotificationIds = [7],
                                        RequestTaskBundleMode = EmailRequestTaskBundleMode.None
                                    })
                                }
                            }
                        ]
                    }
                ]
            };
            WorkflowEmailBundleCollector collector = new();
            ActionHandler handler = new(apiConn, new WfHandler { userConfig = new SimulatedUserConfig() }) { EmailBundleCollector = collector };
            await handler.Init();
            WfReqTask task = new() { Id = 11, TicketId = 7, StateId = 49, TaskType = WfTaskType.access.ToString() };
            task.ResetStateChanged();
            task.StateId = 60;

            await handler.DoStateChangeActions(task, WfObjectScopes.RequestTask);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.Queries.Count(query => query == NotificationQueries.getNotifications), Is.EqualTo(1));
                Assert.That(collector.PendingItems, Is.Empty);
            });
        }

        [Test]
        public async Task DoStateChangeActions_WithEmailBundleCollector_SendsEmailImmediatelyWhenAttachedContentIsMissing()
        {
            List<FwoNotification> notifications =
            [
                new()
                {
                    Id = 7,
                    NotificationClient = NotificationClient.WfAction,
                    EmailSubject = "subject",
                    EmailBody = "body",
                    RecipientTo = EmailRecipientOption.Requester
                }
            ];
            List<WfStateActionDataHelper> actions =
            [
                new()
                {
                    Action = new WfStateAction
                    {
                        Event = StateActionEvents.OnSet.ToString(),
                        ActionType = StateActionTypes.SendEmail.ToString(),
                        Scope = WfObjectScopes.RequestTask.ToString(),
                        TaskType = WfTaskType.access.ToString(),
                        ExternalParams = JsonSerializer.Serialize(new EmailActionParams
                        {
                            NotificationIds = [7],
                            RequestTaskBundleMode = EmailRequestTaskBundleMode.SameTaskType
                        })
                    }
                }
            ];
            ActionHandlerTestApiConn apiConn = new()
            {
                Notifications = notifications,
                States =
                [
                    new WfState
                    {
                        Id = 60,
                        Actions = actions
                    }
                ]
            };
            WorkflowEmailBundleCollector collector = new();
            ActionHandler handler = new(apiConn, new WfHandler { userConfig = new SimulatedUserConfig() }) { EmailBundleCollector = collector };
            await handler.Init();
            WfReqTask task = new() { Id = 11, TicketId = 7, StateId = 49, TaskType = WfTaskType.access.ToString() };
            task.ResetStateChanged();
            task.StateId = 60;

            await handler.DoStateChangeActions(task, WfObjectScopes.RequestTask);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.Queries.Count(query => query == NotificationQueries.getNotifications), Is.EqualTo(1));
                Assert.That(collector.PendingItems, Is.Empty);
            });
        }

        [Test]
        public async Task FlushEmailBundleCollector_ReturnsWhenCollectorIsMissingOrEmpty()
        {
            ActionHandlerTestApiConn apiConn = new();
            ActionHandler handler = new(apiConn, new WfHandler { userConfig = new SimulatedUserConfig() });
            await handler.Init();

            await handler.FlushEmailBundleCollector();
            handler.EmailBundleCollector = new WorkflowEmailBundleCollector();
            await handler.FlushEmailBundleCollector();

            Assert.That(apiConn.Queries, Has.No.Member(NotificationQueries.getNotifications));
        }

        [Test]
        public async Task TrySendEmail_ReturnsFalseWhenTheActionCannotBeExecuted()
        {
            ActionHandlerTestApiConn apiConn = new();
            ActionHandler handler = new(apiConn, new WfHandler { userConfig = new SimulatedUserConfig() });
            await handler.Init();
            WfStateAction brokenAction = new()
            {
                Id = 5,
                Event = StateActionEvents.OnSet.ToString(),
                ActionType = StateActionTypes.SendEmail.ToString(),
                Scope = WfObjectScopes.RequestTask.ToString(),
                ExternalParams = "not json"
            };

            bool delivered = await handler.TrySendEmail(brokenAction, new WfReqTask { Id = 11, TicketId = 7 }, WfObjectScopes.RequestTask, null, null);

            Assert.That(delivered, Is.False);
        }

        /// <summary>
        /// Action handler whose email delivery outcome is dictated per request task, so the bookkeeping of
        /// the bundle flush can be tested without a mail server.
        /// </summary>
        private sealed class DeliveryControlledActionHandler(ApiConnection apiConnection, WfHandler wfHandler, List<long> undeliverableTaskIds)
            : ActionHandler(apiConnection, wfHandler)
        {
            public List<long> AttemptedTaskIds { get; } = [];
            public List<NotificationPlaceholderData?> AttemptedPlaceholderData { get; } = [];

            public override Task<bool> TrySendEmail(WfStateAction action, WfStatefulObject statefulObject, WfObjectScopes scope,
                FwoOwner? owner, string? userGrpDn = null, NotificationPlaceholderData? placeholderData = null)
            {
                long taskId = statefulObject is WfReqTask reqTask ? reqTask.Id : 0;
                AttemptedTaskIds.Add(taskId);
                AttemptedPlaceholderData.Add(placeholderData);
                return Task.FromResult(!undeliverableTaskIds.Contains(taskId));
            }
        }

        private static WorkflowEmailBundleCollector CollectorWithTwoTaskTypes()
        {
            WfStateAction action = new()
            {
                Id = 5,
                Event = StateActionEvents.OnSet.ToString(),
                ActionType = StateActionTypes.SendEmail.ToString(),
                Scope = WfObjectScopes.RequestTask.ToString(),
                ExternalParams = JsonSerializer.Serialize(new EmailActionParams
                {
                    NotificationIds = [7],
                    AttachedContent = EmailAttachedContent.RequestedConnections,
                    RequestTaskBundleMode = EmailRequestTaskBundleMode.SameTaskType
                })
            };
            WorkflowEmailBundleCollector collector = new();
            collector.TryAdd(action, new WfReqTask { Id = 11, TicketId = 7, TaskType = WfTaskType.access.ToString(), TaskNumber = 1, StateId = 60 }, null, null);
            collector.TryAdd(action, new WfReqTask { Id = 12, TicketId = 7, TaskType = WfTaskType.rule_delete.ToString(), TaskNumber = 2, StateId = 60 }, null, null);
            return collector;
        }

        [Test]
        public async Task FlushEmailBundleCollector_ReportsFailureAndKeepsOnlyUndeliveredItems()
        {
            ActionHandlerTestApiConn apiConn = new();
            WorkflowEmailBundleCollector collector = CollectorWithTwoTaskTypes();
            List<long> undeliverableTaskIds = [12];
            DeliveryControlledActionHandler handler = new(apiConn, new WfHandler { userConfig = new SimulatedUserConfig() }, undeliverableTaskIds)
            {
                EmailBundleCollector = collector
            };
            await handler.Init();

            await Assert.ThrowsAsync<InvalidOperationException>(async () => await handler.FlushEmailBundleCollector());

            Assert.Multiple(() =>
            {
                Assert.That(handler.AttemptedTaskIds, Is.EqualTo(new List<long> { 11, 12 }));
                Assert.That(collector.PendingItems, Has.Count.EqualTo(1));
                Assert.That(collector.PendingItems[0].RequestTask.Id, Is.EqualTo(12));
                Assert.That(collector.IsFlushing, Is.False);
            });
        }

        [Test]
        public async Task FlushEmailBundleCollector_ClearsTheBundleWhenEveryEmailIsDelivered()
        {
            ActionHandlerTestApiConn apiConn = new();
            WorkflowEmailBundleCollector collector = CollectorWithTwoTaskTypes();
            List<long> undeliverableTaskIds = [];
            DeliveryControlledActionHandler handler = new(apiConn, new WfHandler { userConfig = new SimulatedUserConfig() }, undeliverableTaskIds)
            {
                EmailBundleCollector = collector
            };
            await handler.Init();

            await handler.FlushEmailBundleCollector();

            Assert.Multiple(() =>
            {
                Assert.That(handler.AttemptedTaskIds, Is.EqualTo(new List<long> { 11, 12 }));
                Assert.That(collector.PendingItems, Is.Empty);
                Assert.That(collector.IsFlushing, Is.False);
            });
        }

        [Test]
        public void AddSentNotificationId_RecordsAPersistedNotification()
        {
            List<int> sentNotificationIds = [];

            InvokeAddSentNotificationId(sentNotificationIds, new FwoNotification { Id = 9 });

            Assert.That(sentNotificationIds, Is.EqualTo(new List<int> { 9 }));
        }

        [Test]
        public void AddSentNotificationId_IgnoresANotificationThatWasNeverPersisted()
        {
            // An action without notification ids falls back to a notification built from its own
            // parameters. That one has no row to stamp last_sent on, so it must not be recorded.
            List<int> sentNotificationIds = [];

            InvokeAddSentNotificationId(sentNotificationIds, new FwoNotification { Id = 0 });

            Assert.That(sentNotificationIds, Is.Empty);
        }

        private static void InvokeAddSentNotificationId(List<int> sentNotificationIds, FwoNotification notification)
        {
            MethodInfo method = typeof(ActionHandler).GetMethod("AddSentNotificationId",
                BindingFlags.NonPublic | BindingFlags.Static)
                ?? throw new MissingMethodException(typeof(ActionHandler).FullName, "AddSentNotificationId");
            List<object?> arguments = [sentNotificationIds, notification];
            method.Invoke(null, arguments.ToArray());
        }

        [Test]
        public async Task TrySendEmail_DoesNotGrowABundleBeyondItsCapacity()
        {
            // A bundle at capacity must not silently swallow a further email: capture declines, leaving
            // the bundle untouched, and the action falls through to the ordinary immediate send. Only the
            // declining is asserted here - the send path itself is covered by the tests above.
            ActionHandlerTestApiConn apiConn = new()
            {
                FullTicket = CreateTicket(new WfReqTask
                {
                    Id = 11,
                    TicketId = 7,
                    TaskType = WfTaskType.access.ToString(),
                    TaskNumber = 1,
                    StateId = 60,
                    Title = "First access"
                })
            };
            apiConn.FullTicket.Id = 7;
            WorkflowEmailBundleCollector fullCollector = new();
            WfStateAction bundlingAction = new()
            {
                Id = 5,
                Event = StateActionEvents.OnSet.ToString(),
                ActionType = StateActionTypes.SendEmail.ToString(),
                Scope = WfObjectScopes.RequestTask.ToString(),
                ExternalParams = JsonSerializer.Serialize(new EmailActionParams
                {
                    AttachedContent = EmailAttachedContent.RequestedConnections,
                    RequestTaskBundleMode = EmailRequestTaskBundleMode.SameTaskType,
                    Subject = "bundled",
                    Body = "body"
                })
            };
            for (int itemCount = 0; itemCount < WorkflowEmailBundleStore.kMaxPendingItemsPerBundle; ++itemCount)
            {
                fullCollector.TryAdd(bundlingAction, new WfReqTask
                {
                    Id = itemCount + 1,
                    TicketId = 7,
                    TaskNumber = itemCount + 1,
                    TaskType = WfTaskType.access.ToString()
                }, null, null);
            }
            ActionHandler handler = new(apiConn, new WfHandler { userConfig = new SimulatedUserConfig() })
            {
                EmailBundleCollector = fullCollector
            };
            await handler.Init();

            await handler.TrySendEmail(bundlingAction,
                new WfReqTask { Id = 11, TicketId = 7, TaskNumber = 1, StateId = 60, TaskType = WfTaskType.access.ToString() },
                WfObjectScopes.RequestTask, null, null);

            Assert.That(fullCollector.PendingItems, Has.Count.EqualTo(WorkflowEmailBundleStore.kMaxPendingItemsPerBundle),
                "the full bundle must not grow beyond its capacity");
        }

        [Test]
        public async Task FlushEmailBundleCollector_SendsOneEmailForBundledItems()
        {
            ActionHandlerTestApiConn apiConn = new()
            {
                Notifications =
                [
                    new()
                    {
                        Id = 7,
                        NotificationClient = NotificationClient.WfAction,
                        EmailSubject = "subject",
                        EmailBody = "body",
                        RecipientTo = EmailRecipientOption.Requester
                    }
                ],
                FullTicket = CreateTicket(
                    new WfReqTask
                    {
                        Id = 11,
                        TicketId = 7,
                        TaskType = WfTaskType.access.ToString(),
                        TaskNumber = 1,
                        StateId = 60,
                        Title = "First access"
                    },
                    new WfReqTask
                    {
                        Id = 12,
                        TicketId = 7,
                        TaskType = WfTaskType.access.ToString(),
                        TaskNumber = 2,
                        StateId = 60,
                        Title = "Second access"
                    })
            };
            apiConn.FullTicket.Id = 7;
            WorkflowEmailBundleCollector collector = new();
            WfStateAction action = new()
            {
                Event = StateActionEvents.OnSet.ToString(),
                ActionType = StateActionTypes.SendEmail.ToString(),
                Scope = WfObjectScopes.RequestTask.ToString(),
                TaskType = WfTaskType.access.ToString(),
                ExternalParams = JsonSerializer.Serialize(new EmailActionParams
                {
                    NotificationIds = [7],
                    AttachedContent = EmailAttachedContent.RequestedConnections,
                    RequestTaskBundleMode = EmailRequestTaskBundleMode.SameTaskType
                })
            };
            WfReqTask firstTask = new() { Id = 11, TicketId = 7, TaskType = WfTaskType.access.ToString(), TaskNumber = 1, StateId = 60 };
            WfReqTask secondTask = new() { Id = 12, TicketId = 7, TaskType = WfTaskType.access.ToString(), TaskNumber = 2, StateId = 60 };
            collector.TryAdd(action, firstTask, null, null);
            collector.TryAdd(action, secondTask, null, null);
            WfHandler wfHandler = new()
            {
                userConfig = new SimulatedUserConfig(),
                ActTicket = apiConn.FullTicket
            };
            ActionHandler handler = new(apiConn, wfHandler) { EmailBundleCollector = collector };
            await handler.Init();

            // Both request tasks share one bundle key, so one email is composed for them. No mail server is
            // reachable in the test environment, so that single email fails to deliver and is reported.
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await handler.FlushEmailBundleCollector());

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.Queries.Count(query => query == NotificationQueries.getNotifications), Is.EqualTo(1));
                Assert.That(collector.PendingItems, Has.Count.EqualTo(2));
            });
        }

        [Test]
        public void BuildRequestTaskEmailBundle_RemovesDuplicateRequestTasks()
        {
            WorkflowEmailBundleCollector collector = new();
            WfStateAction action = new()
            {
                Id = 7,
                ExternalParams = "params"
            };
            WfReqTask firstTask = new() { Id = 11, TaskNumber = 1 };
            WfReqTask duplicateTask = new() { Id = 11, TaskNumber = 1 };
            WfReqTask secondTask = new() { Id = 12, TaskNumber = 2 };
            collector.TryAdd(action, firstTask, null, null);
            collector.TryAdd(action, duplicateTask, null, null);
            collector.TryAdd(action, secondTask, null, null);

            object?[] arguments = new List<object?> { collector.PendingItems }.ToArray();
            List<WfReqTask> bundledTasks = (List<WfReqTask>)GetPrivateStaticMethod("BuildRequestTaskEmailBundle").Invoke(null, arguments)!;

            Assert.Multiple(() =>
            {
                Assert.That(bundledTasks, Has.Count.EqualTo(2));
                Assert.That(bundledTasks.Select(task => task.Id), Is.EqualTo(new List<long> { 11, 12 }));
            });
        }

        [Test]
        public void WorkflowEmailBundleCollector_AddCopiesActionAndRequestTaskForStableBundleKey()
        {
            WorkflowEmailBundleCollector collector = new();
            WfStateAction action = new()
            {
                Id = 5,
                ExternalParams = "params"
            };
            WfReqTask requestTask = new()
            {
                Id = 11,
                TicketId = 7,
                TaskType = WfTaskType.access.ToString(),
                TaskNumber = 1,
                StateId = 60
            };

            collector.TryAdd(action, requestTask, new FwoOwner { Id = 3 }, "cn=group");
            string originalBundleKey = collector.PendingItems[0].BundleKey;
            action.ExternalParams = "changed";
            requestTask.TaskType = WfTaskType.rule_delete.ToString();
            requestTask.StateId = 99;

            Assert.Multiple(() =>
            {
                Assert.That(collector.PendingItems, Has.Count.EqualTo(1));
                Assert.That(collector.PendingItems[0].BundleKey, Is.EqualTo(originalBundleKey));
                Assert.That(collector.PendingItems[0].RequestTask.TaskType, Is.EqualTo(WfTaskType.access.ToString()));
                Assert.That(collector.PendingItems[0].Action.ExternalParams, Is.EqualTo("params"));
            });
        }

        [Test]
        public async Task FlushEmailBundleCollector_SendsSeparateEmailsForDifferentTaskTypes()
        {
            ActionHandlerTestApiConn apiConn = new()
            {
                Notifications =
                [
                    new()
                    {
                        Id = 7,
                        NotificationClient = NotificationClient.WfAction,
                        EmailSubject = "subject",
                        EmailBody = "body",
                        RecipientTo = EmailRecipientOption.Requester
                    }
                ],
                FullTicket = CreateTicket(
                    new WfReqTask
                    {
                        Id = 11,
                        TicketId = 7,
                        TaskType = WfTaskType.access.ToString(),
                        TaskNumber = 1,
                        StateId = 60,
                        Title = "Access task"
                    },
                    new WfReqTask
                    {
                        Id = 12,
                        TicketId = 7,
                        TaskType = WfTaskType.rule_delete.ToString(),
                        TaskNumber = 2,
                        StateId = 60,
                        Title = "Rule delete task"
                    })
            };
            apiConn.FullTicket.Id = 7;
            WorkflowEmailBundleCollector collector = new();
            WfStateAction action = new()
            {
                Event = StateActionEvents.OnSet.ToString(),
                ActionType = StateActionTypes.SendEmail.ToString(),
                Scope = WfObjectScopes.RequestTask.ToString(),
                ExternalParams = JsonSerializer.Serialize(new EmailActionParams
                {
                    NotificationIds = [7],
                    AttachedContent = EmailAttachedContent.RequestedConnections,
                    RequestTaskBundleMode = EmailRequestTaskBundleMode.SameTaskType
                })
            };
            collector.TryAdd(action, new WfReqTask { Id = 11, TicketId = 7, TaskType = WfTaskType.access.ToString(), TaskNumber = 1, StateId = 60 }, null, null);
            collector.TryAdd(action, new WfReqTask { Id = 12, TicketId = 7, TaskType = WfTaskType.rule_delete.ToString(), TaskNumber = 2, StateId = 60 }, null, null);
            WfHandler wfHandler = new()
            {
                userConfig = new SimulatedUserConfig(),
                ActTicket = apiConn.FullTicket
            };
            ActionHandler handler = new(apiConn, wfHandler) { EmailBundleCollector = collector };
            await handler.Init();

            // No mail server is reachable in the test environment, so both emails are composed but fail to
            // deliver. The flush has to report that instead of discarding them.
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await handler.FlushEmailBundleCollector());

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.Queries.Count(query => query == NotificationQueries.getNotifications), Is.EqualTo(2));
                Assert.That(collector.PendingItems, Has.Count.EqualTo(2));
            });
        }

        [Test]
        public void IsActionInCurrentPhase_AllowsEmptyOrMatchingPhaseOnly()
        {
            ActionHandler handler = new(new ActionHandlerTestApiConn(), new WfHandler { Phase = WorkflowPhases.request });

            bool emptyPhase = (bool)GetPrivateMethod("IsActionInCurrentPhase").Invoke(handler, [new WfStateAction { Phase = "" }])!;
            bool matchingPhase = (bool)GetPrivateMethod("IsActionInCurrentPhase").Invoke(handler, [new WfStateAction { Phase = WorkflowPhases.request.ToString() }])!;
            bool otherPhase = (bool)GetPrivateMethod("IsActionInCurrentPhase").Invoke(handler, [new WfStateAction { Phase = WorkflowPhases.planning.ToString() }])!;

            Assert.Multiple(() =>
            {
                Assert.That(emptyPhase, Is.True);
                Assert.That(matchingPhase, Is.True);
                Assert.That(otherPhase, Is.False);
            });
        }

        [Test]
        public async Task PerformActionById_ReturnsFalseWhenActionIsNotOffered()
        {
            ActionHandlerTestApiConn apiConn = new()
            {
                States =
                [
                    new WfState
                    {
                        Id = 1,
                        Actions =
                        [
                            new WfStateActionDataHelper
                            {
                                Action = new WfStateAction
                                {
                                    Id = 5,
                                    Event = StateActionEvents.OfferButton.ToString(),
                                    ActionType = StateActionTypes.SetAlert.ToString(),
                                    Scope = WfObjectScopes.Ticket.ToString()
                                }
                            }
                        ]
                    }
                ]
            };
            ActionHandler handler = new(apiConn, new WfHandler());
            await handler.Init();
            WfTicket ticket = new() { StateId = 1 };

            bool result = await handler.PerformActionById(6, ticket, WfObjectScopes.Ticket);

            Assert.That(result, Is.False);
        }

        [Test]
        public async Task PerformActionById_ExecutesOfferedAction()
        {
            ActionHandlerTestApiConn apiConn = new()
            {
                States =
                [
                    new WfState
                    {
                        Id = 1,
                        Actions =
                        [
                            new WfStateActionDataHelper
                            {
                                Action = new WfStateAction
                                {
                                    Id = 5,
                                    Event = StateActionEvents.OfferButton.ToString(),
                                    ActionType = StateActionTypes.SetAlert.ToString(),
                                    Scope = WfObjectScopes.Ticket.ToString(),
                                    ExternalParams = "alert"
                                }
                            }
                        ]
                    }
                ]
            };
            ActionHandler handler = new(apiConn, new WfHandler());
            await handler.Init();
            WfTicket ticket = new() { StateId = 1 };

            bool result = await handler.PerformActionById(5, ticket, WfObjectScopes.Ticket);

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.True);
                Assert.That(apiConn.Queries.Count(query => query == MonitorQueries.addAlert), Is.EqualTo(1));
            });
        }

        [Test]
        public async Task PerformAction_AutoPromoteSkipsUnknownTargetState()
        {
            ActionHandlerTestApiConn apiConn = new()
            {
                States = [new WfState { Id = 1 }]
            };
            ActionHandler handler = new(apiConn, new WfHandler());
            await handler.Init();
            WfTicket ticket = new() { StateId = 1 };
            WfStateAction action = new()
            {
                ActionType = StateActionTypes.AutoPromote.ToString(),
                ExternalParams = "99"
            };

            await handler.PerformAction(action, ticket, WfObjectScopes.Ticket);

            Assert.That(ticket.StateId, Is.EqualTo(1));
        }

        [Test]
        public async Task PerformAction_IgnoresUnknownActionType()
        {
            ActionHandlerTestApiConn apiConn = new();
            ActionHandler handler = new(apiConn, new WfHandler());

            await handler.PerformAction(new WfStateAction { ActionType = "UnknownAction" }, new WfTicket(), WfObjectScopes.Ticket);

            Assert.That(apiConn.Queries, Is.Empty);
        }

        [Test]
        public async Task GetAutoPromoteDecision_ReturnsConfiguredFixedState()
        {
            ActionHandler handler = new(new ActionHandlerTestApiConn(), new WfHandler());

            object[] arguments = ["5", new WfTicket(), WfObjectScopes.Ticket];
            Task<AutoPromoteDecision> task = (Task<AutoPromoteDecision>)GetPrivateMethod("GetAutoPromoteDecision").Invoke(handler, arguments)!;
            AutoPromoteDecision decision = await task;

            Assert.That(decision.ToStateId, Is.EqualTo(5));
        }

        [Test]
        public async Task GetAutoPromoteDecision_MapsAutomaticSentinelToFallback()
        {
            ActionHandler handler = new(new ActionHandlerTestApiConn(), new WfHandler());

            object[] arguments = [WfStateAction.AutomaticStateId.ToString(), new WfTicket(), WfObjectScopes.Ticket];
            Task<AutoPromoteDecision> task = (Task<AutoPromoteDecision>)GetPrivateMethod("GetAutoPromoteDecision").Invoke(handler, arguments)!;
            AutoPromoteDecision decision = await task;

            Assert.That(decision.ToStateId, Is.Null);
        }

        [Test]
        public async Task GetAutoPromoteDecision_ThrowsForInvalidExternalParams()
        {
            ActionHandler handler = new(new ActionHandlerTestApiConn(), new WfHandler());

            Task<AutoPromoteDecision> task = (Task<AutoPromoteDecision>)GetPrivateMethod("GetAutoPromoteDecision").Invoke(handler, ["{invalid", new WfTicket(), WfObjectScopes.Ticket])!;

            await Assert.ThrowsAsync<JsonException>(async () => await task);
        }

        [Test]
        public async Task EvaluateConditionalAutoPromote_ReturnsFalseForUnsupportedAction()
        {
            ActionHandler handler = new(new ActionHandlerTestApiConn(), new WfHandler());
            ConditionalAutoPromoteParams conditionalParams = new()
            {
                ToBeCalled = (ToBeCalled)999
            };

            Task<ConditionalCheckResult> task = (Task<ConditionalCheckResult>)GetPrivateMethod("EvaluateConditionalAutoPromote").Invoke(handler, [conditionalParams, new WfTicket(), WfObjectScopes.Ticket])!;
            ConditionalCheckResult result = await task;

            Assert.That(result.Passed, Is.False);
        }

        private static readonly int[] kConditionalPolicyIds = [5, 7, 9];
        private static readonly long[] kTask31 = [31];
        private static readonly string[] kCheckReasons = ["reason"];
        private static readonly string[] kNoCheckReasons = [];
        private static readonly long[] kTasks42To44 = [42, 43, 44];
        private static readonly long[] kTasks41To43 = [41, 42, 43];
        private static readonly long[] kTasks48And49 = [48, 49];

        [Test]
        public async Task CheckRequestTaskCompliance_UsesPoliciesOfConditionalAutoPromoteActions()
        {
            ActionHandlerTestPolicyChecker policyChecker = new() { Result = false };
            ActionHandler handler = new(new ActionHandlerTestApiConn(), new WfHandler(), null, true, policyChecker);
            List<WfState> states =
            [
                new WfState
                {
                    Id = 1,
                    Actions =
                    [
                        AutoPromoteAction("{\"to_be_called\":\"PolicyCheck\",\"policy_ids\":[5,7],\"if_compliant_state\":2,\"if_not_compliant_state\":3}"),
                        AutoPromoteAction("{\"to_state_id\":3}")
                    ]
                },
                new WfState
                {
                    Id = 2,
                    Actions = [AutoPromoteAction("{\"to_be_called\":\"PolicyCheck\",\"policy_ids\":[7,9]}")]
                }
            ];
            await handler.Init(states);
            WfTicket ticket = CreateTicket(CreateEligibleTask(31), new WfReqTask { Id = 32, TaskType = WfTaskType.generic.ToString() });

            IReadOnlyDictionary<long, RequestTaskComplianceResult>? results = await handler.CheckRequestTaskCompliance(ticket);

            Assert.Multiple(() =>
            {
                Assert.That(handler.GetConditionalPolicyCheckIds(), Is.EquivalentTo(kConditionalPolicyIds));
                Assert.That(policyChecker.PolicyIds, Is.EquivalentTo(kConditionalPolicyIds));
                Assert.That(policyChecker.RequestTaskIds, Is.EqualTo(kTask31));
                Assert.That(results, Is.Not.Null);
                Assert.That(results![31].Reasons, Is.EqualTo(kCheckReasons));
            });
        }

        [Test]
        public async Task CheckRequestTaskCompliance_ReturnsNullWithoutConditionalPolicyCheck()
        {
            ActionHandlerTestPolicyChecker policyChecker = new() { Result = true };
            ActionHandler handler = new(new ActionHandlerTestApiConn(), new WfHandler(), null, true, policyChecker);
            List<WfState> states = [new WfState { Id = 1, Actions = [AutoPromoteAction("{\"to_state_id\":3}")] }];
            await handler.Init(states);

            IReadOnlyDictionary<long, RequestTaskComplianceResult>? results = await handler.CheckRequestTaskCompliance(CreateTicket(CreateEligibleTask(33)));

            Assert.Multiple(() =>
            {
                Assert.That(results, Is.Null);
                Assert.That(policyChecker.RequestTaskIds, Is.Null);
            });
        }

        [Test]
        public async Task CheckRequestTaskCompliance_ChecksOnlyTasksWithoutStoredPositiveResult()
        {
            ActionHandlerTestPolicyChecker policyChecker = new() { Result = false };
            ActionHandler handler = await CreateComplianceHandler(policyChecker);
            WfReqTask storedOk = CreateEligibleTask(41);
            storedOk.SetAddInfo(AdditionalInfoKeys.ComplianceOk, "true");
            WfReqTask storedNotOk = CreateEligibleTask(42);
            storedNotOk.SetAddInfo(AdditionalInfoKeys.ComplianceOk, "false");
            WfReqTask groupTask = new() { Id = 44, TaskType = WfTaskType.group_create.ToString() };
            WfTicket ticket = CreateTicket(storedOk, storedNotOk, CreateEligibleTask(43), groupTask);

            IReadOnlyDictionary<long, RequestTaskComplianceResult>? results = await handler.CheckRequestTaskCompliance(ticket);

            Assert.Multiple(() =>
            {
                Assert.That(policyChecker.RequestTaskIds, Is.EqualTo(kTasks42To44));
                Assert.That(results!.Keys, Is.EquivalentTo(kTasks41To43));
                Assert.That(results[41].IsCompliant, Is.True);
                Assert.That(results[42].Reasons, Is.EqualTo(kCheckReasons));
            });
        }

        [Test]
        public async Task CheckRequestTaskCompliance_WithoutTasksToCheckRunsNoCheck()
        {
            ActionHandlerTestPolicyChecker policyChecker = new() { Result = false };
            ActionHandler handler = await CreateComplianceHandler(policyChecker);
            WfReqTask storedOk = CreateEligibleTask(45);
            storedOk.SetAddInfo(AdditionalInfoKeys.ComplianceOk, "true");

            IReadOnlyDictionary<long, RequestTaskComplianceResult>? results = await handler.CheckRequestTaskCompliance(CreateTicket(storedOk));

            Assert.Multiple(() =>
            {
                Assert.That(policyChecker.RequestTaskIds, Is.Null);
                Assert.That(results![45].IsCompliant, Is.True);
            });
        }

        [Test]
        public async Task CheckRequestTaskCompliance_KeepsTheLastResultUntilTheCheckedContentChanges()
        {
            FixedResultPolicyChecker policyChecker = new(new Dictionary<long, RequestTaskComplianceResult> { [46] = new(46, false, kCheckReasons) });
            ActionHandler handler = await CreateComplianceHandler(policyChecker);
            WfReqTask task = CreateEligibleTask(46);
            WfTicket ticket = CreateTicket(task);

            await handler.CheckRequestTaskCompliance(ticket);
            bool? matchesBeforeChange = handler.MatchesLastComplianceCheck(ticket);
            await handler.CheckRequestTaskCompliance(ticket);
            task.Elements.Single(element => element.Field == ElemFieldType.service.ToString()).Port = 8443;
            bool? matchesAfterChange = handler.MatchesLastComplianceCheck(ticket);
            await handler.CheckRequestTaskCompliance(ticket);

            Assert.Multiple(() =>
            {
                Assert.That(matchesBeforeChange, Is.True);
                Assert.That(matchesAfterChange, Is.False);
                Assert.That(policyChecker.CheckCount, Is.EqualTo(2));
            });
        }

        [Test]
        public async Task MatchesLastComplianceCheck_IsNullBeforeTheFirstCheck()
        {
            ActionHandler handler = await CreateComplianceHandler(new ActionHandlerTestPolicyChecker());

            Assert.That(handler.MatchesLastComplianceCheck(CreateTicket(CreateEligibleTask(47))), Is.Null);
        }

        [Test]
        public async Task CheckRequestTaskCompliance_RecheckAllChecksStoredResultsAndStoresOnlyChanges()
        {
            ActionHandlerTestPolicyChecker policyChecker = new() { Result = false };
            WfHandler wfHandler = new();
            ActionHandler handler = await CreateComplianceHandler(policyChecker, wfHandler);
            WfReqTask storedOk = CreateEligibleTask(48);
            storedOk.SetAddInfo(AdditionalInfoKeys.ComplianceOk, "true");
            WfReqTask storedNotOk = CreateEligibleTask(49);
            storedNotOk.SetAddInfo(AdditionalInfoKeys.ComplianceOk, "false");
            string storedNotOkInfo = storedNotOk.AdditionalInfo!;
            wfHandler.ActReqTask = new WfReqTask(storedOk);

            await handler.CheckRequestTaskCompliance(CreateTicket(storedOk, storedNotOk), recheckAll: true, storeResults: true);

            Assert.Multiple(() =>
            {
                Assert.That(policyChecker.RequestTaskIds, Is.EqualTo(kTasks48And49));
                Assert.That(RequestTaskCompliance.StoredResult(storedOk), Is.False);
                Assert.That(RequestTaskCompliance.StoredResult(wfHandler.ActReqTask), Is.False);
                Assert.That(storedNotOk.AdditionalInfo, Is.EqualTo(storedNotOkInfo));
            });
        }

        [Test]
        public async Task CheckRequestTaskCompliance_StoresNothingByDefault()
        {
            ActionHandler handler = await CreateComplianceHandler(new ActionHandlerTestPolicyChecker { Result = true });
            WfReqTask task = CreateEligibleTask(50);

            await handler.CheckRequestTaskCompliance(CreateTicket(task));

            Assert.That(RequestTaskCompliance.StoredResult(task), Is.Null);
        }

        [Test]
        public async Task CheckRequestTaskCompliance_ReturnsNullIfTheCheckFails()
        {
            ActionHandler handler = await CreateComplianceHandler(new ActionHandlerTestPolicyChecker { ThrowOnCheck = true });

            IReadOnlyDictionary<long, RequestTaskComplianceResult>? results = await handler.CheckRequestTaskCompliance(CreateTicket(CreateEligibleTask(51)));

            Assert.That(results, Is.Null);
        }

        [TestCase(true, null)]
        [TestCase(false, true)]
        public async Task CheckRequestTaskCompliance_FailedCheckRemovesStoredResultsOnlyWhenStoring(bool storeResults, bool? expectedStoredResult)
        {
            WfHandler wfHandler = new();
            ActionHandler handler = await CreateComplianceHandler(new ActionHandlerTestPolicyChecker { ThrowOnCheck = true }, wfHandler);
            WfReqTask task = CreateEligibleTask(56);
            task.SetAddInfo(AdditionalInfoKeys.ComplianceOk, "true");
            wfHandler.ActReqTask = new WfReqTask(task);

            IReadOnlyDictionary<long, RequestTaskComplianceResult>? results = await handler.CheckRequestTaskCompliance(CreateTicket(task), recheckAll: true, storeResults);

            Assert.Multiple(() =>
            {
                Assert.That(results, Is.Null);
                Assert.That(RequestTaskCompliance.StoredResult(task), Is.EqualTo(expectedStoredResult));
                Assert.That(RequestTaskCompliance.StoredResult(wfHandler.ActReqTask), Is.EqualTo(expectedStoredResult));
            });
        }

        [Test]
        public async Task PerformAction_AutoPromoteConditionalPolicyCheck_StoresResultPerAccessTask()
        {
            ActionHandlerTestPolicyChecker policyChecker = new() { Result = false };
            WfStateAction action = ConditionalPolicyCheck("[5]");
            ActionHandler handler = await CreateAutoPromoteHandler(policyChecker, action);
            WfReqTask accessTask = CreateEligibleRequestTask(52);
            WfReqTask groupTask = new() { Id = 53, TaskType = WfTaskType.group_create.ToString() };
            WfTicket ticket = CreateTicket(accessTask, groupTask);

            await handler.PerformAction(action, ticket, WfObjectScopes.Ticket);

            Assert.Multiple(() =>
            {
                Assert.That(ticket.StateId, Is.EqualTo(3));
                Assert.That(RequestTaskCompliance.StoredResult(accessTask), Is.False);
                Assert.That(RequestTaskCompliance.StoredResult(groupTask), Is.Null);
            });
        }

        [Test]
        public async Task PerformAction_AutoPromoteConditionalPolicyCheck_DoesNotStoreResultOfASubsetOfThePolicies()
        {
            ActionHandlerTestPolicyChecker policyChecker = new() { Result = true };
            WfStateAction action = ConditionalPolicyCheck("[5]");
            ActionHandler handler = await CreateAutoPromoteHandler(policyChecker, action, ConditionalPolicyCheck("[7]"));
            WfTicket ticket = CreateTicket(CreateEligibleRequestTask(54));

            await handler.PerformAction(action, ticket, WfObjectScopes.Ticket);

            Assert.Multiple(() =>
            {
                Assert.That(ticket.StateId, Is.EqualTo(2));
                Assert.That(RequestTaskCompliance.StoredResult(ticket.Tasks[0]), Is.Null);
            });
        }

        [Test]
        public async Task PerformAction_AutoPromoteConditionalPolicyCheck_UsesOverallCheckWithoutPerTaskResults()
        {
            BoolOnlyTestPolicyChecker policyChecker = new() { Result = false };
            WfStateAction action = ConditionalPolicyCheck("[5]");
            ActionHandler handler = await CreateAutoPromoteHandler(policyChecker, action);
            WfTicket ticket = CreateTicket(CreateEligibleRequestTask(55));

            await handler.PerformAction(action, ticket, WfObjectScopes.Ticket);

            Assert.Multiple(() =>
            {
                Assert.That(policyChecker.CheckCount, Is.EqualTo(1));
                Assert.That(ticket.StateId, Is.EqualTo(3));
                Assert.That(RequestTaskCompliance.StoredResult(ticket.Tasks[0]), Is.Null);
            });
        }

        private static async Task<ActionHandler> CreateComplianceHandler(IRequestedRulePolicyChecker policyChecker, WfHandler? wfHandler = null)
        {
            ActionHandler handler = new(new ActionHandlerTestApiConn(), wfHandler ?? new WfHandler(), null, true, policyChecker);
            List<WfState> states = [new WfState { Id = 1, Actions = [AutoPromoteAction("{\"to_be_called\":\"PolicyCheck\",\"policy_ids\":[5]}")] }];
            await handler.Init(states);
            return handler;
        }

        /// <summary>Creates a handler whose workflow has states 1 to 3, state 1 with the given conditional policy check actions.</summary>
        private static async Task<ActionHandler> CreateAutoPromoteHandler(IRequestedRulePolicyChecker policyChecker, params WfStateAction[] stateActions)
        {
            ActionHandlerTestApiConn apiConn = new();
            WfHandler wfHandler = new(UserConfig.ForTextOnly(new SimulatedGlobalConfig(), false), apiConn, WorkflowPhases.request, null, policyChecker);
            ActionHandler handler = new(apiConn, wfHandler, null, true);
            SetAllMatrices(wfHandler);
            List<WfState> states =
            [
                new WfState { Id = 1, Actions = [.. stateActions.Select(stateAction => new WfStateActionDataHelper { Action = stateAction })] },
                new WfState { Id = 2 },
                new WfState { Id = 3 }
            ];
            await handler.Init(states);
            return handler;
        }

        private static WfStateAction ConditionalPolicyCheck(string policyIds)
        {
            return new WfStateAction
            {
                ActionType = StateActionTypes.AutoPromote.ToString(),
                ExternalParams = $"{{\"to_be_called\":\"PolicyCheck\",\"policy_ids\":{policyIds},\"if_compliant_state\":2,\"if_not_compliant_state\":3}}"
            };
        }

        /// <summary>A checker that only implements the overall check and relies on the default per-task check.</summary>
        private sealed class BoolOnlyTestPolicyChecker : IRequestedRulePolicyChecker
        {
            public bool Result { get; set; }
            public int CheckCount { get; private set; }

            public Task<bool> AreRequestTasksCompliant(IEnumerable<int> policyIds, IEnumerable<WfReqTask> requestTasks)
            {
                CheckCount++;
                return Task.FromResult(Result);
            }
        }

        private static WfStateActionDataHelper AutoPromoteAction(string externalParams)
        {
            return new WfStateActionDataHelper
            {
                Action = new WfStateAction
                {
                    ActionType = StateActionTypes.AutoPromote.ToString(),
                    ExternalParams = externalParams
                }
            };
        }

        private static WfReqTask CreateEligibleTask(long id)
        {
            return new WfReqTask
            {
                Id = id,
                TaskType = WfTaskType.access.ToString(),
                Elements =
                [
                    new WfReqElement { Field = ElemFieldType.source.ToString(), IpString = "10.0.0.1/32" },
                    new WfReqElement { Field = ElemFieldType.destination.ToString(), IpString = "10.0.1.1/32" },
                    new WfReqElement { Field = ElemFieldType.service.ToString(), Port = 443, ProtoId = 6 }
                ]
            };
        }

        [Test]
        public async Task ExecutePolicyCheck_ReturnsFalseWhenNoCallingTicketExists()
        {
            ActionHandlerTestPolicyChecker policyChecker = new() { Result = true };
            ActionHandler handler = new(new ActionHandlerTestApiConn(), new WfHandler(), null, true, policyChecker);

            Task<bool> task = (Task<bool>)GetPrivateMethod("ExecutePolicyCheck").Invoke(handler, [new List<int> { 5 }, "policy_check", new WfTicket(), WfObjectScopes.None])!;
            bool result = await task;

            Assert.Multiple(() =>
            {
                Assert.That(result, Is.False);
                Assert.That(policyChecker.RequestTaskIds, Is.Null);
            });
        }

        [Test]
        public async Task ExecutePolicyCheck_ReturnsFalseWhenCallingTicketHasNoEligibleTasks()
        {
            ActionHandler handler = new(new ActionHandlerTestApiConn(), new WfHandler(), null, true,
                new ActionHandlerTestPolicyChecker { Result = true });
            WfTicket ticket = CreateTicket(new WfReqTask
            {
                Id = 23,
                Elements = [new WfReqElement
                {
                    Field = ElemFieldType.source.ToString(),
                    IpString = "10.0.0.1/32"
                }]
            });

            Task<bool> task = (Task<bool>)GetPrivateMethod("ExecutePolicyCheck").Invoke(handler,
                [new List<int> { 5 }, "policy_check", ticket, WfObjectScopes.Ticket])!;
            bool result = await task;

            Assert.That(result, Is.False);
        }

        [Test]
        public async Task ExecutePolicyCheck_ReturnsTrueForDeleteOnlyTicket()
        {
            ActionHandler handler = new(new ActionHandlerTestApiConn(), new WfHandler(), null, true);
            WfTicket ticket = CreateTicket(new WfReqTask
            {
                Id = 24,
                RequestAction = nameof(RequestAction.delete),
                Elements = [new WfReqElement
                {
                    Field = ElemFieldType.rule.ToString(),
                    RequestAction = nameof(RequestAction.delete),
                    RuleUid = "rule-24"
                }]
            });

            Task<bool> task = (Task<bool>)GetPrivateMethod("ExecutePolicyCheck").Invoke(handler,
                [new List<int> { 5 }, "policy_check", ticket, WfObjectScopes.Ticket])!;
            bool result = await task;

            Assert.That(result, Is.True);
        }

        [Test]
        public async Task ExecutePolicyCheck_ReturnsTrueForGroupOnlyTicket()
        {
            ActionHandler handler = new(new ActionHandlerTestApiConn(), new WfHandler(), null, true);
            WfTicket ticket = CreateTicket(new WfReqTask
            {
                Id = 25,
                TaskType = WfTaskType.group_create.ToString(),
                Elements = [new WfReqElement
                {
                    Field = ElemFieldType.source.ToString(),
                    IpString = "10.0.0.1/32"
                }]
            });

            Task<bool> task = (Task<bool>)GetPrivateMethod("ExecutePolicyCheck").Invoke(handler,
                [new List<int> { 5 }, "policy_check", ticket, WfObjectScopes.Ticket])!;
            bool result = await task;

            Assert.That(result, Is.True);
        }

        [TestCase(WfTaskType.object_create)]
        [TestCase(WfTaskType.object_modify)]
        public async Task ExecutePolicyCheck_ReturnsTrueForObjectOnlyTicket(WfTaskType taskType)
        {
            ActionHandler handler = new(new ActionHandlerTestApiConn(), new WfHandler(), null, true);
            WfTicket ticket = CreateTicket(new WfReqTask
            {
                Id = 26,
                TaskType = taskType.ToString(),
                Elements = [new WfReqElement
                {
                    Field = ElemFieldType.source.ToString(),
                    RequestAction = RequestAction.create.ToString(),
                    IpString = "10.0.0.1/32"
                }]
            });
            List<object?> arguments = [new List<int> { 5 }, "policy_check", ticket, WfObjectScopes.Ticket];

            Task<bool> task = (Task<bool>)GetPrivateMethod("ExecutePolicyCheck").Invoke(handler, arguments.ToArray())!;
            bool result = await task;

            Assert.That(result, Is.True);
        }

        [Test]
        public async Task ExecutePolicyCheck_ReturnsFalseWhenPolicyCheckerThrows()
        {
            ActionHandlerTestPolicyChecker policyChecker = new()
            {
                ThrowOnCheck = true
            };
            ActionHandler handler = new(new ActionHandlerTestApiConn(), new WfHandler(), null, true, policyChecker);
            WfTicket ticket = CreateTicket(CreateEligibleRequestTask(18));

            Task<bool> task = (Task<bool>)GetPrivateMethod("ExecutePolicyCheck").Invoke(handler, [new List<int> { 5 }, "policy_check", ticket, WfObjectScopes.Ticket])!;
            bool result = await task;

            Assert.That(result, Is.False);
        }

        [Test]
        public async Task ExecutePolicyCheck_InitializesPolicyCheckerFromRegisteredFactory()
        {
            ActionHandlerTestApiConn apiConn = new();
            SimulatedGlobalConfig globalConfig = new() { ComplianceCheckRelevantManagements = "1" };
            WfHandler wfHandler = new((_, _, _, _) => { }, UserConfig.ForTextOnly(globalConfig, false),
                new System.Security.Claims.ClaimsPrincipal(), apiConn, new MiddlewareClient("http://localhost/"), WorkflowPhases.request);
            ActionHandler handler = new(apiConn, wfHandler, null, true);
            ActionHandlerTestPolicyCheckerFactory factory = new();
            IServiceProvider? originalServices = FWO.Services.ServiceProvider.Services;
            FWO.Services.ServiceProvider.Services = new ServiceCollection()
                .AddSingleton<IRequestedRulePolicyCheckerFactory>(factory)
                .BuildServiceProvider();

            try
            {
                WfTicket ticket = CreateTicket(CreateEligibleRequestTask(21));
                Task<bool> task = (Task<bool>)GetPrivateMethod("ExecutePolicyCheck").Invoke(handler,
                    [new List<int> { 5 }, "policy_check", ticket, WfObjectScopes.Ticket])!;
                bool result = await task;

                Assert.Multiple(() =>
                {
                    Assert.That(result, Is.True);
                    Assert.That(factory.CreateCount, Is.EqualTo(1));
                    Assert.That(factory.Checker.PolicyIds, Is.EqualTo(new List<int> { 5 }));
                    Assert.That(factory.Checker.RequestTaskIds, Is.EqualTo(new List<long> { 21 }));
                });
            }
            finally
            {
                FWO.Services.ServiceProvider.Services = originalServices;
            }
        }

        [Test]
        public async Task ExecutePolicyCheck_ReturnsFalseWhenNoPolicyCheckerFactoryIsRegistered()
        {
            ActionHandlerTestApiConn apiConn = new();
            WfHandler wfHandler = new(UserConfig.ForTextOnly(new SimulatedGlobalConfig(), false), apiConn,
                WorkflowPhases.request, null);
            ActionHandler handler = new(apiConn, wfHandler, null, true);
            IServiceProvider? originalServices = FWO.Services.ServiceProvider.Services;
            FWO.Services.ServiceProvider.Services = new ServiceCollection().BuildServiceProvider();

            try
            {
                WfTicket ticket = CreateTicket(CreateEligibleRequestTask(22));
                Task<bool> task = (Task<bool>)GetPrivateMethod("ExecutePolicyCheck").Invoke(handler,
                    [new List<int> { 5 }, "policy_check", ticket, WfObjectScopes.Ticket])!;
                bool result = await task;

                Assert.That(result, Is.False);
            }
            finally
            {
                FWO.Services.ServiceProvider.Services = originalServices;
            }
        }

        [Test]
        public async Task GetCallingTicket_UsesActiveTicketBeforeScopedFallbacks()
        {
            WfTicket activeTicket = CreateTicket(CreateEligibleRequestTask(18));
            WfReqTask scopedTask = CreateEligibleRequestTask(19);
            ActionHandler handler = new(new ActionHandlerTestApiConn(), new WfHandler { ActTicket = activeTicket });

            Task<WfTicket?> ticketTask = (Task<WfTicket?>)GetPrivateMethod("GetCallingTicket").Invoke(handler, [scopedTask, WfObjectScopes.RequestTask])!;
            WfTicket? ticket = await ticketTask;

            Assert.That(ticket, Is.SameAs(activeTicket));
        }

        [Test]
        public async Task GetCallingTicket_UsesActiveRequestTaskForImplementationAndApprovalScopes()
        {
            WfReqTask activeRequestTask = CreateEligibleRequestTask(20);
            ActionHandler handler = new(new ActionHandlerTestApiConn(), new WfHandler { ActReqTask = activeRequestTask });

            Task<WfTicket?> implementationTicketTask = (Task<WfTicket?>)GetPrivateMethod("GetCallingTicket").Invoke(handler, [new WfImplTask { Id = 1 }, WfObjectScopes.ImplementationTask])!;
            Task<WfTicket?> approvalTicketTask = (Task<WfTicket?>)GetPrivateMethod("GetCallingTicket").Invoke(handler, [new WfApproval { Id = 1 }, WfObjectScopes.Approval])!;
            WfTicket? implementationTicket = await implementationTicketTask;
            WfTicket? approvalTicket = await approvalTicketTask;

            Assert.Multiple(() =>
            {
                Assert.That(implementationTicket?.Tasks.Single(), Is.SameAs(activeRequestTask));
                Assert.That(approvalTicket?.Tasks.Single(), Is.SameAs(activeRequestTask));
            });
        }

        [Test]
        public async Task GetCallingTicket_LoadsFullTicketForScopedRequestTask()
        {
            ActionHandlerTestApiConn apiConn = new()
            {
                FullTicket = CreateTicket(CreateEligibleRequestTask(30), new WfReqTask { Id = 31, TaskType = WfTaskType.group_modify.ToString() })
            };
            apiConn.FullTicket.Id = 42;
            WfReqTask scopedTask = CreateEligibleRequestTask(30);
            scopedTask.TicketId = 42;
            ActionHandler handler = new(apiConn, new WfHandler());

            Task<WfTicket?> ticketTask = (Task<WfTicket?>)GetPrivateMethod("GetCallingTicket").Invoke(handler, [scopedTask, WfObjectScopes.RequestTask])!;
            WfTicket? ticket = await ticketTask;

            Assert.That(ticket, Is.SameAs(apiConn.FullTicket));
            Assert.That(ticket!.Tasks, Has.Count.EqualTo(2));
            Assert.That(apiConn.Queries, Has.Member(RequestQueries.getTicketById));
        }

        [Test]
        public async Task GetCallingTicket_FallsBackToScopedTaskWhenFullTicketCannotBeLoaded()
        {
            ActionHandlerTestApiConn apiConn = new() { ThrowOnGetTicketById = true };
            WfReqTask scopedTask = CreateEligibleRequestTask(32);
            scopedTask.TicketId = 42;
            ActionHandler handler = new(apiConn, new WfHandler());

            Task<WfTicket?> ticketTask = (Task<WfTicket?>)GetPrivateMethod("GetCallingTicket").Invoke(handler, [scopedTask, WfObjectScopes.RequestTask])!;
            WfTicket? ticket = await ticketTask;

            Assert.That(ticket?.Tasks, Has.Count.EqualTo(1));
            Assert.That(ticket?.Tasks.Single(), Is.SameAs(scopedTask));
        }

        [Test]
        public async Task PerformAction_AutoPromoteConditionalPolicyCheckConfigured_PromotesToOkState()
        {
            ActionHandlerTestApiConn apiConn = new();
            apiConn.States =
            [
                new WfState { Id = 1 },
                new WfState { Id = 2 },
                new WfState { Id = 3 }
            ];
            SimulatedGlobalConfig globalConfig = new() { ComplianceCheckRelevantManagements = "1" };
            ActionHandlerTestPolicyChecker policyChecker = new() { Result = true };
            WfHandler wfHandler = new((_, _, _, _) => { }, UserConfig.ForTextOnly(globalConfig, false), new System.Security.Claims.ClaimsPrincipal(), apiConn, new MiddlewareClient("http://localhost/"), WorkflowPhases.request, policyChecker);
            SetAllMatrices(wfHandler);
            ActionHandler handler = new(apiConn, wfHandler, null, true);
            await handler.Init();
            WfTicket ticket = CreateTicket(CreateEligibleRequestTask(11));
            WfStateAction action = new()
            {
                ActionType = StateActionTypes.AutoPromote.ToString(),
                ExternalParams = "{\"to_be_called\":\"PolicyCheck\",\"policy_ids\":[5,9],\"if_compliant_state\":2,\"if_not_compliant_state\":3}"
            };

            await handler.PerformAction(action, ticket, WfObjectScopes.Ticket);

            Assert.That(ticket.StateId, Is.EqualTo(2));
            Assert.That(policyChecker.PolicyIds, Is.EqualTo(new List<int> { 5, 9 }));
            Assert.That(policyChecker.RequestTaskIds, Is.EqualTo(new List<long> { 11 }));
        }

        [Test]
        public async Task PerformAction_AutoPromoteConditionalPolicyCheckMissing_PromotesToNotOkState()
        {
            ActionHandlerTestApiConn apiConn = new();
            apiConn.States =
            [
                new WfState { Id = 1 },
                new WfState { Id = 2 },
                new WfState { Id = 3 }
            ];
            SimulatedGlobalConfig globalConfig = new() { ComplianceCheckRelevantManagements = "1" };
            ActionHandlerTestPolicyChecker policyChecker = new() { Result = false };
            WfHandler wfHandler = new((_, _, _, _) => { }, UserConfig.ForTextOnly(globalConfig, false), new System.Security.Claims.ClaimsPrincipal(), apiConn, new MiddlewareClient("http://localhost/"), WorkflowPhases.request, policyChecker);
            SetAllMatrices(wfHandler);
            ActionHandler handler = new(apiConn, wfHandler, null, true);
            await handler.Init();
            WfTicket ticket = CreateTicket(CreateEligibleRequestTask(12));
            WfStateAction action = new()
            {
                ActionType = StateActionTypes.AutoPromote.ToString(),
                ExternalParams = "{\"to_be_called\":\"PolicyCheck\",\"policy_ids\":[9],\"check_result_label\":\"policy_check\",\"if_compliant_state\":2,\"if_not_compliant_state\":3}"
            };

            await handler.PerformAction(action, ticket, WfObjectScopes.Ticket);

            Assert.That(ticket.StateId, Is.EqualTo(3));
            Assert.That(ticket.Tasks[0].GetAddInfoValue("policy_check"), Is.EqualTo("false"));
            Assert.That(policyChecker.RequestTaskIds, Is.EqualTo(new List<long> { 12 }));
        }

        [Test]
        public async Task PerformAction_AutoPromoteConditionalPolicyCheckWithLabel_PersistsTrueResult()
        {
            ActionHandlerTestApiConn apiConn = new();
            apiConn.States = [new WfState { Id = 1 }, new WfState { Id = 2 }, new WfState { Id = 3 }];
            SimulatedGlobalConfig globalConfig = new() { ComplianceCheckRelevantManagements = "1" };
            WfHandler wfHandler = new((_, _, _, _) => { }, UserConfig.ForTextOnly(globalConfig, false), new System.Security.Claims.ClaimsPrincipal(), apiConn, new MiddlewareClient("http://localhost/"), WorkflowPhases.request, new ActionHandlerTestPolicyChecker() { Result = true });
            SetAllMatrices(wfHandler);
            ActionHandler handler = new(apiConn, wfHandler, null, true);
            await handler.Init();
            WfTicket ticket = CreateTicket(CreateEligibleRequestTask(13));
            WfStateAction action = new()
            {
                ActionType = StateActionTypes.AutoPromote.ToString(),
                ExternalParams = "{\"to_be_called\":\"PolicyCheck\",\"policy_ids\":[5],\"check_result_label\":\"policy_check\",\"if_compliant_state\":2,\"if_not_compliant_state\":3}"
            };

            await handler.PerformAction(action, ticket, WfObjectScopes.Ticket);

            Assert.That(ticket.StateId, Is.EqualTo(2));
            Assert.That(ticket.Tasks[0].GetAddInfoValue("policy_check"), Is.EqualTo("true"));
        }

        [Test]
        public async Task PerformAction_AutoPromoteConditionalPolicyCheckWithoutLabel_DoesNotWriteAdditionalInfo()
        {
            ActionHandlerTestApiConn apiConn = new();
            apiConn.States = [new WfState { Id = 1 }, new WfState { Id = 2 }, new WfState { Id = 3 }];
            SimulatedGlobalConfig globalConfig = new() { ComplianceCheckRelevantManagements = "1" };
            WfHandler wfHandler = new((_, _, _, _) => { }, UserConfig.ForTextOnly(globalConfig, false), new System.Security.Claims.ClaimsPrincipal(), apiConn, new MiddlewareClient("http://localhost/"), WorkflowPhases.request, new ActionHandlerTestPolicyChecker() { Result = true });
            SetAllMatrices(wfHandler);
            ActionHandler handler = new(apiConn, wfHandler, null, true);
            await handler.Init();
            WfTicket ticket = CreateTicket(CreateEligibleRequestTask(14));
            WfStateAction action = new()
            {
                ActionType = StateActionTypes.AutoPromote.ToString(),
                ExternalParams = "{\"to_be_called\":\"PolicyCheck\",\"policy_ids\":[5],\"check_result_label\":\"\",\"if_compliant_state\":2,\"if_not_compliant_state\":3}"
            };

            await handler.PerformAction(action, ticket, WfObjectScopes.Ticket);

            Assert.That(ticket.Tasks[0].AdditionalInfo, Is.Null.Or.Empty);
        }

        [Test]
        public async Task PerformAction_AutoPromoteConditionalPolicyCheck_OnlyEligibleTasksAreCheckedAndLabelled()
        {
            ActionHandlerTestApiConn apiConn = new();
            apiConn.States = [new WfState { Id = 1 }, new WfState { Id = 2 }, new WfState { Id = 3 }];
            SimulatedGlobalConfig globalConfig = new() { ComplianceCheckRelevantManagements = "1" };
            ActionHandlerTestPolicyChecker policyChecker = new() { Result = true };
            WfHandler wfHandler = new((_, _, _, _) => { }, UserConfig.ForTextOnly(globalConfig, false), new System.Security.Claims.ClaimsPrincipal(), apiConn, new MiddlewareClient("http://localhost/"), WorkflowPhases.request, policyChecker);
            SetAllMatrices(wfHandler);
            ActionHandler handler = new(apiConn, wfHandler, null, true);
            await handler.Init();
            WfReqTask eligibleTask = CreateEligibleRequestTask(15);
            WfReqTask ineligibleTask = new()
            {
                Id = 16,
                ManagementId = 1,
                Title = "Incomplete request",
                Elements =
                [
                    new WfReqElement { Field = ElemFieldType.source.ToString(), IpString = "10.0.0.1/32", Name = "src" },
                    new WfReqElement { Field = ElemFieldType.rule.ToString(), RuleUid = "rule-incomplete" }
                ]
            };
            WfReqTask modifiedGroupTask = new()
            {
                Id = 17,
                TaskType = WfTaskType.group_modify.ToString(),
                AdditionalInfo = "{\"GrpName\":\"app-servers\"}",
                Elements =
                [
                    new WfReqElement
                    {
                        Field = ElemFieldType.source.ToString(),
                        IpString = "192.0.2.10/32",
                        Name = "app-server-1"
                    }
                ]
            };
            WfTicket ticket = CreateTicket(eligibleTask, ineligibleTask, modifiedGroupTask);
            WfStateAction action = new()
            {
                ActionType = StateActionTypes.AutoPromote.ToString(),
                ExternalParams = "{\"to_be_called\":\"PolicyCheck\",\"policy_ids\":[5],\"check_result_label\":\"policy_check\",\"if_compliant_state\":2,\"if_not_compliant_state\":3}"
            };

            await handler.PerformAction(action, ticket, WfObjectScopes.Ticket);

            Assert.That(policyChecker.RequestTaskIds, Is.EqualTo(new List<long> { 15, 17 }));
            Assert.That(eligibleTask.GetAddInfoValue("policy_check"), Is.EqualTo("true"));
            Assert.That(ineligibleTask.GetAddInfoValue("policy_check"), Is.EqualTo(""));
            Assert.That(modifiedGroupTask.GetAddInfoValue("policy_check"), Is.EqualTo(""));
        }

        [Test]
        public async Task PerformAction_AutoPromoteConditionalPolicyCheck_WorksWithoutMiddlewareClient()
        {
            ActionHandlerTestApiConn apiConn = new();
            apiConn.States = [new WfState { Id = 1 }, new WfState { Id = 2 }, new WfState { Id = 3 }];
            SimulatedGlobalConfig globalConfig = new() { ComplianceCheckRelevantManagements = "1" };
            WfHandler wfHandler = new(UserConfig.ForTextOnly(globalConfig, false), apiConn, WorkflowPhases.request, null, new ActionHandlerTestPolicyChecker() { Result = true });
            SetAllMatrices(wfHandler);
            ActionHandler handler = new(apiConn, wfHandler, null, true);
            await handler.Init();
            WfTicket ticket = CreateTicket(CreateEligibleRequestTask(17));
            WfStateAction action = new()
            {
                ActionType = StateActionTypes.AutoPromote.ToString(),
                ExternalParams = "{\"to_be_called\":\"PolicyCheck\",\"policy_ids\":[5],\"check_result_label\":\"policy_check\",\"if_compliant_state\":2,\"if_not_compliant_state\":3}"
            };

            await handler.PerformAction(action, ticket, WfObjectScopes.Ticket);

            Assert.That(ticket.StateId, Is.EqualTo(2));
            Assert.That(ticket.Tasks[0].GetAddInfoValue("policy_check"), Is.EqualTo("true"));
        }

        [Test]
        public async Task PromoteAfterActionResult_PromotesToConfiguredSuccessOrErrorState()
        {
            ActionHandlerTestApiConn apiConn = new()
            {
                States = [new WfState { Id = 1 }, new WfState { Id = 2 }, new WfState { Id = 3 }]
            };
            ActionHandler handler = new(apiConn, new WfHandler());
            await handler.Init();
            WfTicket successTicket = new() { StateId = 1 };
            WfTicket errorTicket = new() { StateId = 1 };
            string externalParams = JsonSerializer.Serialize(new ActionResultStateParams { SuccessState = 2, ErrorState = 3 });

            await (Task)GetPrivateMethod("PromoteAfterActionResult").Invoke(handler, [externalParams, true, successTicket, WfObjectScopes.Ticket])!;
            await (Task)GetPrivateMethod("PromoteAfterActionResult").Invoke(handler, [externalParams, false, errorTicket, WfObjectScopes.Ticket])!;

            Assert.Multiple(() =>
            {
                Assert.That(successTicket.StateId, Is.EqualTo(2));
                Assert.That(errorTicket.StateId, Is.EqualTo(3));
            });
        }

        [Test]
        public async Task PromoteAfterActionResult_DoesNotPromoteForEmptyMissingOrUnknownTarget()
        {
            ActionHandlerTestApiConn apiConn = new()
            {
                States = [new WfState { Id = 1 }, new WfState { Id = 2 }]
            };
            ActionHandler handler = new(apiConn, new WfHandler());
            await handler.Init();
            WfTicket emptyParamsTicket = new() { StateId = 1 };
            WfTicket missingTargetTicket = new() { StateId = 1 };
            WfTicket unknownTargetTicket = new() { StateId = 1 };

            await (Task)GetPrivateMethod("PromoteAfterActionResult").Invoke(handler, ["", true, emptyParamsTicket, WfObjectScopes.Ticket])!;
            await (Task)GetPrivateMethod("PromoteAfterActionResult").Invoke(handler, [JsonSerializer.Serialize(new ActionResultStateParams()), true, missingTargetTicket, WfObjectScopes.Ticket])!;
            await (Task)GetPrivateMethod("PromoteAfterActionResult").Invoke(handler, [JsonSerializer.Serialize(new ActionResultStateParams { SuccessState = 99 }), true, unknownTargetTicket, WfObjectScopes.Ticket])!;

            Assert.Multiple(() =>
            {
                Assert.That(emptyParamsTicket.StateId, Is.EqualTo(1));
                Assert.That(missingTargetTicket.StateId, Is.EqualTo(1));
                Assert.That(unknownTargetTicket.StateId, Is.EqualTo(1));
            });
        }

        [Test]
        public async Task PromoteAfterActionResult_SkipsInvalidJson()
        {
            ActionHandlerTestApiConn apiConn = new()
            {
                States = [new WfState { Id = 1 }, new WfState { Id = 2 }]
            };
            ActionHandler handler = new(apiConn, new WfHandler());
            await handler.Init();
            WfTicket ticket = new() { StateId = 1 };

            await (Task)GetPrivateMethod("PromoteAfterActionResult").Invoke(handler, ["{invalid", true, ticket, WfObjectScopes.Ticket])!;

            Assert.That(ticket.StateId, Is.EqualTo(1));
        }

        [Test]
        public async Task CreateFlow_SkipsWhenFlowDbIsDisabledOrScopeIsImplementationTask()
        {
            ActionHandlerTestApiConn disabledApiConn = new();
            ActionHandler disabledHandler = new(disabledApiConn, new WfHandler { userConfig = new SimulatedUserConfig() });
            ActionHandlerTestApiConn implScopeApiConn = new();
            SimulatedUserConfig enabledConfig = new() { ReqUseFlowDb = true };
            ActionHandler implScopeHandler = new(implScopeApiConn, new WfHandler { userConfig = enabledConfig });
            WfStateAction action = new() { Name = "Create flow" };

            await disabledHandler.CreateFlow(action, new WfTicket(), WfObjectScopes.Ticket, null, null);
            await implScopeHandler.CreateFlow(action, new WfImplTask(), WfObjectScopes.ImplementationTask, null, null);

            Assert.Multiple(() =>
            {
                Assert.That(disabledApiConn.Queries, Is.Empty);
                Assert.That(implScopeApiConn.Queries, Is.Empty);
            });
        }

        [Test]
        public async Task CreateFlow_WithConfirmation_DisplaysFailureMessage()
        {
            ActionHandlerTestApiConn apiConn = new();
            List<(string Title, string Message, bool Error)> uiMessages = [];
            WfHandler wfHandler = new((_, title, message, error) => uiMessages.Add((title, message, error)), new SimulatedUserConfig { ReqUseFlowDb = true },
                new System.Security.Claims.ClaimsPrincipal(), apiConn, new MiddlewareClient("http://localhost/"), WorkflowPhases.request);
            ActionHandler handler = new(apiConn, wfHandler);
            WfReqTask task = new()
            {
                Id = 11,
                TicketId = 7,
                TaskType = WfTaskType.access.ToString(),
                RequestAction = RequestAction.create.ToString(),
                ManagementId = 2
            };
            WfStateAction action = new()
            {
                Name = "Create flow",
                ExternalParams = JsonSerializer.Serialize(new ActionResultStateParams { ConfirmUiMessage = true })
            };

            await handler.CreateFlow(action, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.That(uiMessages, Has.Count.EqualTo(1));
            Assert.That(uiMessages[0].Title, Is.EqualTo("Create flow"));
            Assert.That(uiMessages[0].Message, Is.EqualTo("Flow DB entries could not be created. Check the workflow log for unresolved objects or services."));
            Assert.That(uiMessages[0].Error, Is.True);
        }

        [Test]
        public async Task CreateFlow_WithConfirmation_NamesWhatWasRefused()
        {
            ActionHandlerTestApiConn apiConn = new();
            List<(string Title, string Message, bool Error)> uiMessages = [];
            WfHandler wfHandler = new((_, title, message, error) => uiMessages.Add((title, message, error)), new SimulatedUserConfig { ReqUseFlowDb = true },
                new System.Security.Claims.ClaimsPrincipal(), apiConn, new MiddlewareClient("http://localhost/"), WorkflowPhases.request);
            ActionHandler handler = new(apiConn, wfHandler);
            WfReqTask task = new()
            {
                Id = 11,
                TicketId = 7,
                TaskType = WfTaskType.access.ToString(),
                RequestAction = RequestAction.create.ToString(),
                ManagementId = 2,
                Elements =
                [
                    new WfReqElement
                    {
                        Id = 111,
                        TaskId = 11,
                        Field = ElemFieldType.source.ToString(),
                        IpString = "10.0.0.1",
                        IpEnd = "2001:db8::1",
                        RequestAction = RequestAction.create.ToString()
                    }
                ]
            };
            WfStateAction action = new()
            {
                Name = "Create flow",
                ExternalParams = JsonSerializer.Serialize(new ActionResultStateParams { ConfirmUiMessage = true })
            };

            await handler.CreateFlow(action, task, WfObjectScopes.RequestTask, null, task.TicketId);

            Assert.That(uiMessages, Has.Count.EqualTo(1));
            Assert.Multiple(() =>
            {
                Assert.That(uiMessages[0].Message, Does.Contain("Address range starts and ends in different address families: 10.0.0.1/32 - 2001:db8::1/128"));
                Assert.That(uiMessages[0].Error, Is.True);
            });
        }

        [Test]
        public async Task BundleTasks_SkipsWhenNoTicketCanBeResolved()
        {
            ActionHandlerTestApiConn apiConn = new();
            ActionHandler handler = new(apiConn, new WfHandler());

            await handler.BundleTasks(new WfStateAction(), new WfReqTask(), WfObjectScopes.RequestTask, null, null);

            Assert.That(apiConn.Queries, Is.Empty);
        }

        [Test]
        public async Task BundleTasks_WithCleanZones_LoadsDesignatedMatrixZonesAndUpdatesBundleIds()
        {
            WfReqTask first = CreateBundleRequestTask(1, "10.0.0.1", "10.0.1.1");
            WfReqTask second = CreateBundleRequestTask(2, "10.0.0.1", "10.0.1.2");
            WfReqTask differentZone = CreateBundleRequestTask(3, "10.0.0.1", "10.0.2.1");
            differentZone.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "old-bundle");
            WfTicket ticket = CreateTicket(first, second, differentZone);
            ticket.Id = 7;
            ActionHandlerTestApiConn apiConn = new()
            {
                MatrixNetworkZones = CreateBundleNetworkZones()
            };
            WfHandler wfHandler = new();
            wfHandler.userConfig.DesignatedZoneMatrixId = 21;
            ActionHandler handler = new(apiConn, wfHandler);
            // a policy id stored by earlier versions is ignored
            WfStateAction action = new()
            {
                Name = "Bundle",
                ExternalParams = "{\"bundle_type\":\"TwoOutOfThree\",\"clean_zones\":true,\"policy_id\":13}"
            };

            await handler.BundleTasks(action, ticket, WfObjectScopes.Ticket, null, null);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.Queries, Has.No.Member(ComplianceQueries.getPolicyById));
                Assert.That(apiConn.Queries, Has.Member(NetworkZoneQueries.getNetworkZonesForMatrix));
                Assert.That(apiConn.MatrixIdsQueried, Is.EqualTo(new List<int> { 21 }));
                Assert.That(first.GetAddInfoValue(AdditionalInfoKeys.FlowBundleId), Is.EqualTo("bundle-1-2"));
                Assert.That(second.GetAddInfoValue(AdditionalInfoKeys.FlowBundleId), Is.EqualTo("bundle-1-2"));
                Assert.That(differentZone.GetAddInfoValue(AdditionalInfoKeys.FlowBundleId), Is.Empty);
            });
        }

        [Test]
        public async Task BundleTasks_WithCleanZonesWithoutDesignatedMatrix_RemovesExistingBundleIds()
        {
            WfReqTask first = CreateBundleRequestTask(1, "10.0.0.1", "10.0.1.1");
            WfReqTask second = CreateBundleRequestTask(2, "10.0.0.1", "10.0.1.2");
            first.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "old-bundle");
            second.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "old-bundle");
            WfTicket ticket = CreateTicket(first, second);
            ticket.Id = 7;
            ActionHandlerTestApiConn apiConn = new()
            {
                MatrixNetworkZones = CreateBundleNetworkZones()
            };
            ActionHandler handler = new(apiConn, new WfHandler());
            WfStateAction action = new()
            {
                Name = "Bundle",
                ExternalParams = new BundleTasksActionParams
                {
                    BundleType = BundleTaskType.TwoOutOfThree,
                    CleanZones = true
                }.ToExternalParams()
            };

            await handler.BundleTasks(action, ticket, WfObjectScopes.Ticket, null, null);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.Queries, Has.No.Member(NetworkZoneQueries.getNetworkZonesForMatrix));
                Assert.That(first.GetAddInfoValue(AdditionalInfoKeys.FlowBundleId), Is.Empty);
                Assert.That(second.GetAddInfoValue(AdditionalInfoKeys.FlowBundleId), Is.Empty);
                Assert.That(apiConn.Queries.Count(query => query == MonitorQueries.addAlert), Is.EqualTo(1));
            });
        }

        [Test]
        public async Task BundleTasks_WithCleanZonesWithoutDesignatedMatrix_RaisesTheAlertOnlyWhileNoneIsOpen()
        {
            WfTicket ticket = CreateTicket(CreateBundleRequestTask(1, "10.0.0.1", "10.0.1.1"), CreateBundleRequestTask(2, "10.0.0.1", "10.0.1.2"));
            ticket.Id = 7;
            ActionHandlerTestApiConn apiConn = new();
            ActionHandler handler = new(apiConn, new WfHandler());
            WfStateAction action = new()
            {
                Name = "Bundle",
                ExternalParams = "{\"bundle_type\":\"TwoOutOfThree\",\"clean_zones\":true,\"policy_id\":13}"
            };

            await handler.BundleTasks(action, ticket, WfObjectScopes.Ticket, null, null);
            object? alertVariables = apiConn.Variables[apiConn.Queries.IndexOf(MonitorQueries.addAlert)];
            string alertTitle = GetVariable<string>(alertVariables, "title");
            string alertDescription = GetVariable<string>(alertVariables, "description");
            apiConn.OpenAlerts =
            [
                new Alert
                {
                    Id = 1,
                    AlertCode = AlertCode.WorkflowAlert,
                    Title = alertTitle,
                    Description = alertDescription
                }
            ];
            await handler.BundleTasks(action, ticket, WfObjectScopes.Ticket, null, null);

            Assert.Multiple(() =>
            {
                Assert.That(alertTitle, Is.EqualTo(ActionHandler.kCleanZonesWithoutMatrixAlertTitle));
                Assert.That(alertDescription, Does.Contain("'Bundle'").And.Contain("designated zone matrix"));
                Assert.That(GetVariable<int>(alertVariables, "alertCode"), Is.EqualTo((int)AlertCode.WorkflowAlert));
                Assert.That(apiConn.Queries.Count(query => query == MonitorQueries.getOpenAlerts), Is.EqualTo(3));
                Assert.That(apiConn.Queries.Count(query => query == MonitorQueries.addAlert), Is.EqualTo(1));
            });
        }

        [Test]
        public async Task BundleTasks_WithCleanZonesWithoutDesignatedMatrix_KeepsBundlingUsableWhenTheAlertFails()
        {
            WfReqTask first = CreateBundleRequestTask(1, "10.0.0.1", "10.0.1.1");
            first.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "old-bundle");
            WfTicket ticket = CreateTicket(first, CreateBundleRequestTask(2, "10.0.0.1", "10.0.1.2"));
            ticket.Id = 7;
            ActionHandlerTestApiConn apiConn = new() { ThrowOnAddAlert = true };
            ActionHandler handler = new(apiConn, new WfHandler());
            WfStateAction action = new()
            {
                Name = "Bundle",
                ExternalParams = new BundleTasksActionParams { CleanZones = true }.ToExternalParams()
            };

            await Assert.DoesNotThrowAsync(async () => await handler.BundleTasks(action, ticket, WfObjectScopes.Ticket, null, null));
            Assert.That(first.GetAddInfoValue(AdditionalInfoKeys.FlowBundleId), Is.Empty);
        }

        [Test]
        public async Task BundleTasks_WithCleanZonesAndEmptyDesignatedMatrix_RemovesExistingBundleIds()
        {
            WfReqTask first = CreateBundleRequestTask(1, "10.0.0.1", "10.0.1.1");
            WfReqTask second = CreateBundleRequestTask(2, "10.0.0.1", "10.0.1.2");
            first.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "old-bundle");
            second.SetAddInfo(AdditionalInfoKeys.FlowBundleId, "old-bundle");
            WfTicket ticket = CreateTicket(first, second);
            ticket.Id = 7;
            ActionHandlerTestApiConn apiConn = new();
            WfHandler wfHandler = new();
            wfHandler.userConfig.DesignatedZoneMatrixId = 21;
            ActionHandler handler = new(apiConn, wfHandler);
            WfStateAction action = new()
            {
                Name = "Bundle",
                ExternalParams = new BundleTasksActionParams { CleanZones = true }.ToExternalParams()
            };

            await handler.BundleTasks(action, ticket, WfObjectScopes.Ticket, null, null);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.Queries, Has.Member(NetworkZoneQueries.getNetworkZonesForMatrix));
                Assert.That(first.GetAddInfoValue(AdditionalInfoKeys.FlowBundleId), Is.Empty);
                Assert.That(second.GetAddInfoValue(AdditionalInfoKeys.FlowBundleId), Is.Empty);
            });
        }

        [Test]
        public async Task BundleTasks_WithoutCleanZones_DoesNotLoadZones()
        {
            WfReqTask first = CreateBundleRequestTask(1, "10.0.0.1", "10.0.1.1");
            WfReqTask second = CreateBundleRequestTask(2, "10.0.0.1", "10.0.1.2");
            WfTicket ticket = CreateTicket(first, second);
            ticket.Id = 7;
            ActionHandlerTestApiConn apiConn = new();
            WfHandler wfHandler = new();
            wfHandler.userConfig.DesignatedZoneMatrixId = 21;
            ActionHandler handler = new(apiConn, wfHandler);
            WfStateAction action = new()
            {
                Name = "Bundle",
                ExternalParams = new BundleTasksActionParams().ToExternalParams()
            };

            await handler.BundleTasks(action, ticket, WfObjectScopes.Ticket, null, null);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.Queries, Has.No.Member(NetworkZoneQueries.getNetworkZonesForMatrix));
                Assert.That(first.GetAddInfoValue(AdditionalInfoKeys.FlowBundleId), Is.EqualTo("bundle-1-2"));
            });
        }

        [Test]
        public async Task PerformAction_AutoPromoteWithConfirmation_DisplaysMessage()
        {
            ActionHandlerTestApiConn apiConn = new()
            {
                States = [new WfState { Id = 1 }, new WfState { Id = 2 }]
            };
            List<(string Title, string Message, bool ErrorFlag)> messages = [];
            WfHandler wfHandler = new((_, title, message, errorFlag) => messages.Add((title, message, errorFlag)),
                new SimulatedUserConfig(), new System.Security.Claims.ClaimsPrincipal(), apiConn,
                new MiddlewareClient("http://localhost/"), WorkflowPhases.request);
            ActionHandler handler = new(apiConn, wfHandler, null, true);
            await handler.Init();
            WfTicket ticket = new() { StateId = 1 };
            WfStateAction action = new()
            {
                Name = "Promote automatically",
                ActionType = StateActionTypes.AutoPromote.ToString(),
                ExternalParams = JsonSerializer.Serialize(new SimpleAutoPromoteParams { ToStateId = 2, ConfirmUiMessage = true })
            };

            await handler.PerformAction(action, ticket, WfObjectScopes.Ticket);

            Assert.Multiple(() =>
            {
                Assert.That(ticket.StateId, Is.EqualTo(2));
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Title, Is.EqualTo("Promote automatically"));
                Assert.That(messages[0].Message, Is.EqualTo("Automatically promoted to state 2"));
                Assert.That(messages[0].ErrorFlag, Is.False);
            });
        }

        /// <summary>The task selection "manual" needs a ticket past the approval; one before its end is not promoted.</summary>
        [Test]
        public async Task AutoPromoteWithManualTaskSelection_BeforeTheEndOfTheApproval_PromotesNothing()
        {
            ActionHandlerTestApiConn apiConn = new()
            {
                States = [new WfState { Id = 1 }, new WfState { Id = 2 }]
            };
            List<(string Title, string Message, bool ErrorFlag)> messages = [];
            WfHandler wfHandler = new((_, title, message, errorFlag) => messages.Add((title, message, errorFlag)),
                new SimulatedUserConfig(), new System.Security.Claims.ClaimsPrincipal(), apiConn,
                new MiddlewareClient("http://localhost/"), WorkflowPhases.request)
            {
                MasterStateMatrix = new StateMatrix { ApprovalLowestEndState = 99 }
            };
            ActionHandler handler = new(apiConn, wfHandler, null, true);
            await handler.Init();
            WfTicket ticket = new() { StateId = 1 };
            WfStateAction action = new()
            {
                Name = "Promote manual tasks",
                ActionType = StateActionTypes.AutoPromote.ToString(),
                ExternalParams = JsonSerializer.Serialize(new SimpleAutoPromoteParams
                {
                    ToStateId = 2,
                    ConfirmUiMessage = true,
                    TaskSelection = AutoPromoteTaskSelection.Manual
                })
            };

            await handler.PerformAction(action, ticket, WfObjectScopes.Ticket);

            Assert.Multiple(() =>
            {
                Assert.That(ticket.StateId, Is.EqualTo(1));
                Assert.That(messages, Is.Empty, "nothing was promoted, so nothing is confirmed");
            });
        }

        [Test]
        public async Task BundleTasksWithConfirmation_DisplaysMessage()
        {
            WfReqTask first = CreateBundleRequestTask(1, "10.0.0.1", "10.0.1.1");
            WfReqTask second = CreateBundleRequestTask(2, "10.0.0.1", "10.0.1.2");
            WfTicket ticket = CreateTicket(first, second);
            ticket.Id = 7;
            ActionHandlerTestApiConn apiConn = new();
            List<(string Title, string Message, bool ErrorFlag)> messages = [];
            WfHandler wfHandler = new((_, title, message, errorFlag) => messages.Add((title, message, errorFlag)),
                new SimulatedUserConfig(), new System.Security.Claims.ClaimsPrincipal(), apiConn,
                new MiddlewareClient("http://localhost/"), WorkflowPhases.request)
            {
                ActTicket = ticket
            };
            ActionHandler handler = new(apiConn, wfHandler, null, true);
            WfStateAction action = new()
            {
                Name = "Bundle tasks",
                ActionType = StateActionTypes.BundleTasks.ToString(),
                ExternalParams = new BundleTasksActionParams { ConfirmUiMessage = true }.ToExternalParams()
            };

            await handler.PerformAction(action, ticket, WfObjectScopes.Ticket);

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Title, Is.EqualTo("Bundle tasks"));
                Assert.That(messages[0].Message, Is.EqualTo("2 request tasks bundled into 1"));
                Assert.That(messages[0].ErrorFlag, Is.False);
            });
        }

        [Test]
        public void BuildUnresolvedCleanZoneTasksWarning_ListsAffectedTaskIds()
        {
            string warning = (string)GetPrivateStaticMethod("BuildUnresolvedCleanZoneTasksWarning").Invoke(null, ["Bundle", new List<long> { 1, 3 }])!;

            Assert.That(warning, Is.EqualTo("Task bundling action 'Bundle' skipped clean-zone bundling for request tasks 1, 3 "
                + "because source or destination IPs could not be resolved to configured matrix zones."));
        }

        [Test]
        public void GetTicketForBundling_ReturnsScopedOrActiveTicket()
        {
            WfTicket scopedTicket = CreateTicket(CreateEligibleRequestTask(21));
            WfTicket activeTicket = CreateTicket(CreateEligibleRequestTask(22));
            ActionHandler handler = new(new ActionHandlerTestApiConn(), new WfHandler { ActTicket = activeTicket });

            WfTicket? ticketScopeResult = (WfTicket?)GetPrivateMethod("GetTicketForBundling").Invoke(handler, [scopedTicket, WfObjectScopes.Ticket]);
            WfTicket? requestTaskScopeResult = (WfTicket?)GetPrivateMethod("GetTicketForBundling").Invoke(handler, [new WfReqTask(), WfObjectScopes.RequestTask]);
            WfTicket? noneScopeResult = (WfTicket?)GetPrivateMethod("GetTicketForBundling").Invoke(handler, [new WfTicket(), WfObjectScopes.None]);

            Assert.Multiple(() =>
            {
                Assert.That(ticketScopeResult, Is.SameAs(scopedTicket));
                Assert.That(requestTaskScopeResult, Is.SameAs(activeTicket));
                Assert.That(noneScopeResult, Is.Null);
            });
        }

        [Test]
        public async Task SetAlert_SwallowsApiFailure()
        {
            ActionHandlerTestApiConn apiConn = new() { ThrowOnAddAlert = true };
            ActionHandler handler = new(apiConn, new WfHandler());

            await handler.SetAlert("alert");

            Assert.That(apiConn.Queries, Has.Member(MonitorQueries.addAlert));
        }

        [Test]
        public async Task PerformAction_UpdateModelling_UpdatesAccessConnectionsAndGroupTasks()
        {
            ActionHandlerTestApiConn apiConn = new()
            {
                ConnectionsByTicket =
                [
                    new() { Id = 41, Properties = "{\"existing\":\"\"}" },
                    new() { Id = 42 }
                ],
                AppRolesById = new()
                {
                    [501] = new ModellingAppRole { Id = 501, AppId = kTaskOwnerId, Comment = "Manual app role note\r\nImplementationState: Old | 2024-01-01T00:00:00.0000000Z\r\nKeep app role note" }
                },
                ServiceGroupsById = new()
                {
                    [601] = new ModellingServiceGroup { Id = 601, AppId = kTaskOwnerId, Comment = "Manual service group note" }
                }
            };
            List<(string Title, string Message, bool Error)> uiMessages = [];
            WfHandler wfHandler = new((_, title, message, error) => uiMessages.Add((title, message, error)), new SimulatedUserConfig(),
                new System.Security.Claims.ClaimsPrincipal(), apiConn, new MiddlewareClient("http://localhost/"), WorkflowPhases.request);
            SetMatrix(wfHandler, WfTaskType.access.ToString());
            ActionHandler handler = new(apiConn, wfHandler, null, true);
            WfReqTask accessTask = new() { Id = 1, TaskType = WfTaskType.access.ToString() };
            accessTask.SetAddInfo(AdditionalInfoKeys.ConnId, "41");
            WfReqTask ignoredConnectionTask = new() { Id = 2, TaskType = WfTaskType.new_interface.ToString() };
            ignoredConnectionTask.SetAddInfo(AdditionalInfoKeys.ConnId, "42");
            WfReqTask appRoleTask = new() { Id = 3, TaskType = WfTaskType.group_create.ToString(), Owners = TaskOwners() };
            appRoleTask.SetAddInfo(AdditionalInfoKeys.AppRoleId, "501");
            WfReqTask serviceGroupTask = new() { Id = 4, TaskType = WfTaskType.group_modify.ToString(), Owners = TaskOwners() };
            serviceGroupTask.SetAddInfo(AdditionalInfoKeys.SvcGrpId, "601");
            WfReqTask ignoredGroupTask = new() { Id = 5, TaskType = WfTaskType.access.ToString() };
            ignoredGroupTask.SetAddInfo(AdditionalInfoKeys.AppRoleId, "502");
            WfTicket ticket = CreateTicket(accessTask, ignoredConnectionTask, appRoleTask, serviceGroupTask, ignoredGroupTask);
            WfStateAction action = new()
            {
                ActionType = StateActionTypes.UpdateModelling.ToString(),
                ExternalParams = JsonSerializer.Serialize(new UpdateModellingActionParams { ModellingState = "Implemented", ConfirmUiMessage = true })
            };

            await handler.PerformAction(action, ticket, WfObjectScopes.Ticket, ticketId: 77);

            Assert.That(apiConn.Queries.Count(q => q == ModellingQueries.getWorkflowConnectionsByTicketId), Is.EqualTo(1));
            Assert.That(apiConn.Queries.Count(q => q == ModellingQueries.updateConnectionProperties), Is.EqualTo(1));
            Assert.That(apiConn.Queries.Count(q => q == ModellingQueries.getAppRoleById), Is.EqualTo(1));
            Assert.That(apiConn.Queries.Count(q => q == ModellingQueries.getServiceGroupById), Is.EqualTo(1));
            Assert.That(apiConn.Queries.Count(q => q == ModellingQueries.updateNwGroupComment), Is.EqualTo(1));
            Assert.That(apiConn.Queries.Count(q => q == ModellingQueries.updateServiceGroupComment), Is.EqualTo(1));
            object? firstConnectionVars = apiConn.Variables[apiConn.Queries.IndexOf(ModellingQueries.updateConnectionProperties)];
            Assert.That(GetVariable<int>(firstConnectionVars, "id"), Is.EqualTo(41));
            Assert.That(GetVariable<string>(firstConnectionVars, "connProp"), Does.Contain("\"ImplementationState\":\"Implemented | "));
            object? appRoleVars = apiConn.Variables[apiConn.Queries.IndexOf(ModellingQueries.updateNwGroupComment)];
            Assert.That(GetVariable<long>(appRoleVars, "id"), Is.EqualTo(501));
            string appRoleComment = GetVariable<string>(appRoleVars, "comment");
            Assert.That(appRoleComment, Does.Contain("Manual app role note"));
            Assert.That(appRoleComment, Does.Contain("Keep app role note"));
            Assert.That(appRoleComment, Does.Contain("ImplementationState: Implemented | "));
            Assert.That(appRoleComment, Does.Not.Contain("ImplementationState: Old | "));
            object? serviceGroupVars = apiConn.Variables[apiConn.Queries.IndexOf(ModellingQueries.updateServiceGroupComment)];
            Assert.That(GetVariable<int>(serviceGroupVars, "id"), Is.EqualTo(601));
            string serviceGroupComment = GetVariable<string>(serviceGroupVars, "comment");
            Assert.That(serviceGroupComment, Does.Contain("Manual service group note"));
            Assert.That(serviceGroupComment, Does.Contain("ImplementationState: Implemented | "));
            Assert.That(uiMessages, Has.Count.EqualTo(1));
            Assert.That(uiMessages[0].Title, Is.EqualTo("Update Modelling"));
            Assert.That(uiMessages[0].Message, Is.EqualTo("3 modelling objects updated"));
            Assert.That(uiMessages[0].Error, Is.False);
        }

        [Test]
        public async Task PerformAction_UpdateModellingWithConfirmation_DisplaysMessageWhenNothingUpdated()
        {
            ActionHandlerTestApiConn apiConn = new();
            List<(string Title, string Message, bool Error)> uiMessages = [];
            WfHandler wfHandler = new((_, title, message, error) => uiMessages.Add((title, message, error)), new SimulatedUserConfig(),
                new System.Security.Claims.ClaimsPrincipal(), apiConn, new MiddlewareClient("http://localhost/"), WorkflowPhases.request);
            ActionHandler handler = new(apiConn, wfHandler, null, true);
            WfTicket ticket = CreateTicket();
            WfStateAction action = new()
            {
                ActionType = StateActionTypes.UpdateModelling.ToString(),
                ExternalParams = JsonSerializer.Serialize(new UpdateModellingActionParams { ModellingState = "Implemented", ConfirmUiMessage = true })
            };

            await handler.PerformAction(action, ticket, WfObjectScopes.Ticket);

            Assert.That(uiMessages, Has.Count.EqualTo(1));
            Assert.That(uiMessages[0].Title, Is.EqualTo("Update Modelling"));
            Assert.That(uiMessages[0].Message, Is.EqualTo("0 modelling objects updated"));
            Assert.That(uiMessages[0].Error, Is.False);
        }

        [Test]
        public async Task PerformAction_UpdateModellingWithRequestTaskScope_OnlyUpdatesSelectedTask()
        {
            ActionHandlerTestApiConn apiConn = new()
            {
                ConnectionsById = new()
                {
                    [41] = new ModellingConnection { Id = 41, AppId = kTaskOwnerId },
                    [42] = new ModellingConnection { Id = 42, AppId = kTaskOwnerId }
                }
            };
            WfHandler wfHandler = new() { AuthUser = new System.Security.Claims.ClaimsPrincipal() };
            SetMatrix(wfHandler, WfTaskType.access.ToString());
            ActionHandler handler = new(apiConn, wfHandler);
            WfReqTask selectedTask = new() { Id = 1, TaskType = WfTaskType.access.ToString(), Owners = TaskOwners() };
            selectedTask.SetAddInfo(AdditionalInfoKeys.ConnId, "41");
            WfReqTask otherTask = new() { Id = 2, TaskType = WfTaskType.access.ToString() };
            otherTask.SetAddInfo(AdditionalInfoKeys.ConnId, "42");
            wfHandler.ActTicket = CreateTicket(selectedTask, otherTask);
            WfStateAction action = new()
            {
                ActionType = StateActionTypes.UpdateModelling.ToString(),
                ExternalParams = JsonSerializer.Serialize(new UpdateModellingActionParams { ModellingState = "Implemented" })
            };

            await handler.PerformAction(action, selectedTask, WfObjectScopes.RequestTask);

            Assert.That(apiConn.Queries.Count(q => q == ModellingQueries.getWorkflowConnectionById), Is.EqualTo(1));
            Assert.That(apiConn.Queries.Count(q => q == ModellingQueries.updateConnectionProperties), Is.EqualTo(1));
            object? connectionVars = apiConn.Variables[apiConn.Queries.IndexOf(ModellingQueries.updateConnectionProperties)];
            Assert.That(GetVariable<int>(connectionVars, "id"), Is.EqualTo(41));
        }

        private const int kTaskOwnerId = 7;
        private const int kForeignOwnerId = 8;

        private static List<FwoOwnerDataHelper> TaskOwners()
        {
            return [new FwoOwnerDataHelper { Owner = new FwoOwner { Id = kTaskOwnerId } }];
        }

        /// <summary>
        /// Ids written into the add-info of a request task must not let UpdateModelling mark modelling objects of other
        /// owners (GHSA-6g84, fwo-services-actionhandler-001).
        /// </summary>
        [Test]
        public async Task PerformAction_UpdateModelling_SkipsObjectsOfOtherOwners()
        {
            ActionHandlerTestApiConn apiConn = new()
            {
                ConnectionsById = new()
                {
                    [43] = new ModellingConnection { Id = 43, AppId = kForeignOwnerId }
                },
                AppRolesById = new()
                {
                    [503] = new ModellingAppRole { Id = 503, AppId = kForeignOwnerId }
                },
                ServiceGroupsById = new()
                {
                    [603] = new ModellingServiceGroup { Id = 603, AppId = kForeignOwnerId }
                }
            };
            WfHandler wfHandler = new() { AuthUser = new System.Security.Claims.ClaimsPrincipal() };
            SetMatrix(wfHandler, WfTaskType.access.ToString());
            ActionHandler handler = new(apiConn, wfHandler, null, true);
            WfReqTask accessTask = new() { Id = 1, TaskType = WfTaskType.access.ToString(), Owners = TaskOwners() };
            accessTask.SetAddInfo(AdditionalInfoKeys.ConnId, "43");
            WfReqTask groupTask = new() { Id = 2, TaskType = WfTaskType.group_modify.ToString(), Owners = TaskOwners() };
            groupTask.SetAddInfo(AdditionalInfoKeys.AppRoleId, "503");
            groupTask.SetAddInfo(AdditionalInfoKeys.SvcGrpId, "603");
            WfTicket ticket = CreateTicket(accessTask, groupTask);
            WfStateAction action = new()
            {
                ActionType = StateActionTypes.UpdateModelling.ToString(),
                ExternalParams = JsonSerializer.Serialize(new UpdateModellingActionParams { ModellingState = "Implemented" })
            };

            await handler.PerformAction(action, ticket, WfObjectScopes.Ticket, ticketId: 77);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.Queries, Has.No.Member(ModellingQueries.updateConnectionProperties));
                Assert.That(apiConn.Queries, Has.No.Member(ModellingQueries.updateNwGroupComment));
                Assert.That(apiConn.Queries, Has.No.Member(ModellingQueries.updateServiceGroupComment));
            });
        }

        [Test]
        public async Task PerformAction_UpdateModellingWithoutState_DoesNotUpdateModel()
        {
            ActionHandlerTestApiConn apiConn = new();
            WfHandler wfHandler = new() { AuthUser = new System.Security.Claims.ClaimsPrincipal() };
            ActionHandler handler = new(apiConn, wfHandler);
            WfReqTask reqTask = new() { Id = 1 };
            reqTask.SetAddInfo(AdditionalInfoKeys.ConnId, "41");
            WfTicket ticket = CreateTicket(reqTask);
            WfStateAction action = new()
            {
                ActionType = StateActionTypes.UpdateModelling.ToString(),
                ExternalParams = JsonSerializer.Serialize(new UpdateModellingActionParams())
            };

            await handler.PerformAction(action, ticket, WfObjectScopes.Ticket);

            Assert.That(apiConn.Queries, Has.No.Member(ModellingQueries.updateConnectionProperties));
            Assert.That(apiConn.Queries, Has.No.Member(ModellingQueries.updateNwGroupComment));
            Assert.That(apiConn.Queries, Has.No.Member(ModellingQueries.updateServiceGroupComment));
        }

        [Test]
        public async Task UpdateConnectionOwner_UpdatesOnlyRequestedConnectionsAndWritesHistory()
        {
            ActionHandlerTestApiConn apiConn = new()
            {
                ConnectionsByTicket =
                [
                    new() { Id = 41, Name = "Requested", IsRequested = true },
                    new() { Id = 42, Name = "Published", IsRequested = false }
                ]
            };
            WfHandler wfHandler = new() { AuthUser = new System.Security.Claims.ClaimsPrincipal() };
            ActionHandler handler = new(apiConn, wfHandler);

            await handler.UpdateConnectionOwner(new FwoOwner { Id = 7 }, 77);

            Assert.That(apiConn.Queries.Count(q => q == ModellingQueries.getWorkflowConnectionsByTicketId), Is.EqualTo(1));
            Assert.That(apiConn.Queries.Count(q => q == ModellingQueries.updateProposedConnectionOwner), Is.EqualTo(1));
            Assert.That(apiConn.Queries.Count(q => q == ModellingQueries.addHistoryEntry), Is.EqualTo(1));
            object? updateVars = apiConn.Variables[apiConn.Queries.IndexOf(ModellingQueries.updateProposedConnectionOwner)];
            Assert.That(GetVariable<int>(updateVars, "id"), Is.EqualTo(41));
            Assert.That(GetVariable<int>(updateVars, "propAppId"), Is.EqualTo(7));
            object? historyVars = apiConn.Variables[apiConn.Queries.IndexOf(ModellingQueries.addHistoryEntry)];
            Assert.That(GetVariable<int?>(historyVars, "appId"), Is.EqualTo(7));
            Assert.That(GetVariable<string>(historyVars, "module"), Is.EqualTo(GlobalConst.kModuleModelling));
            Assert.That(GetVariable<int>(historyVars, "changeType"), Is.EqualTo((int)ModellingTypes.ChangeType.Update));
            Assert.That(GetVariable<long>(historyVars, "objectId"), Is.EqualTo(41));
        }

        [Test]
        public async Task UpdateConnectionPublish_PublishesRequestedUnpublishedConnectionAndWritesHistory()
        {
            ActionHandlerTestApiConn apiConn = new()
            {
                ConnectionsByTicket =
                [
                    new() { Id = 41, Name = "Requested", IsRequested = true, IsPublished = false, ProposedAppId = 7 },
                    new() { Id = 42, Name = "Already published", IsRequested = true, IsPublished = true },
                    new() { Id = 43, Name = "Not requested", IsRequested = false, IsPublished = false }
                ]
            };
            WfHandler wfHandler = new() { AuthUser = new System.Security.Claims.ClaimsPrincipal() };
            ActionHandler handler = new(apiConn, wfHandler);

            await handler.UpdateConnectionPublish(new FwoOwner { Id = 7 }, 77);

            Assert.That(apiConn.Queries.Count(q => q == ModellingQueries.updateConnectionPublish), Is.EqualTo(1));
            Assert.That(apiConn.Queries.Count(q => q == ModellingQueries.addHistoryEntry), Is.EqualTo(1));
            object? publishVars = apiConn.Variables[apiConn.Queries.IndexOf(ModellingQueries.updateConnectionPublish)];
            Assert.Multiple(() =>
            {
                Assert.That(GetVariable<int>(publishVars, "id"), Is.EqualTo(41));
                Assert.That(GetVariable<bool>(publishVars, "isRequested"), Is.False);
                Assert.That(GetVariable<bool>(publishVars, "isPublished"), Is.True);
                Assert.That(GetVariable<int?>(publishVars, "appId"), Is.EqualTo(7));
                Assert.That(GetVariable<int?>(publishVars, "proposedAppId"), Is.Null);
            });
            object? historyVars = apiConn.Variables[apiConn.Queries.IndexOf(ModellingQueries.addHistoryEntry)];
            Assert.That(GetVariable<int>(historyVars, "changeType"), Is.EqualTo((int)ModellingTypes.ChangeType.Publish));
            Assert.That(GetVariable<long>(historyVars, "objectId"), Is.EqualTo(41));
        }

        [Test]
        public async Task UpdateConnectionReject_MarksOnlyRequestedConnectionsRejectedAndWritesHistory()
        {
            ActionHandlerTestApiConn apiConn = new()
            {
                ConnectionsByTicket =
                [
                    new() { Id = 41, Name = "Requested", IsRequested = true },
                    new() { Id = 42, Name = "Not requested", IsRequested = false }
                ]
            };
            WfHandler wfHandler = new() { AuthUser = new System.Security.Claims.ClaimsPrincipal() };
            ActionHandler handler = new(apiConn, wfHandler);

            await handler.UpdateConnectionReject(new FwoOwner { Id = 7 }, 77);

            Assert.That(apiConn.Queries.Count(q => q == ModellingQueries.updateConnectionProperties), Is.EqualTo(1));
            Assert.That(apiConn.Queries.Count(q => q == ModellingQueries.addHistoryEntry), Is.EqualTo(1));
            object? rejectVars = apiConn.Variables[apiConn.Queries.IndexOf(ModellingQueries.updateConnectionProperties)];
            Assert.That(GetVariable<int>(rejectVars, "id"), Is.EqualTo(41));
            Assert.That(GetVariable<string>(rejectVars, "connProp"), Does.Contain(ConState.Rejected.ToString()));
            object? historyVars = apiConn.Variables[apiConn.Queries.IndexOf(ModellingQueries.addHistoryEntry)];
            Assert.That(GetVariable<int>(historyVars, "changeType"), Is.EqualTo((int)ModellingTypes.ChangeType.Reject));
            Assert.That(GetVariable<long>(historyVars, "objectId"), Is.EqualTo(41));
        }

    }
}
