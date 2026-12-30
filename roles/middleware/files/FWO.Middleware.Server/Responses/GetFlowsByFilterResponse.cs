using System.Text.Json.Serialization;
using FWO.Middleware.Server.Controllers;

namespace FWO.Middleware.Server.Responses;

/// <summary>
/// Represents the response of the flow access lookup.
/// </summary>
public sealed class GetFlowsByFilterResponse
{
    /// <summary>
    /// Gets or sets the request identifier: the <c>X-Request-Id</c> header of the request or a generated one.
    /// </summary>
    [JsonPropertyName("requestId")]
    public string RequestId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the page of flows.
    /// </summary>
    [JsonPropertyName("result")]
    public FlowResult Result { get; set; } = new();
}

/// <summary>
/// Represents one page of flows.
/// </summary>
public sealed class FlowResult
{
    /// <summary>
    /// Gets or sets the number of flows in the page.
    /// </summary>
    [JsonPropertyName("count")]
    public int Count { get; set; }

    /// <summary>
    /// Gets or sets the flows, ordered by flow id.
    /// </summary>
    [JsonPropertyName("flows")]
    public List<FlowDetail> Flows { get; set; } = [];
}

/// <summary>
/// Represents one flow: an access, independent of the managements and rules that implement it. Fields that also exist
/// on a rule have the same name as in <see cref="RuleDetail"/>.
/// </summary>
public sealed class FlowDetail
{
    /// <summary>
    /// Maximum number of rules returned per flow.
    /// </summary>
    public const int kMaxRulesPerFlow = 1000;

    /// <summary>
    /// Gets or sets the database id of the flow.
    /// </summary>
    [JsonPropertyName("flowId")]
    public long FlowId { get; set; }

    /// <summary>
    /// Gets or sets the resolved source: every network object, groups replaced by their members.
    /// </summary>
    [JsonPropertyName("source")]
    public List<NetworkObjectCopy> Source { get; set; } = [];

    /// <summary>
    /// Gets or sets the unresolved source as text: one line per group and per object that is in none of these groups.
    /// </summary>
    [JsonPropertyName("sourceShort")]
    public string SourceShort { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the resolved destination: every network object, groups replaced by their members.
    /// </summary>
    [JsonPropertyName("destination")]
    public List<NetworkObjectCopy> Destination { get; set; } = [];

    /// <summary>
    /// Gets or sets the unresolved destination as text: one line per group and per object that is in none of these groups.
    /// </summary>
    [JsonPropertyName("destinationShort")]
    public string DestinationShort { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the resolved service: every service object, groups replaced by their members.
    /// </summary>
    [JsonPropertyName("service")]
    public List<ServiceObject> Service { get; set; } = [];

    /// <summary>
    /// Gets or sets the unresolved service as text: one line per group and per service that is in none of these groups.
    /// </summary>
    [JsonPropertyName("serviceShort")]
    public string ServiceShort { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the periods the flow is limited to; empty for a flow without time limit. Flows whose period is over
    /// are returned as long as a rule implements them.
    /// </summary>
    [JsonPropertyName("time")]
    public List<FlowPeriod> Time { get; set; } = [];

    /// <summary>
    /// Gets or sets the action of the flow: <c>accept</c> or <c>deny</c>.
    /// </summary>
    [JsonPropertyName("action")]
    public string Action { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the earliest <c>creationDate</c> of the rules of the flow (ISO 8601, UTC); <c>null</c> when unknown.
    /// </summary>
    [JsonPropertyName("creationDate")]
    public string? CreationDate { get; set; }

    /// <summary>
    /// Gets or sets the latest <c>lastHitDate</c> of the rules of the flow (ISO 8601, UTC); <c>null</c> without any hit.
    /// </summary>
    [JsonPropertyName("lastHitDate")]
    public string? LastHitDate { get; set; }

    /// <summary>
    /// Gets or sets the current, enabled firewall rules implementing the flow, ordered by rule id: at most
    /// <see cref="kMaxRulesPerFlow"/>, also those of other owners and with other UIDs than the requested ones.
    /// </summary>
    [JsonPropertyName("rules")]
    public List<FlowRuleDetail> Rules { get; set; } = [];

    /// <summary>
    /// Gets or sets whether the flow has more rules than <see cref="kMaxRulesPerFlow"/>, so <see cref="Rules"/> is
    /// incomplete. The dates of the flow take every rule into account.
    /// </summary>
    [JsonPropertyName("rulesTruncated")]
    public bool RulesTruncated { get; set; }
}

/// <summary>
/// Represents a period a flow is limited to.
/// </summary>
public sealed class FlowPeriod
{
    /// <summary>
    /// Gets or sets the name of the time object.
    /// </summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the start (ISO 8601, UTC); <c>null</c> without start.
    /// </summary>
    [JsonPropertyName("startTime")]
    public string? StartTime { get; set; }

    /// <summary>
    /// Gets or sets the end (ISO 8601, UTC); <c>null</c> without end.
    /// </summary>
    [JsonPropertyName("endTime")]
    public string? EndTime { get; set; }
}

/// <summary>
/// Represents a firewall rule implementing a flow. The fields have the same names as in <see cref="RuleDetail"/>.
/// </summary>
public sealed class FlowRuleDetail
{
    /// <summary>
    /// Gets or sets the UID of the rule, unique within its management.
    /// </summary>
    [JsonPropertyName("uid")]
    public string? Uid { get; set; }

    /// <summary>
    /// Gets or sets the database id of the management of the rule.
    /// </summary>
    [JsonPropertyName("manager")]
    public string Manager { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the name of the rule; <c>null</c> without name.
    /// </summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>
    /// Gets or sets the comment of the rule on the firewall; <c>null</c> without comment.
    /// </summary>
    [JsonPropertyName("comment")]
    public string? Comment { get; set; }

    /// <summary>
    /// Gets or sets when the current version of the rule was imported first (ISO 8601, UTC); <c>null</c> when unknown.
    /// </summary>
    [JsonPropertyName("creationDate")]
    public string? CreationDate { get; set; }

    /// <summary>
    /// Gets or sets the last hit of the rule (ISO 8601, UTC); <c>null</c> when it was never hit.
    /// </summary>
    [JsonPropertyName("lastHitDate")]
    public string? LastHitDate { get; set; }

    /// <summary>
    /// Gets or sets the owners of the rule.
    /// </summary>
    [JsonPropertyName("ownerInformation")]
    public OwnerInformation OwnerInformation { get; set; } = new();

    /// <summary>
    /// Gets or sets further information from the custom fields of the rule, such as the change id.
    /// </summary>
    [JsonPropertyName("additionalInformation")]
    public AdditionalInformation AdditionalInformation { get; set; } = new();
}
