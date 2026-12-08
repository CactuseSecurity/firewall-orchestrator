using System.Net;
using System.Net.Http;
using System.Text;

namespace FWO.Test.Mocks
{
    /// <summary>
    /// Answers middleware server calls by HTTP method and resource path (relative to "api/") with configured
    /// status codes and JSON bodies, and records every request. A call without a configured route fails the
    /// request, which the middleware client reports as an unsuccessful response.
    /// </summary>
    internal sealed class RoutedMiddlewareHandler : HttpMessageHandler
    {
        private readonly Dictionary<(HttpMethod Method, string Path), (HttpStatusCode Status, string Body)> routes = [];

        public List<(HttpMethod Method, string Path, string Body)> Requests { get; } = [];

        /// <summary>
        /// Configures the answer to calls of the given method on the given resource, e.g. "User/Get".
        /// </summary>
        public RoutedMiddlewareHandler Respond(HttpMethod method, string path, HttpStatusCode status, string body)
        {
            routes[(method, path.ToLowerInvariant())] = (status, body);
            return this;
        }

        /// <summary>
        /// Counts the recorded calls of the given method on the given resource, ignoring the case of the path.
        /// </summary>
        public int CountRequests(HttpMethod method, string path)
        {
            return Requests.Count(request => request.Method == method && string.Equals(request.Path, path, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Records the request and answers it with the configured route, or fails it when no route is configured.
        /// </summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            string absolutePath = request.RequestUri?.AbsolutePath ?? "";
            int apiIndex = absolutePath.IndexOf("/api/", StringComparison.OrdinalIgnoreCase);
            string path = apiIndex < 0 ? absolutePath.TrimStart('/') : absolutePath[(apiIndex + "/api/".Length)..];
            Requests.Add((request.Method, path, body));

            if (!routes.TryGetValue((request.Method, path.ToLowerInvariant()), out (HttpStatusCode Status, string Body) answer))
            {
                throw new InvalidOperationException($"Unexpected middleware call {request.Method} {path}");
            }
            return new HttpResponseMessage(answer.Status)
            {
                Content = new StringContent(answer.Body, Encoding.UTF8, "application/json")
            };
        }
    }
}
