using FWO.Data.Middleware;
using FWO.Middleware.Server.Requests;
using FWO.Services.Workflow;

namespace FWO.Middleware.Server.Services;

/// <summary>
/// Turns the compliance results of the access tasks of a ticket into the response items of the
/// <c>Workflow/RequestTaskCompliance</c> endpoint.
/// </summary>
public static class RequestTaskComplianceResponseBuilder
{
    /// <summary>
    /// Builds the response items ordered by task id, with at most <see cref="RequestTaskComplianceResponse.kMaxReasons"/>
    /// reasons per task, and applies the filter.
    /// </summary>
    /// <param name="results">Compliance results per task id.</param>
    /// <param name="filter">Optional filter; null keys do not restrict the result.</param>
    /// <returns>The filtered response items in a deterministic order.</returns>
    public static List<RequestTaskComplianceResponse> Build(IReadOnlyDictionary<long, RequestTaskComplianceResult> results,
        RequestTaskComplianceFilter? filter)
    {
        IEnumerable<RequestTaskComplianceResponse> responses = results.Values
            .OrderBy(result => result.TaskId)
            .Select(ToResponse);
        return [.. responses.Where(response => Matches(response, filter))];
    }

    private static RequestTaskComplianceResponse ToResponse(RequestTaskComplianceResult result)
    {
        List<string> distinctReasons = [.. result.Reasons.Distinct()];
        return new RequestTaskComplianceResponse
        {
            TaskId = result.TaskId,
            IsCompliant = result.IsCompliant,
            Reasons = [.. distinctReasons.Take(RequestTaskComplianceResponse.kMaxReasons)],
            ReasonsTruncated = distinctReasons.Count > RequestTaskComplianceResponse.kMaxReasons
        };
    }

    private static bool Matches(RequestTaskComplianceResponse response, RequestTaskComplianceFilter? filter)
    {
        if (filter == null)
        {
            return true;
        }
        bool taskIdMatches = filter.TaskId == null || filter.TaskId == response.TaskId;
        bool complianceMatches = filter.IsCompliant == null || filter.IsCompliant == response.IsCompliant;
        bool reasonMatches = filter.Reason == null
            || response.Reasons.Any(reason => string.Equals(reason, filter.Reason, StringComparison.OrdinalIgnoreCase));
        bool truncationMatches = filter.ReasonsTruncated == null || filter.ReasonsTruncated == response.ReasonsTruncated;
        return taskIdMatches && complianceMatches && reasonMatches && truncationMatches;
    }
}
