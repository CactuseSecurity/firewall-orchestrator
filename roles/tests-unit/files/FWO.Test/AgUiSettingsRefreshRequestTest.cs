using System.Net;
using System.Text;
using FWO.Ai.Client;
using FWO.Ai.Client.AgUi;
using FWO.Data.Ai;
using NUnit.Framework;

namespace FWO.Test;

/// <summary>
/// Tests the settings refresh of the FWO agent chat client factory with a fake handler: the request without body to the
/// endpoint below the middleware server uri with the user's token, the result of the harness, invalid and too large
/// answers, the mapping of refused requests, connection failures, timeouts and cancellation, and the checks of the
/// arguments.
/// </summary>
[TestFixture]
[Parallelizable]
internal class AgUiSettingsRefreshRequestTest
{
    private const string kMiddlewareUri = "https://fwo.example:8888/";
    private const string kRefreshEndpoint = "https://fwo.example:8888/agui/settings/refresh";
    private const string kMiddlewareUriWithPath = "https://fwo.example:8888/fwo";
    private const string kRefreshEndpointBelowPath = "https://fwo.example:8888/fwo/agui/settings/refresh";
    private const string kAccessToken = "header.payload.signature";
    private const string kBearerScheme = "Bearer";
    private const string kJsonMediaType = "application/json";
    private const string kReason = "The credential 5 of the AI provider was not found.";
    private const string kInvalidResultJson = "{\"status\":\"Invalid\",\"detail\":\"" + kReason + "\"}";
    private const string kAppliedResultJson = "{\"status\":\"Applied\",\"detail\":null}";
    private const int kShortTimeoutMilliseconds = 100;
    private const long kSmallResponseLimit = 16;

    private static readonly Uri kMiddlewareServerUri = new(kMiddlewareUri);
    private static readonly TimeSpan kShortTimeout = TimeSpan.FromMilliseconds(kShortTimeoutMilliseconds);
    private static readonly TimeSpan kLongTimeout = TimeSpan.FromSeconds(30);
    private static readonly List<TestCaseData> kRefusals =
    [
        new TestCaseData(HttpStatusCode.Unauthorized, AgentClientFailure.Unauthorized),
        new TestCaseData(HttpStatusCode.Forbidden, AgentClientFailure.Forbidden),
        new TestCaseData(HttpStatusCode.TooManyRequests, AgentClientFailure.RateLimited),
        new TestCaseData(HttpStatusCode.RequestEntityTooLarge, AgentClientFailure.RequestTooLarge),
        new TestCaseData(HttpStatusCode.GatewayTimeout, AgentClientFailure.Unavailable),
        new TestCaseData(HttpStatusCode.ServiceUnavailable, AgentClientFailure.Unavailable),
        new TestCaseData(HttpStatusCode.NotFound, AgentClientFailure.Unavailable),
        new TestCaseData(HttpStatusCode.InternalServerError, AgentClientFailure.ServerError)
    ];
    private static readonly List<string> kInvalidAnswers = ["not json", "null", "{\"status\":\"Unknown\"}", "[]"];

    [Test]
    public async Task RefreshSettingsAsync_PostsWithoutBodyWithTokenAndReturnsResult()
    {
        AgUiFakeHandler handler = CreateHandler(HttpStatusCode.OK, kInvalidResultJson);
        using HttpClient httpClient = new(handler);
        using FwoAgentChatClientFactory factory = new(httpClient, kMiddlewareServerUri);

        AiSettingsApplyResult result = await factory.RefreshSettingsAsync(ProvideToken);

        AgUiRecordedRequest request = handler.Requests.Single();
        Assert.Multiple(() =>
        {
            Assert.That(result.Status, Is.EqualTo(AiSettingsApplyStatus.Invalid));
            Assert.That(result.Detail, Is.EqualTo(kReason));
            Assert.That(request.Method, Is.EqualTo(HttpMethod.Post));
            Assert.That(request.RequestUri?.AbsoluteUri, Is.EqualTo(kRefreshEndpoint));
            Assert.That(request.Authorization?.Scheme, Is.EqualTo(kBearerScheme));
            Assert.That(request.Authorization?.Parameter, Is.EqualTo(kAccessToken));
            Assert.That(request.Body, Is.Empty);
        });
    }

    [Test]
    public async Task RefreshSettingsAsync_WithoutDetail_ReturnsStatusOnly()
    {
        using HttpClient httpClient = new(CreateHandler(HttpStatusCode.OK, kAppliedResultJson));
        using FwoAgentChatClientFactory factory = new(httpClient, kMiddlewareServerUri);

        AiSettingsApplyResult result = await factory.RefreshSettingsAsync(ProvideToken);

        Assert.That(result.Status, Is.EqualTo(AiSettingsApplyStatus.Applied));
        Assert.That(result.Detail, Is.Null);
    }

    [Test]
    public void SettingsRefreshEndpoint_IsBelowTheMiddlewareServerUri()
    {
        using FwoAgentChatClientFactory factory = new(new HttpClient(), new Uri(kMiddlewareUriWithPath));
        using FwoAgentChatClientFactory ownClientFactory = new(new Uri(kMiddlewareUri));

        Assert.That(factory.SettingsRefreshEndpoint.AbsoluteUri, Is.EqualTo(kRefreshEndpointBelowPath));
        Assert.That(ownClientFactory.SettingsRefreshEndpoint.AbsoluteUri, Is.EqualTo(kRefreshEndpoint));
        Assert.That(factory.SettingsRefreshTimeout, Is.EqualTo(FwoAgentChatClientFactory.kSettingsRefreshTimeout));
    }

