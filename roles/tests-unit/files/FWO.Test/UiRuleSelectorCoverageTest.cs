using System.Reflection;
using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Config.Api;
using FWO.Data;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class UiRuleSelectorCoverageTest
    {
        [Test]
        public async Task EditableSelectorLoadsRulesAndRejectsDuplicateAdds()
        {
            SelectorApi api = new();
            await using BunitContext context = CreateContext(api, out List<string> messages);
            List<Rule> pending = [];
            IRenderedComponent<RuleSelector> selector = RenderSelector(context, pending);

            selector.WaitForElement("#addRule");
            selector.Find("#addRule").Click();
            Assert.That(pending, Has.Count.EqualTo(1));
            selector.Find("#addRule").Click();
            Assert.That(pending, Has.Count.EqualTo(1));
            Assert.That(messages, Is.Not.Empty);
            Assert.That(api.Queries, Does.Contain(DeviceQueries.getManagementsWithRulebases));
            Assert.That(api.Queries, Does.Contain(ReportQueries.getRelevantImportIdsAtTime));
            Assert.That(api.Queries, Does.Contain(RuleQueries.getRuleUidsOfRulebase));
        }

        [Test]
        public async Task ManagementAndRulebaseChangesHandleEmptyResultsAndErrors()
        {
            SelectorApi api = new();
            await using BunitContext context = CreateContext(api, out List<string> messages);
            IRenderedComponent<RuleSelector> selector = RenderSelector(context, []);
            selector.WaitForElement("#addRule");
            MethodInfo managementChanged = GetMethod("ManagementChanged");
            MethodInfo rulebaseChanged = GetMethod("RulebaseChanged");

            Management empty = new() { Id = 2, Name = "empty", Rulebases = [] };
            await selector.InvokeAsync(() => (Task)managementChanged.Invoke(selector.Instance, [empty])!);
            api.ReturnImports = false;
            int ruleQueries = api.Queries.Count(query => query == RuleQueries.getRuleUidsOfRulebase);
            await selector.InvokeAsync(() => (Task)rulebaseChanged.Invoke(selector.Instance, [api.Rulebase])!);
            Assert.That(api.Queries.Count(query => query == RuleQueries.getRuleUidsOfRulebase), Is.EqualTo(ruleQueries));

            api.ThrowOnRules = true;
            api.ReturnImports = true;
            await selector.InvokeAsync(() => (Task)rulebaseChanged.Invoke(selector.Instance, [api.Rulebase])!);
            await selector.InvokeAsync(() => (Task)managementChanged.Invoke(selector.Instance, [null])!);
            Assert.That(messages, Has.Count.GreaterThanOrEqualTo(2));
        }

        [Test]
        public async Task FailingManagementQueryReportsFetchError()
        {
            SelectorApi api = new() { ThrowOnManagements = true };
            await using BunitContext context = CreateContext(api, out List<string> messages);
            IRenderedComponent<RuleSelector> selector = RenderSelector(context, []);

            selector.WaitForAssertion(() => Assert.That(messages, Is.Not.Empty));
            Assert.That(selector.FindAll("#addRule"), Is.Empty);
        }

        private static MethodInfo GetMethod(string name)
        {
            return typeof(RuleSelector).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(nameof(RuleSelector), name);
        }

        private static BunitContext CreateContext(ApiConnection api, out List<string> messages)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());
            context.Services.AddSingleton(api);
            context.Services.AddSingleton(new DomEventService());
            messages = [];
            context.Services.AddSingleton(messages);
            return context;
        }

        private static IRenderedComponent<RuleSelector> RenderSelector(BunitContext context, List<Rule> pending)
        {
            List<string> messages = context.Services.GetRequiredService<List<string>>();
            Action<Exception?, string, string, bool> display = (_, title, message, _) => messages.Add($"{title}: {message}");
            return context.Render<CascadingValue<Action<Exception?, string, string, bool>>>(parameters => parameters
                .Add(p => p.Value, display)
                .AddChildContent<RuleSelector>(child => child.Add(p => p.RulesToAdd, pending)))
                .FindComponent<RuleSelector>();
        }

        private sealed class SelectorApi : SimulatedApiConnection
        {
            public Rulebase Rulebase { get; } = new() { Id = 11, Name = "rulebase" };
            public List<string> Queries { get; } = [];
            public bool ReturnImports { get; set; } = true;
            public bool ThrowOnManagements { get; set; }
            public bool ThrowOnRules { get; set; }

            public override Task<T> SendQueryAsync<T>(string query, object? variables = null,
                string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                Queries.Add(query);
                if (query == DeviceQueries.getManagementsWithRulebases)
                {
                    if (ThrowOnManagements)
                        throw new InvalidOperationException("management query failed");
                    List<Management> managements = [new() { Id = 1, Name = "management", Rulebases = [Rulebase] }];
                    return Task.FromResult((T)(object)managements);
                }
                if (query == ReportQueries.getRelevantImportIdsAtTime)
                {
                    List<Management> imports = ReturnImports ? [new() { Id = 1 }] : [];
                    return Task.FromResult((T)(object)imports);
                }
                if (query == RuleQueries.getRuleUidsOfRulebase)
                {
                    if (ThrowOnRules)
                        throw new InvalidOperationException("rule query failed");
                    List<Rule> rules = [new() { Id = 17, MgmtId = 1, RulebaseId = 11, Uid = "uid-17", Name = "rule" }];
                    return Task.FromResult((T)(object)rules);
                }
                throw new NotImplementedException(query);
            }
        }
    }
}
