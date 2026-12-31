using FWO.Ai.Harness.Providers;
using FWO.Basics.Exceptions;
using FWO.Data.Ai;
using Microsoft.Extensions.AI;
using NUnit.Framework;
using System.ClientModel.Primitives;
using System.Runtime.CompilerServices;
using StreamingChatCompletionUpdate = OpenAI.Chat.StreamingChatCompletionUpdate;
using StreamingResponseUpdate = OpenAI.Responses.StreamingResponseUpdate;

// the Responses API is experimental in the OpenAI SDK 2.14 (OPENAI001), like in the harness
#pragma warning disable OPENAI001

namespace FWO.Ai.Tests;

/// <summary>
/// Tests <see cref="StreamAnswerGuardChatClient"/> and <see cref="ProviderStreamError"/>: a streamed answer holding an error
/// of the provider (error content, error object of Chat Completions, failed or incomplete response of the Responses API), or ending
/// without content and without finish reason, fails with
/// <see cref="AiProviderInvalidAnswerException"/>, naming provider and model on one line and the error text, while answers,
/// answers that are not streamed and cancelled requests pass unchanged.
/// </summary>
[TestFixture]
internal class HarnessStreamAnswerGuardTest
{
    private const string kModel = "gpt-test";
    private const string kPrompt = "asdb";
    private const string kFirstText = "Hallo";
    private const string kSecondText = "!";
    private const string kModelWithLineBreak = "gpt-test\r\nwarn: forged entry";
    private const string kModelOnOneLine = "gpt-test warn: forged entry";
    private const string kGatewayError = "Function tools with reasoning_effort are not supported for gpt-6-luna in /v1/chat/completions.";
    private const string kErrorEventAsText = $$"""{"error": "{{kGatewayError}}", "object": "error"}""";
    private const string kErrorEventAsObject = $$"""{"error": {"code": "unsupported", "message": "{{kGatewayError}}"}, "object": "error"}""";
    private const string kErrorEventWithoutMessage = """{"error": {"code": "unsupported"}, "object": "error"}""";
    private const string kErrorEventWithLineBreak = """{"error": "first line\r\nwarn: forged entry", "object": "error"}""";
    private const string kNullErrorEvent = """{"id": "chatcmpl-1", "choices": [], "created": 1796140853, "model": "m", "object": "chat.completion.chunk", "error": null}""";
    private const string kFilterResultsEvent = """{"id": "", "choices": [], "created": 0, "model": "", "object": "", "prompt_filter_results": []}""";

    private const string kErrorCode = "invalid_request_error";
    private const string kFailedResponseEvent = $$$$"""
        {"type": "response.failed", "sequence_number": 3, "response": {"id": "resp_1", "object": "response", "created_at": 1,
         "status": "failed", "model": "m", "output": [], "error": {"code": "server_error", "message": "{{{{kGatewayError}}}}"}}}
        """;
    private const string kFailedResponseWithoutErrorEvent = """
        {"type": "response.failed", "sequence_number": 3, "response": {"id": "resp_1", "object": "response", "created_at": 1,
         "status": "failed", "model": "m", "output": []}}
        """;
    private const string kIncompleteResponseEvent = """
        {"type": "response.incomplete", "sequence_number": 3, "response": {"id": "resp_1", "object": "response", "created_at": 1,
         "status": "incomplete", "model": "m", "output": [], "incomplete_details": {"reason": "max_output_tokens"}}}
        """;
    private const string kContentFilterResponseEvent = """
        {"type": "response.incomplete", "sequence_number": 3, "response": {"id": "resp_1", "object": "response", "created_at": 1,
         "status": "incomplete", "model": "m", "output": [], "incomplete_details": {"reason": "content_filter"}}}
        """;
    private const string kIncompleteResponseWithoutReasonEvent = """
        {"type": "response.incomplete", "sequence_number": 3, "response": {"id": "resp_1", "object": "response", "created_at": 1,
         "status": "incomplete", "model": "m", "output": []}}
        """;
    private const string kIncompleteText = "the response is incomplete: max_output_tokens";

    private static readonly List<ChatResponseUpdate> kNoUpdates = [];

