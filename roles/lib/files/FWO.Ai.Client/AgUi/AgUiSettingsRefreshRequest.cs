using FWO.Data.Ai;
using System.Net.Http.Headers;
using System.Text.Json;

namespace FWO.Ai.Client.AgUi;

/// <summary>
/// Settings refresh of the FWO AI harness: asks the harness to read the AI settings at once and answers how it applied
/// them (see <see cref="AiSettingsApplyResult"/>). AG-UI defines no such request.
/// </summary>
internal static class AgUiSettingsRefreshRequest
{
    private const string kBearerScheme = "Bearer";

    private static readonly JsonSerializerOptions kJsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Sends the settings refresh and reads its answer.
    /// </summary>
    /// <param name="httpClient">HTTP client to send the request with, owned by the caller</param>
    /// <param name="refreshEndpoint">Endpoint of the settings refresh</param>
    /// <param name="accessTokenProvider">Returns the JWT of the user; null if the user has none</param>
    /// <param name="timeout">Longest time to wait for the answer</param>
    /// <param name="maxResponseBytes">Maximum size of the answer</param>
    /// <param name="cancellationToken">Cancels the request</param>
    /// <returns>How the harness applied the settings.</returns>
    /// <exception cref="AgentClientException">The token is missing or unusable, the harness refused the request, could
    /// not be reached or did not answer within the timeout, or its answer was too large or no valid result.</exception>
    internal static async Task<AiSettingsApplyResult> SendAsync(HttpClient httpClient, Uri refreshEndpoint,
        Func<CancellationToken, Task<string?>> accessTokenProvider, TimeSpan timeout, long maxResponseBytes, CancellationToken cancellationToken)
    {
        string accessToken = await FwoAgUiTransport.GetAccessTokenAsync(accessTokenProvider, cancellationToken);
        using CancellationTokenSource timeoutCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCancellation.CancelAfter(timeout);
        using HttpRequestMessage request = CreateRequest(refreshEndpoint, accessToken);
        try
        {
            using HttpResponseMessage response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCancellation.Token);
            AgUiFailures.ThrowIfRefused(response, DateTimeOffset.UtcNow);
            return await ReadResultAsync(response, maxResponseBytes, timeoutCancellation.Token);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AgentClientException(AgentClientFailure.Timeout, $"The AI harness did not answer the settings refresh within {timeout}.",
                innerException: exception);
        }
        catch (HttpRequestException exception)
        {
            throw AgUiFailures.Unreachable(exception);
        }
    }

    /// <summary>
    /// Creates the settings refresh: without body (with a known length of zero, as the request passes the Apache of the
    /// middleware) and with the access token as bearer token.
    /// </summary>
    private static HttpRequestMessage CreateRequest(Uri refreshEndpoint, string accessToken)
    {
        HttpRequestMessage request = new(HttpMethod.Post, refreshEndpoint) { Content = new ByteArrayContent(Array.Empty<byte>()) };
        request.Headers.Authorization = new AuthenticationHeaderValue(kBearerScheme, accessToken);
        return request;
    }

    /// <summary>
    /// Reads the result from the answer, at most the given number of bytes.
    /// </summary>
    /// <exception cref="AgentClientException">The answer is too large or no valid result.</exception>
    private static async Task<AiSettingsApplyResult> ReadResultAsync(HttpResponseMessage response, long maxResponseBytes,
        CancellationToken cancellationToken)
    {
        await using Stream body = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using BoundedReadStream boundedBody = new(body, maxResponseBytes);
        try
        {
            AiSettingsApplyResult? result = await JsonSerializer.DeserializeAsync<AiSettingsApplyResult>(boundedBody, kJsonOptions, cancellationToken);
            return result ?? throw AgUiFailures.Protocol("The AI harness answered the settings refresh without result.");
        }
        catch (JsonException exception)
        {
            throw AgUiFailures.Protocol("The AI harness answered the settings refresh with an invalid result.", exception);
        }
    }
}
