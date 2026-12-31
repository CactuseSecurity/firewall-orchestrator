using FWO.Data.Ai;
using Newtonsoft.Json;
using System.Text.Json.Serialization;

namespace FWO.Ai.Harness.Settings;

/// <summary>Enabled server and the encrypted credential from the harness-only view.</summary>
internal sealed class ExternalMcpServerRow
{
    [JsonProperty("configuration"), JsonPropertyName("configuration")]
    public ExternalMcpServerSettings? Configuration { get; set; }

    [JsonProperty("client_id"), JsonPropertyName("client_id")]
    public string? ClientId { get; set; }

    [JsonProperty("client_secret"), JsonPropertyName("client_secret")]
    public string? ClientSecret { get; set; }
}
