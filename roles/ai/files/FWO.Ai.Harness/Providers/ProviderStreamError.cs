using Microsoft.Extensions.AI;
using OpenAI.Chat;
using OpenAI.Responses;
using System.ClientModel.Primitives;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

// the Responses API is experimental in the OpenAI SDK 2.14 (OPENAI001); a change in a later SDK version shows up when
// building
#pragma warning disable OPENAI001

namespace FWO.Ai.Harness.Providers;

/// <summary>
/// Reads the error a provider, or an API gateway in front of it, may send as event of a streamed answer instead of the
/// answer. The SDKs end such a stream without exception:
/// <list type="bullet">
/// <item>an error content of Microsoft.Extensions.AI, e.g. for the event error of the OpenAI Responses API;</item>
/// <item>an error object in a Chat Completions stream, e.g. <c>data: {"error": "Function tools with reasoning_effort are
/// not supported ...", "object": "error"}</c>, which the OpenAI SDK reads as update without content, keeping the error
/// object as additional property of its update;</item>
/// <item>the event response.failed of the OpenAI Responses API, an update without content holding the failed response
/// with its error;</item>
/// <item>the event response.incomplete of the OpenAI Responses API, an update without content and, unlike the answer that
/// is not streamed, without finish reason, holding the reason why the model stopped, e.g. max_output_tokens or
/// content_filter.</item>
/// </list>
/// </summary>
internal static class ProviderStreamError
{
    private const string kErrorProperty = "error";
    private const string kMessageProperty = "message";
    private const string kFailedWithoutError = "the response failed without error";
    private const string kIncomplete = "the response is incomplete";
    private const string kIncompleteWithoutReason = "the response is incomplete without reason";

    /// <summary>
    /// Returns the error text of an update that holds an error, on one line and cut like the content of an error answer
    /// (see <see cref="ProviderErrorLog.DescribeContent"/>), with the code of the error if there is one. An error object
    /// of a Chat Completions stream is only read from an update without content and without finish reason.
    /// </summary>
    /// <param name="update">Update of a streamed answer</param>
    /// <param name="message">The error text; null if the update holds no error</param>
    /// <returns>Whether the update holds an error.</returns>
    internal static bool TryGetMessage(ChatResponseUpdate update, [NotNullWhen(true)] out string? message)
    {
        string? errorText = GetErrorContentText(update) ?? update.RawRepresentation switch
        {
            StreamingChatCompletionUpdate chatUpdate when !StreamAnswerGuardChatClient.IsPartOfAnswer(update) => GetChatCompletionErrorText(chatUpdate),
            StreamingResponseFailedUpdate failedUpdate => GetFailedResponseText(failedUpdate),
            StreamingResponseIncompleteUpdate incompleteUpdate => GetIncompleteResponseText(incompleteUpdate),
            _ => null
        };
        message = errorText == null ? null : ProviderErrorLog.DescribeContent(errorText);
        return message != null;
    }

    /// <summary>
    /// Returns the text of the first error content of an update; null if it has none.
    /// </summary>
    private static string? GetErrorContentText(ChatResponseUpdate update)
    {
        ErrorContent? errorContent = update.Contents.OfType<ErrorContent>().FirstOrDefault();
        return errorContent == null ? null : WithCode(errorContent.ErrorCode, errorContent.Message);
    }

    /// <summary>
    /// Returns the text of the error object of a Chat Completions update; null if it has none.
    /// </summary>
    private static string? GetChatCompletionErrorText(StreamingChatCompletionUpdate chatUpdate)
    {
        using JsonDocument document = JsonDocument.Parse(ModelReaderWriter.Write(chatUpdate));
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(kErrorProperty, out JsonElement error)
            || error.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }
        return GetErrorText(error);
    }

    /// <summary>
    /// Returns the text of the error of a failed response of the Responses API.
    /// </summary>
    private static string GetFailedResponseText(StreamingResponseFailedUpdate failedUpdate)
    {
        ResponseError? error = failedUpdate.Response?.Error;
        return error == null ? kFailedWithoutError : WithCode(error.Code.ToString(), error.Message);
    }

    /// <summary>
    /// Returns the text of an incomplete response of the Responses API, with the reason why the model stopped.
    /// </summary>
    private static string GetIncompleteResponseText(StreamingResponseIncompleteUpdate incompleteUpdate)
    {
        ResponseIncompleteStatusReason? reason = incompleteUpdate.Response?.IncompleteStatusDetails?.Reason;
        return reason == null ? kIncompleteWithoutReason : $"{kIncomplete}: {reason}";
    }

    /// <summary>
    /// Returns the text of an error object: a text as it is, the property message of an object if it is a text, else the
    /// JSON of the error.
    /// </summary>
    private static string GetErrorText(JsonElement error)
    {
        if (error.ValueKind == JsonValueKind.String)
        {
            return error.GetString() ?? "";
        }
        bool hasMessage = error.ValueKind == JsonValueKind.Object && error.TryGetProperty(kMessageProperty, out JsonElement errorMessage)
            && errorMessage.ValueKind == JsonValueKind.String;
        return hasMessage ? error.GetProperty(kMessageProperty).GetString() ?? "" : error.GetRawText();
    }

    /// <summary>
    /// Returns the message of an error with its code in front, if there is a code.
    /// </summary>
    private static string WithCode(string? code, string? message)
    {
        return string.IsNullOrWhiteSpace(code) ? message ?? "" : $"{code}: {message}";
    }
}
