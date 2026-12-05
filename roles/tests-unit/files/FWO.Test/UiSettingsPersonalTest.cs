using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Basics.Enums;
using FWO.Config.Api;
using FWO.Config.Api.Data;
using FWO.Data;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Data.Extensions;
using FWO.Ui.Shared;
using FWO.Ui.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Linq;
using System.Reflection;
using System.Security.Claims;

namespace FWO.Test
{
    [TestFixture]
    internal class UiSettingsPersonalTest
    {
        private static readonly string[] PrivilegedRoles =
        [
            Roles.Admin,
            Roles.Modeller,
            Roles.Recertifier,
            Roles.Reporter
        ];

        private static readonly string[] WorkflowOnlyRoles =
        [
            Roles.Requester,
            Roles.Approver,
            Roles.Planner,
            Roles.Implementer,
            Roles.Reviewer
        ];

        private static readonly string[] ModellerRoles =
        [
            Roles.Admin,
            Roles.Modeller
        ];

        private const int kChangedGlobalUnusedTolerance = 500;
        private const string kChangedGlobalWelcomeMessage = "changed welcome message";

        /// <summary>
        /// Global rows after an admin changed a global setting and the global value of a personal setting.
        /// </summary>
        private static readonly ConfigItem[] kGlobalItemsChangedWhilePageIsOpen =
        [
            new() { Key = "welcomeMessage", Value = kChangedGlobalWelcomeMessage, User = 0 },
            new() { Key = "unusedTolerance", Value = kChangedGlobalUnusedTolerance.ToString(), User = 0 }
        ];
        private static readonly string[] kFirstSaveKeys = ["elementsPerFetch"];
        private static readonly string[] kSecondSaveKeys = ["messageViewTime"];

        [Test]
        public async Task SettingsPersonal_RendersSharedAndRoleGatedSections_ForPrivilegedUser()
        {
            await using BunitContext context = CreateContext(PrivilegedRoles);
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context);

            wrapper.WaitForAssertion(() =>
            {
                Assert.That(wrapper.FindComponents<Dropdown<Language>>(), Has.Count.EqualTo(1));
                Assert.That(wrapper.Find("#cbx_personal_iconify"), Is.Not.Null);
                Assert.That(wrapper.Find("#elementsPerFetch"), Is.Not.Null);
                Assert.That(wrapper.Find("#recertificationDisplayPeriod"), Is.Not.Null);
                Assert.That(wrapper.Find("#overviewDisplayLines"), Is.Not.Null);
                Assert.That(wrapper.Find("label[for='dropdown-input-defaultRulesView']"), Is.Not.Null);
                Assert.That(wrapper.Find("#dropdown-input-defaultRulesView"), Is.Not.Null);
            });
        }

        [Test]
        public async Task SettingsPersonal_HidesRoleGatedSections_ForWorkflowOnlyUser()
        {
            await using BunitContext context = CreateContext(WorkflowOnlyRoles);
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context);

