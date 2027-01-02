using FWO.Data.Middleware;
using FWO.Middleware.Server.OpenApi;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FWO.Middleware.Server.Requests;

/// <summary>
/// Request of the preview of the removal of FWO's objects from a test management: lists the objects without changing
/// anything.
/// </summary>
/// <remarks>
/// The authoritative description of every key is kept in <see cref="TestManagementResetValidationSchema"/>; the XML
/// documentation below repeats it for the generated OpenAPI document.
/// </remarks>
public sealed class TestManagementResetPreviewRequest : IRequestWithRootAdditionalData
{
    private TestManagementResetPreviewOptions options = new();

    /// <summary>
    /// Id of the test management. Required and greater than 0; the management must support the removal (Illumio) and have
    /// the device specific setting testManagementResetAllowed set at the management.
    /// </summary>
    /// <remarks>
    /// Nullable rather than marked as required for the deserializer, so that an omitted key is reported by the
    /// aggregating validator together with every other error of the request.
    /// </remarks>
    [OpenApiRequired]
    [JsonPropertyName("managementId")]
    public int? ManagementId { get; set; }

    /// <summary>Optional options. Defaults to an empty object; an explicit <c>null</c> is treated like the default.</summary>
    [JsonPropertyName("options")]
    public TestManagementResetPreviewOptions Options
    {
        get => options;
        set => options = value ?? new TestManagementResetPreviewOptions();
    }

    /// <summary>Additional request data. Any key captured here is unsupported and is reported back to the caller.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}

/// <summary>Options of the preview.</summary>
public sealed class TestManagementResetPreviewOptions : IRequestWithAdditionalData
{
    /// <summary>
    /// Whether the labels FWO created are also taken off the workloads (the labels themselves stay). Optional; null or
    /// omitted means false.
    /// </summary>
    [JsonPropertyName("removeAppLabels")]
    public bool? RemoveAppLabels { get; set; }

    /// <summary>
    /// Number of objects returned, 1 to 500. Optional; null or omitted returns 500. The X-Has-More header tells whether
    /// more follow.
    /// </summary>
    [JsonPropertyName("limit")]
    public int? Limit { get; set; } = TestManagementResetLimits.kMaxPreviewLimit;

    /// <summary>Number of objects skipped, at least 0. Optional; null or omitted skips none.</summary>
    [JsonPropertyName("offset")]
    public int? Offset { get; set; }

    /// <summary>Additional request data. Any key captured here is unsupported and is reported back to the caller.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}
