using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Middleware.Client;
using FWO.Ui.Pages.Monitoring;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

namespace FWO.Test
{
    [TestFixture]
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    public class UiMonitoringLogPagesTest
    {
        private static T GetPrivateField<T>(object component, string fieldName)
        {
            FieldInfo? field = component.GetType().GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
            if (field == null)
            {
                throw new MissingFieldException(component.GetType().FullName, fieldName);
            }
            return (T)field.GetValue(component)!;
        }

        private static void SetPrivateField(object component, string fieldName, object? value)
        {
            FieldInfo? field = component.GetType().GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
            if (field == null)
            {
                throw new MissingFieldException(component.GetType().FullName, fieldName);
            }
            field.SetValue(component, value);
        }

        private static T GetPrivateProperty<T>(object component, string propertyName)
        {
            PropertyInfo? property = component.GetType().GetProperty(propertyName, BindingFlags.NonPublic | BindingFlags.Instance);
            if (property == null)
            {
                throw new MissingMemberException(component.GetType().FullName, propertyName);
            }
            return (T)property.GetValue(component)!;
        }

        private static void SetPrivateProperty(object component, string propertyName, object? value)
        {
            PropertyInfo? property = component.GetType().GetProperty(propertyName, BindingFlags.NonPublic | BindingFlags.Instance);
            if (property == null)
            {
                throw new MissingMemberException(component.GetType().FullName, propertyName);
            }
            property.SetValue(component, value);
        }

        private static async Task InvokePrivateAsync(object component, string methodName, params object?[] parameters)
        {
            MethodInfo? method = component.GetType().GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance);
            if (method == null)
            {
                throw new MissingMethodException(component.GetType().FullName, methodName);
            }
            await (Task)method.Invoke(component, parameters)!;
        }

        private static MonitorTestApiConn RenderApiConn()
        {
            return new MonitorTestApiConn();
        }

