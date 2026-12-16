using Bunit;
using FWO.Ai.Client;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Ai;
using FWO.Test.Mocks;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NUnit.Framework;
using System.Text.Json;

namespace FWO.Test;

[TestFixture]
internal class UiExternalMcpSettingsTest
{
    private const string kEndpoint = "https://mcp.example.test/mcp";
    private const string kName = "MCP <img src=x onerror='bad()'> \"server\"";
    private const string kCreate = "section button.btn-success";
    private const string kToggle = "section input[type=checkbox]";

    [Test]
    public async Task AdminCanCreateEnableAndDeleteAServer()
    {
        TestApi api = new();
        await using BunitContext context = CreateContext(Roles.Admin, api);
        IRenderedComponent<CascadingAuthenticationState> page = Render(context);

        page.Find(kCreate).Click();
        page.Find("#externalMcpName").Change(kName);
        page.Find("#externalMcpEndpoint").Change(kEndpoint);
        page.Find("button.btn-primary.me-2").Click();
        page.WaitForAssertion(() => Assert.That(api.Saved, Is.Not.Null));
        Assert.Multiple(() =>
        {
            Assert.That(api.Saved!.Endpoint, Is.EqualTo(kEndpoint));
            Assert.That(api.Saved.Enabled, Is.False);
            Assert.That(page.FindAll("section img"), Is.Empty);
        });

        page.Find(kToggle).Change(true);
        page.WaitForAssertion(() => Assert.That(api.Saved!.Enabled, Is.True));
        page.Find("section button.btn-danger").Click();
        page.FindAll("button.btn-danger").Last().Click();
        page.WaitForAssertion(() => Assert.That(api.Saved, Is.Null));
    }

    [Test]
    public async Task AdminCanSwitchFromDiscoveryToManualTokenEndpoint()
    {
        TestApi api = new();
        await using BunitContext context = CreateContext(Roles.Admin, api);
        IRenderedComponent<CascadingAuthenticationState> page = Render(context);
        page.Find(kCreate).Click();

        await SelectOtherOptionAsync(page, "externalMcpAuth");
        Assert.That(page.FindAll("#externalMcpIssuer"), Has.Count.EqualTo(1));
        await SelectOtherOptionAsync(page, "externalMcpEndpointMode");
        Assert.Multiple(() =>
        {
            Assert.That(page.FindAll("#externalMcpIssuer"), Is.Empty);
            Assert.That(page.FindAll("#externalMcpTokenEndpoint"), Has.Count.EqualTo(1));
            Assert.That(page.FindAll("#externalMcpOAuthBasic"), Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task AuditorCanInspectOAuthSettingsWithoutChangingThem()
    {
        TestApi api = new()
        {
            Saved = new ExternalMcpServerSettings
            {
                Id = Guid.NewGuid(),
                Revision = Guid.NewGuid(),
                Name = kName,
                Endpoint = kEndpoint,
                AuthMode = ExternalMcpServerSettings.kOAuthManual,
                TokenEndpoint = "https://issuer.example.test/token",
                CredentialId = 1
            }
        };
        await using BunitContext context = CreateContext(Roles.Auditor, api);
        IRenderedComponent<CascadingAuthenticationState> page = Render(context);
        Assert.Multiple(() =>
        {
            Assert.That(page.FindAll(kCreate), Is.Empty);
            Assert.That(page.FindAll(kToggle), Is.Empty);
        });
        page.Find("section button.btn-primary").Click();
        Assert.Multiple(() =>
        {
            Assert.That(page.Find("#externalMcpTokenEndpoint").GetAttribute("value"), Is.EqualTo(api.Saved.TokenEndpoint));
            Assert.That(page.Find("fieldset").HasAttribute("disabled"), Is.True);
            Assert.That(page.FindAll("section img"), Is.Empty);
        });
    }

    private static BunitContext CreateContext(string role, TestApi api)
    {
        BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        SimulatedUserConfig user = new();
        user.User.Roles = [role];
        context.Services.AddAuthorizationCore();
        context.Services.AddLocalization();
        context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
        context.Services.AddSingleton<AuthenticationStateProvider>(new AllowAllAuthStateProvider(role));
        context.Services.AddSingleton<DomEventService>();
        context.Services.AddSingleton<ApiConnection>(api);
        context.Services.AddSingleton<UserConfig>(user);
        IAccessTokenSource tokens = Substitute.For<IAccessTokenSource>();
        tokens.GetAccessToken().Returns("fixture-token");
        IAiSettingsRefreshClient refresh = Substitute.For<IAiSettingsRefreshClient>();
        refresh.RefreshSettingsAsync(Arg.Any<Func<CancellationToken, Task<string?>>>(), Arg.Any<CancellationToken>())
            .Returns(AiSettingsApplyResult.Applied);
        context.Services.AddSingleton(new AiSettingsApplyService(refresh, tokens));
        return context;
    }

    private static IRenderedComponent<CascadingAuthenticationState> Render(BunitContext context) =>
        context.Render<CascadingAuthenticationState>(parameters => parameters.AddChildContent<ExternalMcpSettings>());

    private static async Task SelectOtherOptionAsync(IRenderedComponent<CascadingAuthenticationState> page, string id)
    {
        string option = $"button[id^='dropdown-menu-element-{id}']";
        await page.InvokeAsync(() => page.Find($"#dropdown-input-{id}").Focus());
        page.WaitForState(() => page.FindAll(option).Count == 1);
        page.Find(option).Click();
    }

    private sealed class TestApi : SimulatedApiConnection
    {
        internal ExternalMcpServerSettings? Saved { get; set; }

        public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null,
            QueryChunkingOptions? chunkingOptions = null)
        {
            if (query == AiQueries.getExternalMcpServers)
            {
                List<ExternalMcpServerSettings> list = Saved == null ? [] : [Saved];
                return Task.FromResult((T)(object)list);
            }
            if (query == DeviceQueries.getCredentialsWithoutSecrets)
            {
                List<Credential> credentials = [new() { Id = 1, Name = "Example credential", ImportUser = "fixture" }];
                return Task.FromResult((T)(object)credentials);
            }
            JsonElement arguments = JsonSerializer.SerializeToElement(variables);
            if (query == AiQueries.insertExternalMcpServer)
            {
                Saved = arguments.GetProperty("server").Deserialize<ExternalMcpServerSettings>()!;
                return Task.FromResult((T)(object)Saved);
            }
            if (query == AiQueries.updateExternalMcpServer)
            {
                JsonElement change = arguments.GetProperty("changes");
                Saved = Saved! with { Revision = change.GetProperty("revision").GetGuid(), Enabled = change.GetProperty("enabled").GetBoolean() };
            }
            if (query == AiQueries.deleteExternalMcpServer)
            {
                Saved = null;
            }
            return Task.FromResult(JsonSerializer.Deserialize<T>("""{"affected_rows":1}""")!);
        }
    }
}
