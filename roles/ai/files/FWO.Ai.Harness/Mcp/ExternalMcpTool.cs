using Microsoft.Extensions.AI;
using ModelContextProtocol.Client;
using System.Security.Cryptography;
using System.Text;

namespace FWO.Ai.Harness.Mcp;

/// <summary>Offers an external tool under a stable name that includes its server identity.</summary>
internal sealed class ExternalMcpTool(ExternalMcpServer server, McpClientTool tool) : DelegatingAIFunction(tool)
{
    internal const string kPrefix = "mcp_ext_";
    private const int kMaxServerLabel = 20;
    private const int kMaxToolLabel = 40;
    private const int kHashLength = 16;
    private static readonly TimeSpan kCallTimeout = TimeSpan.FromSeconds(30);

    /// <inheritdoc />
    public override string Name { get; } = CreateName(server, tool.Name);

    /// <inheritdoc />
    public override string Description => $"{Server.Settings.Name} ({tool.Name}): {tool.Description}";

    internal ExternalMcpServer Server { get; } = server;
    internal bool IsReadOnly => tool.ProtocolTool.Annotations?.ReadOnlyHint == true;

    /// <summary>Calls the external tool with an independent timeout inside the turn's concurrency and stop handling.</summary>
    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(kCallTimeout);
        return await base.InvokeCoreAsync(arguments, timeout.Token);
    }

    /// <summary>Creates a name accepted by model providers and unambiguous across server and tool names.</summary>
    internal static string CreateName(ExternalMcpServer server, string toolName)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{server.Settings.Id:N}/{toolName}"));
        string suffix = Convert.ToHexStringLower(hash)[..kHashLength];
        return $"{kPrefix}{ToLabel(server.Settings.Name, kMaxServerLabel)}__{ToLabel(toolName, kMaxToolLabel)}__{suffix}";
    }

    /// <summary>Keeps the readable part of a name within the provider's character and length constraints.</summary>
    private static string ToLabel(string value, int limit) =>
        string.Concat(value.Take(limit).Select(character => char.IsAsciiLetterOrDigit(character) ? char.ToLowerInvariant(character) : '-'));
}
