using FWO.Ai.Harness.Mcp;
using FWO.Data.Ai;
using FWO.Encryption;
using FWO.Logging;

namespace FWO.Ai.Harness.Settings;

/// <summary>Loads the optional tool servers without affecting the model or the internal FWO MCP server.</summary>
internal sealed class ExternalMcpSettingsRefresh(FwoAiConfigReader reader, ExternalMcpServers catalog, Func<string>? mainKeyProvider = null)
{
    private bool readFailed;
    private readonly Func<string> getMainKey = mainKeyProvider ?? AesEnc.GetMainKey;

    /// <summary>Publishes the latest catalog, omitting invalid entries and revoking the catalog if it cannot be read.</summary>
    internal async Task RefreshAsync(CancellationToken cancellationToken)
    {
        try
        {
            List<ExternalMcpServerRow> rows = await reader.ReadExternalMcpServersAsync(cancellationToken);
            List<ExternalMcpServer> enabled = [];
            foreach (ExternalMcpServerRow row in rows)
            {
                AddValidServer(row, enabled);
            }
            catalog.Replace(enabled);
            readFailed = false;
        }
        catch (Exception exception) when (exception is not OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            catalog.Replace([]);
            if (!readFailed)
            {
                Log.WriteWarning("External MCP settings", $"External MCP servers were disabled because their settings could not be read ({exception.GetType().Name}).");
            }
            readFailed = true;
        }
    }

    /// <summary>Resolves the credential only for a valid enabled OAuth entry.</summary>
    private void AddValidServer(ExternalMcpServerRow row, List<ExternalMcpServer> enabled)
    {
        ExternalMcpServerSettings? settings = row.Configuration;
        if (settings is not { Enabled: true } || settings.Id == Guid.Empty || !settings.IsValid())
        {
            return;
        }
        if (!settings.UsesOAuth)
        {
            enabled.Add(new(settings));
            return;
        }
        if (string.IsNullOrWhiteSpace(row.ClientId) || string.IsNullOrWhiteSpace(row.ClientSecret))
        {
            return;
        }
        try
        {
            if (AesEnc.TryDecrypt(row.ClientSecret, getMainKey(), out string secret) && !string.IsNullOrWhiteSpace(secret))
            {
                enabled.Add(new(settings, row.ClientId.Trim(), secret));
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Log.WriteWarning("External MCP settings", $"The credential of external MCP server {settings.Id} could not be read ({exception.GetType().Name}).");
        }
    }
}
