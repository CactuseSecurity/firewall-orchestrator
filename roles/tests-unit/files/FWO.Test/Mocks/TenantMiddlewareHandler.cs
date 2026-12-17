using FWO.Data.Middleware;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace FWO.Test.Mocks
{
    /// <summary>
    /// Answers the tenant endpoints of the middleware server (list, add, update, delete) with configurable results
    /// and records the requests.
    /// </summary>
    internal sealed class TenantMiddlewareHandler : HttpMessageHandler
    {
        public List<TenantGetReturnParameters> Tenants { get; set; } = [];
        public HttpStatusCode GetStatus { get; set; } = HttpStatusCode.OK;
        public HttpStatusCode AddStatus { get; set; } = HttpStatusCode.OK;
        public int AddedTenantId { get; set; } = 1;
        public HttpStatusCode UpdateStatus { get; set; } = HttpStatusCode.OK;
        public bool UpdateResult { get; set; } = true;
        public HttpStatusCode DeleteStatus { get; set; } = HttpStatusCode.OK;
        public bool DeleteResult { get; set; } = true;
        public List<(HttpMethod Method, string Body)> Requests { get; } = [];

        /// <summary>
        /// Records the request and answers the tenant endpoint with the result configured for its HTTP method.
        /// Any other call fails the request.
        /// </summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.Method, body));

            if (request.RequestUri == null || !request.RequestUri.AbsolutePath.EndsWith("/Tenant", StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Unexpected middleware call {request.Method} {request.RequestUri}");
            }
            if (request.Method == HttpMethod.Get)
            {
                return CreateResponse(GetStatus, JsonSerializer.Serialize(Tenants));
            }
            if (request.Method == HttpMethod.Post)
            {
                return CreateResponse(AddStatus, AddedTenantId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            if (request.Method == HttpMethod.Put)
            {
                return CreateResponse(UpdateStatus, UpdateResult ? "true" : "false");
            }
            if (request.Method == HttpMethod.Delete)
            {
                return CreateResponse(DeleteStatus, DeleteResult ? "true" : "false");
            }
            throw new InvalidOperationException($"Unexpected middleware call {request.Method} {request.RequestUri}");
        }

        /// <summary>
        /// Counts the recorded tenant endpoint calls with the given HTTP method.
        /// </summary>
        public int CountRequests(HttpMethod method)
        {
            return Requests.Count(request => request.Method == method);
        }

        /// <summary>
        /// Creates a JSON response with the given status code and body.
        /// </summary>
        private static HttpResponseMessage CreateResponse(HttpStatusCode statusCode, string body)
        {
            return new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
        }
    }
}
