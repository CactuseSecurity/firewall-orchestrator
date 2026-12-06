using FWO.Ai.Harness.Providers;
using FWO.Data.Ai;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.AI;
using NUnit.Framework;
using System.ClientModel.Primitives;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;

namespace FWO.Ai.Tests;

/// <summary>
/// Tests that the Responses API client accepts a timestamp with fractional seconds, as some OpenAI compatible
/// gateways send it (<see cref="ResponsesTimestampNormalizer"/>, <see cref="TimestampNormalizingEventStream"/>,
/// <see cref="ResponsesTimestampPolicy"/>). Without them the OpenAI SDK fails with a FormatException on the first event.
/// </summary>
[TestFixture]
internal class HarnessResponsesTimestampTest
{
    private const string kModel = "test-model";
    private const string kApiKey = "sk-harness-test-key-4711";
    private const int kContextWindowTokens = 128000;
    private const string kLoopbackUrlWithFreePort = "http://127.0.0.1:0";
    private const string kOpenAiBasePath = "v1/";
    private const string kResponsesPath = "/v1/responses";
    private const string kPrompt = "Hello";
    private const string kAnswer = "Grüße vom Gateway";
    private const string kEventStreamContentType = "text/event-stream";
    private const string kJsonContentType = "application/json";
    private const long kWholeSeconds = 1764665604;
    private const string kFractionalTimestamp = "1764665604.512";
    private const string kResponseId = "resp_stub";
    private const string kWholeTimestamp = "1764665604";
    private const string kCompletedStatus = "completed";

    private static readonly Uri kProviderUri = new("https://llm.example.com/v1/responses");
    private static readonly byte[] kOneByte = new byte[1];

    /// <summary>
    /// Verifies that a streamed and a buffered answer are read with a timestamp in fractional seconds or in
    /// exponent notation, rounded down to whole seconds, and that a whole number still works.
    /// </summary>
    [TestCase(true, kFractionalTimestamp)]
    [TestCase(true, "1.764665604E9")]
    [TestCase(true, kWholeTimestamp)]
    [TestCase(false, kFractionalTimestamp)]
    [TestCase(false, "1.764665604E9")]
    [TestCase(false, kWholeTimestamp)]
    public async Task Create_OpenAiResponsesWithFractionalTimestamp_ReadsTheAnswer(bool streaming, string timestamp)
    {
        await using WebApplication responsesStub = await StartResponsesStub(streaming
            ? Results.Text(CreateEventStream(timestamp), kEventStreamContentType)
            : Results.Text(CreateResponse(timestamp, kCompletedStatus, true), kJsonContentType));
        AiProviderSettings settings = new()
        {
            Provider = AiProvider.OpenAiResponses,
            Model = kModel,
            ApiKey = kApiKey,
            ContextWindowTokens = kContextWindowTokens,
            Endpoint = new Uri(McpTestServer.GetBaseAddress(responsesStub), kOpenAiBasePath)
        };
        using IChatClient chatClient = ChatClientFactory.Create(settings);

        ChatResponse response = streaming
            ? await chatClient.GetStreamingResponseAsync(kPrompt).ToChatResponseAsync()
            : await chatClient.GetResponseAsync(kPrompt);

        Assert.That(response.Text, Is.EqualTo(kAnswer));
        if (!streaming)
        {
            Assert.That(response.CreatedAt, Is.EqualTo(DateTimeOffset.FromUnixTimeSeconds(kWholeSeconds)));
        }
    }

    /// <summary>
    /// Verifies that the policy rounds the timestamp of a buffered answer down, sent synchronously and asynchronously.
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task Send_BufferedAnswerWithFractionalTimestamp_RoundsDown(bool useAsync)
    {
        string answer = await SendThroughPolicy(HttpStatusCode.OK, kJsonContentType, CreateResponse(kFractionalTimestamp, kCompletedStatus, false),
            bufferResponse: true, useAsync);

        Assert.That(answer, Is.EqualTo(CreateResponse(kWholeTimestamp, kCompletedStatus, false)));
    }

