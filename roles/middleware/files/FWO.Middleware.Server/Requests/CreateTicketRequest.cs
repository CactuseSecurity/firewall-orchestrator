using System.Text.Json.Serialization;

namespace FWO.Middleware.Server.Requests;

/// <summary>
/// Represents the CreateTicketRequest type.
/// </summary>
/// <remarks>
/// Collections contain at most <see cref="kMaxCollectionCount"/> items. Short persisted strings contain at most
/// <see cref="kMaxIdentifierLength"/> characters and persisted descriptive text contains at most
/// <see cref="kMaxTextLength"/> characters.
/// </remarks>
public sealed class CreateTicketRequest
{
    /// <summary>Maximum number of items in any create-ticket collection.</summary>
    public const int kMaxCollectionCount = 1000;

    /// <summary>Maximum length of identifiers, names and other short persisted strings.</summary>
    public const int kMaxIdentifierLength = 256;

    /// <summary>Maximum length of persisted descriptive text.</summary>
    public const int kMaxTextLength = 4096;

    /// <summary>Maximum length of date-time strings accepted by the API.</summary>
    public const int kMaxDateTimeLength = 64;

    private CreateTicketOptions options = new();

    /// <summary>
    /// Reference of the ticket in the workflow which preceded this workflow.
    /// </summary>
    [JsonPropertyName("preWorkflowTicketReference")]
    public string? PreWorkflowTicketReference { get; set; }

    /// <summary>
    /// Required. Name of the person who requests the ticket, stored in the additional info of the ticket.
    /// </summary>
    [JsonPropertyName("requestorName")]
    public string RequestorName { get; set; } = string.Empty;

    /// <summary>
    /// Required. Identifier of the person who requests the ticket in the calling system, stored in the additional info
    /// of the ticket.
    /// </summary>
    [JsonPropertyName("requestorId")]
    public string RequestorId { get; set; } = string.Empty;

    /// <summary>
    /// Required. Name of the contact person for the requested rules, stored in the additional info of the ticket.
    /// </summary>
    [JsonPropertyName("ruleContactName")]
    public string RuleContactName { get; set; } = string.Empty;

    /// <summary>
    /// Required. Identifier of the contact person for the requested rules in the calling system, stored in the
    /// additional info of the ticket.
    /// </summary>
    [JsonPropertyName("ruleContactId")]
    public string RuleContactId { get; set; } = string.Empty;

    /// <summary>
    /// Required. Title of the workflow ticket.
    /// </summary>
    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    /// <summary>
    /// Optional notes stored as the ticket reason.
    /// </summary>
    [JsonPropertyName("notes")]
    public string? Notes { get; set; }

    /// <summary>
    /// Optional create-ticket behavior settings. Defaults to an empty object.
    /// </summary>
    [JsonPropertyName("options")]
    public CreateTicketOptions Options
    {
        get => options;
        set => options = value ?? new CreateTicketOptions();
    }

    /// <summary>
    /// Rules to request. At least one rule is required, unless the request modifies at least one existing address or
    /// service group (predicate <c>modify</c>).
    /// </summary>
    [JsonPropertyName("rules")]
    public List<CreateTicketRuleRequest> Rules { get; set; } = [];

    /// <summary>
    /// Address objects declared by this request. Rules and address groups of this request reference them by their
    /// negative ids.
    /// </summary>
    [JsonPropertyName("addressObjects")]
    public List<CreateAddressObjectRequest> AddressObjects { get; set; } = [];

    /// <summary>
    /// Address groups to create or to modify, as set by their <c>predicate</c>. Rules of this request reference new
    /// groups by their negative ids.
    /// </summary>
    [JsonPropertyName("addressGroups")]
    public List<CreateAddressGroupRequest> AddressGroups { get; set; } = [];

    /// <summary>
    /// Service objects declared by this request. Rules and service groups of this request reference them by their
    /// negative ids.
    /// </summary>
    [JsonPropertyName("serviceObjects")]
    public List<CreateServiceObjectRequest> ServiceObjects { get; set; } = [];

