using FWO.Api.Client;
using Microsoft.Net.Http.Headers;
using System.Net.Http.Headers;

namespace FWO.Ai.Mcp;

/// <summary>
/// Connects the tools to the FWO API with the JWT of the user calling them, taken from the current MCP request, so that
/// the Hasura permissions of that user (tenant, visible managements, editable owners) apply. The tools never use an
/// identity of their own.
/// </summary>
/// <param name="httpContextAccessor">Accesses the current MCP request</param>
/// <param name="connectToApi">Creates a connection to the FWO API sending the given JWT</param>
internal sealed class CallerApiConnectionFactory(IHttpContextAccessor httpContextAccessor, Func<string, ApiConnection> connectToApi)
{
    private const string kBearerScheme = "Bearer";

    /// <summary>
    /// Returns a new connection to the FWO API with the JWT of the caller; the caller disposes it.
    /// </summary>
    /// <exception cref="InvalidOperationException">There is no current request, or it carries no bearer token.</exception>
    internal ApiConnection Connect()
    {
        return connectToApi(GetCallerAccessToken());
    }

    /// <summary>
    /// Returns the JWT the current request carries as bearer token. The authentication of the MCP endpoint has validated
    /// it before a tool runs.
    /// </summary>
    /// <exception cref="InvalidOperationException">There is no current request, or it carries no bearer token.</exception>
    internal string GetCallerAccessToken()
    {
        string? authorization = httpContextAccessor.HttpContext?.Request.Headers[HeaderNames.Authorization].ToString();
        if (AuthenticationHeaderValue.TryParse(authorization, out AuthenticationHeaderValue? header)
            && header.Scheme.Equals(kBearerScheme, StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(header.Parameter))
        {
            return header.Parameter;
        }
        throw new InvalidOperationException("The tool can only read FWO data in an MCP request carrying the access token of a user.");
    }
}
