using System.Text.Json.Serialization;

namespace FWO.Data.Middleware
{
    /// <summary>
    /// Request of the middleware endpoint <c>AppIsolation</c>, which isolates the workloads of an app on the managements
    /// that allow owner-controlled isolation, or reverts them to visibility only.
    /// </summary>
    public sealed class AppIsolationParameters
    {
        /// <summary>Id of the owner (app) whose workloads are isolated.</summary>
        [JsonPropertyName("ownerId")]
        public int OwnerId { get; set; }

        /// <summary>True to isolate the workloads, false to revert them to visibility only.</summary>
        [JsonPropertyName("isolate")]
        public bool Isolate { get; set; }

        /// <summary>Options, an empty object.</summary>
        [JsonPropertyName("options")]
        public AppIsolationOptions Options { get; set; } = new();
    }

    /// <summary>Options of an isolation request; there are none yet.</summary>
    public sealed class AppIsolationOptions;

    /// <summary>The result of the isolation of an app on one management.</summary>
    /// <param name="ManagementId">Id of the management.</param>
    /// <param name="ManagementName">Name of the management.</param>
    /// <param name="Success">Whether every workload of the app is in the requested mode now.</param>
    /// <param name="Changed">Number of workloads whose mode was changed.</param>
    /// <param name="Unchanged">Number of workloads left as they are: already in the requested mode, or on revert in a mode other than <c>full</c>.</param>
    /// <param name="Failed">Number of workloads not changed: refused by the management, or not written after a failed call.</param>
    /// <param name="Message">What was done, or why it failed, in English.</param>
    public sealed record AppIsolationResult(
        [property: JsonPropertyName("managementId")] int ManagementId,
        [property: JsonPropertyName("managementName")] string ManagementName,
        [property: JsonPropertyName("success")] bool Success,
        [property: JsonPropertyName("changed")] int Changed,
        [property: JsonPropertyName("unchanged")] int Unchanged,
        [property: JsonPropertyName("failed")] int Failed,
        [property: JsonPropertyName("message")] string Message);
}
