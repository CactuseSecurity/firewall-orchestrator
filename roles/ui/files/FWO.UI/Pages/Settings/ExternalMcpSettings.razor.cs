using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Ai;
using FWO.Logging;
using FWO.Services;
using FWO.Ui.Services;
using Microsoft.AspNetCore.Components;
using Newtonsoft.Json;
using System.Text.Json.Serialization;

namespace FWO.Ui.Pages.Settings;

/// <summary>Administrative editor for the external MCP servers attached to the chat.</summary>
public partial class ExternalMcpSettings
{
    private const string kAuditTitle = "External MCP Server Settings";
    private static readonly string[] kAuthenticationMethods =
        [ExternalMcpServerSettings.kNoAuthentication, ExternalMcpServerSettings.kOAuthDiscovery];
    private static readonly string[] kTokenEndpointModes =
        [ExternalMcpServerSettings.kOAuthDiscovery, ExternalMcpServerSettings.kOAuthManual];

    [Inject] private ApiConnection apiConnection { get; set; } = null!;
    [Inject] private UserConfig userConfig { get; set; } = null!;
    [Inject] private AiSettingsApplyService applyService { get; set; } = null!;
    [CascadingParameter] private Action<Exception?, string, string, bool> DisplayMessageInUi { get; set; } = DefaultInit.DoNothing;
    private List<ExternalMcpServerSettings> servers = [];
    private List<Credential> credentials = [];
    private ExternalMcpServerSettings? edited;
    private ExternalMcpServerSettings? pendingDelete;
    private bool canEdit;
    private bool loaded;
    private bool busy;

    private Credential? SelectedCredential => credentials.Find(credential => credential.Id == edited?.CredentialId);

    private string AuthenticationMethod
    {
        get => edited?.UsesOAuth == true ? ExternalMcpServerSettings.kOAuthDiscovery : ExternalMcpServerSettings.kNoAuthentication;
        set
        {
            if (edited != null)
            {
                edited.AuthMode = value;
            }
        }
    }

    /// <summary>Loads the server list and credential names.</summary>
    protected override async Task OnInitializedAsync()
    {
        try
        {
            await ReloadAsync();
            List<Credential> available = await apiConnection.SendQueryAsync<List<Credential>>(DeviceQueries.getCredentialsWithoutSecrets);
            credentials = available.Where(credential => !credential.IsKeyPair && !string.IsNullOrWhiteSpace(credential.ImportUser))
                .OrderBy(credential => credential.Name).ToList();
            loaded = true;
        }
        catch (Exception exception)
        {
            DisplayMessageInUi(exception, userConfig.GetText("read_config"), "", true);
        }
    }

    /// <summary>Reads the current server settings after entry or after a mutation.</summary>
    private async Task ReloadAsync()
    {
        servers = await apiConnection.SendQueryAsync<List<ExternalMcpServerSettings>>(AiQueries.getExternalMcpServers);
    }

    /// <summary>Opens a new, disabled server.</summary>
    private void AddServer() => OpenServer(new ExternalMcpServerSettings(), true);

    /// <summary>Opens a copy of the selected server, leaving the list untouched until a save.</summary>
    private void OpenServer(ExternalMcpServerSettings server, bool editable)
    {
        edited = server with { };
        canEdit = editable;
    }

    /// <summary>Closes the editor.</summary>
    private void CloseEditor() => edited = null;

    /// <summary>Records the selected secret reference without fetching its value.</summary>
    private void SelectCredential(Credential? credential)
    {
        if (edited != null)
        {
            edited.CredentialId = credential?.Id;
        }
    }

    /// <summary>Returns the localized authentication choice.</summary>
    private string GetAuthModeName(string mode) => userConfig.GetText(mode switch
    {
        ExternalMcpServerSettings.kOAuthDiscovery => "ai_external_mcp_oauth_discovery",
        ExternalMcpServerSettings.kOAuthManual => "ai_external_mcp_oauth_manual",
        _ => "ai_external_mcp_no_auth"
    });

    /// <summary>Returns the authentication family independently of how the token endpoint is selected.</summary>
    private string GetAuthenticationName(string method) => userConfig.GetText(method == ExternalMcpServerSettings.kNoAuthentication
        ? "ai_external_mcp_no_auth" : "ai_auth_oauth2_client_credentials");

    /// <summary>Returns the option for discovering or manually entering the token endpoint.</summary>
    private string GetTokenEndpointModeName(string mode) => userConfig.GetText(mode == ExternalMcpServerSettings.kOAuthManual
        ? "ai_external_mcp_token_manual" : "ai_external_mcp_token_discovery");

    /// <summary>Updates the server switch independently of the provider settings.</summary>
    /// <returns>Whether the switch was stored.</returns>
    private Task<bool> ToggleAsync(ExternalMcpServerSettings server) => MutateAsync(async () =>
    {
        MutationResult result = await apiConnection.SendQueryAsync<MutationResult>(AiQueries.updateExternalMcpServer,
            new { id = server.Id, expectedRevision = server.Revision, changes = new { revision = Guid.NewGuid(), enabled = !server.Enabled } });
        bool toggled = result.AffectedRows == 1;
        if (toggled)
        {
            Log.WriteAudit(kAuditTitle, $"{(server.Enabled ? "Disabled" : "Enabled")} external MCP server: {server.Name} (id={server.Id})", userConfig.User.Name, userConfig.User.Dn);
        }
        return toggled;
    });

