using FWO.Ai.Harness.Providers;
using FWO.Basics.Exceptions;
using FWO.Basics.OAuth;
using FWO.Data.Ai;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using System.ClientModel.Primitives;
using System.Net;
using System.Text;
using AnthropicClientOptions = Anthropic.Core.ClientOptions;
using GoogleClientOptions = Google.GenAI.Types.ClientOptions;

namespace FWO.Ai.Tests;

/// <summary>
/// Tests that the provider clients log the error answers of the AI provider with the URL of the request: the OpenAI
/// client through <see cref="ProviderErrorLoggingPolicy"/>, the Ollama, Anthropic and Google clients through
/// <see cref="ProviderErrorLoggingHandler"/>. The SDKs still read the content of the answer and fail as without the log,
/// and nothing is logged for a successful answer. A stub on a loopback port stands in for the providers.
/// </summary>
[TestFixture]
internal class HarnessProviderErrorLoggingTest
{
    private const string kModel = "test-model";
    private const string kApiKey = "sk-harness-test-key-4711";
    private const string kPrompt = "Hello";
    private const string kAnswer = "stub answer";
    private const string kLoopbackUrlWithFreePort = "http://127.0.0.1:0";
    private const string kCatchAllPath = "/{**path}";
    private const string kTokenPath = "/realms/fwo/protocol/openid-connect/token";
    private const string kOpenAiBasePath = "v1/";
    private const string kJsonContentType = "application/json";
    private const string kAccessToken = "access-token-1";
    private const string kClientId = "fwo-ai-client";
    private const string kClientSecret = "oauth-client-secret-4711";
    private const string kPipelineUri = "http://127.0.0.1:1/v1/chat/completions";
    private const string kOllamaEndpoint = "http://ollama.example.com:11434/";
    private const string kErrorContent = """{"error":{"message":"The model `test-model` does not exist","type":"invalid_request_error","code":"model_not_found"}}""";
    private const string kRefusedTokenContent = """{"error":{"message":"token expired","type":"invalid_request_error","code":"invalid_token"}}""";
    private const string kServerErrorContent = "upstream failed";
    private const string kHtmlContentType = "text/html";
    private const string kEventStreamContentType = "text/event-stream";
    private const string kGatewayPage = "<html><body>Request blocked by the gateway</body></html>";
    private const string kGatewayError = """{"error":{"code":"policy","message":"blocked by the gateway"}}""";
    private const string kOpenAiEventStream = """
        data: {"id":"chatcmpl-stub","object":"chat.completion.chunk","created":1700000000,"model":"test-model","choices":[{"index":0,"delta":{"role":"assistant","content":"stub answer"},"finish_reason":"stop"}]}

        data: [DONE]


        """;
    private const string kReasoningEffortError = "Function tools with reasoning_effort are not supported for gpt-6-luna in /v1/chat/completions. "
        + "To use function tools, use /v1/responses or set reasoning_effort to 'none'.";
    private const string kGatewayErrorEventStream = $"data: {{\"error\": \"{kReasoningEffortError}\", \"object\": \"error\"}}\n\ndata: [DONE]\n\n";
    private const string kUmlautContent = "Zugriff verweigert: Größe überschritten ";
    private const char kFiller = 'x';
    private const long kTooLongContentLength = ProviderErrorLog.kMaxReadContentLength + 1;
    private const int kContextWindowTokens = 8192;
    private const long kTokenLifetimeSeconds = 3600;
    private const int kFirstChatRequest = 0;
    private const int kExpectedTokenRequestsAfterRenewal = 2;
    private const string kOpenAiResponse = """
        {
          "id": "chatcmpl-stub",
          "object": "chat.completion",
          "created": 1700000000,
          "model": "test-model",
          "choices": [ { "index": 0, "message": { "role": "assistant", "content": "stub answer" }, "finish_reason": "stop" } ],
          "usage": { "prompt_tokens": 1, "completion_tokens": 1, "total_tokens": 2 }
        }
        """;
    private const string kResponsesResponse = """
        {
          "id": "resp_stub",
          "object": "response",
          "created_at": 1700000000,
          "status": "completed",
          "model": "test-model",
          "output": [ { "id": "msg_stub", "type": "message", "status": "completed", "role": "assistant",
                        "content": [ { "type": "output_text", "text": "stub answer", "annotations": [] } ] } ],
          "usage": { "input_tokens": 1, "output_tokens": 1, "total_tokens": 2 }
        }
        """;
    private const string kResponsesErrorEventStream =
        "event: error\ndata: {\"type\":\"error\",\"sequence_number\":0,\"code\":\"invalid_request_error\",\"message\":\"" + kReasoningEffortError + "\",\"param\":null}\n\n";
    private const string kResponsesFailedEventStream =
        "event: response.failed\ndata: {\"type\":\"response.failed\",\"sequence_number\":0,\"response\":{\"id\":\"resp_failed\",\"object\":\"response\","
        + "\"created_at\":1700000000,\"status\":\"failed\",\"model\":\"test-model\",\"output\":[],\"error\":{\"code\":\"server_error\",\"message\":\""
        + kServerErrorContent + "\"}}}\n\n";
    private const string kResponsesIncompleteEventStream =
        "event: response.created\ndata: {\"type\":\"response.created\",\"sequence_number\":0,\"response\":{\"id\":\"resp_incomplete\",\"object\":\"response\","
        + "\"created_at\":1700000000,\"status\":\"in_progress\",\"model\":\"test-model\",\"output\":[]}}\n\n"
        + "event: response.incomplete\ndata: {\"type\":\"response.incomplete\",\"sequence_number\":1,\"response\":{\"id\":\"resp_incomplete\",\"object\":\"response\","
        + "\"created_at\":1700000000,\"status\":\"incomplete\",\"model\":\"test-model\",\"output\":[],\"incomplete_details\":{\"reason\":\"max_output_tokens\"}}}\n\n";
    private const string kAnthropicResponse = """
        {
          "id": "msg_stub",
          "type": "message",
          "role": "assistant",
          "model": "test-model",
          "content": [ { "type": "text", "text": "stub answer" } ],
          "stop_reason": "end_turn",
          "stop_sequence": null,
          "usage": { "input_tokens": 1, "output_tokens": 1 }
        }
        """;
    private const string kGoogleResponse = """
        {
          "candidates": [ { "content": { "role": "model", "parts": [ { "text": "stub answer" } ] }, "finishReason": "STOP", "index": 0 } ],
          "usageMetadata": { "promptTokenCount": 1, "candidatesTokenCount": 1, "totalTokenCount": 2 }
        }
        """;

