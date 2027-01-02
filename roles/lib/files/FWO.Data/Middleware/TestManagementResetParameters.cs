using System.Text.Json.Serialization;

namespace FWO.Data.Middleware
{
    /// <summary>Limits of the removal of FWO's objects from a test management, shared by middleware, client and UI.</summary>
    public static class TestManagementResetLimits
    {
        /// <summary>The most objects one preview page lists, and the default page size.</summary>
        public const int kMaxPreviewLimit = 500;

        /// <summary>The most objects one removal deletes; a management with more is reset in several runs.</summary>
        public const int kMaxResetObjects = 5000;

        /// <summary>The longest id of an object (e.g. an Illumio href).</summary>
        public const int kMaxObjectIdLength = 256;

        /// <summary>The longest management name accepted as confirmation.</summary>
        public const int kMaxConfirmNameLength = 1024;
    }

    /// <summary>The kinds of objects removed from a test management.</summary>
    public static class TestResetObjectKinds
    {
        /// <summary>A rule FWO wrote (connection marker in its description).</summary>
        public const string kRule = "rule";

        /// <summary>A rule set FWO created, removed when it holds no rule other than FWO's.</summary>
        public const string kRuleSet = "ruleSet";

        /// <summary>An IP list FWO created, removed when no remaining rule uses it.</summary>
        public const string kIpList = "ipList";

        /// <summary>A workload whose labels FWO created are taken off it (the labels themselves stay).</summary>
        public const string kWorkloadLabel = "workloadLabel";
    }

    /// <summary>
    /// One object FWO wrote to a test management that the removal would delete.
    /// </summary>
    /// <param name="Kind">Kind of the object, see <see cref="TestResetObjectKinds"/>.</param>
    /// <param name="Id">Id of the object on the management (Illumio: its draft href); named again to remove it.</param>
    /// <param name="Name">Name of the object (rules: their description).</param>
    /// <param name="Container">The object it lies in (rules: their rule set), or the labels taken off a workload; may be empty.</param>
    public sealed record TestResetObject(
        [property: JsonPropertyName("kind")] string Kind,
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("container")] string Container);

    /// <summary>An object the removal could not delete, and why.</summary>
    /// <param name="Object">The object.</param>
    /// <param name="Reason">Why it was not deleted.</param>
    public sealed record TestResetFailure(
        [property: JsonPropertyName("object")] TestResetObject Object,
        [property: JsonPropertyName("reason")] string Reason);

    /// <summary>
    /// The result of the removal of FWO's objects from a test management.
    /// </summary>
    /// <param name="Success">True if every named object that still was an FWO object was deleted.</param>
    /// <param name="Deleted">The deleted objects.</param>
    /// <param name="Failed">The objects that could not be deleted.</param>
    /// <param name="Skipped">Number of named objects that are no FWO objects (any more), or that do not exist; they stay.</param>
    /// <param name="Message">Summary of the removal, e.g. the provisioned policy version.</param>
    public sealed record TestManagementResetResult(
        [property: JsonPropertyName("success")] bool Success,
        [property: JsonPropertyName("deleted")] List<TestResetObject> Deleted,
        [property: JsonPropertyName("failed")] List<TestResetFailure> Failed,
        [property: JsonPropertyName("skipped")] int Skipped,
        [property: JsonPropertyName("message")] string Message);

    /// <summary>Body of a preview of the removal, as the middleware client sends it.</summary>
    public sealed class TestManagementResetPreviewParameters
    {
        /// <summary>Id of the test management.</summary>
        [JsonPropertyName("managementId")]
        public int ManagementId { get; set; }

        /// <summary>Options of the preview.</summary>
        [JsonPropertyName("options")]
        public TestManagementResetPreviewParameterOptions Options { get; set; } = new();
    }

    /// <summary>Options of a preview, as the middleware client sends them.</summary>
    public sealed class TestManagementResetPreviewParameterOptions
    {
        /// <summary>Whether the labels FWO created are also taken off the workloads.</summary>
        [JsonPropertyName("removeAppLabels")]
        public bool RemoveAppLabels { get; set; }

        /// <summary>Page size.</summary>
        [JsonPropertyName("limit")]
        public int Limit { get; set; } = TestManagementResetLimits.kMaxPreviewLimit;

        /// <summary>Number of objects skipped.</summary>
        [JsonPropertyName("offset")]
        public int Offset { get; set; }
    }

    /// <summary>Body of the removal, as the middleware client sends it.</summary>
    public sealed class TestManagementResetExecuteParameters
    {
        /// <summary>Id of the test management.</summary>
        [JsonPropertyName("managementId")]
        public int ManagementId { get; set; }

        /// <summary>The name of the management, typed by the admin as confirmation.</summary>
        [JsonPropertyName("confirmName")]
        public string ConfirmName { get; set; } = "";

        /// <summary>Ids of the previewed objects to delete.</summary>
        [JsonPropertyName("objectIds")]
        public List<string> ObjectIds { get; set; } = [];
    }
}
