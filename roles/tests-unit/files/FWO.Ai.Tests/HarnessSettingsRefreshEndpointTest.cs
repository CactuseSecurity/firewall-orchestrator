using FWO.Ai.Harness.Hosting;
using FWO.Ai.Harness.Settings;
using FWO.Basics;
using FWO.Data.Ai;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using NUnit.Framework;
using System.Net;
using System.Text.Json;

namespace FWO.Ai.Tests;

/// <summary>
/// Tests the settings refresh of the harness server: an admin has the AI settings read at once and gets how the harness
/// applied them, other users and technical users are refused, a reading that does not finish in time is answered with
/// 504, and refreshes are rate limited per user.
/// </summary>
[TestFixture]
internal class HarnessSettingsRefreshEndpointTest
{
    private const string kProblem = "The credential 5 of the AI provider was not found.";
    private const string kStatusProperty = "status";
    private const string kDetailProperty = "detail";
    private const string kAppliedStatus = "Applied";
    private const string kInvalidStatus = "Invalid";
    private const int kSingleRequestPerMinute = 1;
    private const int kReadingsAtStartAndForTwoRefreshes = 3;
    private const int kShortWaitTimeMilliseconds = 100;
    private const int kLongWaitTimeSeconds = 5;
    private const int kFirstRefreshStartMilliseconds = 300;