    /// <summary>
    /// Verifies that a stream ending without any update fails, naming provider and model.
    /// </summary>
    [Test]
    public async Task Stream_WithoutUpdate_FailsAsInvalidAnswer()
    {
        using StreamAnswerGuardChatClient guard = new(new FixedStreamChatClient(kNoUpdates), AiProvider.OpenAi, kModel);

        AiProviderInvalidAnswerException? exception = await Assert.ThrowsAsync<AiProviderInvalidAnswerException>(() => ReadAllAsync(guard, CancellationToken.None));

        Assert.That(exception!.Message, Does.StartWith(
            $"The AI provider {AiProvider.OpenAi} ended its streamed answer for the model {kModel} without content and without finish reason"));
    }

    /// <summary>
    /// Verifies that a stream holding only the update with the results of the content filter of Azure OpenAI, which has
    /// neither content nor a finish reason, fails.
    /// </summary>
    [Test]
    public async Task Stream_WithOnlyAnUpdateWithoutContent_FailsAsInvalidAnswer()
    {
        List<ChatResponseUpdate> updates = [CreateOpenAiUpdate(kFilterResultsEvent)];
        using StreamAnswerGuardChatClient guard = new(new FixedStreamChatClient(updates), AiProvider.OpenAi, kModel);

        await Assert.ThrowsAsync<AiProviderInvalidAnswerException>(() => ReadAllAsync(guard, CancellationToken.None));
    }

    /// <summary>
    /// Verifies that the updates of an answer pass unchanged, also an update without content like the first update of an
    /// Azure OpenAI stream holding only the results of its content filter.
    /// </summary>
    [Test]
    public async Task Stream_WithAnswer_PassesItsUpdatesOn()
    {
        List<ChatResponseUpdate> updates =
        [
            CreateOpenAiUpdate(kFilterResultsEvent),
            new ChatResponseUpdate(ChatRole.Assistant, kFirstText),
            new ChatResponseUpdate(ChatRole.Assistant, kSecondText) { FinishReason = ChatFinishReason.Stop }
        ];
        using StreamAnswerGuardChatClient guard = new(new FixedStreamChatClient(updates), AiProvider.OpenAi, kModel);

        List<ChatResponseUpdate> received = await ReadAllAsync(guard, CancellationToken.None);

        Assert.That(received, Is.EqualTo(updates));
    }

    /// <summary>
    /// Verifies that an empty answer, which ends with a finish reason, is no failure.
    /// </summary>
    [Test]
    public async Task Stream_WithOnlyAFinishReason_PassesItOn()
    {
        List<ChatResponseUpdate> updates = [new ChatResponseUpdate { FinishReason = ChatFinishReason.Stop }];
        using StreamAnswerGuardChatClient guard = new(new FixedStreamChatClient(updates), AiProvider.Anthropic, kModel);

        List<ChatResponseUpdate> received = await ReadAllAsync(guard, CancellationToken.None);

        Assert.That(received, Is.EqualTo(updates));
    }

    /// <summary>
    /// Verifies that an error object of the provider fails the stream with its text, as text or as object with message.
    /// </summary>
    [TestCase(kErrorEventAsText)]
    [TestCase(kErrorEventAsObject)]
    public async Task Stream_WithErrorObject_FailsWithItsText(string errorEvent)
    {
        List<ChatResponseUpdate> updates = [CreateOpenAiUpdate(errorEvent)];
        using StreamAnswerGuardChatClient guard = new(new FixedStreamChatClient(updates), AiProvider.OpenAi, kModel);

        AiProviderInvalidAnswerException? exception = await Assert.ThrowsAsync<AiProviderInvalidAnswerException>(() => ReadAllAsync(guard, CancellationToken.None));

        Assert.That(exception!.Message, Is.EqualTo(
            $"The AI provider {AiProvider.OpenAi} sent an error instead of its streamed answer for the model {kModel}: {kGatewayError}"));
    }

