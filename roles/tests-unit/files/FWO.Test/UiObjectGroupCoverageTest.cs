using System.Reflection;
using Bunit;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Report;
using FWO.Report;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class UiObjectGroupCoverageTest
    {
        [Test]
        public async Task ReportTabShowsDirectAndFlattenedMembersForAllObjectCategories()
        {
            await using BunitContext context = CreateContext();
            NetworkObject networkLeaf = new()
            {
                Id = 11,
                Name = "leaf-host",
                Type = new() { Name = "host" },
                IP = "10.0.0.1/32",
                IpEnd = "10.0.0.1/32",
                Highlighted = true,
                CreateTime = new() { Time = new DateTime(2026, 1, 1) }
            };
            NetworkObject networkGroup = new()
            {
                Id = 10,
                Name = "network-group",
                Type = new() { Name = ObjectType.Group },
                ObjectGroups = [new() { Object = networkLeaf }],
                ObjectGroupFlats = [new() { Object = networkLeaf }]
            };
            NetworkService serviceLeaf = new()
            {
                Id = 21,
                Name = "web-service",
                Type = new() { Name = "tcp" },
                SourcePort = 1000,
                DestinationPort = 80,
                Protocol = new() { Id = 6, Name = "tcp" },
                CreateTime = new() { Time = new DateTime(2026, 1, 1) }
            };
            NetworkService serviceGroup = new()
            {
                Id = 20,
                Name = "service-group",
                Type = new() { Name = ServiceType.Group },
                ServiceGroups = [new() { Object = serviceLeaf }],
                ServiceGroupFlats = [new() { Object = serviceLeaf }]
            };
            NetworkUser userLeaf = new()
            {
                Id = 31,
                Name = "alice",
                FirstName = "Alice",
                LastName = "Example",
                Type = new() { Name = "user" }
            };
            NetworkUser userGroup = new()
            {
                Id = 30,
                Name = "user-group",
                Type = new() { Name = ObjectType.Group },
                UserGroups = [new() { Object = userLeaf }],
                UserGroupFlats = [new() { Object = userLeaf }, new() { Object = userLeaf }]
            };
            IRenderedComponent<ObjectGroup<OwnerConnectionReport>> component = RenderReportGroup(context, RsbTab.report,
                [networkGroup, networkLeaf], [serviceGroup, serviceLeaf], [userGroup, userLeaf]);

            ExpandRow(component, "nwobj0x10");
            ExpandRow(component, "nwobj0x11");
            ExpandRow(component, "svc0x20");
            ExpandRow(component, "svc0x21");
            ExpandRow(component, "user0x30");
            ExpandRow(component, "user0x31");
            Assert.That(component.FindComponents<ContentSwap>(), Has.Count.EqualTo(3));

            foreach (IRenderedComponent<ContentSwap> swap in component.FindComponents<ContentSwap>())
                swap.FindAll("button")[1].Click();

            Assert.Multiple(() =>
            {
                Assert.That(component.Markup, Does.Contain("leaf-host"));
                Assert.That(component.Markup, Does.Contain("web-service"));
                Assert.That(component.Markup, Does.Contain("alice"));
                Assert.That(component.Markup, Does.Contain("Alice Example"));
            });
        }

        [Test]
        public async Task UsedObjectsTabDisplaysGroupMembersWithoutContentSwap()
        {
            await using BunitContext context = CreateContext();
            NetworkObject networkLeaf = new() { Id = 11, Name = "leaf-host", Type = new() { Name = "host" }, IP = "10.0.0.1/32" };
            NetworkObject networkGroup = new()
            {
                Id = 10,
                Name = "network-group",
                Type = new() { Name = ObjectType.Group },
                ObjectGroups = [new() { Object = networkLeaf }],
                ObjectGroupFlats = [new() { Object = networkLeaf }]
            };
            NetworkService serviceLeaf = new() { Id = 21, Name = "web-service", Type = new() { Name = "tcp" } };
            NetworkService serviceGroup = new()
            {
                Id = 20,
                Name = "service-group",
                Type = new() { Name = ServiceType.Group },
                ServiceGroups = [new() { Object = serviceLeaf }],
                ServiceGroupFlats = [new() { Object = serviceLeaf }]
            };
            IRenderedComponent<ObjectGroup<OwnerConnectionReport>> component = RenderReportGroup(context, RsbTab.usedObj,
                [networkGroup], [serviceGroup], []);

            ExpandRow(component, "nwobj0x10");
            ExpandRow(component, "svc0x20");

            Assert.Multiple(() =>
            {
                Assert.That(component.FindComponents<ContentSwap>(), Is.Empty);
                Assert.That(component.Markup, Does.Contain("leaf-host"));
                Assert.That(component.Markup, Does.Contain("web-service"));
            });
        }

        [TestCase("123456789", "..56789")]
        [TestCase("123", "123")]
        [TestCase(null, "rule-name")]
        public async Task RuleTitleHandlesLongShortAndMissingUids(string? uid, string expected)
        {
            await using BunitContext context = CreateContext();
            Rule rule = new() { Id = 8, MgmtId = 3, Name = "rule-name", Uid = uid, RulebaseName = "base" };
            IRenderedComponent<ObjectGroup<Rule>> component = context.Render<ObjectGroup<Rule>>(parameters => parameters
                .Add(p => p.Content, rule)
                .Add(p => p.Tab, RsbTab.rule)
                .Add(p => p.PageSize, 10)
                .Add(p => p.NameExtractor, item => item.Name ?? ""));

            Assert.That(component.Markup, Does.Contain(expected));
        }

        [Test]
        public async Task ManagementDetailsFetchTheRequestedCategoryAndUseManagementAnchor()
        {
            await using BunitContext context = CreateContext();
            ManagementReport management = new() { Id = 42, Name = "management" };
            List<(RsbTab tab, ObjCategory category, long id, bool nat)> requests = [];
            Func<RsbTab, ObjCategory, Func<Task>, long, bool, Task> fetchObjects = async (tab, category, changed, id, nat) =>
            {
                requests.Add((tab, category, id, nat));
                management.Detailed[(int)category - 1] = true;
                await changed();
            };
            IRenderedComponent<ObjectGroup<ManagementReport>> component = context.Render<ObjectGroup<ManagementReport>>(parameters => parameters
                .Add(p => p.Content, management)
                .Add(p => p.Tab, RsbTab.report)
                .Add(p => p.PageSize, 0)
                .Add(p => p.FetchObjects, fetchObjects)
                .Add(p => p.NameExtractor, item => item.Name)
                .Add(p => p.NetworkObjectExtractor, item => item.Objects));

            MethodInfo fetch = typeof(ObjectGroup<ManagementReport>).GetMethod("FetchContent", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(nameof(ObjectGroup<ManagementReport>), "FetchContent");
            await component.InvokeAsync(() => (Task)fetch.Invoke(component.Instance, [ObjCategory.nobj])!);

            Assert.That(requests, Is.EqualTo(new[] { (RsbTab.report, ObjCategory.nobj, 42L, false) }));
            Assert.That(management.Detailed[0], Is.True);
            MethodInfo location = typeof(ObjectGroup<ManagementReport>).GetMethod("GetRSBLocation", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(nameof(ObjectGroup<ManagementReport>), "GetRSBLocation");
            Assert.That(location.Invoke(component.Instance, [null, false]), Is.EqualTo("report-m42"));
        }

        private static IRenderedComponent<ObjectGroup<OwnerConnectionReport>> RenderReportGroup(BunitContext context,
            RsbTab tab, List<NetworkObject> objects, List<NetworkService> services, List<NetworkUser> users)
        {
            return context.Render<ObjectGroup<OwnerConnectionReport>>(parameters => parameters
                .Add(p => p.Content, new OwnerConnectionReport { Name = "Owner report" })
                .Add(p => p.NameExtractor, report => report.Name)
                .Add(p => p.Tab, tab)
                .Add(p => p.PageSize, 10)
                .Add(p => p.StartCollapsed, false)
                .Add(p => p.NetworkObjectExtractor, _ => objects)
                .Add(p => p.NetworkServiceExtractor, _ => services)
                .Add(p => p.NetworkUserExtractor, _ => users));
        }

        private static void ExpandRow<T>(IRenderedComponent<ObjectGroup<T>> component, string idSuffix)
        {
            AngleSharp.Dom.IElement row = component.Find($"b[id$='{idSuffix}']").Closest("tr")
                ?? throw new AssertionException($"Missing row for {idSuffix}");
            row.QuerySelector("a[aria-expanded]")?.Click();
        }

        private static BunitContext CreateContext()
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());
            context.Services.AddSingleton(new DomEventService());
            context.Services.AddLocalization();
            return context;
        }
    }
}
