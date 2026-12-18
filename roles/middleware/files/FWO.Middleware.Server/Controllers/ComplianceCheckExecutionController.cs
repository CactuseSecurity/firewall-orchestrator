using FWO.Api.Client;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Compliance;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Logging;
using FWO.Middleware.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FWO.Middleware.Server.Controllers;

/// <summary>
/// Controller class for manually executed compliance checks.
/// </summary>
[Authorize]
[ApiController]
[Tags("Compliance")]
[Route("api/Compliance")]
public class ComplianceCheckExecutionController(ApiConnection apiConnection,
    ComplianceCheckStatusTracker complianceCheckStatusTracker) : ControllerBase
{
    /// <summary>
    /// Runs an initial compliance check and waits for its end.
    /// </summary>
    /// <remarks>
    /// The check is registered like one started with <c>ComplianceCheck/Start</c>, so that it never runs at the same time
    /// as another manually started check. If a check is already queued or running, false is returned at once.
    /// </remarks>
    /// <returns>True when the check completed successfully.</returns>
    [HttpGet("ComplianceCheck")]
    [Authorize(Roles = $"{Roles.Admin}")]
    public async Task<bool> InitialComplianceCheck()
    {
        if (!complianceCheckStatusTracker.TryCreateQueuedJob(out ComplianceCheckJobStatus jobStatus))
        {
            Log.WriteWarning("Initial Compliance Check", $"Compliance check job {jobStatus.JobId} is still active, no further check is started.");
            return false;
        }
        try
        {
            complianceCheckStatusTracker.SetRunning(jobStatus.JobId);
            using GlobalConfig globalConfig = await GlobalConfig.ConstructAsync(apiConnection, true, exitOnFailure: false);
            using UserConfig userConfig = UserConfig.ForGlobalSettings(globalConfig, apiConnection);
            ComplianceCheck complianceCheck = new(userConfig, apiConnection);
            await complianceCheck.RunComplianceCheck(ComplianceCheckType.Variable);
            await complianceCheck.PersistDataAsync();
            complianceCheckStatusTracker.SetSucceeded(jobStatus.JobId);
            return true;
        }
        catch (Exception exception)
        {
            Log.WriteError("Initial Compliance Check", "Error while executing initial compliance check.", exception);
            complianceCheckStatusTracker.SetFailed(jobStatus.JobId, exception.Message);
            return false;
        }
    }
}
