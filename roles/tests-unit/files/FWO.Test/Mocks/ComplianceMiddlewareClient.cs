using FWO.Data.Middleware;
using FWO.Middleware.Client;
using RestSharp;
using System.Net;

namespace FWO.Test.Mocks
{
    /// <summary>
    /// Middleware client answering the request task compliance check with fixed results, recording the requests.
    /// </summary>
    internal sealed class ComplianceMiddlewareClient : MiddlewareClient
    {
        /// <summary>The results returned by the check.</summary>
        public List<RequestTaskComplianceResponse> Results { get; set; } = [];

        /// <summary>Lets the check answer with this error status.</summary>
        public HttpStatusCode? FailureStatus { get; set; }

        /// <summary>Lets the check throw, e.g. as a broken connection would.</summary>
        public bool Throw { get; set; }

        /// <summary>The requested ticket ids and recheck flags.</summary>
        public List<(long TicketId, bool RecheckAll)> Requests { get; } = [];

        public ComplianceMiddlewareClient() : base("https://middleware.example/")
        { }

        public override Task<RestResponse<List<RequestTaskComplianceResponse>>> CheckRequestTaskCompliance(long ticketId, bool recheckAll)
        {
            Requests.Add((ticketId, recheckAll));
            if (Throw)
            {
                throw new HttpRequestException("middleware not reachable");
            }
            RestResponse<List<RequestTaskComplianceResponse>> response = new(new RestRequest())
            {
                Data = Results,
                StatusCode = HttpStatusCode.OK,
                ResponseStatus = ResponseStatus.Completed,
                IsSuccessStatusCode = true
            };
            if (FailureStatus.HasValue)
            {
                response.StatusCode = FailureStatus.Value;
                response.Data = null;
                response.IsSuccessStatusCode = false;
                response.Content = "The compliance check could not be performed.";
            }
            return Task.FromResult(response);
        }
    }
}
