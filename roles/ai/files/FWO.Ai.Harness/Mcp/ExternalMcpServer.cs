using FWO.Data.Ai;

namespace FWO.Ai.Harness.Mcp;

/// <summary>One revision of an enabled server, with service credentials kept out of its public configuration.</summary>
internal sealed class ExternalMcpServer(ExternalMcpServerSettings settings, string clientId = "", string clientSecret = "")
{
    internal ExternalMcpServerSettings Settings { get; } = settings with { };
    internal Uri Endpoint { get; } = new(settings.Endpoint);
    internal string ClientId { get; } = clientId;
    internal string ClientSecret { get; } = clientSecret;

    /// <summary>OAuth token provider of this revision, kept across chat runs; a changed configuration starts empty.</summary>
    internal ExternalMcpTokenSource TokenSource { get; } = new();

    /// <summary>Checks for a settings edit or a credential rotation.</summary>
    internal bool HasSameConfiguration(ExternalMcpServer other) =>
        Settings == other.Settings && ClientId == other.ClientId && ClientSecret == other.ClientSecret;
}
