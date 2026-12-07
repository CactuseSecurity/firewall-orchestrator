using System.Net;

namespace FWO.Ai.Client;

/// <summary>
/// Why a run could not be done.
/// </summary>
public enum AgentClientFailure
{
    /// <summary>
    /// The access token was missing, unusable as bearer token, or rejected by the harness as invalid or expired (401);
    /// logging in again solves all of them.
    /// </summary>
    Unauthorized,

    /// <summary>The user may not use the agent (403).</summary>
    Forbidden,

    /// <summary>Too many runs of the user (429), see <see cref="AgentClientException.RetryAfter"/>.</summary>
    RateLimited,

    /// <summary>The request was too large (413), e.g. a conversation too long to be sent again.</summary>
    RequestTooLarge,

    /// <summary>The harness is not installed or not reachable (connection error, 404, 502, 503, 504).</summary>
    Unavailable,

    /// <summary>The harness failed, e.g. because no AI provider is configured (500 or another status).</summary>
    ServerError,

    /// <summary>
    /// The harness sent nothing for the idle timeout of the client (no response headers, no event and no keep-alive), or
    /// the run was cancelled other than by the caller, e.g. by the timeout of a given HTTP client.
    /// </summary>
    Timeout,

    /// <summary>The response was not a valid AG-UI event stream, or ended without finishing the run.</summary>
    ProtocolError
}

/// <summary>
/// A run could not be done: the harness refused it, could not be reached or broke the protocol.
/// </summary>
public sealed class AgentClientException : Exception
{
    /// <summary>
    /// Creates the exception.
    /// </summary>
    /// <param name="failure">Why the run could not be done</param>
    /// <param name="message">Description of the failure, for the log</param>
    /// <param name="statusCode">HTTP status of the response, if there was one</param>
    /// <param name="retryAfter">Time to wait before the next run, if the harness sent one</param>
    /// <param name="innerException">Cause of the failure</param>
    public AgentClientException(AgentClientFailure failure, string message, HttpStatusCode? statusCode = null,
        TimeSpan? retryAfter = null, Exception? innerException = null) : base(message, innerException)
    {
        Failure = failure;
        StatusCode = statusCode;
        RetryAfter = retryAfter;
    }

    /// <summary>Why the run could not be done.</summary>
    public AgentClientFailure Failure { get; }

    /// <summary>HTTP status of the response, if there was one.</summary>
    public HttpStatusCode? StatusCode { get; }

    /// <summary>Time to wait before the next run, if the harness sent one (Retry-After).</summary>
    public TimeSpan? RetryAfter { get; }

    /// <summary>
    /// Whether the harness certainly did not process the request: the request was not sent (no usable token), the
    /// connection to the harness could not be made, or the harness, or the web server in front of it, refused the request
    /// with an HTTP status other than 502 and 504. The harness starts the response of a run (status 200) no later than
    /// with the first update of its agent, and it sends an update after each tool call before it ends with a failure. A
    /// run refused by the harness therefore did not run any tool call, and it can be sent again. False if the harness may
    /// have started the run, e.g. after a timeout, a connection that broke off, or a 502 or 504 of the web server in front
    /// of the harness: a run answering approvals runs the approved tool calls before the harness starts its response.
    /// </summary>
    public bool NotProcessed { get; init; }
}
