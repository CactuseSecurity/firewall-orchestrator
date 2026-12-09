using FWO.Ai.Mcp.Help;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using System.Text.Json;

namespace FWO.Ai.Tests;

/// <summary>
/// API connection answering the text queries of the help tools of the MCP server from texts given by the test, the way
/// the API filters them, and recording the tokens and variables it is given.
/// </summary>
internal sealed class HelpTextApiConnection : ApiConnection
{
    private const string kKeysVariable = "keys";
    private const string kLanguagesVariable = "languages";
    private const string kLanguageVariable = "language";

    internal List<string> AuthHeaders { get; } = [];

    internal List<string> Queries { get; } = [];

    internal List<JsonElement> Variables { get; } = [];

    /// <summary>Texts of the table txt.</summary>
    internal List<HelpText> Texts { get; } = [];

    /// <summary>Texts of the table customtxt.</summary>
    internal List<HelpText> CustomTexts { get; } = [];

    /// <summary>Answer to delay the queries with until it completes; none if null.</summary>
    internal Task? Delay { get; set; }

    internal bool Disposed { get; private set; }

    /// <summary>
    /// Adds a text of the table txt.
    /// </summary>
    internal HelpTextApiConnection WithText(string key, string language, string text)
    {
        Texts.Add(new HelpText { Id = key, Language = language, Txt = text });
        return this;
    }

    /// <summary>
    /// Adds a text of the table customtxt.
    /// </summary>
    internal HelpTextApiConnection WithCustomText(string key, string language, string text)
    {
        CustomTexts.Add(new HelpText { Id = key, Language = language, Txt = text });
        return this;
    }

    public override void SetAuthHeader(string jwt)
    {
        AuthHeaders.Add(jwt);
    }

    public override async Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null,
        QueryChunkingOptions? chunkingOptions = null)
    {
        Queries.Add(query);
        JsonElement variableValues = JsonSerializer.SerializeToElement(variables);
        Variables.Add(variableValues);
        if (Delay != null)
        {
            await Delay;
        }
        List<string> keys = GetStrings(variableValues, kKeysVariable);
        if (query == AiQueries.getHelpTexts)
        {
            List<string> languages = GetStrings(variableValues, kLanguagesVariable);
            return (QueryResponseType)(object)Texts.Where(text => keys.Contains(text.Id) && languages.Contains(text.Language)).ToList();
        }
        if (query == AiQueries.getHelpCustomTexts)
        {
            string? language = variableValues.GetProperty(kLanguageVariable).GetString();
            return (QueryResponseType)(object)CustomTexts.Where(text => keys.Contains(text.Id) && text.Language == language).ToList();
        }
        throw new NotSupportedException($"Unexpected query {query}");
    }

    public override Task ReconnectSubscriptionsAsync(string jwt, CancellationToken ct) => throw new NotSupportedException();

    public override void SetRole(string role) => throw new NotSupportedException();

    public override void SetBestRole(System.Security.Claims.ClaimsPrincipal user, List<string> targetRoleList) => throw new NotSupportedException();

    public override void SwitchBack() => throw new NotSupportedException();

    public override Task<ApiResponse<QueryResponseType>> SendQuerySafeAsync<QueryResponseType>(string query, object? variables = null,
        string? operationName = null) => throw new NotSupportedException();

    public override GraphQlApiSubscription<SubscriptionResponseType> GetSubscription<SubscriptionResponseType>(Action<Exception> exceptionHandler,
        GraphQlApiSubscription<SubscriptionResponseType>.SubscriptionUpdate subscriptionUpdateHandler, string subscription, object? variables = null,
        string? operationName = null) => throw new NotSupportedException();

    public override void DisposeSubscriptions<T>() => throw new NotSupportedException();

    protected override void DisposeResources(bool disposing)
    {
        Disposed = true;
    }

    /// <summary>
    /// Returns the strings of an array variable.
    /// </summary>
    private static List<string> GetStrings(JsonElement variableValues, string name)
    {
        return variableValues.GetProperty(name).EnumerateArray().Select(element => element.GetString() ?? "").ToList();
    }
}

/// <summary>
/// Connects the help tools to a <see cref="HelpTextApiConnection"/>, recording the JWT of each connection.
/// </summary>
internal sealed class HelpTextApiConnector(HelpTextApiConnection connection)
{
    /// <summary>JWTs the connections were created with.</summary>
    internal List<string> AccessTokens { get; } = [];

    /// <summary>
    /// Returns the connection for the given JWT, as GraphQlApiConnection does: with the JWT as auth header.
    /// </summary>
    internal ApiConnection Connect(string accessToken)
    {
        AccessTokens.Add(accessToken);
        connection.SetAuthHeader(accessToken);
        return connection;
    }
}
