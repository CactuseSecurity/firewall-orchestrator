using FWO.Middleware.Server.OpenApi;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FWO.Middleware.Server.Requests;

/// <summary>
/// Request of the compliance check of the access tasks of a stored workflow ticket.
/// </summary>
/// <remarks>
/// The authoritative description of every key is kept in <see cref="RequestTaskComplianceValidationSchema"/>, so API
/// documentation and validation help text cannot diverge. The XML documentation below repeats it for the generated
/// OpenAPI document.
/// </remarks>
public sealed class RequestTaskComplianceRequest : IRequestWithRootAdditionalData
{
    private RequestTaskComplianceRequestOptions options = new();

    /// <summary>
    /// Gets or sets the database id of the workflow ticket whose access tasks are checked. Required and greater than 0.
    /// </summary>
    /// <remarks>
    /// Nullable rather than marked as required for the deserializer, so that an omitted key is reported by the
    /// aggregating validator together with every other error of the request.
    /// </remarks>
    [OpenApiRequired]
    [JsonPropertyName("ticketId")]
    public long? TicketId { get; set; }

    /// <summary>
    /// Gets or sets the optional options. Defaults to an empty object; an explicit <c>null</c> is treated like the default.
    /// </summary>
    [JsonPropertyName("options")]
    public RequestTaskComplianceRequestOptions Options
    {
        get => options;
        set => options = value ?? new RequestTaskComplianceRequestOptions();
    }

    /// <summary>
    /// Gets or sets the additional request data. Any key captured here is unsupported and is reported back to the caller.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}

/// <summary>
/// Options of the compliance check of the access tasks of a workflow ticket.
/// </summary>
public sealed class RequestTaskComplianceRequestOptions : IRequestWithAdditionalData
{
    /// <summary>Maximum and default number of task results returned per page.</summary>
    public const int kMaxLimit = 1000;

    /// <summary>
    /// Gets or sets whether all access tasks are checked, ignoring stored positive results. Omitted, null or false reports
    /// tasks with a stored positive result as compliant without checking them again.
    /// </summary>
    [JsonPropertyName("recheckAll")]
    public bool? RecheckAll { get; set; }

    /// <summary>
    /// Gets or sets the maximum number of returned task results, between 1 and <see cref="kMaxLimit"/>. Omitted or null
    /// returns a page of <see cref="kMaxLimit"/> results; the <c>X-Has-More</c> response header tells whether more follow.
    /// </summary>
    [JsonPropertyName("limit")]
    public int? Limit { get; set; } = kMaxLimit;

    /// <summary>
    /// Gets or sets the number of task results skipped before the first returned one, at least 0. Omitted or null skips none.
    /// </summary>
    [JsonPropertyName("offset")]
    public int? Offset { get; set; }

    /// <summary>
    /// Gets or sets the optional filter on the task results. Omitted or null returns the results of all access tasks.
    /// </summary>
    [JsonPropertyName("filter")]
    public RequestTaskComplianceFilter? Filter { get; set; }

    /// <summary>
    /// Gets or sets the additional request data. Any key captured here is unsupported and is reported back to the caller.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}

/// <summary>
/// Filter on the task results of the compliance check. Every key matches a field of
/// <see cref="FWO.Data.Middleware.RequestTaskComplianceResponse"/> and is nullable; a key that is omitted or <c>null</c>
/// does not restrict the result. Supplied keys are combined with AND.
/// </summary>
public sealed class RequestTaskComplianceFilter : IRequestWithAdditionalData
{
    /// <summary>Maximum length of the <c>reason</c> filter.</summary>
    public const int kMaxReasonLength = 1000;

    /// <summary>Gets or sets the optional exact task id filter.</summary>
    [JsonPropertyName("taskId")]
    public long? TaskId { get; set; }

    /// <summary>Gets or sets the optional compliance filter.</summary>
    [JsonPropertyName("isCompliant")]
    public bool? IsCompliant { get; set; }

    /// <summary>
    /// Gets or sets the optional reason filter: only tasks with a returned reason equal to it, case-insensitive,
    /// at most <see cref="kMaxReasonLength"/> characters.
    /// </summary>
    [JsonPropertyName("reason")]
    public string? Reason { get; set; }

    /// <summary>Gets or sets the optional filter on whether the reasons of a task were cut.</summary>
    [JsonPropertyName("reasonsTruncated")]
    public bool? ReasonsTruncated { get; set; }

    /// <summary>
    /// Gets or sets the additional request data. Any key captured here is unsupported and is reported back to the caller.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}