    private static readonly TimeSpan kRequestTimeout = TimeSpan.FromSeconds(42);

    /// <summary>
    /// Verifies for each provider, streamed or not, that an error answer is logged once with the URL the SDK built and
    /// with the content of the answer, never with the API key, and that the SDK fails exactly as without the log, i.e.
    /// it still reads the content the log buffered.
    /// </summary>
    [TestCase(AiProvider.Ollama, "", false)]
    [TestCase(AiProvider.Ollama, "", true)]
    [TestCase(AiProvider.OpenAi, kOpenAiBasePath, false)]
    [TestCase(AiProvider.OpenAi, kOpenAiBasePath, true)]
    [TestCase(AiProvider.OpenAiResponses, kOpenAiBasePath, false)]
    [TestCase(AiProvider.OpenAiResponses, kOpenAiBasePath, true)]
    [TestCase(AiProvider.Anthropic, "", false)]
    [TestCase(AiProvider.Anthropic, "", true)]
    [TestCase(AiProvider.Google, "", false)]
    [TestCase(AiProvider.Google, "", true)]
    public async Task Create_WithLoggerFactory_LogsErrorAnswerAndFailsAsWithoutLog(AiProvider provider, string basePath, bool streaming)
    {
        ProviderStub stub = new(_ => Results.Text(kErrorContent, kJsonContentType, statusCode: StatusCodes.Status404NotFound));
        await using WebApplication app = await stub.Start();
        AiProviderSettings settings = CreateSettings(provider, new Uri(McpTestServer.GetBaseAddress(app), basePath));
        RecordingLoggerFactory loggerFactory = new();

        Exception failureWithoutLog = await CatchFailure(settings, null, streaming);
        Exception failureWithLog = await CatchFailure(settings, loggerFactory, streaming);

        string expectedUrl = McpTestServer.GetBaseAddress(app).GetLeftPart(UriPartial.Authority) + stub.ChatPaths.Last();
        string logEntry = GetErrorLogEntries(loggerFactory).Single();
        Assert.Multiple(() =>
        {
            Assert.That(failureWithLog.GetType(), Is.EqualTo(failureWithoutLog.GetType()));
            Assert.That(failureWithLog.Message, Is.EqualTo(failureWithoutLog.Message));
            Assert.That(logEntry, Is.EqualTo(
                $"The AI provider {provider} answered POST {expectedUrl} for the model {kModel} with HTTP 404 Not Found: {kErrorContent}"));
            Assert.That(logEntry, Does.Not.Contain(kApiKey));
        });
    }

    /// <summary>
    /// Verifies that nothing is logged for a successful answer, which the client still gets.
    /// </summary>
    [TestCase(AiProvider.Ollama, "")]
    [TestCase(AiProvider.OpenAi, kOpenAiBasePath)]
    [TestCase(AiProvider.OpenAiResponses, kOpenAiBasePath)]
    [TestCase(AiProvider.Anthropic, "")]
    [TestCase(AiProvider.Google, "")]
    public async Task Create_WithLoggerFactory_LogsNothingForSuccessfulAnswer(AiProvider provider, string basePath)
    {
        ProviderStub stub = new(_ => CreateSuccessAnswer(provider));
        await using WebApplication app = await stub.Start();
        AiProviderSettings settings = CreateSettings(provider, new Uri(McpTestServer.GetBaseAddress(app), basePath));
        RecordingLoggerFactory loggerFactory = new();
        using IChatClient chatClient = ChatClientFactory.Create(settings, loggerFactory);

        ChatResponse response = await chatClient.GetResponseAsync(kPrompt);

        Assert.Multiple(() =>
        {
            Assert.That(response.Text, Is.EqualTo(kAnswer));
            Assert.That(GetErrorLogEntries(loggerFactory), Is.Empty);
        });
    }

