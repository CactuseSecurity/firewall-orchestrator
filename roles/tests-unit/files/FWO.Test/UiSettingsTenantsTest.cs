using AngleSharp.Dom;
using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Data.Report;
using FWO.Data.Workflow;
using FWO.Middleware.Client;
using FWO.Test.Mocks;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using FWO.Test.Helpers;
using NUnit.Framework;
using System.Net;
using System.Net.Http;
using System.Reflection;

namespace FWO.Test
{
    /// <summary>
    /// Tests the tenant settings page: listing, adding, editing and deleting tenants, their networks and device
    /// visibility, and that admins and auditors can open the tenant dialogs while only admins can save.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    internal class UiSettingsTenantsTest
    {
        private const int kTenantId = 5;
        private const int kSampleTenantId = 6;
        private readonly List<(Exception? Exception, string Title, string Message, bool Error)> messages = [];

        [SetUp]
        public void SetUp()
        {
            messages.Clear();
        }

        [TestCase(Roles.Auditor, false)]
        [TestCase(Roles.Admin, true)]
        public async Task AddTenantOpensForAdminAndAuditorButOnlyAdminCanSave(string role, bool writeAllowed)
        {
            await using BunitContext context = CreateContext(role, out SimulatedUserConfig userConfig);
            context.Services.AddSingleton<ApiConnection>(new SimulatedApiConnection());
            context.Services.AddSingleton<MiddlewareClient>(new TestMiddlewareClient());

            IRenderedComponent<SettingsTenants> page = context.Render<CascadingAuthenticationState>(parameters =>
                parameters.AddChildContent<SettingsTenants>()).FindComponent<SettingsTenants>();

            IElement addButton = page.WaitForElement("button.btn-success");
            Assert.That(addButton.TextContent.Trim(), Is.EqualTo(userConfig.GetText("add_tenant")));
            Assert.That(addButton.HasAttribute("disabled"), Is.False);

            await page.InvokeAsync(() => addButton.Click());

            page.WaitForAssertion(() =>
            {
                List<IElement> saveButtons = [.. page.FindAll("button").Where(button => button.TextContent.Trim() == userConfig.GetText("save"))];
                Assert.That(saveButtons, Has.Count.EqualTo(1));
                Assert.That(saveButtons[0].HasAttribute("disabled"), Is.EqualTo(!writeAllowed));
                Assert.That(page.FindAll("button").Any(button => button.TextContent.Trim() == userConfig.GetText("delete_tenant")), Is.False);
            });
        }

        private static List<ManagementSelect> CreateManagementsAllInvisible()
        {
            return
            [
                new ManagementSelect { Id = 1, Visible = false, Shared = false, Devices = [new DeviceSelect { Id = 11, Visible = false, Shared = false }, new DeviceSelect { Id = 12, Visible = false, Shared = false }] },
                new ManagementSelect { Id = 2, Visible = false, Shared = false, Devices = [new DeviceSelect { Id = 21, Visible = false, Shared = false }] }
            ];
        }

        [Test]
        public void SetGatewayVisible_MakesOnlyListedGatewayVisibleAndSetsShared()
        {
            List<ManagementSelect> managements = CreateManagementsAllInvisible();
            MethodInfo method = typeof(SettingsTenants).GetMethod("SetGatewayVisible", BindingFlags.NonPublic | BindingFlags.Static)!;

            method.Invoke(null, [managements, new TenantGateway { VisibleGateway = new Device { Id = 12 }, Shared = true }]);

            Assert.Multiple(() =>
            {
                Assert.That(managements[0].Devices[0].Visible, Is.False);
                Assert.That(managements[0].Devices[1].Visible, Is.True);
                Assert.That(managements[0].Devices[1].Shared, Is.True);
                Assert.That(managements[1].Devices[0].Visible, Is.False);
                Assert.That(managements[1].Devices[0].Shared, Is.False);
            });
        }

        [Test]
        public async Task RestoreDeviceVisibility_AppliesTenantManagementsAndGateways()
        {
            Tenant tenant = new()
            {
                Id = 5,
                TenantManagements = [new TenantManagement { VisibleManagement = new Management { Id = 2 }, Shared = true }],
                TenantGateways = [new TenantGateway { VisibleGateway = new Device { Id = 11 }, Shared = true }]
            };
            UiSettingsTenantsApiConn api = new(tenant);
            await using BunitContext context = CreateContext(Roles.Admin, out _);
            context.Services.AddSingleton<ApiConnection>(api);
            context.Services.AddSingleton<MiddlewareClient>(new TestMiddlewareClient());
            IRenderedComponent<SettingsTenants> page = context.Render<CascadingAuthenticationState>(parameters =>
                parameters.AddChildContent<SettingsTenants>()).FindComponent<SettingsTenants>();
            page.WaitForElement("button.btn-success");
            List<ManagementSelect> managements = CreateManagementsAllInvisible();
            MethodInfo method = typeof(SettingsTenants).GetMethod("RestoreDeviceVisibility", BindingFlags.NonPublic | BindingFlags.Instance)!;

            await page.InvokeAsync(() => (Task)method.Invoke(page.Instance, [managements])!);

            Assert.Multiple(() =>
            {
                Assert.That(api.LastQuery, Is.EqualTo(AuthQueries.getTenants));
                Assert.That(managements[0].Visible, Is.False);
                Assert.That(managements[1].Visible, Is.True);
                Assert.That(managements[1].Shared, Is.True);
                Assert.That(managements[0].Devices[0].Visible, Is.True);
                Assert.That(managements[0].Devices[0].Shared, Is.True);
                Assert.That(managements[0].Devices[1].Visible, Is.False);
                Assert.That(managements[1].Devices[0].Visible, Is.False);
            });
        }

        [Test]
        public async Task Render_ShowsTenantsAndProtectsTenantZero()
        {
            await using BunitContext context = CreatePageContext(new SettingsTenantsTestApiConn(), CreateMiddleware(), Roles.Admin, out SimulatedUserConfig userConfig);

            IRenderedComponent<SettingsTenants> page = RenderPage(context);

            page.WaitForAssertion(() => Assert.That(page.Markup, Does.Contain("Finance")));
            Assert.Multiple(() =>
            {
                Assert.That(page.Markup, Does.Contain(userConfig.GetText("U5208")));
                Assert.That(page.Markup, Does.Contain("finance comment"));
                // tenant 0 cannot be edited
                Assert.That(FindButtons(page, userConfig.GetText("edit")), Has.Count.EqualTo(2));
                Assert.That(FindButtons(page, userConfig.GetText("remove_sample_data")), Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task Render_AuditorSeesNoCleanupButton()
        {
            await using BunitContext context = CreatePageContext(new SettingsTenantsTestApiConn(), CreateMiddleware(), Roles.Auditor, out SimulatedUserConfig userConfig);

            IRenderedComponent<SettingsTenants> page = RenderPage(context);

            page.WaitForAssertion(() => Assert.That(page.Markup, Does.Contain("Finance")));
            Assert.That(FindButtons(page, userConfig.GetText("remove_sample_data")), Is.Empty);
        }

        [Test]
        public async Task Render_TenantFetchFailureIsReported()
        {
            TenantMiddlewareHandler middleware = CreateMiddleware();
            middleware.GetStatus = HttpStatusCode.InternalServerError;
            await using BunitContext context = CreatePageContext(new SettingsTenantsTestApiConn(), middleware, Roles.Admin, out SimulatedUserConfig userConfig);

            IRenderedComponent<SettingsTenants> page = RenderPage(context);

            Assert.Multiple(() =>
            {
                Assert.That(GetField<List<Tenant>>(page.Instance, "tenants"), Is.Empty);
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Title == userConfig.GetText("get_tenant_data") && message.Message == userConfig.GetText("E5284")));
            });
        }

        [Test]
        public async Task Render_UserFetchErrorIsReported()
        {
            SettingsTenantsTestApiConn apiConn = new() { ThrowOnQuery = AuthQueries.getUsers };
            await using BunitContext context = CreatePageContext(apiConn, CreateMiddleware(), Roles.Admin, out SimulatedUserConfig userConfig);

            RenderPage(context);

            Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                message => message.Exception != null && message.Title == userConfig.GetText("get_tenant_data")));
        }

        [Test]
        public async Task AddTenant_SavesTenantWithNetworksAndDeviceMappings()
        {
            SettingsTenantsTestApiConn apiConn = new();
            TenantMiddlewareHandler middleware = CreateMiddleware();
            middleware.AddedTenantId = 42;
            await using BunitContext context = CreatePageContext(apiConn, middleware, Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsTenants> page = RenderPage(context);
            page.WaitForAssertion(() => Assert.That(page.Markup, Does.Contain("Finance")));

            await page.InvokeAsync(() => page.Find("button.btn-success").Click());
            await page.InvokeAsync(() => page.Find("#tenantName").Change("Marketing"));
            await page.InvokeAsync(() => page.Find("#tenantComment").Change("marketing comment"));
            await page.InvokeAsync(() => page.Find("#tenantProject").Change("Campaigns"));
            SetField(page.Instance, "devicesSelectedForTenant", CreateDeviceFilter());
            SetField(page.Instance, "ipsToAdd", new List<NwObjectElement> { new("10.1.0.0/16", 0) { Name = "net" }, new() });
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("save")).Single().Click());

            page.WaitForAssertion(() => Assert.That(GetField<bool>(page.Instance, "EditTenantMode"), Is.False));
            Tenant added = GetField<List<Tenant>>(page.Instance, "tenants").Single(tenant => tenant.Name == "Marketing");
            Assert.Multiple(() =>
            {
                Assert.That(added.Id, Is.EqualTo(42));
                Assert.That(added.Comment, Is.EqualTo("marketing comment"));
                Assert.That(added.Project, Is.EqualTo("Campaigns"));
                Assert.That(middleware.CountRequests(HttpMethod.Post), Is.EqualTo(1));
                Assert.That(apiConn.CountQueries(AuthQueries.addTenantNetwork), Is.EqualTo(2));
                Assert.That(apiConn.CountQueries(AuthQueries.addTenantToManagement), Is.EqualTo(1));
                Assert.That(apiConn.CountQueries(AuthQueries.addTenantToGateway), Is.EqualTo(1));
                Assert.That(GetField<bool>(page.Instance, "AddTenantMode"), Is.False);
            });
        }

