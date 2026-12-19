using FWO.Data.Middleware;

namespace FWO.Middleware.Server.Requests;

/// <summary>
/// Holds the single authoritative description of every key of the requests of the removal of FWO's objects from a test
/// management (preview and execute). Validation help text is built from these definitions, so API documentation and
/// validation messages cannot contradict one another.
/// </summary>
public static class TestManagementResetValidationSchema
{
    /// <summary>Name of the endpoints used in validation messages.</summary>
    public const string kEndpointName = "TestManagementReset";

    /// <summary>JSON path of the root request object.</summary>
    public const string kRootPath = "";

    /// <summary>JSON path of the management id key.</summary>
    public const string kManagementIdPath = "managementId";

    /// <summary>JSON path of the confirmation name key.</summary>
    public const string kConfirmNamePath = "confirmName";

    /// <summary>JSON path of the object ids key.</summary>
    public const string kObjectIdsPath = "objectIds";

    /// <summary>JSON path of the options object.</summary>
    public const string kOptionsPath = "options";

    /// <summary>JSON path of the remove app labels option.</summary>
    public const string kRemoveAppLabelsPath = "options.removeAppLabels";

    /// <summary>JSON path of the limit option.</summary>
    public const string kLimitPath = "options.limit";

    /// <summary>JSON path of the offset option.</summary>
    public const string kOffsetPath = "options.offset";

    /// <summary>Description of the management id key, also used in its validation messages.</summary>
    public const string kManagementIdDescription =
        "Id of the test management. Required and greater than 0; the management must support the removal (Illumio) and have the device specific setting testManagementResetAllowed set at the management.";

    /// <summary>Description of the confirmation name key, also used in its validation messages.</summary>
    public static readonly string kConfirmNameDescription =
        $"The name of the management, typed as confirmation. Required; must equal the name of the management exactly, at most {TestManagementResetLimits.kMaxConfirmNameLength} characters.";

    /// <summary>Description of the object ids key, also used in its validation messages.</summary>
    public static readonly string kObjectIdsDescription =
        $"Ids of the previewed objects to delete. Required, 1 to {TestManagementResetLimits.kMaxResetObjects} distinct, non-empty ids of at most {TestManagementResetLimits.kMaxObjectIdLength} characters. Ids that are no objects of FWO (any more) are skipped.";

    /// <summary>Description of the remove app labels option.</summary>
    public const string kRemoveAppLabelsDescription =
        "Whether the labels FWO created are also taken off the workloads (the labels themselves stay). Optional; null or omitted means false.";

    /// <summary>Description of the limit option, also used in its validation message.</summary>
    public static readonly string kLimitDescription =
        $"Number of objects returned, 1 to {TestManagementResetLimits.kMaxPreviewLimit}. Optional; null or omitted returns {TestManagementResetLimits.kMaxPreviewLimit}. The X-Has-More header tells whether more follow.";

    /// <summary>Description of the offset option, also used in its validation message.</summary>
    public const string kOffsetDescription = "Number of objects skipped, at least 0. Optional; null or omitted skips none.";

    private static readonly List<RequestKeyDefinition> kPreviewRootKeys =
    [
        new RequestKeyDefinition("managementId", kManagementIdDescription),
        new RequestKeyDefinition("options", "Optional options. Defaults to {}.")
    ];

    private static readonly List<RequestKeyDefinition> kPreviewOptionsKeys =
    [
        new RequestKeyDefinition("removeAppLabels", kRemoveAppLabelsDescription),
        new RequestKeyDefinition("limit", kLimitDescription),
        new RequestKeyDefinition("offset", kOffsetDescription)
    ];

    private static readonly List<RequestKeyDefinition> kExecuteRootKeys =
    [
        new RequestKeyDefinition("managementId", kManagementIdDescription),
        new RequestKeyDefinition("confirmName", kConfirmNameDescription),
        new RequestKeyDefinition("objectIds", kObjectIdsDescription),
        new RequestKeyDefinition("options", "Optional options. Defaults to {}; there are no options yet.")
    ];

    private static readonly List<RequestKeyDefinition> kExecuteOptionsKeys = [];

    /// <summary>Gets the allowed root keys of the preview.</summary>
    public static IReadOnlyList<RequestKeyDefinition> PreviewRootKeys => kPreviewRootKeys;

    /// <summary>Gets the allowed keys inside <c>options</c> of the preview.</summary>
    public static IReadOnlyList<RequestKeyDefinition> PreviewOptionsKeys => kPreviewOptionsKeys;

    /// <summary>Gets the allowed root keys of the removal.</summary>
    public static IReadOnlyList<RequestKeyDefinition> ExecuteRootKeys => kExecuteRootKeys;

    /// <summary>Gets the allowed keys inside <c>options</c> of the removal: none yet.</summary>
    public static IReadOnlyList<RequestKeyDefinition> ExecuteOptionsKeys => kExecuteOptionsKeys;

    /// <summary>The error of a management that does not exist or may not be reset.</summary>
    public static string DescribeNotATestManagement(int managementId) =>
        $"The management {managementId} does not exist or is no test management that allows the removal. {kManagementIdDescription}";

    /// <summary>The error of a confirmation that does not name the management.</summary>
    public static string DescribeConfirmNameMismatch() => $"'{kConfirmNamePath}' does not equal the name of the management. {kConfirmNameDescription}";
}
