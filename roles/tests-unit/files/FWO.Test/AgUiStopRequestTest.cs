using System.Net;
using System.Text.Json;
using FWO.Ai.Client;
using FWO.Ai.Client.AgUi;
using NUnit.Framework;

namespace FWO.Test;

/// <summary>
/// Tests the stop request of the FWO agent chat client factory with a fake handler: the request to the stop endpoint
/// below the middleware server uri with the run id and the user's token, a run the harness does not know, the mapping of
/// refused requests, connection failures, timeouts and cancellation, and the checks of the arguments.
/// </summary>
[TestFixture]
[Parallelizable]
internal class AgUiStopRequestTest
{
    private const string kMiddlewareUri = "https://fwo.example:8888/";
    private const string kStopEndpoint = "https://fwo.example:8888/agui/stop";
    private const string kMiddlewareUriWithPath = "https://fwo.example:8888/fwo";
    private const string kStopEndpointBelowPath = "https://fwo.example:8888/fwo/agui/stop";
    private const string kAccessToken = "header.payload.signature";
    private const string kRunId = "run_0123456789abcdef";
    private const string kBearerScheme = "Bearer";
    private const string kJsonMediaType = "application/json";
    private const int kShortTimeoutMilliseconds = 100;

    private static readonly Uri kMiddlewareServerUri = new(kMiddlewareUri);
    private static readonly TimeSpan kShortTimeout = TimeSpan.FromMilliseconds(kShortTimeoutMilliseconds);
    private static readonly List<TestCaseData> kRefusals =
    [
        new TestCaseData(HttpStatusCode.Unauthorized, AgentClientFailure.Unauthorized),
        new TestCaseData(HttpStatusCode.Forbidden, AgentClientFailure.Forbidden),
        new TestCaseData(HttpStatusCode.TooManyRequests, AgentClientFailure.RateLimited),
        new TestCaseData(HttpStatusCode.BadRequest, AgentClientFailure.ServerError),
        new TestCaseData(HttpStatusCode.ServiceUnavailable, AgentClientFailure.Unavailable)
    ];

    [Test]
    public async Task StopRunAsync_RunGoingOn_PostsRunIdWithTokenAndReturnsTrue()
    {
        AgUiFakeHandler handler = AgUiFakeHandler.WithStatus(HttpStatusCode.Accepted);
        using HttpClient httpClient = new(handler);
        using FwoAgentChatClientFactory factory = new(httpClient, kMiddlewareServerUri);

        bool stopping = await factory.StopRunAsync(kRunId, ProvideToken);

        AgUiRecordedRequest request = handler.Requests.Single();
        using JsonDocument body = JsonDocument.Parse(request.Body);
        Assert.Multiple(() =>
        {
            Assert.That(stopping, Is.True);
            Assert.That(request.Method, Is.EqualTo(HttpMethod.Post));
            Assert.That(request.RequestUri?.AbsoluteUri, Is.EqualTo(kStopEndpoint));
            Assert.That(request.Authorization?.Scheme, Is.EqualTo(kBearerScheme));
            Assert.That(request.Authorization?.Parameter, Is.EqualTo(kAccessToken));
            Assert.That(request.ContentType, Is.EqualTo(kJsonMediaType));
            Assert.That(body.RootElement.GetProperty(AgUiStopRequest.kRunIdProperty).GetString(), Is.EqualTo(kRunId));
        });
    }

    [Test]
    public void StopEndpoint_IsBelowTheMiddlewareServerUri()
    {
        using FwoAgentChatClientFactory factory = new(new HttpClient(), new Uri(kMiddlewareUriWithPath));

        Assert.That(factory.StopEndpoint.AbsoluteUri, Is.EqualTo(kStopEndpointBelowPath));
    }

    [Test]
    public async Task StopRunAsync_RunNotGoingOn_ReturnsFalse()
    {
        using HttpClient httpClient = new(AgUiFakeHandler.WithStatus(HttpStatusCode.NotFound));
        using FwoAgentChatClientFactory factory = new(httpClient, kMiddlewareServerUri);

        Assert.That(await factory.StopRunAsync(kRunId, ProvideToken), Is.False);
    }

