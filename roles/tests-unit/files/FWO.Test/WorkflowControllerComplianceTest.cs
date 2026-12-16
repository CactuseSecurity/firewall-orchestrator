using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Config.Api.Data;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Data.Workflow;
using FWO.Middleware.Server;
using FWO.Middleware.Server.Controllers;
using FWO.Middleware.Server.Requests;
using FWO.Middleware.Server.Responses;
using FWO.Middleware.Server.Services;
using FWO.Services.Workflow;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.IdentityModel.Tokens;
using NUnit.Framework;
using System.Reflection;
using System.Security.Claims;
using System.Security.Cryptography;

namespace FWO.Test
{
    /// <summary>
    /// Tests the request task compliance endpoint of the workflow controller.
    /// </summary>
    [TestFixture]
    internal class WorkflowControllerComplianceTest
    {
        private static readonly List<Ldap> kNoLdaps = [];
        private static readonly WorkflowTicketLocks kTicketActionLocks = new();
        private const int kOwnerId = 7;
        private const int kVisibleStateId = 10;
        private const long kTicketId = 42;
        private const int kLowestEndState = 8;
        private const string kCallerDn = "uid=approver,ou=tenant0,ou=operator,ou=user,dc=fworch,dc=internal";

        [Test]
        public void Endpoint_IsOpenToAdminAuditorAndTheWorkflowRoles()
        {
            MethodInfo endpoint = typeof(WorkflowController).GetMethod(nameof(WorkflowController.CheckRequestTaskCompliance))!;
            List<string> roles = [.. endpoint.GetCustomAttribute<AuthorizeAttribute>()!.Roles!
                .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)];

            Assert.Multiple(() =>
            {
                Assert.That(roles, Is.EquivalentTo(
                [
                    Roles.Admin, Roles.Auditor, Roles.Requester, Roles.Approver, Roles.Planner, Roles.Implementer, Roles.Reviewer
                ]));
                Assert.That(endpoint.GetCustomAttribute<HttpPostAttribute>()!.Template, Is.EqualTo("RequestTaskCompliance"));
                Assert.That(endpoint.GetCustomAttribute<AggregatedValidationErrorsAttribute>(), Is.Not.Null);
            });
        }

        [Test]
        public async Task CheckRequestTaskCompliance_RejectsAnInvalidRequestBeforeAnyLookup()
        {
            WorkflowController controller = CreateController(Principal([Roles.Approver]));
            RequestTaskComplianceRequest request = new() { TicketId = 0, Options = new() { Limit = 0 } };

            ActionResult<List<RequestTaskComplianceResponse>> result = await controller.CheckRequestTaskCompliance(request);

            BadRequestObjectResult badRequest = (BadRequestObjectResult)result.Result!;
            RequestValidationErrorResponse errors = (RequestValidationErrorResponse)badRequest.Value!;
            Assert.That(errors.Errors.Select(error => error.Path), Is.EquivalentTo(
            [
                RequestTaskComplianceValidationSchema.kTicketIdPath, RequestTaskComplianceValidationSchema.kLimitPath
            ]));
        }

        [Test]
        public async Task CheckRequestTaskCompliance_BoundsTheLimitByTheConfiguredMaximum()
        {
            SimulatedGlobalConfig globalConfig = new() { MaxRestResponseObjectLimit = GlobalConst.kMinRestResponseObjectLimit };
            WorkflowController controller = CreateController(Principal([Roles.Approver]), globalConfig);
            RequestTaskComplianceRequest request = new() { TicketId = 0, Options = new() { Limit = GlobalConst.kMinRestResponseObjectLimit + 1 } };

            ActionResult<List<RequestTaskComplianceResponse>> result = await controller.CheckRequestTaskCompliance(request);

            RequestValidationErrorResponse errors = (RequestValidationErrorResponse)((BadRequestObjectResult)result.Result!).Value!;
            RequestValidationError limitError = errors.Errors.Single(error => error.Path == RequestTaskComplianceValidationSchema.kLimitPath);
            Assert.That(limitError.Message, Does.Contain($"between 1 and {GlobalConst.kMinRestResponseObjectLimit}"));
        }

