using FWO.Api.Client;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.ExternalSystems.FirewallWrite;
using FWO.Logging;
using FWO.Middleware.Server.Requests;
using FWO.Middleware.Server.Responses;
using FWO.Middleware.Server.Services;
using FWO.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace FWO.Middleware.Server.Controllers;

/// <summary>
/// Removes the objects FWO wrote from a test management (danger zone of the management settings): the rules with a
/// connection marker in the rule sets FWO created, those rule sets when they hold no other rule, the IP lists FWO created
/// that no remaining rule uses, and optionally the labels FWO created from the workloads. Only for managements whose
/// vendor supports it (Illumio) and whose device specific setting <c>testManagementResetAllowed</c> is set at the
/// management. Admins only.
/// </summary>
[Authorize]
[ApiController]
[Route("api/[controller]")]
public class TestManagementResetController(ApiConnection apiConnection, GlobalConfig globalConfig) : ControllerBase
{
    private const string kLogTitle = "Test Management Reset";
    private const string kNoMarker = "No connection marker is configured (modelling settings), so no rule can be told an FWO rule.";

    /// <summary>
    /// The managements a removal is running on. The expensive policy limits the removals of a user, so only the management
    /// counts here: one removal each.
    /// </summary>
    private static readonly KeyedAsyncLock<int> RunningRemovals = new(maxKeysPerOwner: int.MaxValue);

    private AuditActor Caller => AuditActor.FromClaims(User);

    /// <summary>Creates the vendor clients; replaced by tests.</summary>
    internal IFirewallWriteClientFactory? ClientFactory { get; init; }