    /// <summary>
    /// Verifies that a successful answer to a streamed request of the OpenAI client that is no event stream, e.g. a page
    /// or an error of an API gateway sent with HTTP 200, is logged with its content type and content, and that the
    /// stream, which the SDK reads without data, fails as invalid answer.
    /// </summary>
    [TestCase(AiProvider.OpenAi, kHtmlContentType, kGatewayPage)]
    [TestCase(AiProvider.OpenAi, kJsonContentType, kGatewayError)]
    [TestCase(AiProvider.OpenAi, kJsonContentType, kOpenAiResponse)]
    [TestCase(AiProvider.OpenAiResponses, kHtmlContentType, kGatewayPage)]
    [TestCase(AiProvider.OpenAiResponses, kJsonContentType, kResponsesResponse)]
    public async Task Create_OpenAiStreamedAnswerWithoutEventStream_LogsItAndFailsAsInvalidAnswer(AiProvider provider, string contentType, string content)
    {
        ProviderStub stub = new(_ => Results.Text(content, contentType));
        await using WebApplication app = await stub.Start();
        AiProviderSettings settings = CreateSettings(provider, new Uri(McpTestServer.GetBaseAddress(app), kOpenAiBasePath));
        RecordingLoggerFactory loggerFactory = new();

        Exception failure = await CatchFailure(settings, loggerFactory, streaming: true);

        string expectedUrl = McpTestServer.GetBaseAddress(app).GetLeftPart(UriPartial.Authority) + stub.ChatPaths.Single();
        string logEntry = GetErrorLogEntries(loggerFactory).Single();
        Assert.Multiple(() =>
        {
            Assert.That(failure, Is.InstanceOf<AiProviderInvalidAnswerException>());
            Assert.That(logEntry, Does.StartWith(
                $"The AI provider {provider} answered the streamed request POST {expectedUrl} for the model {kModel} with HTTP 200 OK and the content type {contentType}"));
            Assert.That(logEntry, Does.EndWith($"instead of text/event-stream: {ProviderErrorLog.DescribeContent(content)}"));
            Assert.That(logEntry, Does.Not.Contain(kApiKey));
        });
    }

    /// <summary>
    /// Verifies that nothing is logged for a streamed answer that is an event stream, which the client still gets.
    /// </summary>
    [Test]
    public async Task Create_OpenAiStreamedEventStream_LogsNothing()
    {
        ProviderStub stub = new(_ => Results.Text(kOpenAiEventStream, kEventStreamContentType));
        await using WebApplication app = await stub.Start();
        AiProviderSettings settings = CreateSettings(AiProvider.OpenAi, new Uri(McpTestServer.GetBaseAddress(app), kOpenAiBasePath));
        RecordingLoggerFactory loggerFactory = new();
        using IChatClient chatClient = ChatClientFactory.Create(settings, loggerFactory);

        ChatResponse response = await chatClient.GetStreamingResponseAsync(kPrompt).ToChatResponseAsync();

        Assert.Multiple(() =>
        {
            Assert.That(response.Text, Is.EqualTo(kAnswer));
            Assert.That(GetErrorLogEntries(loggerFactory), Is.Empty);
        });
    }

    /// <summary>
    /// Verifies that an event stream holding an error object instead of the answer, as an API gateway in front of Azure
    /// OpenAI sends it with HTTP 200, fails the streamed answer of the OpenAI client with the error text, while the policy
    /// logs nothing, as the answer is an event stream.
    /// </summary>
    [Test]
    public async Task Create_OpenAiEventStreamWithErrorObject_FailsWithItsText()
    {
        ProviderStub stub = new(_ => Results.Text(kGatewayErrorEventStream, kEventStreamContentType));
        await using WebApplication app = await stub.Start();
        AiProviderSettings settings = CreateSettings(AiProvider.OpenAi, new Uri(McpTestServer.GetBaseAddress(app), kOpenAiBasePath));
        RecordingLoggerFactory loggerFactory = new();

        Exception failure = await CatchFailure(settings, loggerFactory, streaming: true);

        Assert.Multiple(() =>
        {
            Assert.That(failure, Is.InstanceOf<AiProviderInvalidAnswerException>());
            Assert.That(failure.Message, Does.EndWith($"for the model {kModel}: {kReasoningEffortError}"));
            Assert.That(GetErrorLogEntries(loggerFactory), Is.Empty);
        });
    }