        [TestCase(Roles.Admin)]
        [TestCase(Roles.Auditor)]
        public async Task CallerCanReadTicketCompliance_AdminAndAuditorReadEveryTicket(string role)
        {
            bool allowed = await InvokeCallerCanReadTicketCompliance(Principal([role]), ownerBased: true, visibilityBased: true, OwnedTicket(99));

            Assert.That(allowed, Is.True);
        }

        [Test]
        public async Task CallerCanReadTicketCompliance_ApproverNeedsAnOwnerOfTheTicket()
        {
            bool owner = await InvokeCallerCanReadTicketCompliance(
                Principal([Roles.Approver], new Claim("x-hasura-editable-owners", $"{{{kOwnerId}}}")), ownerBased: true, visibilityBased: false, OwnedTicket(kOwnerId));
            bool otherOwner = await InvokeCallerCanReadTicketCompliance(
                Principal([Roles.Approver], new Claim("x-hasura-editable-owners", "{8}")), ownerBased: true, visibilityBased: false, OwnedTicket(kOwnerId));

            Assert.Multiple(() =>
            {
                Assert.That(owner, Is.True);
                Assert.That(otherOwner, Is.False);
            });
        }

        [Test]
        public async Task CallerCanReadTicketCompliance_ApproverNeedsTheVisibilityOfTheTicket()
        {
            WfTicket ticket = new() { Id = 5, StateId = kVisibleStateId };
            bool visible = await InvokeCallerCanReadTicketCompliance(
                Principal([Roles.Approver], new Claim("x-hasura-workflow-visibility-groups", "{3}")), ownerBased: false, visibilityBased: true, ticket);
            bool hidden = await InvokeCallerCanReadTicketCompliance(
                Principal([Roles.Approver], new Claim("x-hasura-workflow-visibility-groups", "{4}")), ownerBased: false, visibilityBased: true, ticket);

            Assert.Multiple(() =>
            {
                Assert.That(visible, Is.True);
                Assert.That(hidden, Is.False);
            });
        }

        [Test]
        public async Task CallerCanReadTicketCompliance_AdminInTokenIsNotNeededWithoutRestrictions()
        {
            bool allowed = await InvokeCallerCanReadTicketCompliance(Principal([Roles.Requester]), ownerBased: false, visibilityBased: false, OwnedTicket(kOwnerId));

            Assert.That(allowed, Is.True);
        }

        [Test]
        public async Task CheckInMiddlewareContext_ReturnsOnePageOfTheTicketResults()
        {
            ComplianceCheckApiConn apiConnection = new()
            {
                States = PolicyCheckStates(),
                Ticket = TicketWithCompliantTasks(kTicketId, 101, 102, 103)
            };
            WorkflowController controller = CreateController(Principal([Roles.Admin]));

            ActionResult<List<RequestTaskComplianceResponse>> firstPage = await InvokeCheckInMiddlewareContext(controller, apiConnection,
                new RequestTaskComplianceRequestOptions { Limit = 2 });
            string firstHasMore = controller.HttpContext.Response.Headers[ListPaging.kHasMoreHeader].ToString();
            ActionResult<List<RequestTaskComplianceResponse>> lastPage = await InvokeCheckInMiddlewareContext(controller, apiConnection,
                new RequestTaskComplianceRequestOptions { Limit = 2, Offset = 2 });
            string lastHasMore = controller.HttpContext.Response.Headers[ListPaging.kHasMoreHeader].ToString();

            Assert.Multiple(() =>
            {
                Assert.That(OkItems(firstPage).Select(item => item.TaskId), Is.EqualTo(new List<long> { 101, 102 }));
                Assert.That(OkItems(firstPage).All(item => item.IsCompliant), Is.True);
                Assert.That(firstHasMore, Is.EqualTo("true"));
                Assert.That(OkItems(lastPage).Select(item => item.TaskId), Is.EqualTo(new List<long> { 103 }));
                Assert.That(lastHasMore, Is.EqualTo("false"));
                Assert.That(apiConnection.Queries, Does.Contain(RequestQueries.getTicketById));
            });
        }