    /// <summary>
    /// Verifies that an error object after a part of the answer fails the stream as well, after the part was passed on.
    /// </summary>
    [Test]
    public async Task Stream_WithErrorObjectAfterText_FailsAfterTheText()
    {
        List<ChatResponseUpdate> updates = [new ChatResponseUpdate(ChatRole.Assistant, kFirstText), CreateOpenAiUpdate(kErrorEventAsText)];
        using StreamAnswerGuardChatClient guard = new(new FixedStreamChatClient(updates), AiProvider.OpenAi, kModel);
        List<ChatResponseUpdate> received = [];

        AiProviderInvalidAnswerException? exception = await Assert.ThrowsAsync<AiProviderInvalidAnswerException>(async () =>
        {
            await foreach (ChatResponseUpdate update in guard.GetStreamingResponseAsync(kPrompt))
            {
                received.Add(update);
            }
        });

        Assert.Multiple(() =>
        {
            Assert.That(exception!.Message, Does.EndWith(kGatewayError));
            Assert.That(received, Has.Count.EqualTo(1));
        });
    }

    /// <summary>
    /// Verifies the error text of an update: the JSON of an error object without message, one line for a text spanning
    /// lines, none for an error property that is null, for an update with content and for an update of another provider.
    /// </summary>
    [Test]
    public void TryGetMessage_ReadsOnlyErrorObjects()
    {
        bool withoutMessage = ProviderStreamError.TryGetMessage(CreateOpenAiUpdate(kErrorEventWithoutMessage), out string? rawError);
        bool spanningLines = ProviderStreamError.TryGetMessage(CreateOpenAiUpdate(kErrorEventWithLineBreak), out string? oneLine);
        ChatResponseUpdate errorWithText = CreateOpenAiUpdate(kErrorEventAsText);
        errorWithText.Contents.Add(new TextContent(kFirstText));

        Assert.Multiple(() =>
        {
            Assert.That(withoutMessage, Is.True);
            Assert.That(rawError, Is.EqualTo("""{"code": "unsupported"}"""));
            Assert.That(spanningLines, Is.True);
            Assert.That(oneLine, Is.EqualTo("first line warn: forged entry"));
            Assert.That(ProviderStreamError.TryGetMessage(CreateOpenAiUpdate(kNullErrorEvent), out _), Is.False);
            Assert.That(ProviderStreamError.TryGetMessage(CreateOpenAiUpdate(kFilterResultsEvent), out _), Is.False);
            Assert.That(ProviderStreamError.TryGetMessage(errorWithText, out _), Is.False);
            Assert.That(ProviderStreamError.TryGetMessage(new ChatResponseUpdate(), out _), Is.False);
        });
    }

    /// <summary>
    /// Verifies that an error content, which Microsoft.Extensions.AI makes e.g. of the event error of the Responses API,
    /// is read with its code if it has one, also next to other content.
    /// </summary>
    [Test]
    public void TryGetMessage_ReadsErrorContent()
    {
        ChatResponseUpdate withCode = new() { Contents = { new ErrorContent(kGatewayError) { ErrorCode = kErrorCode } } };
        ChatResponseUpdate withoutCode = new() { Contents = { new TextContent(kFirstText), new ErrorContent(kGatewayError) } };

        Assert.Multiple(() =>
        {
            Assert.That(ProviderStreamError.TryGetMessage(withCode, out string? messageWithCode), Is.True);
            Assert.That(messageWithCode, Is.EqualTo($"{kErrorCode}: {kGatewayError}"));
            Assert.That(ProviderStreamError.TryGetMessage(withoutCode, out string? messageWithoutCode), Is.True);
            Assert.That(messageWithoutCode, Is.EqualTo(kGatewayError));
        });
    }

    /// <summary>
    /// Verifies that a failed response of the Responses API is read with the code and text of its error, and with a note
    /// if it has no error.
    /// </summary>
    [Test]
    public void TryGetMessage_ReadsFailedResponse()
    {
        bool withError = ProviderStreamError.TryGetMessage(CreateResponsesUpdate(kFailedResponseEvent), out string? errorMessage);
        bool withoutError = ProviderStreamError.TryGetMessage(CreateResponsesUpdate(kFailedResponseWithoutErrorEvent), out string? noteMessage);

        Assert.Multiple(() =>
        {
            Assert.That(withError, Is.True);
            Assert.That(errorMessage, Is.EqualTo($"server_error: {kGatewayError}"));
            Assert.That(withoutError, Is.True);
            Assert.That(noteMessage, Is.EqualTo("the response failed without error"));
        });
    }

