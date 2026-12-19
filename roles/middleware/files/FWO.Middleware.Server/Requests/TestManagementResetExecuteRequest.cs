using FWO.Middleware.Server.OpenApi;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FWO.Middleware.Server.Requests;

/// <summary>
/// Request of the removal of FWO's objects from a test management: deletes the previewed objects that still are objects
/// of FWO, after the admin typed the name of the management.
/// </summary>
/// <remarks>
/// The authoritative description of every key is kept in <see cref="TestManagementResetValidationSchema"/>; the XML
/// documentation below repeats it for the generated OpenAPI document.
/// </remarks>
public sealed class TestManagementResetExecuteRequest : IRequestWithRootAdditionalData
{
    private TestManagementResetExecuteOptions options = new();

    /// <summary>
    /// Id of the test management. Required and greater than 0; the management must support the removal (Illumio) and have
    /// the device specific setting testManagementResetAllowed set at the management.
    /// </summary>
    [OpenApiRequired]
    [JsonPropertyName("managementId")]
    public int? ManagementId { get; set; }

    /// <summary>
    /// The name of the management, typed as confirmation. Required; must equal the name of the management exactly, at most
    /// 1024 characters.
    /// </summary>
    [OpenApiRequired]
    [JsonPropertyName("confirmName")]
    public string? ConfirmName { get; set; }

    /// <summary>
    /// Ids of the previewed objects to delete. Required, 1 to 5000 distinct, non-empty ids of at most 256 characters. Ids
    /// that are no objects of FWO (any more) are skipped.
    /// </summary>
    [OpenApiRequired]
    [JsonPropertyName("objectIds")]
    public List<string>? ObjectIds { get; set; }

    /// <summary>Optional options. Defaults to an empty object; there are no options yet.</summary>
    [JsonPropertyName("options")]
    public TestManagementResetExecuteOptions Options
    {
        get => options;
        set => options = value ?? new TestManagementResetExecuteOptions();
    }

    /// <summary>Additional request data. Any key captured here is unsupported and is reported back to the caller.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}

/// <summary>Options of the removal; there are none yet.</summary>
public sealed class TestManagementResetExecuteOptions : IRequestWithAdditionalData
{
    /// <summary>Additional request data. Any key captured here is unsupported and is reported back to the caller.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}