        [Test]
        public async Task CheckInMiddlewareContext_ReturnsNoResultsWithoutPolicyCheck()
        {
            ComplianceCheckApiConn apiConnection = new() { States = [], Ticket = TicketWithCompliantTasks(kTicketId, 101) };
            WorkflowController controller = CreateController(Principal([Roles.Auditor]));

            ActionResult<List<RequestTaskComplianceResponse>> result = await InvokeCheckInMiddlewareContext(controller, apiConnection, new());

            Assert.That(OkItems(result), Is.Empty);
        }

        [Test]
        public async Task CheckInMiddlewareContext_UsesTheStoredCallerToResolveTheTicket()
        {
            ComplianceCheckApiConn apiConnection = new()
            {
                States = PolicyCheckStates(),
                Ticket = TicketWithCompliantTasks(kTicketId, 101),
                StoredCaller = new UiUser { DbId = 12, Dn = kCallerDn, Language = GlobalConst.kEnglish }
            };
            WorkflowController controller = CreateController(Principal([Roles.Approver],
                new Claim("x-hasura-user-id", "12"), new Claim("x-hasura-uuid", kCallerDn)));

            ActionResult<List<RequestTaskComplianceResponse>> result = await InvokeCheckInMiddlewareContext(controller, apiConnection, new());

            Assert.Multiple(() =>
            {
                Assert.That(OkItems(result).Select(item => item.TaskId), Is.EqualTo(new List<long> { 101 }));
                Assert.That(apiConnection.Queries, Does.Contain(AuthQueries.getUserByDbId));
            });
        }

        [Test]
        public async Task CheckInMiddlewareContext_AnswersNotFoundForAnUnknownTicket()
        {
            ComplianceCheckApiConn apiConnection = new() { States = PolicyCheckStates(), Ticket = TicketWithCompliantTasks(kTicketId + 1, 101) };
            WorkflowController controller = CreateController(Principal([Roles.Admin]));

            ActionResult<List<RequestTaskComplianceResponse>> result = await InvokeCheckInMiddlewareContext(controller, apiConnection, new());

            RequestValidationErrorResponse error = (RequestValidationErrorResponse)((NotFoundObjectResult)result.Result!).Value!;
            Assert.That(error.Errors.Single().Path, Is.EqualTo(RequestTaskComplianceValidationSchema.kTicketIdPath));
        }

        [Test]
        public async Task CheckInMiddlewareContext_AnswersNotFoundForATicketTheCallerMayNotAccess()
        {
            ComplianceCheckApiConn apiConnection = new()
            {
                States = PolicyCheckStates(),
                Ticket = TicketWithCompliantTasks(kTicketId, 101),
                ConfigItems = [new ConfigItem { Key = "reqOwnerBased", Value = "true" }]
            };
            WorkflowController controller = CreateController(Principal([Roles.Approver], new Claim("x-hasura-editable-owners", "{8}")));

            ActionResult<List<RequestTaskComplianceResponse>> result = await InvokeCheckInMiddlewareContext(controller, apiConnection, new());

            Assert.Multiple(() =>
            {
                Assert.That(result.Result, Is.TypeOf<NotFoundObjectResult>());
                Assert.That(apiConnection.Queries, Does.Contain(RequestQueries.getTicketById));
                Assert.That(apiConnection.UnexpectedQueries, Is.Empty);
                Assert.That(controller.HttpContext.Response.Headers.ContainsKey(ListPaging.kHasMoreHeader), Is.False);
            });
        }

        [Test]
        public async Task CheckInMiddlewareContext_FailsWhenTheWorkflowCannotBeInitialized()
        {
            ComplianceCheckApiConn apiConnection = new() { FailStates = true, Ticket = TicketWithCompliantTasks(kTicketId, 101) };
            WorkflowController controller = CreateController(Principal([Roles.Admin]));

            ActionResult<List<RequestTaskComplianceResponse>> result = await InvokeCheckInMiddlewareContext(controller, apiConnection, new());

            Assert.Multiple(() =>
            {
                Assert.That(((ObjectResult)result.Result!).StatusCode, Is.EqualTo(StatusCodes.Status500InternalServerError));
                Assert.That(apiConnection.Queries, Does.Not.Contain(RequestQueries.getTicketById));
            });
        }