        private static TestSetup<TComponent> RenderComponent<TComponent>(MonitorTestApiConn apiConn, UserConfig? userConfig = null)
            where TComponent : class, IComponent
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new MonitoringTestAuthStateProvider(Roles.Admin));
            context.Services.AddSingleton<ApiConnection>(apiConn);
            context.Services.AddSingleton(new MiddlewareClient("http://localhost/"));
            context.Services.AddSingleton<UserConfig>(userConfig ?? new SimulatedUserConfig());

            IRenderedComponent<CascadingAuthenticationState> component = context.Render<CascadingAuthenticationState>(parameters =>
                parameters.AddChildContent<TComponent>());
            IRenderedComponent<TComponent> renderedComponent = component.FindComponent<TComponent>();
            return new TestSetup<TComponent>(context, renderedComponent.Instance, renderedComponent);
        }

        [Test]
        public void MonitorAll_LoadsLogEntries()
        {
            MonitorTestApiConn apiConn = RenderApiConn();
            apiConn.LogEntries.Add(CreateLogEntry(2, "monitor"));
            apiConn.LogEntries.Add(CreateLogEntry(1, "monitor"));

            using TestSetup<MonitorAll> setup = RenderComponent<MonitorAll>(apiConn);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.LogQueryCount, Is.EqualTo(1));
                Assert.That(apiConn.LastQuery, Is.EqualTo(MonitorQueries.getLogEntrys));
                Assert.That(GetPrivateField<List<LogEntry>>(setup.Component, "logEntrys"), Has.Count.EqualTo(2));
                Assert.That(GetPrivateField<bool>(setup.Component, "InitComplete"), Is.True);
            });
        }

        /// <summary>Exercise the actual BlazorTable filter and keep the original timestamp as the sort key.</summary>
        [Test]
        public async Task MonitorAllFiltersTheDisplayedDayAndRetainsUtcSorting()
        {
            MonitorTestApiConn api = RenderApiConn();
            LogEntry entry = CreateLogEntry(1, "monitor");
            entry.Timestamp = new DateTime(2026, 7, 14, 22, 30, 0, DateTimeKind.Utc);
            api.LogEntries.Add(entry);
            SimulatedUserConfig config = new() { UserTimeZone = "Europe/Berlin", InstallationTimeZone = "America/New_York" };
            using TestSetup<MonitorAll> setup = RenderComponent<MonitorAll>(api, config);
            var column = setup.Rendered.FindComponents<BlazorTable.Column<LogEntry>>().Single(c => c.Instance.Title == config.GetText("timestamp"));
            await setup.Rendered.InvokeAsync(() => column.Instance.ToggleFilter());
            var editor = setup.Rendered.FindComponent<DisplayDateFilter<LogEntry>>();
            Assert.That(setup.Rendered.FindAll("input[type=date]"), Has.Count.EqualTo(1));
            editor.Find("input[type=text]").Focus();
            string onOrAfter = config.GetText("filter_op_greater_than_or_equal");
            editor.FindAll("button.dropdown-item").Single(option => option.TextContent.Trim() == onOrAfter).Click();
            editor.Find("input[type=date]").Change("2026-07-15");
            setup.Rendered.Find(".popover-body button.btn-primary").Click();

            Assert.That(column.Instance.Filter.Compile()(entry), Is.True);
            Assert.That(column.Instance.Filter.Compile()(new LogEntry { Timestamp = entry.Timestamp.AddHours(-1) }), Is.False);
            Assert.That(column.Instance.Filter.Compile()(new LogEntry { Timestamp = entry.Timestamp.AddDays(1) }), Is.True);
            Assert.That(column.Instance.Field.Compile()(entry), Is.EqualTo(entry.Timestamp));
            await setup.Rendered.InvokeAsync(() => column.Instance.ToggleFilter());
            Assert.That(setup.Rendered.Find("input[type=date]").GetAttribute("value"), Is.EqualTo("2026-07-15"));
            Assert.That(setup.Rendered.Find(".popover-body input[type=text]").GetAttribute("value"), Is.EqualTo(onOrAfter));
        }

        [Test]
        public async Task MonitorAll_UpdatesPageSizeThroughComponentCallback()
        {
            using TestSetup<MonitorAll> setup = RenderComponent<MonitorAll>(RenderApiConn());

            await setup.Rendered.InvokeAsync(() => setup.Rendered.FindComponent<PageSizeComponent>().Instance.PageSizeCallback.InvokeAsync(35));

            Assert.That(GetPrivateProperty<int>(setup.Component, "PageSize"), Is.EqualTo(35));
        }

        [Test]
        public void MonitorAll_ShowsLoadingWhenQueryFails()
        {
            MonitorTestApiConn apiConn = RenderApiConn();
            apiConn.FailQuery = MonitorQueries.getLogEntrys;

            using TestSetup<MonitorAll> setup = RenderComponent<MonitorAll>(apiConn);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.LastQuery, Is.EqualTo(MonitorQueries.getLogEntrys));
                Assert.That(GetPrivateField<bool>(setup.Component, "InitComplete"), Is.False);
                Assert.That(setup.Rendered.FindComponents<Loading>(), Has.Count.EqualTo(1));
            });
        }

        [Test]
        public void MonitorEmailLog_LoadsNotificationLogEntries()
        {
            MonitorTestApiConn apiConn = RenderApiConn();
            apiConn.NotificationLogEntries.Add(CreateNotificationLogEntry("InterfaceRequest", "to@example.test"));

            using TestSetup<MonitorEmailLog> setup = RenderComponent<MonitorEmailLog>(apiConn);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.NotificationLogQueryCount, Is.EqualTo(1));
                Assert.That(apiConn.LastQuery, Is.EqualTo(MonitorQueries.getNotificationLogEntrys));
                Assert.That(apiConn.NotificationLogLimit, Is.EqualTo(21));
                Assert.That(apiConn.NotificationLogOffset, Is.Zero);
                Assert.That(GetPrivateField<List<NotificationLogEntry>>(setup.Component, "notificationLogEntries"), Has.Count.EqualTo(1));
                Assert.That(GetPrivateField<bool>(setup.Component, "InitComplete"), Is.True);
                Assert.That(setup.Rendered.Find("label[for='dropdown-input-notification-log-type']"), Is.Not.Null);
                Assert.That(setup.Rendered.Find("#dropdown-input-notification-log-type"), Is.Not.Null);
                Assert.That(setup.Rendered.Find("label[for='dropdown-input-notification-log-status']"), Is.Not.Null);
                Assert.That(setup.Rendered.Find("#dropdown-input-notification-log-status"), Is.Not.Null);
            });
            Dropdown<string> typeDropdown = setup.Rendered.FindComponents<Dropdown<string>>()
                .Single(dropdown => dropdown.Instance.Id == "notification-log-type").Instance;
            Dropdown<string> statusDropdown = setup.Rendered.FindComponents<Dropdown<string>>()
                .Single(dropdown => dropdown.Instance.Id == "notification-log-status").Instance;
            Assert.Multiple(() =>
            {
                Assert.That(typeDropdown.Elements, Does.Contain("InterfaceRequest"));
                Assert.That(typeDropdown.Elements, Does.Not.Contain("None"));
            });
            setup.Rendered.Find("#dropdown-input-notification-log-type").Focus();
            Assert.That(setup.Rendered.FindAll("button.dropdown-item").Select(item => item.TextContent.Trim()),
                Does.Contain("Interface notification"));
            setup.Rendered.Find("#dropdown-input-notification-log-status").Focus();
            Assert.That(setup.Rendered.FindAll("button.dropdown-item").Select(item => item.TextContent.Trim()),
                Does.Contain("Failed notification"));
            foreach (IRenderedComponent<Dropdown<string>> dropdown in setup.Rendered.FindComponents<Dropdown<string>>())
            {
                dropdown.Find("input").Focus();
            }
            Assert.That(setup.Rendered.FindAll("button.dropdown-item"), Is.Not.Empty);
        }

        [Test]
        public void MonitorEmailLog_ShowsTimestampAndDeadlineInTheZoneAndFormatOfTheUser()
        {
            MonitorTestApiConn apiConn = RenderApiConn();
            NotificationLogEntry entry = CreateNotificationLogEntry("InterfaceRequest", "to@example.test");
            entry.Timestamp = new DateTimeOffset(2026, 12, 14, 16, 30, 0, TimeSpan.Zero);
            entry.Deadline = new DateTimeOffset(2026, 12, 15, 5, 0, 0, TimeSpan.Zero);
            apiConn.NotificationLogEntries.Add(entry);
            SimulatedUserConfig userConfig = new()
            {
                InstallationTimeZone = "Europe/Berlin",
                UserTimeZone = "America/New_York",
                DateTimeFormat = "mdy"
            };

            using TestSetup<MonitorEmailLog> setup = RenderComponent<MonitorEmailLog>(apiConn, userConfig);

            Assert.Multiple(() =>
            {
                Assert.That(setup.Rendered.Markup, Does.Contain("12/14/2026 11:30:00 AM -05:00"));
                Assert.That(setup.Rendered.Markup, Does.Contain("12/15/2026 12:00:00 AM -05:00"));
            });
        }

        [Test]
        public void MonitorEmailLog_AppliesNotificationLogFilters()
        {
            MonitorTestApiConn apiConn = RenderApiConn();

            using TestSetup<MonitorEmailLog> setup = RenderComponent<MonitorEmailLog>(apiConn);

            SetPrivateField(setup.Component, "notificationIdFilter", 42);
            SetPrivateField(setup.Component, "notificationTypeFilter", "InterfaceRequest");
            SetPrivateField(setup.Component, "statusFilter", "Failed");
            SetPrivateField(setup.Component, "errorFilter", "timeout");
            MethodInfo buildWhereFilter = setup.Component.GetType().GetMethod("BuildWhereFilter", BindingFlags.NonPublic | BindingFlags.Instance)!;
            Dictionary<string, object> where = (Dictionary<string, object>)buildWhereFilter.Invoke(setup.Component, null)!;
            Assert.Multiple(() =>
            {
                Assert.That(GetFilterValue(where, "notification_id"), Is.EqualTo(42));
                Assert.That(GetFilterValue(where, "notification_type"), Is.EqualTo("InterfaceRequest"));
                Assert.That(GetFilterValue(where, "status"), Is.EqualTo("Failed"));
                Assert.That(GetFilterValue(where, "error"), Is.EqualTo("%timeout%"));
            });
        }

        [Test]
        public void MonitorEmailLog_EscapesErrorLikeWildcards()
        {
            MonitorTestApiConn apiConn = RenderApiConn();

            using TestSetup<MonitorEmailLog> setup = RenderComponent<MonitorEmailLog>(apiConn);

            SetPrivateField(setup.Component, "errorFilter", "folder_100%\\done");
            MethodInfo buildWhereFilter = setup.Component.GetType().GetMethod("BuildWhereFilter", BindingFlags.NonPublic | BindingFlags.Instance)!;
            Dictionary<string, object> where = (Dictionary<string, object>)buildWhereFilter.Invoke(setup.Component, null)!;

            Assert.That(GetFilterValue(where, "error"), Is.EqualTo("%folder\\_100\\%\\\\done%"));
        }

        [Test]
        public async Task MonitorEmailLog_PaginatesAndUpdatesPageSize()
        {
            MonitorTestApiConn apiConn = RenderApiConn();
            AddNotificationLogEntries(apiConn, 21);

            using TestSetup<MonitorEmailLog> setup = RenderComponent<MonitorEmailLog>(apiConn);

            await InvokePrivateAsync(setup.Component, "NextPage");
            Assert.That(GetPrivateProperty<int>(setup.Component, "CurrentPage"), Is.EqualTo(1));
            Assert.That(apiConn.NotificationLogOffset, Is.EqualTo(20));

            await InvokePrivateAsync(setup.Component, "PreviousPage");
            Assert.That(GetPrivateProperty<int>(setup.Component, "CurrentPage"), Is.Zero);
            Assert.That(apiConn.NotificationLogOffset, Is.Zero);

            await InvokePrivateAsync(setup.Component, "UpdatePageSize", 10);
            Assert.That(GetPrivateProperty<int>(setup.Component, "PageSize"), Is.EqualTo(10));
            Assert.That(GetPrivateField<List<NotificationLogEntry>>(setup.Component, "notificationLogEntries"), Has.Count.EqualTo(10));
            int queryCountAfterPageSizeUpdate = apiConn.NotificationLogQueryCount;

            await InvokePrivateAsync(setup.Component, "UpdatePageSize", 10);
            Assert.That(apiConn.NotificationLogQueryCount, Is.EqualTo(queryCountAfterPageSizeUpdate));

            await InvokePrivateAsync(setup.Component, "UpdatePageSize", 0);
            Assert.That(GetPrivateProperty<int>(setup.Component, "PageSize"), Is.EqualTo(20));
        }

        [Test]
        public async Task MonitorEmailLog_ApplyAndClearFiltersResetPage()
        {
            MonitorTestApiConn apiConn = RenderApiConn();

            using TestSetup<MonitorEmailLog> setup = RenderComponent<MonitorEmailLog>(apiConn);

            SetPrivateField(setup.Component, "notificationIdFilter", 42);
            SetPrivateField(setup.Component, "notificationTypeFilter", "InterfaceRequest");
            SetPrivateField(setup.Component, "statusFilter", "Failed");
            SetPrivateField(setup.Component, "errorFilter", "timeout");
            SetPrivateProperty(setup.Component, "CurrentPage", 2);

            await InvokePrivateAsync(setup.Component, "ApplyFilters");
            Assert.That(GetPrivateProperty<int>(setup.Component, "CurrentPage"), Is.Zero);
            Assert.That(apiConn.NotificationLogQueryCount, Is.EqualTo(2));

            await InvokePrivateAsync(setup.Component, "ClearFilters");
            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<int?>(setup.Component, "notificationIdFilter"), Is.Null);
                Assert.That(GetPrivateField<string?>(setup.Component, "notificationTypeFilter"), Is.Null);
                Assert.That(GetPrivateField<string?>(setup.Component, "statusFilter"), Is.Null);
                Assert.That(GetPrivateField<string>(setup.Component, "errorFilter"), Is.Empty);
                Assert.That(GetPrivateProperty<int>(setup.Component, "CurrentPage"), Is.Zero);
                Assert.That(apiConn.NotificationLogQueryCount, Is.EqualTo(3));
            });
        }

        [Test]
        public async Task MonitorEmailLog_DoesNothingAtPaginationBoundaries()
        {
            MonitorTestApiConn apiConn = RenderApiConn();

            using TestSetup<MonitorEmailLog> setup = RenderComponent<MonitorEmailLog>(apiConn);
            int initialQueryCount = apiConn.NotificationLogQueryCount;

            await InvokePrivateAsync(setup.Component, "PreviousPage");
            await InvokePrivateAsync(setup.Component, "NextPage");

            Assert.That(apiConn.NotificationLogQueryCount, Is.EqualTo(initialQueryCount));
        }

        [Test]
        public void MonitorEmailLog_HandlesNotificationLogQueryFailure()
        {
            MonitorTestApiConn apiConn = RenderApiConn();
            apiConn.ThrowNotificationLogQuery = true;

            using TestSetup<MonitorEmailLog> setup = RenderComponent<MonitorEmailLog>(apiConn);

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<bool>(setup.Component, "InitComplete"), Is.False);
                Assert.That(apiConn.NotificationLogQueryCount, Is.EqualTo(1));
            });
        }

        private static object GetFilterValue(Dictionary<string, object> where, string fieldName)
        {
            Dictionary<string, object> filter = (Dictionary<string, object>)where[fieldName];
            return filter.Values.Single();
        }

        private static void AddNotificationLogEntries(MonitorTestApiConn apiConn, int count)
        {
            for (int index = 0; index < count; index++)
            {
                apiConn.NotificationLogEntries.Add(CreateNotificationLogEntry("InterfaceRequest", $"to{index}@example.test"));
            }
        }

        [Test]
        public void MonitorAlerts_LoadsAlertsUsersAndManagements()
        {
            MonitorTestApiConn apiConn = RenderApiConn();
            apiConn.Alerts.Add(CreateAlert(1));
            Alert matchedAlert = CreateAlert(2);
            matchedAlert.AcknowledgedBy = 42;
            matchedAlert.ManagementId = 7;
            apiConn.Alerts.Add(matchedAlert);
            apiConn.UiUsers.Add(CreateUiUser(42, "user"));
            apiConn.Managements.Add(CreateManagement(7, "mgm"));

            using TestSetup<MonitorAlerts> setup = RenderComponent<MonitorAlerts>(apiConn);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.AlertQueryCount, Is.EqualTo(1));
                Assert.That(apiConn.UserQueryCount, Is.EqualTo(1));
                Assert.That(apiConn.ManagementQueryCount, Is.EqualTo(1));
                Assert.That(apiConn.LastQueries, Does.Contain(MonitorQueries.getAlerts));
                Assert.That(apiConn.LastQueries, Does.Contain(AuthQueries.getUsers));
                Assert.That(apiConn.LastQueries, Does.Contain(DeviceQueries.getAllManagementNames));
                Assert.That(GetPrivateField<List<Alert>>(setup.Component, "alertEntrys"), Has.Count.EqualTo(2));
                Assert.That(GetPrivateField<List<UiUser>>(setup.Component, "uiUsers"), Has.Count.EqualTo(1));
                Assert.That(GetPrivateField<List<Management>>(setup.Component, "managements"), Has.Count.EqualTo(1));
                Assert.That(GetPrivateField<bool>(setup.Component, "InitComplete"), Is.True);
                Assert.That(setup.Rendered.Markup, Does.Contain("mgm"));
                Assert.That(setup.Rendered.Markup, Does.Contain("user"));
            });
        }

        [Test]
        public async Task MonitorAlerts_UpdatesPageSizeThroughComponentCallback()
        {
            using TestSetup<MonitorAlerts> setup = RenderComponent<MonitorAlerts>(RenderApiConn());

            await setup.Rendered.InvokeAsync(() => setup.Rendered.FindComponent<PageSizeComponent>().Instance.PageSizeCallback.InvokeAsync(35));

            Assert.That(GetPrivateProperty<int>(setup.Component, "PageSize"), Is.EqualTo(35));
        }

        [Test]
        public void MonitorAlerts_ShowsLoadingWhenManagementQueryFails()
        {
            MonitorTestApiConn apiConn = RenderApiConn();
            apiConn.FailQuery = DeviceQueries.getAllManagementNames;

            using TestSetup<MonitorAlerts> setup = RenderComponent<MonitorAlerts>(apiConn);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.AlertQueryCount, Is.EqualTo(1));
                Assert.That(apiConn.UserQueryCount, Is.EqualTo(1));
                Assert.That(apiConn.LastQuery, Is.EqualTo(DeviceQueries.getAllManagementNames));
                Assert.That(GetPrivateField<bool>(setup.Component, "InitComplete"), Is.False);
                Assert.That(setup.Rendered.FindComponents<Loading>(), Has.Count.EqualTo(1));
            });
        }

        [Test]
        public void MonitorImportLog_LoadsImportLogEntries()
        {
            MonitorTestApiConn apiConn = RenderApiConn();
            apiConn.LogEntries.Add(CreateLogEntry(11, "import"));

            using TestSetup<MonitorImportLog> setup = RenderComponent<MonitorImportLog>(apiConn);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.LogQueryCount, Is.EqualTo(1));
                Assert.That(apiConn.LastQuery, Is.EqualTo(MonitorQueries.getImportLogEntrys));
                Assert.That(GetPrivateField<List<LogEntry>>(setup.Component, "logEntrys"), Has.Count.EqualTo(1));
                Assert.That(GetPrivateField<bool>(setup.Component, "InitComplete"), Is.True);
            });
        }

        [Test]
        public async Task MonitorImportLog_UpdatesPageSizeThroughComponentCallback()
        {
            using TestSetup<MonitorImportLog> setup = RenderComponent<MonitorImportLog>(RenderApiConn());

            await setup.Rendered.InvokeAsync(() => setup.Rendered.FindComponent<PageSizeComponent>().Instance.PageSizeCallback.InvokeAsync(35));

            Assert.That(GetPrivateProperty<int>(setup.Component, "PageSize"), Is.EqualTo(35));
        }

        [Test]
        public void MonitorImportLog_ShowsLoadingWhenQueryFails()
        {
            MonitorTestApiConn apiConn = RenderApiConn();
            apiConn.FailQuery = MonitorQueries.getImportLogEntrys;

            using TestSetup<MonitorImportLog> setup = RenderComponent<MonitorImportLog>(apiConn);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.LastQuery, Is.EqualTo(MonitorQueries.getImportLogEntrys));
                Assert.That(GetPrivateField<bool>(setup.Component, "InitComplete"), Is.False);
                Assert.That(setup.Rendered.FindComponents<Loading>(), Has.Count.EqualTo(1));
            });
        }

        [Test]
        public void MonitorAppDataImportLog_UsesAppDataSource()
        {
            MonitorTestApiConn apiConn = RenderApiConn();
            apiConn.LogEntries.Add(CreateLogEntry(21, GlobalConst.kImportAppData));

            using TestSetup<MonitorAppDataImportLog> setup = RenderComponent<MonitorAppDataImportLog>(apiConn);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.LogQueryCount, Is.EqualTo(1));
                Assert.That(apiConn.LastQuery, Is.EqualTo(MonitorQueries.getDataImportLogEntrys));
                Assert.That(apiConn.LastSource, Is.EqualTo(GlobalConst.kImportAppData));
                Assert.That(GetPrivateField<List<LogEntry>>(setup.Component, "logEntrys"), Has.Count.EqualTo(1));
                Assert.That(GetPrivateField<bool>(setup.Component, "InitComplete"), Is.True);
            });
        }

        [Test]
        public async Task MonitorAppDataImportLog_UpdatesPageSizeThroughComponentCallback()
        {
            using TestSetup<MonitorAppDataImportLog> setup = RenderComponent<MonitorAppDataImportLog>(RenderApiConn());

            await setup.Rendered.InvokeAsync(() => setup.Rendered.FindComponent<PageSizeComponent>().Instance.PageSizeCallback.InvokeAsync(35));

            Assert.That(GetPrivateProperty<int>(setup.Component, "PageSize"), Is.EqualTo(35));
        }

        [Test]
        public void MonitorAppDataImportLog_ShowsLoadingWhenQueryFails()
        {
            MonitorTestApiConn apiConn = RenderApiConn();
            apiConn.FailQuery = MonitorQueries.getDataImportLogEntrys;

            using TestSetup<MonitorAppDataImportLog> setup = RenderComponent<MonitorAppDataImportLog>(apiConn);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.LastSource, Is.EqualTo(GlobalConst.kImportAppData));
                Assert.That(GetPrivateField<bool>(setup.Component, "InitComplete"), Is.False);
                Assert.That(setup.Rendered.FindComponents<Loading>(), Has.Count.EqualTo(1));
            });
        }

        [Test]
        public void MonitorAreaIpDataImportLog_UsesAreaSubnetSource()
        {
            MonitorTestApiConn apiConn = RenderApiConn();
            apiConn.LogEntries.Add(CreateLogEntry(31, GlobalConst.kImportAreaSubnetData));

            using TestSetup<MonitorAreaIpDataImportLog> setup = RenderComponent<MonitorAreaIpDataImportLog>(apiConn);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.LogQueryCount, Is.EqualTo(1));
                Assert.That(apiConn.LastQuery, Is.EqualTo(MonitorQueries.getDataImportLogEntrys));
                Assert.That(apiConn.LastSource, Is.EqualTo(GlobalConst.kImportAreaSubnetData));
                Assert.That(GetPrivateField<List<LogEntry>>(setup.Component, "logEntrys"), Has.Count.EqualTo(1));
                Assert.That(GetPrivateField<bool>(setup.Component, "InitComplete"), Is.True);
            });
        }

        [Test]
        public async Task MonitorAreaIpDataImportLog_UpdatesPageSizeThroughComponentCallback()
        {
            using TestSetup<MonitorAreaIpDataImportLog> setup = RenderComponent<MonitorAreaIpDataImportLog>(RenderApiConn());

            await setup.Rendered.InvokeAsync(() => setup.Rendered.FindComponent<PageSizeComponent>().Instance.PageSizeCallback.InvokeAsync(35));

            Assert.That(GetPrivateProperty<int>(setup.Component, "PageSize"), Is.EqualTo(35));
        }

        [Test]
        public void MonitorAreaIpDataImportLog_ShowsLoadingWhenQueryFails()
        {
            MonitorTestApiConn apiConn = RenderApiConn();
            apiConn.FailQuery = MonitorQueries.getDataImportLogEntrys;

            using TestSetup<MonitorAreaIpDataImportLog> setup = RenderComponent<MonitorAreaIpDataImportLog>(apiConn);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.LastSource, Is.EqualTo(GlobalConst.kImportAreaSubnetData));
                Assert.That(GetPrivateField<bool>(setup.Component, "InitComplete"), Is.False);
                Assert.That(setup.Rendered.FindComponents<Loading>(), Has.Count.EqualTo(1));
            });
        }

        private static LogEntry CreateLogEntry(long id, string source)
        {
            return new LogEntry
            {
                Id = id,
                Source = source,
                Severity = 1,
                Timestamp = new DateTime(2026, 1, 1, 12, 0, 0),
                Description = "desc"
            };
        }

        private static NotificationLogEntry CreateNotificationLogEntry(string notificationType, string to)
        {
            return new NotificationLogEntry
            {
                Timestamp = new DateTimeOffset(new DateTime(2026, 1, 1, 12, 0, 0), TimeSpan.Zero),
                NotificationId = 1,
                NotificationType = notificationType,
                To = to,
                Cc = "",
                Bcc = "",
                Subject = "subject"
            };
        }

        private static Alert CreateAlert(long id)
        {
            return new Alert
            {
                Id = id,
                Source = "source",
                Title = "title",
                Description = "description",
                Timestamp = new DateTime(2026, 1, 1, 12, 0, 0)
            };
        }

        private static UiUser CreateUiUser(int id, string name)
        {
            return new UiUser
            {
                DbId = id,
                Name = name
            };
        }

        private static Management CreateManagement(int id, string name)
        {
            return new Management
            {
                Id = id,
                Name = name
            };
        }
    }

    internal sealed class MonitorTestApiConn : SimulatedApiConnection
    {
        public List<LogEntry> LogEntries { get; } = [];
        public List<NotificationLogEntry> NotificationLogEntries { get; } = [];
        public List<Alert> Alerts { get; } = [];
        public List<UiUser> UiUsers { get; } = [];
        public List<Management> Managements { get; } = [];
        public List<string> LastQueries { get; } = [];

        public int LogQueryCount { get; private set; }
        public int NotificationLogQueryCount { get; private set; }
        public int NotificationLogLimit { get; private set; }
        public int NotificationLogOffset { get; private set; }
        public int AlertQueryCount { get; private set; }
        public int UserQueryCount { get; private set; }
        public int ManagementQueryCount { get; private set; }
        public string? LastQuery { get; private set; }
        public string? LastSource { get; private set; }
        public bool ThrowNotificationLogQuery { get; set; }
        public string? FailQuery { get; set; }

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            LastQueries.Add(query);
            LastQuery = query;

            if (query == FailQuery)
            {
                if (query == MonitorQueries.getDataImportLogEntrys)
                {
                    LastSource = GetVariable<string>(variables, "source");
                }
                throw new InvalidOperationException("monitor query failed");
            }

            if (typeof(QueryResponseType) == typeof(List<LogEntry>) && query == MonitorQueries.getLogEntrys)
            {
                LogQueryCount++;
                return Task.FromResult((QueryResponseType)(object)LogEntries);
            }

            if (typeof(QueryResponseType) == typeof(List<LogEntry>) && query == MonitorQueries.getImportLogEntrys)
            {
                LogQueryCount++;
                return Task.FromResult((QueryResponseType)(object)LogEntries);
            }

            if (typeof(QueryResponseType) == typeof(List<NotificationLogEntry>) && query == MonitorQueries.getNotificationLogEntrys)
            {
                NotificationLogQueryCount++;
                if (ThrowNotificationLogQuery)
                {
                    throw new InvalidOperationException("notification log query failed");
                }
                NotificationLogLimit = GetVariable<int>(variables, "limit");
                NotificationLogOffset = GetVariable<int>(variables, "offset");
                return Task.FromResult((QueryResponseType)(object)NotificationLogEntries);
            }

            if (typeof(QueryResponseType) == typeof(List<LogEntry>) && query == MonitorQueries.getDataImportLogEntrys)
            {
                LogQueryCount++;
                LastSource = GetVariable<string>(variables, "source");
                return Task.FromResult((QueryResponseType)(object)LogEntries);
            }

            if (typeof(QueryResponseType) == typeof(List<Alert>) && query == MonitorQueries.getAlerts)
            {
                AlertQueryCount++;
                return Task.FromResult((QueryResponseType)(object)Alerts);
            }

            if (typeof(QueryResponseType) == typeof(List<UiUser>) && query == AuthQueries.getUsers)
            {
                UserQueryCount++;
                return Task.FromResult((QueryResponseType)(object)UiUsers);
            }

            if (typeof(QueryResponseType) == typeof(List<Management>) && (query == DeviceQueries.getManagementNames || query == DeviceQueries.getAllManagementNames))
            {
                ManagementQueryCount++;
                return Task.FromResult((QueryResponseType)(object)Managements);
            }

            throw new NotImplementedException();
        }

        private static TValue GetVariable<TValue>(object? variables, string propertyName)
        {
            PropertyInfo? property = variables?.GetType().GetProperty(propertyName);
            if (property == null)
            {
                throw new MissingMemberException(variables?.GetType().FullName, propertyName);
            }

            return (TValue)property.GetValue(variables)!;
        }
    }

    internal sealed record TestSetup<TComponent>(BunitContext Context, TComponent Component, IRenderedComponent<TComponent> Rendered) : IDisposable
        where TComponent : class, IComponent
    {
        public void Dispose()
        {
            Context.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }
}
