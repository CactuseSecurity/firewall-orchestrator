namespace FWO.Middleware.Server.Requests;

/// <summary>
/// Holds the single authoritative description of every key of the app isolation request. Validation help text is built
/// from these definitions, so API documentation and validation messages cannot contradict one another.
/// </summary>
public static class SetAppIsolationValidationSchema
{
    /// <summary>Name of the endpoint used in validation messages.</summary>
    public const string kEndpointName = "AppIsolation";

    /// <summary>JSON path of the root request object.</summary>
    public const string kRootPath = "";

    /// <summary>JSON path of the owner id key.</summary>
    public const string kOwnerIdPath = "ownerId";

    /// <summary>JSON path of the isolate key.</summary>
    public const string kIsolatePath = "isolate";

    /// <summary>JSON path of the options object.</summary>
    public const string kOptionsPath = "options";

    /// <summary>Description of the owner id key, also used in its validation messages.</summary>
    public const string kOwnerIdDescription =
        "Id of the owner (app) whose workloads are isolated. Required and greater than 0; a modeller may only name an owner they are responsible for.";

    /// <summary>Description of the isolate key, also used in its validation message.</summary>
    public const string kIsolateDescription =
        "True to isolate the workloads of the app (enforcement of the whole policy), false to revert them to visibility only. Required.";

    private static readonly List<RequestKeyDefinition> kRootKeys =
    [
        new RequestKeyDefinition("ownerId", kOwnerIdDescription),
        new RequestKeyDefinition("isolate", kIsolateDescription),
        new RequestKeyDefinition("options", "Optional options. Defaults to {}; there are no options yet.")
    ];

    private static readonly List<RequestKeyDefinition> kOptionsKeys = [];

    /// <summary>Gets the allowed root keys.</summary>
    public static IReadOnlyList<RequestKeyDefinition> RootKeys => kRootKeys;

    /// <summary>Gets the allowed keys inside <c>options</c>: none yet.</summary>
    public static IReadOnlyList<RequestKeyDefinition> OptionsKeys => kOptionsKeys;

    /// <summary>The error of an owner that does not exist, or that has no external app id and therefore no App label.</summary>
    public static string DescribeUnknownOwner(int ownerId) =>
        $"No owner with an external app id has the id {ownerId}. {kOwnerIdDescription}";
}
