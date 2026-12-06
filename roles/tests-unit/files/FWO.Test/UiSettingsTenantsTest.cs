using AngleSharp.Dom;
using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Report;
using System.Reflection;
using FWO.Middleware.Client;
using FWO.Test.Mocks;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Tests that admins and auditors can open the tenant dialogs, while only admins can save.
    /// </summary>
    [TestFixture]
    internal class UiSettingsTenantsTest
    {
        [TestCase(Roles.Auditor, false)]
        [TestCase(Roles.Admin, true)]
        public async Task AddTenantOpensForAdminAndAuditorButOnlyAdminCanSave(string role, bool writeAllowed)
        {
            await using BunitContext context = CreateContext(role, out SimulatedUserConfig userConfig);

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
            await using BunitContext context = CreateContext(Roles.Admin, out _, api);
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

        private static BunitContext CreateContext(string role, out SimulatedUserConfig userConfig, ApiConnection? apiConnection = null)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new MonitoringTestAuthStateProvider(role));
            context.Services.AddSingleton<ApiConnection>(apiConnection ?? new SimulatedApiConnection());
            context.Services.AddSingleton<MiddlewareClient>(new TestMiddlewareClient());
            context.Services.AddScoped<DomEventService>();
            userConfig = new SimulatedUserConfig { ModIconify = false };
            userConfig.User.Roles = [role];
            context.Services.AddSingleton<UserConfig>(userConfig);
            return context;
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