    [TestCaseSource(nameof(kRefusals))]
    public async Task StopRunAsync_Refused_ThrowsTheFailureOfTheStatus(HttpStatusCode statusCode, AgentClientFailure failure)
    {
        using HttpClient httpClient = new(AgUiFakeHandler.WithStatus(statusCode));
        using FwoAgentChatClientFactory factory = new(httpClient, kMiddlewareServerUri);

        AgentClientException? exception = await Assert.ThrowsAsync<AgentClientException>(() => factory.StopRunAsync(kRunId, ProvideToken));

        Assert.That(exception?.Failure, Is.EqualTo(failure));
        Assert.That(exception?.StatusCode, Is.EqualTo(statusCode));
    }

    [Test]
    public async Task StopRunAsync_HarnessNotReachable_ThrowsUnavailable()
    {
        using HttpClient httpClient = new(AgUiFakeHandler.Throwing(new HttpRequestException("connection refused")));
        using FwoAgentChatClientFactory factory = new(httpClient, kMiddlewareServerUri);

        AgentClientException? exception = await Assert.ThrowsAsync<AgentClientException>(() => factory.StopRunAsync(kRunId, ProvideToken));

        Assert.That(exception?.Failure, Is.EqualTo(AgentClientFailure.Unavailable));
    }

    [Test]
    public async Task SendAsync_HarnessSilentForTimeout_ThrowsTimeout()
    {
        using HttpClient httpClient = new(AgUiFakeHandler.Hanging());

        AgentClientException? exception = await Assert.ThrowsAsync<AgentClientException>(() =>
            AgUiStopRequest.SendAsync(httpClient, new Uri(kStopEndpoint), kRunId, ProvideToken, kShortTimeout, CancellationToken.None));

        Assert.That(exception?.Failure, Is.EqualTo(AgentClientFailure.Timeout));
    }

    [Test]
    public async Task StopRunAsync_CancelledByCaller_ThrowsOperationCanceled()
    {
        using HttpClient httpClient = new(AgUiFakeHandler.Hanging());
        using FwoAgentChatClientFactory factory = new(httpClient, kMiddlewareServerUri);
        using CancellationTokenSource cancellation = new();

        Task<bool> stop = factory.StopRunAsync(kRunId, ProvideToken, cancellation.Token);
        await cancellation.CancelAsync();

        await Assert.CatchAsync<OperationCanceledException>(async () => await stop);
    }

    [Test]
    public async Task StopRunAsync_WithoutToken_ThrowsUnauthorizedWithoutRequest()
    {
        AgUiFakeHandler handler = AgUiFakeHandler.WithStatus(HttpStatusCode.Accepted);
        using HttpClient httpClient = new(handler);
        using FwoAgentChatClientFactory factory = new(httpClient, kMiddlewareServerUri);

        AgentClientException? exception = await Assert.ThrowsAsync<AgentClientException>(() =>
            factory.StopRunAsync(kRunId, _ => Task.FromResult<string?>(null)));

        Assert.That(exception?.Failure, Is.EqualTo(AgentClientFailure.Unauthorized));
        Assert.That(handler.Requests, Is.Empty);
    }

    [Test]
    public async Task StopRunAsync_WithInvalidArgumentsOrAfterDispose_Throws()
    {
        using HttpClient httpClient = new(AgUiFakeHandler.WithStatus(HttpStatusCode.Accepted));
        FwoAgentChatClientFactory factory = new(httpClient, kMiddlewareServerUri);

        await Assert.ThrowsAsync<ArgumentException>(() => factory.StopRunAsync(" ", ProvideToken));
        await Assert.ThrowsAsync<ArgumentNullException>(() => factory.StopRunAsync(kRunId, null!));
        factory.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => factory.StopRunAsync(kRunId, ProvideToken));
    }

    /// <summary>
    /// Returns the access token of the test user.
    /// </summary>
    private static Task<string?> ProvideToken(CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        return Task.FromResult<string?>(kAccessToken);
    }
}
