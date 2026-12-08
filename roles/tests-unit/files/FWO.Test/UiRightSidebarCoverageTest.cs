using System.Reflection;
using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Report;
using FWO.Report;
using FWO.Report.Filter;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class UiRightSidebarCoverageTest
    {
        [Test]
        public async Task AllTabFetchesEachObjectCategoryAndCopiesDetailsIntoTheShownManagement()
        {
            await using BunitContext context = CreateContext(new UiRsbTestApiConn(), out _);
            IRenderedComponent<RightSidebar> sidebar = RenderSidebar(context, null, ReportType.Rules, true);
            ManagementReport management = GetField<List<ManagementReport>>(sidebar.Instance, "managementsAllObjects").Single();
            int updates = 0;

            foreach (ObjCategory category in new[] { ObjCategory.all, ObjCategory.nobj, ObjCategory.nsrv, ObjCategory.user })
            {
                await sidebar.InvokeAsync(() => sidebar.Instance.FetchContent(RsbTab.all, category, () =>
                {
                    updates++;
                    return Task.CompletedTask;
                }, management.Id));
            }

            Assert.Multiple(() =>
            {
                Assert.That(updates, Is.GreaterThanOrEqualTo(4));
                Assert.That(management.Detailed, Is.All.True);
                Assert.That(management.Objects, Has.Length.GreaterThanOrEqualTo(2));
                Assert.That(management.Services, Has.Length.GreaterThanOrEqualTo(2));
                Assert.That(management.Users, Has.Length.GreaterThanOrEqualTo(2));
                Assert.That(management.ReportObjects, Has.Length.GreaterThanOrEqualTo(2));
                Assert.That(management.ReportServices, Has.Length.GreaterThanOrEqualTo(2));
                Assert.That(management.ReportUsers, Has.Length.GreaterThanOrEqualTo(2));
            });
        }

        [Test]
        public async Task MissingManagementAndUnknownTabLeaveTheSidebarUnchanged()
        {
            await using BunitContext context = CreateContext(new UiRsbTestApiConn(), out _);
            IRenderedComponent<RightSidebar> sidebar = RenderSidebar(context, null, ReportType.Rules, true);
            int changes = 0;
            Func<Task> changed = () => { changes++; return Task.CompletedTask; };

            await sidebar.InvokeAsync(() => sidebar.Instance.FetchContent(RsbTab.all, ObjCategory.nobj, changed, 999));
            await sidebar.InvokeAsync(() => sidebar.Instance.FetchContent((RsbTab)999, ObjCategory.nobj, changed));
            await sidebar.InvokeAsync(() => sidebar.Instance.FetchContent(RsbTab.rule, ObjCategory.all, changed, 999));

            Assert.That(changes, Is.Zero);
        }

        [Test]
        public async Task ReportObjectFetchWarnsWhenTheReportStopsEarly()
        {
            WarningReport report = new();
            await using BunitContext context = CreateContext(new UiRsbTestApiConn(), out List<string> messages);
            IRenderedComponent<RightSidebar> sidebar = RenderSidebar(context, report, ReportType.Rules, false);

            await sidebar.InvokeAsync(() => sidebar.Instance.FetchContent(RsbTab.report, ObjCategory.all, () => Task.CompletedTask, 1));

            Assert.That(messages, Has.Some.Contains("object_fetch_warning"));
        }

        [Test]
        public async Task FetchErrorsAreDisplayedAndTheFailedReportCategoryCanBeRetried()
        {
            FailingReport report = new();
            await using BunitContext context = CreateContext(new UiRsbTestApiConn(), out List<string> messages);
            IRenderedComponent<RightSidebar> sidebar = RenderSidebar(context, report, ReportType.Rules, false);
            ManagementReport shown = GetField<List<ManagementReport>>(sidebar.Instance, "managementsReportObjects").Single();

            await sidebar.InvokeAsync(() => sidebar.Instance.FetchContent(RsbTab.report, ObjCategory.nobj, () => Task.CompletedTask, 1));
            Assert.That(shown.Detailed[0], Is.False);

            await sidebar.InvokeAsync(() => sidebar.Instance.FetchContent(RsbTab.report, ObjCategory.nobj, () => Task.CompletedTask, 1));
            Assert.That(report.Calls, Is.EqualTo(2));
            Assert.That(messages, Is.Not.Empty);
        }

        [Test]
        public async Task ApiErrorsAndNullResultsProduceMessages()
        {
            ErrorSidebarApi api = new();
            await using BunitContext context = CreateContext(api, out List<string> messages);
            IRenderedComponent<RightSidebar> sidebar = RenderSidebar(context, null, ReportType.Rules, true);
            api.ResultMode = 1;

            await sidebar.InvokeAsync(() => sidebar.Instance.FetchContent(RsbTab.all, ObjCategory.nobj, () => Task.CompletedTask, 1));
            Assert.That(messages, Has.Some.Contains("api failure"));

            api.ResultMode = 2;
            await sidebar.InvokeAsync(() => sidebar.Instance.FetchContent(RsbTab.all, ObjCategory.nobj, () => Task.CompletedTask, 1));
            Assert.That(messages, Has.Some.Contains("Unclassified error"));
        }

        [Test]
        public async Task ReportTabCopiesEachObjectCategoryAndRuleTabSkipsAlreadyDetailedRules()
        {
            SimulatedReport report = SimulatedReport.DetailedReport();
            await using BunitContext context = CreateContext(new UiRsbTestApiConn(), out _);
            IRenderedComponent<RightSidebar> sidebar = RenderSidebar(context, report, ReportType.Rules, false);
            ManagementReport shown = GetField<List<ManagementReport>>(sidebar.Instance, "managementsReportObjects").Single();

            foreach (ObjCategory category in new[] { ObjCategory.all, ObjCategory.nobj, ObjCategory.nsrv, ObjCategory.user })
                await sidebar.InvokeAsync(() => sidebar.Instance.FetchContent(RsbTab.report, category, () => Task.CompletedTask, shown.Id));

            Assert.Multiple(() =>
            {
                Assert.That(shown.ReportObjects, Is.Not.Empty);
                Assert.That(shown.ReportServices, Is.Not.Empty);
                Assert.That(shown.ReportUsers, Is.Not.Empty);
            });

            Rule detailed = new() { Id = 72, Detailed = true };
            GetField<List<Rule>>(sidebar.Instance, "selectedRulesDetailed").Add(detailed);
            await sidebar.InvokeAsync(() => sidebar.Instance.FetchContent(RsbTab.rule, ObjCategory.all, () => Task.CompletedTask, detailed.Id));
            Assert.That(detailed.Detailed, Is.True);
        }

        [Test]
        public async Task FixedReportTimeAndAggregateStatisticsAreRecognized()
        {
            await using BunitContext context = CreateContext(new UiRsbTestApiConn(), out _);
            TimeFilter fixedTime = new() { IsShortcut = false, ReportTime = new DateTime(2026, 2, 3) };
            IRenderedComponent<RightSidebar> sidebar = context.Render<RightSidebar>(parameters => parameters
                .Add(p => p.SelectedReportType, ReportType.Rules)
                .Add(p => p.AllTabVisible, false)
                .Add(p => p.LSBTime, fixedTime));
            MethodInfo reportData = GetMethod("HasReportTabData");
            ManagementReport management = new();
            management.RuleStatistics.ObjectAggregate.ObjectCount = 1;

            Assert.That(reportData.Invoke(null, [management]), Is.True);
            Assert.That(GetField<string>(sidebar.Instance, "rsbTimeStart"), Does.StartWith("2026-02-03"));
        }

        [Test]
        public async Task ImportAndObjectFetchFailuresAreReportedAndLimitedFetchesWarn()
        {
            ErrorSidebarApi api = new();
            await using BunitContext context = CreateContext(api, out List<string> messages);
            IRenderedComponent<RightSidebar> sidebar = RenderSidebar(context, null, ReportType.Rules, true);
            api.ResultMode = 4;
            MethodInfo getImports = GetMethod("GetImportIds");
            Dictionary<int, long> importIds = await sidebar.InvokeAsync(() =>
                (Task<Dictionary<int, long>>)getImports.Invoke(sidebar.Instance, ["2026-02-03"])!);
            Assert.That(importIds, Is.Empty);

            api.ResultMode = 3;
            MethodInfo reset = GetMethod("ResetAllTabMgts");
            await sidebar.InvokeAsync(() => (Task)reset.Invoke(sidebar.Instance, null)!);
            await sidebar.InvokeAsync(() => sidebar.Instance.FetchContent(RsbTab.all, ObjCategory.nobj, () => Task.CompletedTask, 1));
            Assert.That(messages, Is.Not.Empty);

            api.ResultMode = 0;
            context.Services.GetRequiredService<UserConfig>().MaxInitialFetchesRightSidebar = 0;
            await sidebar.InvokeAsync(() => sidebar.Instance.FetchContent(RsbTab.all, ObjCategory.nobj, () => Task.CompletedTask, 1));
            Assert.That(messages, Has.Some.Contains("object_fetch_warning"));
        }

        [Test]
        public async Task VarianceOwnerObjectsArePreparedForTheUsedObjectsTab()
        {
            SimulatedReport report = SimulatedReport.DetailedReport(ReportType.VarianceAnalysis);
            report.ReportData.OwnerData.Add(new OwnerConnectionReport { Name = "owner objects" });
            await using BunitContext context = CreateContext(new UiRsbTestApiConn(), out _);
            IRenderedComponent<RightSidebar> sidebar = RenderSidebar(context, report, ReportType.VarianceAnalysis, false);
            MethodInfo prepare = GetMethod("PrepareObjects");
            List<OwnerConnectionReport> prepared = (List<OwnerConnectionReport>)prepare.Invoke(sidebar.Instance,
                [report.ReportData.OwnerData])!;

            Assert.That(prepared, Has.Count.EqualTo(1));
            Assert.That(prepared, Is.Not.SameAs(report.ReportData.OwnerData));
        }

        private static BunitContext CreateContext(ApiConnection api, out List<string> messages)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            DomEventService domEvents = new();
            domEvents.InvokeNavbarHeightChanged(0);
            context.Services.AddSingleton(domEvents);
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());
            context.Services.AddSingleton(api);
            context.Services.AddLocalization();
            messages = [];
            context.Services.AddSingleton(messages);
            return context;
        }

        private static IRenderedComponent<RightSidebar> RenderSidebar(BunitContext context, ReportBase? report, ReportType type,
            bool allTabVisible)
        {
            List<string> messages = context.Services.GetRequiredService<List<string>>();
            Action<Exception?, string, string, bool> display = (_, title, message, _) => messages.Add($"{title}: {message}");
            return context.Render<CascadingValue<Action<Exception?, string, string, bool>>>(parameters => parameters
                .Add(p => p.Value, display)
                .AddChildContent<RightSidebar>(child => child
                    .Add(p => p.CurrentReport, report)
                    .Add(p => p.SelectedReportType, type)
                    .Add(p => p.AllTabVisible, allTabVisible)))
                .FindComponent<RightSidebar>();
        }

        private static T GetField<T>(RightSidebar sidebar, string name)
        {
            FieldInfo field = typeof(RightSidebar).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingFieldException(nameof(RightSidebar), name);
            return (T)field.GetValue(sidebar)!;
        }

        private static MethodInfo GetMethod(string name)
        {
            return typeof(RightSidebar).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
                ?? throw new MissingMethodException(nameof(RightSidebar), name);
        }

        private sealed class WarningReport : SimulatedReport
        {
            public WarningReport() : base(new DynGraphqlQuery(""), new SimulatedUserConfig(), ReportType.Rules)
            {
                ReportData = DetailedReport().ReportData;
            }

            public override Task<bool> GetObjectsForManagementInReport(Dictionary<string, object> variables, ObjCategory objects,
                int maxFetchCycles, ApiConnection connection, Func<ReportData, Task> callback)
            {
                return Task.FromResult(false);
            }
        }

        private sealed class FailingReport : SimulatedReport
        {
            public int Calls { get; private set; }

            public FailingReport() : base(new DynGraphqlQuery(""), new SimulatedUserConfig(), ReportType.Rules)
            {
                ReportData = DetailedReport().ReportData;
            }

            public override Task<bool> GetObjectsForManagementInReport(Dictionary<string, object> variables, ObjCategory objects,
                int maxFetchCycles, ApiConnection connection, Func<ReportData, Task> callback)
            {
                Calls++;
                throw new InvalidOperationException("failed object fetch");
            }
        }

        private sealed class ErrorSidebarApi : UiRsbTestApiConn
        {
            public int ResultMode { get; set; }

            public override Task<ApiResponse<T>> SendQuerySafeAsync<T>(string query, object? variables = null,
                string? operationName = null)
            {
                if (ResultMode == 1 && query != ReportQueries.getRelevantImportIdsAtTime)
                    return Task.FromResult(new ApiResponse<T>("api failure"));
                if (ResultMode == 2 && query != ReportQueries.getRelevantImportIdsAtTime)
                    return Task.FromResult(new ApiResponse<T>(default(T)!));
                if (ResultMode == 3)
                    throw new InvalidOperationException("query failed");
                if (ResultMode == 4 && query == ReportQueries.getRelevantImportIdsAtTime)
                    return Task.FromResult(new ApiResponse<T>("import failure"));
                return base.SendQuerySafeAsync<T>(query, variables, operationName);
            }
        }
    }
}
