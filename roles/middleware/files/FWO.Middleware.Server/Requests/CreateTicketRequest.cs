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
    /// Gets the reference of the ticket in the workflow which preceded this workflow.
    /// </summary>
    [JsonPropertyName("preWorkflowTicketReference")]
    public string? PreWorkflowTicketReference { get; set; }

    /// <summary>
    /// Gets the RequestorName value.
    /// </summary>
    [JsonPropertyName("requestorName")]
    public string RequestorName { get; set; } = string.Empty;

    /// <summary>
    /// Gets the RequestorId value.
    /// </summary>
    [JsonPropertyName("requestorId")]
    public string RequestorId { get; set; } = string.Empty;

    /// <summary>
    /// Gets the RuleContactName value.
    /// </summary>
    [JsonPropertyName("ruleContactName")]
    public string RuleContactName { get; set; } = string.Empty;

    /// <summary>
    /// Gets the RuleContactId value.
    /// </summary>
    [JsonPropertyName("ruleContactId")]
    public string RuleContactId { get; set; } = string.Empty;

    /// <summary>
    /// Gets the Title value.
    /// </summary>
    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    /// <summary>
    /// Gets the optional notes stored as the ticket reason.
    /// </summary>
    [JsonPropertyName("notes")]
    public string? Notes { get; set; }

    /// <summary>
    /// Gets the optional create-ticket behavior settings. Defaults to an empty object.
    /// </summary>
    [JsonPropertyName("options")]
    public CreateTicketOptions Options
    {
        get => options;
        set => options = value ?? new CreateTicketOptions();
    }

    /// <summary>
    /// Gets the Rules value. At least one rule is required, unless the request modifies at least one existing
    /// address or service group (predicate <c>modify</c>).
    /// </summary>
    [JsonPropertyName("rules")]
    public List<CreateTicketRuleRequest> Rules { get; set; } = [];

    /// <summary>
    /// Gets the AddressObjects value.
    /// </summary>
    [JsonPropertyName("addressObjects")]
    public List<CreateAddressObjectRequest> AddressObjects { get; set; } = [];

    /// <summary>
    /// Gets the AddressGroups value.
    /// </summary>
    [JsonPropertyName("addressGroups")]
    public List<CreateAddressGroupRequest> AddressGroups { get; set; } = [];

    /// <summary>
    /// Gets the ServiceObjects value.
    /// </summary>
    [JsonPropertyName("serviceObjects")]
    public List<CreateServiceObjectRequest> ServiceObjects { get; set; } = [];

    /// <summary>
    /// Gets the ServiceGroups value.
    /// </summary>
    [JsonPropertyName("serviceGroups")]
    public List<CreateServiceGroupRequest> ServiceGroups { get; set; } = [];

    /// <summary>
    /// Gets the TimeObjects value.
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
        /// Gets or sets whether request tasks are sorted before the ticket is saved.
        /// Omitted or null means false, preserving the request's declared build order.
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
        /// Gets the requested rule predicate. Defaults to <c>create</c>.
        /// </summary>
        [JsonPropertyName("predicate")]
        public string Predicate { get; set; } = CreateTicketPredicates.kCreate;

        /// <summary>
        /// Gets the Action value.
        /// </summary>
        [JsonPropertyName("action")]
        public string Action { get; set; } = string.Empty;

        /// <summary>
        /// Gets the rule logging (tracking) by name, for example <c>log</c> or <c>none</c>. The name must match an
        /// existing tracking type (case-insensitive). Omitted or null means <c>log</c>.
        /// </summary>
        [JsonPropertyName("logging")]
        public string Logging
        {
            get => logging;
            set => logging = value ?? kDefaultLogging;
        }

        /// <summary>
        /// Gets the Name value.
        /// </summary>
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// Gets the optional task description stored as request-task free text.
        /// </summary>
        [JsonPropertyName("description")]
        public string? Description { get; set; }

        /// <summary>
        /// Gets the optional request-task reason.
        /// </summary>
        [JsonPropertyName("reason")]
        public string? Reason { get; set; }

        /// <summary>
        /// Gets the SourceObjects value. Negative ids reference address objects declared in this request;
        /// positive ids reference existing Flow address objects.
        /// </summary>
        [JsonPropertyName("sourceObjects")]
        public List<long> SourceObjects { get; set; } = [];

        /// <summary>
        /// Gets the SourceGroups value. Negative ids reference address groups declared in this request;
        /// positive ids reference existing Flow address groups.
        /// </summary>
        [JsonPropertyName("sourceGroups")]
        public List<long> SourceGroups { get; set; } = [];

        /// <summary>
        /// Gets the DestinationObjects value. Negative ids reference address objects declared in this request;
        /// positive ids reference existing Flow address objects.
        /// </summary>
        [JsonPropertyName("destinationObjects")]
        public List<long> DestinationObjects { get; set; } = [];

        /// <summary>
        /// Gets the DestinationGroups value. Negative ids reference address groups declared in this request;
        /// positive ids reference existing Flow address groups.
        /// </summary>
        [JsonPropertyName("destinationGroups")]
        public List<long> DestinationGroups { get; set; } = [];

        /// <summary>
        /// Gets the ServiceObjects value. Negative ids reference service objects declared in this request;
        /// positive ids reference existing Flow service objects.
        /// </summary>
        [JsonPropertyName("serviceObjects")]
        public List<long> ServiceObjects { get; set; } = [];

        /// <summary>
        /// Gets the ServiceGroups value. Negative ids reference service groups declared in this request;
        /// positive ids reference existing Flow service groups.
        /// </summary>
        [JsonPropertyName("serviceGroups")]
        public List<long> ServiceGroups { get; set; } = [];

        /// <summary>
        /// Gets the TimeObjectId value. Negative ids reference a time object declared in this request;
        /// positive ids reference an existing Flow time object.
        /// </summary>
        [JsonPropertyName("timeObjectId")]
        public long TimeObjectId { get; set; }

        /// <summary>
        /// Gets the OwnerId value.
        /// </summary>
        [JsonPropertyName("ownerId")]
        public int OwnerId { get; set; }

        /// <summary>
        /// Gets the ViolationJustification value.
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
        /// Gets the requested leaf-object predicate. Defaults to <c>create</c>.
        /// </summary>
        [JsonPropertyName("predicate")]
        public string Predicate { get; set; } = CreateTicketPredicates.kCreate;

        /// <summary>
        /// Gets the Id value.
        /// </summary>
        [JsonPropertyName("id")]
        public long Id { get; set; }

        /// <summary>
        /// Gets the Name value.
        /// </summary>
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// Gets one maskless IPv4 or IPv6 address.
        /// </summary>
        [JsonPropertyName("ipHost")]
        public string IpHost { get; set; } = string.Empty;

        /// <summary>
        /// Gets one IPv4 or IPv6 CIDR network. Host bits are normalized.
        /// </summary>
        [JsonPropertyName("ipNetwork")]
        public string IpNetwork { get; set; } = string.Empty;

        /// <summary>
        /// Gets an inclusive range containing exactly two maskless addresses.
        /// </summary>
        [JsonPropertyName("ipRange")]
        public List<string>? IpRange { get; set; }

        internal string NormalizedIpStart { get; set; } = string.Empty;

        internal string NormalizedIpEnd { get; set; } = string.Empty;
    }

    /// <summary>
    /// Represents the CreateAddressGroupRequest type.
    /// </summary>
    public sealed class CreateAddressGroupRequest
    {
        /// <summary>
        /// Gets the requested group predicate. Defaults to <c>create</c>. <c>create</c> declares a new address group;
        /// <c>modify</c> changes the members of an existing Flow address group. <c>delete</c> is not implemented yet.
        /// </summary>
        [JsonPropertyName("predicate")]
        public string Predicate { get; set; } = CreateTicketPredicates.kCreate;

        /// <summary>
        /// Gets the Id value. With <c>create</c> a negative id that rules and other entries of this request use to
        /// reference the new group; with <c>modify</c> the positive id of the existing Flow address group.
        /// </summary>
        [JsonPropertyName("id")]
        public long Id { get; set; }

        /// <summary>
        /// Gets the Name value. With <c>modify</c> the name is optional; when supplied it must match the name of the
        /// existing group (case-insensitive), because renaming a group is not supported.
        /// </summary>
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// Gets the MemberIds value: the members of a new group (<c>create</c> only). Negative ids reference address
        /// objects declared in this request; positive ids reference existing Flow address objects. With <c>modify</c>
        /// it must be empty; use <see cref="AddMemberIds"/> and <see cref="RemoveMemberIds"/> instead.
        /// </summary>
        [JsonPropertyName("memberIds")]
        public List<long> MemberIds { get; set; } = [];

        /// <summary>
        /// Gets the AddMemberIds value: the members to add to the existing group (<c>modify</c> only). Negative ids
        /// reference address objects declared in this request; positive ids reference existing Flow address objects.
        /// Ids that are already members are ignored.
        /// </summary>
        [JsonPropertyName("addMemberIds")]
        public List<long> AddMemberIds { get; set; } = [];

        /// <summary>
        /// Gets the RemoveMemberIds value: the Flow address object ids of the members to remove from the existing
        /// group (<c>modify</c> only). Ids that are not members are ignored. An id must not be in both lists, and
        /// the group must keep at least one member.
        /// </summary>
        [JsonPropertyName("removeMemberIds")]
        public List<long> RemoveMemberIds { get; set; } = [];
    }

    /// <summary>
    /// Represents the CreateServiceObjectRequest type.
    /// </summary>
    public sealed class CreateServiceObjectRequest
    {
        /// <summary>
        /// Gets the requested leaf-object predicate. Defaults to <c>create</c>.
        /// </summary>
        [JsonPropertyName("predicate")]
        public string Predicate { get; set; } = CreateTicketPredicates.kCreate;

        /// <summary>
        /// Gets the Id value.
        /// </summary>
        [JsonPropertyName("id")]
        public long Id { get; set; }

        /// <summary>
        /// Gets the Name value.
        /// </summary>
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// Gets the Protocol value.
        /// </summary>
        [JsonPropertyName("protocol")]
        public string Protocol { get; set; } = string.Empty;

        /// <summary>
        /// Gets the PortStart value. Null for a protocol-only service (e.g. ICMP or the
        /// canonical any-IP-protocol service).
        /// </summary>
        [JsonPropertyName("portStart")]
        public int? PortStart { get; set; }

        /// <summary>
        /// Gets the PortEnd value. Null for a protocol-only service (e.g. ICMP or the
        /// canonical any-IP-protocol service).
        /// </summary>
        [JsonPropertyName("portEnd")]
        public int? PortEnd { get; set; }
    }

    /// <summary>
    /// Represents the CreateServiceGroupRequest type.
    /// </summary>
    public sealed class CreateServiceGroupRequest
    {
        /// <summary>
        /// Gets the requested group predicate. Defaults to <c>create</c>. <c>create</c> declares a new service group;
        /// <c>modify</c> changes the members of an existing Flow service group. <c>delete</c> is not implemented yet.
        /// </summary>
        [JsonPropertyName("predicate")]
        public string Predicate { get; set; } = CreateTicketPredicates.kCreate;

        /// <summary>
        /// Gets the Id value. With <c>create</c> a negative id that rules and other entries of this request use to
        /// reference the new group; with <c>modify</c> the positive id of the existing Flow service group.
        /// </summary>
        [JsonPropertyName("id")]
        public long Id { get; set; }

        /// <summary>
        /// Gets the Name value. With <c>modify</c> the name is optional; when supplied it must match the name of the
        /// existing group (case-insensitive), because renaming a group is not supported.
        /// </summary>
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// Gets the MemberIds value: the members of a new group (<c>create</c> only). Negative ids reference service
        /// objects declared in this request; positive ids reference existing Flow service objects. With <c>modify</c>
        /// it must be empty; use <see cref="AddMemberIds"/> and <see cref="RemoveMemberIds"/> instead.
        /// </summary>
        [JsonPropertyName("memberIds")]
        public List<long> MemberIds { get; set; } = [];

        /// <summary>
        /// Gets the AddMemberIds value: the members to add to the existing group (<c>modify</c> only). Negative ids
        /// reference service objects declared in this request; positive ids reference existing Flow service objects.
        /// Ids that are already members are ignored.
        /// </summary>
        [JsonPropertyName("addMemberIds")]
        public List<long> AddMemberIds { get; set; } = [];

        /// <summary>
        /// Gets the RemoveMemberIds value: the Flow service object ids of the members to remove from the existing
        /// group (<c>modify</c> only). Ids that are not members are ignored. An id must not be in both lists, and
        /// the group must keep at least one member.
        /// </summary>
        [JsonPropertyName("removeMemberIds")]
        public List<long> RemoveMemberIds { get; set; } = [];
    }

    /// <summary>
    /// Represents the CreateTimeObjectRequest type.
    /// </summary>
    public sealed class CreateTimeObjectRequest
    {
        /// <summary>
        /// Gets the Id value.
        /// </summary>
        [JsonPropertyName("id")]
        public long Id { get; set; }

        /// <summary>
        /// Gets the Name value.
        /// </summary>
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// Gets the start time. A date-only value starts at midnight. Values without a timezone offset are interpreted in the middleware host's local time zone.
        /// </summary>
        [JsonPropertyName("startTime")]
        public string StartTime { get; set; } = string.Empty;

        /// <summary>
        /// Gets the end time. A date-only value is interpreted as the end of that calendar day. Values without a timezone offset are interpreted in the middleware host's local time zone.
        /// </summary>
        [JsonPropertyName("endTime")]
        public string EndTime { get; set; } = string.Empty;
    }
}
