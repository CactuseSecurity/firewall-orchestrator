using Bunit;
using FWO.Api.Client;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Config.Api.Data;
using FWO.Data;
using FWO.Data.Enums;
using FWO.Middleware.Client;
using FWO.Services.EventMediator.Interfaces;
using FWO.Services.EventMediator.Events;
using FWO.Test.Mocks;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Shared;
using FWO.Ui.Services;
using FWO.Ui.Services.Theme;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Reflection;
using System.Security.Claims;

namespace FWO.Test
{
    [TestFixture]
    internal class UiSettingsDefaultsTest
    {
        private const string kCertificatePem = """
            -----BEGIN CERTIFICATE-----
            test-certificate
            -----END CERTIFICATE-----
            """;

        [Test]
        public async Task SettingsDefaults_RendersGlobalIconifyToggle()
        {
            await using BunitContext context = CreateContext();
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context);

            wrapper.WaitForAssertion(() =>
            {
                Assert.That(wrapper.Find("#cbx_default_iconify"), Is.Not.Null);
                Assert.That(wrapper.FindComponents<Dropdown<TokenLifetimeUnit>>(), Has.Count.EqualTo(3));
            });
            foreach (IRenderedComponent<Dropdown<TokenLifetimeUnit>> dropdown in wrapper.FindComponents<Dropdown<TokenLifetimeUnit>>())
            {
                dropdown.Find("input").Focus();
            }
            Assert.That(wrapper.FindAll("button.dropdown-item").Select(item => item.TextContent.Trim()),
                Does.Contain("Minuten"));
        }

        [Test]
        public async Task SettingsDefaults_DisplaysInternalCaCertificate()
        {
            await using BunitContext context = CreateContext();

            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context);

