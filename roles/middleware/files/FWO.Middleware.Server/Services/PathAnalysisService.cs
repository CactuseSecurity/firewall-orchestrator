using FWO.Api.Client;
using FWO.Data;
using FWO.NetworkTopology;
using FWO.Middleware.Server.Requests;
using FWO.Middleware.Server.Responses;
using FWO.Services.PathAnalysis;
using FWO.Services.Workflow;
using NetTools;
using System.Net;
using FWO.Basics.Exceptions;

namespace FWO.Middleware.Server.Services;

/// <summary>
/// Runs path analyses for the path analysis REST endpoints and maps their results to the response contract.
/// </summary>
public sealed class PathAnalysisService
{
    private readonly PathAnalyzerFactory pathAnalyzerFactory;
    private readonly ApiConnection apiConnection;

    /// <summary>
    /// Initializes a new instance of the type.
    /// </summary>
    /// <param name="pathAnalyzerFactory">Selects the analyzer for the requested or the configured algorithm.</param>
    /// <param name="apiConnection">Connection of the middleware server, which reads the gateways ignored in workflows.</param>
    public PathAnalysisService(PathAnalyzerFactory pathAnalyzerFactory, ApiConnection apiConnection)
    {
        this.pathAnalyzerFactory = pathAnalyzerFactory;
        this.apiConnection = apiConnection;
    }

    /// <summary>
    /// Runs the path analysis for every combination of a source and a destination of the request and returns
    /// the devices on those paths, restricted by the optional filter. Gateways ignored in workflows (device specific
    /// setting ignoreInWorkflows) are left out, as the path analysis decides which gateways get implementation tasks.
    /// </summary>
    /// <param name="request">The validated request; the controller rejects invalid requests before calling this.</param>
    /// <returns>
    /// The devices found, each listed once and in no particular order, together with the algorithm and zone
    /// matrix the analysis actually used, whether requested or taken from the configuration.
    /// </returns>
    /// <exception cref="ZoneMatrixUnavailableException">The requested or designated zone matrix does not exist or holds no configured zones.</exception>
    /// <exception cref="ConfigException">No zone matrix was requested and none is designated; the validator normally rejects this beforehand.</exception>
    public async Task<ResolvePathDevicesResponse> ResolvePathDevicesAsync(ResolvePathDevicesRequest request)
    {
        PathAnalysisRequest pathAnalysisRequest = new()
        {
            Sources = ToRanges(request.Sources, ResolvePathDevicesRequestValidationSchema.kSourcesPath),
            Destinations = ToRanges(request.Destinations, ResolvePathDevicesRequestValidationSchema.kDestinationsPath),
            MatrixId = request.Options.MatrixId
        };

        long? algorithmId = request.Options.Algorithm != null
            && PathAnalysisAlgorithmNames.TryGetId(request.Options.Algorithm, out long requestedId)
                ? requestedId
                : null;

        IPathAnalyzer analyzer = pathAnalyzerFactory.Create(algorithmId);
        PathAnalysisResult result = await analyzer.AnalyzeAsync(pathAnalysisRequest);
        WorkflowIgnoreList ignoredInWorkflows = result.Devices.Count > 0 ? await WorkflowIgnoreList.LoadAll(apiConnection) : WorkflowIgnoreList.None;
        List<PathDevice> workflowDevices = [.. result.Devices.Where(device => !ignoredInWorkflows.IsGatewayIgnored(device.Id))];
        List<PathDeviceResponse> resultDevices = ToDeviceResponses(workflowDevices, request.Options.Filter);

        return new ResolvePathDevicesResponse
        {
            Devices = resultDevices,
            Algorithm = PathAnalysisAlgorithmNames.GetName(result.AlgorithmId) ?? string.Empty,
            MatrixId = result.MatrixId
        };
    }

    /// <summary>
    /// Converts validated IP address blocks of the request into address ranges.
    /// </summary>
    /// <remarks>
    /// The request validator has already rejected missing lists, null elements and every invalid block, so a
    /// failure here is a programming error and not the caller's fault; it surfaces as a server error.
    /// </remarks>
    internal static List<IPAddressRange> ToRanges(List<AddressInputRequest?>? addresses, string path)
    {
        List<IPAddressRange> ranges = [];
        addresses ??= [];

        for (int index = 0; index < addresses.Count; index++)
        {
            string entryPath = $"{path}[{index}]";
            AddressInputRequest? address = addresses[index]
                ?? throw new InvalidOperationException($"'{entryPath}' passed validation but is null.");
            if (!AddressInputNormalizer.TryValidateAndNormalize(
                address, $"'{entryPath}'", out NormalizedAddressBounds bounds, out string? error))
            {
                throw new InvalidOperationException($"'{entryPath}' passed validation but could not be converted: {error}");
            }

            ranges.Add(new IPAddressRange(IPAddress.Parse(bounds.IpStart), IPAddress.Parse(bounds.IpEnd)));
        }
        return ranges;
    }

    /// <summary>
    /// Maps the analysed devices to the response type and applies the optional filter.
    /// </summary>
    private static List<PathDeviceResponse> ToDeviceResponses(IReadOnlyList<PathDevice> devices, ResolvePathDevicesFilter? filter)
    {
        List<PathDeviceResponse> responses = [];
        foreach (PathDevice device in devices)
        {
            if (filter?.Id != null && device.Id != filter.Id)
            {
                continue;
            }

            if (filter?.Name != null && !string.Equals(device.Name, filter.Name, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            responses.Add(new PathDeviceResponse { Id = device.Id, Name = device.Name });
        }

        return responses;
    }
}
