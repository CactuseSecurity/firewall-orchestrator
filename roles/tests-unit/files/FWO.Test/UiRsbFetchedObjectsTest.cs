using System.Reflection;
using Bunit;
using FWO.Api.Client;
using FWO.Config.Api;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Report;
using FWO.Report;
using FWO.Report.Filter;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Covers taking over lazily fetched objects, services and users into the managements of the all tab.
    /// </summary>
    [TestFixture]
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    public class UiRsbFetchedObjectsTest : BunitContext
    {
        private readonly UiRsbTestApiConn api = new();

        private static void TakeOver(ManagementReport target, ManagementReport source, ObjCategory category)
        {
            MethodInfo method = typeof(RightSidebar).GetMethod("TakeOverFetchedObjects", BindingFlags.NonPublic | BindingFlags.Static)!;
            method.Invoke(null, [target, source, category]);
        }

        private static ManagementReport CreateReport()
        {
            return new ManagementReport
            {
                Objects = [new NetworkObject { Id = 1 }],
                ReportObjects = [new NetworkObject { Id = 2 }],
                Services = [new NetworkService { Id = 3 }],
                ReportServices = [new NetworkService { Id = 4 }],
                Users = [new NetworkUser { Id = 5 }],
                ReportUsers = [new NetworkUser { Id = 6 }]
            };
        }

        [Test]
        public void TakeOverFetchedObjects_All_TakesOverAllGroups()
        {
            ManagementReport target = new();
            ManagementReport source = CreateReport();

            TakeOver(target, source, ObjCategory.all);

            Assert.Multiple(() =>
            {
                Assert.That(target.Objects, Is.SameAs(source.Objects));
                Assert.That(target.ReportObjects, Is.SameAs(source.ReportObjects));
                Assert.That(target.Services, Is.SameAs(source.Services));
                Assert.That(target.ReportServices, Is.SameAs(source.ReportServices));
                Assert.That(target.Users, Is.SameAs(source.Users));
                Assert.That(target.ReportUsers, Is.SameAs(source.ReportUsers));
            });
        }

        [Test]
        public void TakeOverFetchedObjects_NetworkObjects_TakesOverOnlyObjects()
        {
            ManagementReport target = new();
            ManagementReport source = CreateReport();

            TakeOver(target, source, ObjCategory.nobj);

            Assert.Multiple(() =>
            {
                Assert.That(target.Objects, Is.SameAs(source.Objects));
                Assert.That(target.ReportObjects, Is.SameAs(source.ReportObjects));
                Assert.That(target.Services, Is.Empty);
                Assert.That(target.ReportServices, Is.Empty);
                Assert.That(target.Users, Is.Empty);
                Assert.That(target.ReportUsers, Is.Empty);
            });
        }

        [Test]
        public void TakeOverFetchedObjects_Services_TakesOverOnlyServices()
        {
            ManagementReport target = new();
            ManagementReport source = CreateReport();

            TakeOver(target, source, ObjCategory.nsrv);

            Assert.Multiple(() =>
            {
                Assert.That(target.Objects, Is.Empty);
                Assert.That(target.ReportObjects, Is.Empty);
                Assert.That(target.Services, Is.SameAs(source.Services));
                Assert.That(target.ReportServices, Is.SameAs(source.ReportServices));
                Assert.That(target.Users, Is.Empty);
                Assert.That(target.ReportUsers, Is.Empty);
            });
        }

        [Test]
        public void TakeOverFetchedObjects_Users_TakesOverOnlyUsers()
        {
            ManagementReport target = new();
            ManagementReport source = CreateReport();

            TakeOver(target, source, ObjCategory.user);

            Assert.Multiple(() =>
            {
                Assert.That(target.Objects, Is.Empty);
                Assert.That(target.ReportObjects, Is.Empty);
                Assert.That(target.Services, Is.Empty);
                Assert.That(target.ReportServices, Is.Empty);
                Assert.That(target.Users, Is.SameAs(source.Users));
                Assert.That(target.ReportUsers, Is.SameAs(source.ReportUsers));
            });
        }

        [Test]
        public void FetchContent_AllTab_TakesOverFetchedObjectsAndNotifies()
        {
            IRenderedComponent<RightSidebar> cut = RenderSidebar();
            cut.WaitForAssertion(() => Assert.That(GetAllObjectManagements(cut), Is.Not.Empty), TimeSpan.FromSeconds(5));
            ManagementReport displayed = GetAllObjectManagements(cut)[0];
            NetworkObject[] objectsBefore = displayed.Objects;
            NetworkService[] servicesBefore = displayed.Services;
            int callbackCount = 0;

            cut.InvokeAsync(() => cut.Instance.FetchContent(RsbTab.all, ObjCategory.nobj, () =>
            {
                callbackCount++;
                return Task.CompletedTask;
            }, displayed.Id)).GetAwaiter().GetResult();

            Assert.Multiple(() =>
            {
                Assert.That(callbackCount, Is.GreaterThanOrEqualTo(1));
                Assert.That(displayed.Detailed[(int)ObjCategory.nobj - 1], Is.True);
                Assert.That(displayed.Objects, Is.Not.SameAs(objectsBefore));
                Assert.That(displayed.Services, Is.SameAs(servicesBefore));
            });
        }

        [Test]
        public void FetchContent_AllTabUnknownManagement_DoesNothing()
        {
            IRenderedComponent<RightSidebar> cut = RenderSidebar();
            cut.WaitForAssertion(() => Assert.That(GetAllObjectManagements(cut), Is.Not.Empty), TimeSpan.FromSeconds(5));
            int callbackCount = 0;

            cut.InvokeAsync(() => cut.Instance.FetchContent(RsbTab.all, ObjCategory.all, () =>
            {
                callbackCount++;
                return Task.CompletedTask;
            }, 4711)).GetAwaiter().GetResult();

            Assert.That(callbackCount, Is.EqualTo(0));
        }

        private static List<ManagementReport> GetAllObjectManagements(IRenderedComponent<RightSidebar> cut)
        {
            FieldInfo field = typeof(RightSidebar).GetField("managementsAllObjects", BindingFlags.NonPublic | BindingFlags.Instance)!;
            return (List<ManagementReport>)field.GetValue(cut.Instance)!;
        }

        private IRenderedComponent<RightSidebar> RenderSidebar()
        {
            DomEventService domEventService = new();
            domEventService.InvokeNavbarHeightChanged(0);
            Services.AddSingleton<UserConfig>(new SimulatedUserConfig());
            Services.AddSingleton<ApiConnection>(api);
            Services.AddSingleton(domEventService);
            Services.AddScoped(_ => JSInterop.JSRuntime);
            Services.AddLocalization();
            JSInterop.Mode = JSRuntimeMode.Loose;

            return Render<RightSidebar>(parameters => parameters
                .Add(p => p.SelectedReportType, ReportType.Rules)
                .Add(p => p.LSBTime, new TimeFilter())
                .Add(p => p.AllTabVisible, true));
        }
    }
}
