using FWO.Api.Client;
using FWO.Config.Api.Data;
using FWO.Data.Enums;
using FWO.Middleware.Server;
using FWO.Middleware.Server.Services;
using NSubstitute;
using NUnit.Framework;
using System.Reflection;

namespace FWO.Test
{
    [TestFixture]
    public class TokenLifetimeProviderTest
    {
        [Test]
        public void GetAnonymousTokenLifetime_ReturnsShortBootstrapLifetime()
        {
            TokenLifetimeProvider provider = new();

            Assert.That(provider.GetAnonymousTokenLifetime(), Is.EqualTo(TimeSpan.FromMinutes(15)));
        }

        [Test]
        public void GetInternalServiceTokenLifetime_ReturnsShortServiceLifetime()
        {
            TokenLifetimeProvider provider = new();

            Assert.That(provider.GetInternalServiceTokenLifetime(), Is.EqualTo(TimeSpan.FromMinutes(60)));
        }

        [Test]
        public async Task GetUserAccessTokenLifetimeAsync_WhenDatabaseReturnsValue_ConvertsHoursToTimeSpan()
        {
            ApiConnection apiConnection = Substitute.For<ApiConnection>();
            apiConnection.SendQueryAsync<List<ConfExpirationTime>>(Arg.Any<string>(), Arg.Any<object?>(), Arg.Any<string?>())
                .Returns([new() { ExpirationValue = 4 }]);
            apiConnection.SendQueryAsync<List<ConfigItem>>(Arg.Any<string>(), Arg.Any<object?>(), Arg.Any<string?>())
                .Returns([new() { Value = "Hours" }]);
            TokenLifetimeProvider provider = new();

            TimeSpan accessLifetime = await provider.GetUserAccessTokenLifetimeAsync(apiConnection);

            Assert.That(accessLifetime, Is.EqualTo(TimeSpan.FromHours(4)));
        }

        [Test]
        public async Task GetUserAccessTokenLifetimeAsync_WhenConfiguredInMinutes_ConvertsMinutesToTimeSpan()
        {
            ApiConnection apiConnection = Substitute.For<ApiConnection>();
            apiConnection.SendQueryAsync<List<ConfExpirationTime>>(Arg.Any<string>(), Arg.Any<object?>(), Arg.Any<string?>())
                .Returns([new() { ExpirationValue = 30 }]);
            apiConnection.SendQueryAsync<List<ConfigItem>>(Arg.Any<string>(), Arg.Any<object?>(), Arg.Any<string?>())
                .Returns([new() { Value = "Minutes" }]);
            TokenLifetimeProvider provider = new();

            TimeSpan accessLifetime = await provider.GetUserAccessTokenLifetimeAsync(apiConnection);

            Assert.That(accessLifetime, Is.EqualTo(TimeSpan.FromMinutes(30)));
        }

        [Test]
        public async Task GetRefreshTokenLifetimeAsync_WhenConfiguredInDays_ConvertsDaysToTimeSpan()
        {
            ApiConnection apiConnection = Substitute.For<ApiConnection>();
            apiConnection.SendQueryAsync<List<ConfExpirationTime>>(Arg.Any<string>(), Arg.Any<object?>(), Arg.Any<string?>())
                .Returns([new() { ExpirationValue = 2 }]);
            apiConnection.SendQueryAsync<List<ConfigItem>>(Arg.Any<string>(), Arg.Any<object?>(), Arg.Any<string?>())
                .Returns([new() { Value = "Days" }]);

            TimeSpan refreshLifetime = await new TokenLifetimeProvider().GetRefreshTokenLifetimeAsync(apiConnection);

            Assert.That(refreshLifetime, Is.EqualTo(TimeSpan.FromDays(2)));
        }

        [Test]
        public async Task TokenLifetime_ClampsNonPositiveValuesAndUsesHourFallbackForUnknownUnits()
        {
            ApiConnection apiConnection = Substitute.For<ApiConnection>();
            apiConnection.SendQueryAsync<List<ConfExpirationTime>>(Arg.Any<string>(), Arg.Any<object?>(), Arg.Any<string?>())
                .Returns([new() { ExpirationValue = 0 }]);
            apiConnection.SendQueryAsync<List<ConfigItem>>(Arg.Any<string>(), Arg.Any<object?>(), Arg.Any<string?>())
                .Returns([new() { Value = "Minutes" }]);

            TimeSpan lifetime = await new TokenLifetimeProvider().GetRefreshTokenLifetimeAsync(apiConnection);
            MethodInfo conversion = typeof(TokenLifetimeProvider).GetMethod("ConvertToTimeSpan", BindingFlags.NonPublic | BindingFlags.Static)!;
            TimeSpan fallback = (TimeSpan)conversion.Invoke(null, [1, (TokenLifetimeUnit)999])!;

            Assert.Multiple(() =>
            {
                Assert.That(lifetime, Is.EqualTo(TimeSpan.FromMinutes(1)));
                Assert.That(fallback, Is.EqualTo(TimeSpan.FromHours(1)));
            });
        }

        [TestCase(3, "Days", 72)]
        [TestCase(4, "Hours", 12)]
        public async Task GetSessionMaxLifetimeAsync_IsNeverShorterThanTheRefreshTokenLifetime(int configuredValue, string configuredUnit, int expectedHours)
        {
            ApiConnection apiConnection = Substitute.For<ApiConnection>();
            apiConnection.SendQueryAsync<List<ConfExpirationTime>>(Arg.Any<string>(), Arg.Any<object?>(), Arg.Any<string?>())
                .Returns([new() { ExpirationValue = configuredValue }]);
            apiConnection.SendQueryAsync<List<ConfigItem>>(Arg.Any<string>(), Arg.Any<object?>(), Arg.Any<string?>())
                .Returns([new() { Value = configuredUnit }]);
            TokenLifetimeProvider provider = new TwelveHourRefreshLifetimeProvider();

            TimeSpan sessionLifetime = await provider.GetSessionMaxLifetimeAsync(apiConnection);

            Assert.That(sessionLifetime, Is.EqualTo(TimeSpan.FromHours(expectedHours)));
        }

        private sealed class TwelveHourRefreshLifetimeProvider : TokenLifetimeProvider
        {
            public override Task<TimeSpan> GetRefreshTokenLifetimeAsync(ApiConnection apiConnection)
            {
                return Task.FromResult(TimeSpan.FromHours(12));
            }
        }
    }
}