    /// <summary>Stores edits to the selected server.</summary>
    private async Task SaveAsync()
    {
        if (edited != null && canEdit && await SaveServerAsync(edited))
        {
            CloseEditor();
        }
    }

    /// <summary>Validates and stores a new revision, then asks the harness to refresh.</summary>
    private Task<bool> SaveServerAsync(ExternalMcpServerSettings server)
    {
        ExternalMcpServerSettings next = server with
        {
            Id = server.Id == Guid.Empty ? Guid.NewGuid() : server.Id,
            Revision = Guid.NewGuid(),
            Name = server.Name.Trim(),
            Endpoint = server.Endpoint.Trim(),
            OAuthScope = server.UsesOAuth ? TrimmedOrNull(server.OAuthScope) : null,
            OAuthResource = server.UsesOAuth ? TrimmedOrNull(server.OAuthResource) : null,
            OAuthIssuer = server.AuthMode == ExternalMcpServerSettings.kOAuthDiscovery ? TrimmedOrNull(server.OAuthIssuer) : null,
            TokenEndpoint = server.AuthMode == ExternalMcpServerSettings.kOAuthManual ? TrimmedOrNull(server.TokenEndpoint) : null,
            CredentialId = server.UsesOAuth ? server.CredentialId : null,
            OAuthUseBasic = server.AuthMode == ExternalMcpServerSettings.kOAuthManual && server.OAuthUseBasic
        };
        if (!next.IsValid())
        {
            DisplayMessageInUi(null, userConfig.GetText("save_ai_settings"), userConfig.GetText("ai_external_mcp_invalid"), true);
            return Task.FromResult(false);
        }
        return MutateAsync(() => PersistAsync(server, next));
    }

    /// <summary>Inserts a new server or checks that a stored revision is still current before updating it.</summary>
    private async Task<bool> PersistAsync(ExternalMcpServerSettings original, ExternalMcpServerSettings next)
    {
        if (original.Id == Guid.Empty)
        {
            ExternalMcpServerSettings stored = await apiConnection.SendQueryAsync<ExternalMcpServerSettings>(AiQueries.insertExternalMcpServer, new { server = next });
            bool inserted = stored.Id == next.Id;
            WriteServerAudit(inserted, "Added", next);
            return inserted;
        }
        MutationResult result = await apiConnection.SendQueryAsync<MutationResult>(AiQueries.updateExternalMcpServer,
            new { id = original.Id, expectedRevision = original.Revision, changes = next });
        bool updated = result.AffectedRows == 1;
        WriteServerAudit(updated, "Updated", next);
        return updated;
    }

    /// <summary>Writes a stored change of an external MCP server to the audit log, without any credential.</summary>
    /// <param name="stored">True if the change was stored, otherwise nothing is written.</param>
    /// <param name="change">What happened to the server, e.g. "Added".</param>
    /// <param name="server">The stored settings of the server.</param>
    private void WriteServerAudit(bool stored, string change, ExternalMcpServerSettings server)
    {
        if (stored)
        {
            // only the host of the endpoint: its path or query may carry a key
            string endpointHost = Uri.TryCreate(server.Endpoint, UriKind.Absolute, out Uri? endpoint) ? endpoint.Authority : "";
            Log.WriteAudit(kAuditTitle, $"{change} external MCP server: {server.Name} (id={server.Id}, endpoint host={endpointHost}, " +
                $"authentication={server.AuthMode}, credential id={server.CredentialId?.ToString() ?? "none"})", userConfig.User.Name, userConfig.User.Dn);
        }
    }

    /// <summary>Trims an optional field, treating blank text as absent.</summary>
    private static string? TrimmedOrNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Deletes the selected server after confirmation.</summary>
    private async Task DeleteAsync()
    {
        if (pendingDelete is { } server)
        {
            pendingDelete = null;
            await MutateAsync(async () =>
            {
                MutationResult result = await apiConnection.SendQueryAsync<MutationResult>(AiQueries.deleteExternalMcpServer,
                    new { id = server.Id, expectedRevision = server.Revision });
                bool deleted = result.AffectedRows == 1;
                WriteServerAudit(deleted, "Deleted", server);
                return deleted;
            });
        }
    }

    /// <summary>Clears the pending deletion when the confirmation closes.</summary>
    private void CancelDelete(bool display)
    {
        if (!display)
        {
            pendingDelete = null;
        }
    }

    /// <summary>Applies an authorized change and updates the harness and list.</summary>
    private async Task<bool> MutateAsync(Func<Task<bool>> mutate)
    {
        if (busy)
        {
            return false;
        }
        busy = true;
        try
        {
            if (!await mutate())
            {
                await ReloadAsync();
                DisplayMessageInUi(null, userConfig.GetText("save_ai_settings"), userConfig.GetText("ai_external_mcp_concurrent_change"), true);
                return false;
            }
            AiSettingsApplyMessage applyMessage = await applyService.ApplyAsync();
            await ReloadAsync();
            DisplayMessageInUi(null, userConfig.GetText("save_ai_settings"), applyMessage.GetText(userConfig), applyMessage.IsWarning);
            return true;
        }
        catch (Exception exception)
        {
            DisplayMessageInUi(exception, userConfig.GetText("save_ai_settings"), "", true);
            return false;
        }
        finally
        {
            busy = false;
        }
    }

    private sealed class MutationResult
    {
        [JsonProperty("affected_rows"), JsonPropertyName("affected_rows")]
        public int AffectedRows { get; set; }
    }
}