    [TestCaseSource(nameof(kInvalidAnswers))]
    public async Task RefreshSettingsAsync_InvalidAnswer_ThrowsProtocolError(string answer)
    {
        using HttpClient httpClient = new(CreateHandler(HttpStatusCode.OK, answer));
        using FwoAgentChatClientFactory factory = new(httpClient, kMiddlewareServerUri);

        AgentClientException? exception = await Assert.ThrowsAsync<AgentClientException>(() => factory.RefreshSettingsAsync(ProvideToken));

        Assert.That(exception?.Failure, Is.EqualTo(AgentClientFailure.ProtocolError));
    }

    [Test]
    public async Task SendAsync_AnswerLargerThanLimit_ThrowsProtocolError()
    {
        using HttpClient httpClient = new(CreateHandler(HttpStatusCode.OK, kInvalidResultJson));

        AgentClientException? exception = await Assert.ThrowsAsync<AgentClientException>(() =>
            AgUiSettingsRefreshRequest.SendAsync(httpClient, new Uri(kRefreshEndpoint), ProvideToken, kLongTimeout, kSmallResponseLimit, CancellationToken.None));

        Assert.That(exception?.Failure, Is.EqualTo(AgentClientFailure.ProtocolError));
    }

    [TestCaseSource(nameof(kRefusals))]
    public async Task RefreshSettingsAsync_Refused_ThrowsTheFailureOfTheStatus(HttpStatusCode statusCode, AgentClientFailure failure)
    {
        using HttpClient httpClient = new(AgUiFakeHandler.WithStatus(statusCode));
        using FwoAgentChatClientFactory factory = new(httpClient, kMiddlewareServerUri);

        AgentClientException? exception = await Assert.ThrowsAsync<AgentClientException>(() => factory.RefreshSettingsAsync(ProvideToken));

        Assert.That(exception?.Failure, Is.EqualTo(failure));
        Assert.That(exception?.StatusCode, Is.EqualTo(statusCode));
    }

    [Test]
    public async Task RefreshSettingsAsync_HarnessNotReachable_ThrowsUnavailable()
    {
        using HttpClient httpClient = new(AgUiFakeHandler.Throwing(new HttpRequestException("connection refused")));
        using FwoAgentChatClientFactory factory = new(httpClient, kMiddlewareServerUri);

        AgentClientException? exception = await Assert.ThrowsAsync<AgentClientException>(() => factory.RefreshSettingsAsync(ProvideToken));

        Assert.That(exception?.Failure, Is.EqualTo(AgentClientFailure.Unavailable));
    }

    [Test]
    public async Task RefreshSettingsAsync_HarnessSilentForTimeout_ThrowsTimeout()
    {
        using HttpClient httpClient = new(AgUiFakeHandler.Hanging());
        using FwoAgentChatClientFactory factory = new(httpClient, kMiddlewareServerUri) { SettingsRefreshTimeout = kShortTimeout };

        AgentClientException? exception = await Assert.ThrowsAsync<AgentClientException>(() => factory.RefreshSettingsAsync(ProvideToken));

        Assert.That(exception?.Failure, Is.EqualTo(AgentClientFailure.Timeout));
    }

    [Test]
    public async Task RefreshSettingsAsync_CancelledByCaller_ThrowsOperationCanceled()
    {
        using HttpClient httpClient = new(AgUiFakeHandler.Hanging());
        using FwoAgentChatClientFactory factory = new(httpClient, kMiddlewareServerUri);
        using CancellationTokenSource cancellation = new();

        Task<AiSettingsApplyResult> refresh = factory.RefreshSettingsAsync(ProvideToken, cancellation.Token);
        await cancellation.CancelAsync();

        await Assert.CatchAsync<OperationCanceledException>(async () => await refresh);
    }

    [Test]
    public async Task RefreshSettingsAsync_WithoutToken_ThrowsUnauthorizedWithoutRequest()
    {
        AgUiFakeHandler handler = CreateHandler(HttpStatusCode.OK, kAppliedResultJson);
        using HttpClient httpClient = new(handler);
        using FwoAgentChatClientFactory factory = new(httpClient, kMiddlewareServerUri);

        AgentClientException? exception = await Assert.ThrowsAsync<AgentClientException>(() =>
            factory.RefreshSettingsAsync(_ => Task.FromResult<string?>(null)));

        Assert.That(exception?.Failure, Is.EqualTo(AgentClientFailure.Unauthorized));
        Assert.That(handler.Requests, Is.Empty);
    }

    [Test]
    public async Task RefreshSettingsAsync_WithoutTokenProviderOrAfterDispose_Throws()
    {
        using HttpClient httpClient = new(CreateHandler(HttpStatusCode.OK, kAppliedResultJson));
        FwoAgentChatClientFactory factory = new(httpClient, kMiddlewareServerUri);

        await Assert.ThrowsAsync<ArgumentNullException>(() => factory.RefreshSettingsAsync(null!));
        factory.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => factory.RefreshSettingsAsync(ProvideToken));
    }

    /// <summary>
    /// Creates a handler answering with the given status and JSON body.
    /// </summary>
    private static AgUiFakeHandler CreateHandler(HttpStatusCode statusCode, string body)
    {
        return AgUiFakeHandler.WithStatus(statusCode, response => response.Content = new StringContent(body, Encoding.UTF8, kJsonMediaType));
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