        [Test]
        public async Task CheckInMiddlewareContext_FailsWhenThePolicyCheckFails()
        {
            ComplianceCheckApiConn apiConnection = new() { States = PolicyCheckStates(), Ticket = TicketWithCompliantTasks(kTicketId, 101) };
            WorkflowController controller = CreateController(Principal([Roles.Admin]));

            ActionResult<List<RequestTaskComplianceResponse>> result = await InvokeCheckInMiddlewareContext(controller, apiConnection,
                new RequestTaskComplianceRequestOptions { RecheckAll = true });

            Assert.Multiple(() =>
            {
                Assert.That(((ObjectResult)result.Result!).StatusCode, Is.EqualTo(StatusCodes.Status500InternalServerError));
                Assert.That(apiConnection.UnexpectedQueries, Does.Contain(DeviceQueries.getManagementNames));
                Assert.That(controller.HttpContext.Response.Headers.ContainsKey(ListPaging.kHasMoreHeader), Is.False);
            });
        }

        private static async Task<ActionResult<List<RequestTaskComplianceResponse>>> InvokeCheckInMiddlewareContext(WorkflowController controller,
            ApiConnection apiConnection, RequestTaskComplianceRequestOptions options)
        {
            MethodInfo method = typeof(WorkflowController).GetMethod("CheckRequestTaskComplianceInMiddlewareContext", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("CheckRequestTaskComplianceInMiddlewareContext not found.");
            Func<GlobalStateMatrix> previousFactory = GlobalStateMatrix.Factory;
            GlobalStateMatrix.Factory = () => new ActiveGlobalStateMatrix();
            try
            {
                object?[] arguments = [apiConnection, kTicketId, options, GlobalConst.kDefaultMaxRestResponseObjectLimit];
                return await (Task<ActionResult<List<RequestTaskComplianceResponse>>>)method.Invoke(controller, arguments)!;
            }
            finally
            {
                GlobalStateMatrix.Factory = previousFactory;
            }
        }

        private static List<RequestTaskComplianceResponse> OkItems(ActionResult<List<RequestTaskComplianceResponse>> result)
        {
            return (List<RequestTaskComplianceResponse>)((OkObjectResult)result.Result!).Value!;
        }

        private static List<WfState> PolicyCheckStates()
        {
            return [new WfState { Id = 2, Actions = [ApprovalComplianceTestHelper.ConditionalPolicyCheckAction()] }];
        }

        /// <summary>A ticket whose access tasks carry a stored positive result, so that they are reported without a policy check.</summary>
        private static WfTicket TicketWithCompliantTasks(long ticketId, params long[] taskIds)
        {
            List<WfReqTask> tasks = [];
            foreach (long taskId in taskIds)
            {
                WfReqTask task = ApprovalComplianceTestHelper.CheckableAccessTask(taskId, $"task {taskId}");
                task.Owners = [new FwoOwnerDataHelper { Owner = new FwoOwner { Id = kOwnerId } }];
                task.SetAddInfo(AdditionalInfoKeys.ComplianceOk, "true");
                tasks.Add(task);
            }
            return new WfTicket { Id = ticketId, StateId = 2, Tasks = tasks };
        }

        /// <summary>
        /// Answers the queries of the compliance check in the middleware context, including its empty workflow inventory.
        /// Every other query (e.g. the policies of a real check) fails.
        /// </summary>
        private sealed class ComplianceCheckApiConn : SimulatedApiConnection
        {
            public List<string> Queries { get; } = [];
            public List<string> UnexpectedQueries { get; } = [];
            public List<WfState> States { get; init; } = [];
            public WfTicket Ticket { get; init; } = new();
            public UiUser? StoredCaller { get; init; }
            public List<ConfigItem> ConfigItems { get; init; } = [];
            public bool FailStates { get; init; }

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                Queries.Add(query);
                if (query == RequestQueries.getStates && !FailStates)
                {
                    return Task.FromResult((T)(object)States);
                }
                if (query == DeviceQueries.getDeviceDetails)
                {
                    return Task.FromResult((T)(object)new List<Device>());
                }
                if (query == DeviceQueries.getManagementHierarchy)
                {
                    return Task.FromResult((T)(object)new List<Management>());
                }
                if (query == RequestQueries.getTicketById)
                {
                    return Task.FromResult((T)(object)Ticket);
                }
                if (query == AuthQueries.getUserByDbId)
                {
                    UiUser[] storedUsers = StoredCaller == null ? [] : [StoredCaller];
                    return Task.FromResult((T)(object)storedUsers);
                }
                if (query == ConfigQueries.getConfigItemsByUser)
                {
                    return Task.FromResult((T)(object)ConfigItems.ToArray());
                }
                if (query == ConfigQueries.getCustomTextsPerLanguage)
                {
                    List<UiText> noCustomTexts = [];
                    return Task.FromResult((T)(object)noCustomTexts);
                }
                UnexpectedQueries.Add(query);
                throw new InvalidOperationException($"simulated API failure: {query}");
            }
        }

