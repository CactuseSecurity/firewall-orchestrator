using FWO.Basics.Exceptions;
using FWO.Data.Ai;
using Microsoft.Extensions.AI;
using System.Runtime.CompilerServices;

namespace FWO.Ai.Harness.Providers;

/// <summary>
/// Chat client around the client of an AI provider that fails a streamed answer ending without any update. A model
/// always sends at least one update, even for an empty answer. A stream without any update is an answer the SDK could not
/// read, e.g. a page or a JSON document an API gateway sent with HTTP 200 instead of server-sent events. The SDKs end
/// such a stream without error, so the run would end without an answer and without a trace in the log. Answers that are
/// not streamed pass unchanged: the SDKs fail on a body they cannot read.
/// </summary>
internal sealed class EmptyStreamGuardChatClient : DelegatingChatClient
{
    private readonly AiProvider provider;
    private readonly string model;

    /// <summary>
    /// Creates the guard.
    /// </summary>
    /// <param name="innerClient">Client of the AI provider; disposed with the guard</param>
    /// <param name="provider">Provider the client talks to, for the message</param>
    /// <param name="model">Model the client requests, for the message; put on one line like in <see cref="ProviderErrorLog"/></param>
    internal EmptyStreamGuardChatClient(IChatClient innerClient, AiProvider provider, string model) : base(innerClient)
    {
        ArgumentNullException.ThrowIfNull(model);
        this.provider = provider;
        this.model = ProviderErrorLog.ToSingleLine(model, ProviderErrorLog.kMaxModelLength) ?? "";
    }

    /// <inheritdoc />
    /// <exception cref="AiProviderEmptyAnswerException">The stream ended without any update and the request was not
    /// cancelled.</exception>
    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        bool hasUpdate = false;
        await foreach (ChatResponseUpdate update in base.GetStreamingResponseAsync(messages, options, cancellationToken))
        {
            hasUpdate = true;
            yield return update;
        }
        if (hasUpdate)
        {
            yield break;
        }
        cancellationToken.ThrowIfCancellationRequested();
        throw new AiProviderEmptyAnswerException(
            $"The AI provider {provider} sent no data in its streamed answer for the model {model}; "
            + "an API gateway in front of the model may have answered instead of the model.");
    }
}