    /// <summary>
    /// Verifies that the policy rounds the timestamps in the events of a streamed answer down, sent synchronously
    /// and asynchronously.
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task Send_EventStreamWithFractionalTimestamp_RoundsDown(bool useAsync)
    {
        string answer = await SendThroughPolicy(HttpStatusCode.OK, kEventStreamContentType, CreateEventStream(kFractionalTimestamp),
            bufferResponse: false, useAsync);

        Assert.That(answer, Is.EqualTo(CreateEventStream(kWholeTimestamp)));
    }

    /// <summary>
    /// Verifies that error answers, and answers to a streamed request that are no event stream, reach the SDK unchanged.
    /// </summary>
    [TestCase(HttpStatusCode.BadRequest, kJsonContentType, true)]
    [TestCase(HttpStatusCode.BadRequest, kEventStreamContentType, false)]
    [TestCase(HttpStatusCode.OK, kJsonContentType, false)]
    public async Task Send_ErrorOrNoEventStream_KeepsTheAnswer(HttpStatusCode status, string contentType, bool bufferResponse)
    {
        string content = "data: " + CreateResponse(kFractionalTimestamp, "failed", false) + "\n\n";

        string answer = await SendThroughPolicy(status, contentType, content, bufferResponse, useAsync: true);

        Assert.That(answer, Is.EqualTo(content));
    }

    /// <summary>
    /// Verifies that lines without timestamp in fractional seconds stay the same: other fields, comments, data
    /// without JSON object, invalid JSON, a timestamp deeper in the event, whole numbers, null, and numbers too large
    /// for a timestamp.
    /// </summary>
    [TestCase("event: response.created\n")]
    [TestCase(": comment with created_at 1.5\n")]
    [TestCase("data: [DONE]\n")]
    [TestCase("data: {\"created_at\": broken\n")]
    [TestCase("data: {\"item\":{\"created_at\":1.5,\"completed_at\":1.5}}\n")]
    [TestCase("data: {\"created_at\":1764665604}\r\n")]
    [TestCase("data: {\"response\":{\"created_at\":1764665604,\"completed_at\":null}}\n")]
    [TestCase("data: {\"completed_at\":1764665610}\n")]
    [TestCase("data: {\"created_at\":\"1.5\"}\n")]
    [TestCase("data: {\"created_at\":1e30}\n")]
    [TestCase("data:")]
    public void NormalizeLine_WithoutFractionalTimestamp_KeepsTheLine(string line)
    {
        byte[] lineBytes = Encoding.UTF8.GetBytes(line);

        byte[] normalized = TimestampNormalizingEventStream.NormalizeLine(lineBytes);

        Assert.That(normalized, Is.SameAs(lineBytes));
    }

    /// <summary>
    /// Verifies that the timestamps (created_at, completed_at) of the event and of its response object are rounded
    /// down, keeping the field name, the optional space and the line end.
    /// </summary>
    [TestCase("data: {\"created_at\":1.5}\n", "data: {\"created_at\":1}\n")]
    [TestCase("data: {\"completed_at\":1.5}\n", "data: {\"completed_at\":1}\n")]
    [TestCase("data: {\"response\":{\"created_at\":1764665604.5,\"completed_at\":1764665610.25}}\n",
        "data: {\"response\":{\"created_at\":1764665604,\"completed_at\":1764665610}}\n")]
    [TestCase("data: {\"response\":{\"created_at\":1764665604,\"completed_at\":1.76466561E9}}\n",
        "data: {\"response\":{\"created_at\":1764665604,\"completed_at\":1764665610}}\n")]
    [TestCase("data:{\"response\":{\"created_at\":1764665604.9}}\r\n", "data:{\"response\":{\"created_at\":1764665604}}\r\n")]
    [TestCase("data: {\"created_at\":-1.5}", "data: {\"created_at\":-2}")]
    [TestCase("data: {\"created_at\":2.5,\"response\":{\"created_at\":3.5}}\r", "data: {\"created_at\":2,\"response\":{\"created_at\":3}}\r")]
    public void NormalizeLine_WithFractionalTimestamp_RoundsDown(string line, string expected)
    {
        byte[] normalized = TimestampNormalizingEventStream.NormalizeLine(Encoding.UTF8.GetBytes(line));

        Assert.That(Encoding.UTF8.GetString(normalized), Is.EqualTo(expected));
    }