    /// <summary>
    /// Verifies that an error the Responses API reports in its event stream, as event error or as failed response, fails
    /// the streamed answer with the code and the text of the error, and an incomplete response without content with the
    /// reason why the model stopped instead of as answer of an API gateway, while the policy logs nothing, as the answer
    /// is an event stream.
    /// </summary>
    [TestCase(kResponsesErrorEventStream, "invalid_request_error: " + kReasoningEffortError)]
    [TestCase(kResponsesFailedEventStream, "server_error: " + kServerErrorContent)]
    [TestCase(kResponsesIncompleteEventStream, "the response is incomplete: max_output_tokens")]
    public async Task Create_OpenAiResponsesEventStreamWithError_FailsWithItsText(string eventStream, string expectedError)
    {
        ProviderStub stub = new(_ => Results.Text(eventStream, kEventStreamContentType));
        await using WebApplication app = await stub.Start();
        AiProviderSettings settings = CreateSettings(AiProvider.OpenAiResponses, new Uri(McpTestServer.GetBaseAddress(app), kOpenAiBasePath));
        RecordingLoggerFactory loggerFactory = new();

        Exception failure = await CatchFailure(settings, loggerFactory, streaming: true);

        Assert.Multiple(() =>
        {
            Assert.That(failure, Is.InstanceOf<AiProviderInvalidAnswerException>());
            Assert.That(failure.Message, Does.EndWith($"for the model {kModel}: {expectedError}"));
            Assert.That(GetErrorLogEntries(loggerFactory), Is.Empty);
        });
    }

    /// <summary>
    /// Verifies that a page an API gateway sent with HTTP 200 instead of an event stream fails the streamed answer of the
    /// Anthropic client as invalid answer, which its SDK reads without data like the OpenAI SDK; only the OpenAI client
    /// logs the content type. The Google SDK fails on such a page itself.
    /// </summary>
    [Test]
    public async Task Create_AnthropicStreamedAnswerWithoutEventStream_FailsAsInvalidAnswer()
    {
        ProviderStub stub = new(_ => Results.Text(kGatewayPage, kHtmlContentType));
        await using WebApplication app = await stub.Start();
        AiProviderSettings settings = CreateSettings(AiProvider.Anthropic, McpTestServer.GetBaseAddress(app));

        Exception failure = await CatchFailure(settings, new RecordingLoggerFactory(), streaming: true);

        Assert.That(failure, Is.InstanceOf<AiProviderInvalidAnswerException>());
    }

    /// <summary>
    /// Verifies that the policy logs a successful answer to a streamed request that is no event stream, with its content
    /// type, on the synchronous and the asynchronous path, and leaves its content readable for the SDK.
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task Policy_StreamedAnswerWithoutEventStream_LogsItAndKeepsContent(bool isAsync)
    {
        RecordingLogger logger = new();
        ClientPipeline pipeline = CreatePipeline(logger, () => new StringContent(kGatewayPage, Encoding.UTF8, kHtmlContentType), HttpStatusCode.OK);
        using PipelineMessage message = CreateMessage(pipeline);
        message.BufferResponse = false;

        await Send(pipeline, message, isAsync);

        Assert.Multiple(() =>
        {
            Assert.That(logger.Entries.Single().Message, Does.EndWith(
                $"with HTTP 200 OK and the content type {kHtmlContentType}; charset=utf-8 instead of text/event-stream: {kGatewayPage}"));
            Assert.That(message.Response!.Content.ToString(), Is.EqualTo(kGatewayPage));
        });
    }

    /// <summary>
    /// Verifies that the policy logs a streamed answer naming no content type with a note instead of the content type.
    /// </summary>
    [Test]
    public async Task Policy_StreamedAnswerWithoutContentType_LogsNote()
    {
        RecordingLogger logger = new();
        ClientPipeline pipeline = CreatePipeline(logger, () => new ByteArrayContent(Encoding.UTF8.GetBytes(kGatewayError)), HttpStatusCode.OK);
        using PipelineMessage message = CreateMessage(pipeline);
        message.BufferResponse = false;

        await Send(pipeline, message, isAsync: true);

        Assert.That(logger.Entries.Single().Message, Does.EndWith(
            $"and the content type {ProviderErrorLog.kNoContentType} instead of text/event-stream: {kGatewayError}"));
    }

    /// <summary>
    /// Verifies that the policy logs nothing for a streamed answer that is an event stream.
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task Policy_StreamedEventStream_LogsNothing(bool isAsync)
    {
        RecordingLogger logger = new();
        ClientPipeline pipeline = CreatePipeline(logger, () => new StringContent(kOpenAiEventStream, Encoding.UTF8, kEventStreamContentType), HttpStatusCode.OK);
        using PipelineMessage message = CreateMessage(pipeline);
        message.BufferResponse = false;

        await Send(pipeline, message, isAsync);

        Assert.That(logger.Entries, Is.Empty);
    }

    /// <summary>
    /// Verifies which content types name an event stream: the media type text/event-stream with any parameters, ignoring
    /// case and white space around it.
    /// </summary>
    [TestCase("text/event-stream", true)]
    [TestCase("Text/Event-Stream; charset=utf-8", true)]
    [TestCase(" text/event-stream ;charset=utf-8", true)]
    [TestCase("application/json", false)]
    [TestCase("text/event-streams", false)]
    [TestCase("text/html; profile=text/event-stream", false)]
    [TestCase("", false)]
    [TestCase(null, false)]
    public void IsEventStream_ChecksTheMediaType(string? contentType, bool expected)
    {
        Assert.That(ProviderErrorLoggingPolicy.IsEventStream(contentType), Is.EqualTo(expected));
    }