    /// <summary>
    /// Verifies that an incomplete response of the Responses API is read with the reason why the model stopped, and with
    /// a note if it has no reason.
    /// </summary>
    [Test]
    public void TryGetMessage_ReadsIncompleteResponse()
    {
        bool maxOutputTokens = ProviderStreamError.TryGetMessage(CreateResponsesUpdate(kIncompleteResponseEvent), out string? lengthMessage);
        bool contentFilter = ProviderStreamError.TryGetMessage(CreateResponsesUpdate(kContentFilterResponseEvent), out string? filterMessage);
        bool withoutReason = ProviderStreamError.TryGetMessage(CreateResponsesUpdate(kIncompleteResponseWithoutReasonEvent), out string? noteMessage);

        Assert.Multiple(() =>
        {
            Assert.That(maxOutputTokens, Is.True);
            Assert.That(lengthMessage, Is.EqualTo(kIncompleteText));
            Assert.That(contentFilter, Is.True);
            Assert.That(filterMessage, Is.EqualTo("the response is incomplete: content_filter"));
            Assert.That(withoutReason, Is.True);
            Assert.That(noteMessage, Is.EqualTo("the response is incomplete without reason"));
        });
    }

    /// <summary>
    /// Verifies that an incomplete response after a part of the answer fails the stream with the reason why the model
    /// stopped, after the part was passed on, instead of ending the answer cut off without a trace.
    /// </summary>
    [Test]
    public async Task Stream_WithIncompleteResponseAfterText_FailsWithItsReason()
    {
        List<ChatResponseUpdate> updates = [new ChatResponseUpdate(ChatRole.Assistant, kFirstText), CreateResponsesUpdate(kIncompleteResponseEvent)];
        using StreamAnswerGuardChatClient guard = new(new FixedStreamChatClient(updates), AiProvider.OpenAiResponses, kModel);
        List<ChatResponseUpdate> received = [];

        AiProviderInvalidAnswerException? exception = await Assert.ThrowsAsync<AiProviderInvalidAnswerException>(async () =>
        {
            await foreach (ChatResponseUpdate update in guard.GetStreamingResponseAsync(kPrompt))
            {
                received.Add(update);
            }
        });

        Assert.Multiple(() =>
        {
            Assert.That(exception!.Message, Is.EqualTo(
                $"The AI provider {AiProvider.OpenAiResponses} sent an error instead of its streamed answer for the model {kModel}: {kIncompleteText}"));
            Assert.That(received, Has.Count.EqualTo(1));
        });
    }

    /// <summary>
    /// Verifies that an error content fails the stream with its text, for every provider.
    /// </summary>
    [Test]
    public async Task Stream_WithErrorContent_FailsWithItsText()
    {
        List<ChatResponseUpdate> updates = [new ChatResponseUpdate { Contents = { new ErrorContent(kGatewayError) { ErrorCode = kErrorCode } } }];
        using StreamAnswerGuardChatClient guard = new(new FixedStreamChatClient(updates), AiProvider.OpenAiResponses, kModel);

        AiProviderInvalidAnswerException? exception = await Assert.ThrowsAsync<AiProviderInvalidAnswerException>(() => ReadAllAsync(guard, CancellationToken.None));

        Assert.That(exception!.Message, Is.EqualTo(
            $"The AI provider {AiProvider.OpenAiResponses} sent an error instead of its streamed answer for the model {kModel}: {kErrorCode}: {kGatewayError}"));
    }

    /// <summary>
    /// Verifies that a stream without update whose request was cancelled ends as cancelled, not as invalid answer.
    /// </summary>
    [Test]
    public async Task Stream_CancelledWithoutUpdate_IsCancelled()
    {
        using StreamAnswerGuardChatClient guard = new(new FixedStreamChatClient(kNoUpdates), AiProvider.OpenAi, kModel);
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();

        await Assert.CatchAsync<OperationCanceledException>(() => ReadAllAsync(guard, cancellation.Token));
    }

    /// <summary>
    /// Verifies that an answer that is not streamed passes unchanged, even an empty one.
    /// </summary>
    [Test]
    public async Task Response_NotStreamed_PassesUnchanged()
    {
        ChatResponse emptyResponse = new();
        using StreamAnswerGuardChatClient guard = new(new FixedStreamChatClient(kNoUpdates, emptyResponse), AiProvider.Ollama, kModel);

        ChatResponse response = await guard.GetResponseAsync(kPrompt);

        Assert.That(response, Is.SameAs(emptyResponse));
    }

