using FWO.Ai.Harness.Agent;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

namespace FWO.Ai.Harness.Hosting;

/// <summary>
/// The runs going on in the harness server, so that users can stop their own runs (see <see cref="RunStopEndpoint"/>).
/// A run is known by its user (the partition of the rate limits, i.e. the user's directory identity) and by the run id of
/// its AG-UI input, which the client chooses; a user cannot reach the runs of another user. The registry holds only the
/// runs going on, which the concurrency limit of each user bounds; a run is removed when its response has ended.
/// </summary>
internal sealed class RunRegistry
{
    /// <summary>Longest run id accepted; the AG-UI clients use short random ids.</summary>
    internal const int kMaxRunIdLength = 128;

    private readonly ConcurrentDictionary<RunKey, RunStop> runs = new();

    /// <summary>Number of runs going on.</summary>
    internal int Count => runs.Count;

    /// <summary>
    /// Tells whether a run id can name a run: not blank, at most <see cref="kMaxRunIdLength"/> characters and without
    /// control characters.
    /// </summary>
    internal static bool IsValidRunId([NotNullWhen(true)] string? runId)
    {
        return !string.IsNullOrWhiteSpace(runId) && runId.Length <= kMaxRunIdLength && !runId.Any(char.IsControl);
    }

    /// <summary>
    /// Registers a run going on.
    /// </summary>
    /// <param name="userKey">Partition of the user, see <see cref="HarnessRateLimiting.GetPartitionKey"/></param>
    /// <param name="runId">Run id of the AG-UI input, see <see cref="IsValidRunId"/></param>
    /// <param name="runStop">Stop of the run</param>
    /// <returns>The registration, which removes the run when disposed; null if the user already runs a run with this id.</returns>
    internal IDisposable? TryRegister(string userKey, string runId, RunStop runStop)
    {
        ArgumentNullException.ThrowIfNull(userKey);
        ArgumentNullException.ThrowIfNull(runStop);
        if (!IsValidRunId(runId))
        {
            throw new ArgumentException("The run id is blank, too long or holds control characters.", nameof(runId));
        }
        RunKey key = new(userKey, runId);
        return runs.TryAdd(key, runStop) ? new Registration(runs, key, runStop) : null;
    }

    /// <summary>
    /// Stops a run of the user, see <see cref="RunStop.RequestStop"/>.
    /// </summary>
    /// <param name="userKey">Partition of the user asking, see <see cref="HarnessRateLimiting.GetPartitionKey"/></param>
    /// <param name="runId">Run id of the run</param>
    /// <returns>Whether the user runs a run with this id; false if it has ended or belongs to another user.</returns>
    internal bool TryRequestStop(string userKey, string runId)
    {
        if (!runs.TryGetValue(new RunKey(userKey, runId), out RunStop? runStop))
        {
            return false;
        }
        runStop.RequestStop();
        return true;
    }

    /// <summary>
    /// Key of a run: its user and its run id, compared ordinally.
    /// </summary>
    private readonly record struct RunKey(string UserKey, string RunId);

    /// <summary>
    /// Registration of a run, removing it from the registry when disposed.
    /// </summary>
    private sealed class Registration(ConcurrentDictionary<RunKey, RunStop> runs, RunKey key, RunStop runStop) : IDisposable
    {
        /// <summary>
        /// Removes the run, unless another run has taken its key in the meantime.
        /// </summary>
        public void Dispose()
        {
            runs.TryRemove(new KeyValuePair<RunKey, RunStop>(key, runStop));
        }
    }
}
