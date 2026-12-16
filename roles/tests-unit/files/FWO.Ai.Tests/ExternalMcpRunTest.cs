using FWO.Ai.Harness.Mcp;
using FWO.Basics;
using FWO.Basics.OAuth;
using FWO.Data.Ai;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
using NUnit.Framework;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FWO.Ai.Tests;

[TestFixture]
internal class ExternalMcpRunTest
{
    private const string kThread = "external-test-thread";
    private const string kCall = "test-call";
    private const string kValue = "example";
    private const string kAnswer = "Done";
    private const string kEndpoint = "https://external.example.test/mcp";
    private const string kStoreTool = "store_value";
    private const string kReadTool = "read_value";
    private const string kIssuer = "https://auth.example.test/tenant";
    private const string kIssuerMetadata = "https://auth.example.test/.well-known/oauth-authorization-server/tenant";
    private const string kTokenEndpoint = "https://auth.example.test/tenant/token";
    private const string kResourceMetadata = "https://external.example.test/resource-metadata";
    private const string kAnyIssuedToken = "token-";
    private const string kSecondIssuedToken = "token-2";

    [Test]
    public async Task WriteRequiresTheExactApprovalAndRunsOnce()
    {
        McpTestToolCalls recorded = new();
        await using WebApplication external = await StartExternalAsync(recorded);
        ExternalMcpServer server = CreateServer();
        using ExternalMcpServers servers = new(_ => external.GetTestServer().CreateHandler());
        servers.Replace([server]);
        string alias = ExternalMcpTool.CreateName(server, kStoreTool);
        ScriptedChatClient chat = new ScriptedChatClient { Strict = true }
            .RespondWithFunctionCall(kCall, alias, new Dictionary<string, object?> { ["value"] = kValue })
            .RespondWithText(kAnswer).RespondWithText(kAnswer).RespondWithText(kAnswer).RespondWithText(kAnswer);
        await using WebApplication fwo = await McpTestServer.Start();
        await using WebApplication app = await HarnessTestServer.Start(fwo, chat, externalMcpServers: servers);
        using HttpClient client = app.GetTestClient();
        string token = McpTestServer.CreateMiddlewareToken(Roles.Reporter);

        string interrupt = await RequestApprovalAsync(client, token);
        Assert.That(recorded.StoredValues, Is.Empty);
        await ResumeAsync(client, token, interrupt, alias, "changed", kThread);
        await ResumeAsync(client, token, interrupt, alias, kValue, "other-thread");
        Assert.That(recorded.StoredValues, Is.Empty);
        await ResumeAsync(client, token, interrupt, alias, kValue, kThread);
        await ResumeAsync(client, token, interrupt, alias, kValue, kThread);
        Assert.That(recorded.StoredValues.Single(), Is.EqualTo(kValue));
    }

    [Test]
    public async Task TurningOffAndOnInvalidatesPendingApprovals()
    {
        McpTestToolCalls recorded = new();
        await using WebApplication external = await StartExternalAsync(recorded);
        ExternalMcpServer server = CreateServer();
        using ExternalMcpServers servers = new(_ => external.GetTestServer().CreateHandler());
        servers.Replace([server]);
        string alias = ExternalMcpTool.CreateName(server, kStoreTool);
        ScriptedChatClient chat = new ScriptedChatClient { Strict = true }
            .RespondWithFunctionCall(kCall, alias, new Dictionary<string, object?> { ["value"] = kValue })
            .RespondWithText(kAnswer);
        await using WebApplication fwo = await McpTestServer.Start();
        await using WebApplication app = await HarnessTestServer.Start(fwo, chat, externalMcpServers: servers);
        using HttpClient client = app.GetTestClient();
        string token = McpTestServer.CreateMiddlewareToken(Roles.Reporter);

        string interrupt = await RequestApprovalAsync(client, token);
        servers.Replace([]);
        servers.Replace([new ExternalMcpServer(server.Settings)]);
        await ResumeAsync(client, token, interrupt, alias, kValue, kThread);
        Assert.That(recorded.StoredValues, Is.Empty);
    }

