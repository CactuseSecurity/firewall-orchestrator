using FWO.Data;
using FWO.DeviceAutoDiscovery;
using RestSharp;
using System.Net;
using System.Net.Http;
using System.Text;

namespace FWO.Test.Mocks
{
    internal sealed class DiscoveryHttpHandler : HttpMessageHandler
    {
        internal sealed record Request(string Path, string Body, string? Session);

        public Queue<(HttpStatusCode Status, string Body)> Responses { get; } = [];
        public List<Request> Requests { get; } = [];
        public Action<Request>? AfterResponse { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            string? session = request.Headers.TryGetValues("X-chkp-sid", out IEnumerable<string>? values) ? values.Single() : null;
            Requests.Add(new Request(request.RequestUri!.AbsolutePath, body, session));
            (HttpStatusCode status, string content) = Responses.Dequeue();
            AfterResponse?.Invoke(Requests[^1]);
            return new HttpResponseMessage(status) { Content = new StringContent(content, Encoding.UTF8, "application/json") };
        }
    }

    internal sealed class StubCheckPointClient : CheckPointClient
    {
        public StubCheckPointClient(Management management, DiscoveryHttpHandler handler) : base(management, true)
        {
            RestClientOptions options = new("https://checkpoint.test/web_api/") { ConfigureMessageHandler = _ => handler };
            restClient = new RestClient(options);
        }
    }

    internal sealed class StubFortiManagerClient : FortiManagerClient
    {
        public StubFortiManagerClient(Management management, DiscoveryHttpHandler handler) : base(management, true)
        {
            RestClientOptions options = new("https://fortimanager.test/jsonrpc") { ConfigureMessageHandler = _ => handler };
            restClient = new RestClient(options);
        }
    }
}
