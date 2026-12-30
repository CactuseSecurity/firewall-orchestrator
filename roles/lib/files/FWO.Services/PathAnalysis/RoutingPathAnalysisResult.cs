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
        TooManyPaths
    }

    /// <summary>
    /// The result of the routing based path analysis of a request task: the devices found, and whether they are those
    /// of every path. An incomplete result must not be used as the gateway list of the request task.
    /// </summary>
    public sealed class RoutingPathAnalysisResult
    {
        /// <summary>Each device found once, in the order it was first found; empty unless complete.</summary>
        public List<Device> Devices { get; }

        /// <summary>Whether every path was analyzed.</summary>
        public RoutingPathAnalysisOutcome Outcome { get; }

        /// <summary>The number of distinct paths, i.e. pairs of a source and a destination address.</summary>
        public long PathCount { get; }

        /// <summary>The most paths analyzed, see the setting reqPathAnalysisMaxPaths.</summary>
        public int MaxPathCount { get; }

        /// <summary>Whether every path was analyzed, so that <see cref="Devices"/> is the complete gateway list.</summary>
        public bool IsComplete => Outcome == RoutingPathAnalysisOutcome.Complete;

        private RoutingPathAnalysisResult(List<Device> devices, RoutingPathAnalysisOutcome outcome, long pathCount, int maxPathCount)
        {
            Devices = devices;
            Outcome = outcome;
            PathCount = pathCount;
            MaxPathCount = maxPathCount;
        }

        /// <summary>
        /// The message telling the user why the result is incomplete; empty if it is complete.
        /// </summary>
        /// <param name="userConfig">The config of the user, for the text in the user's language.</param>
        public string IncompleteMessage(UserConfig userConfig) => IsComplete
            ? ""
            : string.Format(userConfig.GetText("path_analysis_too_many_paths"), PathCount, MaxPathCount);

        /// <summary>The result of analyzing every path.</summary>
        /// <param name="devices">The devices found on any path.</param>
        /// <param name="pathCount">The number of paths analyzed.</param>
        /// <param name="maxPathCount">The most paths analyzed.</param>
        public static RoutingPathAnalysisResult Complete(List<Device> devices, long pathCount, int maxPathCount) =>
            new(devices, RoutingPathAnalysisOutcome.Complete, pathCount, maxPathCount);

        /// <summary>The result when there are too many paths to analyze: no devices.</summary>
        /// <param name="pathCount">The number of paths there are.</param>
        /// <param name="maxPathCount">The most paths analyzed.</param>
        public static RoutingPathAnalysisResult TooManyPaths(long pathCount, int maxPathCount) =>
            new([], RoutingPathAnalysisOutcome.TooManyPaths, pathCount, maxPathCount);
    }
}