    [Test]
    public async Task UnavailableServerDoesNotPreventAReadFromAnotherServer()
    {
        McpTestToolCalls recorded = new();
        await using WebApplication external = await StartExternalAsync(recorded);
        ExternalMcpServer server = CreateServer();
        ExternalMcpServer unavailable = CreateServer();
        using ExternalMcpServers servers = new(entry => entry == server ? external.GetTestServer().CreateHandler() : new UnavailableHandler());
        servers.Replace([server, unavailable]);
        string alias = ExternalMcpTool.CreateName(server, kReadTool);
        ScriptedChatClient chat = new ScriptedChatClient { Strict = true }
            .RespondWithFunctionCall(kCall, alias).RespondWithText(kAnswer);
        await using WebApplication fwo = await McpTestServer.Start();
        await using WebApplication app = await HarnessTestServer.Start(fwo, chat, externalMcpServers: servers);
        using HttpClient client = app.GetTestClient();

        List<JsonElement> events = await HarnessTestServer.RunAsync(client, McpTestServer.CreateMiddlewareToken(Roles.Reporter), kThread, "Read value");
        Assert.That(HarnessTestServer.GetText(events), Is.EqualTo(kAnswer));
        Assert.That(HarnessTestServer.GetEventTypes(events), Does.Contain(HarnessTestServer.kToolCallResult));
        Assert.That(recorded.StoredValues.Single(), Is.EqualTo("read"));
    }

    /// <summary>
    /// Verifies that the runs of a server revision share discovery and the access token, and that a changed
    /// configuration resolves them again.
    /// </summary>
    [Test]
    public async Task OAuthDiscoveryAndTokenAreSharedByTheRunsOfARevision()
    {
        await using WebApplication external = await StartExternalAsync(new McpTestToolCalls(), kAnyIssuedToken);
        OAuthStub oauth = new(failFirstTokenRequest: false);
        using ExternalMcpServers servers = CreateOAuthCatalog(external, oauth);
        ExternalMcpServer server = CreateOAuthServer();
        servers.Replace([server]);

        int firstRun = await CountToolsOfARunAsync(servers);
        int secondRun = await CountToolsOfARunAsync(servers);
        (int Probes, int Tokens) afterTwoRuns = (oauth.Probes, oauth.TokenRequests);
        servers.Replace([new ExternalMcpServer(server.Settings with { OAuthScope = "read" }, server.ClientId, server.ClientSecret)]);
        int changedRun = await CountToolsOfARunAsync(servers);

        Assert.Multiple(() =>
        {
            Assert.That(new[] { firstRun, secondRun, changedRun }, Is.All.EqualTo(2));
            Assert.That(afterTwoRuns, Is.EqualTo((1, 1)));
            Assert.That((oauth.Probes, oauth.TokenRequests), Is.EqualTo((2, 2)));
        });
    }

    /// <summary>
    /// Verifies that a token the server refuses, or a failed token request, makes the next run resolve the credentials
    /// again, so a changed authorization server does not need a change of the configuration.
    /// </summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task RefusedTokenOrFailedTokenRequestMakesTheNextRunResolveAgain(bool failFirstTokenRequest)
    {
        await using WebApplication external = await StartExternalAsync(new McpTestToolCalls(),
            failFirstTokenRequest ? kAnyIssuedToken : kSecondIssuedToken);
        OAuthStub oauth = new(failFirstTokenRequest);
        using ExternalMcpServers servers = CreateOAuthCatalog(external, oauth);
        servers.Replace([CreateOAuthServer()]);

        int failedRun = await CountToolsOfARunAsync(servers);
        int nextRun = await CountToolsOfARunAsync(servers);

        Assert.Multiple(() =>
        {
            Assert.That(failedRun, Is.Zero);
            Assert.That(nextRun, Is.EqualTo(2));
            Assert.That(oauth.Probes, Is.EqualTo(2));
        });
    }

    private static ExternalMcpServers CreateOAuthCatalog(WebApplication external, OAuthStub oauth) =>
        new(_ => external.GetTestServer().CreateHandler(), () => new ReplyHandler(oauth.Answer),
            new OAuthTokenClient(new ReplyHandler(oauth.Answer)));

    private static ExternalMcpServer CreateOAuthServer() => new(new ExternalMcpServerSettings
    {
        Id = Guid.NewGuid(),
        Revision = Guid.NewGuid(),
        Name = "Example OAuth server",
        Endpoint = kEndpoint,
        Enabled = true,
        AuthMode = ExternalMcpServerSettings.kOAuthDiscovery,
        OAuthIssuer = kIssuer,
        CredentialId = 1
    }, "test-client", "fake-secret");

    private static async Task<int> CountToolsOfARunAsync(ExternalMcpServers servers)
    {
        await using ExternalMcpRun run = new(servers);
        List<AITool> tools = await run.LoadToolsAsync(null, CancellationToken.None);
        return tools.Count;
    }

    private static ExternalMcpServer CreateServer() => new(new ExternalMcpServerSettings
    {
        Id = Guid.NewGuid(),
        Revision = Guid.NewGuid(),
        Name = "Example external server",
        Endpoint = kEndpoint,
        Enabled = true
    });