            wrapper.WaitForAssertion(() =>
            {
                Assert.That(wrapper.FindComponents<Dropdown<Language>>(), Has.Count.EqualTo(1));
                Assert.That(wrapper.Find("#cbx_personal_iconify"), Is.Not.Null);
                Assert.That(wrapper.FindAll("#elementsPerFetch"), Is.Empty);
                Assert.That(wrapper.FindAll("#recertificationDisplayPeriod"), Is.Empty);
                Assert.That(wrapper.FindAll("#overviewDisplayLines"), Is.Empty);
            });
        }

        [Test]
        public async Task SettingsPersonal_SavePersistsLanguageAndConfigChanges()
        {
            await using BunitContext context = CreateSavingContext(PrivilegedRoles, out RecordingSettingsApiConn apiConnection, out UserConfig userConfig);
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context);

            wrapper.WaitForAssertion(() => Assert.That(wrapper.Find("#cbx_personal_iconify"), Is.Not.Null));

            SettingsPersonal component = wrapper.FindComponent<SettingsPersonal>().Instance;
            SetPrivateField(component, "selectedLanguage", new Language { Name = "German", CultureInfo = "de-DE" });
            ConfigData configData = GetPrivateField<ConfigData>(component, "configData");
            configData.ElementsPerFetch += 1;

            await InvokePrivateAsync(component, "Save");

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.UpdateUserLanguageCallCount, Is.EqualTo(1));
                Assert.That(apiConnection.LastUpdatedLanguage, Is.EqualTo("German"));
                Assert.That(apiConnection.UpsertConfigCallCount, Is.EqualTo(1));
                Assert.That(apiConnection.LastUpsertConfigItems.Any(item => item.Key == "elementsPerFetch"), Is.True);
                Assert.That(userConfig.User.Language, Is.EqualTo("German"));
            });
        }

        [Test]
        public async Task SettingsPersonal_SaveSkipsLanguageUpdateWhenLanguageIsUnchanged()
        {
            await using BunitContext context = CreateSavingContext(ModellerRoles, out RecordingSettingsApiConn apiConnection, out _);
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context);

            wrapper.WaitForAssertion(() => Assert.That(wrapper.Find("#cbx_personal_iconify"), Is.Not.Null));

            SettingsPersonal component = wrapper.FindComponent<SettingsPersonal>().Instance;
            ConfigData configData = GetPrivateField<ConfigData>(component, "configData");
            configData.ElementsPerFetch += 2;

            await InvokePrivateAsync(component, "Save");

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.UpdateUserLanguageCallCount, Is.Zero);
                Assert.That(apiConnection.UpsertConfigCallCount, Is.EqualTo(1));
            });
        }

        /// <summary>
        /// Saving writes only the settings changed on the page: global values changed while the page is open are not
        /// stored as personal values, and a second save writes only what changed since the first one.
        /// </summary>
        [Test]
        public async Task SettingsPersonal_SaveWritesOnlySettingsChangedOnPage()
        {
            await using BunitContext context = CreateSavingContext(PrivilegedRoles, out RecordingSettingsApiConn apiConnection, out UserConfig userConfig);
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context);

            wrapper.WaitForAssertion(() => Assert.That(wrapper.Find("#cbx_personal_iconify"), Is.Not.Null));

            SettingsPersonal component = wrapper.FindComponent<SettingsPersonal>().Instance;
            ConfigData configData = GetPrivateField<ConfigData>(component, "configData");
            userConfig.GlobalConfig!.SubscriptionUpdateHandler(kGlobalItemsChangedWhilePageIsOpen);
            configData.ElementsPerFetch += 1;
            await InvokePrivateAsync(component, "Save");
            List<string> firstSaveKeys = [.. apiConnection.LastUpsertConfigItems.Select(item => item.Key)];

            configData.MessageViewTime += 1;
            await InvokePrivateAsync(component, "Save");

            Assert.Multiple(() =>
            {
                Assert.That(firstSaveKeys, Is.EqualTo(kFirstSaveKeys));
                Assert.That(apiConnection.LastUpsertConfigItems.Select(item => item.Key), Is.EqualTo(kSecondSaveKeys));
                Assert.That(userConfig.UnusedTolerance, Is.EqualTo(kChangedGlobalUnusedTolerance));
                Assert.That(userConfig.WelcomeMessage, Is.EqualTo(kChangedGlobalWelcomeMessage));
            });
        }

        [Test]
        public async Task SettingsPersonal_OpenedDropdownsListLanguagesAndCollapseStates()
        {
            await using BunitContext context = CreateContext(PrivilegedRoles);
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context);
            wrapper.WaitForAssertion(() => Assert.That(wrapper.Find("#cbx_personal_iconify"), Is.Not.Null));

            List<string> openedMarkups = [];
            foreach (string inputId in wrapper.FindAll("input[id^='dropdown-input-']").Select(input => input.Id ?? "").ToList())
            {
                await wrapper.InvokeAsync(() => wrapper.Find($"#{inputId}").Focus());
                openedMarkups.Add(wrapper.Markup);
            }
            string collapsedText = PreferredCollapseState.Collapsed.ToString(context.Services.GetRequiredService<UserConfig>());

            Assert.Multiple(() =>
            {
                Assert.That(openedMarkups.Any(markup => markup.Contains("German")), Is.True);
                Assert.That(openedMarkups.Any(markup => markup.Contains(collapsedText)), Is.True);
            });
        }

        [Test]
        public async Task SettingsPersonal_HidesRecertificationSection_WhenRecertifyingOwners()
        {
            await using BunitContext context = CreateContext(PrivilegedRoles);
            context.Services.GetRequiredService<UserConfig>().RecertificationMode = RecertificationMode.OwnersAndRules;
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context);

            wrapper.WaitForAssertion(() =>
            {
                Assert.That(wrapper.Find("#elementsPerFetch"), Is.Not.Null);
                Assert.That(wrapper.FindAll("#recertificationDisplayPeriod"), Is.Empty);
            });
        }

        [Test]
        public async Task SettingsPersonal_ShowsLoadingAndReportsError_WhenConfigCannotBeRead()
        {
            List<string> messages = [];
            await using BunitContext context = CreateContext(PrivilegedRoles);
            // the help link reads the language of the user, which a disposed config refuses
            context.ComponentFactories.AddStub<HelpLink>();
            UserConfig userConfig = context.Services.GetRequiredService<UserConfig>();
            userConfig.Dispose();
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context, messages);

            wrapper.WaitForAssertion(() => Assert.That(messages, Has.Count.EqualTo(1)));
            await InvokePrivateAsync(wrapper.FindComponent<SettingsPersonal>().Instance, "Save");

            Assert.Multiple(() =>
            {
                Assert.That(wrapper.FindComponents<Loading>(), Has.Count.EqualTo(1));
                Assert.That(wrapper.FindAll("#cbx_personal_iconify"), Is.Empty);
                Assert.That(messages[0], Is.EqualTo($"{userConfig.GetText("read_config")}|{userConfig.GetText("E5301")}|False"));
                Assert.That(messages[1], Is.EqualTo($"{userConfig.GetText("personal_settings")}||True"));
            });
        }

        [Test]
        public async Task SettingsPersonal_SaveReportsError_WhenLanguageCannotBeChanged()
        {
            List<string> messages = [];
            await using BunitContext context = CreateContext(PrivilegedRoles);
            UserConfig userConfig = context.Services.GetRequiredService<UserConfig>();
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context, messages);
            wrapper.WaitForAssertion(() => Assert.That(wrapper.Find("#cbx_personal_iconify"), Is.Not.Null));
            SettingsPersonal component = wrapper.FindComponent<SettingsPersonal>().Instance;
            SetPrivateField(component, "selectedLanguage", new Language { Name = "German", CultureInfo = "de-DE" });

            // a disposed user config refuses to change the language
            userConfig.Dispose();
            await InvokePrivateAsync(component, "Save");

            Assert.Multiple(() =>
            {
                Assert.That(messages, Is.EqualTo(new List<string> { $"{userConfig.GetText("change_language")}||True" }));
                Assert.That(userConfig.User.Language, Is.EqualTo("English"));
            });
        }

        private static BunitContext CreateContext(params string[] roles)
        {
            SimulatedGlobalConfig globalConfig = new()
            {
                UiLanguages =
                [
                    new Language { Name = "English", CultureInfo = "en-US" },
                    new Language { Name = "German", CultureInfo = "de-DE" }
                ]
            };
            SimulatedUserConfig userConfig = new();
            userConfig.User.Language = "English";
            userConfig.User.Roles = [.. roles];

            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new PersonalSettingsAuthStateProvider(roles));
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddSingleton<ApiConnection>(new SimulatedApiConnection());
            context.Services.AddSingleton<GlobalConfig>(globalConfig);
            context.Services.AddSingleton<UserConfig>(userConfig);
            return context;
        }

        private static BunitContext CreateSavingContext(string[] roles, out RecordingSettingsApiConn apiConnection, out UserConfig userConfig)
        {
            SimulatedGlobalConfig globalConfig = new()
            {
                UiLanguages =
                [
                    new Language { Name = "English", CultureInfo = "en-US" },
                    new Language { Name = "German", CultureInfo = "de-DE" }
                ]
            };

            apiConnection = new RecordingSettingsApiConn();
            userConfig = new UserConfig(globalConfig, apiConnection, new UiUser
            {
                DbId = 42,
                Language = "English",
                Roles = [.. roles]
            });

            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new PersonalSettingsAuthStateProvider(roles));
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<GlobalConfig>(globalConfig);
            context.Services.AddSingleton<UserConfig>(userConfig);
            return context;
        }

        private static async Task InvokePrivateAsync(object component, string methodName, params object?[]? args)
        {
            MethodInfo method = component.GetType().GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(component.GetType().FullName, methodName);
            Task task = (Task)(method.Invoke(component, args) ?? throw new InvalidOperationException($"{methodName} returned null task."));
            await task;
        }

        private static void SetPrivateField<T>(object component, string fieldName, T value)
        {
            FieldInfo field = component.GetType().GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingFieldException(component.GetType().FullName, fieldName);
            field.SetValue(component, value);
        }

        private static T GetPrivateField<T>(object component, string fieldName)
        {
            FieldInfo field = component.GetType().GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingFieldException(component.GetType().FullName, fieldName);
            return (T)field.GetValue(component)!;
        }

        private static IRenderedComponent<CascadingAuthenticationState> RenderComponent(BunitContext context, List<string>? messages = null)
        {
            return context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<CascadingValue<Action<Exception?, string, string, bool>>>(child => child
                    .Add(p => p.Value, (_, title, text, isError) => messages?.Add($"{title}|{text}|{isError}"))
                    .AddChildContent<SettingsPersonal>()));
        }

        private sealed class PersonalSettingsAuthStateProvider : AuthenticationStateProvider
        {
            private readonly AuthenticationState authenticationState;

            public PersonalSettingsAuthStateProvider(IEnumerable<string> roles)
            {
                ClaimsIdentity identity = new(
                    roles.Select(role => new Claim(ClaimTypes.Role, role)),
                    authenticationType: "Test",
                    nameType: ClaimTypes.Name,
                    roleType: ClaimTypes.Role);
                authenticationState = new AuthenticationState(new ClaimsPrincipal(identity));
            }

            public override Task<AuthenticationState> GetAuthenticationStateAsync()
            {
                return Task.FromResult(authenticationState);
            }
        }
    }
}
