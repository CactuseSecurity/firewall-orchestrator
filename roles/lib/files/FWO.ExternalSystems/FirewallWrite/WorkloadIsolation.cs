using FWO.Data.Labelling;

namespace FWO.ExternalSystems.FirewallWrite
{
    /// <summary>
    /// A firewall write client of a management that enforces its policy on the workloads and can isolate an app: it sets
    /// the enforcement mode of the workloads carrying the App label of the app (see <see cref="FirewallVendorProfile.IsolatesWorkloads"/>).
    /// </summary>
    public interface IWorkloadIsolationClient
    {
        /// <summary>
        /// Isolates the workloads carrying the App label (they enforce the whole policy), or reverts them to visibility only.
        /// The change applies at once; workloads already in the mode, and on revert those in a mode other than <c>full</c>, are left as they are.
        /// </summary>
        /// <param name="appLabel">The App label of the app.</param>
        /// <param name="isolate">True to isolate, false to revert to visibility only.</param>
        /// <returns>The number of changed and unchanged workloads, and whether every change was applied.</returns>
        Task<WorkloadIsolationResult> SetIsolation(DynamicIpLabel appLabel, bool isolate);
    }

    /// <summary>The result of an isolation of the workloads of an app on one management.</summary>
    /// <param name="Success">Whether every workload of the app is in the requested mode now.</param>
    /// <param name="Changed">Number of workloads whose mode was changed.</param>
    /// <param name="Unchanged">Number of workloads left as they are: already in the requested mode, or on revert in a mode other than <c>full</c>.</param>
    /// <param name="Failed">Number of workloads not changed: refused by the management, or not written after a failed call.</param>
    /// <param name="Message">What was done, or why it failed, in English for the log and the caller.</param>
    public sealed record WorkloadIsolationResult(bool Success, int Changed, int Unchanged, int Failed, string Message);
}
