using FWO.Api.Client;
using NUnit.Framework;
using RestSharp;
using System.Net;
using System.Net.Sockets;
using System.Reflection;

namespace FWO.Test
{
    /// <summary>
    /// Pins that the REST clients do not follow redirects: RestSharp would forward session headers,
    /// cookies and 307/308 login bodies to the redirect target.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    internal class RestApiClientRedirectTest
    {
        private const string kSessionHeader = "X-chkp-sid";

        private sealed class LoginClient : RestApiClient
        {
            public LoginClient(string baseUrl) : base(baseUrl, 5)
            { }

            public Task<RestResponse> Login()
            {
                RestRequest request = new("login", Method.Post);
                request.AddHeader(kSessionHeader, "session-value");
                request.AddJsonBody(new { user = "api-user", password = "login-secret" });
                return restClient.ExecuteAsync(request);
            }
        }

        [Test]
        public void Clients_DoNotFollowRedirects()
        {
            LoginClient client = new("https://internal.example/api/");
            Assert.That(ReadRestClient(client).Options.RedirectOptions.FollowRedirects, Is.False);

            client.SetAuthenticationToken("header.payload.signature");
            Assert.That(ReadRestClient(client).Options.RedirectOptions.FollowRedirects, Is.False);
        }

        [Test]
        public async Task Login_RedirectedToAnotherHost_IsNotForwarded()
        {
            using HttpListener target = StartListener(out string targetUrl);
            using HttpListener origin = StartListener(out string originUrl);
            Task<HttpListenerContext> targetRequest = target.GetContextAsync();
            Task answerOrigin = AnswerWithRedirect(origin, targetUrl + "collect");

            RestResponse response = await new LoginClient(originUrl).Login();
            await answerOrigin;

            Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.TemporaryRedirect));
            Task finished = await Task.WhenAny(targetRequest, Task.Delay(TimeSpan.FromMilliseconds(500)));
            Assert.That(finished, Is.Not.SameAs(targetRequest), "the redirect target must not receive the login");
        }

        private static async Task AnswerWithRedirect(HttpListener listener, string location)
        {
            HttpListenerContext context = await listener.GetContextAsync();
            context.Response.StatusCode = (int)HttpStatusCode.TemporaryRedirect;
            context.Response.RedirectLocation = location;
            context.Response.Close();
        }

        private static HttpListener StartListener(out string url)
        {
            TcpListener portFinder = new(IPAddress.Loopback, 0);
            portFinder.Start();
            int port = ((IPEndPoint)portFinder.LocalEndpoint).Port;
            portFinder.Stop();
            url = $"http://127.0.0.1:{port}/";
            HttpListener listener = new();
            listener.Prefixes.Add(url);
            listener.Start();
            return listener;
        }

        private static RestClient ReadRestClient(RestApiClient client)
        {
            FieldInfo field = typeof(RestApiClient).GetField("restClient", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException("RestApiClient no longer has a restClient field.");
            return field.GetValue(client) as RestClient
                ?? throw new InvalidOperationException("restClient did not hold a RestClient.");
        }
    }
}
