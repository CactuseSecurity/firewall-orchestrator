using FWO.Basics;
using FWO.Data.Middleware;
using FWO.Middleware.Server.Services;

namespace FWO.Middleware.Server.Requests;

/// <summary>
/// Holds the single authoritative description of every key of the request task compliance request. Validation help text
/// is built from these definitions, so API documentation and validation messages cannot contradict one another.
/// </summary>
public static class RequestTaskComplianceValidationSchema
{
    /// <summary>Name of the endpoint used in validation messages.</summary>
    public const string kEndpointName = "RequestTaskCompliance";

    /// <summary>JSON path of the root request object.</summary>
    public const string kRootPath = "";

    /// <summary>JSON path of the ticket id key.</summary>
    public const string kTicketIdPath = "ticketId";

    /// <summary>JSON path of the options object.</summary>
    public const string kOptionsPath = "options";

    /// <summary>JSON path of the limit key.</summary>
    public const string kLimitPath = "options.limit";

    /// <summary>JSON path of the offset key.</summary>
    public const string kOffsetPath = "options.offset";

    /// <summary>JSON path of the filter object.</summary>
    public const string kFilterPath = "options.filter";

    /// <summary>JSON path of the reason filter.</summary>
    public const string kReasonFilterPath = "options.filter.reason";

    private const string kNoRestriction = "Null applies no restriction.";

    /// <summary>Description of the reason filter, also used in its validation message.</summary>
    public static readonly string kReasonFilterDescription =
        $"Optional reason filter: only tasks with a returned reason equal to it, case-insensitive, " +
        $"at most {RequestTaskComplianceFilter.kMaxReasonLength} characters. {kNoRestriction}";

    /// <summary>Description of the limit key, also used in its validation message.</summary>
    public static readonly string kLimitDescription =
        $"Maximum number of task results returned, between 1 and the configured '{ListPaging.kMaxObjectLimitSetting}' " +
        $"(default {GlobalConst.kDefaultMaxRestResponseObjectLimit}); omitted or null returns a page of that size. The response header '{ListPaging.kHasMoreHeader}' tells whether further results follow.";

    private static readonly List<RequestKeyDefinition> kRootKeys =
    [
        new RequestKeyDefinition("ticketId", "Database id of the workflow ticket whose access tasks are checked. Required and greater than 0."),
        new RequestKeyDefinition("options", "Optional options. Defaults to {}.")
    ];

    private static readonly List<RequestKeyDefinition> kOptionsKeys =
    [
        new RequestKeyDefinition("recheckAll", "Checks all access tasks, ignoring stored positive results. " +
            "Omitted, null or false reports tasks with a stored positive result as compliant without checking them again."),
        new RequestKeyDefinition("limit", kLimitDescription),
        new RequestKeyDefinition("offset", ListPaging.kOffsetDescription),
        new RequestKeyDefinition("filter", "Optional filter on the task results. Omitted or null returns the results of all access tasks.")
    ];

    private static readonly List<RequestKeyDefinition> kFilterKeys =
    [
        new RequestKeyDefinition("taskId", $"Optional exact task id filter. {kNoRestriction}"),
        new RequestKeyDefinition("isCompliant", $"Optional compliance filter. {kNoRestriction}"),
        new RequestKeyDefinition("reason", kReasonFilterDescription),
        new RequestKeyDefinition("reasonsTruncated", $"Optional filter on whether more than {RequestTaskComplianceResponse.kMaxReasons} " +
            $"reasons of a task were cut. {kNoRestriction}")
    ];

    /// <summary>Gets the allowed root keys.</summary>
    public static IReadOnlyList<RequestKeyDefinition> RootKeys => kRootKeys;

    /// <summary>Gets the allowed keys inside <c>options</c>.</summary>
    public static IReadOnlyList<RequestKeyDefinition> OptionsKeys => kOptionsKeys;

    /// <summary>Gets the allowed keys inside <c>options.filter</c>.</summary>
    public static IReadOnlyList<RequestKeyDefinition> FilterKeys => kFilterKeys;

    /// <summary>
    /// Builds the message reported for a ticket id that names no workflow ticket the caller may access.
    /// </summary>
    /// <param name="ticketId">Ticket id the caller supplied.</param>
    public static string DescribeUnknownTicket(long ticketId)
    {
        return $"Workflow ticket with '{kTicketIdPath}' {ticketId} does not exist or is not accessible.";
    }
}