    /// <summary>
    /// Service groups to create or to modify, as set by their <c>predicate</c>. Rules of this request reference new
    /// groups by their negative ids.
    /// </summary>
    [JsonPropertyName("serviceGroups")]
    public List<CreateServiceGroupRequest> ServiceGroups { get; set; } = [];

    /// <summary>
    /// Time objects declared by this request. Rules of this request reference them by their negative ids in
    /// <c>timeObjectId</c>.
    /// </summary>
    [JsonPropertyName("timeObjects")]
    public List<CreateTimeObjectRequest> TimeObjects { get; set; } = [];

    /// <summary>
    /// Checks whether the request modifies at least one existing address or service group.
    /// </summary>
    /// <returns><c>true</c> when a group entry has the predicate <c>modify</c>.</returns>
    public bool ModifiesExistingGroups()
    {
        bool modifiesAddressGroup = AddressGroups?.Any(group => CreateTicketPredicates.IsModify(group?.Predicate)) == true;
        bool modifiesServiceGroup = ServiceGroups?.Any(group => CreateTicketPredicates.IsModify(group?.Predicate)) == true;
        return modifiesAddressGroup || modifiesServiceGroup;
    }

    /// <summary>
    /// Represents optional behavior settings for creating a workflow ticket.
    /// </summary>
    public sealed class CreateTicketOptions
    {
        /// <summary>
        /// Whether request tasks are sorted before the ticket is saved. Omitted or null means false, preserving the
        /// request's declared build order.
        /// </summary>
        [JsonPropertyName("sortTasks")]
        public bool? SortTasks { get; set; }
    }

    /// <summary>
    /// Represents the CreateTicketRuleRequest type.
    /// </summary>
    public sealed class CreateTicketRuleRequest
    {
        /// <summary>Default rule logging (tracking) applied when <c>logging</c> is omitted or null.</summary>
        public const string kDefaultLogging = "log";

        private string logging = kDefaultLogging;

        /// <summary>
        /// Requested predicate. Defaults to <c>create</c>, currently the only implemented predicate.
        /// </summary>
        [JsonPropertyName("predicate")]
        public string Predicate { get; set; } = CreateTicketPredicates.kCreate;

        /// <summary>
        /// Required. Rule action by name, for example <c>accept</c> or <c>drop</c>. The name must match an existing
        /// rule action (case-insensitive).
        /// </summary>
        [JsonPropertyName("action")]
        public string Action { get; set; } = string.Empty;

        /// <summary>
        /// Rule logging (tracking) by name, for example <c>log</c> or <c>none</c>. The name must match an existing
        /// tracking type (case-insensitive). Omitted or null means <c>log</c>.
        /// </summary>
        [JsonPropertyName("logging")]
        public string Logging
        {
            get => logging;
            set => logging = value ?? kDefaultLogging;
        }

        /// <summary>
        /// Optional name of the requested rule.
        /// </summary>
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// Optional task description stored as request-task free text.
        /// </summary>
        [JsonPropertyName("description")]
        public string? Description { get; set; }

        /// <summary>
        /// Optional request-task reason.
        /// </summary>
        [JsonPropertyName("reason")]
        public string? Reason { get; set; }

        /// <summary>
        /// Source address objects of the rule. Negative ids reference address objects declared in this request;
        /// positive ids reference existing Flow address objects.
        /// </summary>
        [JsonPropertyName("sourceObjects")]
        public List<long> SourceObjects { get; set; } = [];

        /// <summary>
        /// Source address groups of the rule. Negative ids reference address groups declared in this request; positive
        /// ids reference existing Flow address groups.
        /// </summary>
        [JsonPropertyName("sourceGroups")]
        public List<long> SourceGroups { get; set; } = [];

        /// <summary>
        /// Destination address objects of the rule. Negative ids reference address objects declared in this request;
        /// positive ids reference existing Flow address objects.
        /// </summary>
        [JsonPropertyName("destinationObjects")]
        public List<long> DestinationObjects { get; set; } = [];

