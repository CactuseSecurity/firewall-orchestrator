using AngleSharp.Dom;
using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Generic;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System;
using System.Reflection;
using System.Linq;

namespace FWO.Test
{
    [TestFixture]
    [NonParallelizable]
    internal class UiSettingsResponsiblesTest
    {
        private readonly List<(Exception? Exception, string Title, string Message, bool Error)> messages = [];

        [SetUp]
        public void SetUp()
        {
            messages.Clear();
        }

        private static MethodInfo GetPrivateMethod(string name)
        {
            return typeof(SettingsResponsibles).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(typeof(SettingsResponsibles).FullName, name);
        }

        private static void SetPrivateField<T>(SettingsResponsibles component, string fieldName, T value)
        {
            FieldInfo? field = typeof(SettingsResponsibles).GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
            if (field == null)
            {
                throw new MissingFieldException(typeof(SettingsResponsibles).FullName, fieldName);
            }
            field.SetValue(component, value);
        }

        private static T GetPrivateField<T>(SettingsResponsibles component, string fieldName)
        {
            FieldInfo? field = typeof(SettingsResponsibles).GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
            if (field == null)
            {
                throw new MissingFieldException(typeof(SettingsResponsibles).FullName, fieldName);
            }
            return (T)field.GetValue(component)!;
        }

        private static void SetInjectedUserConfig(SettingsResponsibles component, UserConfig userConfig)
        {
            PropertyInfo? prop = typeof(SettingsResponsibles).GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .FirstOrDefault(p => p.PropertyType == typeof(UserConfig));
            if (prop == null)
            {
                throw new MissingMemberException(typeof(SettingsResponsibles).FullName, "userConfig");
            }
            prop.SetValue(component, userConfig);
        }

        private static void SetInjectedApiConnection(SettingsResponsibles component, ApiConnection apiConnection)
        {
            PropertyInfo? prop = typeof(SettingsResponsibles).GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .FirstOrDefault(p => p.PropertyType == typeof(ApiConnection));
            if (prop == null)
            {
                throw new MissingMemberException(typeof(SettingsResponsibles).FullName, "apiConnection");
            }
            prop.SetValue(component, apiConnection);
        }

        [TestCase(Roles.Auditor, false)]
        [TestCase(Roles.Admin, true)]
        public void Render_EditOpensForAdminAndAuditorButOnlyAdminCanWrite(string role, bool writeAllowed)
        {
            using BunitContext context = new();
            SettingsResponsiblesTestApiConn apiConn = new();
            apiConn.ResponsibleTypes.Add(new OwnerResponsibleType { Id = 10, Name = "Main", Active = true, SortOrder = 10 });
            apiConn.ResponsibleTypes.Add(new OwnerResponsibleType { Id = 20, Name = "Old", Active = false, SortOrder = 20 });
            EditOwnerTestUserConfig userConfig = new() { ModIconify = false, AllowManualOwnerAdmin = true };
            userConfig.User.Roles = [role];
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddSingleton<ApiConnection>(apiConn);
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddLocalization();
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new MonitoringTestAuthStateProvider(role));

            IRenderedComponent<SettingsResponsibles> page = context.Render<CascadingAuthenticationState>(parameters =>
                parameters.AddChildContent<SettingsResponsibles>()).FindComponent<SettingsResponsibles>();

            page.WaitForAssertion(() =>
            {
                Assert.That(FindButtons(page, userConfig.GetText("add_responsible_type")).Single().HasAttribute("disabled"), Is.False);
                Assert.That(FindButtons(page, userConfig.GetText("edit")).All(button => !button.HasAttribute("disabled")), Is.True);
                Assert.That(FindButtons(page, userConfig.GetText("delete")).Single().HasAttribute("disabled"), Is.EqualTo(!writeAllowed));
                Assert.That(FindButtons(page, userConfig.GetText("reactivate")).Single().HasAttribute("disabled"), Is.EqualTo(!writeAllowed));
            });

            FindButtons(page, userConfig.GetText("edit"))[0].Click();

            page.WaitForAssertion(() =>
            {
                Assert.That(GetPrivateField<bool>(page.Instance, "EditMode"), Is.True);
                Assert.That(FindButtons(page, userConfig.GetText("save")).Single().HasAttribute("disabled"), Is.EqualTo(!writeAllowed));
            });
        }

        [Test]
        public async Task Render_ShowsLoadingUntilTypesAreFetched()
        {
            SettingsResponsiblesTestApiConn apiConn = new() { PendingFetch = new TaskCompletionSource<bool>() };
            await using BunitContext context = CreatePageContext(apiConn, Roles.Admin, out _);

            IRenderedComponent<SettingsResponsibles> page = RenderPage(context);

            Assert.That(page.FindComponents<FWO.Ui.Shared.Loading>(), Has.Count.EqualTo(1));
            await page.InvokeAsync(() => apiConn.PendingFetch.SetResult(true));
            page.WaitForAssertion(() => Assert.That(page.FindComponents<FWO.Ui.Shared.Loading>(), Is.Empty));
        }

