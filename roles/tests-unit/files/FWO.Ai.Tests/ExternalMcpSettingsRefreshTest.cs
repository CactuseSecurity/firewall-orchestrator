using FWO.Ai.Harness.Mcp;
using FWO.Ai.Harness.Settings;
using FWO.Api.Client.Queries;
using FWO.Data.Ai;
using FWO.Encryption;
using NUnit.Framework;

namespace FWO.Ai.Tests;

[TestFixture]
internal class ExternalMcpSettingsRefreshTest
{
    private const string kKey = "0123456789abcdef0123456789abcdef";
    private const string kSecret = "fixture-secret";
    private const string kTokenEndpoint = "https://issuer.example.test/token";

    [Test]
    public async Task RefreshPublishesOnlyValidEntriesAndReplacesRotatedCredentials()
    {
        AiTestTokens.UseRepositoryQueries();
        RecordingAiApiConnection connection = new();
        using FwoAiConfigReader reader = CreateReader(connection);
        using ExternalMcpServers servers = new();
        ExternalMcpSettingsRefresh refresh = new(reader, servers, () => kKey);
        ExternalMcpServerRow oauth = new()
        {
            Configuration = CreateSettings() with
            {
                AuthMode = ExternalMcpServerSettings.kOAuthManual,
                CredentialId = 1,
                TokenEndpoint = kTokenEndpoint
            },
            ClientId = "  fixture-client  ",
            ClientSecret = AesEnc.Encrypt(kSecret, kKey)
        };
        connection.ExternalMcpServers =
        [
            new() { Configuration = CreateSettings() },
            new() { Configuration = CreateSettings() with { Enabled = false } },
            new() { Configuration = CreateSettings() with { Endpoint = "not-a-url" } },
            oauth
        ];
        await refresh.RefreshAsync(CancellationToken.None);
        List<ExternalMcpServer> active = servers.GetSnapshot();
        ExternalMcpServer authenticated = active.Single(entry => entry.Settings.UsesOAuth);
        await refresh.RefreshAsync(CancellationToken.None);
        Assert.That(servers.IsCurrent(authenticated), Is.True);

        oauth.ClientSecret = AesEnc.Encrypt("rotated", kKey);
        await refresh.RefreshAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(active, Has.Count.EqualTo(2));
            Assert.That(authenticated.ClientId, Is.EqualTo("fixture-client"));
            Assert.That(authenticated.ClientSecret, Is.EqualTo(kSecret));
            Assert.That(servers.IsCurrent(authenticated), Is.False);
            Assert.That(connection.Queries, Is.All.EqualTo(AiQueries.getActiveExternalMcpServers));
        });
    }

    [Test]
    public async Task RefreshRevokesPreviousEntriesWhenApiBecomesUnavailable()
    {
        AiTestTokens.UseRepositoryQueries();
        RecordingAiApiConnection connection = new() { ExternalMcpServers = [new() { Configuration = CreateSettings() }] };
        using FwoAiConfigReader reader = CreateReader(connection);
        using ExternalMcpServers servers = new();
        ExternalMcpSettingsRefresh refresh = new(reader, servers);
        await refresh.RefreshAsync(CancellationToken.None);
        ExternalMcpServer previous = servers.GetSnapshot().Single();
        connection.FailExternalMcpRead = true;

        await refresh.RefreshAsync(CancellationToken.None);
        await refresh.RefreshAsync(CancellationToken.None);

        Assert.That(servers.IsCurrent(previous), Is.False);
        Assert.That(servers.GetSnapshot(), Is.Empty);
    }

    private static FwoAiConfigReader CreateReader(RecordingAiApiConnection connection) =>
        new(new FakeTechnicalUserLogin(TimeProvider.System, TimeSpan.FromMinutes(10)), _ => connection);

    private static ExternalMcpServerSettings CreateSettings() => new()
    {
        Id = Guid.NewGuid(),
        Revision = Guid.NewGuid(),
        Name = "Fixture",
        Endpoint = "https://mcp.example.test/mcp",
        Enabled = true
    };
}
