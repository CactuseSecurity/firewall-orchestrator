using FWO.Basics;
using FWO.Middleware.Server.Services;

namespace FWO.Middleware.Server.Requests;

/// <summary>
/// Holds the single authoritative description of every key of the flow access lookup request.
/// Validation help text is built from these definitions, so an API documentation change and a validation
/// message cannot contradict one another.
/// </summary>
public static class GetFlowsByFilterValidationSchema
{
    /// <summary>
    /// Name of the endpoint used in validation messages and in the audit log.
    /// </summary>
    public const string kEndpointName = "getFlowsByFilter";

    /// <summary>
    /// JSON path of the root request object.
    /// </summary>
    public const string kRootPath = "";

    /// <summary>
    /// JSON path of the portal user name.
    /// </summary>
    public const string kUserNamePath = "requestContext.userName";

    /// <summary>
    /// JSON path of the portal user id.
    /// </summary>
    public const string kUserIdPath = "requestContext.userID";

    /// <summary>
    /// JSON path of the query object.
    /// </summary>
    public const string kQueryPath = "query";

    /// <summary>
    /// JSON path of the owner selector.
    /// </summary>
    public const string kOwnerIdPath = "query.ownerId";

    /// <summary>
    /// JSON path of the ip address selector.
    /// </summary>
    public const string kIpAddressPath = "query.ipAddress";

    /// <summary>
    /// JSON path of the rule UID selector.
    /// </summary>
    public const string kRuleUidPath = "query.ruleUid";

    /// <summary>
    /// JSON path of the ip filter object.
    /// </summary>
    public const string kFilterPath = "query.filter";

    /// <summary>
    /// JSON path of the minimum prefix length.
    /// </summary>
    public const string kMinPrefixLengthPath = "query.filter.minPrefixLength";

    /// <summary>
    /// JSON path of the searched side.
    /// </summary>
    public const string kInFieldPath = "query.filter.inField";

    /// <summary>
    /// JSON path of the action.
    /// </summary>
    public const string kActionPath = "query.filter.action";

    /// <summary>
    /// JSON path of the options object.
    /// </summary>
    public const string kOptionsPath = "options";

    /// <summary>
    /// JSON path of the page size key.
    /// </summary>
    public const string kLimitPath = "options.limit";

    /// <summary>
    /// JSON path of the paging offset key.
    /// </summary>
    public const string kOffsetPath = "options.offset";

    private static readonly List<RequestKeyDefinition> kRootKeys =
    [
        new RequestKeyDefinition("requestContext", $"Optional user of the calling portal application (userName, userID, at most {GetFlowsByFilterQuery.kMaxTextLength} characters each), only written to the audit log. Defaults to {{}}."),
        new RequestKeyDefinition("query", "Required. Selection of the flows by exactly one of ownerId, ipAddress and ruleUid."),
        new RequestKeyDefinition("options", "Optional paging options. Defaults to {}.")
    ];

    private static readonly List<RequestKeyDefinition> kQueryKeys =
    [
        new RequestKeyDefinition("ownerId", "Database id of an owner, greater than 0. Selects the flows of the rules mapped to the owner by custom field."),
        new RequestKeyDefinition("ipAddress", "IPv4 address without mask. Selects the flows whose source or destination contains it, as refined by filter."),
        new RequestKeyDefinition("ruleUid", $"Exact UID of a firewall rule of at most {GetFlowsByFilterQuery.kMaxTextLength} characters. Selects the flows of the current rules with that UID."),
        new RequestKeyDefinition("filter", "Optional refinement of the ipAddress selection, not used with the other selectors. Omitted or null applies the defaults of its keys.")
    ];

    private static readonly List<RequestKeyDefinition> kFilterKeys =
    [
        new RequestKeyDefinition("minPrefixLength", $"Minimum prefix length, 0 to {FlowIpFilter.kMaxPrefixLength}, every IPv4 object in source and destination must have. Omitted, null or 0 applies no restriction."),
        new RequestKeyDefinition("inField", $"Side that must contain the ip address: '{FlowIpFilter.kSource}', '{FlowIpFilter.kDestination}' or '{FlowIpFilter.kBoth}' (either of them). Defaults to '{FlowIpFilter.kBoth}'."),
        new RequestKeyDefinition("action", $"Action of the flows: '{RuleActions.Accept}', '{RuleActions.Deny}' or '{RuleActions.Any}'. Defaults to '{RuleActions.Any}'.")
    ];

    private static readonly List<RequestKeyDefinition> kOptionsKeys =
    [
        new RequestKeyDefinition("limit", $"Optional page size. {ListPaging.kLimitDescription}"),
        new RequestKeyDefinition("offset", $"Optional. {ListPaging.kOffsetDescription}")
    ];

    /// <summary>
    /// Gets the allowed root keys.
    /// </summary>
    public static IReadOnlyList<RequestKeyDefinition> RootKeys => kRootKeys;

    /// <summary>
    /// Gets the allowed keys inside <c>query</c>.
    /// </summary>
    public static IReadOnlyList<RequestKeyDefinition> QueryKeys => kQueryKeys;

    /// <summary>
    /// Gets the allowed keys inside <c>query.filter</c>.
    /// </summary>
    public static IReadOnlyList<RequestKeyDefinition> FilterKeys => kFilterKeys;

    /// <summary>
    /// Gets the allowed keys inside <c>options</c>.
    /// </summary>
    public static IReadOnlyList<RequestKeyDefinition> OptionsKeys => kOptionsKeys;

    /// <summary>
    /// Returns the authoritative description of one key.
    /// </summary>
    /// <param name="keys">Keys of the object the key belongs to.</param>
    /// <param name="path">JSON path of the key.</param>
    /// <returns>The description, or an empty text for an unknown key.</returns>
    public static string Describe(IReadOnlyList<RequestKeyDefinition> keys, string path)
    {
        string jsonName = path[(path.LastIndexOf('.') + 1)..];
        return keys.FirstOrDefault(key => key.JsonName == jsonName)?.Description ?? string.Empty;
    }
}