            wrapper.WaitForAssertion(() =>
                Assert.That(wrapper.Find("pre").TextContent, Does.Contain(kCertificatePem)));
        }

        [Test]
        public async Task SettingsDefaults_CopiesInternalCaCertificate()
        {
            await using BunitContext context = CreateContext();
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context);
            wrapper.WaitForAssertion(() => Assert.That(wrapper.FindAll("button"), Is.Not.Empty));

            wrapper.FindAll("button")[0].Click();

            JSRuntimeInvocation invocation = context.JSInterop.VerifyInvoke("copyText");
            Assert.That(invocation.Arguments[0], Is.EqualTo(kCertificatePem));
        }

        [Test]
        public async Task SettingsDefaults_DownloadsInternalCaCertificate()
        {
            await using BunitContext context = CreateContext();
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context);
            wrapper.WaitForAssertion(() => Assert.That(wrapper.FindAll("button"), Is.Not.Empty));

            wrapper.FindAll("button")[1].Click();

            JSRuntimeInvocation invocation = context.JSInterop.VerifyInvoke("DownloadFile");
            Assert.Multiple(() =>
            {
                Assert.That(invocation.Arguments[0], Is.EqualTo("fworch-internal-ca.crt"));
                Assert.That(invocation.Arguments[1], Is.EqualTo("application/x-pem-file"));
                Assert.That(invocation.Arguments[2], Is.EqualTo(kCertificatePem));
            });
        }

        [Test]
        public async Task SettingsDefaults_SavePersistsSelectedLanguageAndIconifySetting()
        {
            await using BunitContext context = CreateSavingContext(out RecordingSettingsApiConn apiConnection);
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context);

            wrapper.WaitForAssertion(() =>
            {
                Assert.That(wrapper.Find("#cbx_default_iconify"), Is.Not.Null);
                Assert.That(wrapper.FindComponent<CustomLogoUpload>(), Is.Not.Null);
            });

            SettingsDefaults component = wrapper.FindComponent<SettingsDefaults>().Instance;
            SetPrivateField(component, "selectedLanguage", new Language { Name = "German", CultureInfo = "de-DE" });
            ConfigData configData = GetPrivateField<ConfigData>(component, "configData");
            configData.ModIconify = !configData.ModIconify;

            await InvokePrivateAsync(component, "Save");

            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.UpsertConfigCallCount, Is.EqualTo(1));
                Assert.That(apiConnection.LastUpsertConfigItems.Any(item => item.Key == "DefaultLanguage" && item.Value == "German"), Is.True);
                Assert.That(apiConnection.LastUpsertConfigItems.Any(item => item.Key == "modIconify"), Is.True);
            });
        }

        [TestCase(250, 250)]
        [TestCase(10, GlobalConst.kMinRestResponseObjectLimit)]
        [TestCase(0, GlobalConst.kDefaultMaxRestResponseObjectLimit)]
        [TestCase(GlobalConst.kMaxRestResponseObjectLimitCeiling + 1, GlobalConst.kMaxRestResponseObjectLimitCeiling)]
        public async Task SettingsDefaults_SaveStoresTheUsableRestResponseObjectLimit(int enteredLimit, int storedLimit)
        {
            await using BunitContext context = CreateSavingContext(out RecordingSettingsApiConn apiConnection);
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context);

            wrapper.WaitForAssertion(() => Assert.That(wrapper.Find("#maxRestResponseObjectLimit"), Is.Not.Null));

            SettingsDefaults component = wrapper.FindComponent<SettingsDefaults>().Instance;
            ConfigData configData = GetPrivateField<ConfigData>(component, "configData");
            configData.MaxRestResponseObjectLimit = enteredLimit;

            await InvokePrivateAsync(component, "Save");

            // only changed values are written, the default is not
            ConfigItem? storedItem = apiConnection.LastUpsertConfigItems.SingleOrDefault(item => item.Key == "maxRestResponseObjectLimit");
            Assert.Multiple(() =>
            {
                Assert.That(configData.MaxRestResponseObjectLimit, Is.EqualTo(storedLimit));
                Assert.That(storedItem?.Value ?? GlobalConst.kDefaultMaxRestResponseObjectLimit.ToString(), Is.EqualTo(storedLimit.ToString()));
            });
        }

        [Test]
        public async Task SettingsDefaults_SaveRejectsInvalidTokenLifetimes()
        {
            await using BunitContext context = CreateSavingContext(out RecordingSettingsApiConn apiConnection);
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context);

            wrapper.WaitForAssertion(() => Assert.That(wrapper.Find("#cbx_default_iconify"), Is.Not.Null));

            SettingsDefaults component = wrapper.FindComponent<SettingsDefaults>().Instance;
            RecordingMessageSink sink = new();
            SetPrivateField(component, "DisplayMessageInUi", sink.Handler);
            SetPrivateField(component, "accessTokenLifetimeValue", 0);
            SetPrivateField(component, "accessTokenLifetimeUnit", TokenLifetimeUnit.Minutes);
            SetPrivateField(component, "refreshTokenLifetimeValue", 1);
            SetPrivateField(component, "refreshTokenLifetimeUnit", TokenLifetimeUnit.Minutes);

            await InvokePrivateAsync(component, "Save");

            Assert.Multiple(() =>
            {
                Assert.That(sink.Messages, Has.Count.EqualTo(1));
                Assert.That(sink.Messages[0].IsError, Is.True);
                Assert.That(apiConnection.UpsertConfigCallCount, Is.Zero);
            });
        }

        [Test]
        public async Task SettingsDefaults_SaveRejectsASessionLifetimeShorterThanTheRefreshTokenLifetime()
        {
            await using BunitContext context = CreateSavingContext(out RecordingSettingsApiConn apiConnection);
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context);

            wrapper.WaitForAssertion(() => Assert.That(wrapper.Find("#sessionMaxLifetime"), Is.Not.Null));

            SettingsDefaults component = wrapper.FindComponent<SettingsDefaults>().Instance;
            RecordingMessageSink sink = new();
            SetPrivateField(component, "DisplayMessageInUi", sink.Handler);
            SetPrivateField(component, "refreshTokenLifetimeValue", 2);
            SetPrivateField(component, "refreshTokenLifetimeUnit", TokenLifetimeUnit.Days);
            SetPrivateField(component, "sessionMaxLifetimeValue", 1);
            SetPrivateField(component, "sessionMaxLifetimeUnit", TokenLifetimeUnit.Days);

            await InvokePrivateAsync(component, "Save");

            Assert.Multiple(() =>
            {
                Assert.That(sink.Messages, Has.Count.EqualTo(1));
                Assert.That(sink.Messages[0].IsError, Is.True);
                Assert.That(apiConnection.UpsertConfigCallCount, Is.Zero);
            });
        }

        [Test]
        public async Task SettingsDefaults_SaveStoresTheSessionMaxLifetime()
        {
            await using BunitContext context = CreateSavingContext(out RecordingSettingsApiConn apiConnection);
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context);

            wrapper.WaitForAssertion(() => Assert.That(wrapper.Find("#sessionMaxLifetime"), Is.Not.Null));

            SettingsDefaults component = wrapper.FindComponent<SettingsDefaults>().Instance;
            SetPrivateField(component, "sessionMaxLifetimeValue", 3);
            SetPrivateField(component, "sessionMaxLifetimeUnit", TokenLifetimeUnit.Days);

            await InvokePrivateAsync(component, "Save");

            ConfigData configData = GetPrivateField<ConfigData>(component, "configData");
            Assert.Multiple(() =>
            {
                Assert.That(apiConnection.UpsertConfigCallCount, Is.EqualTo(1));
                Assert.That(configData.SessionMaxLifetime, Is.EqualTo(3));
                Assert.That(apiConnection.LastUpsertConfigItems.Any(item => item.Key == "sessionMaxLifetime" && item.Value == "3"), Is.True);
            });
        }

        [Test]
        public void SettingsDefaults_SessionMaxLifetimeUnitUpdatesMinimum()
        {
            SettingsDefaults component = new();
            SetPrivateField(component, "sessionMaxLifetimeValue", 1);
            SetPrivateField(component, "sessionMaxLifetimeUnit", TokenLifetimeUnit.Days);

            InvokePrivate(component, "SetSessionMaxLifetimeUnit", TokenLifetimeUnit.Minutes);

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<TokenLifetimeUnit>(component, "sessionMaxLifetimeUnit"), Is.EqualTo(TokenLifetimeUnit.Minutes));
                Assert.That(GetPrivateField<int>(component, "DynamicSessionMaxLifetimeMinValue"), Is.EqualTo(5));
                Assert.That(GetPrivateField<int>(component, "sessionMaxLifetimeValue"), Is.EqualTo(5));
            });
        }

        [TestCase(TokenLifetimeUnit.Minutes, 5)]
        [TestCase(TokenLifetimeUnit.Hours, 1)]
        public void SettingsDefaults_AccessTokenLifetimeUnitUpdatesMinimum(TokenLifetimeUnit unit, int expectedMinimum)
        {
            SettingsDefaults component = new();
            SetPrivateField(component, "accessTokenLifetimeValue", 1);
            SetPrivateField(component, "accessTokenLifetimeUnit", TokenLifetimeUnit.Hours);
            SetPrivateField(component, "DynamicAccessTokenLifetimeMinValue", 1);

            InvokePrivate(component, "SetAccessTokenLifetimeUnit", unit);

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<TokenLifetimeUnit>(component, "accessTokenLifetimeUnit"), Is.EqualTo(unit));
                Assert.That(GetPrivateField<int>(component, "DynamicAccessTokenLifetimeMinValue"), Is.EqualTo(expectedMinimum));
                Assert.That(GetPrivateField<int>(component, "accessTokenLifetimeValue"), Is.EqualTo(expectedMinimum));
            });
        }

        [Test]
        public void SettingsDefaults_RefreshTokenLifetimeUnitUpdatesUnitAndPreservesValidValue()
        {
            SettingsDefaults component = new();
            SetPrivateField(component, "refreshTokenLifetimeValue", 2);
            SetPrivateField(component, "refreshTokenLifetimeUnit", TokenLifetimeUnit.Hours);
            SetPrivateField(component, "DynamicRefreshTokenLifetimeMinValue", 1);

            InvokePrivate(component, "SetRefreshTokenLifetimeUnit", TokenLifetimeUnit.Minutes);

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<TokenLifetimeUnit>(component, "refreshTokenLifetimeUnit"), Is.EqualTo(TokenLifetimeUnit.Minutes));
                Assert.That(GetPrivateField<int>(component, "DynamicRefreshTokenLifetimeMinValue"), Is.EqualTo(5));
                Assert.That(GetPrivateField<int>(component, "refreshTokenLifetimeValue"), Is.EqualTo(5));
            });
        }

        [Test]
        public void SettingsDefaults_TokenLifetimeUnitDoesNothingWhenUnitIsUnchanged()
        {
            SettingsDefaults component = new();
            SetPrivateField(component, "accessTokenLifetimeValue", 7);
            SetPrivateField(component, "accessTokenLifetimeUnit", TokenLifetimeUnit.Hours);
            SetPrivateField(component, "DynamicAccessTokenLifetimeMinValue", 3);

            InvokePrivate(component, "SetAccessTokenLifetimeUnit", TokenLifetimeUnit.Hours);

            Assert.Multiple(() =>
            {
                Assert.That(GetPrivateField<int>(component, "accessTokenLifetimeValue"), Is.EqualTo(7));
                Assert.That(GetPrivateField<int>(component, "DynamicAccessTokenLifetimeMinValue"), Is.EqualTo(3));
            });
        }

        [Test]
        public async Task SettingsDefaults_InitializationFailures_KeepLoadingAndRejectSave()
        {
            await using BunitContext context = CreateContext(new ThrowingCertificateProvider());
            SimulatedGlobalConfig globalConfig = (SimulatedGlobalConfig)context.Services.GetRequiredService<GlobalConfig>();
            globalConfig.Dispose();

            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context);
            SettingsDefaults component = wrapper.FindComponent<SettingsDefaults>().Instance;
            RecordingMessageSink sink = new();
            SetPrivateField(component, "DisplayMessageInUi", sink.Handler);

            Assert.That(GetPrivateField<ConfigData?>(component, "configData"), Is.Null);
            Assert.That(wrapper.FindAll("pre"), Is.Empty);
            await InvokePrivateAsync(component, "Save");
            Assert.That(sink.Messages[^1].IsError, Is.True);

            MethodInfo? isValid = typeof(SettingsDefaults).GetMethod("IsTokenLifetimeValid", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(isValid, Is.Not.Null);
            Assert.That(isValid!.Invoke(component, null), Is.False);
        }

        [Test]
        public async Task SettingsDefaults_FileUploadOutcomes_UpdateLogoOrReportError()
        {
            await using BunitContext context = CreateContext();
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context);
            SettingsDefaults component = wrapper.FindComponent<SettingsDefaults>().Instance;
            RecordingMessageSink sink = new();
            SetPrivateField(component, "DisplayMessageInUi", sink.Handler);

            InvokePrivate(component, "OnFileUploadEvent", (object?)null);
            InvokePrivate(component, "OnFileUploadEvent", new FileUploadEventArgs(false, "logo.png",
                new ErrorBaseModel { Message = "broken logo", InternalException = new IOException("bad file") }));
            Assert.That(sink.Messages[^1].Message, Is.EqualTo("broken logo"));
            Assert.That(sink.Messages[^1].IsError, Is.True);

            InvokePrivate(component, "OnFileUploadEvent", new FileUploadEventArgs(true, "logo.png") { Data = "encoded-logo" });
            Assert.That(GetPrivateField<ConfigData>(component, "configData").CustomLogoData, Is.EqualTo("encoded-logo"));
        }

        [Test]
        public async Task SettingsDefaults_FailedSaveAndInvalidLifetime_ShowErrors()
        {
            await using BunitContext context = CreateSavingContext(out _, out SimulatedGlobalConfig globalConfig);
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context);
            IRenderedComponent<SettingsDefaults> rendered = wrapper.FindComponent<SettingsDefaults>();
            SettingsDefaults component = rendered.Instance;
            RecordingMessageSink sink = new();

            SetPrivateField(component, "accessTokenLifetimeValue", 0);
            rendered.Render();
            Assert.That(rendered.Markup, Does.Contain(new SimulatedUserConfig().GetText("U9037")));

            SetPrivateField(component, "DisplayMessageInUi", sink.Handler);
            SetPrivateField(component, "accessTokenLifetimeValue", 1);
            globalConfig.Dispose();
            await InvokePrivateAsync(component, "Save");
            Assert.That(sink.Messages[^1].IsError, Is.True);
        }

        [Test]
        public async Task SettingsDefaults_AuditorSeesSelectionsButCannotSave()
        {
            await using BunitContext context = CreateContext(role: Roles.Auditor);
            IRenderedComponent<CascadingAuthenticationState> wrapper = RenderComponent(context);
            wrapper.FindComponent<Dropdown<Language>>().Find("input").Focus();
            wrapper.FindComponent<Dropdown<UiThemePreset>>().Find("input").Focus();
            wrapper.FindComponent<Dropdown<RuleOwnershipMode>>().Find("input").Focus();

            Assert.That(wrapper.FindAll("div.settings-actions button.btn-primary[disabled]"), Has.Count.EqualTo(1));
            Assert.That(wrapper.FindAll("button.dropdown-item"), Is.Not.Empty);
        }

        [Test]
        public void SettingsDefaults_UnknownLifetimeUnitsUseSafeFallbacks()
        {
            MethodInfo? toMinutes = typeof(SettingsDefaults).GetMethod("ConvertTokenLifetimeToMinutes", BindingFlags.NonPublic | BindingFlags.Static);
            MethodInfo? minimum = typeof(SettingsDefaults).GetMethod("GetTokenLifetimeMinValue", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.That(toMinutes, Is.Not.Null);
            Assert.That(minimum, Is.Not.Null);

            Assert.That(toMinutes!.Invoke(null, [0, (TokenLifetimeUnit)999]), Is.EqualTo(1));
            Assert.That(minimum!.Invoke(null, [(TokenLifetimeUnit)999]), Is.EqualTo(1));
        }

        private static BunitContext CreateContext(IInternalCaCertificateProvider? certificateProvider = null, string role = Roles.Admin)
        {
            SimulatedGlobalConfig globalConfig = new()
            {
                UiLanguages =
                [
                    new Language { Name = "English", CultureInfo = "en-US" },
                    new Language { Name = "German", CultureInfo = "de-DE" }
                ]
            };

            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new DefaultsSettingsAuthStateProvider(role));
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddSingleton<IEventMediator>(new RecordingEventMediator());
            context.Services.AddSingleton<ApiConnection>(new RecordingSettingsApiConn());
            context.Services.AddSingleton<MiddlewareClient>(new MiddlewareClient("http://localhost/"));
            context.Services.AddSingleton<GlobalConfig>(globalConfig);
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig { User = { Roles = [role] } });
            context.Services.AddSingleton<IInternalCaCertificateProvider>(certificateProvider ?? new TestCertificateProvider());
            return context;
        }

        private static BunitContext CreateSavingContext(out RecordingSettingsApiConn apiConnection)
        {
            return CreateSavingContext(out apiConnection, out _);
        }

        private static BunitContext CreateSavingContext(
            out RecordingSettingsApiConn apiConnection,
            out SimulatedGlobalConfig globalConfig)
        {
            globalConfig = new()
            {
                UiLanguages =
                [
                    new Language { Name = "English", CultureInfo = "en-US" },
                    new Language { Name = "German", CultureInfo = "de-DE" }
                ]
            };

            apiConnection = new RecordingSettingsApiConn();

            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new DefaultsSettingsAuthStateProvider(Roles.Admin));
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddSingleton<IEventMediator>(new RecordingEventMediator());
            context.Services.AddSingleton<ApiConnection>(apiConnection);
            context.Services.AddSingleton<MiddlewareClient>(new MiddlewareClient("http://localhost/"));
            context.Services.AddSingleton<GlobalConfig>(globalConfig);
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());
            context.Services.AddSingleton<IInternalCaCertificateProvider>(new TestCertificateProvider());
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
            Type type = component.GetType();
            FieldInfo? field = type.GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance);
            if (field != null)
            {
                field.SetValue(component, value);
                return;
            }

            PropertyInfo? property = type.GetProperty(fieldName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (property != null)
            {
                property.SetValue(component, value);
                return;
            }

            throw new MissingMemberException(component.GetType().FullName, fieldName);
        }

        private static T GetPrivateField<T>(object component, string fieldName)
        {
            FieldInfo field = component.GetType().GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingFieldException(component.GetType().FullName, fieldName);
            return (T)field.GetValue(component)!;
        }

        private static void InvokePrivate(object component, string methodName, params object?[] parameters)
        {
            MethodInfo method = component.GetType().GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(component.GetType().FullName, methodName);
            method.Invoke(component, parameters);
        }

        private sealed class RecordingMessageSink
        {
            public List<(Exception? Exception, string Title, string Message, bool IsError)> Messages { get; } = [];

            public void Handler(Exception? exception, string title, string message, bool isError)
            {
                Messages.Add((exception, title, message, isError));
            }
        }

        private static IRenderedComponent<CascadingAuthenticationState> RenderComponent(BunitContext context)
        {
            return context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<CascadingValue<Action<Exception?, string, string, bool>>>(child => child
                    .Add(p => p.Value, (_, _, _, _) => { })
                    .AddChildContent<SettingsDefaults>()));
        }

        private sealed class DefaultsSettingsAuthStateProvider : AuthenticationStateProvider
        {
            private readonly AuthenticationState authenticationState;

            public DefaultsSettingsAuthStateProvider(params string[] roles)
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

        private sealed class TestCertificateProvider : IInternalCaCertificateProvider
        {
            /// <inheritdoc />
            public Task<string> GetAsync()
            {
                return Task.FromResult(kCertificatePem);
            }
        }

        private sealed class ThrowingCertificateProvider : IInternalCaCertificateProvider
        {
            public Task<string> GetAsync()
            {
                return Task.FromException<string>(new IOException("certificate unavailable"));
            }
        }
    }
}
