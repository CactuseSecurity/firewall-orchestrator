using FWO.Ai.Harness.Mcp;
using FWO.Basics;
using FWO.Data.Ai;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Server;
using NUnit.Framework;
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

    [Test]
    public async Task WriteRequiresTheExactApprovalAndRunsOnce()
    {
        McpTestToolCalls recorded = new();
        await using WebApplication external = await StartExternalAsync(recorded);
        ExternalMcpServer server = CreateServer();
        ExternalMcpServers servers = new(_ => external.GetTestServer().CreateHandler());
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
        ExternalMcpServers servers = new(_ => external.GetTestServer().CreateHandler());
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
        ExternalMcpServers servers = new(entry => entry == server ? external.GetTestServer().CreateHandler() : new UnavailableHandler());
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

    private static ExternalMcpServer CreateServer() => new(new ExternalMcpServerSettings
    {
        Id = Guid.NewGuid(),
        Revision = Guid.NewGuid(),
        Name = "Example external server",
        Endpoint = kEndpoint,
        Enabled = true
    });

    private static async Task<WebApplication> StartExternalAsync(McpTestToolCalls recorded)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(recorded);
        builder.Services.AddMcpServer().WithHttpTransport().WithTools<ExternalTestTools>();
        WebApplication app = builder.Build();
        app.Use(async (context, next) =>
        {
            Assert.That(context.Request.Headers.Authorization.ToString(), Is.Empty, "No FWO JWT is sent to the external test server.");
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