        /// <summary>
        /// Destination address groups of the rule. Negative ids reference address groups declared in this request;
        /// positive ids reference existing Flow address groups.
        /// </summary>
        [JsonPropertyName("destinationGroups")]
        public List<long> DestinationGroups { get; set; } = [];

        /// <summary>
        /// Service objects of the rule. Negative ids reference service objects declared in this request; positive ids
        /// reference existing Flow service objects.
        /// </summary>
        [JsonPropertyName("serviceObjects")]
        public List<long> ServiceObjects { get; set; } = [];

        /// <summary>
        /// Service groups of the rule. Negative ids reference service groups declared in this request; positive ids
        /// reference existing Flow service groups.
        /// </summary>
        [JsonPropertyName("serviceGroups")]
        public List<long> ServiceGroups { get; set; } = [];

        /// <summary>
        /// Optional time object that limits the validity of the rule. Negative ids reference a time object declared in
        /// this request; positive ids reference an existing Flow time object. <c>0</c> (default) means no time object.
        /// </summary>
        [JsonPropertyName("timeObjectId")]
        public long TimeObjectId { get; set; }

        /// <summary>
        /// Optional database id of the owner (application) the rule is requested for. <c>0</c> (default) requests the
        /// rule without an owner.
        /// </summary>
        [JsonPropertyName("ownerId")]
        public int OwnerId { get; set; }

        /// <summary>
        /// Optional justification for compliance violations of the rule. It is stored in front of <c>reason</c> as the
        /// reason of the request task.
        /// </summary>
        [JsonPropertyName("violationJustification")]
        public string ViolationJustification { get; set; } = string.Empty;
    }

    /// <summary>
    /// Represents the CreateAddressObjectRequest type.
    /// </summary>
    public sealed class CreateAddressObjectRequest : IAddressInput
    {
        /// <summary>
        /// Requested predicate. Defaults to <c>create</c>, currently the only implemented predicate.
        /// </summary>
        [JsonPropertyName("predicate")]
        public string Predicate { get; set; } = CreateTicketPredicates.kCreate;

        /// <summary>
        /// Required negative id of the new address object. Rules and address groups of this request reference the
        /// object by this id.
        /// </summary>
        [JsonPropertyName("id")]
        public long Id { get; set; }

        /// <summary>
        /// Name of the new address object.
        /// </summary>
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// One maskless IPv4 or IPv6 address.
        /// </summary>
        [JsonPropertyName("ipHost")]
        public string IpHost { get; set; } = string.Empty;

        /// <summary>
        /// One IPv4 or IPv6 CIDR network. Host bits are normalized.
        /// </summary>
        [JsonPropertyName("ipNetwork")]
        public string IpNetwork { get; set; } = string.Empty;

        /// <summary>
        /// An inclusive range containing exactly two maskless addresses.
        /// </summary>
        [JsonPropertyName("ipRange")]
        public List<string>? IpRange { get; set; }

        internal string NormalizedIpStart { get; set; } = string.Empty;

        internal string NormalizedIpEnd { get; set; } = string.Empty;
    }

    /// <summary>
    /// Represents a group entry of the request: a new group (<c>create</c>) or a change of the members of an existing
    /// Flow group (<c>modify</c>). The members are address objects for an address group and service objects for a
    /// service group.
    /// </summary>
    public abstract class CreateGroupRequest
    {
        /// <summary>
        /// Requested group predicate. Defaults to <c>create</c>. <c>create</c> declares a new group; <c>modify</c>
        /// changes the members of an existing Flow group. <c>delete</c> is not implemented yet.
        /// </summary>
        [JsonPropertyName("predicate")]
        public string Predicate { get; set; } = CreateTicketPredicates.kCreate;

        /// <summary>
        /// Id of the group. With <c>create</c> a negative id that rules and other entries of this request use to
        /// reference the new group; with <c>modify</c> the positive id of the existing Flow group.
        /// </summary>
        [JsonPropertyName("id")]
        public long Id { get; set; }

