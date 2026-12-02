using FWO.Basics.Exceptions;
using FWO.Data.Ai;
using Microsoft.Extensions.AI;
using System.Runtime.CompilerServices;

namespace FWO.Ai.Harness.Providers;

/// <summary>
/// Chat client around the client of an AI provider that fails a streamed answer without a usable answer, which the SDKs
/// end without error, so that the run would end without an answer and without a trace in the log:
/// <list type="bullet">
/// <item>an update holding an error instead of the answer, e.g. of an API gateway in front of the model refusing an
/// option of the request, or a failed or incomplete response of the OpenAI Responses API (see
/// <see cref="ProviderStreamError"/>); its error text, for an incomplete response the reason why the model stopped,
/// becomes part of the message,</item>
/// <item>a stream ending without any content (text, tool call, usage, reasoning) and without a finish reason, e.g. a page
/// or a JSON document a gateway sent with HTTP 200 instead of server-sent events. A model always sends content or a
/// finish reason, even for an empty answer.</item>
/// </list>
/// Answers that are not streamed pass unchanged: the SDKs fail on a body they cannot read.
/// </summary>
internal sealed class StreamAnswerGuardChatClient : DelegatingChatClient
{
    private readonly AiProvider provider;
    private readonly string model;

    /// <summary>
    /// Creates the guard.
    /// </summary>
    /// <param name="innerClient">Client of the AI provider; disposed with the guard</param>
    /// <param name="provider">Provider the client talks to, for the message</param>
    /// <param name="model">Model the client requests, for the message; put on one line like in <see cref="ProviderErrorLog"/></param>
    internal StreamAnswerGuardChatClient(IChatClient innerClient, AiProvider provider, string model) : base(innerClient)
    {
        ArgumentNullException.ThrowIfNull(model);
        this.provider = provider;
        this.model = ProviderErrorLog.ToSingleLine(model, ProviderErrorLog.kMaxModelLength) ?? "";
    }

    /// <inheritdoc />
    /// <exception cref="AiProviderInvalidAnswerException">An update holds an error, or the stream ended without
    /// content and without finish reason while the request was not cancelled.</exception>
    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        bool hasAnswer = false;
        await foreach (ChatResponseUpdate update in base.GetStreamingResponseAsync(messages, options, cancellationToken))
        {
            if (ProviderStreamError.TryGetMessage(update, out string? errorMessage))
            {
                throw new AiProviderInvalidAnswerException(
                    $"The AI provider {provider} sent an error instead of its streamed answer for the model {model}: {errorMessage}");
            }
            hasAnswer = hasAnswer || IsPartOfAnswer(update);
            yield return update;
        }
        if (hasAnswer)
        {
            yield break;
        }
        cancellationToken.ThrowIfCancellationRequested();
        throw new AiProviderInvalidAnswerException(
            $"The AI provider {provider} ended its streamed answer for the model {model} without content and without finish reason; "
            + "an API gateway in front of the model may have answered instead of the model.");
    }

    /// <summary>
    /// Tells whether an update is part of an answer of a model: it has content or a finish reason. The first update of an
    /// Azure OpenAI stream, holding only the results of its content filter, has neither.
    /// </summary>
    /// <param name="update">Update of a streamed answer</param>
    internal static bool IsPartOfAnswer(ChatResponseUpdate update)
    {
        return update.Contents.Count > 0 || update.FinishReason != null;
    }
}
