using FWO.Api.Client;
using FWO.Basics;
using FWO.Config.Api;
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
