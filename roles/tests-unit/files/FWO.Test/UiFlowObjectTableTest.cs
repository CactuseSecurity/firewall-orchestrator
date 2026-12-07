using BlazorTable;
using Bunit;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;

namespace FWO.Test
{
    [TestFixture]
    internal class UiFlowObjectTableTest
    {
        [Test]
        public void RendersSearchSummaryAndCanClearSearch()
        {
            using BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddBlazorTable();

            List<FlowNwObject> items =
            [
                new FlowNwObject
                {
                    Id = 1,
                    Name = "one",
                    IpStart = "192.0.2.10",
                    IpEnd = ""
                },
                new FlowNwObject
                {
                    Id = 2,
                    Name = "two",
                    IpStart = "198.51.100.10",
                    IpEnd = ""
                }
            ];

            string searchText = "";
            List<FlowNwObject> filteredItems = items;

            IRenderedComponent<FlowObjectTable<FlowNwObject>> cut = context.Render<FlowObjectTable<FlowNwObject>>(parameters => parameters
                .Add(p => p.FilteredItems, filteredItems)
                .Add(p => p.TotalCount, 2)
                .Add(p => p.PageSize, 25)
                .Add(p => p.SearchLabel, "Search")
                .Add(p => p.ClearSearchLabel, "Clear input")
                .Add(p => p.SearchText, searchText)
                .Add(p => p.SearchTextChanged, EventCallback.Factory.Create<string>(this, value =>
                {
                    searchText = value;
                    filteredItems = string.IsNullOrWhiteSpace(value)
                        ? items
                        : [.. items.Where(item => item.Name?.Contains(value, StringComparison.OrdinalIgnoreCase) == true)];
                }))
                .AddChildContent<Column<FlowNwObject>>(column => column
                    .Add(p => p.Title, "Id")
                    .Add(p => p.Field, (Expression<Func<FlowNwObject, object>>)(x => x.Id))
                    .Add(p => p.Sortable, true)
                    .Add(p => p.Filterable, true))
                .AddChildContent<Pager>(pager => pager
                    .Add(p => p.ShowPageNumber, true)
                    .Add(p => p.ShowTotalCount, true)));

            Assert.That(cut.Markup, Does.Contain("Search"));
            Assert.That(cut.Markup, Does.Not.Contain("2 / 2"));
            Assert.That(cut.FindAll("table"), Is.Empty);
            Assert.That(cut.Find("input").GetAttribute("value"), Is.EqualTo(""));

            cut.Find("input").Input("one");

            Assert.That(searchText, Is.EqualTo("one"));
            cut = context.Render<FlowObjectTable<FlowNwObject>>(parameters => parameters
                .Add(p => p.FilteredItems, filteredItems)
                .Add(p => p.TotalCount, 2)
                .Add(p => p.PageSize, 25)
                .Add(p => p.SearchLabel, "Search")
                .Add(p => p.ClearSearchLabel, "Clear input")
                .Add(p => p.SearchText, searchText)
                .Add(p => p.SearchTextChanged, EventCallback.Factory.Create<string>(this, value =>
                {
                    searchText = value;
                    filteredItems = string.IsNullOrWhiteSpace(value)
                        ? items
                        : [.. items.Where(item => item.Name?.Contains(value, StringComparison.OrdinalIgnoreCase) == true)];
                }))
                .AddChildContent<Column<FlowNwObject>>(column => column
                    .Add(p => p.Title, "Id")
                    .Add(p => p.Field, (Expression<Func<FlowNwObject, object>>)(x => x.Id))
                    .Add(p => p.Sortable, true)
                    .Add(p => p.Filterable, true))
                .AddChildContent<Pager>(pager => pager
                    .Add(p => p.ShowPageNumber, true)
                    .Add(p => p.ShowTotalCount, true)));

            Assert.That(cut.Find("input").GetAttribute("value"), Is.EqualTo("one"));
            Assert.That(cut.Markup, Does.Contain("1 / 2"));
            Assert.That(cut.Markup, Does.Contain("Clear input"));
            Assert.That(cut.Find("button.btn-outline-secondary").GetAttribute("title"), Is.EqualTo("Clear input"));
            Assert.That(cut.Find("button.btn-outline-secondary").GetAttribute("aria-label"), Is.EqualTo("Clear input"));

            cut.Find("button.btn-outline-secondary").Click();

            Assert.That(cut.Find("input").GetAttribute("value"), Is.EqualTo(""));
            Assert.That(searchText, Is.EqualTo(""));
            Assert.That(filteredItems, Has.Count.EqualTo(2));
        }

