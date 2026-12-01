using FWO.Ai.Harness.Providers;
using FWO.Basics.Exceptions;
using FWO.Data.Ai;
using Microsoft.Extensions.AI;
using NUnit.Framework;
using System.Runtime.CompilerServices;

namespace FWO.Ai.Tests;

/// <summary>
/// Tests <see cref="EmptyStreamGuardChatClient"/>: a streamed answer without any update fails with
/// <see cref="AiProviderEmptyAnswerException"/>, naming provider and model on one line, while answers with updates, answers
/// that are not streamed and cancelled requests pass unchanged.
/// </summary>
[TestFixture]
internal class HarnessEmptyStreamGuardTest
{
    private const string kModel = "gpt-test";
    private const string kPrompt = "asdb";
    private const string kFirstText = "Hallo";
    private const string kSecondText = "!";
    private const string kModelWithLineBreak = "gpt-test\r\nwarn: forged entry";
    private const string kModelOnOneLine = "gpt-test warn: forged entry";

    private static readonly List<ChatResponseUpdate> kNoUpdates = [];

    /// <summary>
    /// Verifies that a stream ending without any update fails, naming provider and model.
    /// </summary>
    [Test]
    public void Stream_WithoutUpdate_FailsWithEmptyAnswer()
    {
        using EmptyStreamGuardChatClient guard = new(new FixedStreamChatClient(kNoUpdates), AiProvider.OpenAi, kModel);

        AiProviderEmptyAnswerException? exception = Assert.ThrowsAsync<AiProviderEmptyAnswerException>(() => ReadAllAsync(guard, CancellationToken.None));

        Assert.That(exception!.Message, Does.Contain($"The AI provider {AiProvider.OpenAi} sent no data in its streamed answer for the model {kModel}"));
    }

    /// <summary>
    /// Verifies that the updates of a stream pass unchanged, also an update without content like the first update of an
    /// Azure OpenAI stream holding only the results of its content filter.
    /// </summary>
    [Test]
    public async Task Stream_WithUpdates_PassesThemOn()
    {
        List<ChatResponseUpdate> updates =
        [
            new ChatResponseUpdate(),
            new ChatResponseUpdate(ChatRole.Assistant, kFirstText),
            new ChatResponseUpdate(ChatRole.Assistant, kSecondText) { FinishReason = ChatFinishReason.Stop }
        ];
        using EmptyStreamGuardChatClient guard = new(new FixedStreamChatClient(updates), AiProvider.OpenAi, kModel);

        List<ChatResponseUpdate> received = await ReadAllAsync(guard, CancellationToken.None);

        Assert.That(received, Is.EqualTo(updates));
    }

    /// <summary>
    /// Verifies that a stream without update whose request was cancelled ends as cancelled, not as empty answer.
    /// </summary>
    [Test]
    public void Stream_CancelledWithoutUpdate_IsCancelled()
    {
        using EmptyStreamGuardChatClient guard = new(new FixedStreamChatClient(kNoUpdates), AiProvider.OpenAi, kModel);
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();

        Assert.CatchAsync<OperationCanceledException>(() => ReadAllAsync(guard, cancellation.Token));
    }

    /// <summary>
    /// Verifies that an answer that is not streamed passes unchanged, even an empty one.
    /// </summary>
    [Test]
    public async Task Response_NotStreamed_PassesUnchanged()
    {
        ChatResponse emptyResponse = new();
        using EmptyStreamGuardChatClient guard = new(new FixedStreamChatClient(kNoUpdates, emptyResponse), AiProvider.Ollama, kModel);

        ChatResponse response = await guard.GetResponseAsync(kPrompt);

        Assert.That(response, Is.SameAs(emptyResponse));
    }

    /// <summary>
    /// Verifies that the model is put on one line in the message, so that it cannot add lines to the log.
    /// </summary>
    [Test]
    public void Stream_WithoutUpdate_PutsTheModelOnOneLine()
    {
        using EmptyStreamGuardChatClient guard = new(new FixedStreamChatClient(kNoUpdates), AiProvider.Anthropic, kModelWithLineBreak);

        AiProviderEmptyAnswerException? exception = Assert.ThrowsAsync<AiProviderEmptyAnswerException>(() => ReadAllAsync(guard, CancellationToken.None));

        Assert.Multiple(() =>
        {
            Assert.That(exception!.Message, Does.Contain($"for the model {kModelOnOneLine};"));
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

        Assert.Throws<ArgumentNullException>(() => _ = new EmptyStreamGuardChatClient(inner, AiProvider.OpenAi, null!));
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

        Assert.That(chatClient.GetService<EmptyStreamGuardChatClient>(), Is.Not.Null);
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
