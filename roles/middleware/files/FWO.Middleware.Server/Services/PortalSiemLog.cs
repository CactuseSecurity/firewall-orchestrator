using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using FWO.Middleware.Server.Controllers;

namespace FWO.Middleware.Server.Services;

/// <summary>
/// Building blocks of the SIEM audit entries written for the lookups a portal application sends on behalf of its
/// own users.
/// </summary>
/// <remarks>
/// All strings that do not come from the middleware itself are JSON-quoted, so they cannot add fields to the entry.
/// </remarks>
internal static class PortalSiemLog
{
    /// <summary>
    /// Log title of every portal entry.
    /// </summary>
    public const string kLogTitle = "Log type: portal-application";

    /// <summary>
    /// Outcome of an answered request.
    /// </summary>
    public const string kResultOk = "ok";

    /// <summary>
    /// Outcome of a request refused by the validation.
    /// </summary>
    public const string kResultRejected = "rejected";

    /// <summary>
    /// Outcome of a request that failed.
    /// </summary>
    public const string kResultError = "error";

    private const string kCallerNameClaim = "unique_name";
    private const string kCallerIdClaim = "x-hasura-user-id";

    // Relaxed escaping keeps non-ASCII names readable; quotes, backslashes and control characters are still escaped.
    private static readonly JsonSerializerOptions kValueSerializerOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>
    /// Builds the leading fields of an entry: time, request and caller.
    /// </summary>
    /// <remarks>
    /// The caller identity is taken from the authenticated JWT. The user given in the request body is logged as well,
    /// since a portal application calls on behalf of its own users.
    /// </remarks>
    /// <param name="requestContext">The portal user named in the request body.</param>
    /// <param name="requestId">The resolved request identifier.</param>
    /// <param name="caller">The authenticated principal of the caller, if any.</param>
    /// <param name="timestamp">The UTC time the request was received.</param>
    /// <returns>The fields as <c>Key: value</c> texts, to be extended by the caller.</returns>
    public static List<string> BuildCallerFields(RequestContext requestContext, string requestId, ClaimsPrincipal? caller, DateTime timestamp)
    {
        string callerName = caller?.FindFirstValue(kCallerNameClaim) ?? caller?.Identity?.Name ?? "";
        int callerId = int.TryParse(caller?.FindFirstValue(kCallerIdClaim), out int parsedCallerId) ? parsedCallerId : 0;

        return
        [
            $"DateTime: {timestamp:O}",
            $"RequestId: {Quote(requestId)}",
            $"CallerName: {Quote(callerName)}",
            $"CallerId: {callerId}",
            $"UserID: {Quote(requestContext.UserID)}",
            $"UserName: {Quote(requestContext.UserName)}"
        ];
    }

    /// <summary>
    /// Builds the fields of a rule UID selector. A longer value is cut and its length logged, so that a rejected request
    /// cannot flood the log.
    /// </summary>
    /// <param name="ruleUid">The rule UID as sent by the client.</param>
    /// <param name="maxLength">Maximum number of characters logged.</param>
    public static List<string> BuildRuleUidFields(string ruleUid, int maxLength)
    {
        List<string> fields = [$"RuleUid: {Quote(Cut(ruleUid, maxLength))}"];
        if (ruleUid.Length > maxLength)
        {
            fields.Add($"RuleUidLength: {ruleUid.Length}");
        }

        return fields;
    }

    /// <summary>
    /// Quotes a value that does not come from the middleware itself.
    /// </summary>
    /// <param name="value">The value; null is logged as an empty text.</param>
    public static string Quote(string? value)
    {
        return JsonSerializer.Serialize(value ?? "", kValueSerializerOptions);
    }

    /// <summary>
    /// Cuts a value to the length that is logged at most.
    /// </summary>
    /// <param name="value">The value; null stays null.</param>
    /// <param name="maxLength">Maximum number of characters kept.</param>
    public static string? Cut(string? value, int maxLength)
    {
        return value?[..Math.Min(value.Length, maxLength)];
    }
}
