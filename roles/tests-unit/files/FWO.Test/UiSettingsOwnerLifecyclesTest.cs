using AngleSharp.Dom;
using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Middleware.Client;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using NUnit.Framework;
using System.Reflection;
using System.Security.Claims;

namespace FWO.Test
{
    [TestFixture]
    [NonParallelizable]
    internal class UiSettingsOwnerLifecyclesTest
    {
        private readonly List<(Exception? Exception, string Title, string Message, bool Error)> messages = [];

        [SetUp]
        public void SetUp()
        {
            messages.Clear();
        }

        [Test]
        public async Task SettingsOwnerLifecycles_InitializesAndShowsAdminActions()
        {
            await using BunitContext context = CreateContext();
            RecordingOwnerLifecycleApiConnection apiConnection = new()
            {
                OwnerLifeCycleStates =
                [
                    new OwnerLifeCycleState { Id = 1, Name = "Active", ActiveState = true },
                    new OwnerLifeCycleState { Id = 2, Name = "Dormant", ActiveState = false }
                ]
            };
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<UserConfig>(CreateUserConfig());

            IRenderedComponent<CascadingAuthenticationState> wrapper = context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<SettingsOwnerLifecycles>());

            wrapper.WaitForAssertion(() => Assert.That(apiConnection.Queries, Does.Contain(OwnerQueries.getOwnerLifeCycleStates)));

            SettingsOwnerLifecycles component = wrapper.FindComponent<SettingsOwnerLifecycles>().Instance;

            Assert.Multiple(() =>
            {
                UserConfig userConfig = GetMember<UserConfig>(component, "userConfig");
                Assert.That(apiConnection.Queries, Does.Contain(OwnerQueries.getOwnerLifeCycleStates));
                Assert.That(GetMember<List<OwnerLifeCycleState>>(component, "OwnerLifeCycleStates"), Has.Count.EqualTo(2));
                Assert.That(wrapper.Markup, Does.Contain(userConfig.GetText("owner_lifecycle_states")));
                Assert.That(wrapper.Markup, Does.Contain(userConfig.GetText("add_owner_lc_state")));
                Assert.That(wrapper.Markup, Does.Contain(userConfig.GetText("edit")));
                Assert.That(wrapper.Markup, Does.Contain(userConfig.GetText("delete")));
            });
        }

        [Test]
        public async Task SaveLifeCycle_AddModePersistsNewState()
        {
            await using BunitContext context = CreateContext();
            RecordingOwnerLifecycleApiConnection apiConnection = new()
            {
                NewId = 10,
                OwnerLifeCycleStates =
                [
                    new OwnerLifeCycleState { Id = 1, Name = "Active", ActiveState = true }
                ]
            };
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<UserConfig>(CreateUserConfig());

            IRenderedComponent<CascadingAuthenticationState> wrapper = context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<SettingsOwnerLifecycles>());
            SettingsOwnerLifecycles component = wrapper.FindComponent<SettingsOwnerLifecycles>().Instance;

            wrapper.WaitForAssertion(() => Assert.That(GetMember<List<OwnerLifeCycleState>>(component, "OwnerLifeCycleStates"), Has.Count.EqualTo(1)));
            SetMember(component, "AddLifeCycleMode", true);
            SetMember(component, "EditLifeCycleMode", true);
            SetMember(component, "actLifeCycleState", new OwnerLifeCycleState { Id = 0, Name = "Retired", ActiveState = false });

