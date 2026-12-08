using FWO.Ai.Harness.Settings;
using FWO.Data.Ai;
using Microsoft.AspNetCore.Mvc;

namespace FWO.Ai.Harness.Hosting;

/// <summary>
/// Settings refresh of the harness server at <see cref="HarnessServerSetup.kSettingsRefreshPath"/>, below the AG-UI path:
/// reads the AI settings at once instead of at the next periodic reading, e.g. right after an admin saved them in the UI,
/// and answers how the harness applied them (<see cref="AiSettingsApplyResult"/>), so that the UI can show it. Only admins
/// may request it, as only they may change the settings. The request has no body; the answer is one small object.
/// </summary>
internal static class AiSettingsRefreshEndpoint
{
    /// <summary>Maximum request body size of a settings refresh: the request has no body.</summary>
    internal const long kMaxRequestBodyBytes = 0;

    /// <summary>
    /// Requests a reading of the settings and waits for its result, at most <see cref="HarnessSettings.SettingsRefreshWaitTime"/>.
    /// </summary>
    /// <param name="trigger">Requests the reading of the settings</param>
    /// <param name="settings">Settings of the harness server, naming the wait time</param>
    /// <param name="requestAborted">Cancelled when the client drops the request</param>
    /// <returns>200 with the <see cref="AiSettingsApplyResult"/> of the reading; 504 if the reading did not finish in
    /// time (it still applies the settings when it does); 503 if the harness stops before.</returns>
    internal static async Task<IResult> RefreshAsync([FromServices] AiSettingsRefreshTrigger trigger, [FromServices] HarnessSettings settings,
        CancellationToken requestAborted)
    {
        try
        {
            AiSettingsApplyResult result = await trigger.RequestRefreshAsync().WaitAsync(settings.SettingsRefreshWaitTime, requestAborted);
            return Results.Ok(result);
        }
        catch (TimeoutException)
        {
            return Results.StatusCode(StatusCodes.Status504GatewayTimeout);
        }
        catch (OperationCanceledException) when (!requestAborted.IsCancellationRequested)
        {
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }
}
