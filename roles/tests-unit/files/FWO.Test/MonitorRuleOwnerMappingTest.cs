using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Config.Api.Data;
using FWO.Data.Enums;
using FWO.Services;
using FWO.Ui.Pages.Monitoring;
using FWO.Ui.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text.Json;
using System.Threading.Tasks;

namespace FWO.Test
{
    [TestFixture]
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    public class MonitorRuleOwnerMappingTest
    {
        [Test]
        public void EmptyHistory_ShowsNoHistory()
        {
            using PageSetup setup = Render(new HistoryApiConnection());

            Assert.Multiple(() =>
            {
                Assert.That(setup.Page.Markup, Does.Contain(RuleOwnerMappingRunHandler.kNoHistoryText));
                Assert.That(setup.Page.Markup, Does.Not.Contain("rule_owner_runs_with_findings"));
            });
        }

        [TestCase(true)]
        [TestCase(false)]
        public void UnreadableHistory_ShowsCause(bool fetchFails)
        {
            HistoryApiConnection api = new() { ThrowOnRead = fetchFails, StoredValue = fetchFails ? null : "not json" };
            using PageSetup setup = Render(api);

            Assert.That(setup.Page.Markup, Does.Contain(fetchFails
                ? RuleOwnerMappingRunHandler.kUnfetchedHistoryText
                : RuleOwnerMappingRunHandler.kUndecodedHistoryText));
        }

        [Test]
        public void CleanRun_ShowsCurrentStateWithoutFindings()
        {
            HistoryApiConnection api = new()
            {
                History = new RuleOwnerMappingRunHistoryData
                {
                    LastRunWithoutFindings = NewRun(1)
                }
            };
            using PageSetup setup = Render(api);

            Assert.Multiple(() =>
            {
                Assert.That(setup.Page.Markup, Does.Contain("rule_owner_current_InSync"));
                Assert.That(setup.Page.Markup, Does.Contain("rule_owner_last_clean_run"));
                Assert.That(setup.Page.Markup, Does.Contain("U7553"));
            });
        }

        [Test]
        public async Task FindingRuns_ShowDetailsAndAllowNavigation()
        {
            RuleOwnerMappingRun newest = NewRun(2);
            newest.AddedCount = 1;
            newest.RemovedCount = 1;
            newest.Added.Add(new RuleOwnerPair { RuleId = 12, OwnerId = 3, RuleMetadataId = 5 });
            newest.Removed.Add(new RuleOwnerPair { RuleId = 13, OwnerId = 4, Created = 1 });
            newest.PairListsTruncated = true;
            newest.DroppedChangeRecordedAt = DateTime.UtcNow;
            newest.PendingImportsBefore.Add(7);
            newest.Changes.Add(new RuleOwnerMappingChange { Setting = RuleOwnerMappingChangeSetting.kSource, From = "old", To = "new" });
            newest.Changes.Add(new RuleOwnerMappingChange { Setting = RuleOwnerMappingChangeSetting.kMarker, From = "a", To = "b" });
            newest.Changes.Add(new RuleOwnerMappingChange { Setting = RuleOwnerMappingChangeSetting.kCustomFieldKeys, From = "a", To = "b" });
            newest.Changes.Add(new RuleOwnerMappingChange { Setting = RuleOwnerMappingChangeSetting.kOwnerData, From = "a", To = "b" });
            RuleOwnerMappingRun older = NewRun(1);
            older.TriggeredByChange = true;
            HistoryApiConnection api = new()
            {
                History = new RuleOwnerMappingRunHistoryData
                {
                    RunsWithFindings = [newest, older]
                }
            };
            using PageSetup setup = Render(api);

            Assert.Multiple(() =>
            {
                Assert.That(setup.Page.Markup, Does.Contain("rule_owner_runs_with_findings"));
                Assert.That(setup.Page.Markup, Does.Contain("U7552"));
                Assert.That(setup.Page.Markup, Does.Contain("U7556"));
                Assert.That(setup.Page.Markup, Does.Contain("rule_owner_applied_changes"));
                Assert.That(setup.Page.Markup, Does.Contain("12"));
            });

            await setup.Page.FindAll(".btn-group button")[1].ClickAsync();
            Assert.That(setup.Page.Markup, Does.Contain("U7555"));
            await setup.Page.FindAll(".btn-group button")[0].ClickAsync();
            Assert.That(setup.Page.Markup, Does.Contain("U7552"));
        }

        [Test]
        public void SourceSwitchWithoutPairs_ShowsCountsExplanation()
        {
            RuleOwnerMappingRun run = NewRun(3);
            run.AddedCount = 2;
            run.MappingCount = 0;
            HistoryApiConnection api = new() { History = new RuleOwnerMappingRunHistoryData { RunsWithFindings = [run] } };
            using PageSetup setup = Render(api);

            Assert.That(setup.Page.Markup, Does.Contain("U7554"));
        }

        private static RuleOwnerMappingRun NewRun(long controlId) => new()
        {
            ControlId = controlId,
            RunTime = DateTime.UtcNow.AddMinutes(controlId),
            MappingSource = "name",
            MappingCount = 1,
            DiffMeaningful = true
        };

        private static PageSetup Render(HistoryApiConnection api)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new MonitoringTestAuthStateProvider(Roles.Admin));
            context.Services.AddSingleton<ApiConnection>(api);
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());
            IRenderedComponent<CascadingAuthenticationState> root = context.Render<CascadingAuthenticationState>(parameters =>
                parameters.AddChildContent<MonitorRuleOwnerMapping>());
            return new PageSetup(context, root.FindComponent<MonitorRuleOwnerMapping>());
        }

        private sealed record PageSetup(BunitContext Context, IRenderedComponent<MonitorRuleOwnerMapping> Page) : IDisposable
        {
            public void Dispose() => Context.Dispose();
        }

        private sealed class HistoryApiConnection : SimulatedApiConnection
        {
            public RuleOwnerMappingRunHistoryData? History { get; set; }
            public string? StoredValue { get; set; }
            public bool ThrowOnRead { get; set; }

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null,
                QueryChunkingOptions? chunkingOptions = null)
            {
                if (query != ConfigQueries.getConfigItemByKey)
                {
                    throw new NotImplementedException(query);
                }
                if (ThrowOnRead)
                {
                    throw new InvalidOperationException("read failed");
                }
                string? value = History == null ? StoredValue : JsonSerializer.Serialize(History);
                List<ConfigItem> items = value == null ? [] : [new ConfigItem { Value = value }];
                return Task.FromResult((T)(object)items);
            }
        }
    }
}