    /// <summary>
    /// Verifies that the policy of the OpenAI client logs each attempt: an access token the server refuses (401) is
    /// logged, and the request sent again with a new token succeeds.
    /// </summary>
    [Test]
    public async Task Create_OpenAiWithOAuth_LogsRefusedTokenAndSucceedsWithNewToken()
    {
        ProviderStub stub = new(requestIndex => requestIndex == kFirstChatRequest
            ? Results.Text(kRefusedTokenContent, kJsonContentType, statusCode: StatusCodes.Status401Unauthorized)
            : CreateSuccessAnswer(AiProvider.OpenAi));
        await using WebApplication app = await stub.Start();
        Uri baseAddress = McpTestServer.GetBaseAddress(app);
        AiProviderSettings settings = CreateSettings(AiProvider.OpenAi, new Uri(baseAddress, kOpenAiBasePath));
        settings.ApiKey = null;
        settings.OAuthClient = new OAuthClientCredentials(new Uri(baseAddress, kTokenPath), kClientId, kClientSecret);
        RecordingLoggerFactory loggerFactory = new();
        using IChatClient chatClient = ChatClientFactory.Create(settings, loggerFactory);

        ChatResponse response = await chatClient.GetResponseAsync(kPrompt);

        string logEntry = GetErrorLogEntries(loggerFactory).Single();
        Assert.Multiple(() =>
        {
            Assert.That(response.Text, Is.EqualTo(kAnswer));
            Assert.That(stub.TokenRequestCount, Is.EqualTo(kExpectedTokenRequestsAfterRenewal));
            Assert.That(logEntry, Does.Contain($"with HTTP 401 Unauthorized: {kRefusedTokenContent}"));
            Assert.That(logEntry, Does.Not.Contain(kAccessToken));
            Assert.That(logEntry, Does.Not.Contain(kClientSecret));
        });
    }

    /// <summary>
    /// Verifies that the policy logs an error answer on the synchronous and the asynchronous path, and leaves its content
    /// readable for the SDK.
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task Policy_LogsErrorAnswerOnEveryPathAndKeepsContent(bool isAsync)
    {
        RecordingLogger logger = new();
        ClientPipeline pipeline = CreatePipeline(logger, () => new StringContent(kServerErrorContent), HttpStatusCode.InternalServerError);
        using PipelineMessage message = CreateMessage(pipeline);

        await Send(pipeline, message, isAsync);

        Assert.Multiple(() =>
        {
            Assert.That(logger.Entries.Single().Message, Does.EndWith($"{kPipelineUri} for the model {kModel} with HTTP 500 Internal Server Error: {kServerErrorContent}"));
            Assert.That(message.Response!.Content.ToString(), Is.EqualTo(kServerErrorContent));
        });
    }

    /// <summary>
    /// Verifies that the policy logs an error answer whose content cannot be read with a note instead of the content.
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task Policy_WithUnreadableContent_LogsNote(bool isAsync)
    {
        RecordingLogger logger = new();
        ClientPipeline pipeline = CreatePipeline(logger, () => new StreamContent(new FailingStream()), HttpStatusCode.BadGateway);
        using PipelineMessage message = CreateMessage(pipeline);
        message.BufferResponse = false;

        await Send(pipeline, message, isAsync);

        Assert.That(logger.Entries.Single().Message, Does.EndWith($"HTTP 502 Bad Gateway: {ProviderErrorLog.kUnreadableContent}"));
    }

    /// <summary>
    /// Verifies that the policy logs nothing for a successful answer.
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task Policy_WithSuccessfulAnswer_LogsNothing(bool isAsync)
    {
        RecordingLogger logger = new();
        ClientPipeline pipeline = CreatePipeline(logger, () => new StringContent(kOpenAiResponse), HttpStatusCode.OK);
        using PipelineMessage message = CreateMessage(pipeline);

        await Send(pipeline, message, isAsync);

        Assert.That(logger.Entries, Is.Empty);
    }

