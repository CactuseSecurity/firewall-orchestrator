using System.Security.Claims;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Labelling;
using FWO.Data.Middleware;
using FWO.ExternalSystems.FirewallWrite;
using FWO.Logging;
using FWO.Middleware.Server.Requests;
using FWO.Middleware.Server.Responses;
using FWO.Middleware.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace FWO.Middleware.Server.Controllers;

/// <summary>
/// Isolates the workloads of an app on the managements that allow owner-controlled isolation (device specific setting
/// <c>ownerIsolation</c>, managements whose policy is enforced on the workloads, e.g. Illumio).
/// </summary>
[Authorize]
[ApiController]
[Route("api/[controller]")]
public class AppIsolationController(ApiConnection apiConnection, GlobalConfig globalConfig) : ControllerBase
{
    private const string kAuditTitle = "App Isolation";
    private const string kVisibleManagementsClaim = "x-hasura-visible-managements";

    private AuditActor Caller => AuditActor.FromClaims(User);

    /// <summary>Creates the vendor clients; replaced by tests.</summary>
    internal IFirewallWriteClientFactory? ClientFactory { get; init; }

    /// <summary>
    /// Isolates the workloads of an app, or reverts them to visibility only.
    /// </summary>
    /// <remarks>
    /// Requires the <c>admin</c> or <c>modeller</c> role. A caller without the admin role may only name an owner in the
    /// <c>x-hasura-editable-owners</c> JWT claim, else the response is <c>403</c>; an unknown owner, or one without an
    /// external app id, gives <c>400</c>. On every management that allows owner-controlled isolation (device specific
    /// setting <c>ownerIsolation</c>, managements whose policy is enforced on the workloads, e.g. Illumio, and that are not
    /// left out of the workflows) the workloads carrying the App label of the app (key and value format of the modelling
    /// settings) get the enforcement mode <c>full</c>, or <c>visibility_only</c> to revert. For a caller without the admin
    /// role this covers only the managements visible to them (<c>x-hasura-visible-managements</c> JWT claim); others are
    /// neither changed nor named. The change applies at once and is written to the audit log. The answer holds one result
    /// per management, ordered by management name and id, at most <see cref="AppIsolation.kMaxManagements"/>; more
    /// managements allowing isolation are refused as misconfiguration (<c>500</c>). An empty answer means that no
    /// management, or none visible to the caller, allows isolation.
    /// </remarks>
    /// <param name="request">Owner and direction of the isolation.</param>
    /// <returns>The result of the isolation per management.</returns>
    [HttpPost]
    [Authorize(Roles = $"{Roles.Admin}, {Roles.Modeller}")]
    [AggregatedValidationErrors]
    [EnableRateLimiting(ApiRateLimiting.kExpensivePolicy)]
    [RequestSizeLimit(ApiRateLimiting.kMaxExpensiveRequestBodyBytes)]
    [ProducesResponseType(typeof(List<AppIsolationResult>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(RequestValidationErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<List<AppIsolationResult>>> SetAppIsolation([FromBody] SetAppIsolationRequest? request)
    {
        RequestValidationErrorResponse validationErrors = SetAppIsolationRequestValidator.Validate(request);
        if (validationErrors.Errors.Count > 0)
        {
            return BadRequest(validationErrors);
        }
        int ownerId = request!.OwnerId!.Value;
        bool isolate = request.Isolate!.Value;
        if (!MayActFor(User, ownerId))
        {
            return Forbid();
        }
        try
        {
            FwoOwner? owner = await apiConnection.SendQueryAsync<FwoOwner?>(OwnerQueries.getOwnerById, new { id = ownerId });
            string extAppId = owner?.ExtAppId?.Trim() ?? "";
            if (owner == null || extAppId.Length == 0)
            {
                return BadRequest(SetAppIsolationRequestValidator.BuildUnknownOwnerError(ownerId));
            }
            DynamicIpLabel appLabel = new(globalConfig.AppLabelKey.Trim(), new LabelValueFormat(globalConfig.AppLabelValueFormat).Value(owner.Name, extAppId));
            List<AppIsolationResult> results = await new AppIsolation(apiConnection, ClientFactory).SetIsolation(appLabel, isolate, VisibleManagementIds(User));
            string outcome = results.Count == 0 ? "no management visible to the caller allows isolation." : string.Join(" ", results.Select(Describe));
            Log.WriteAudit(kAuditTitle, $"App '{owner.Name}' ({extAppId}) {(isolate ? "isolated" : "reverted to visibility only")}: {outcome}",
                Caller.Name, Caller.Dn);
            return Ok(results);
        }
        catch (Exception exception)
        {
            Log.WriteError(kAuditTitle, $"Error while setting the isolation of owner {ownerId}.", exception);
            return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    /// <summary>
    /// Whether the user may isolate the app: an admin any app, a modeller only the apps of the
    /// <c>x-hasura-editable-owners</c> claim. Other roles (e.g. an auditor, who is also a modeller) give no further right.
    /// </summary>
    internal static bool MayActFor(ClaimsPrincipal user, int ownerId) =>
        user.IsInRole(Roles.Admin)
        || (user.IsInRole(Roles.Modeller) && JwtClaimParser.ExtractIntClaimValues(user.Claims, ApplicationAddressQueryBuilder.kEditableOwnersClaim).Contains(ownerId));

    /// <summary>
    /// The managements the user may isolate an app on: null (all) for an admin, else those of the
    /// <c>x-hasura-visible-managements</c> claim, none without the claim.
    /// </summary>
    private static HashSet<int>? VisibleManagementIds(ClaimsPrincipal user) =>
        user.IsInRole(Roles.Admin) ? null : [.. JwtClaimParser.ExtractIntClaimValues(user.Claims, kVisibleManagementsClaim)];

    private static string Describe(AppIsolationResult result) =>
        $"[{result.ManagementName}: {(result.Success ? "ok" : "failed")}, {result.Changed} changed, {result.Unchanged} unchanged, {result.Failed} failed]";
}