        /// <summary>State matrices of all phases, without loading the workflow configuration.</summary>
        private sealed class ActiveGlobalStateMatrix : GlobalStateMatrix
        {
            public override Task Init(ApiConnection apiConnection, WfTaskType taskType = WfTaskType.master)
            {
                GlobalMatrix = Enum.GetValues<WorkflowPhases>().ToDictionary(phase => phase, _ => new StateMatrix
                {
                    Matrix = [],
                    DerivedStates = [],
                    LowestInputState = 1,
                    LowestStartedState = 1,
                    LowestEndState = kLowestEndState,
                    Active = true,
                    StateVisibilityGroupIds = [],
                    ExclusiveVisibilityGroupIds = []
                });
                return Task.CompletedTask;
            }
        }

        private static async Task<bool> InvokeCallerCanReadTicketCompliance(ClaimsPrincipal user, bool ownerBased, bool visibilityBased, WfTicket ticket)
        {
            WorkflowController controller = CreateController(user);
            SimulatedUserConfig userConfig = new() { ReqOwnerBased = ownerBased, ReqVisibilityBased = visibilityBased };
            WfHandler wfHandler = new()
            {
                userConfig = userConfig,
                MasterStateMatrix = new StateMatrix
                {
                    StateVisibilityGroupIds = new Dictionary<int, List<int>> { [kVisibleStateId] = [3] }
                }
            };
            MethodInfo method = typeof(WorkflowController).GetMethod("CallerCanReadTicketCompliance", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("CallerCanReadTicketCompliance not found.");
            using ApiConnection apiConnection = new SimulatedApiConnection();
            object?[] arguments = [apiConnection, wfHandler, userConfig, ticket];
            return await (Task<bool>)method.Invoke(controller, arguments)!;
        }

        private static WfTicket OwnedTicket(int ownerId)
        {
            return new WfTicket
            {
                Id = 5,
                StateId = kVisibleStateId,
                Tasks = [new WfReqTask { Id = 51, Owners = [new FwoOwnerDataHelper { Owner = new FwoOwner { Id = ownerId } }] }]
            };
        }

        private static ClaimsPrincipal Principal(string[] roles, params Claim[] claims)
        {
            ClaimsIdentity identity = new(roles.Select(role => new Claim(ClaimTypes.Role, role)).Concat(claims), "test");
            return new ClaimsPrincipal(identity);
        }

        private static WorkflowController CreateController(ClaimsPrincipal user, SimulatedGlobalConfig? globalConfig = null)
        {
            using RSA rsa = RSA.Create(2048);
            return new WorkflowController(globalConfig ?? new SimulatedGlobalConfig(), kNoLdaps, new JwtWriter(new RsaSecurityKey(rsa.ExportParameters(true))),
                new TokenLifetimeProvider(), kTicketActionLocks)
            {
                ControllerContext = new ControllerContext
                {
                    HttpContext = new DefaultHttpContext { User = user }
                }
            };
        }
    }
}
