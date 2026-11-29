using AGUI.Abstractions;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FWO.Ai.Client.AgUi;

/// <summary>
/// Stop request of the FWO AI harness: asks the harness to stop a run of the user going on, named by the run id the
/// caller chose (see <see cref="AgentConversation.CreateRunOptions"/>). AG-UI defines no such request. The harness ends
/// the run on its own event stream with what it finished: the snapshot of the conversation and RUN_FINISHED with the
/// outcome cancelled (see <see cref="AgentConversation.IsStopped"/>).
/// </summary>
internal static class AgUiStopRequest
{
    /// <summary>Property of the request body naming the run. Keep in step with RunStopRequest of the harness.</summary>
    internal const string kRunIdProperty = "runId";

    private const string kBearerScheme = "Bearer";
    private const string kJsonMediaType = "application/json";

    /// <summary>
    /// Sends the stop request.
    /// </summary>
    /// <param name="httpClient">HTTP client to send the request with, owned by the caller</param>
    /// <param name="stopEndpoint">Endpoint of the stop request</param>
    /// <param name="runId">Run id of the run to stop</param>
    /// <param name="accessTokenProvider">Returns the JWT of the user; null if the user has none</param>
    /// <param name="timeout">Longest time to wait for the answer</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>Whether the harness stops the run; false if the run is not going on, e.g. as it has ended.</returns>
    /// <exception cref="AgentClientException">The token is missing or unusable, the harness refused the request, could
    /// not be reached or did not answer within the timeout.</exception>
    internal static async Task<bool> SendAsync(HttpClient httpClient, Uri stopEndpoint, string runId,
        Func<CancellationToken, Task<string?>> accessTokenProvider, TimeSpan timeout, CancellationToken cancellationToken)
    {
        string accessToken = await FwoAgUiTransport.GetAccessTokenAsync(accessTokenProvider, cancellationToken);
        using CancellationTokenSource timeoutCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCancellation.CancelAfter(timeout);
        using HttpRequestMessage request = CreateRequest(stopEndpoint, runId, accessToken);
        try
        {
            using HttpResponseMessage response = await httpClient.SendAsync(request, timeoutCancellation.Token);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return false;
            }
            AgUiFailures.ThrowIfRefused(response, DateTimeOffset.UtcNow);
            return true;
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AgentClientException(AgentClientFailure.Timeout, $"The AI harness did not answer the stop request within {timeout}.",
                innerException: exception);
        }
        catch (HttpRequestException exception)
        {
            throw new AgentClientException(AgentClientFailure.Unavailable, "The AI harness could not be reached.", innerException: exception);
        }
    }

    /// <summary>
    /// Creates the stop request: the run id as JSON (with a known length, as the request passes the Apache of the
    /// middleware) and the access token as bearer token.
    /// </summary>
    private static HttpRequestMessage CreateRequest(Uri stopEndpoint, string runId, string accessToken)
    {
        JsonObject body = new() { [kRunIdProperty] = runId };
        ByteArrayContent content = new(JsonSerializer.SerializeToUtf8Bytes(body, AGUIJsonSerializerContext.Default.JsonObject));
        content.Headers.ContentType = new MediaTypeHeaderValue(kJsonMediaType);
        HttpRequestMessage request = new(HttpMethod.Post, stopEndpoint) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue(kBearerScheme, accessToken);
        return request;
    }
}