        [Test]
        public async Task Render_FetchErrorIsReported()
        {
            SettingsResponsiblesTestApiConn apiConn = new() { ThrowOnQuery = OwnerQueries.getOwnerResponsibleTypes };
            await using BunitContext context = CreatePageContext(apiConn, Roles.Admin, out EditOwnerTestUserConfig userConfig);

            RenderPage(context);

            Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                message => message.Exception != null && message.Title == userConfig.GetText("fetch_data")));
        }

        [Test]
        public async Task Render_WithoutManualOwnerAdminHidesActions()
        {
            SettingsResponsiblesTestApiConn apiConn = new();
            apiConn.ResponsibleTypes.Add(new OwnerResponsibleType { Id = 10, Name = "Main", Active = true, SortOrder = 10 });
            await using BunitContext context = CreatePageContext(apiConn, Roles.Admin, out EditOwnerTestUserConfig userConfig);
            userConfig.AllowManualOwnerAdmin = false;

            IRenderedComponent<SettingsResponsibles> page = RenderPage(context);

            page.WaitForAssertion(() => Assert.That(page.Markup, Does.Contain("Main")));
            Assert.Multiple(() =>
            {
                Assert.That(FindButtons(page, userConfig.GetText("add_responsible_type")), Is.Empty);
                Assert.That(FindButtons(page, userConfig.GetText("edit")), Is.Empty);
                Assert.That(FindButtons(page, userConfig.GetText("delete")), Is.Empty);
            });
        }

        [Test]
        public async Task AddButton_SavesNewTypeWithNextSortOrder()
        {
            SettingsResponsiblesTestApiConn apiConn = new() { NewId = 30 };
            apiConn.ResponsibleTypes.Add(new OwnerResponsibleType { Id = 10, Name = "Main", Active = true, SortOrder = 10 });
            apiConn.ResponsibleTypes.Add(new OwnerResponsibleType { Id = 20, Name = "Supporting", Active = true, SortOrder = 25 });
            await using BunitContext context = CreatePageContext(apiConn, Roles.Admin, out EditOwnerTestUserConfig userConfig);
            IRenderedComponent<SettingsResponsibles> page = RenderPage(context);

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("add_responsible_type")).Single().Click());
            page.WaitForAssertion(() => Assert.That(GetPrivateField<bool>(page.Instance, "AddMode"), Is.True));
            Assert.That(GetPrivateField<OwnerResponsibleType>(page.Instance, "actType").SortOrder, Is.EqualTo(35));
            await page.InvokeAsync(() => page.Find("input[type=text]").Change("Escalation"));
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("save")).Single().Click());

            page.WaitForAssertion(() => Assert.That(GetPrivateField<bool>(page.Instance, "EditMode"), Is.False));
            Assert.Multiple(() =>
            {
                Assert.That(apiConn.ResponsibleTypes.Any(type => type.Id == 30 && type.Name == "Escalation" && type.SortOrder == 35), Is.True);
                Assert.That(GetPrivateField<List<OwnerResponsibleType>>(page.Instance, "responsibleTypes"), Has.Count.EqualTo(3));
                Assert.That(GetPrivateField<bool>(page.Instance, "AddMode"), Is.False);
            });
        }

        [Test]
        public async Task AddResponsibleType_StartsSortOrderAtTenForEmptyList()
        {
            SettingsResponsiblesTestApiConn apiConn = new();
            await using BunitContext context = CreatePageContext(apiConn, Roles.Admin, out EditOwnerTestUserConfig userConfig);
            IRenderedComponent<SettingsResponsibles> page = RenderPage(context);

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("add_responsible_type")).Single().Click());

            OwnerResponsibleType actType = GetPrivateField<OwnerResponsibleType>(page.Instance, "actType");
            Assert.Multiple(() =>
            {
                Assert.That(actType.SortOrder, Is.EqualTo(10));
                Assert.That(actType.Active, Is.True);
                Assert.That(page.Markup, Does.Contain(userConfig.GetText("add_responsible_type")));
            });
        }

        [Test]
        public async Task SaveResponsibleType_EmptyNameIsRejected()
        {
            SettingsResponsiblesTestApiConn apiConn = new();
            await using BunitContext context = CreatePageContext(apiConn, Roles.Admin, out EditOwnerTestUserConfig userConfig);
            IRenderedComponent<SettingsResponsibles> page = RenderPage(context);
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("add_responsible_type")).Single().Click());

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("save")).Single().Click());

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<bool>(page.Instance, "EditMode"), Is.True);
                Assert.That(apiConn.NewCalls, Is.EqualTo(0));
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Message == userConfig.GetText("E5102") && message.Error));
            });
        }

        [Test]
        public async Task SaveResponsibleType_AddWithoutReturnedIdIsReported()
        {
            SettingsResponsiblesTestApiConn apiConn = new() { ReturnNoIds = true };
            await using BunitContext context = CreatePageContext(apiConn, Roles.Admin, out EditOwnerTestUserConfig userConfig);
            IRenderedComponent<SettingsResponsibles> page = RenderPage(context);
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("add_responsible_type")).Single().Click());
            await page.InvokeAsync(() => page.Find("input[type=text]").Change("Escalation"));

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("save")).Single().Click());

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<bool>(page.Instance, "EditMode"), Is.True);
                Assert.That(GetPrivateField<List<OwnerResponsibleType>>(page.Instance, "responsibleTypes"), Is.Empty);
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Title == userConfig.GetText("add_responsible_type") && message.Message == userConfig.GetText("E5291")));
            });
        }

        [Test]
        public async Task EditButton_SavesChangedType()
        {
            SettingsResponsiblesTestApiConn apiConn = new();
            apiConn.ResponsibleTypes.Add(new OwnerResponsibleType { Id = 10, Name = "Main", Active = true, SortOrder = 10 });
            await using BunitContext context = CreatePageContext(apiConn, Roles.Admin, out EditOwnerTestUserConfig userConfig);
            IRenderedComponent<SettingsResponsibles> page = RenderPage(context);

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("edit")).Single().Click());
            page.WaitForAssertion(() => Assert.That(page.Markup, Does.Contain(userConfig.GetText("edit_responsible_type"))));
            await page.InvokeAsync(() => page.Find("input[type=text]").Change("Primary"));
            await page.InvokeAsync(() => page.Find("input[type=number]").Change("15"));
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("save")).Single().Click());

            page.WaitForAssertion(() => Assert.That(GetPrivateField<bool>(page.Instance, "EditMode"), Is.False));
            Assert.Multiple(() =>
            {
                Assert.That(apiConn.ResponsibleTypes.Single().Name, Is.EqualTo("Primary"));
                Assert.That(apiConn.ResponsibleTypes.Single().SortOrder, Is.EqualTo(15));
                Assert.That(GetPrivateField<List<OwnerResponsibleType>>(page.Instance, "responsibleTypes").Single().Name, Is.EqualTo("Primary"));
            });
        }

        [Test]
        public async Task SaveResponsibleType_UpdateOfOtherIdIsReported()
        {
            SettingsResponsiblesTestApiConn apiConn = new() { UpdatedIdOverride = 999 };
            apiConn.ResponsibleTypes.Add(new OwnerResponsibleType { Id = 10, Name = "Main", Active = true, SortOrder = 10 });
            await using BunitContext context = CreatePageContext(apiConn, Roles.Admin, out EditOwnerTestUserConfig userConfig);
            IRenderedComponent<SettingsResponsibles> page = RenderPage(context);
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("edit")).Single().Click());

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("save")).Single().Click());

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<bool>(page.Instance, "EditMode"), Is.True);
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Title == userConfig.GetText("edit_responsible_type") && message.Message == userConfig.GetText("E5291")));
            });
        }

        [Test]
        public async Task SaveResponsibleType_UpdateOfUnlistedTypeReloadsList()
        {
            SettingsResponsiblesTestApiConn apiConn = new();
            apiConn.ResponsibleTypes.Add(new OwnerResponsibleType { Id = 10, Name = "Main", Active = true, SortOrder = 10 });
            await using BunitContext context = CreatePageContext(apiConn, Roles.Admin, out _);
            IRenderedComponent<SettingsResponsibles> page = RenderPage(context);
            SetPrivateField(page.Instance, "responsibleTypes", new List<OwnerResponsibleType>());
            SetPrivateField(page.Instance, "actType", new OwnerResponsibleType { Id = 10, Name = "Renamed", Active = true, SortOrder = 10 });
            SetPrivateField(page.Instance, "EditMode", true);

            await page.InvokeAsync(async () => await (Task)GetPrivateMethod("SaveResponsibleType").Invoke(page.Instance, null)!);

            Assert.That(GetPrivateField<List<OwnerResponsibleType>>(page.Instance, "responsibleTypes").Single().Name, Is.EqualTo("Renamed"));
        }

        [Test]
        public async Task SaveResponsibleType_ApiErrorIsReported()
        {
            SettingsResponsiblesTestApiConn apiConn = new() { ThrowOnQuery = OwnerQueries.updateOwnerResponsibleType };
            apiConn.ResponsibleTypes.Add(new OwnerResponsibleType { Id = 10, Name = "Main", Active = true, SortOrder = 10 });
            await using BunitContext context = CreatePageContext(apiConn, Roles.Admin, out EditOwnerTestUserConfig userConfig);
            IRenderedComponent<SettingsResponsibles> page = RenderPage(context);
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("edit")).Single().Click());

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("save")).Single().Click());

            Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                message => message.Exception != null && message.Title == userConfig.GetText("edit_responsible_type")));
        }

        [Test]
        public async Task CancelAndCloseButtons_LeaveEditMode()
        {
            SettingsResponsiblesTestApiConn apiConn = new();
            apiConn.ResponsibleTypes.Add(new OwnerResponsibleType { Id = 10, Name = "Main", Active = true, SortOrder = 10 });
            await using BunitContext context = CreatePageContext(apiConn, Roles.Admin, out EditOwnerTestUserConfig userConfig);
            IRenderedComponent<SettingsResponsibles> page = RenderPage(context);

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("edit")).Single().Click());
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("cancel")).Single().Click());
            Assert.That(GetPrivateField<bool>(page.Instance, "EditMode"), Is.False);

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("add_responsible_type")).Single().Click());
            await page.InvokeAsync(() => page.Find("button.popup-close").Click());
            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<bool>(page.Instance, "EditMode"), Is.False);
                Assert.That(GetPrivateField<bool>(page.Instance, "AddMode"), Is.False);
            });
        }

        [Test]
        public async Task DeleteButton_ConfirmDeletesUnusedType()
        {
            SettingsResponsiblesTestApiConn apiConn = new();
            apiConn.ResponsibleTypes.Add(new OwnerResponsibleType { Id = 10, Name = "Main", Active = true, SortOrder = 10 });
            await using BunitContext context = CreatePageContext(apiConn, Roles.Admin, out EditOwnerTestUserConfig userConfig);
            IRenderedComponent<SettingsResponsibles> page = RenderPage(context);

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("delete")).Single().Click());
            page.WaitForAssertion(() => Assert.That(page.Markup, Does.Contain($"{userConfig.GetText("delete")} Main?")));
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("delete")).Last().Click());

            page.WaitForAssertion(() => Assert.That(GetPrivateField<bool>(page.Instance, "DeleteTypeMode"), Is.False));
            Assert.Multiple(() =>
            {
                Assert.That(apiConn.DeleteCalls, Is.EqualTo(1));
                Assert.That(GetPrivateField<List<OwnerResponsibleType>>(page.Instance, "responsibleTypes"), Is.Empty);
            });
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task DeleteResponsibleType_MissingDeleteResultIsReported(bool nullResult)
        {
            SettingsResponsiblesTestApiConn apiConn = new() { EmptyDeleteResult = true, NullDeleteResult = nullResult };
            apiConn.ResponsibleTypes.Add(new OwnerResponsibleType { Id = 10, Name = "Main", Active = true, SortOrder = 10 });
            await using BunitContext context = CreatePageContext(apiConn, Roles.Admin, out EditOwnerTestUserConfig userConfig);
            IRenderedComponent<SettingsResponsibles> page = RenderPage(context);
            SetPrivateField(page.Instance, "actType", new OwnerResponsibleType { Id = 10, Name = "Main", Active = true });
            SetPrivateField(page.Instance, "DeleteTypeMode", true);

            await page.InvokeAsync(async () => await (Task)GetPrivateMethod("DeleteResponsibleType").Invoke(page.Instance, null)!);

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<bool>(page.Instance, "DeleteTypeMode"), Is.True);
                Assert.That(GetPrivateField<List<OwnerResponsibleType>>(page.Instance, "responsibleTypes"), Has.Count.EqualTo(1));
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Title == userConfig.GetText("delete") && message.Message == userConfig.GetText("E5291")));
            });
        }

        [Test]
        public async Task DeleteResponsibleType_FailedDeactivationIsReported()
        {
            SettingsResponsiblesTestApiConn apiConn = new() { UpdatedIdOverride = 999 };
            apiConn.ResponsibleTypes.Add(new OwnerResponsibleType { Id = 10, Name = "Main", Active = true, SortOrder = 10 });
            apiConn.InUseTypeIds.Add(10);
            await using BunitContext context = CreatePageContext(apiConn, Roles.Admin, out EditOwnerTestUserConfig userConfig);
            IRenderedComponent<SettingsResponsibles> page = RenderPage(context);
            SetPrivateField(page.Instance, "actType", new OwnerResponsibleType { Id = 10, Name = "Main", Active = true });
            SetPrivateField(page.Instance, "DeleteTypeMode", true);

            await page.InvokeAsync(async () => await (Task)GetPrivateMethod("DeleteResponsibleType").Invoke(page.Instance, null)!);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.UpdateCalls, Is.EqualTo(1));
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Title == userConfig.GetText("edit_responsible_type") && message.Message == userConfig.GetText("E5291")));
            });
        }

        [Test]
        public async Task DeleteResponsibleType_InactiveTypeInUseIsLeftUnchanged()
        {
            SettingsResponsiblesTestApiConn apiConn = new();
            apiConn.ResponsibleTypes.Add(new OwnerResponsibleType { Id = 10, Name = "Main", Active = false, SortOrder = 10 });
            apiConn.InUseTypeIds.Add(10);
            await using BunitContext context = CreatePageContext(apiConn, Roles.Admin, out _);
            IRenderedComponent<SettingsResponsibles> page = RenderPage(context);
            SetPrivateField(page.Instance, "actType", new OwnerResponsibleType { Id = 10, Name = "Main", Active = false });
            SetPrivateField(page.Instance, "DeleteTypeMode", true);

            await page.InvokeAsync(async () => await (Task)GetPrivateMethod("DeleteResponsibleType").Invoke(page.Instance, null)!);

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.UpdateCalls, Is.EqualTo(0));
                Assert.That(apiConn.DeleteCalls, Is.EqualTo(0));
                Assert.That(GetPrivateField<bool>(page.Instance, "DeleteTypeMode"), Is.False);
            });
        }

        [Test]
        public async Task RequestDeleteResponsibleType_UsesDeleteMessage_WhenTypeIsInUseButInactive()
        {
            SettingsResponsibles component = new();
            SettingsResponsiblesTestApiConn apiConn = new();
            OwnerResponsibleType type = new() { Id = 10, Name = "Main", Active = false, SortOrder = 10 };
            apiConn.InUseTypeIds.Add(10);
            SetInjectedApiConnection(component, apiConn);
            SetInjectedUserConfig(component, new EditOwnerTestUserConfig());

            await (Task)GetPrivateMethod("RequestDeleteResponsibleType").Invoke(component, [type])!;

            Assert.That(GetPrivateField<string>(component, "deleteTypeMessage").ToLowerInvariant(), Does.StartWith("delete"));
        }

        [Test]
        public async Task ReactivateButton_ReactivatesInactiveType()
        {
            SettingsResponsiblesTestApiConn apiConn = new();
            apiConn.ResponsibleTypes.Add(new OwnerResponsibleType { Id = 20, Name = "Old", Active = false, SortOrder = 20 });
            await using BunitContext context = CreatePageContext(apiConn, Roles.Admin, out EditOwnerTestUserConfig userConfig);
            IRenderedComponent<SettingsResponsibles> page = RenderPage(context);

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("reactivate")).Single().Click());

            page.WaitForAssertion(() => Assert.That(FindButtons(page, userConfig.GetText("delete")), Has.Count.EqualTo(1)));
            Assert.That(GetPrivateField<List<OwnerResponsibleType>>(page.Instance, "responsibleTypes").Single().Active, Is.True);
        }

        [Test]
        public async Task ReactivateResponsibleType_UpdateOfOtherIdIsReported()
        {
            SettingsResponsiblesTestApiConn apiConn = new() { UpdatedIdOverride = 999 };
            OwnerResponsibleType type = new() { Id = 20, Name = "Old", Active = false, SortOrder = 20 };
            apiConn.ResponsibleTypes.Add(type);
            await using BunitContext context = CreatePageContext(apiConn, Roles.Admin, out EditOwnerTestUserConfig userConfig);
            IRenderedComponent<SettingsResponsibles> page = RenderPage(context);

            await page.InvokeAsync(async () => await (Task)GetPrivateMethod("ReactivateResponsibleType").Invoke(page.Instance, [type])!);

            Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                message => message.Title == userConfig.GetText("edit_responsible_type") && message.Message == userConfig.GetText("E5291")));
        }

        [Test]
        public async Task ReactivateResponsibleType_ApiErrorIsReported()
        {
            SettingsResponsiblesTestApiConn apiConn = new() { ThrowOnQuery = OwnerQueries.updateOwnerResponsibleType };
            OwnerResponsibleType type = new() { Id = 20, Name = "Old", Active = false, SortOrder = 20 };
            apiConn.ResponsibleTypes.Add(type);
            await using BunitContext context = CreatePageContext(apiConn, Roles.Admin, out EditOwnerTestUserConfig userConfig);
            IRenderedComponent<SettingsResponsibles> page = RenderPage(context);

            await page.InvokeAsync(async () => await (Task)GetPrivateMethod("ReactivateResponsibleType").Invoke(page.Instance, [type])!);

            Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                message => message.Exception != null && message.Title == userConfig.GetText("edit_responsible_type")));
        }

        private IRenderedComponent<SettingsResponsibles> RenderPage(BunitContext context)
        {
            Action<Exception?, string, string, bool> displayMessage = (exception, title, message, error) => messages.Add((exception, title, message, error));
            Task<AuthenticationState> authState = context.Services.GetRequiredService<AuthenticationStateProvider>().GetAuthenticationStateAsync();
            return context.Render<SettingsResponsibles>(parameters => parameters
                .AddCascadingValue(displayMessage)
                .AddCascadingValue(authState));
        }

        private static BunitContext CreatePageContext(SettingsResponsiblesTestApiConn apiConn, string role, out EditOwnerTestUserConfig userConfig)
        {
            BunitContext context = new();
            userConfig = new() { ModIconify = false, AllowManualOwnerAdmin = true };
            userConfig.User.Roles = [role];
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddSingleton<ApiConnection>(apiConn);
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddLocalization();
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new MonitoringTestAuthStateProvider(role));
            return context;
        }

        private static List<IElement> FindButtons(IRenderedComponent<SettingsResponsibles> page, string text)
        {
            return [.. page.FindAll("button").Where(button => button.TextContent.Trim() == text)];
        }

        [Test]
        public async Task RequestDeleteResponsibleType_UsesDeactivateMessage_WhenTypeIsInUseAndActive()
        {
            SettingsResponsibles component = new();
            SettingsResponsiblesTestApiConn apiConn = new();
            apiConn.ResponsibleTypes.Add(new OwnerResponsibleType { Id = 10, Name = "Main", Active = true, SortOrder = 10 });
            apiConn.InUseTypeIds.Add(10);
            SetInjectedApiConnection(component, apiConn);
            SetInjectedUserConfig(component, new EditOwnerTestUserConfig());

            Task task = (Task)GetPrivateMethod("RequestDeleteResponsibleType").Invoke(component, [apiConn.ResponsibleTypes[0]])!;
            await task;

            Assert.That(GetPrivateField<bool>(component, "DeleteTypeMode"), Is.True);
            string message = GetPrivateField<string>(component, "deleteTypeMessage");
            Assert.That(message, Does.Contain("Main"));
            Assert.That(message.ToLowerInvariant(), Does.StartWith("deactivate"));
        }

        [Test]
        public async Task DeleteResponsibleType_Deactivates_WhenTypeIsInUse()
        {
            SettingsResponsibles component = new();
            SettingsResponsiblesTestApiConn apiConn = new();
            OwnerResponsibleType type = new() { Id = 11, Name = "Supporting", Active = true, SortOrder = 20 };
            apiConn.ResponsibleTypes.Add(type);
            apiConn.InUseTypeIds.Add(11);
            SetInjectedApiConnection(component, apiConn);
            SetInjectedUserConfig(component, new EditOwnerTestUserConfig());
            SetPrivateField(component, "actType", new OwnerResponsibleType
            {
                Id = type.Id,
                Name = type.Name,
                Active = type.Active,
                SortOrder = type.SortOrder,
                AllowModelling = type.AllowModelling,
                AllowRecertification = type.AllowRecertification
            });
            SetPrivateField(component, "DeleteTypeMode", true);

            Task task = (Task)GetPrivateMethod("DeleteResponsibleType").Invoke(component, null)!;
            await task;

            Assert.That(apiConn.UpdateCalls, Is.EqualTo(1));
            Assert.That(apiConn.DeleteCalls, Is.EqualTo(0));
            Assert.That(apiConn.ResponsibleTypes.First(t => t.Id == 11).Active, Is.False);
            Assert.That(GetPrivateField<bool>(component, "DeleteTypeMode"), Is.False);
        }

        [Test]
        public async Task DeleteResponsibleType_Deletes_WhenTypeIsNotInUse()
        {
            SettingsResponsibles component = new();
            SettingsResponsiblesTestApiConn apiConn = new();
            OwnerResponsibleType type = new() { Id = 12, Name = "Escalation", Active = true, SortOrder = 30 };
            apiConn.ResponsibleTypes.Add(type);
            SetInjectedApiConnection(component, apiConn);
            SetInjectedUserConfig(component, new EditOwnerTestUserConfig());
            SetPrivateField(component, "actType", new OwnerResponsibleType
            {
                Id = type.Id,
                Name = type.Name,
                Active = type.Active,
                SortOrder = type.SortOrder,
                AllowModelling = type.AllowModelling,
                AllowRecertification = type.AllowRecertification
            });
            SetPrivateField(component, "DeleteTypeMode", true);

            Task task = (Task)GetPrivateMethod("DeleteResponsibleType").Invoke(component, null)!;
            await task;

            Assert.That(apiConn.DeleteCalls, Is.EqualTo(1));
            Assert.That(apiConn.UpdateCalls, Is.EqualTo(0));
            Assert.That(apiConn.ResponsibleTypes.Any(t => t.Id == 12), Is.False);
            Assert.That(GetPrivateField<bool>(component, "DeleteTypeMode"), Is.False);
        }

        [Test]
        public async Task ReactivateResponsibleType_UpdatesActiveFlag()
        {
            SettingsResponsibles component = new();
            SettingsResponsiblesTestApiConn apiConn = new();
            OwnerResponsibleType type = new() { Id = 13, Name = "Optional", Active = false, SortOrder = 40 };
            apiConn.ResponsibleTypes.Add(type);
            SetInjectedApiConnection(component, apiConn);
            SetInjectedUserConfig(component, new EditOwnerTestUserConfig());

            Task task = (Task)GetPrivateMethod("ReactivateResponsibleType").Invoke(component, [type])!;
            await task;

            Assert.That(apiConn.UpdateCalls, Is.EqualTo(1));
            Assert.That(apiConn.ResponsibleTypes.First(t => t.Id == 13).Active, Is.True);
        }

        private static SettingsResponsiblesTestApiConn CreateGenericApi()
        {
            SettingsResponsiblesTestApiConn apiConn = new();
            apiConn.ResponsibleTypes.Add(new OwnerResponsibleType { Id = 10, Name = "Main", Active = true, SortOrder = 10, AllowRecertification = true });
            apiConn.GenericKeyConfigs.Add(new GenericKeyConfig { DevTypId = 1001, DeviceType = new DeviceType { Name = "Skyhigh Web Gateway", Version = "12ff" } });
            apiConn.GenericKeyConfigs.Add(new GenericKeyConfig { DevTypId = 1002 });
            apiConn.GenericDevTypes.Add(new GenericRecertDevType { OwnerResponsibleTypeId = 10, DevTypId = 1001 });
            return apiConn;
        }

        [Test]
        public async Task EditResponsibleType_PreselectsAndSavesGenericDevTypes()
        {
            SettingsResponsibles component = new();
            SettingsResponsiblesTestApiConn apiConn = CreateGenericApi();
            SetInjectedApiConnection(component, apiConn);
            SetInjectedUserConfig(component, new EditOwnerTestUserConfig());
            await (Task)GetPrivateMethod("LoadTypes").Invoke(component, null)!;

            GetPrivateMethod("EditResponsibleType").Invoke(component, [apiConn.ResponsibleTypes[0]]);
            IEnumerable<GenericKeyConfig> preselected = GetPrivateField<IEnumerable<GenericKeyConfig>>(component, "actDevTypes");
            SetPrivateField<IEnumerable<GenericKeyConfig>>(component, "actDevTypes", [.. apiConn.GenericKeyConfigs]);
            await (Task)GetPrivateMethod("SaveResponsibleType").Invoke(component, null)!;

            object? variables = apiConn.SetDevTypeCalls.Single();
            List<object> devTypes = (List<object>)variables!.GetType().GetProperty("devTypes")!.GetValue(variables)!;
            Assert.Multiple(() =>
            {
                Assert.That(preselected.Select(keyConfig => keyConfig.DevTypId), Is.EqualTo([1001]));
                Assert.That(variables.GetType().GetProperty("ownerResponsibleTypeId")!.GetValue(variables), Is.EqualTo(10));
                Assert.That(devTypes, Has.Count.EqualTo(2));
            });
        }

        [Test]
        public async Task SaveResponsibleType_WithoutGenericRecertificationModuleKeepsAssignments()
        {
            SettingsResponsibles component = new();
            SettingsResponsiblesTestApiConn apiConn = CreateGenericApi();
            SetInjectedApiConnection(component, apiConn);
            SetInjectedUserConfig(component, new EditOwnerTestUserConfig { AvailableModules = "[1,2,3,4,5,6]" });
            await (Task)GetPrivateMethod("LoadTypes").Invoke(component, null)!;

            GetPrivateMethod("EditResponsibleType").Invoke(component, [apiConn.ResponsibleTypes[0]]);
            await (Task)GetPrivateMethod("SaveResponsibleType").Invoke(component, null)!;

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<List<GenericKeyConfig>>(component, "genericDevTypes"), Is.Empty);
                Assert.That(GetPrivateField<IEnumerable<GenericKeyConfig>>(component, "actDevTypes"), Is.Empty);
                Assert.That(apiConn.UpdateCalls, Is.EqualTo(1));
                Assert.That(apiConn.SetDevTypeCalls, Is.Empty);
            });
        }

        [Test]
        public async Task SaveResponsibleType_WithoutGenericDeviceTypesWritesNoAssignments()
        {
            SettingsResponsibles component = new();
            SettingsResponsiblesTestApiConn apiConn = new();
            apiConn.ResponsibleTypes.Add(new OwnerResponsibleType { Id = 10, Name = "Main", Active = true });
            SetInjectedApiConnection(component, apiConn);
            SetInjectedUserConfig(component, new EditOwnerTestUserConfig());
            await (Task)GetPrivateMethod("LoadTypes").Invoke(component, null)!;

            GetPrivateMethod("EditResponsibleType").Invoke(component, [apiConn.ResponsibleTypes[0]]);
            await (Task)GetPrivateMethod("SaveResponsibleType").Invoke(component, null)!;

            Assert.That(apiConn.UpdateCalls, Is.EqualTo(1));
            Assert.That(apiConn.SetDevTypeCalls, Is.Empty);
        }

        [Test]
        public async Task Page_ShowsGenericDevTypesOfResponsibleTypes()
        {
            await using BunitContext context = new();
            SettingsResponsiblesTestApiConn apiConn = CreateGenericApi();
            EditOwnerTestUserConfig userConfig = new() { ModIconify = false, AllowManualOwnerAdmin = true };
            userConfig.User.Roles = [Roles.Admin];
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddSingleton<ApiConnection>(apiConn);
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddScoped<DomEventService>();
            context.Services.AddLocalization();
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new MonitoringTestAuthStateProvider(Roles.Admin));

            IRenderedComponent<SettingsResponsibles> page = context.Render<CascadingAuthenticationState>(parameters =>
                parameters.AddChildContent<SettingsResponsibles>()).FindComponent<SettingsResponsibles>();

            page.WaitForAssertion(() => Assert.That(page.Markup, Does.Contain("Skyhigh Web Gateway 12ff")));
        }
    }

    internal sealed class SettingsResponsiblesTestApiConn : SimulatedApiConnection
    {
        public List<OwnerResponsibleType> ResponsibleTypes { get; } = [];
        public HashSet<int> InUseTypeIds { get; } = [];
        public List<GenericKeyConfig> GenericKeyConfigs { get; } = [];
        public List<GenericRecertDevType> GenericDevTypes { get; } = [];
        public List<object?> SetDevTypeCalls { get; } = [];
        public int UpdateCalls { get; private set; }
        public int DeleteCalls { get; private set; }
        public int NewCalls { get; private set; }
        public int NewId { get; set; } = 100;
        public bool ReturnNoIds { get; set; }
        public bool EmptyDeleteResult { get; set; }
        public bool NullDeleteResult { get; set; }
        public int? UpdatedIdOverride { get; set; }
        public string? ThrowOnQuery { get; set; }
        public TaskCompletionSource<bool>? PendingFetch { get; set; }

        public override async Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, FWO.Api.Client.QueryChunkingOptions? chunkingOptions = null)
        {
            if (query == ThrowOnQuery)
            {
                throw new InvalidOperationException($"Simulated failure of {query}");
            }
            if (query == OwnerQueries.getOwnerResponsibleTypes && PendingFetch != null)
            {
                await PendingFetch.Task;
            }
            return await Answer<QueryResponseType>(query, variables);
        }

        private Task<QueryResponseType> Answer<QueryResponseType>(string query, object? variables)
        {
            if (query == OwnerQueries.newOwnerResponsibleType)
            {
                ++NewCalls;
                if (ReturnNoIds)
                {
                    return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper { ReturnIds = null });
                }
                ResponsibleTypes.Add(new OwnerResponsibleType
                {
                    Id = NewId,
                    Name = GetAnonymousString(variables, "name"),
                    Active = GetAnonymousBool(variables, "active"),
                    SortOrder = GetAnonymousInt(variables, "sort_order"),
                    AllowModelling = GetAnonymousBool(variables, "allow_modelling"),
                    AllowRecertification = GetAnonymousBool(variables, "allow_recertification")
                });
                return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper { ReturnIds = [new ReturnId { NewId = NewId }] });
            }

            if (query == OwnerQueries.getOwnersForResponsibleType)
            {
                int typeId = GetAnonymousInt(variables, "responsibleTypeId");
                List<FwoOwner> owners = InUseTypeIds.Contains(typeId) ? [new FwoOwner { Id = 1 }] : [];
                return Task.FromResult((QueryResponseType)(object)owners);
            }

            if (query == OwnerQueries.updateOwnerResponsibleType)
            {
                ++UpdateCalls;
                int typeId = GetAnonymousInt(variables, "id");
                bool active = GetAnonymousBool(variables, "active");
                OwnerResponsibleType? type = ResponsibleTypes.FirstOrDefault(t => t.Id == typeId);
                if (type != null && UpdatedIdOverride == null)
                {
                    type.Active = active;
                    type.Name = GetAnonymousString(variables, "name");
                    type.SortOrder = GetAnonymousInt(variables, "sort_order");
                    type.AllowModelling = GetAnonymousBool(variables, "allow_modelling");
                    type.AllowRecertification = GetAnonymousBool(variables, "allow_recertification");
                }
                return Task.FromResult((QueryResponseType)(object)new ReturnId { UpdatedId = UpdatedIdOverride ?? typeId });
            }

            if (query == OwnerQueries.deleteOwnerResponsibleType)
            {
                ++DeleteCalls;
                int typeId = GetAnonymousInt(variables, "id");
                if (EmptyDeleteResult)
                {
                    return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper { ReturnIds = NullDeleteResult ? null : [] });
                }
                ResponsibleTypes.RemoveAll(type => type.Id == typeId);
                ReturnIdWrapper wrapper = new()
                {
                    ReturnIds = [new ReturnId { DeletedId = typeId }]
                };
                return Task.FromResult((QueryResponseType)(object)wrapper);
            }

            if (query == OwnerQueries.getOwnerResponsibleTypes)
            {
                List<OwnerResponsibleType> copy = [.. ResponsibleTypes
                    .Select(type => new OwnerResponsibleType
                    {
                        Id = type.Id,
                        Name = type.Name,
                        Active = type.Active,
                        SortOrder = type.SortOrder,
                        AllowModelling = type.AllowModelling,
                        AllowRecertification = type.AllowRecertification
                    })];
                return Task.FromResult((QueryResponseType)(object)copy);
            }

            if (query == GenericQueries.getGenericKeyConfigs)
            {
                return Task.FromResult((QueryResponseType)(object)GenericKeyConfigs);
            }

            if (query == GenericQueries.getGenericRecertDevTypes)
            {
                return Task.FromResult((QueryResponseType)(object)GenericDevTypes);
            }

            if (query == GenericQueries.setGenericRecertDevTypes)
            {
                SetDevTypeCalls.Add(variables);
                return Task.FromResult((QueryResponseType)new object());
            }

            throw new NotImplementedException($"Query not implemented in SettingsResponsibles test api: {query}");
        }

        private static int GetAnonymousInt(object? variables, string propertyName)
        {
            object? value = GetAnonymousValue(variables, propertyName);
            return value is int intValue ? intValue : 0;
        }

        private static bool GetAnonymousBool(object? variables, string propertyName)
        {
            object? value = GetAnonymousValue(variables, propertyName);
            return value is bool boolValue && boolValue;
        }

        private static string GetAnonymousString(object? variables, string propertyName)
        {
            object? value = GetAnonymousValue(variables, propertyName);
            return value as string ?? "";
        }

        private static object? GetAnonymousValue(object? variables, string propertyName)
        {
            if (variables == null)
            {
                return null;
            }
            PropertyInfo? property = variables.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
            return property?.GetValue(variables);
        }
    }
}