    /// <summary>
    /// Verifies that the handler logs an error answer whose content cannot be read with a note and passes the answer on.
    /// </summary>
    [Test]
    public async Task Handler_WithUnreadableContent_LogsNote()
    {
        RecordingLogger logger = new();
        ProviderErrorLog errorLog = new(logger, AiProvider.Ollama, kModel);
        using HttpClient httpClient = new(new ProviderErrorLoggingHandler(errorLog,
            new AnswerHandler(() => new StreamContent(new FailingStream()), HttpStatusCode.ServiceUnavailable)));

        using HttpResponseMessage response = await httpClient.SendAsync(new HttpRequestMessage(HttpMethod.Post, kPipelineUri),
            HttpCompletionOption.ResponseHeadersRead);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable));
            Assert.That(logger.Entries.Single().Message, Does.EndWith($"HTTP 503 Service Unavailable: {ProviderErrorLog.kUnreadableContent}"));
        });
    }

    /// <summary>
    /// Verifies that the handler logs the start of long content of an error answer, decoded with the charset of its
    /// content type, and leaves the whole content readable for the SDK, as text and as stream.
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task Handler_WithLongContent_LogsStartAndKeepsWholeContent(bool readAsStream)
    {
        string longContent = kUmlautContent + new string(kFiller, ProviderErrorLog.kMaxDecodedContentLength);
        RecordingLogger logger = new();
        ProviderErrorLog errorLog = new(logger, AiProvider.Ollama, kModel);
        using HttpClient httpClient = new(new ProviderErrorLoggingHandler(errorLog,
            new AnswerHandler(() => new StringContent(longContent, Encoding.Latin1, kHtmlContentType), HttpStatusCode.BadGateway)));

        using HttpResponseMessage response = await httpClient.SendAsync(new HttpRequestMessage(HttpMethod.Post, kPipelineUri),
            HttpCompletionOption.ResponseHeadersRead);

        string contentForSdk = readAsStream ? await ReadStreamToEnd(response.Content, Encoding.Latin1) : await response.Content.ReadAsStringAsync();
        Assert.Multiple(() =>
        {
            Assert.That(logger.Entries.Single().Message, Does.EndWith($"HTTP 502 Bad Gateway: {ProviderErrorLog.DescribeContent(longContent)}"));
            Assert.That(contentForSdk, Is.EqualTo(longContent));
        });
    }

    /// <summary>
    /// Verifies that the handler does not read the content of an error answer that states a length above the maximum,
    /// logs a note instead and passes the answer on.
    /// </summary>
    [Test]
    public async Task Handler_WithTooLongContent_LogsNoteWithoutReadingContent()
    {
        RecordingLogger logger = new();
        ProviderErrorLog errorLog = new(logger, AiProvider.Google, kModel);
        TrackingStream content = new();
        using HttpClient httpClient = new(new ProviderErrorLoggingHandler(errorLog,
            new AnswerHandler(() => CreateTooLongContent(content), HttpStatusCode.BadGateway)));

        using HttpResponseMessage response = await httpClient.SendAsync(new HttpRequestMessage(HttpMethod.Post, kPipelineUri),
            HttpCompletionOption.ResponseHeadersRead);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
            Assert.That(logger.Entries.Single().Message, Does.EndWith(
                $"HTTP 502 Bad Gateway: {ProviderErrorLog.DescribeTooLongContent(kTooLongContentLength)}"));
            Assert.That(content.ReadCount, Is.Zero);
        });
    }

    /// <summary>
    /// Verifies that the policy does not read the content of an answer that states a length above the maximum and logs
    /// a note instead, on the synchronous and the asynchronous path.
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task Policy_WithTooLongContent_LogsNoteWithoutReadingContent(bool isAsync)
    {
        RecordingLogger logger = new();
        TrackingStream content = new();
        ClientPipeline pipeline = CreatePipeline(logger, () => CreateTooLongContent(content), HttpStatusCode.BadGateway);
        using PipelineMessage message = CreateMessage(pipeline);
        message.BufferResponse = false;

        await Send(pipeline, message, isAsync);

        Assert.Multiple(() =>
        {
            Assert.That(logger.Entries.Single().Message, Does.EndWith(
                $"HTTP 502 Bad Gateway: {ProviderErrorLog.DescribeTooLongContent(kTooLongContentLength)}"));
            Assert.That(content.ReadCount, Is.Zero);
        });
    }

    /// <summary>
    /// Verifies that the handler neither reads the content of an error answer nor logs it while warnings are not logged.
    /// </summary>
    [Test]
    public async Task Handler_WithWarningsNotLogged_DoesNotReadContent()
    {
        ProviderErrorLog errorLog = new(NullLogger.Instance, AiProvider.Ollama, kModel);
        TrackingStream content = new();
        using HttpClient httpClient = new(new ProviderErrorLoggingHandler(errorLog,
            new AnswerHandler(() => new StreamContent(content), HttpStatusCode.NotFound)));

        using HttpResponseMessage response = await httpClient.SendAsync(new HttpRequestMessage(HttpMethod.Post, kPipelineUri),
            HttpCompletionOption.ResponseHeadersRead);

        Assert.Multiple(() =>
        {
            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.NotFound));
            Assert.That(content.ReadCount, Is.Zero);
        });
    }

    /// <summary>
    /// Verifies that the policy and the handler need the error log.
    /// </summary>
    [Test]
    public void Ctor_WithoutErrorLog_Throws()
    {
        Assert.Multiple(() =>
        {
            Assert.Throws<ArgumentNullException>(() => _ = new ProviderErrorLoggingPolicy(null!));
            Assert.Throws<ArgumentNullException>(() => _ = new ProviderErrorLoggingHandler(null!));
            Assert.Throws<ArgumentNullException>(() => _ = new ProviderErrorLoggingHandler(null!, new HttpClientHandler()));
        });
    }

    /// <summary>
    /// Verifies that without logger factory there is no error log, so that the clients are created as before.
    /// </summary>
    [Test]
    public void CreateErrorLog_WithoutLoggerFactory_ReturnsNull()
    {
        Assert.That(ChatClientFactory.CreateErrorLog(CreateSettings(AiProvider.OpenAi, null), null), Is.Null);
    }

    /// <summary>
    /// Verifies that the Ollama HTTP client with error log keeps the endpoint and the request timeout.
    /// </summary>
    [Test]
    public void CreateOllamaHttpClient_WithErrorLog_KeepsEndpointAndTimeout()
    {
        AiProviderSettings settings = CreateSettings(AiProvider.Ollama, new Uri(kOllamaEndpoint));
        settings.RequestTimeout = kRequestTimeout;

        using HttpClient httpClient = ChatClientFactory.CreateOllamaHttpClient(settings, CreateErrorLog());

        Assert.Multiple(() =>
        {
            Assert.That(httpClient.BaseAddress, Is.EqualTo(new Uri(kOllamaEndpoint)));
            Assert.That(httpClient.Timeout, Is.EqualTo(kRequestTimeout));
        });
    }

    /// <summary>
    /// Verifies that the Anthropic client gets the logging handler with an error log only.
    /// </summary>
    [Test]
    public void CreateAnthropicClientOptions_AttachesHandlerWithErrorLogOnly()
    {
        AiProviderSettings settings = CreateSettings(AiProvider.Anthropic, null);

        AnthropicClientOptions withLog = ChatClientFactory.CreateAnthropicClientOptions(settings, CreateErrorLog());
        AnthropicClientOptions withoutLog = ChatClientFactory.CreateAnthropicClientOptions(settings);

        Assert.Multiple(() =>
        {
            Assert.That(withLog.Handlers.Single(), Is.InstanceOf<ProviderErrorLoggingHandler>());
            Assert.That(withoutLog.Handlers, Is.Empty);
        });
    }

    /// <summary>
    /// Verifies that the Google client gets an HTTP client factory with an error log only, and that its HTTP client has
    /// no timeout of its own, as the SDK bounds each attempt by the request timeout.
    /// </summary>
    [Test]
    public void CreateGoogleClientOptions_CreatesHttpClientWithoutTimeoutWithErrorLogOnly()
    {
        GoogleClientOptions? withLog = ChatClientFactory.CreateGoogleClientOptions(CreateErrorLog());

        using HttpClient httpClient = withLog!.HttpClientFactory!();

        Assert.Multiple(() =>
        {
            Assert.That(httpClient.Timeout, Is.EqualTo(Timeout.InfiniteTimeSpan));
            Assert.That(ChatClientFactory.CreateGoogleClientOptions(null), Is.Null);
        });
    }

    /// <summary>
    /// Creates the settings of a provider with the given endpoint, an API key unless for Ollama.
    /// </summary>
    private static AiProviderSettings CreateSettings(AiProvider provider, Uri? endpoint)
    {
        return new AiProviderSettings
        {
            Provider = provider,
            Model = kModel,
            ApiKey = provider == AiProvider.Ollama ? null : kApiKey,
            Endpoint = endpoint,
            ContextWindowTokens = kContextWindowTokens
        };
    }

    /// <summary>
    /// Creates an error log writing to a recording logger.
    /// </summary>
    private static ProviderErrorLog CreateErrorLog()
    {
        return new ProviderErrorLog(new RecordingLogger(), AiProvider.OpenAi, kModel);
    }

    /// <summary>
    /// Sends the prompt with a client of the settings, streamed or not, and returns the failure.
    /// </summary>
    private static async Task<Exception> CatchFailure(AiProviderSettings settings, ILoggerFactory? loggerFactory, bool streaming)
    {
        using IChatClient chatClient = ChatClientFactory.Create(settings, loggerFactory);
        try
        {
            if (streaming)
            {
                await foreach (ChatResponseUpdate _ in chatClient.GetStreamingResponseAsync(kPrompt))
                {
                    // the error answer fails the stream before an update
                }
            }
            else
            {
                await chatClient.GetResponseAsync(kPrompt);
            }
        }
        catch (Exception exception)
        {
            return exception;
        }
        throw new AssertionException("The request to the stub answering with an error did not fail.");
    }

    /// <summary>
    /// Returns the entries of the error log.
    /// </summary>
    private static List<string> GetErrorLogEntries(RecordingLoggerFactory loggerFactory)
    {
        RecordingLogger logger = loggerFactory.GetLogger<ProviderErrorLog>();
        Assert.That(logger.Entries.Select(entry => entry.Level), Is.All.EqualTo(LogLevel.Warning));
        return [.. logger.Entries.Select(entry => entry.Message)];
    }

    /// <summary>
    /// Returns the successful answer of the chat API of a provider.
    /// </summary>
    private static IResult CreateSuccessAnswer(AiProvider provider)
    {
        return provider switch
        {
            AiProvider.Ollama => Results.Json(new
            {
                model = kModel,
                created_at = DateTime.UtcNow,
                message = new { role = "assistant", content = kAnswer },
                done = true,
                done_reason = "stop"
            }),
            AiProvider.OpenAi => Results.Text(kOpenAiResponse, kJsonContentType),
            AiProvider.OpenAiResponses => Results.Text(kResponsesResponse, kJsonContentType),
            AiProvider.Anthropic => Results.Text(kAnthropicResponse, kJsonContentType),
            _ => Results.Text(kGoogleResponse, kJsonContentType)
        };
    }

    /// <summary>
    /// Creates a pipeline sending its requests to a handler that answers with the given status and content, without
    /// retries and with the logging policy per try.
    /// </summary>
    private static ClientPipeline CreatePipeline(RecordingLogger logger, Func<HttpContent> createContent, HttpStatusCode status)
    {
        ClientPipelineOptions options = new()
        {
            Transport = new HttpClientPipelineTransport(new HttpClient(new AnswerHandler(createContent, status))),
            RetryPolicy = new ClientRetryPolicy(maxRetries: 0)
        };
        PipelinePolicy[] perTryPolicies = [new ProviderErrorLoggingPolicy(new ProviderErrorLog(logger, AiProvider.OpenAi, kModel))];
        return ClientPipeline.Create(options, ReadOnlySpan<PipelinePolicy>.Empty, perTryPolicies, ReadOnlySpan<PipelinePolicy>.Empty);
    }

    /// <summary>
    /// Creates a POST request of the pipeline to the chat URL.
    /// </summary>
    private static PipelineMessage CreateMessage(ClientPipeline pipeline)
    {
        PipelineMessage message = pipeline.CreateMessage();
        message.Request.Method = HttpMethod.Post.Method;
        message.Request.Uri = new Uri(kPipelineUri);
        return message;
    }

    /// <summary>
    /// Creates content over the stream that states a length above the maximum the error log reads.
    /// </summary>
    private static StreamContent CreateTooLongContent(Stream stream)
    {
        StreamContent content = new(stream);
        content.Headers.ContentLength = kTooLongContentLength;
        return content;
    }

    /// <summary>
    /// Reads the content as stream to its end, as an SDK reading a streamed answer does.
    /// </summary>
    private static async Task<string> ReadStreamToEnd(HttpContent content, Encoding encoding)
    {
        Stream stream = await content.ReadAsStreamAsync();
        using StreamReader reader = new(stream, encoding);
        return await reader.ReadToEndAsync();
    }

    /// <summary>
    /// Sends the message on the synchronous or the asynchronous path of the pipeline.
    /// </summary>
    private static async Task Send(ClientPipeline pipeline, PipelineMessage message, bool isAsync)
    {
        if (isAsync)
        {
            await pipeline.SendAsync(message);
        }
        else
        {
            pipeline.Send(message);
        }
    }

    /// <summary>
    /// Stub of the chat API of a provider and of an OAuth 2.0 token endpoint on a free loopback port, answering the chat
    /// requests by their number and recording their paths.
    /// </summary>
    private sealed class ProviderStub(Func<int, IResult> answerChatRequest)
    {
        private readonly Lock requestLock = new();
        private readonly List<string> chatPaths = [];
        private int tokenRequestCount;

        internal List<string> ChatPaths
        {
            get
            {
                lock (requestLock)
                {
                    return [.. chatPaths];
                }
            }
        }

        internal int TokenRequestCount => Volatile.Read(ref tokenRequestCount);

        internal async Task<WebApplication> Start()
        {
            WebApplicationBuilder builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls(kLoopbackUrlWithFreePort);
            WebApplication app = builder.Build();
            app.MapPost(kTokenPath, () =>
            {
                Interlocked.Increment(ref tokenRequestCount);
                return Results.Json(new { access_token = kAccessToken, token_type = "Bearer", expires_in = kTokenLifetimeSeconds });
            });
            app.MapPost(kCatchAllPath, (HttpContext context) => answerChatRequest(RecordChatRequest(context)));
            await app.StartAsync();
            return app;
        }

        private int RecordChatRequest(HttpContext context)
        {
            lock (requestLock)
            {
                chatPaths.Add(context.Request.Path.ToString());
                return chatPaths.Count - 1;
            }
        }
    }

    /// <summary>
    /// Answers every request with the given status and new content.
    /// </summary>
    private sealed class AnswerHandler(Func<HttpContent> createContent, HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(new HttpResponseMessage(status) { Content = createContent(), RequestMessage = request });
        }

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return new HttpResponseMessage(status) { Content = createContent(), RequestMessage = request };
        }
    }

    /// <summary>
    /// Stream whose reads fail, like the content of an answer whose connection broke.
    /// </summary>
    private sealed class FailingStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { /* nothing to flush, the stream is read-only */ }
        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("connection broke");
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>
    /// Empty stream counting its reads.
    /// </summary>
    private sealed class TrackingStream : MemoryStream
    {
        internal int ReadCount { get; private set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ReadCount++;
            return base.Read(buffer, offset, count);
        }

        public override int Read(Span<byte> buffer)
        {
            ReadCount++;
            return base.Read(buffer);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            ReadCount++;
            return base.ReadAsync(buffer, offset, count, cancellationToken);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ReadCount++;
            return base.ReadAsync(buffer, cancellationToken);
        }
    }
}
