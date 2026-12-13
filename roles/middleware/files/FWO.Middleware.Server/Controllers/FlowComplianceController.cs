using FWO.Basics;
using FWO.Middleware.Server.Requests;
using FWO.Middleware.Server.Responses;
using FWO.Middleware.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace FWO.Middleware.Server.Controllers;

/// <summary>
/// Provides read-only flow compliance endpoints.
/// These endpoints are role-authorized, but they are not filtered on a modeller or owner basis.
/// </summary>
[Authorize]
[ApiController]
[AggregatedValidationErrors]
[Route("api/flow")]
public class FlowComplianceController : ControllerBase
{
    private readonly FlowComplianceService flowComplianceService;

    /// <summary>
    /// Initializes a new instance of the <see cref="FlowComplianceController"/> class.
    /// </summary>
    /// <param name="flowComplianceService">The flow compliance service.</param>
    public FlowComplianceController(FlowComplianceService flowComplianceService)
    {
        this.flowComplianceService = flowComplianceService;
    }

    /// <summary>
    /// Returns the compliance state for the requested flows using shared compliance data.
    /// This evaluation is not scoped to a modeller or owner.
    /// Each source and destination accepts exactly one address representation: ipHost, ipNetwork,
    /// or a two-entry ipRange. Hosts and range endpoints must be maskless. Address text follows the
    /// shared FWO parser; CIDRs are normalized to their inclusive bounds before evaluation.
    /// Criteria that only support IPv4 report an IPv6 flow as NotAssessable instead of as a violation.
    /// </summary>
    [Authorize(Roles = $"{Roles.Admin}, {Roles.Auditor}")]
    [HttpPost("getFlowComplianceState")]
    [EnableRateLimiting(ApiRateLimiting.kExpensivePolicy)]
    [RequestSizeLimit(ApiRateLimiting.kMaxExpensiveRequestBodyBytes)]
    [ProducesResponseType(typeof(RequestValidationErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<List<FlowComplianceStateResponse>>> GetFlowComplianceState([FromBody] GetFlowComplianceStateRequest request)
    {
        RequestValidationErrorResponse validationErrors = FlowComplianceRequestValidator.ValidateFlowComplianceState(request);
        if (validationErrors.Errors.Count > 0)
        {
            return BadRequest(validationErrors);
        }

        return Ok(await flowComplianceService.GetFlowComplianceStateAsync(request));
    }

    /// <summary>
    /// Returns the policy identifiers for the current dataset.
    /// This lookup is not scoped to a modeller or owner.
    /// </summary>
    /// <remarks>
    /// Policies are ordered by name and id, so <c>limit</c> and <c>offset</c> page them deterministically. Without a limit
    /// a page of at most the configured <c>maxRestResponseObjectLimit</c> policies is returned, and the <c>X-Has-More</c>
    /// response header tells whether further policies follow.
    /// </remarks>
    [Authorize(Roles = $"{Roles.Admin}, {Roles.Auditor}")]
    [HttpPost("getPolicyIds")]
    [ProducesResponseType(typeof(RequestValidationErrorResponse), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<GetPolicyIdsResponse>> GetPolicyIds([FromBody] GetPolicyIdsRequest request)
    {
        int maxLimit = flowComplianceService.MaxPolicyIdLimit;
        RequestValidationErrorResponse validationErrors = FlowComplianceRequestValidator.ValidatePolicyIds(request, maxLimit);
        if (validationErrors.Errors.Count > 0)
        {
            return BadRequest(validationErrors);
        }

        ListPage<PolicyIdResponse> page = await flowComplianceService.GetPolicyIdsAsync(
            ListPaging.GetPageSize(request?.Limit, maxLimit), request?.Offset);
        ListPaging.SetHasMoreHeader(HttpContext, page.HasMore);
        return Ok(new GetPolicyIdsResponse
        {
            Policies = page.Items
        });
    }
}
