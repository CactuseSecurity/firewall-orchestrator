using System.Text.Json;
using System.Text.Json.Serialization;
using FWO.Basics;
using FWO.Middleware.Server.Controllers;

namespace FWO.Middleware.Server.Requests;

/// <summary>
/// Represents the request of the flow access lookup. It has the same shape as <see cref="RulesByFilterRequest"/>.
/// </summary>
/// <remarks>
/// The authoritative description of every key is kept in <see cref="GetFlowsByFilterValidationSchema"/> so
/// API documentation and validation help text cannot diverge. The XML documentation below repeats it for the
/// generated OpenAPI document.
/// </remarks>
public sealed class GetFlowsByFilterRequest : IRequestWithRootAdditionalData
{
    private RequestContext requestContext = new();
    private GetFlowsByFilterQuery query = new();
    private GetFlowsByFilterOptions options = new();

    /// <summary>
    /// Optional user of the calling portal application, only written to the audit log. Defaults to an empty object;
    /// <c>userName</c> and <c>userID</c> have at most <see cref="GetFlowsByFilterQuery.kMaxTextLength"/> characters.
    /// </summary>
    [JsonPropertyName("requestContext")]
    public RequestContext RequestContext
    {
        get => requestContext;
        set => requestContext = value ?? new RequestContext();
    }

    /// <summary>
    /// Required selection of the flows: exactly one of <c>ownerId</c>, <c>ipAddress</c> and <c>ruleUid</c>.
    /// </summary>
    [JsonPropertyName("query")]
    public GetFlowsByFilterQuery Query
    {
        get => query;
        set => query = value ?? new GetFlowsByFilterQuery();
    }

    /// <summary>
    /// Optional paging options. Defaults to an empty object. An explicit <c>null</c> is treated like the default.
    /// </summary>
    [JsonPropertyName("options")]
    public GetFlowsByFilterOptions Options
    {
        get => options;
        set => options = value ?? new GetFlowsByFilterOptions();
    }

    /// <summary>
    /// Additional request data. Any key captured here is unsupported and is reported back to the caller.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}

/// <summary>
/// Represents the selection of the flow access lookup.
/// </summary>
public sealed class GetFlowsByFilterQuery : IRequestWithAdditionalData
{
    /// <summary>
    /// Maximum length of every text value of the request.
    /// </summary>
    public const int kMaxTextLength = 256;

    /// <summary>
    /// Database id of an owner, greater than 0. Selects the flows of the rules mapped to the owner by custom field.
    /// </summary>
    [JsonPropertyName("ownerId")]
    public int? OwnerId { get; set; }

    /// <summary>
    /// IPv4 address without mask. Selects the flows whose source or destination contains it, as refined by
    /// <c>filter</c>. Empty text is treated as not supplied.
    /// </summary>
    [JsonPropertyName("ipAddress")]
    public string? IpAddress { get; set; }

    /// <summary>
    /// Exact UID of a firewall rule of at most <see cref="kMaxTextLength"/> characters. Selects the flows of the
    /// current rules with that UID. Empty text is treated as not supplied.
    /// </summary>
    [JsonPropertyName("ruleUid")]
    public string? RuleUid { get; set; }

    /// <summary>
    /// Optional refinement of the <c>ipAddress</c> selection, not used with the other selectors. Omitted or
    /// <c>null</c> applies the defaults of its keys.
    /// </summary>
    [JsonPropertyName("filter")]
    public FlowIpFilter? Filter { get; set; }

    /// <summary>
    /// Additional request data. Any key captured here is unsupported and is reported back to the caller.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}

/// <summary>
/// Refines the selection of flows by ip address.
/// </summary>
public sealed class FlowIpFilter : IRequestWithAdditionalData
{
    /// <summary>
    /// Value of <see cref="InField"/> that only searches the source.
    /// </summary>
    public const string kSource = "source";

    /// <summary>
    /// Value of <see cref="InField"/> that only searches the destination.
    /// </summary>
    public const string kDestination = "destination";

    /// <summary>
    /// Value of <see cref="InField"/> that searches source and destination.
    /// </summary>
    public const string kBoth = "both";

    /// <summary>
    /// Longest accepted prefix length of an IPv4 network.
    /// </summary>
    public const int kMaxPrefixLength = 32;

    /// <summary>
    /// Minimum prefix length, 0 to <see cref="kMaxPrefixLength"/>, every IPv4 object in source and destination must have.
    /// Leaves out flows with broad networks such as any. Omitted, <c>null</c> or 0 applies no restriction.
    /// </summary>
    [JsonPropertyName("minPrefixLength")]
    public int? MinPrefixLength { get; set; }

    /// <summary>
    /// Side that must contain the ip address: <c>source</c>, <c>destination</c> or <c>both</c> (either of them).
    /// Defaults to <c>both</c>.
    /// </summary>
    [JsonPropertyName("inField")]
    public string InField { get; set; } = kBoth;

    /// <summary>
    /// Action of the flows: <c>accept</c>, <c>deny</c> or <c>any</c>. Defaults to <c>any</c>.
    /// </summary>
    [JsonPropertyName("action")]
    public string Action { get; set; } = RuleActions.Any;

    /// <summary>
    /// Additional request data. Any key captured here is unsupported and is reported back to the caller.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}

/// <summary>
/// Represents the paging options of the flow access lookup.
/// </summary>
public sealed class GetFlowsByFilterOptions : IRequestWithAdditionalData
{
    /// <summary>
    /// Maximum number of flows to return, between 1 and the configured <c>maxRestResponseObjectLimit</c> (default
    /// 10000). When omitted or <c>null</c>, a page of that size is returned; the <c>X-Has-More</c> response header
    /// tells whether further flows follow.
    /// </summary>
    [JsonPropertyName("limit")]
    public int? Limit { get; set; }

    /// <summary>
    /// Optional number of flows to skip before the first returned one. Must not be negative. When omitted or
    /// <c>null</c>, no flow is skipped.
    /// </summary>
    [JsonPropertyName("offset")]
    public int? Offset { get; set; }

    /// <summary>
    /// Additional request data. Any key captured here is unsupported and is reported back to the caller.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalData { get; set; }
}
