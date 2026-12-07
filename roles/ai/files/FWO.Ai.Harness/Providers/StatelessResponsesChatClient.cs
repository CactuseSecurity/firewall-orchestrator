using Microsoft.Extensions.AI;
using OpenAI.Responses;

// the Responses API is experimental in the OpenAI SDK 2.14 (OPENAI001); a change in a later SDK version shows up when
// building
#pragma warning disable OPENAI001

namespace FWO.Ai.Harness.Providers;

/// <summary>
/// Chat client around the client of the OpenAI Responses API that keeps every request stateless: the provider does not
/// store the answer (store false), so no conversation id is returned and every request carries the whole history, which
/// the agent keeps and compacts itself, like with the Chat Completions API. A request cannot switch storing on.
/// It also requests the encrypted reasoning of a reasoning model (include reasoning.encrypted_content), which the client
/// sends back with the tool results of the same turn, so that the model keeps its reasoning between the tool calls
/// although nothing is stored. Without it, the client leaves the reasoning out of the history.
/// </summary>
internal sealed class StatelessResponsesChatClient : DelegatingChatClient
{
    /// <summary>
    /// Creates the client.
    /// </summary>
    /// <param name="innerClient">Client of the Responses API; disposed with this client</param>
    internal StatelessResponsesChatClient(IChatClient innerClient) : base(innerClient)
    {
    }

    /// <inheritdoc />
    public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        return base.GetResponseAsync(messages, WithStatelessResponses(options), cancellationToken);
    }

    /// <inheritdoc />
    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        return base.GetStreamingResponseAsync(messages, WithStatelessResponses(options), cancellationToken);
    }

    /// <summary>
    /// Returns a copy of the options of a request whose options of the Responses API do not store the answer and request
    /// the encrypted reasoning; the options of the Responses API the request creates itself are kept otherwise. The
    /// caller's options are not changed.
    /// </summary>
    /// <param name="options">Options of the request; none if null</param>
    internal static ChatOptions WithStatelessResponses(ChatOptions? options)
    {
        ChatOptions statelessOptions = options?.Clone() ?? new ChatOptions();
        Func<IChatClient, object?>? requestFactory = statelessOptions.RawRepresentationFactory;
        statelessOptions.RawRepresentationFactory = chatClient => CreateStatelessOptions(requestFactory?.Invoke(chatClient));
        return statelessOptions;
    }

    /// <summary>
    /// Returns the options of the Responses API of a request, or new ones, with storing switched off and the encrypted
    /// reasoning requested.
    /// </summary>
    /// <param name="requestOptions">Options the request creates itself; null or of another type if none</param>
    private static CreateResponseOptions CreateStatelessOptions(object? requestOptions)
    {
        CreateResponseOptions responseOptions = requestOptions as CreateResponseOptions ?? new CreateResponseOptions();
        responseOptions.StoredOutputEnabled = false;
        if (!responseOptions.IncludedProperties.Contains(IncludedResponseProperty.ReasoningEncryptedContent))
        {
            responseOptions.IncludedProperties.Add(IncludedResponseProperty.ReasoningEncryptedContent);
        }
        return responseOptions;
    }
}