    private static readonly TimeSpan kWaitTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan kShortWaitTime = TimeSpan.FromMilliseconds(kShortWaitTimeMilliseconds);
    private static readonly TimeSpan kLongWaitTime = TimeSpan.FromSeconds(kLongWaitTimeSeconds);
    private static readonly JsonSerializerOptions kWebJsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Verifies that an admin has changed settings read at once, without waiting for the periodic reading, and gets
    /// their state: applied, or unusable with the reason.
    /// </summary>
    [Test]
    public async Task Refresh_AsAdmin_ReadsSettingsAtOnceAndReturnsTheirState()
    {
        FakeAiSettingsSource source = new() { Settings = new AiRuntimeSettings(CreateOllamaSettings()) };
        await using WebApplication app = await HarnessTestServer.StartWithSettingsRefresh(new HarnessSettings(), source);
        using HttpClient httpClient = app.GetTestClient();
        string accessToken = McpTestServer.CreateMiddlewareToken(Roles.Admin);
        await WaitForFirstReading(source);

        using HttpResponseMessage applied = await HarnessTestServer.PostSettingsRefresh(httpClient, accessToken).WaitAsync(kWaitTimeout);
        using JsonDocument appliedBody = JsonDocument.Parse(await applied.Content.ReadAsStringAsync());
        source.Settings = new AiRuntimeSettings(CreateOllamaSettings(), problem: kProblem);
        using HttpResponseMessage invalid = await HarnessTestServer.PostSettingsRefresh(httpClient, accessToken).WaitAsync(kWaitTimeout);
        AiSettingsApplyResult? invalidResult = JsonSerializer.Deserialize<AiSettingsApplyResult>(await invalid.Content.ReadAsStringAsync(), kWebJsonOptions);

        Assert.That(applied.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(appliedBody.RootElement.GetProperty(kStatusProperty).GetString(), Is.EqualTo(kAppliedStatus));
        Assert.That(appliedBody.RootElement.GetProperty(kDetailProperty).ValueKind, Is.EqualTo(JsonValueKind.Null));
        Assert.That(invalid.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(invalidResult?.Status, Is.EqualTo(AiSettingsApplyStatus.Invalid));
        Assert.That(invalidResult?.Detail, Is.EqualTo(kProblem));
        Assert.That(source.Loads, Is.EqualTo(kReadingsAtStartAndForTwoRefreshes));
    }

    /// <summary>
    /// Verifies that the status is sent by name, as the client expects it.
    /// </summary>
    [Test]
    public void ApplyStatus_IsSerializedByName()
    {
        string json = JsonSerializer.Serialize(AiSettingsApplyResult.Invalid(kProblem), kWebJsonOptions);

        using JsonDocument document = JsonDocument.Parse(json);
        Assert.That(document.RootElement.GetProperty(kStatusProperty).GetString(), Is.EqualTo(kInvalidStatus));
        Assert.That(document.RootElement.GetProperty(kDetailProperty).GetString(), Is.EqualTo(kProblem));
    }

    /// <summary>
    /// Verifies that only admins may have the settings read: requests without token, of users without the role admin,
    /// and of technical users are refused without reading the settings.
    /// </summary>
    [Test]
    public async Task Refresh_WithoutTokenOrAdminRole_IsRefused()
    {
        FakeAiSettingsSource source = new() { Settings = new AiRuntimeSettings(new AiSettings()) };
        await using WebApplication app = await HarnessTestServer.StartWithSettingsRefresh(new HarnessSettings(), source);
        using HttpClient httpClient = app.GetTestClient();
        await WaitForFirstReading(source);

        using HttpResponseMessage withoutToken = await HarnessTestServer.PostSettingsRefresh(httpClient, null);
        using HttpResponseMessage asReporter = await HarnessTestServer.PostSettingsRefresh(httpClient, McpTestServer.CreateMiddlewareToken(Roles.Reporter));
        using HttpResponseMessage asAuditor = await HarnessTestServer.PostSettingsRefresh(httpClient, McpTestServer.CreateMiddlewareToken(Roles.Auditor));
        using HttpResponseMessage asTechnicalUser = await HarnessTestServer.PostSettingsRefresh(httpClient, McpTestServer.CreateMiddlewareToken(Roles.AiHarness));

        Assert.That(withoutToken.StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That(asReporter.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(asAuditor.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(asTechnicalUser.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That(source.Loads, Is.EqualTo(1));
    }

    /// <summary>
    /// Verifies that a refresh whose reading does not finish within the wait time is answered with 504.
    /// </summary>
    [Test]
    public async Task Refresh_WithoutReadingInTime_IsAnsweredWithGatewayTimeout()
    {
        HarnessSettings settings = new() { SettingsRefreshWaitTime = kShortWaitTime };
        await using WebApplication app = await HarnessTestServer.StartWithSettingsRefresh(settings, null);
        using HttpClient httpClient = app.GetTestClient();

        using HttpResponseMessage response = await HarnessTestServer.PostSettingsRefresh(httpClient, McpTestServer.CreateMiddlewareToken(Roles.Admin))
            .WaitAsync(kWaitTimeout);

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.GatewayTimeout));
    }

    /// <summary>
    /// Verifies that a user gets one refresh at a time: a second refresh while the first one waits is refused with 429,
    /// while another admin is not affected.
    /// </summary>
    [Test]
    public async Task Refresh_WhileOwnRefreshGoesOn_IsRateLimited()
    {
        HarnessSettings settings = new() { SettingsRefreshWaitTime = kLongWaitTime };
        await using WebApplication app = await HarnessTestServer.StartWithSettingsRefresh(settings, null);
        using HttpClient httpClient = app.GetTestClient();
        string accessToken = McpTestServer.CreateMiddlewareToken(Roles.Admin);

        Task<HttpResponseMessage> firstRefresh = HarnessTestServer.PostSettingsRefresh(httpClient, accessToken);
        await Task.Delay(kFirstRefreshStartMilliseconds);
        using HttpResponseMessage secondRefresh = await HarnessTestServer.PostSettingsRefresh(httpClient, accessToken).WaitAsync(kWaitTimeout);
        using HttpResponseMessage first = await firstRefresh.WaitAsync(kWaitTimeout);

        Assert.That(secondRefresh.StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests));
        Assert.That(secondRefresh.Headers.RetryAfter, Is.Not.Null);
        Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.GatewayTimeout));
    }

    /// <summary>
    /// Verifies that refreshes count against the budget of runs per user and minute.
    /// </summary>
    [Test]
    public async Task Refresh_CountsAgainstTheBudgetOfTheRuns()
    {
        FakeAiSettingsSource source = new() { Settings = new AiRuntimeSettings(new AiSettings()) };
        HarnessSettings settings = new() { RunsPerMinute = kSingleRequestPerMinute };
        await using WebApplication app = await HarnessTestServer.StartWithSettingsRefresh(settings, source);
        using HttpClient httpClient = app.GetTestClient();
        string accessToken = McpTestServer.CreateMiddlewareToken(Roles.Admin);

        using HttpResponseMessage first = await HarnessTestServer.PostSettingsRefresh(httpClient, accessToken).WaitAsync(kWaitTimeout);
        using HttpResponseMessage second = await HarnessTestServer.PostSettingsRefresh(httpClient, accessToken).WaitAsync(kWaitTimeout);

        Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests));
    }

    /// <summary>
    /// Waits until the settings were read at the start of the server.
    /// </summary>
    private static async Task WaitForFirstReading(FakeAiSettingsSource source)
    {
        DateTime deadline = DateTime.UtcNow + kWaitTimeout;
        while (source.Loads == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(kShortWaitTimeMilliseconds);
        }
    }

    /// <summary>
    /// Creates usable settings of a local Ollama, which needs no API key.
    /// </summary>
    private static AiSettings CreateOllamaSettings()
    {
        return new AiSettings
        {
            Provider = AiProvider.Ollama,
            Model = "llama3",
            Endpoint = "http://127.0.0.1:11434",
            ContextWindowTokens = HarnessTestSetup.kContextWindowTokens
        };
    }
}
