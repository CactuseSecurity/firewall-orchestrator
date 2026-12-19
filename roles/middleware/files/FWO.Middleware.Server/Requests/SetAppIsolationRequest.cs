using FWO.Middleware.Server.OpenApi;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FWO.Middleware.Server.Requests;

/// <summary>
/// Request of the isolation of an app: the workloads carrying its App label are set to enforce the whole policy, or back
/// to visibility only, on every management that allows owner-controlled isolation.
/// </summary>
/// <remarks>
/// The authoritative description of every key is kept in <see cref="SetAppIsolationValidationSchema"/>, so API
/// documentation and validation help text cannot diverge. The XML documentation below repeats it for the generated
/// OpenAPI document.
/// </remarks>
public sealed class SetAppIsolationRequest : IRequestWithRootAdditionalData
{
    private SetAppIsolationOptions options = new();

    /// <summary>
    /// Id of the owner (app) whose workloads are isolated. Required and greater than 0; a modeller may only name an
    /// owner they are responsible for.
    /// </summary>
    /// <remarks>
    /// Nullable rather than marked as required for the deserializer, so that an omitted key is reported by the
    /// aggregating validator together with every other error of the request.
    /// </remarks>
    [OpenApiRequired]
    [JsonPropertyName("ownerId")]
    public int? OwnerId { get; set; }

    /// <summary>
    /// True to isolate the workloads of the app (enforcement of the whole policy), false to revert them to visibility only.
    /// Required.
    /// </summary>
    [OpenApiRequired]
    [JsonPropertyName("isolate")]
    public bool? Isolate { get; set; }

    /// <summary>
    /// Optional options. Defaults to an empty object; there are no options yet. An explicit <c>null</c> is treated like
    /// the default.
    /// </summary>
    [JsonPropertyName("options")]
    public SetAppIsolationOptions Options
    {
        get => options;
        set => options = value ?? new SetAppIsolationOptions();
    }

    /// <summary>
    /// Additional request data. Any key captured here is unsupported and is reported back to the caller.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}

/// <summary>
/// Options of the isolation of an app; there are none yet.
/// </summary>
public sealed class SetAppIsolationOptions : IRequestWithAdditionalData
{
    /// <summary>
    /// Additional request data. Any key captured here is unsupported and is reported back to the caller.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}
