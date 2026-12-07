using Microsoft.Extensions.AI;

namespace FWO.Ai.Client;

/// <summary>
/// Creates the chat clients of the FWO agent: <see cref="IChatClient"/>s on the AG-UI endpoint of the FWO AI harness
/// (FWO.Ai.Harness). Each run is sent with the JWT of the user, so the harness and the MCP server behind it apply that
/// user's roles and permissions.
/// </summary>
public interface IFwoAgentChatClientFactory
{
    /// <summary>
    /// Creates a chat client sending its runs with the access token of one user. The chat client is cheap: create one
    /// per user (e.g. per UI session) or per run. It does not need to be disposed; the HTTP client belongs to the factory.
    /// </summary>
    /// <param name="accessTokenProvider">Returns the JWT of the user for each run, refreshed if needed; null if the user
    /// has none, which fails the run with <see cref="AgentClientFailure.Unauthorized"/></param>
    /// <returns>The chat client. Its calls throw an <see cref="AgentClientException"/> for a run that could not be done.</returns>
    IChatClient CreateChatClient(Func<CancellationToken, Task<string?>> accessTokenProvider);

    /// <summary>
    /// Asks the harness to stop a run of the user going on, sent with options of <see cref="AgentConversation.CreateRunOptions"/>.
    /// The harness ends the run on its event stream with what it finished: a model request going on is discarded, a tool
    /// call going on gets a few seconds to finish, and the snapshot of the conversation keeps the user's input and the
    /// finished tool calls (see <see cref="AgentConversation.IsStopped"/>). The run's caller keeps reading its updates,
    /// and drops the connection only if the run does not end within <see cref="FwoAgentChatClientFactory.kStopWaitTime"/>.
    /// </summary>
    /// <param name="runId">Run id of the run</param>
    /// <param name="accessTokenProvider">Returns the JWT of the user; null if the user has none</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>Whether the harness stops the run; false if the run is not going on, e.g. as it has ended or not started yet.</returns>
    /// <exception cref="AgentClientException">The stop request could not be done, see <see cref="AgentClientFailure"/>.</exception>
    Task<bool> StopRunAsync(string runId, Func<CancellationToken, Task<string?>> accessTokenProvider, CancellationToken cancellationToken = default);
}