        /// <summary>
        /// Name of the group. With <c>modify</c> the name is optional; when supplied it must match the name of the
        /// existing group (case-insensitive), because renaming a group is not supported.
        /// </summary>
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// Members of a new group (<c>create</c> only). Negative ids reference objects declared in this request;
        /// positive ids reference existing Flow objects. With <c>modify</c> it must be empty; use
        /// <see cref="AddMemberIds"/> and <see cref="RemoveMemberIds"/> instead.
        /// </summary>
        [JsonPropertyName("memberIds")]
        public List<long> MemberIds { get; set; } = [];

        /// <summary>
        /// Members to add to the existing group (<c>modify</c> only). Negative ids reference objects declared in this
        /// request; positive ids reference existing Flow objects. Ids that are already members are ignored.
        /// </summary>
        [JsonPropertyName("addMemberIds")]
        public List<long> AddMemberIds { get; set; } = [];

        /// <summary>
        /// Flow object ids of the members to remove from the existing group (<c>modify</c> only). Ids that are not
        /// members are ignored. An id must not be in both lists, and the group must keep at least one member.
        /// </summary>
        [JsonPropertyName("removeMemberIds")]
        public List<long> RemoveMemberIds { get; set; } = [];
    }

    /// <summary>
    /// Represents the CreateAddressGroupRequest type: a group entry whose members are address objects.
    /// </summary>
    public sealed class CreateAddressGroupRequest : CreateGroupRequest
    {
    }

    /// <summary>
    /// Represents the CreateServiceObjectRequest type.
    /// </summary>
    public sealed class CreateServiceObjectRequest
    {
        /// <summary>
        /// Requested predicate. Defaults to <c>create</c>, currently the only implemented predicate.
        /// </summary>
        [JsonPropertyName("predicate")]
        public string Predicate { get; set; } = CreateTicketPredicates.kCreate;

        /// <summary>
        /// Required negative id of the new service object. Rules and service groups of this request reference the
        /// object by this id.
        /// </summary>
        [JsonPropertyName("id")]
        public long Id { get; set; }

        /// <summary>
        /// Name of the new service object.
        /// </summary>
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// Required. Protocol name, for example <c>tcp</c>, or protocol id. It must match a configured protocol
        /// (case-insensitive).
        /// </summary>
        [JsonPropertyName("protocol")]
        public string Protocol { get; set; } = string.Empty;

        /// <summary>
        /// First port of the service range. Null for a protocol-only service (e.g. ICMP or the canonical
        /// any-IP-protocol service).
        /// </summary>
        [JsonPropertyName("portStart")]
        public int? PortStart { get; set; }

        /// <summary>
        /// Last port of the service range. Null for a protocol-only service (e.g. ICMP or the canonical any-IP-protocol
        /// service).
        /// </summary>
        [JsonPropertyName("portEnd")]
        public int? PortEnd { get; set; }
    }

    /// <summary>
    /// Represents the CreateServiceGroupRequest type: a group entry whose members are service objects.
    /// </summary>
    public sealed class CreateServiceGroupRequest : CreateGroupRequest
    {
    }

    /// <summary>
    /// Represents the CreateTimeObjectRequest type.
    /// </summary>
    public sealed class CreateTimeObjectRequest
    {
        /// <summary>
        /// Required negative id of the new time object. Rules of this request reference the object by this id in
        /// <c>timeObjectId</c>.
        /// </summary>
        [JsonPropertyName("id")]
        public long Id { get; set; }

        /// <summary>
        /// Name of the new time object.
        /// </summary>
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// Start time of the new time object. A date-only value starts at midnight. Values without a timezone offset are
        /// interpreted in the installation time zone.
        /// </summary>
        [JsonPropertyName("startTime")]
        public string StartTime { get; set; } = string.Empty;

        /// <summary>
        /// End time of the new time object. A date-only value is interpreted as the end of that calendar day. Values
        /// without a timezone offset are interpreted in the installation time zone.
        /// </summary>
        [JsonPropertyName("endTime")]
        public string EndTime { get; set; } = string.Empty;
    }
}