    /// <summary>
    /// Verifies that the stream gives the normalized event stream even if the source hands out one byte per read and
    /// the reader takes three bytes at a time, with the line ends CR LF, CR and LF and a last line without line end.
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task Read_SourceGivingSingleBytes_GivesTheNormalizedStream(bool useAsync)
    {
        const string source = "event: response.created\r\ndata: {\"response\":{\"created_at\":1764665604.512}}\r\n\r\n"
            + "data: {\"created_at\":1.5}\r\rdata: {\"delta\":\"Grüße\"}\n\ndata: {\"created_at\":2.5}";
        const string expected = "event: response.created\r\ndata: {\"response\":{\"created_at\":1764665604}}\r\n\r\n"
            + "data: {\"created_at\":1}\r\rdata: {\"delta\":\"Grüße\"}\n\ndata: {\"created_at\":2}";
        using TimestampNormalizingEventStream stream = new(new SingleByteStream(Encoding.UTF8.GetBytes(source)));

        string result = await ReadInSmallParts(stream, useAsync);

        Assert.That(result, Is.EqualTo(expected));
    }

    /// <summary>
    /// Verifies that the stream is read-only and not seekable, reads nothing into an empty buffer, and disposes its source.
    /// </summary>
    [Test]
    public async Task Stream_IsReadOnlyAndDisposesItsSource()
    {
        MemoryStream source = new(Encoding.UTF8.GetBytes("data: {}\n"));
        TimestampNormalizingEventStream stream = new(source);

        int countReadAsync = await stream.ReadAsync(Memory<byte>.Empty);

        Assert.Multiple(() =>
        {
            Assert.That(stream.CanRead, Is.True);
            Assert.That(stream.CanSeek, Is.False);
            Assert.That(stream.CanWrite, Is.False);
            Assert.That(stream.Read(Span<byte>.Empty), Is.Zero);
            Assert.That(countReadAsync, Is.Zero);
            Assert.Throws<NotSupportedException>(() => _ = stream.Length);
            Assert.Throws<NotSupportedException>(() => _ = stream.Position);
            Assert.Throws<NotSupportedException>(() => stream.Position = 0);
            Assert.Throws<NotSupportedException>(() => stream.Seek(0, SeekOrigin.Begin));
            Assert.Throws<NotSupportedException>(() => stream.SetLength(0));
            Assert.Throws<NotSupportedException>(() => stream.Write(kOneByte, 0, 1));
            Assert.DoesNotThrow(stream.Flush);
        });
        stream.Dispose();

        Assert.That(source.CanRead, Is.False);
    }

    /// <summary>
    /// Returns an event stream of the Responses API, whose created and completed events carry the timestamps.
    /// </summary>
    private static string CreateEventStream(string timestamp)
    {
        return "event: response.created\ndata: {\"type\":\"response.created\",\"sequence_number\":0,\"response\":"
            + CreateResponse(timestamp, "in_progress", false) + "}\n\n"
            + "event: response.output_text.delta\ndata: {\"type\":\"response.output_text.delta\",\"sequence_number\":1,"
            + "\"item_id\":\"msg_stub\",\"output_index\":0,\"content_index\":0,\"delta\":\"" + kAnswer + "\"}\n\n"
            + "event: response.completed\ndata: {\"type\":\"response.completed\",\"sequence_number\":2,\"response\":"
            + CreateResponse(timestamp, kCompletedStatus, false) + "}\n\n";
    }

    /// <summary>
    /// Returns a response object of the Responses API with the timestamp as created_at, and as completed_at if the
    /// status is completed (null otherwise), with the answer as output if requested.
    /// </summary>
    private static string CreateResponse(string timestamp, string status, bool withAnswer)
    {
        string output = withAnswer
            ? "{\"id\":\"msg_stub\",\"type\":\"message\",\"status\":\"completed\",\"role\":\"assistant\","
                + "\"content\":[{\"type\":\"output_text\",\"text\":\"" + kAnswer + "\",\"annotations\":[]}]}"
            : "";
        string completedAt = status == kCompletedStatus ? timestamp : "null";
        return "{\"id\":\"" + kResponseId + "\",\"object\":\"response\",\"created_at\":" + timestamp + ",\"completed_at\":" + completedAt
            + ",\"status\":\"" + status + "\",\"model\":\"" + kModel + "\",\"output\":[" + output + "]}";
    }

