using FWO.Data.Ai;

namespace FWO.Ai.Client;

/// <summary>
/// Has the FWO AI harness (FWO.Ai.Harness) read the AI settings at once, e.g. right after an admin saved them, instead
/// of at its next periodic reading, and tells how the harness applied them.
/// </summary>
public interface IAiSettingsRefreshClient
{
    /// <summary>
    /// Asks the harness to read the AI settings at once and waits for its answer. Only admins may ask for it.
    /// </summary>
    /// <param name="accessTokenProvider">Returns the JWT of the user; null if the user has none</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>How the harness applied the settings it read.</returns>
    /// <exception cref="AgentClientException">The harness refused the request (e.g. the user is no admin), could not be
    /// reached, did not answer in time, or its answer was invalid, see <see cref="AgentClientFailure"/>.</exception>
    Task<AiSettingsApplyResult> RefreshSettingsAsync(Func<CancellationToken, Task<string?>> accessTokenProvider,
        CancellationToken cancellationToken = default);
}