            await wrapper.InvokeAsync(async () => await InvokePrivateTask(component, "SaveLifeCycle"));

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.Queries, Does.Contain(OwnerQueries.newOwnerLifeCycle));
                Assert.That(GetMember<List<OwnerLifeCycleState>>(component, "OwnerLifeCycleStates"), Has.Count.EqualTo(2));
                Assert.That(GetMember<bool>(component, "AddLifeCycleMode"), Is.False);
                Assert.That(GetMember<bool>(component, "EditLifeCycleMode"), Is.False);
                Assert.That(GetMember<List<OwnerLifeCycleState>>(component, "OwnerLifeCycleStates")[1].Id, Is.EqualTo(10));
            });
        }

        [Test]
        public async Task SaveLifeCycle_UpdateModePersistsEditedState()
        {
            await using BunitContext context = CreateContext();
            RecordingOwnerLifecycleApiConnection apiConnection = new();
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<UserConfig>(CreateUserConfig());

            IRenderedComponent<CascadingAuthenticationState> wrapper = context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<SettingsOwnerLifecycles>());
            SettingsOwnerLifecycles component = wrapper.FindComponent<SettingsOwnerLifecycles>().Instance;

            OwnerLifeCycleState current = new() { Id = 5, Name = "Draft", ActiveState = true };
            SetMember(component, "OwnerLifeCycleStates", new List<OwnerLifeCycleState> { current });
            SetMember(component, "actLifeCycleState", new OwnerLifeCycleState(current) { Name = "Published" });
            SetMember(component, "AddLifeCycleMode", false);
            SetMember(component, "EditLifeCycleMode", true);

            await wrapper.InvokeAsync(async () => await InvokePrivateTask(component, "SaveLifeCycle"));

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.Queries, Does.Contain(OwnerQueries.updateOwnerLifeCycle));
                Assert.That(GetMember<List<OwnerLifeCycleState>>(component, "OwnerLifeCycleStates")[0].Name, Is.EqualTo("Published"));
                Assert.That(GetMember<bool>(component, "EditLifeCycleMode"), Is.False);
                Assert.That(GetMember<bool>(component, "AddLifeCycleMode"), Is.False);
            });
        }

        [Test]
        public async Task DeleteLifeCycle_RemovesSelectedState()
        {
            await using BunitContext context = CreateContext();
            RecordingOwnerLifecycleApiConnection apiConnection = new();
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<UserConfig>(CreateUserConfig());

            IRenderedComponent<CascadingAuthenticationState> wrapper = context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<SettingsOwnerLifecycles>());
            SettingsOwnerLifecycles component = wrapper.FindComponent<SettingsOwnerLifecycles>().Instance;

            OwnerLifeCycleState deletedState = new() { Id = 7, Name = "Obsolete", ActiveState = false };
            SetMember(component, "OwnerLifeCycleStates", new List<OwnerLifeCycleState> { deletedState });
            SetMember(component, "actLifeCycleState", deletedState);
            SetMember(component, "DeleteLifeCycleMode", true);

            await wrapper.InvokeAsync(async () => await InvokePrivateTask(component, "DeleteLifeCycle"));

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.Queries, Does.Contain(OwnerQueries.deleteOwnerLifeCycle));
                Assert.That(GetMember<List<OwnerLifeCycleState>>(component, "OwnerLifeCycleStates"), Is.Empty);
                Assert.That(GetMember<bool>(component, "DeleteLifeCycleMode"), Is.False);
            });
        }

        [Test]
        public async Task Render_ShowsLoadingUntilStatesAreFetched()
        {
            await using BunitContext context = CreateContext();
            RecordingOwnerLifecycleApiConnection apiConnection = new() { PendingFetch = new TaskCompletionSource<bool>() };
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<UserConfig>(CreateUserConfig());

            IRenderedComponent<SettingsOwnerLifecycles> page = RenderPage(context);

            Assert.That(page.FindComponents<FWO.Ui.Shared.Loading>(), Has.Count.EqualTo(1));

            await page.InvokeAsync(() => apiConnection.PendingFetch.SetResult(true));

            page.WaitForAssertion(() => Assert.That(page.FindComponents<FWO.Ui.Shared.Loading>(), Is.Empty));
        }

        [Test]
        public async Task Render_FetchErrorIsReportedAndPageStillShown()
        {
            await using BunitContext context = CreateContext();
            RecordingOwnerLifecycleApiConnection apiConnection = new() { ThrowOnQuery = OwnerQueries.getOwnerLifeCycleStates };
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            SimulatedUserConfig userConfig = CreateUserConfig();
            context.Services.AddSingleton<UserConfig>(userConfig);

            IRenderedComponent<SettingsOwnerLifecycles> page = RenderPage(context);

            page.WaitForAssertion(() => Assert.That(page.Markup, Does.Contain(userConfig.GetText("add_owner_lc_state"))));
            Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                message => message.Exception != null && message.Title == userConfig.GetText("fetch_data")));
        }

        [Test]
        public async Task Render_AuditorSeesDisabledDeleteAndSave()
        {
            await using BunitContext context = CreateContext(Roles.Auditor);
            RecordingOwnerLifecycleApiConnection apiConnection = new()
            {
                OwnerLifeCycleStates = [new OwnerLifeCycleState { Id = 1, Name = "Active", ActiveState = true }]
            };
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            SimulatedUserConfig userConfig = CreateUserConfig(Roles.Auditor);
            context.Services.AddSingleton<UserConfig>(userConfig);

            IRenderedComponent<SettingsOwnerLifecycles> page = RenderPage(context);

            page.WaitForAssertion(() => Assert.That(FindButtons(page, userConfig.GetText("delete")).Single().HasAttribute("disabled"), Is.True));
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("edit")).Single().Click());
            page.WaitForAssertion(() => Assert.That(FindButtons(page, userConfig.GetText("save")).Single().HasAttribute("disabled"), Is.True));
        }

        [Test]
        public async Task Render_WithoutManualOwnerAdminHidesActions()
        {
            await using BunitContext context = CreateContext();
            RecordingOwnerLifecycleApiConnection apiConnection = new()
            {
                OwnerLifeCycleStates = [new OwnerLifeCycleState { Id = 1, Name = "Active", ActiveState = true }]
            };
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            SimulatedUserConfig userConfig = CreateUserConfig();
            userConfig.AllowManualOwnerAdmin = false;
            context.Services.AddSingleton<UserConfig>(userConfig);

            IRenderedComponent<SettingsOwnerLifecycles> page = RenderPage(context);

            page.WaitForAssertion(() => Assert.That(page.Markup, Does.Contain("Active")));
            Assert.Multiple(() =>
            {
                Assert.That(FindButtons(page, userConfig.GetText("add_owner_lc_state")), Is.Empty);
                Assert.That(FindButtons(page, userConfig.GetText("edit")), Is.Empty);
                Assert.That(FindButtons(page, userConfig.GetText("delete")), Is.Empty);
            });
        }

        [Test]
        public async Task AddButton_OpensPopupAndSavesNewState()
        {
            await using BunitContext context = CreateContext();
            RecordingOwnerLifecycleApiConnection apiConnection = new() { NewId = 42 };
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            SimulatedUserConfig userConfig = CreateUserConfig();
            context.Services.AddSingleton<UserConfig>(userConfig);
            IRenderedComponent<SettingsOwnerLifecycles> page = RenderPage(context);

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("add_owner_lc_state")).Single().Click());
            page.WaitForAssertion(() => Assert.That(page.FindAll("input[type=text]"), Has.Count.EqualTo(1)));
            await page.InvokeAsync(() => page.Find("input[type=text]").Change("Retired"));
            await page.InvokeAsync(() => page.Find("input[type=checkbox]").Change(true));
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("save")).Single().Click());

            page.WaitForAssertion(() => Assert.That(GetMember<bool>(page.Instance, "EditLifeCycleMode"), Is.False));
            List<OwnerLifeCycleState> states = GetMember<List<OwnerLifeCycleState>>(page.Instance, "OwnerLifeCycleStates");
            Assert.Multiple(() =>
            {
                Assert.That(states, Has.Count.EqualTo(1));
                Assert.That(states[0].Id, Is.EqualTo(42));
                Assert.That(states[0].Name, Is.EqualTo("Retired"));
                Assert.That(states[0].ActiveState, Is.True);
                Assert.That(page.Markup, Does.Contain("Retired"));
            });
        }

        [Test]
        public async Task EditButton_CancelClosesPopupWithoutSaving()
        {
            await using BunitContext context = CreateContext();
            RecordingOwnerLifecycleApiConnection apiConnection = new()
            {
                OwnerLifeCycleStates = [new OwnerLifeCycleState { Id = 3, Name = "Draft", ActiveState = true }]
            };
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            SimulatedUserConfig userConfig = CreateUserConfig();
            context.Services.AddSingleton<UserConfig>(userConfig);
            IRenderedComponent<SettingsOwnerLifecycles> page = RenderPage(context);

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("edit")).Single().Click());
            page.WaitForAssertion(() => Assert.That(GetMember<bool>(page.Instance, "EditLifeCycleMode"), Is.True));
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("cancel")).Single().Click());

            Assert.Multiple(() =>
            {
                Assert.That(GetMember<bool>(page.Instance, "EditLifeCycleMode"), Is.False);
                Assert.That(GetMember<bool>(page.Instance, "AddLifeCycleMode"), Is.False);
                Assert.That(apiConnection.Queries, Does.Not.Contain(OwnerQueries.updateOwnerLifeCycle));
            });
        }

        [Test]
        public async Task PopupCloseButton_ClosesEditPopup()
        {
            await using BunitContext context = CreateContext();
            RecordingOwnerLifecycleApiConnection apiConnection = new()
            {
                OwnerLifeCycleStates = [new OwnerLifeCycleState { Id = 3, Name = "Draft", ActiveState = true }]
            };
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            SimulatedUserConfig userConfig = CreateUserConfig();
            context.Services.AddSingleton<UserConfig>(userConfig);
            IRenderedComponent<SettingsOwnerLifecycles> page = RenderPage(context);

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("edit")).Single().Click());
            await page.InvokeAsync(() => page.Find("button.popup-close").Click());

            Assert.That(GetMember<bool>(page.Instance, "EditLifeCycleMode"), Is.False);
        }

        [Test]
        public async Task DeleteButton_ConfirmRemovesState()
        {
            await using BunitContext context = CreateContext();
            RecordingOwnerLifecycleApiConnection apiConnection = new()
            {
                OwnerLifeCycleStates = [new OwnerLifeCycleState { Id = 9, Name = "Obsolete", ActiveState = false }]
            };
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            SimulatedUserConfig userConfig = CreateUserConfig();
            context.Services.AddSingleton<UserConfig>(userConfig);
            IRenderedComponent<SettingsOwnerLifecycles> page = RenderPage(context);

            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("delete")).Single().Click());
            page.WaitForAssertion(() => Assert.That(page.Markup, Does.Contain(userConfig.GetText("U5219") + "Obsolete?")));
            await page.InvokeAsync(() => FindButtons(page, userConfig.GetText("delete")).Last().Click());

            page.WaitForAssertion(() => Assert.That(GetMember<List<OwnerLifeCycleState>>(page.Instance, "OwnerLifeCycleStates"), Is.Empty));
            Assert.That(GetMember<bool>(page.Instance, "DeleteLifeCycleMode"), Is.False);
        }

        [Test]
        public async Task DeleteLifeCycle_ApiErrorIsReported()
        {
            await using BunitContext context = CreateContext();
            RecordingOwnerLifecycleApiConnection apiConnection = new() { ThrowOnQuery = OwnerQueries.deleteOwnerLifeCycle };
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            SimulatedUserConfig userConfig = CreateUserConfig();
            context.Services.AddSingleton<UserConfig>(userConfig);
            IRenderedComponent<SettingsOwnerLifecycles> page = RenderPage(context);
            OwnerLifeCycleState state = new() { Id = 9, Name = "Obsolete" };
            SetMember(page.Instance, "OwnerLifeCycleStates", new List<OwnerLifeCycleState> { state });
            SetMember(page.Instance, "actLifeCycleState", state);
            SetMember(page.Instance, "DeleteLifeCycleMode", true);

            await page.InvokeAsync(async () => await InvokePrivateTask(page.Instance, "DeleteLifeCycle"));

            Assert.Multiple(() =>
            {
                Assert.That(GetMember<List<OwnerLifeCycleState>>(page.Instance, "OwnerLifeCycleStates"), Has.Count.EqualTo(1));
                Assert.That(GetMember<bool>(page.Instance, "DeleteLifeCycleMode"), Is.True);
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Exception != null && message.Title == userConfig.GetText("delete_owner_lc_state")));
            });
        }

        [Test]
        public async Task SaveLifeCycle_EmptyNameIsRejected()
        {
            await using BunitContext context = CreateContext();
            RecordingOwnerLifecycleApiConnection apiConnection = new();
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            SimulatedUserConfig userConfig = CreateUserConfig();
            context.Services.AddSingleton<UserConfig>(userConfig);
            IRenderedComponent<SettingsOwnerLifecycles> page = RenderPage(context);
            SetMember(page.Instance, "AddLifeCycleMode", true);
            SetMember(page.Instance, "EditLifeCycleMode", true);
            SetMember(page.Instance, "actLifeCycleState", new OwnerLifeCycleState { Name = "" });

            await page.InvokeAsync(async () => await InvokePrivateTask(page.Instance, "SaveLifeCycle"));

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.Queries, Does.Not.Contain(OwnerQueries.newOwnerLifeCycle));
                Assert.That(GetMember<bool>(page.Instance, "EditLifeCycleMode"), Is.True);
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Message == userConfig.GetText("E5102") && message.Error));
            });
        }

        [Test]
        public async Task SaveLifeCycle_SanitizedNameIsReportedAndSaved()
        {
            await using BunitContext context = CreateContext();
            RecordingOwnerLifecycleApiConnection apiConnection = new();
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            SimulatedUserConfig userConfig = CreateUserConfig();
            context.Services.AddSingleton<UserConfig>(userConfig);
            IRenderedComponent<SettingsOwnerLifecycles> page = RenderPage(context);
            SetMember(page.Instance, "AddLifeCycleMode", true);
            SetMember(page.Instance, "EditLifeCycleMode", true);
            SetMember(page.Instance, "actLifeCycleState", new OwnerLifeCycleState { Name = "  Spaced  " });

            await page.InvokeAsync(async () => await InvokePrivateTask(page.Instance, "SaveLifeCycle"));

            Assert.Multiple(() =>
            {
                Assert.That(GetMember<List<OwnerLifeCycleState>>(page.Instance, "OwnerLifeCycleStates")[0].Name, Is.EqualTo("Spaced"));
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Message == userConfig.GetText("U0001")));
            });
        }

        [Test]
        public async Task SaveLifeCycle_AddWithoutReturnedIdIsReported()
        {
            await using BunitContext context = CreateContext();
            RecordingOwnerLifecycleApiConnection apiConnection = new() { ReturnNoNewIds = true };
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            SimulatedUserConfig userConfig = CreateUserConfig();
            context.Services.AddSingleton<UserConfig>(userConfig);
            IRenderedComponent<SettingsOwnerLifecycles> page = RenderPage(context);
            SetMember(page.Instance, "AddLifeCycleMode", true);
            SetMember(page.Instance, "EditLifeCycleMode", true);
            SetMember(page.Instance, "actLifeCycleState", new OwnerLifeCycleState { Name = "Retired" });

            await page.InvokeAsync(async () => await InvokePrivateTask(page.Instance, "SaveLifeCycle"));

            Assert.Multiple(() =>
            {
                Assert.That(GetMember<List<OwnerLifeCycleState>>(page.Instance, "OwnerLifeCycleStates"), Is.Empty);
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Message == userConfig.GetText("E5293") && message.Error));
            });
        }

        [Test]
        public async Task SaveLifeCycle_UpdateOfOtherIdIsReported()
        {
            await using BunitContext context = CreateContext();
            RecordingOwnerLifecycleApiConnection apiConnection = new() { UpdatedIdOverride = 999 };
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            SimulatedUserConfig userConfig = CreateUserConfig();
            context.Services.AddSingleton<UserConfig>(userConfig);
            IRenderedComponent<SettingsOwnerLifecycles> page = RenderPage(context);
            OwnerLifeCycleState current = new() { Id = 5, Name = "Draft" };
            SetMember(page.Instance, "OwnerLifeCycleStates", new List<OwnerLifeCycleState> { current });
            SetMember(page.Instance, "actLifeCycleState", new OwnerLifeCycleState(current) { Name = "Published" });
            SetMember(page.Instance, "EditLifeCycleMode", true);

            await page.InvokeAsync(async () => await InvokePrivateTask(page.Instance, "SaveLifeCycle"));

            Assert.Multiple(() =>
            {
                Assert.That(GetMember<List<OwnerLifeCycleState>>(page.Instance, "OwnerLifeCycleStates")[0].Name, Is.EqualTo("Draft"));
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Message == userConfig.GetText("E5293") && message.Error));
            });
        }

        [Test]
        public async Task SaveLifeCycle_UpdateOfUnlistedStateKeepsList()
        {
            await using BunitContext context = CreateContext();
            RecordingOwnerLifecycleApiConnection apiConnection = new();
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<UserConfig>(CreateUserConfig());
            IRenderedComponent<SettingsOwnerLifecycles> page = RenderPage(context);
            SetMember(page.Instance, "OwnerLifeCycleStates", new List<OwnerLifeCycleState> { new() { Id = 1, Name = "Other" } });
            SetMember(page.Instance, "actLifeCycleState", new OwnerLifeCycleState { Id = 5, Name = "Unlisted" });
            SetMember(page.Instance, "EditLifeCycleMode", true);

            await page.InvokeAsync(async () => await InvokePrivateTask(page.Instance, "SaveLifeCycle"));

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.Queries, Does.Contain(OwnerQueries.updateOwnerLifeCycle));
                Assert.That(GetMember<List<OwnerLifeCycleState>>(page.Instance, "OwnerLifeCycleStates").Select(state => state.Name).ToList(), Is.EqualTo(new List<string> { "Other" }));
                Assert.That(GetMember<bool>(page.Instance, "EditLifeCycleMode"), Is.False);
            });
        }

        [Test]
        public async Task SaveLifeCycle_ApiErrorIsReported()
        {
            await using BunitContext context = CreateContext();
            RecordingOwnerLifecycleApiConnection apiConnection = new() { ThrowOnQuery = OwnerQueries.newOwnerLifeCycle };
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            SimulatedUserConfig userConfig = CreateUserConfig();
            context.Services.AddSingleton<UserConfig>(userConfig);
            IRenderedComponent<SettingsOwnerLifecycles> page = RenderPage(context);
            SetMember(page.Instance, "AddLifeCycleMode", true);
            SetMember(page.Instance, "EditLifeCycleMode", true);
            SetMember(page.Instance, "actLifeCycleState", new OwnerLifeCycleState { Name = "Retired" });

            await page.InvokeAsync(async () => await InvokePrivateTask(page.Instance, "SaveLifeCycle"));

            Assert.Multiple(() =>
            {
                Assert.That(GetMember<bool>(page.Instance, "EditLifeCycleMode"), Is.True);
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Exception != null && message.Title == userConfig.GetText("edit_owner_lc_state")));
            });
        }

        private IRenderedComponent<SettingsOwnerLifecycles> RenderPage(BunitContext context)
        {
            Action<Exception?, string, string, bool> displayMessage = (exception, title, message, error) => messages.Add((exception, title, message, error));
            Task<AuthenticationState> authState = context.Services.GetRequiredService<AuthenticationStateProvider>().GetAuthenticationStateAsync();
            return context.Render<SettingsOwnerLifecycles>(parameters => parameters
                .AddCascadingValue(displayMessage)
                .AddCascadingValue(authState));
        }

        private static List<IElement> FindButtons(IRenderedComponent<SettingsOwnerLifecycles> page, string text)
        {
            return [.. page.FindAll("button").Where(button => button.TextContent.Trim() == text)];
        }

        private static BunitContext CreateContext(string role = Roles.Admin)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new AllowAllAuthStateProvider(role));
            context.Services.AddSingleton<GlobalConfig>(new SimulatedGlobalConfig());
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddSingleton(typeof(IStringLocalizer<>), typeof(EmptyStringLocalizer<>));
            return context;
        }

        private static SimulatedUserConfig CreateUserConfig(string role = Roles.Admin)
        {
            SimulatedUserConfig userConfig = new();
            userConfig.User.Roles = [role];
            userConfig.AllowManualOwnerAdmin = true;
            userConfig.ModIconify = false;
            return userConfig;
        }

        private static void SetMember<T>(object instance, string memberName, T value)
        {
            Type type = instance.GetType();
            PropertyInfo? property = type.GetProperty(memberName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (property != null)
            {
                property.SetValue(instance, value);
                return;
            }

            FieldInfo? field = type.GetField(memberName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (field != null)
            {
                field.SetValue(instance, value);
                return;
            }

            throw new MissingMemberException(type.FullName, memberName);
        }

        private static T GetMember<T>(object instance, string memberName)
        {
            Type type = instance.GetType();
            PropertyInfo? property = type.GetProperty(memberName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (property != null)
            {
                return (T)property.GetValue(instance)!;
            }

            FieldInfo? field = type.GetField(memberName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (field != null)
            {
                return (T)field.GetValue(instance)!;
            }

            throw new MissingMemberException(type.FullName, memberName);
        }

        private static async Task InvokePrivateTask(object instance, string methodName, params object?[] args)
        {
            MethodInfo method = instance.GetType().GetMethod(methodName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(instance.GetType().FullName, methodName);
            Task task = (Task)method.Invoke(instance, args)!;
            await task;
        }

        private sealed class RecordingOwnerLifecycleApiConnection : SimulatedApiConnection
        {
            public List<string> Queries { get; } = [];
            public List<OwnerLifeCycleState> OwnerLifeCycleStates { get; set; } = [];
            public int NewId { get; set; } = 10;
            public string? ThrowOnQuery { get; set; }
            public bool ReturnNoNewIds { get; set; }
            public int? UpdatedIdOverride { get; set; }
            public TaskCompletionSource<bool>? PendingFetch { get; set; }

            public override async Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                Queries.Add(query);
                if (query == ThrowOnQuery)
                {
                    throw new InvalidOperationException($"Simulated failure of {query}");
                }

                if (query == OwnerQueries.getOwnerLifeCycleStates && PendingFetch != null)
                {
                    await PendingFetch.Task;
                }
                return await Answer<QueryResponseType>(query, variables);
            }

            private Task<QueryResponseType> Answer<QueryResponseType>(string query, object? variables)
            {
                if (query == OwnerQueries.getOwnerLifeCycleStates && typeof(QueryResponseType) == typeof(List<OwnerLifeCycleState>))
                {
                    List<OwnerLifeCycleState> result = OwnerLifeCycleStates.Select(state => new OwnerLifeCycleState(state)).ToList();
                    return Task.FromResult((QueryResponseType)(object)result);
                }

                if (query == OwnerQueries.newOwnerLifeCycle && typeof(QueryResponseType) == typeof(ReturnIdWrapper))
                {
                    if (ReturnNoNewIds)
                    {
                        return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper { ReturnIds = null });
                    }
                    ReturnId[] returnIds = new ReturnId[1];
                    returnIds[0] = new ReturnId { NewId = NewId };
                    return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper { ReturnIds = returnIds });
                }

                if (query == OwnerQueries.updateOwnerLifeCycle && typeof(QueryResponseType) == typeof(ReturnId))
                {
                    return Task.FromResult((QueryResponseType)(object)new ReturnId { UpdatedId = UpdatedIdOverride ?? GetIntValue(variables, "id") });
                }

                if (query == OwnerQueries.deleteOwnerLifeCycle && typeof(QueryResponseType) == typeof(ReturnId))
                {
                    return Task.FromResult((QueryResponseType)(object)new ReturnId { DeletedId = GetIntValue(variables, "id") });
                }

                throw new InvalidOperationException($"Unexpected query: {query}");
            }

            private static int GetIntValue(object? variables, string name)
            {
                PropertyInfo? property = variables?.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
                return property == null ? 0 : Convert.ToInt32(property.GetValue(variables));
            }
        }

        private sealed class EmptyStringLocalizer<T> : IStringLocalizer<T>
        {
            public LocalizedString this[string name] => new(name, name, resourceNotFound: true);

            public LocalizedString this[string name, params object[] arguments] => new(name, string.Format(name, arguments), resourceNotFound: true);

            public IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures) => [];

        }
    }
}
