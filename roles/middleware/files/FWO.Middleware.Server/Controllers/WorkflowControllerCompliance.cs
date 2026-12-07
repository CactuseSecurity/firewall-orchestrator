using FWO.Api.Client;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Config.File;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Data.Workflow;
using FWO.Logging;
using FWO.Middleware.Server.Requests;
using FWO.Middleware.Server.Responses;
using FWO.Middleware.Server.Services;
using FWO.Services.Workflow;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace FWO.Middleware.Server.Controllers
{
    public partial class WorkflowController
    {
        private const string kComplianceCheckTitle = "Request Task Compliance";
        private const string kComplianceCheckFailedMessage = "The compliance check could not be performed.";

        /// <summary>
        /// Checks the access tasks of a stored workflow ticket against the policies of the conditional auto-promote actions,
        /// the same check that decides the conditional state transition, and returns the result and the violation reasons per task.
        /// </summary>
        /// <remarks>
        /// The check runs with the rights of the middleware server, as the users of the workflow phases may not read the
        /// compliance policies. Admins and auditors may check every ticket; the other workflow roles only the tickets they may
        /// act on (owner and visibility rules of the workflow actions). A ticket that does not exist or that the caller may not
        /// access answers 404. Nothing is stored. Without a configured policy check the result is empty.
        /// Returns one page of at most the configured <c>maxRestResponseObjectLimit</c> results (default 10000) ordered by
        /// task id; the <c>X-Has-More</c> response header is <c>true</c> when further results follow.
        /// </remarks>
        /// <param name="request">Ticket and options of the check.</param>
        /// <returns>The compliance results of the ticket's access tasks.</returns>
        [HttpPost("RequestTaskCompliance")]
        [Authorize(Roles = $"{Roles.Admin}, {Roles.Auditor}, {Roles.WorkflowRolesList}")]
        [AggregatedValidationErrors]
        [EnableRateLimiting(ApiRateLimiting.kExpensivePolicy)]
        [RequestSizeLimit(ApiRateLimiting.kMaxExpensiveRequestBodyBytes)]
        [ProducesResponseType(typeof(List<RequestTaskComplianceResponse>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(RequestValidationErrorResponse), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(RequestValidationErrorResponse), StatusCodes.Status404NotFound)]
        [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
        [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
        [ProducesResponseType(StatusCodes.Status500InternalServerError)]
        public async Task<ActionResult<List<RequestTaskComplianceResponse>>> CheckRequestTaskCompliance([FromBody] RequestTaskComplianceRequest? request)
        {
            int maxLimit = ListPaging.GetMaxObjectLimit(globalConfig);
            RequestValidationErrorResponse validationErrors = RequestTaskComplianceRequestValidator.Validate(request, maxLimit);
            if (validationErrors.Errors.Count > 0)
            {
                return BadRequest(validationErrors);
            }

            long ticketId = request!.TicketId!.Value;
            try
            {
                using ApiConnection checkApiConnection = new GraphQlApiConnection(ConfigFile.ApiServerUri ?? throw new ArgumentException("Missing api server url."),
                    jwtWriter.CreateJWTMiddlewareServer(tokenLifetimeProvider.GetInternalServiceTokenLifetime()));
                return await checkApiConnection.RunWithRole(Roles.MiddlewareServer,
                    async () => await CheckRequestTaskComplianceInMiddlewareContext(checkApiConnection, ticketId, request.Options, maxLimit));
            }
            catch (Exception exception)
            {
                Log.WriteError(kComplianceCheckTitle, $"Compliance check of the request tasks of ticket {ticketId} failed.", exception);
                return StatusCode(StatusCodes.Status500InternalServerError, kComplianceCheckFailedMessage);
            }
        }

        private async Task<ActionResult<List<RequestTaskComplianceResponse>>> CheckRequestTaskComplianceInMiddlewareContext(ApiConnection checkApiConnection,
            long ticketId, RequestTaskComplianceRequestOptions options, int maxLimit)
        {
            using GlobalConfig currentGlobalConfig = await globalConfig.WithCurrentConfigItemsAsync(checkApiConnection);
            // the violation reasons are shown to the caller, so they are written in the caller's language
            UiUser? caller = await GetCallerLocalUser(User, checkApiConnection);
            string language = string.IsNullOrWhiteSpace(caller?.Language) ? currentGlobalConfig.DefaultLanguage : caller.Language;
            using UserConfig userConfig = UserConfig.ForGlobalSettings(currentGlobalConfig, checkApiConnection, language);
            WorkflowActionResult initResult = new();
            WfHandler wfHandler = CreateWorkflowHandler(checkApiConnection, userConfig, WorkflowPhases.approval, initResult);
            ApplyCallerIdentity(User, userConfig, wfHandler);
            wfHandler.userConfig.User.WorkflowVisibilityGroupIds = GetClaimIds(User, "x-hasura-workflow-visibility-groups").ToList();
            if (!await InitWorkflowHandler(wfHandler, initResult))
            {
                return StatusCode(StatusCodes.Status500InternalServerError, kComplianceCheckFailedMessage);
            }

            WfTicket? ticket = await wfHandler.ResolveTicket(ticketId);
            if (ticket == null || !await CallerCanReadTicketCompliance(checkApiConnection, wfHandler, userConfig, ticket))
            {
                Log.WriteWarning(kComplianceCheckTitle, $"Ticket {ticketId} does not exist or is not accessible for the caller.");
                return NotFound(RequestTaskComplianceRequestValidator.BuildUnknownTicketError(ticketId));
            }

            ActionHandler actionHandler = wfHandler.ActionHandler!;
            IReadOnlyDictionary<long, RequestTaskComplianceResult>? results = actionHandler.GetConditionalPolicyCheckIds().Count == 0
                ? new Dictionary<long, RequestTaskComplianceResult>()
                : await actionHandler.CheckRequestTaskCompliance(ticket, options.RecheckAll == true);
            if (results == null)
            {
                return StatusCode(StatusCodes.Status500InternalServerError, kComplianceCheckFailedMessage);
            }

            List<RequestTaskComplianceResponse> responses = RequestTaskComplianceResponseBuilder.Build(results, options.Filter);
            ListPage<RequestTaskComplianceResponse> page = ListPage<RequestTaskComplianceResponse>.FromOrderedItems(responses,
                ListPaging.GetPageSize(options.Limit, maxLimit), options.Offset);
            ListPaging.SetHasMoreHeader(HttpContext, page.HasMore);
            return Ok(page.Items);
        }

        /// <summary>
        /// Decides whether the caller may see the compliance status of the ticket: admins and auditors may read every ticket,
        /// the other workflow roles need the same access to the ticket as for its workflow actions.
        /// </summary>
        private async Task<bool> CallerCanReadTicketCompliance(ApiConnection checkApiConnection, WfHandler wfHandler, UserConfig userConfig, WfTicket ticket)
        {
            List<string> callerRoles = ExecutionModeHelper.GetUserRoles(User);
            if (callerRoles.Any(role => role.Equals(Roles.Admin, StringComparison.OrdinalIgnoreCase)
                || role.Equals(Roles.Auditor, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
            return CallerCanAccessTicket(User, GlobalConst.kUserRolesSelection, userConfig, ticket)
                && await CallerCanAccessVisibility(User, checkApiConnection, wfHandler, WfObjectScopes.Ticket, ticket);
        }
    }
}