        [Test]
        public void ShowWithoutSearch_ListsAllRowsAndTheGapFilterNarrowsThem()
        {
            using BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddBlazorTable();
            List<FlowNwObject> items =
            [
                new FlowNwObject { Id = 1, Name = "on-both", IpStart = "192.0.2.10", IpEnd = "" },
                new FlowNwObject { Id = 2, Name = "only-fw-a", IpStart = "198.51.100.10", IpEnd = "" }
            ];
            List<Management> managements =
            [
                new Management { Id = 10, Name = "fw-a", Objects = [new NetworkObject { Id = 11, FlowNetworkObjectId = 1 }, new NetworkObject { Id = 12, FlowNetworkObjectId = 2 }] },
                new Management { Id = 20, Name = "fw-b", Objects = [new NetworkObject { Id = 21, FlowNetworkObjectId = 1 }] }
            ];
            FlowManagementCoverage coverage = FlowManagementCoverage.Build(managements, management => management.Objects.Select(nwObject => nwObject.FlowNetworkObjectId));

            IRenderedComponent<FlowObjectTable<FlowNwObject>> cut = context.Render<FlowObjectTable<FlowNwObject>>(parameters => parameters
                .Add(p => p.FilteredItems, items)
                .Add(p => p.TotalCount, 2)
                .Add(p => p.SearchLabel, "Search")
                .Add(p => p.ShowWithoutSearch, true)
                .Add(p => p.Coverage, coverage)
                .Add(p => p.GapFilterLabel, "Only gaps")
                .AddChildContent<Column<FlowNwObject>>(column => column
                    .Add(p => p.Title, "Id")
                    .Add(p => p.Field, (Expression<Func<FlowNwObject, object>>)(x => x.Id))
                    .Add(p => p.Template, (RenderFragment<FlowNwObject>)(item => builder => builder.AddContent(0, item.Name)))));

            Assert.Multiple(() =>
            {
                Assert.That(cut.FindAll("table"), Has.Count.EqualTo(1));
                Assert.That(cut.Markup, Does.Contain("on-both"));
                Assert.That(cut.Markup, Does.Contain("Only gaps (1)"));
            });

            cut.Find("input[type='checkbox']").Change(true);

            Assert.Multiple(() =>
            {
                Assert.That(cut.Markup, Does.Not.Contain("on-both"));
                Assert.That(cut.Markup, Does.Contain("only-fw-a"));
                Assert.That(cut.Markup, Does.Contain("1 / 2"));
            });
        }

        [Test]
        public void CoverageColumn_SortsByTheNumberOfManagements()
        {
            using BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddBlazorTable();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());
            List<FlowNwObject> items =
            [
                new FlowNwObject { Id = 1, Name = "on-both", IpStart = "192.0.2.10", IpEnd = "" },
                new FlowNwObject { Id = 2, Name = "only-fw-a", IpStart = "198.51.100.10", IpEnd = "" }
            ];
            List<Management> managements =
            [
                new Management { Id = 10, Name = "fw-a", Objects = [new NetworkObject { Id = 11, FlowNetworkObjectId = 1 }, new NetworkObject { Id = 12, FlowNetworkObjectId = 2 }] },
                new Management { Id = 20, Name = "fw-b", Objects = [new NetworkObject { Id = 21, FlowNetworkObjectId = 1 }] }
            ];
            FlowManagementCoverage coverage = FlowManagementCoverage.Build(managements, management => management.Objects.Select(nwObject => nwObject.FlowNetworkObjectId));
            string coverageTitle = new SimulatedUserConfig().GetText("mapped_in_managements");

            IRenderedComponent<FlowObjectTable<FlowNwObject>> cut = context.Render<FlowObjectTable<FlowNwObject>>(parameters => parameters
                .Add(p => p.FilteredItems, items)
                .Add(p => p.TotalCount, 2)
                .Add(p => p.SearchLabel, "Search")
                .Add(p => p.ShowWithoutSearch, true)
                .Add(p => p.Coverage, coverage)
                .AddChildContent<Column<FlowNwObject>>(column => column
                    .Add(p => p.Title, "Name")
                    .Add(p => p.Field, (Expression<Func<FlowNwObject, object>>)(x => x.Id))
                    .Add(p => p.Template, (RenderFragment<FlowNwObject>)(item => builder => builder.AddContent(0, item.Name))))
                .AddChildContent<FlowManagementCoverageColumn<FlowNwObject>>(column => column
                    .Add(p => p.Coverage, coverage)));

            Assert.That(items.Select(item => item.MappedManagementCount), Is.EqualTo(new List<int> { 2, 1 }));
            Assert.That(cut.FindAll("tbody tr")[0].TextContent, Does.Contain("on-both"));

            // BlazorTable sorts on a click into the header cell, not on the cell itself
            AngleSharp.Dom.IElement coverageHeader = cut.FindAll("th").First(header => header.TextContent.Contains(coverageTitle, StringComparison.Ordinal));
            coverageHeader.QuerySelectorAll("*").First(element => element.HasAttribute("blazor:onclick")).Click();

            cut.WaitForAssertion(() =>
            {
                Assert.That(cut.FindAll("tbody tr")[0].TextContent, Does.Contain("only-fw-a"));
                Assert.That(cut.FindAll("tbody tr")[0].TextContent, Does.Contain("1 / 2"));
            });
        }
    }
}