        [Test]
        public async Task AddTenant_DuplicateNameIsRejected()
        {
            TenantMiddlewareHandler middleware = CreateMiddleware();
            await using BunitContext context = CreatePageContext(new SettingsTenantsTestApiConn(), middleware, Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsTenants> page = RenderPage(context);
            page.WaitForAssertion(() => Assert.That(page.Markup, Does.Contain("Finance")));

            await page.InvokeAsync(() => page.Find("button.btn-success").Click());
            await page.InvokeAsync(() => page.Find("#tenantName").Change("Finance"));
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("save")).Single().Click());

            Assert.Multiple(() =>
            {
                Assert.That(middleware.CountRequests(HttpMethod.Post), Is.EqualTo(0));
                Assert.That(GetField<bool>(page.Instance, "EditTenantMode"), Is.True);
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Message == userConfig.GetText("E5235")));
            });
        }

        [TestCase(HttpStatusCode.InternalServerError, 1)]
        [TestCase(HttpStatusCode.OK, 0)]
        public async Task AddTenant_MiddlewareFailureIsReported(HttpStatusCode status, int addedId)
        {
            TenantMiddlewareHandler middleware = CreateMiddleware();
            middleware.AddStatus = status;
            middleware.AddedTenantId = addedId;
            await using BunitContext context = CreatePageContext(new SettingsTenantsTestApiConn(), middleware, Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsTenants> page = RenderPage(context);
            page.WaitForAssertion(() => Assert.That(page.Markup, Does.Contain("Finance")));

            await page.InvokeAsync(() => page.Find("button.btn-success").Click());
            await page.InvokeAsync(() => page.Find("#tenantName").Change("Marketing"));
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("save")).Single().Click());

            Assert.Multiple(() =>
            {
                Assert.That(GetField<List<Tenant>>(page.Instance, "tenants").Any(tenant => tenant.Name == "Marketing"), Is.False);
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Message == userConfig.GetText("E5281")));
            });
        }

        [Test]
        public async Task SaveTenant_EmptyNameIsRejected()
        {
            TenantMiddlewareHandler middleware = CreateMiddleware();
            await using BunitContext context = CreatePageContext(new SettingsTenantsTestApiConn(), middleware, Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsTenants> page = RenderPage(context);
            page.WaitForAssertion(() => Assert.That(page.Markup, Does.Contain("Finance")));

            await page.InvokeAsync(() => page.Find("button.btn-success").Click());
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("save")).Single().Click());

            Assert.Multiple(() =>
            {
                Assert.That(middleware.CountRequests(HttpMethod.Post), Is.EqualTo(0));
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Message == userConfig.GetText("E5234")));
            });
        }

        [Test]
        public async Task SaveTenant_SanitizedValuesAreReported()
        {
            await using BunitContext context = CreatePageContext(new SettingsTenantsTestApiConn(), CreateMiddleware(), Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsTenants> page = RenderPage(context);
            page.WaitForAssertion(() => Assert.That(page.Markup, Does.Contain("Finance")));

            await page.InvokeAsync(() => page.Find("button.btn-success").Click());
            await page.InvokeAsync(() => page.Find("#tenantName").Change("  Spaced  "));
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("save")).Single().Click());

            Assert.Multiple(() =>
            {
                Assert.That(GetField<List<Tenant>>(page.Instance, "tenants").Any(tenant => tenant.Name == "Spaced"), Is.True);
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Message == userConfig.GetText("U0001")));
            });
        }

        [Test]
        public async Task SaveTenant_UnexpectedErrorIsReported()
        {
            await using BunitContext context = CreatePageContext(new SettingsTenantsTestApiConn(), CreateMiddleware(), Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsTenants> page = RenderPage(context);
            SetField<Tenant>(page.Instance, "actTenant", null!);

            await page.InvokeAsync(async () => await InvokePrivateTask(page.Instance, "LeaveModifyTenantMode", false));

            Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                message => message.Exception != null && message.Title == userConfig.GetText("save_tenant")));
        }

        [Test]
        public async Task EditTenant_UpdatesTenantAndNetworks()
        {
            SettingsTenantsTestApiConn apiConn = new();
            apiConn.TenantNetworks.Add(new NwObjectElement("10.2.0.0/16", 0) { ElemId = 3 });
            TenantMiddlewareHandler middleware = CreateMiddleware();
            await using BunitContext context = CreatePageContext(apiConn, middleware, Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsTenants> page = RenderPage(context);
            page.WaitForAssertion(() => Assert.That(FindButtons(page, userConfig.GetText("edit")), Has.Count.EqualTo(2)));

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("edit"))[0].Click());
            page.WaitForAssertion(() => Assert.That(page.FindAll("#tenantComment"), Has.Count.EqualTo(1)));
            Assert.That(page.FindAll("#tenantName"), Is.Empty);
            await page.InvokeAsync(() => page.Find("#tenantComment").Change("changed comment"));
            SetField(page.Instance, "ipsToDelete", new List<NwObjectElement> { apiConn.TenantNetworks[0] });
            SetField(page.Instance, "ipsToAdd", new List<NwObjectElement> { new("10.3.0.0/16", 0) });
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("save")).Single().Click());

            page.WaitForAssertion(() => Assert.That(GetField<bool>(page.Instance, "EditTenantMode"), Is.False));
            Assert.Multiple(() =>
            {
                Assert.That(apiConn.CountQueries(AuthQueries.getTenantNetworks), Is.EqualTo(1));
                Assert.That(middleware.CountRequests(HttpMethod.Put), Is.EqualTo(1));
                Assert.That(apiConn.CountQueries(AuthQueries.deleteTenantNetwork), Is.EqualTo(1));
                Assert.That(apiConn.CountQueries(AuthQueries.addTenantNetwork), Is.EqualTo(1));
                Assert.That(GetField<List<Tenant>>(page.Instance, "tenants").Single(tenant => tenant.Id == kTenantId).Comment, Is.EqualTo("changed comment"));
            });
        }

        [TestCase(HttpStatusCode.InternalServerError, true)]
        [TestCase(HttpStatusCode.OK, false)]
        public async Task EditTenant_MiddlewareFailureIsReported(HttpStatusCode status, bool result)
        {
            SettingsTenantsTestApiConn apiConn = new();
            TenantMiddlewareHandler middleware = CreateMiddleware();
            middleware.UpdateStatus = status;
            middleware.UpdateResult = result;
            await using BunitContext context = CreatePageContext(apiConn, middleware, Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsTenants> page = RenderPage(context);
            page.WaitForAssertion(() => Assert.That(FindButtons(page, userConfig.GetText("edit")), Has.Count.EqualTo(2)));

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("edit"))[0].Click());
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("save")).Single().Click());

            Assert.Multiple(() =>
            {
                Assert.That(GetField<bool>(page.Instance, "EditTenantMode"), Is.True);
                Assert.That(apiConn.CountQueries(AuthQueries.addTenantNetwork), Is.EqualTo(0));
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Message == userConfig.GetText("E5285")));
            });
        }

        [Test]
        public async Task EditTenant_NetworkFetchErrorIsReported()
        {
            SettingsTenantsTestApiConn apiConn = new() { ThrowOnQuery = AuthQueries.getTenantNetworks };
            await using BunitContext context = CreatePageContext(apiConn, CreateMiddleware(), Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsTenants> page = RenderPage(context);
            page.WaitForAssertion(() => Assert.That(FindButtons(page, userConfig.GetText("edit")), Has.Count.EqualTo(2)));

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("edit"))[0].Click());

            Assert.Multiple(() =>
            {
                Assert.That(GetField<bool>(page.Instance, "EditTenantMode"), Is.False);
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Exception != null && message.Title == userConfig.GetText("edit_tenant")));
            });
        }

        [Test]
        public async Task CancelAndCloseButtons_LeaveTenantPopup()
        {
            await using BunitContext context = CreatePageContext(new SettingsTenantsTestApiConn(), CreateMiddleware(), Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsTenants> page = RenderPage(context);
            page.WaitForAssertion(() => Assert.That(page.Markup, Does.Contain("Finance")));

            await page.InvokeAsync(() => page.Find("button.btn-success").Click());
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("cancel")).Single().Click());
            Assert.Multiple(() =>
            {
                Assert.That(GetField<bool>(page.Instance, "EditTenantMode"), Is.False);
                Assert.That(GetField<bool>(page.Instance, "AddTenantMode"), Is.False);
            });

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("edit"))[0].Click());
            await page.InvokeAsync(() => page.Find("button.popup-close").Click());
            Assert.That(GetField<bool>(page.Instance, "EditTenantMode"), Is.False);
        }

        [Test]
        public async Task DeleteTenant_ConfirmRemovesUnusedTenant()
        {
            TenantMiddlewareHandler middleware = CreateMiddleware();
            await using BunitContext context = CreatePageContext(new SettingsTenantsTestApiConn(), middleware, Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsTenants> page = RenderPage(context);
            page.WaitForAssertion(() => Assert.That(FindButtons(page, userConfig.GetText("edit")), Has.Count.EqualTo(2)));
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("edit"))[0].Click());

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("delete_tenant")).Single().Click());
            page.WaitForAssertion(() => Assert.That(page.Markup, Does.Contain(userConfig.GetText("U5210") + "Finance?")));
            Assert.That(GetField<bool>(page.Instance, "DeleteTenantAllowed"), Is.True);
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("delete")).Single().Click());

            page.WaitForAssertion(() => Assert.That(GetField<bool>(page.Instance, "DeleteTenantMode"), Is.False));
            Assert.Multiple(() =>
            {
                Assert.That(middleware.CountRequests(HttpMethod.Delete), Is.EqualTo(1));
                Assert.That(GetField<bool>(page.Instance, "EditTenantMode"), Is.False);
                Assert.That(GetField<List<Tenant>>(page.Instance, "tenants").Any(tenant => tenant.Id == kTenantId), Is.False);
            });
        }

        [Test]
        public async Task RequestDeleteTenant_TenantWithUsersCannotBeDeleted()
        {
            SettingsTenantsTestApiConn apiConn = new();
            apiConn.Users.Add(new UiUser { Name = "alice", Tenant = new Tenant { Id = kTenantId, Name = "Finance" } });
            await using BunitContext context = CreatePageContext(apiConn, CreateMiddleware(), Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsTenants> page = RenderPage(context);
            page.WaitForAssertion(() => Assert.That(FindButtons(page, userConfig.GetText("edit")), Has.Count.EqualTo(2)));
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("edit"))[0].Click());

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("delete_tenant")).Single().Click());

            Assert.Multiple(() =>
            {
                Assert.That(GetField<bool>(page.Instance, "DeleteTenantMode"), Is.True);
                Assert.That(GetField<bool>(page.Instance, "DeleteTenantAllowed"), Is.False);
                Assert.That(GetField<string>(page.Instance, "deleteTenantMessage"), Is.EqualTo(userConfig.GetText("E5283")));
            });
        }

        [Test]
        public async Task RequestDeleteTenant_UnexpectedErrorIsReported()
        {
            SettingsTenantsTestApiConn apiConn = new();
            apiConn.Users.Add(new UiUser { Name = "alice", Tenant = new Tenant { Id = kTenantId, Name = "Finance" } });
            await using BunitContext context = CreatePageContext(apiConn, CreateMiddleware(), Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsTenants> page = RenderPage(context);

            await page.InvokeAsync(() => GetMethod("RequestDeleteTenant").Invoke(page.Instance, [null]));

            Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                message => message.Exception != null && message.Title == userConfig.GetText("delete_tenant")));
        }

        [TestCase(HttpStatusCode.InternalServerError, true)]
        [TestCase(HttpStatusCode.OK, false)]
        public async Task DeleteTenant_MiddlewareFailureIsReported(HttpStatusCode status, bool result)
        {
            TenantMiddlewareHandler middleware = CreateMiddleware();
            middleware.DeleteStatus = status;
            middleware.DeleteResult = result;
            await using BunitContext context = CreatePageContext(new SettingsTenantsTestApiConn(), middleware, Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsTenants> page = RenderPage(context);
            SetField(page.Instance, "actTenant", GetField<List<Tenant>>(page.Instance, "tenants").Single(tenant => tenant.Id == kTenantId));

            await page.InvokeAsync(async () => await InvokePrivateTask(page.Instance, "DeleteTenant"));

            Assert.Multiple(() =>
            {
                Assert.That(GetField<List<Tenant>>(page.Instance, "tenants").Any(tenant => tenant.Id == kTenantId), Is.True);
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Message == userConfig.GetText("E5282")));
            });
        }

        [Test]
        public async Task DeleteTenant_UnexpectedErrorIsReported()
        {
            await using BunitContext context = CreatePageContext(new SettingsTenantsTestApiConn(), CreateMiddleware(), Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsTenants> page = RenderPage(context);
            SetField<Tenant>(page.Instance, "actTenant", null!);

            await page.InvokeAsync(async () => await InvokePrivateTask(page.Instance, "DeleteTenant"));

            Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                message => message.Exception != null && message.Title == userConfig.GetText("delete_tenant")));
        }

        [Test]
        public async Task RemoveSampleData_ConfirmDeletesSampleTenants()
        {
            TenantMiddlewareHandler middleware = CreateMiddleware();
            await using BunitContext context = CreatePageContext(new SettingsTenantsTestApiConn(), middleware, Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsTenants> page = RenderPage(context);
            page.WaitForAssertion(() => Assert.That(FindButtons(page, userConfig.GetText("remove_sample_data")), Has.Count.EqualTo(1)));

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("remove_sample_data")).Single().Click());
            page.WaitForAssertion(() => Assert.That(page.Markup, Does.Contain(userConfig.GetText("U5209"))));
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("delete")).Single().Click());

            page.WaitForAssertion(() => Assert.That(FindButtons(page, userConfig.GetText("remove_sample_data")), Is.Empty));
            Assert.Multiple(() =>
            {
                Assert.That(middleware.CountRequests(HttpMethod.Delete), Is.EqualTo(1));
                Assert.That(GetField<bool>(page.Instance, "workInProgress"), Is.False);
                Assert.That(GetField<List<Tenant>>(page.Instance, "tenants").Any(tenant => tenant.Id == kSampleTenantId), Is.False);
            });
        }

        [Test]
        public async Task RequestRemoveSampleData_SampleTenantWithUsersCannotBeRemoved()
        {
            SettingsTenantsTestApiConn apiConn = new();
            apiConn.Users.Add(new UiUser { Name = "bob", Tenant = new Tenant { Id = kSampleTenantId, Name = $"Sample{GlobalConst.k_demo}" } });
            await using BunitContext context = CreatePageContext(apiConn, CreateMiddleware(), Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsTenants> page = RenderPage(context);
            page.WaitForAssertion(() => Assert.That(FindButtons(page, userConfig.GetText("remove_sample_data")), Has.Count.EqualTo(1)));

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("remove_sample_data")).Single().Click());

            Assert.Multiple(() =>
            {
                Assert.That(GetField<bool>(page.Instance, "SampleRemoveMode"), Is.True);
                Assert.That(GetField<bool>(page.Instance, "sampleRemoveAllowed"), Is.False);
                Assert.That(GetField<string>(page.Instance, "sampleRemoveMessage"), Is.EqualTo(userConfig.GetText("E5283")));
            });
        }

        [Test]
        public async Task SampleDataRemoval_UnexpectedErrorsAreReported()
        {
            SettingsTenantsTestApiConn apiConn = new();
            apiConn.Users.Add(new UiUser { Name = "bob", Tenant = new Tenant { Id = kSampleTenantId, Name = $"Sample{GlobalConst.k_demo}" } });
            await using BunitContext context = CreatePageContext(apiConn, CreateMiddleware(), Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsTenants> page = RenderPage(context);

            SetField(page.Instance, "sampleTenants", new List<Tenant> { null! });
            await page.InvokeAsync(() => GetMethod("RequestRemoveSampleData").Invoke(page.Instance, null));
            SetField<List<Tenant>>(page.Instance, "sampleTenants", null!);
            await page.InvokeAsync(async () => await InvokePrivateTask(page.Instance, "RemoveSampleData"));

            Assert.Multiple(() =>
            {
                Assert.That(messages.Count(message => message.Exception != null && message.Title == userConfig.GetText("remove_sample_data")), Is.EqualTo(2));
                Assert.That(GetField<bool>(page.Instance, "workInProgress"), Is.False);
            });
        }

        [Test]
        public async Task DeviceVisibility_EditRestoresAndSavesMappings()
        {
            SettingsTenantsTestApiConn apiConn = new()
            {
                Devices = [CreateManagement(1, 11), CreateManagement(2, 21)],
                TenantDevices = new Tenant
                {
                    Id = kTenantId,
                    Name = "Finance",
                    TenantManagements = [new TenantManagement { VisibleManagement = new Management { Id = 1 }, Shared = false }],
                    TenantGateways = [new TenantGateway { VisibleGateway = new Device { Id = 21 }, Shared = false }]
                }
            };
            await using BunitContext context = CreatePageContext(apiConn, CreateMiddleware(), Roles.Admin, out SimulatedUserConfig userConfig);
            // the device selection adjusts the visibilities while rendering, so it would hide what the page restored
            context.ComponentFactories.AddStub<DeviceSelectionTenants>();
            IRenderedComponent<SettingsTenants> page = RenderPage(context);
            page.WaitForAssertion(() => Assert.That(FindButtons(page, userConfig.GetText("edit")), Has.Count.EqualTo(2)));
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("edit"))[0].Click());

            await page.InvokeAsync(() => page.Find("button.w-content").Click());

            page.WaitForAssertion(() => Assert.That(GetField<bool>(page.Instance, "EditDevicesSelectedForTenantMode"), Is.True));
            List<ManagementSelect> managements = GetField<DeviceFilter>(page.Instance, "devicesSelectedForTenant").Managements;
            ManagementSelect first = managements.Single(mgm => mgm.Id == 1);
            ManagementSelect second = managements.Single(mgm => mgm.Id == 2);
            Assert.Multiple(() =>
            {
                Assert.That(first.Visible, Is.True);
                Assert.That(first.Shared, Is.False);
                Assert.That(first.Devices.Single().Visible, Is.False);
                Assert.That(second.Visible, Is.False);
                Assert.That(second.Devices.Single().Visible, Is.True);
                Assert.That(second.Devices.Single().Shared, Is.False);
            });

            first.Devices.Single().Visible = true;
            await page.InvokeAsync(() => FindSaveDevicesButton(page, userConfig).Click());

            page.WaitForAssertion(() => Assert.That(GetField<bool>(page.Instance, "EditDevicesSelectedForTenantMode"), Is.False));
            Assert.Multiple(() =>
            {
                Assert.That(apiConn.CountQueries(AuthQueries.deleteAllGatewaysOfTenant), Is.EqualTo(1));
                Assert.That(apiConn.CountQueries(AuthQueries.deleteAllManagementsOfTenant), Is.EqualTo(1));
                Assert.That(apiConn.CountQueries(AuthQueries.addTenantToManagement), Is.EqualTo(1));
                Assert.That(apiConn.CountQueries(AuthQueries.addTenantToGateway), Is.EqualTo(1));
            });
        }

        [Test]
        public async Task DeviceVisibility_AddModeStartsInvisibleAndCancelKeepsMappings()
        {
            SettingsTenantsTestApiConn apiConn = new() { Devices = [CreateManagement(1, 11)] };
            await using BunitContext context = CreatePageContext(apiConn, CreateMiddleware(), Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsTenants> page = RenderPage(context);
            page.WaitForAssertion(() => Assert.That(page.Markup, Does.Contain("Finance")));
            await page.InvokeAsync(() => page.Find("button.btn-success").Click());

            await page.InvokeAsync(() => page.Find("button.w-content").Click());

            page.WaitForAssertion(() => Assert.That(GetField<bool>(page.Instance, "EditDevicesSelectedForTenantMode"), Is.True));
            ManagementSelect management = GetField<DeviceFilter>(page.Instance, "devicesSelectedForTenant").Managements.Single();
            Assert.Multiple(() =>
            {
                Assert.That(management.Visible, Is.False);
                Assert.That(management.Devices.Single().Visible, Is.False);
                Assert.That(apiConn.CountQueries(AuthQueries.getTenants), Is.EqualTo(0));
            });

            // saving in add mode leaves the mappings to the tenant save
            await page.InvokeAsync(() => FindSaveDevicesButton(page, userConfig).Click());
            Assert.That(apiConn.CountQueries(AuthQueries.deleteAllGatewaysOfTenant), Is.EqualTo(0));

            await page.InvokeAsync(() => page.Find("button.w-content").Click());
            await page.InvokeAsync(() => page.FindAll("button.btn-secondary").Last(button => button.TextContent.Trim() == userConfig.GetText("cancel")).Click());
            Assert.That(GetField<bool>(page.Instance, "EditDevicesSelectedForTenantMode"), Is.False);

            await page.InvokeAsync(() => page.Find("button.w-content").Click());
            await page.InvokeAsync(() => page.FindAll("button.popup-close")[^1].Click());
            Assert.Multiple(() =>
            {
                Assert.That(GetField<bool>(page.Instance, "EditDevicesSelectedForTenantMode"), Is.False);
                Assert.That(apiConn.CountQueries(AuthQueries.deleteAllGatewaysOfTenant), Is.EqualTo(0));
            });
        }

        [Test]
        public async Task DeviceVisibility_AuditorCannotSave()
        {
            SettingsTenantsTestApiConn apiConn = new() { Devices = [CreateManagement(1, 11)] };
            await using BunitContext context = CreatePageContext(apiConn, CreateMiddleware(), Roles.Auditor, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsTenants> page = RenderPage(context);
            page.WaitForAssertion(() => Assert.That(page.Markup, Does.Contain("Finance")));
            await page.InvokeAsync(() => page.Find("button.btn-success").Click());

            await page.InvokeAsync(() => page.Find("button.w-content").Click());

            page.WaitForAssertion(() => Assert.That(FindSaveDevicesButton(page, userConfig).HasAttribute("disabled"), Is.True));
        }

        [Test]
        public async Task DeviceVisibility_ErrorsAreReported()
        {
            SettingsTenantsTestApiConn apiConn = new() { ThrowOnQuery = DeviceQueries.getDevicesByManagement };
            await using BunitContext context = CreatePageContext(apiConn, CreateMiddleware(), Roles.Admin, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsTenants> page = RenderPage(context);
            SetField(page.Instance, "actTenant", new Tenant { Id = kTenantId, Name = "Finance" });
            SetField(page.Instance, "devicesSelectedForTenant", CreateDeviceFilter());

            await page.InvokeAsync(async () => await InvokePrivateTask(page.Instance, "EditDevicesSelectedForTenant"));
            apiConn.ThrowOnQuery = AuthQueries.deleteAllGatewaysOfTenant;
            await page.InvokeAsync(async () => await InvokePrivateTask(page.Instance, "DeleteMgtAndDevMappings"));
            apiConn.ThrowOnQuery = AuthQueries.addTenantToManagement;
            await page.InvokeAsync(async () => await InvokePrivateTask(page.Instance, "AddMgtAndDevMappings"));

            Assert.Multiple(() =>
            {
                Assert.That(GetField<bool>(page.Instance, "EditDevicesSelectedForTenantMode"), Is.False);
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Exception != null && message.Title == userConfig.GetText("get_tenant_data")));
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Exception != null && message.Title == userConfig.GetText("delete_device_from_tenant")));
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Exception != null && message.Title == userConfig.GetText("add_device_to_tenant")));
            });
        }

        [Test]
        [NonParallelizable] // the log is captured by redirecting the process global console output
        public async Task DeviceVisibility_ChangesBeforeAFailureAreAudited()
        {
            SettingsTenantsTestApiConn apiConn = new();
            await using BunitContext context = CreatePageContext(apiConn, CreateMiddleware(), Roles.Admin, out SimulatedUserConfig _);
            IRenderedComponent<SettingsTenants> page = RenderPage(context);
            SetField(page.Instance, "actTenant", new Tenant { Id = kTenantId, Name = "Finance" });
            SetField(page.Instance, "devicesSelectedForTenant", CreateDeviceFilter());

            string log = await ConsoleOutput.CaptureAsync(async () =>
            {
                apiConn.ThrowOnQuery = AuthQueries.deleteAllManagementsOfTenant;
                await page.InvokeAsync(async () => await InvokePrivateTask(page.Instance, "DeleteMgtAndDevMappings"));
                apiConn.ThrowOnQuery = AuthQueries.addTenantToGateway;
                await page.InvokeAsync(async () => await InvokePrivateTask(page.Instance, "AddMgtAndDevMappings"));
            });

            Assert.Multiple(() =>
            {
                Assert.That(log, Does.Contain("Removed all gateways from tenant: Finance"));
                Assert.That(log, Does.Not.Contain("Removed all managements"));
                Assert.That(log, Does.Match("Assigned to tenant Finance \\(ID: \\d+\\): management id=1 "));
                Assert.That(log, Does.Not.Contain("gateway id="));
            });
        }

        private static TenantMiddlewareHandler CreateMiddleware()
        {
            return new TenantMiddlewareHandler
            {
                Tenants =
                [
                    new TenantGetReturnParameters { Id = GlobalConst.kTenant0Id, Name = "tenant0" },
                    new TenantGetReturnParameters { Id = kTenantId, Name = "Finance", Comment = "finance comment", Project = "Budget" },
                    new TenantGetReturnParameters { Id = kSampleTenantId, Name = $"Sample{GlobalConst.k_demo}" }
                ]
            };
        }

        private static ManagementSelect CreateManagement(int managementId, int deviceId)
        {
            return new ManagementSelect
            {
                Id = managementId,
                Name = $"Management {managementId}",
                Devices = [new DeviceSelect { Id = deviceId, Name = $"Gateway {deviceId}" }]
            };
        }

        private static DeviceFilter CreateDeviceFilter()
        {
            ManagementSelect visible = CreateManagement(1, 11);
            visible.Devices.Add(new DeviceSelect { Id = 12, Visible = false });
            ManagementSelect invisible = CreateManagement(2, 21);
            invisible.Visible = false;
            return new DeviceFilter { Managements = [visible, invisible] };
        }

        private IRenderedComponent<SettingsTenants> RenderPage(BunitContext context)
        {
            Action<Exception?, string, string, bool> displayMessage = (exception, title, message, error) => messages.Add((exception, title, message, error));
            Task<AuthenticationState> authState = context.Services.GetRequiredService<AuthenticationStateProvider>().GetAuthenticationStateAsync();
            return context.Render<SettingsTenants>(parameters => parameters
                .AddCascadingValue(displayMessage)
                .AddCascadingValue(authState));
        }

        private static BunitContext CreatePageContext(ApiConnection apiConn, TenantMiddlewareHandler middleware, string role, out SimulatedUserConfig userConfig)
        {
            BunitContext context = CreateContext(role, out userConfig);
            TestMiddlewareClient middlewareClient = new();
            middlewareClient.UseHandler(middleware);
            context.Services.AddSingleton(apiConn);
            context.Services.AddSingleton<MiddlewareClient>(middlewareClient);
            return context;
        }

        private static List<IElement> FindButtons(IRenderedComponent<SettingsTenants> page, string text)
        {
            return [.. page.FindAll("button").Where(button => button.TextContent.Trim() == text)];
        }

        private static IElement FindSaveDevicesButton(IRenderedComponent<SettingsTenants> page, SimulatedUserConfig userConfig)
        {
            return page.FindAll("button.btn-success").Single(button => button.TextContent.Trim() == userConfig.GetText("save"));
        }

        private static MethodInfo GetMethod(string name)
        {
            return typeof(SettingsTenants).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(typeof(SettingsTenants).FullName, name);
        }

        private static async Task InvokePrivateTask(SettingsTenants page, string name, params object?[] args)
        {
            await (Task)GetMethod(name).Invoke(page, args)!;
        }

        private static T GetField<T>(SettingsTenants page, string name)
        {
            FieldInfo field = typeof(SettingsTenants).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingFieldException(typeof(SettingsTenants).FullName, name);
            return (T)field.GetValue(page)!;
        }

        private static void SetField<T>(SettingsTenants page, string name, T value)
        {
            FieldInfo field = typeof(SettingsTenants).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingFieldException(typeof(SettingsTenants).FullName, name);
            field.SetValue(page, value);
        }

        private static BunitContext CreateContext(string role, out SimulatedUserConfig userConfig)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new MonitoringTestAuthStateProvider(role));
            context.Services.AddScoped<DomEventService>();
            userConfig = new SimulatedUserConfig { ModIconify = false };
            userConfig.User.Roles = [role];
            context.Services.AddSingleton<UserConfig>(userConfig);
            return context;
        }
        /// <summary>
        /// API connection answering the user, network, device and device mapping queries of the tenant settings page.
        /// </summary>
        private sealed class SettingsTenantsTestApiConn : SimulatedApiConnection
        {
            public List<UiUser> Users { get; } = [];
            public List<NwObjectElement> TenantNetworks { get; } = [];
            public List<ManagementSelect> Devices { get; set; } = [];
            public Tenant TenantDevices { get; set; } = new();
            public string? ThrowOnQuery { get; set; }
            public List<string> Queries { get; } = [];

            public int CountQueries(string query)
            {
                return Queries.Count(sentQuery => sentQuery == query);
            }

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                Queries.Add(query);
                if (query == ThrowOnQuery)
                {
                    throw new InvalidOperationException($"Simulated failure of {query}");
                }
                return Task.FromResult((QueryResponseType)Answer(query));
            }

            private object Answer(string query)
            {
                if (query == AuthQueries.getUsers)
                {
                    return Users;
                }
                if (query == AuthQueries.getTenantNetworks)
                {
                    return new List<NwObjectElement>(TenantNetworks);
                }
                if (query == DeviceQueries.getDevicesByManagement)
                {
                    return Devices;
                }
                if (query == AuthQueries.getTenants)
                {
                    return new List<Tenant> { TenantDevices };
                }
                if (query == AuthQueries.deleteTenantNetwork)
                {
                    return new ReturnId();
                }
                if (IsMappingWrite(query))
                {
                    return new ReturnIdWrapper { ReturnIds = [new ReturnId()] };
                }
                throw new NotImplementedException($"Unhandled query {query}");
            }

            private static bool IsMappingWrite(string query)
            {
                return query == AuthQueries.addTenantNetwork
                    || query == AuthQueries.deleteAllGatewaysOfTenant
                    || query == AuthQueries.deleteAllManagementsOfTenant
                    || query == AuthQueries.addTenantToManagement
                    || query == AuthQueries.addTenantToGateway;
            }
        }
    }
    internal class UiSettingsTenantsApiConn(Tenant tenant) : SimulatedApiConnection
    {
        public string? LastQuery { get; private set; }

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            LastQuery = query;
            if (typeof(QueryResponseType) == typeof(List<Tenant>))
            {
                return Task.FromResult((QueryResponseType)(object)new List<Tenant> { tenant });
            }
            return base.SendQueryAsync<QueryResponseType>(query, variables, operationName, chunkingOptions);
        }
    }
}