    /// <summary>
    /// Starts the external test server. Without an accepted token it checks that no authorization reaches it, so no FWO
    /// JWT; with one it refuses every request whose bearer token does not start with it.
    /// </summary>
    private static async Task<WebApplication> StartExternalAsync(McpTestToolCalls recorded, string? acceptedToken = null)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(recorded);
        builder.Services.AddMcpServer().WithHttpTransport().WithTools<ExternalTestTools>();
        WebApplication app = builder.Build();
        app.Use(async (context, next) =>
        {
            string authorization = context.Request.Headers.Authorization.ToString();
            if (acceptedToken == null)
            {
                Assert.That(authorization, Is.Empty, "No FWO JWT is sent to the external test server.");
            }
            else if (!authorization.StartsWith("Bearer " + acceptedToken, StringComparison.Ordinal))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }
            await next(context);
        });
        app.MapMcp("/mcp");
        await app.StartAsync();
        return app;
    }

    private static async Task<string> RequestApprovalAsync(HttpClient client, string token)
    {
        List<JsonElement> events = await HarnessTestServer.RunAsync(client, token, kThread, "Store value");
        JsonElement finished = events.Single(item => item.GetProperty("type").GetString() == HarnessTestServer.kRunFinished);
        return finished.GetProperty("outcome").GetProperty("interrupts")[0].GetProperty("id").GetString()!;
    }

    private static async Task ResumeAsync(HttpClient client, string token, string interrupt, string alias, string value, string thread)
    {
        JsonObject input = HarnessTestServer.CreateRunInput(thread, "Store value");
        input["resume"] = new JsonArray(new JsonObject
        {
            ["interruptId"] = interrupt,
            ["payload"] = new JsonObject
            {
                ["approved"] = true,
                ["toolCall"] = new JsonObject
                {
                    ["callId"] = kCall,
                    ["name"] = alias,
                    ["arguments"] = new JsonObject { ["value"] = value }
                }
            }
        });
        using HttpResponseMessage response = await HarnessTestServer.PostRun(client, token, input.ToJsonString());
        Assert.That(HarnessTestServer.GetText(await HarnessTestServer.ReadEventsAsync(response)), Is.EqualTo(kAnswer));
    }

    /// <summary>
    /// Discovery metadata and token endpoint of an OAuth-protected external server. Counts the discovery probes and
    /// the token requests, and numbers the tokens it issues.
    /// </summary>
    private sealed class OAuthStub(bool failFirstTokenRequest)
    {
        private int probes;
        private int tokenRequests;

        internal int Probes => Volatile.Read(ref probes);

        internal int TokenRequests => Volatile.Read(ref tokenRequests);

        internal HttpResponseMessage Answer(HttpRequestMessage request)
        {
            switch (request.RequestUri!.AbsoluteUri)
            {
                case kEndpoint:
                    Interlocked.Increment(ref probes);
                    HttpResponseMessage challenge = new(HttpStatusCode.Unauthorized);
                    challenge.Headers.WwwAuthenticate.Add(new AuthenticationHeaderValue("Bearer", $"resource_metadata=\"{kResourceMetadata}\""));
                    return challenge;
                case kResourceMetadata:
                    return Json(HttpStatusCode.OK, $$"""{"resource":"{{kEndpoint}}","authorization_servers":["{{kIssuer}}"]}""");
                case kIssuerMetadata:
                    return Json(HttpStatusCode.OK, $$"""{"issuer":"{{kIssuer}}","token_endpoint":"{{kTokenEndpoint}}"}""");
                case kTokenEndpoint:
                    int number = Interlocked.Increment(ref tokenRequests);
                    return failFirstTokenRequest && number == 1
                        ? Json(HttpStatusCode.BadRequest, """{"error":"invalid_client"}""")
                        : Json(HttpStatusCode.OK, $$"""{"access_token":"token-{{number}}","token_type":"Bearer","expires_in":3600}""");
                default:
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
            }
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string json) => new(status)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
    }

    private sealed class ReplyHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    private sealed class UnavailableHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
    }

    internal sealed class ExternalTestTools(McpTestToolCalls recorded)
    {
        [McpServerTool(Name = kReadTool, ReadOnly = true)]
        public string ReadValue()
        {
            recorded.Record("read");
            return kValue;
        }

        [McpServerTool(Name = kStoreTool)]
        public string StoreValue(string value)
        {
            recorded.Record(value);
            return value;
        }
    }
}