    /// <summary>
    /// Lists the objects FWO wrote to a test management, which a removal would delete. Nothing is changed.
    /// </summary>
    /// <remarks>
    /// Requires the <c>admin</c> role. A management that does not exist, does not support the removal or does not have the
    /// setting <c>testManagementResetAllowed</c> gives <c>400</c>. The objects are ordered by kind (rules, rule sets, IP
    /// lists, workload labels), then by container, name and id; <c>options.limit</c> and <c>options.offset</c> page them,
    /// and the <c>X-Has-More</c> header tells whether more follow. A failure to read the management gives <c>502</c>; without
    /// a configured connection marker the answer is <c>409</c>.
    /// </remarks>
    /// <param name="request">Management and options of the preview.</param>
    /// <returns>One page of the objects.</returns>
    [HttpPost("Preview")]
    [Authorize(Roles = Roles.Admin)]
    [AggregatedValidationErrors]
    [EnableRateLimiting(ApiRateLimiting.kExpensivePolicy)]
    [RequestSizeLimit(ApiRateLimiting.kMaxExpensiveRequestBodyBytes)]
    [ProducesResponseType(typeof(List<TestResetObject>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(RequestValidationErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult<List<TestResetObject>>> Preview([FromBody] TestManagementResetPreviewRequest? request)
    {
        RequestValidationErrorResponse validationErrors = TestManagementResetRequestValidator.ValidatePreview(request);
        if (validationErrors.Errors.Count > 0)
        {
            return BadRequest(validationErrors);
        }
        if (MissingMarker() is ObjectResult missingMarker)
        {
            return missingMarker;
        }
        int managementId = request!.ManagementId!.Value;
        try
        {
            TestManagementReset reset = new(apiConnection, ClientFactory);
            Management? management = await reset.AllowedManagement(managementId);
            if (management == null)
            {
                return BadRequest(TestManagementResetRequestValidator.BuildNotATestManagementError(managementId));
            }
            List<TestResetObject> objects = await reset.Preview(management, ConnectionMarker(), request.Options.RemoveAppLabels ?? false);
            ListPage<TestResetObject> page = ListPage<TestResetObject>.FromOrderedItems(objects,
                request.Options.Limit ?? TestManagementResetLimits.kMaxPreviewLimit, request.Options.Offset);
            ListPaging.SetHasMoreHeader(HttpContext, page.HasMore);
            return Ok(page.Items);
        }
        catch (FirewallWriteException exception)
        {
            Log.WriteWarning(kLogTitle, $"Preview on management {managementId} failed: {exception.Message}");
            return Problem(detail: exception.Message, statusCode: StatusCodes.Status502BadGateway);
        }
        catch (Exception exception)
        {
            Log.WriteError(kLogTitle, $"Error while previewing the removal on management {managementId}.", exception);
            return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    /// <summary>
    /// Deletes the previewed objects that still are objects FWO wrote to a test management.
    /// </summary>
    /// <remarks>
    /// Requires the <c>admin</c> role and the name of the management typed as confirmation (<c>400</c> otherwise, as for
    /// a management that may not be reset). Objects created since the preview stay: only the named ids are deleted, a rule
    /// set only if all its rules are named, an IP list only if no remaining rule uses it. Rules, rule sets and IP lists are
    /// deleted in the draft policy and exactly these changes are provisioned, with the description "FWO test reset by
    /// &lt;user&gt;"; if provisioning fails, the deletions are reverted. The labels are then taken off the named workloads,
    /// except for workloads with a label that a remaining rule set or rule uses, which are reported as failed.
    /// The removal is written to the audit log and raises an alert. A failure to read the management gives <c>502</c>.
    /// Only one removal runs on a management at a time: while one is running, and without a configured connection marker,
    /// the answer is <c>409</c> and nothing is changed. A removal goes on if the caller stops waiting for the answer.
    /// The answer holds at most as many objects as were named.
    /// </remarks>
    /// <param name="request">Management, confirmation and the ids of the objects to delete.</param>
    /// <returns>The deleted, failed and skipped objects.</returns>
    [HttpPost("Execute")]
    [Authorize(Roles = Roles.Admin)]
    [AggregatedValidationErrors]
    [EnableRateLimiting(ApiRateLimiting.kExpensivePolicy)]
    [RequestSizeLimit(ApiRateLimiting.kMaxExpensiveRequestBodyBytes)]
    [ProducesResponseType(typeof(TestManagementResetResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(RequestValidationErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult<TestManagementResetResult>> Execute([FromBody] TestManagementResetExecuteRequest? request)
    {
        RequestValidationErrorResponse validationErrors = TestManagementResetRequestValidator.ValidateExecute(request);
        if (validationErrors.Errors.Count > 0)
        {
            return BadRequest(validationErrors);
        }
        if (MissingMarker() is ObjectResult missingMarker)
        {
            return missingMarker;
        }
        int managementId = request!.ManagementId!.Value;
        try
        {
            TestManagementReset reset = new(apiConnection, ClientFactory);
            Management? management = await reset.AllowedManagement(managementId);
            if (management == null)
            {
                return BadRequest(TestManagementResetRequestValidator.BuildNotATestManagementError(managementId));
            }
            if (!string.Equals(request.ConfirmName, management.Name, StringComparison.Ordinal))
            {
                return BadRequest(TestManagementResetRequestValidator.BuildConfirmNameMismatchError());
            }
            string caller = CallerName.Of(User);
            using IDisposable? removal = RunningRemovals.TryAcquireImmediately(managementId, caller);
            if (removal == null)
            {
                return Problem(detail: $"A removal is already running on the management '{management.Name}'. Wait until it has finished, then preview " +
                    "the objects again.", statusCode: StatusCodes.Status409Conflict);
            }
            TestManagementResetResult result = await reset.Execute(management, ConnectionMarker(), request.ObjectIds!, $"FWO test reset by {caller}");
            await Report(management, caller, result);
            return Ok(result);
        }
        catch (FirewallWriteException exception)
        {
            Log.WriteWarning(kLogTitle, $"Removal on management {managementId} failed: {exception.Message}");
            return Problem(detail: exception.Message, statusCode: StatusCodes.Status502BadGateway);
        }
        catch (Exception exception)
        {
            Log.WriteError(kLogTitle, $"Error while removing the objects of FWO from management {managementId}.", exception);
            return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }

    /// <summary>The configured connection marker, empty if there is none.</summary>
    private string ConnectionMarker() => globalConfig.ModModelledMarker?.Trim() ?? "";

    /// <summary>The answer if no connection marker is configured, so that no rule can be told an FWO rule; else null.</summary>
    private ObjectResult? MissingMarker() =>
        ConnectionMarker().Length == 0 ? Problem(detail: kNoMarker, statusCode: StatusCodes.Status409Conflict) : null;

    /// <summary>Writes the removal to the audit log and raises an alert for it.</summary>
    private async Task Report(Management management, string caller, TestManagementResetResult result)
    {
        string removal = $"the objects of FWO from the test management '{management.Name}' (id {management.Id}): {result.Message}";
        Log.WriteAudit(kLogTitle, $"Removed {removal}", Caller.Name, Caller.Dn);
        string description = $"{caller} removed {removal}";
        await AlertHelper.SetAlert(apiConnection, kLogTitle, description, GlobalConst.kTestManagementReset, AlertCode.TestManagementReset,
            new AlertHelper.AdditionalAlertData { MgmtId = management.Id, CompareDesc = true });
    }
}
