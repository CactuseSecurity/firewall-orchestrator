using FWO.Ai.Harness.Mcp;
using FWO.Data.Ai;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using NUnit.Framework;
using System.Collections.Concurrent;
using System.Net;

namespace FWO.Ai.Tests;

/// <summary>
/// Checks over a real loopback connection that neither the transport to an external MCP server nor the OAuth discovery
/// client follows a redirect, so a server cannot send the harness to another target.
/// </summary>
[TestFixture]
internal class ExternalMcpRedirectTest
{
    private const string kLoopbackUrlWithFreePort = "http://127.0.0.1:0";
    private const string kRedirectPath = "/redirect";
    private const string kTargetPath = "/target";
    private static readonly string[] kOnlyTheRedirect = [kRedirectPath];
    private static readonly string[] kRedirectAndTarget = [kRedirectPath, kTargetPath];

    /// <summary>Shows that the test server redirects, so the checks below would notice a client that follows it.</summary>
    [Test]
    public async Task ClientThatFollowsRedirectsReachesTheTarget()
    {
        using HttpClient client = new(new SocketsHttpHandler { AllowAutoRedirect = true });

        (HttpStatusCode status, List<string> requested) = await RequestRedirect(client);

        Assert.Multiple(() =>
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(requested, Is.EqualTo(kRedirectAndTarget));
        });
    }

    /// <summary>Verifies that the transport to an external MCP server returns a redirect instead of following it.</summary>
    [Test]
    public async Task McpTransportDoesNotFollowRedirects()
    {
        ExternalMcpServer server = new(new ExternalMcpServerSettings
        {
            Id = Guid.NewGuid(),
            Revision = Guid.NewGuid(),
            Name = "Example external server",
            Endpoint = "https://external.example.test/mcp",
            Enabled = true
        });
        using ExternalMcpServers servers = new();
        using HttpClient client = new(servers.CreateTransportHandler(server));

        (HttpStatusCode status, List<string> requested) = await RequestRedirect(client);

        Assert.Multiple(() =>
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.Redirect));
            Assert.That(requested, Is.EqualTo(kOnlyTheRedirect));
        });
    }

    /// <summary>Verifies that the OAuth discovery client returns a redirect instead of following it.</summary>
    [Test]
    public async Task DiscoveryClientDoesNotFollowRedirects()
    {
        using HttpClient client = ExternalMcpOAuth.CreateDiscoveryClient();

        (HttpStatusCode status, List<string> requested) = await RequestRedirect(client);

        Assert.Multiple(() =>
        {
            Assert.That(status, Is.EqualTo(HttpStatusCode.Redirect));
            Assert.That(requested, Is.EqualTo(kOnlyTheRedirect));
        });
    }

    /// <summary>Requests the redirecting path of a loopback server and returns the status and the paths it received.</summary>
    private static async Task<(HttpStatusCode Status, List<string> Requested)> RequestRedirect(HttpClient client)
    {
        ConcurrentQueue<string> requested = new();
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls(kLoopbackUrlWithFreePort);
        await using WebApplication app = builder.Build();
        app.Use(async (context, next) =>
        {
            requested.Enqueue(context.Request.Path.Value ?? "");
            await next(context);
        });
        app.MapGet(kRedirectPath, () => Results.Redirect(kTargetPath));
        app.MapGet(kTargetPath, () => Results.Ok());
        await app.StartAsync();

        using HttpResponseMessage response = await client.GetAsync(new Uri(new Uri(app.Urls.First()), kRedirectPath));
        return (response.StatusCode, [.. requested]);
    }
}
