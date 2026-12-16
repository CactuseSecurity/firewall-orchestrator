using FWO.Ai.Harness.Mcp;
using FWO.Basics.OAuth;
using FWO.Data.Ai;
using NUnit.Framework;
using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace FWO.Ai.Tests;

[TestFixture]
internal class ExternalMcpOAuthTest
{
    private const string kEndpoint = "https://mcp.example.test/mcp";
    private const string kIssuer = "https://auth.example.test/tenant";
    private const string kTokenEndpoint = "https://auth.example.test/tenant/token";
    private const string kClientId = "test+client";
    private const string kClientSecret = "fake secret:1";

    [TestCase(true, "client_secret_basic")]
    [TestCase(false, "client_secret_post")]
    public async Task DiscoveryValidatesTheIssuerAndUsesItsTokenEndpoint(bool challenge, string method)
    {
        using HttpClient client = new(new ReplyHandler(request => DiscoveryResponse(request, challenge, method)));
        ExternalMcpServer server = new(CreateSettings(ExternalMcpServerSettings.kOAuthDiscovery), kClientId, kClientSecret);

        OAuthClientCredentials result = await ExternalMcpOAuth.ResolveAsync(server, client, CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(result.TokenUrl.AbsoluteUri, Is.EqualTo(kTokenEndpoint));
            Assert.That(result.Resource?.AbsoluteUri, Is.EqualTo(kEndpoint));
            Assert.That(result.Scope, Is.EqualTo(challenge ? "read" : "read write"));
            Assert.That(result.UseBasicAuthentication, Is.EqualTo(method == "client_secret_basic"));
            Assert.That(result.ClientId, Is.EqualTo(kClientId));
        });
    }

    [TestCase("issuer", "https://unrelated.example.test")]
    [TestCase("token_endpoint", "http://auth.example.test/token")]
    public void DiscoveryRejectsUnboundIssuerOrInsecureEndpoint(string field, string value)
    {
        using HttpClient client = new(new ReplyHandler(request => request.RequestUri!.AbsolutePath.StartsWith("/.well-known/oauth-authorization-server", StringComparison.Ordinal)
            ? Json(field == "issuer"
                ? $$"""{"issuer":"{{value}}","token_endpoint":"{{kTokenEndpoint}}"}"""
                : $$"""{"issuer":"{{kIssuer}}","token_endpoint":"{{value}}"}""")
            : DiscoveryResponse(request, true, "client_secret_basic")));
        ExternalMcpServer server = new(CreateSettings(ExternalMcpServerSettings.kOAuthDiscovery), kClientId, kClientSecret);

        Assert.That(async () => await ExternalMcpOAuth.ResolveAsync(server, client, CancellationToken.None), Throws.InvalidOperationException);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task ManualModeUsesTheConfiguredTokenUrlAndResource(bool basic)
    {
        ExternalMcpServerSettings settings = CreateSettings(ExternalMcpServerSettings.kOAuthManual) with
        {
            TokenEndpoint = kTokenEndpoint,
            OAuthScope = "read",
            OAuthUseBasic = basic
        };
        using HttpClient client = new(new ReplyHandler(_ => throw new AssertionException("Manual mode must not discover metadata.")));
        ExternalMcpServer server = new(settings, kClientId, kClientSecret);
        OAuthClientCredentials credentials = await ExternalMcpOAuth.ResolveAsync(server, client, CancellationToken.None);
        using OAuthTokenClient tokenClient = new(new ReplyHandler(request => VerifyTokenRequest(request, basic)));

        OAuthAccessToken token = await tokenClient.RequestClientCredentialsTokenAsync(credentials, CancellationToken.None);

        Assert.That(token.Value, Is.EqualTo("fixture-access-token"));
    }

    [TestCase("invalid")]
    [TestCase("http://mcp.example.test/mcp")]
    [TestCase("https://user:password@mcp.example.test/mcp")]
    [TestCase("https://mcp.example.test/mcp#fragment")]
    public void SettingsRejectInvalidOrInsecureEndpoints(string endpoint)
    {
        ExternalMcpServerSettings settings = CreateSettings(ExternalMcpServerSettings.kNoAuthentication) with { Endpoint = endpoint };
        Assert.That(settings.IsValid(), Is.False);
    }

    private static ExternalMcpServerSettings CreateSettings(string mode) => new()
    {
        Id = Guid.NewGuid(),
        Revision = Guid.NewGuid(),
        Enabled = true,
        Name = "Example",
        Endpoint = kEndpoint,
        AuthMode = mode,
        OAuthIssuer = kIssuer,
        CredentialId = 1
    };

    private static HttpResponseMessage DiscoveryResponse(HttpRequestMessage request, bool advertised, string method)
    {
        return request.RequestUri!.AbsolutePath switch
        {
            "/mcp" => Challenge(advertised),
            "/.well-known/oauth-protected-resource/mcp" or "/resource-metadata" =>
                Json($$"""{"resource":"{{kEndpoint}}","authorization_servers":["{{kIssuer}}"],"scopes_supported":["read","write"]}"""),
            "/.well-known/oauth-authorization-server/tenant" =>
                Json($$"""{"issuer":"{{kIssuer}}","token_endpoint":"{{kTokenEndpoint}}","token_endpoint_auth_methods_supported":["{{method}}"]}"""),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        };
    }

    private static HttpResponseMessage Challenge(bool advertised)
    {
        HttpResponseMessage response = new(HttpStatusCode.Unauthorized);
        if (advertised)
        {
            response.Headers.WwwAuthenticate.Add(new AuthenticationHeaderValue("Bearer",
                """resource_metadata="https://mcp.example.test/resource-metadata", scope="read" """));
        }
        return response;
    }

    private static HttpResponseMessage VerifyTokenRequest(HttpRequestMessage request, bool basic)
    {
        string form = WebUtility.UrlDecode(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
        Assert.Multiple(() =>
        {
            Assert.That(request.RequestUri!.AbsoluteUri, Is.EqualTo(kTokenEndpoint));
            Assert.That(form, Does.Contain("grant_type=client_credentials"));
            Assert.That(form, Does.Contain($"resource={kEndpoint}"));
            Assert.That(form, Does.Contain("scope=read"));
        });
        if (basic)
        {
            string value = Encoding.ASCII.GetString(Convert.FromBase64String(request.Headers.Authorization!.Parameter!));
            Assert.That(value, Is.EqualTo("test%2Bclient:fake+secret%3A1"));
            Assert.That(form, Does.Not.Contain("client_secret"));
        }
        else
        {
            Assert.That(request.Headers.Authorization, Is.Null);
            Assert.That(form, Does.Contain($"client_secret={kClientSecret}"));
        }
        return Json("""{"access_token":"fixture-access-token","token_type":"Bearer","expires_in":900}""");
    }

    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private sealed class ReplyHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
