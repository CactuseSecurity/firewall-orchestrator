using FWO.NetworkTopology;
using NetTools;

namespace FWO.Services.PathAnalysis
{
    /// <summary>
    /// Runs a path analysis for a set of source and destination ranges.
    /// The configured algorithm decides which implementation runs.
    /// </summary>
    public interface IPathAnalyzer
    {
        /// <summary>
        /// Whether the result depends on the sources and destinations of the request. If not, e.g. for the algorithms
        /// that select devices without a path, callers need not resolve the addresses of a request task, which may ask
        /// the middleware for the members of Flow catalog groups.
        /// </summary>
        bool UsesAddresses { get; }

        /// <summary>Resolves the firewall devices between every source and every destination of the request.</summary>
        Task<PathAnalysisResult> AnalyzeAsync(PathAnalysisRequest request);
    }
    /// <summary>Parameters for a path analysis run.</summary>
    public sealed class PathAnalysisRequest
    {
        /// <summary>Source ip ranges to resolve.</summary>
        public List<IPAddressRange> Sources { get; init; } = [];
        /// <summary>Destination ip ranges to resolve.</summary>
        public List<IPAddressRange> Destinations { get; init; } = [];
        /// <summary>
        /// Matrix used by the network zone tree algorithm, ignored by other algorithms.
        /// When omitted, the configured designated zone matrix is used.
        /// </summary>
        public int? MatrixId { get; init; }
        /// <summary>
        /// Managements the devices of the result are taken from; null for all managements. The algorithms that select
        /// devices without a path (for each device, first device) select among the devices of these managements only;
        /// the other algorithms ignore it, so the caller filters their result.
        /// </summary>
        public IReadOnlySet<int>? ManagementIds { get; init; }
    }
    /// <summary>The result of a path analysis run.</summary>
    public sealed class PathAnalysisResult
    {
        /// <summary>Id of the algorithm in path_analysis_algorithm.</summary>
        /// <remarks>
        /// Algorithms are identified by their database id throughout configuration, UI and analysis; every algorithm
        /// the factory can create needs a row in path_analysis_algorithm and a constant in GlobalConst.
        /// </remarks>
        public long AlgorithmId { get; init; }

        /// <summary>
        /// One segment per combination of a source and a destination ip range. Empty for algorithms
        /// that do not resolve zones, such as the routing based one.
        /// </summary>
        public IReadOnlyList<PathSegment> Segments { get; init; } = [];
        /// <summary>
        /// Unordered and deduplicated list of devices in the path.
        /// Derived from Segments where an algorithm provides them,
        /// and the only result of algorithms that do not resolve zones.
        /// </summary>
        public IReadOnlyList<PathDevice> Devices { get; init; } = [];

        /// <summary>
        /// Id of the zone matrix the analysis ran on, either the requested or the designated one.
        /// Null for algorithms that do not use a zone matrix.
        /// </summary>
        public int? MatrixId { get; init; }
    }
}
