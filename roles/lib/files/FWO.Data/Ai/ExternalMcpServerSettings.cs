using Newtonsoft.Json;
using System.Text.Json.Serialization;

namespace FWO.Data.Ai;

/// <summary>Configuration of a trusted MCP server available in the FWO chat.</summary>
public sealed record ExternalMcpServerSettings
{
    public const int kMaxNameLength = 100;
    public const int kMaxUrlLength = 2048;
    public const int kMaxScopeLength = 512;
    public const string kNoAuthentication = "none";
    public const string kOAuthDiscovery = "oauth_discovery";
    public const string kOAuthManual = "oauth_manual";
    public const string kApprovalIdPrefix = "ext_";

    [JsonProperty("id"), JsonPropertyName("id")]
    public Guid Id { get; set; }

    [JsonProperty("revision"), JsonPropertyName("revision")]
    public Guid Revision { get; set; }

    [JsonProperty("name"), JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonProperty("endpoint"), JsonPropertyName("endpoint")]
    public string Endpoint { get; set; } = "";

    [JsonProperty("enabled"), JsonPropertyName("enabled")]
    public bool Enabled { get; set; }

    [JsonProperty("auth_mode"), JsonPropertyName("auth_mode")]
    public string AuthMode { get; set; } = kNoAuthentication;

    [JsonProperty("credential_id"), JsonPropertyName("credential_id")]
    public int? CredentialId { get; set; }

    [JsonProperty("oauth_issuer"), JsonPropertyName("oauth_issuer")]
    public string? OAuthIssuer { get; set; }

    [JsonProperty("token_endpoint"), JsonPropertyName("token_endpoint")]
    public string? TokenEndpoint { get; set; }

    [JsonProperty("oauth_scope"), JsonPropertyName("oauth_scope")]
    public string? OAuthScope { get; set; }

    [JsonProperty("oauth_use_basic"), JsonPropertyName("oauth_use_basic")]
    public bool OAuthUseBasic { get; set; }

    [JsonProperty("oauth_resource"), JsonPropertyName("oauth_resource")]
    public string? OAuthResource { get; set; }

    [System.Text.Json.Serialization.JsonIgnore, Newtonsoft.Json.JsonIgnore]
    public bool UsesOAuth => AuthMode is kOAuthDiscovery or kOAuthManual;

    /// <summary>Returns whether the endpoint and authentication options form a complete configuration.</summary>
    public bool IsValid()
    {
        return !string.IsNullOrWhiteSpace(Name) && Name.Length <= kMaxNameLength
            && IsHttpsUri(Endpoint) && IsValidAuthentication();
    }

    /// <summary>Checks an absolute HTTPS URI suitable for endpoints or the resource identifier.</summary>
    public static bool IsHttpsUri(string? value)
    {
        return value is { Length: > 0 and <= kMaxUrlLength }
            && Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps
            && string.IsNullOrEmpty(uri.UserInfo) && !value.Contains('#');
    }

    /// <summary>Checks the options relevant to the selected authentication mode.</summary>
    private bool IsValidAuthentication()
    {
        if (AuthMode == kNoAuthentication)
        {
            return true;
        }
        bool validDestination = AuthMode switch
        {
            kOAuthDiscovery => IsHttpsUri(OAuthIssuer) && string.IsNullOrEmpty(new Uri(OAuthIssuer!).Query),
            kOAuthManual => IsHttpsUri(TokenEndpoint),
            _ => false
        };
        return validDestination && CredentialId is > 0
            && (OAuthScope == null || OAuthScope.Length <= kMaxScopeLength)
            && (string.IsNullOrEmpty(OAuthResource) || IsHttpsUri(OAuthResource));
    }
}
