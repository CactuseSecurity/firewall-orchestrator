using FWO.Config.Api;
using FWO.Data;

namespace FWO.Services.PathAnalysis
{
    /// <summary>
    /// Whether the routing based path analysis analyzed every path, see <see cref="RoutingBasedPathAnalyzer"/>.
    /// </summary>
    public enum RoutingPathAnalysisOutcome
    {
        /// <summary>Every path was analyzed; the devices are those on any of them.</summary>
        Complete,
        /// <summary>
        /// There are more paths than the configured limit (see <see cref="RoutingPathAnalysisResult.MaxPathCount"/>):
        /// none was analyzed, and the devices are empty.
        /// </summary>
        TooManyPaths,
        /// <summary>
        /// The analysis of some paths failed (see <see cref="RoutingPathAnalysisResult.FailedPathCount"/>), e.g. because
        /// their query failed: the devices are those of the other paths only.
        /// </summary>
        PathsFailed,
        /// <summary>
        /// The members of a Flow catalog group behind a source or destination could not be read (see
        /// <see cref="PathAnalysisRanges.Complete"/>): no path was analyzed, and the devices are empty.
        /// </summary>
        GroupsUnresolved
    }

    /// <summary>
    /// The result of the routing based path analysis of a request task: the devices found, and whether they are those
    /// of every path. An incomplete result must not be used as the gateway list of the request task.
    /// </summary>
    public sealed class RoutingPathAnalysisResult
    {
        /// <summary>
        /// Each device found once, in the order it was first found: with too many paths or unresolved groups none, if
        /// paths failed those of the other paths.
        /// </summary>
        public List<Device> Devices { get; }

        /// <summary>Whether every path was analyzed.</summary>
        public RoutingPathAnalysisOutcome Outcome { get; }

        /// <summary>The number of distinct paths, i.e. pairs of a source and a destination address.</summary>
        public long PathCount { get; }

        /// <summary>The number of paths whose analysis failed; 0 unless <see cref="RoutingPathAnalysisOutcome.PathsFailed"/>.</summary>
        public long FailedPathCount { get; }

        /// <summary>The most paths analyzed, see the setting reqPathAnalysisMaxPaths.</summary>
        public int MaxPathCount { get; }

        /// <summary>Whether every path was analyzed, so that <see cref="Devices"/> is the complete gateway list.</summary>
        public bool IsComplete => Outcome == RoutingPathAnalysisOutcome.Complete;

        private RoutingPathAnalysisResult(List<Device> devices, RoutingPathAnalysisOutcome outcome, long pathCount, long failedPathCount,
            int maxPathCount)
        {
            Devices = devices;
            Outcome = outcome;
            PathCount = pathCount;
            FailedPathCount = failedPathCount;
            MaxPathCount = maxPathCount;
        }

        /// <summary>
        /// The message telling the user why the result is incomplete; empty if it is complete.
        /// </summary>
        /// <param name="userConfig">The config of the user, for the text in the user's language.</param>
        public string IncompleteMessage(UserConfig userConfig) => Outcome switch
        {
            RoutingPathAnalysisOutcome.TooManyPaths => string.Format(userConfig.GetText("path_analysis_too_many_paths"), PathCount, MaxPathCount),
            RoutingPathAnalysisOutcome.PathsFailed => string.Format(userConfig.GetText("path_analysis_paths_failed"), FailedPathCount, PathCount),
            RoutingPathAnalysisOutcome.GroupsUnresolved => userConfig.GetText("path_analysis_groups_unresolved"),
            _ => ""
        };

        /// <summary>The result of analyzing every path.</summary>
        /// <param name="devices">The devices found on any path.</param>
        /// <param name="pathCount">The number of paths analyzed.</param>
        /// <param name="maxPathCount">The most paths analyzed.</param>
        public static RoutingPathAnalysisResult Complete(List<Device> devices, long pathCount, int maxPathCount) =>
            new(devices, RoutingPathAnalysisOutcome.Complete, pathCount, 0, maxPathCount);

        /// <summary>The result when there are too many paths to analyze: no devices.</summary>
        /// <param name="pathCount">The number of paths there are.</param>
        /// <param name="maxPathCount">The most paths analyzed.</param>
        public static RoutingPathAnalysisResult TooManyPaths(long pathCount, int maxPathCount) =>
            new([], RoutingPathAnalysisOutcome.TooManyPaths, pathCount, 0, maxPathCount);

        /// <summary>
        /// The result when the analysis of some paths failed: the devices of the other paths, not to be used as the
        /// gateway list.
        /// </summary>
        /// <param name="devices">The devices found on the paths analyzed.</param>
        /// <param name="pathCount">The number of paths there are.</param>
        /// <param name="failedPathCount">The number of paths whose analysis failed; at least 1.</param>
        /// <param name="maxPathCount">The most paths analyzed.</param>
        public static RoutingPathAnalysisResult PathsFailed(List<Device> devices, long pathCount, long failedPathCount, int maxPathCount) =>
            new(devices, RoutingPathAnalysisOutcome.PathsFailed, pathCount, failedPathCount, maxPathCount);

        /// <summary>
        /// The result when the members of a catalog group behind a source or destination could not be read: no path is
        /// analyzed and there are no devices, as the paths of the missing members are not known.
        /// </summary>
        /// <param name="maxPathCount">The most paths analyzed.</param>
        public static RoutingPathAnalysisResult GroupsUnresolved(int maxPathCount) =>
            new([], RoutingPathAnalysisOutcome.GroupsUnresolved, 0, 0, maxPathCount);
    }
}
