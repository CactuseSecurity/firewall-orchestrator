using FWO.Ai.Harness.Providers;
using Microsoft.Extensions.AI;
using NUnit.Framework;
using OpenAI.Responses;
using System.Runtime.CompilerServices;

// the Responses API is experimental in the OpenAI SDK 2.14 (OPENAI001), like in the harness
#pragma warning disable OPENAI001

namespace FWO.Ai.Tests;

/// <summary>
/// Tests <see cref="StatelessResponsesChatClient"/>: every request to the OpenAI Responses API does not store the answer
/// and requests the encrypted reasoning, keeping the other options of the Responses API a request creates itself and
/// leaving the caller's options unchanged.
/// </summary>
[TestFixture]
internal class HarnessStatelessResponsesTest
{
    private const string kPrompt = "Hello";
    private const string kAnswer = "stateless answer";
    private const int kMaxOutputTokens = 77;
    private static readonly List<IncludedResponseProperty> kEncryptedReasoningOnly = [IncludedResponseProperty.ReasoningEncryptedContent];

    /// <summary>
    /// Verifies that a request without options gets options of the Responses API that do not store the answer and
    /// request the encrypted reasoning.
    /// </summary>
    [Test]
    public void WithStatelessResponses_WithoutOptions_SwitchesStoringOffAndRequestsReasoning()
    {
        ChatOptions statelessOptions = StatelessResponsesChatClient.WithStatelessResponses(null);

        CreateResponseOptions responseOptions = CreateResponseOptionsOf(statelessOptions);

        Assert.Multiple(() =>
        {
            Assert.That(responseOptions.StoredOutputEnabled, Is.False);
            Assert.That(responseOptions.IncludedProperties, Is.EqualTo(kEncryptedReasoningOnly));
        });
    }

    /// <summary>
    /// Verifies that the options of the Responses API a request creates itself are kept, but storing is switched off
    /// and the encrypted reasoning is requested once, and that the caller's options are not changed.
    /// </summary>
    [Test]
    public void WithStatelessResponses_KeepsOptionsOfRequestButStoring()
    {
        CreateResponseOptions requestResponseOptions = new() { StoredOutputEnabled = true, ParallelToolCallsEnabled = false };
        requestResponseOptions.IncludedProperties.Add(IncludedResponseProperty.ReasoningEncryptedContent);
        Func<IChatClient, object?> requestFactory = _ => requestResponseOptions;
        ChatOptions requestOptions = new() { MaxOutputTokens = kMaxOutputTokens, RawRepresentationFactory = requestFactory };

        ChatOptions statelessOptions = StatelessResponsesChatClient.WithStatelessResponses(requestOptions);
        CreateResponseOptions responseOptions = CreateResponseOptionsOf(statelessOptions);

        Assert.Multiple(() =>
        {
            Assert.That(responseOptions, Is.SameAs(requestResponseOptions));
            Assert.That(responseOptions.StoredOutputEnabled, Is.False);
            Assert.That(responseOptions.ParallelToolCallsEnabled, Is.False);
            Assert.That(responseOptions.IncludedProperties, Has.Count.EqualTo(1));
            Assert.That(statelessOptions, Is.Not.SameAs(requestOptions));
            Assert.That(statelessOptions.MaxOutputTokens, Is.EqualTo(kMaxOutputTokens));
            Assert.That(requestOptions.RawRepresentationFactory, Is.SameAs(requestFactory));
        });
    }

    /// <summary>
    /// Verifies that raw options of another type, which the Responses client would ignore, are replaced by new options of
    /// the Responses API.
    /// </summary>
    [Test]
    public void WithStatelessResponses_WithOtherRawOptions_CreatesResponseOptions()
    {
        ChatOptions requestOptions = new() { RawRepresentationFactory = _ => kAnswer };

        CreateResponseOptions responseOptions = CreateResponseOptionsOf(StatelessResponsesChatClient.WithStatelessResponses(requestOptions));

        Assert.Multiple(() =>
        {
            Assert.That(responseOptions.StoredOutputEnabled, Is.False);
            Assert.That(responseOptions.IncludedProperties, Does.Contain(IncludedResponseProperty.ReasoningEncryptedContent));
        });
    }

    /// <summary>
    /// Verifies that both the streamed and the not streamed request reach the inner client with the stateless options and
    /// the other options of the request.
    /// </summary>
    [Test]
    public async Task GetResponse_StreamedAndNot_PassStatelessOptionsOn()
    {
        RecordingChatClient innerClient = new();
        using StatelessResponsesChatClient chatClient = new(innerClient);
        ChatOptions requestOptions = new() { MaxOutputTokens = kMaxOutputTokens };

        ChatResponse response = await chatClient.GetResponseAsync(kPrompt, requestOptions);
        ChatResponse streamedResponse = await chatClient.GetStreamingResponseAsync(kPrompt, requestOptions).ToChatResponseAsync();

        Assert.Multiple(() =>
        {
            Assert.That(response.Text, Is.EqualTo(kAnswer));
            Assert.That(streamedResponse.Text, Is.EqualTo(kAnswer));
            Assert.That(innerClient.Options, Has.Count.EqualTo(2));
            Assert.That(innerClient.Options.Select(options => options?.MaxOutputTokens), Is.All.EqualTo(kMaxOutputTokens));
            Assert.That(innerClient.Options.Select(options => CreateResponseOptionsOf(options!).StoredOutputEnabled), Is.All.False);
            Assert.That(requestOptions.RawRepresentationFactory, Is.Null);
        });
    }

    /// <summary>
    /// Returns the options of the Responses API the factory of the options creates.
    /// </summary>
    private static CreateResponseOptions CreateResponseOptionsOf(ChatOptions options)
    {
        Assert.That(options.RawRepresentationFactory, Is.Not.Null);
        object? rawOptions = options.RawRepresentationFactory!(new RecordingChatClient());
        Assert.That(rawOptions, Is.InstanceOf<CreateResponseOptions>());
        return (CreateResponseOptions)rawOptions!;
    }

    /// <summary>
    /// Chat client recording the options of its requests and answering them with a fixed text.
    /// </summary>
    private sealed class RecordingChatClient : IChatClient
    {
        internal List<ChatOptions?> Options { get; } = [];

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            Options.Add(options);
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, kAnswer)));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Options.Add(options);
            await Task.Yield();
            yield return new ChatResponseUpdate(ChatRole.Assistant, kAnswer);
        }

        public object? GetService(Type serviceType, object? serviceKey = null)
        {
            return null;
        }

        public void Dispose()
        {
            // nothing to free
        }
    }
}
