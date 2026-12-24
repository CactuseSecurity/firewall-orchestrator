using System.Security.Claims;
using FWO.Api.Client;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Logging;
using FWO.Middleware.Server.Requests;
using FWO.Middleware.Server.Responses;
using FWO.Middleware.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace FWO.Middleware.Server.Controllers;

/// <summary>
/// Provides the lookup of the flows implemented on the firewalls.
/// The endpoint is role-authorized, but it is not filtered on a modeller or owner basis.
/// </summary>
/// <param name="apiConnection">Shared internal API connection.</param>
/// <param name="globalConfig">Global configuration holding the maximum page size.</param>
[Authorize]
[ApiController]
[Route("api/flow")]
public class FlowAccessController(ApiConnection apiConnection, GlobalConfig globalConfig) : ControllerBase
{
    private const string kLogTitle = "Get Flows By Filter";

    /// <summary>
    /// Returns the active flows that match an owner, an ip address or a rule UID, the counterpart of
    /// <c>Rule/GetRulesByFilter</c> for flows.
    /// </summary>
    /// <remarks>
    /// Exactly one of <c>query.ownerId</c>, <c>query.ipAddress</c> and <c>query.ruleUid</c> must be provided:
    /// <c>ownerId</c> returns the flows of the rules mapped to the owner by custom field, <c>ipAddress</c> the flows whose
    /// source or destination contains the IPv4 address (refined by <c>query.filter</c>) and <c>ruleUid</c> the flows of
    /// the current rules with exactly that UID.
    /// <para>
    /// A flow is an access independent of the rules implementing it, so rules with the same content share one flow, also
    /// across managements. Only active flows are returned, which are those with at least one current, enabled rule; a
    /// flow whose period is over stays active until its rules are removed or disabled. The flows are built by the flow
    /// sync after an import from access rules that accept traffic and have no negated field. Rules it could not map, and
    /// NAT rules, have no flow.
    /// </para>
    /// <para>
    /// <c>source</c>, <c>destination</c> and <c>service</c> are resolved (groups replaced by their members), the
    /// <c>...Short</c> texts are not. What can differ between the rules of a flow, such as UID, name, comment, owner and
    /// change id, is returned per rule in <c>rules</c>, at most <see cref="FlowDetail.kMaxRulesPerFlow"/> per flow;
    /// <c>rulesTruncated</c> tells when there are more.
    /// </para>
    /// <para>
    /// Flows are ordered by flow id, so <c>options.limit</c> and <c>options.offset</c> page the result deterministically.
    /// Without a limit a page of at most the configured <c>maxRestResponseObjectLimit</c> flows (default 10000) is
    /// returned; <c>result.count</c> is the number of flows in the page, and the <c>X-Has-More</c> response header tells
    /// whether further flows follow.
    /// </para>
    /// </remarks>
    /// <param name="request">Selection of the flows and paging options.</param>
    /// <param name="requestId">Optional client request identifier supplied through the <c>X-Request-Id</c> header.</param>
    [HttpPost("getFlowsByFilter")]
    [AggregatedValidationErrors]
    [EnableRateLimiting(ApiRateLimiting.kExpensivePolicy)]
    [RequestSizeLimit(ApiRateLimiting.kMaxExpensiveRequestBodyBytes)]
    [Authorize(Roles = $"{Roles.Admin}, {Roles.Auditor}")]
    [ProducesResponseType(typeof(GetFlowsByFilterResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(RequestValidationErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<GetFlowsByFilterResponse>> GetFlowsByFilter(
        [FromBody] GetFlowsByFilterRequest request,
        [FromHeader(Name = "X-Request-Id")] string? requestId = null)
    {
        DateTime requestTime = DateTime.UtcNow;
        string resolvedRequestId = requestId ?? Guid.NewGuid().ToString();
        string siemResult = PortalSiemLog.kResultError;
        try
        {
            int maxLimit = ListPaging.GetMaxObjectLimit(globalConfig);
            RequestValidationErrorResponse validationErrors = GetFlowsByFilterRequestValidator.Validate(request, maxLimit);
            if (validationErrors.Errors.Count > 0)
            {
                siemResult = PortalSiemLog.kResultRejected;
                return BadRequest(validationErrors);
            }

            // read per request like in GetRulesByFilter, so that changed custom field keys apply without restart
            using GlobalConfig requestConfig = await GlobalConfig.ConstructAsync(apiConnection, exitOnFailure: false);
            FlowLookupService flowLookupService = new(apiConnection,
                CustomFieldResolver.NormalizeCustomFieldKeys(requestConfig.CustomFieldOwnerKey),
                CustomFieldResolver.NormalizeCustomFieldKeys(requestConfig.CustomFieldChangeIdKey));
            ListPage<FlowDetail> page = await flowLookupService.GetFlowsAsync(request.Query,
                ListPaging.GetPageSize(request.Options.Limit, maxLimit), request.Options.Offset);

            siemResult = PortalSiemLog.kResultOk;
            ListPaging.SetHasMoreHeader(HttpContext, page.HasMore);
            return Ok(new GetFlowsByFilterResponse
            {
                RequestId = resolvedRequestId,
                Result = new FlowResult { Count = page.Items.Count, Flows = page.Items }
            });
        }
        catch (Exception exception)
        {
            Log.WriteError(kLogTitle, "Error while fetching flows.", exception);
            return StatusCode(StatusCodes.Status500InternalServerError, "Internal server error");
        }
        finally
        {
            Log.WriteInfo(PortalSiemLog.kLogTitle, BuildSiemEntry(request, resolvedRequestId, User, siemResult, requestTime));
        }
    }

    /// <summary>
    /// Builds the SIEM audit entry for a flows-by-filter request, in the format of the rules-by-filter entries with the
    /// endpoint added. Texts are cut to the accepted length, so that a rejected request cannot flood the log.
    /// </summary>
    /// <param name="request">The request as sent by the client.</param>
    /// <param name="requestId">The resolved request identifier.</param>
    /// <param name="caller">The authenticated principal of the caller, if any.</param>
    /// <param name="result">The outcome of the request: ok, rejected or error.</param>
    /// <param name="timestamp">The UTC time the request was received.</param>
    /// <returns>The entry as comma-separated <c>Key: value</c> pairs.</returns>
    internal static string BuildSiemEntry(GetFlowsByFilterRequest request, string requestId, ClaimsPrincipal? caller,
        string result, DateTime timestamp)
    {
        GetFlowsByFilterQuery query = request.Query;
        RequestContext portalUser = new()
        {
            UserID = CutText(request.RequestContext.UserID),
            UserName = CutText(request.RequestContext.UserName)
        };
        List<string> fields = PortalSiemLog.BuildCallerFields(portalUser, requestId, caller, timestamp);
        fields.Add($"Endpoint: {GetFlowsByFilterValidationSchema.kEndpointName}");
        if (query.OwnerId is not null)
        {
            fields.Add($"OwnerId: {query.OwnerId}");
        }
        if (query.IpAddress is not null)
        {
            fields.Add($"IpAddress: {PortalSiemLog.Quote(CutText(query.IpAddress))}");
        }
        if (query.RuleUid is not null)
        {
            fields.AddRange(PortalSiemLog.BuildRuleUidFields(query.RuleUid, GetFlowsByFilterQuery.kMaxTextLength));
        }
        if (query.Filter is not null)
        {
            fields.Add("Filter: {"
                + $"MinPrefixLength: {query.Filter.MinPrefixLength}, "
                + $"InField: {PortalSiemLog.Quote(CutText(query.Filter.InField))}, "
                + $"Action: {PortalSiemLog.Quote(CutText(query.Filter.Action))}"
                + "}");
        }
        fields.Add($"Result: {result}");

        return string.Join(", ", fields);
    }

    private static string CutText(string? value)
    {
        return PortalSiemLog.Cut(value, GetFlowsByFilterQuery.kMaxTextLength) ?? string.Empty;
    }
}