    /// <summary>
    /// Starts a stub of the Responses API on a free loopback port, answering every request with the given result.
    /// </summary>
    private static async Task<WebApplication> StartResponsesStub(IResult result)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls(kLoopbackUrlWithFreePort);
        WebApplication app = builder.Build();
        app.MapPost(kResponsesPath, () => result);
        await app.StartAsync();
        return app;
    }

    /// <summary>
    /// Sends a request through a client pipeline with the policy to a handler answering with the given content, and
    /// returns the content as the SDK gets it.
    /// </summary>
    private static async Task<string> SendThroughPolicy(HttpStatusCode status, string contentType, string content, bool bufferResponse, bool useAsync)
    {
        using HttpClient httpClient = new(new FixedAnswerHandler(status, contentType, content));
        ClientPipelineOptions options = new() { Transport = new HttpClientPipelineTransport(httpClient), RetryPolicy = new ClientRetryPolicy(0) };
        options.AddPolicy(new ResponsesTimestampPolicy(), PipelinePosition.PerTry);
        ClientPipeline pipeline = ClientPipeline.Create(options);
        using PipelineMessage message = pipeline.CreateMessage();
        message.Request.Method = HttpMethod.Post.Method;
        message.Request.Uri = kProviderUri;
        message.BufferResponse = bufferResponse;

        if (useAsync)
        {
            await pipeline.SendAsync(message);
        }
        else
        {
            pipeline.Send(message);
        }

        PipelineResponse response = message.Response ?? throw new AssertionException("The pipeline gave no answer.");
        if (bufferResponse)
        {
            return response.Content.ToString();
        }
        using StreamReader reader = new(response.ContentStream ?? throw new AssertionException("The answer has no stream."), Encoding.UTF8);
        return useAsync ? await reader.ReadToEndAsync() : reader.ReadToEnd();
    }

    /// <summary>
    /// Reads the stream to its end three bytes at a time and returns it as text.
    /// </summary>
    [SuppressMessage("Performance", "CA1835:Prefer the 'Memory'-based overloads for 'ReadAsync' and 'WriteAsync'",
        Justification = "Calls the array overload of ReadAsync on purpose, as the stream overrides it.")]
    private static async Task<string> ReadInSmallParts(Stream stream, bool useAsync)
    {
        const int partSize = 3;
        byte[] part = new byte[partSize];
        using MemoryStream result = new();
        int count;
        do
        {
            count = useAsync ? await stream.ReadAsync(part, 0, partSize) : stream.Read(part, 0, partSize);
            result.Write(part, 0, count);
        }
        while (count > 0);
        return Encoding.UTF8.GetString(result.ToArray());
    }

    /// <summary>
    /// Stream handing out at most one byte per read, like a connection delivering an answer in small pieces.
    /// </summary>
    private sealed class SingleByteStream(byte[] content) : MemoryStream(content)
    {
        /// <inheritdoc />
        public override int Read(byte[] buffer, int offset, int count)
        {
            return base.Read(buffer, offset, Math.Min(count, 1));
        }

        /// <inheritdoc />
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            return base.ReadAsync(buffer[..Math.Min(buffer.Length, 1)], cancellationToken);
        }
    }

    /// <summary>
    /// HTTP handler answering every request with the same status, content type and content, synchronously or not.
    /// </summary>
    private sealed class FixedAnswerHandler(HttpStatusCode status, string contentType, string content) : HttpMessageHandler
    {
        /// <inheritdoc />
        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return CreateAnswer();
        }

        /// <inheritdoc />
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(CreateAnswer());
        }

        /// <summary>
        /// Creates the answer.
        /// </summary>
        private HttpResponseMessage CreateAnswer()
        {
            return new HttpResponseMessage(status) { Content = new StringContent(content, Encoding.UTF8, contentType) };
        }
    }
}