    /// <summary>
    /// Verifies that the model is put on one line in the message, so that it cannot add lines to the log.
    /// </summary>
    [Test]
    public async Task Stream_WithoutUpdate_PutsTheModelOnOneLine()
    {
        using StreamAnswerGuardChatClient guard = new(new FixedStreamChatClient(kNoUpdates), AiProvider.Anthropic, kModelWithLineBreak);

        AiProviderInvalidAnswerException? exception = await Assert.ThrowsAsync<AiProviderInvalidAnswerException>(() => ReadAllAsync(guard, CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(exception!.Message, Does.Contain($"for the model {kModelOnOneLine} without content"));
            Assert.That(exception.Message, Does.Not.Contain("\n"));
        });
    }

    /// <summary>
    /// Verifies that the guard needs a model.
    /// </summary>
    [Test]
    public void Ctor_WithoutModel_Throws()
    {
        using FixedStreamChatClient inner = new(kNoUpdates);

        Assert.Throws<ArgumentNullException>(() => _ = new StreamAnswerGuardChatClient(inner, AiProvider.OpenAi, null!));
    }

    /// <summary>
    /// Verifies that the factory wraps the client of the provider in the guard.
    /// </summary>
    [Test]
    public void Create_WrapsTheProviderClientInTheGuard()
    {
        AiProviderSettings settings = new()
        {
            Provider = AiProvider.OpenAi,
            Model = kModel,
            ApiKey = "sk-test",
            Endpoint = new Uri("http://127.0.0.1:1/v1/"),
            ContextWindowTokens = 8192
        };
        using IChatClient chatClient = ChatClientFactory.Create(settings);

        Assert.That(chatClient.GetService<StreamAnswerGuardChatClient>(), Is.Not.Null);
    }

    /// <summary>
    /// Returns the update the OpenAI client makes of an event of a streamed answer: without content, with the update of
    /// the SDK read from the event as raw representation.
    /// </summary>
    private static ChatResponseUpdate CreateOpenAiUpdate(string streamEvent)
    {
        StreamingChatCompletionUpdate rawUpdate = ModelReaderWriter.Read<StreamingChatCompletionUpdate>(BinaryData.FromString(streamEvent))!;
        return new ChatResponseUpdate { RawRepresentation = rawUpdate };
    }

    /// <summary>
    /// Returns the update the Responses client makes of an event of a streamed answer that it turns into no content:
    /// with the update of the SDK read from the event as raw representation.
    /// </summary>
    private static ChatResponseUpdate CreateResponsesUpdate(string streamEvent)
    {
        StreamingResponseUpdate rawUpdate = ModelReaderWriter.Read<StreamingResponseUpdate>(BinaryData.FromString(streamEvent))!;
        return new ChatResponseUpdate { RawRepresentation = rawUpdate };
    }

    /// <summary>
    /// Reads all updates of a streamed answer of the client.
    /// </summary>
    private static async Task<List<ChatResponseUpdate>> ReadAllAsync(IChatClient chatClient, CancellationToken cancellationToken)
    {
        List<ChatResponseUpdate> updates = [];
        await foreach (ChatResponseUpdate update in chatClient.GetStreamingResponseAsync(kPrompt, cancellationToken: cancellationToken))
        {
            updates.Add(update);
        }
        return updates;
    }

    /// <summary>
    /// Chat client streaming fixed updates and answering a request that is not streamed with a fixed response; a
    /// cancelled request ends its stream without update, like an SDK that checks the token only between updates.
    /// </summary>
    private sealed class FixedStreamChatClient(List<ChatResponseUpdate> updates, ChatResponse? response = null) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(response ?? new ChatResponse());
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            foreach (ChatResponseUpdate update in updates.TakeWhile(_ => !cancellationToken.IsCancellationRequested))
            {
                yield return update;
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null)
        {
            return serviceType.IsInstanceOfType(this) ? this : null;
        }

        public void Dispose()
        {
            // nothing to dispose, the client holds no resources
        }
    }
}
