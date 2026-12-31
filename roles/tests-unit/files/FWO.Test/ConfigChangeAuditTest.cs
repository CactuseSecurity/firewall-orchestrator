using System.Reflection;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Config.Api;
using FWO.Config.Api.Data;
using FWO.Data;
using FWO.Test.Helpers;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    [NonParallelizable] // the log is captured by redirecting the process global console output
    internal class ConfigChangeAuditTest
    {
        private const string kWelcomeMessageKey = "welcomeMessage";
        private const string kEmailPasswordKey = "emailPassword";

        [Test]
        public void BuildText_ListsOldAndNewValueOfEveryChange()
        {
            List<ConfigChangeAuditEntry> entries =
            [
                new("importSleepTime", "40", "60", false),
                new(kWelcomeMessageKey, "old", "new", false)
            ];

            string text = ConfigChangeAudit.BuildText(entries);

            Assert.That(text, Is.EqualTo("Changed 2 setting(s): importSleepTime: \"40\" -> \"60\"; welcomeMessage: \"old\" -> \"new\""));
        }

        [Test]
        public void BuildText_HidesValuesOfSensitiveSettings()
        {
            List<ConfigChangeAuditEntry> entries = [new(kEmailPasswordKey, "old-secret", "new-secret", true)];

            string text = ConfigChangeAudit.BuildText(entries);

            Assert.Multiple(() =>
            {
                Assert.That(text, Does.Contain($"{kEmailPasswordKey}: {ConfigChangeAudit.kHiddenValue}"));
                Assert.That(text, Does.Not.Contain("secret"));
            });
        }

        [Test]
        public void FormatValue_KeepsLogEntryOnOneLine()
        {
            string formatted = ConfigChangeAudit.FormatValue("first line\r\nsecond\tline");

            Assert.That(formatted, Is.EqualTo("\"first line  second line\""));
        }

        [Test]
        public void FormatValue_ShortensLongValues()
        {
            string longValue = new('x', ConfigChangeAudit.kMaxValueLength + 50);

            string formatted = ConfigChangeAudit.FormatValue(longValue);

            Assert.That(formatted, Is.EqualTo($"\"{new string('x', ConfigChangeAudit.kMaxValueLength)}...\""));
        }

        [Test]
        public void FormatValue_KeepsValueOfMaximumLength()
        {
            string value = new('x', ConfigChangeAudit.kMaxValueLength);

            Assert.That(ConfigChangeAudit.FormatValue(value), Is.EqualTo($"\"{value}\""));
        }

        [Test]
        public void Write_WritesNothingWithoutChanges()
        {
            string log = ConsoleOutput.CaptureAsync(() =>
            {
                ConfigChangeAudit.Write([]);
                return Task.CompletedTask;
            }).GetAwaiter().GetResult();

            Assert.That(log, Does.Not.Contain(ConfigChangeAudit.kAuditTitle));
        }

        [Test]
        public async Task WriteToDatabase_AuditsChangedGlobalSettings()
        {
            SimulatedGlobalConfig globalConfig = new() { WelcomeMessage = "old", ImportSleepTime = 40 };
            ConfigData editableConfig = await globalConfig.GetEditableConfig();
            editableConfig.WelcomeMessage = "new";
            using ConfigUpsertApiConnection apiConnection = new();

            string log = await ConsoleOutput.CaptureAsync(() => globalConfig.WriteToDatabase(editableConfig, apiConnection));

            Assert.Multiple(() =>
            {
                Assert.That(log, Does.Contain($"Audit - {ConfigChangeAudit.kAuditTitle}"));
                Assert.That(log, Does.Contain("Changed 1 setting(s): welcomeMessage: \"old\" -> \"new\""));
                Assert.That(log, Does.Not.Contain("importSleepTime"));
            });
        }

        [Test]
        public async Task WriteToDatabase_NamesTheActingUser()
        {
            SimulatedGlobalConfig globalConfig = new() { WelcomeMessage = "old" };
            ConfigData editableConfig = await globalConfig.GetEditableConfig();
            editableConfig.WelcomeMessage = "new";
            UiUser actingUser = new() { DbId = 7, Name = "jdoe", Dn = "uid=jdoe,ou=users,dc=fworch,dc=internal", Firstname = "Jane", Lastname = "Doe" };
            using ConfigUpsertApiConnection apiConnection = new();

            string log = await ConsoleOutput.CaptureAsync(() => globalConfig.WriteToDatabase(editableConfig, apiConnection, actingUser: actingUser));

            Assert.Multiple(() =>
            {
                Assert.That(log, Does.Contain("welcomeMessage: \"old\" -> \"new\" by User: jdoe (DN: uid=jdoe,ou=users,dc=fworch,dc=internal)"));
                Assert.That(log, Does.Not.Contain("Jane"));
            });
        }

        [Test]
        public async Task WriteToDatabase_HidesSensitiveGlobalSettings()
        {
            SimulatedGlobalConfig globalConfig = new() { EmailPassword = "old-encrypted-password" };
            ConfigData editableConfig = await globalConfig.GetEditableConfig();
            editableConfig.EmailPassword = "new-encrypted-password";
            editableConfig.ImportAppDataScriptArgs = "--token app-args-secret";
            editableConfig.ImportLogDataScriptArgs = "--token log-args-secret";
            editableConfig.AiCustomHeaders = "[{\"name\":\"X-Api-Key\",\"value\":\"header-secret\"}]";
            using ConfigUpsertApiConnection apiConnection = new();

            string log = await ConsoleOutput.CaptureAsync(() => globalConfig.WriteToDatabase(editableConfig, apiConnection));

            Assert.Multiple(() =>
            {
                Assert.That(log, Does.Contain($"{kEmailPasswordKey}: {ConfigChangeAudit.kHiddenValue}"));
                Assert.That(log, Does.Contain($"aiCustomHeaders: {ConfigChangeAudit.kHiddenValue}"));
                Assert.That(log, Does.Not.Contain("encrypted-password"));
                Assert.That(log, Does.Not.Contain("header-secret"));
                Assert.That(log, Does.Contain($"importAppDataScriptArgs: {ConfigChangeAudit.kHiddenValue}"));
                Assert.That(log, Does.Contain($"importLogDataScriptArgs: {ConfigChangeAudit.kHiddenValue}"));
                Assert.That(log, Does.Not.Contain("args-secret"));
            });
        }

        [Test]
        public async Task WriteToDatabase_LogsOnlyTheHostOfAiUrls()
        {
            SimulatedGlobalConfig globalConfig = new() { AiEndpoint = "" };
            ConfigData editableConfig = await globalConfig.GetEditableConfig();
            editableConfig.AiEndpoint = "https://user:url-secret@ai.example:8443/url-secret/v1?key=url-secret";
            editableConfig.AiTokenUrl = "url-secret without host";
            using ConfigUpsertApiConnection apiConnection = new();

            string log = await ConsoleOutput.CaptureAsync(() => globalConfig.WriteToDatabase(editableConfig, apiConnection));

            Assert.Multiple(() =>
            {
                Assert.That(log, Does.Contain("aiEndpoint: \"\" -> \"https://ai.example:8443\" (path and query hidden)"));
                Assert.That(log, Does.Contain($"aiTokenUrl: \"\" -> {ConfigChangeAudit.kHiddenValue}"));
                Assert.That(log, Does.Not.Contain("url-secret"));
            });
        }

        [Test]
        public async Task WriteToDatabase_WritesNoAuditWithoutChanges()
        {
            SimulatedGlobalConfig globalConfig = new() { WelcomeMessage = "unchanged" };
            ConfigData editableConfig = await globalConfig.GetEditableConfig();
            using ConfigUpsertApiConnection apiConnection = new();

            string log = await ConsoleOutput.CaptureAsync(() => globalConfig.WriteToDatabase(editableConfig, apiConnection));

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.UpsertConfigCallCount, Is.Zero);
                Assert.That(log, Does.Not.Contain(ConfigChangeAudit.kAuditTitle));
            });
        }

        [Test]
        public async Task WriteToDatabase_DoesNotAuditPersonalSettings()
        {
            SimulatedGlobalConfig globalConfig = new();
            using ConfigUpsertApiConnection apiConnection = new();
            using UserConfig userConfig = new(globalConfig, apiConnection, new UiUser { DbId = 50, Language = "English" });
            ConfigData editableConfig = await userConfig.GetEditableConfig();
            editableConfig.ElementsPerFetch = userConfig.ElementsPerFetch + 1;

            string log = await ConsoleOutput.CaptureAsync(() => userConfig.WriteToDatabase(editableConfig, apiConnection));

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.UpsertConfigCallCount, Is.EqualTo(1));
                Assert.That(log, Does.Not.Contain(ConfigChangeAudit.kAuditTitle));
            });
        }

        [Test]
        [NonParallelizable] // the log is captured by redirecting the process global console output
        public async Task WriteToDatabase_WritesNoAuditIfTheWriteFails()
        {
            SimulatedGlobalConfig globalConfig = new() { WelcomeMessage = "old" };
            ConfigData editableConfig = globalConfig.GetEditableConfig().GetAwaiter().GetResult();
            editableConfig.WelcomeMessage = "new";
            using ConfigUpsertApiConnection apiConnection = new() { FailUpsert = true };
            string log = await ConsoleOutput.CaptureAsync(() =>
            {
                Assert.ThrowsAsync<InvalidOperationException>(() => globalConfig.WriteToDatabase(editableConfig, apiConnection));
                return Task.CompletedTask;
            });

            Assert.Multiple(() =>
            {
                Assert.That(log, Does.Not.Contain(ConfigChangeAudit.kAuditTitle));
                Assert.That(globalConfig.WelcomeMessage, Is.EqualTo("old"));
            });
        }

        [Test]
        public void SensitiveSettings_AreMarked()
        {
            Assert.Multiple(() =>
            {
                Assert.That(IsSensitive(nameof(ConfigData.EmailPassword)), Is.True);
                Assert.That(IsSensitive(nameof(ConfigData.AiCustomHeaders)), Is.True);
                Assert.That(IsSensitive(nameof(ConfigData.ImportAppDataScriptArgs)), Is.True);
                Assert.That(IsSensitive(nameof(ConfigData.ImportLogDataScriptArgs)), Is.True);
                Assert.That(IsSensitive(nameof(ConfigData.AiEndpoint)), Is.True);
                Assert.That(IsSensitive(nameof(ConfigData.AiTokenUrl)), Is.True);
                Assert.That(IsSensitive(nameof(ConfigData.WelcomeMessage)), Is.False);
            });
        }

        private static bool IsSensitive(string propertyName)
        {
            PropertyInfo property = typeof(ConfigData).GetProperty(propertyName) ?? throw new ArgumentException(propertyName);
            return property.GetCustomAttribute<SensitiveConfigDataAttribute>() != null;
        }

        /// <summary>
        /// Simulates the API for config reads (no stored items) and config upserts.
        /// </summary>
        private sealed class ConfigUpsertApiConnection : ApiConnection
        {
            public int UpsertConfigCallCount { get; private set; }
            public bool FailUpsert { get; init; }

            public override void SetAuthHeader(string jwt) { }
            public override void SetRole(string role) { }
            public override void SetBestRole(System.Security.Claims.ClaimsPrincipal user, List<string> targetRoleList) { }
            public override void SwitchBack() { }

            public override Task<ApiResponse<QueryResponseType>> SendQuerySafeAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null)
            {
                throw new NotImplementedException();
            }

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == ConfigQueries.getConfigItemsByUser)
                {
                    return Task.FromResult((QueryResponseType)(object)Array.Empty<ConfigItem>());
                }
                if (query == ConfigQueries.getCustomTextsPerLanguage)
                {
                    return Task.FromResult((QueryResponseType)(object)new List<UiText>());
                }
                if (query == ConfigQueries.upsertConfigItems)
                {
                    if (FailUpsert)
                    {
                        throw new InvalidOperationException("upsert failed");
                    }
                    UpsertConfigCallCount++;
                    return Task.FromResult(default(QueryResponseType)!);
                }
                throw new NotImplementedException();
            }

            public override GraphQlApiSubscription<SubscriptionResponseType> GetSubscription<SubscriptionResponseType>(Action<Exception> exceptionHandler, GraphQlApiSubscription<SubscriptionResponseType>.SubscriptionUpdate subscriptionUpdateHandler, string subscription, object? variables = null, string? operationName = null)
            {
                throw new NotImplementedException();
            }

            public override void DisposeSubscriptions<T>() { }
            protected override void DisposeResources(bool disposing) { }

            public override Task ReconnectSubscriptionsAsync(string jwt, CancellationToken ct)
            {
                throw new NotImplementedException();
            }
        }
    }
}
