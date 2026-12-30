using Bunit;
using FWO.Api.Client;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Config.Api.Data;
using FWO.Config.File;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Middleware.Client;
using FWO.Services.EventMediator;
using FWO.Test.Mocks;
using FWO.Ui.Auth;
using FWO.Ui.Pages;
using FWO.Ui.Services;
using GraphQL;
using GraphQL.Client.Http;
using GraphQL.Client.Serializer.SystemTextJson;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using NUnit.Framework;
using RestSharp;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Reflection;
using System.Security.Claims;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text.Json;

namespace FWO.Test;

[TestFixture]
[NonParallelizable]
public sealed class UiLoginLogoutTest
{
    [Test]
    public void Login_FirstRender_ShowsLoginFormAndSanitizesWelcomeMessage()
    {
        GlobalConfig globalConfig = new()
        {
            WelcomeMessage = "Welcome <script>alert('xss')</script><strong>user</strong>"
        };
        UserConfig userConfig = UserConfig.ForTextOnly(globalConfig, registerOnChangeHandler: false);

        using BunitContext context = CreateContext(globalConfig, userConfig, out _, out _);

        IRenderedComponent<Login> rendered = context.Render<Login>();

        Assert.That(rendered.Find("#UsernameInput"), Is.Not.Null);
        Assert.That(rendered.Find("#PasswordInput"), Is.Not.Null);
        Assert.That(rendered.Find(".alert-primary").InnerHtml, Does.Contain("<strong>user</strong>"));
        Assert.That(rendered.Find(".alert-primary").InnerHtml, Does.Not.Contain("<script>"));
    }

    [Test]
    public void Login_CustomLogo_ShowsConfiguredLogo()
    {
        GlobalConfig globalConfig = new() { UseCustomLogo = true, CustomLogoData = "custom-logo" };
        UserConfig userConfig = UserConfig.ForTextOnly(globalConfig, registerOnChangeHandler: false);
        using BunitContext context = CreateContext(globalConfig, userConfig, out _, out _);

        IRenderedComponent<Login> rendered = context.Render<Login>();

        Assert.That(rendered.Find("img").GetAttribute("src"), Is.EqualTo("data:image/png;base64, custom-logo"));
    }

    [Test]
    public async Task Login_InputHandlers_UpdateValuesAndClearInvalidState()
    {
        GlobalConfig globalConfig = new();
        UserConfig userConfig = UserConfig.ForTextOnly(globalConfig, registerOnChangeHandler: false);
        using BunitContext context = CreateContext(globalConfig, userConfig, out _, out _);
        Login component = context.Render<Login>().Instance;
        SetPrivateField(component, "InputClass", "is-invalid");

        await InvokePrivateTask(component, "OnUsernameInput", new ChangeEventArgs { Value = "alice" });
        await InvokePrivateTask(component, "OnPasswordInput", new ChangeEventArgs { Value = "secret" });
        await InvokePrivateTask(component, "OnOldPasswordInput", new ChangeEventArgs { Value = "old" });
        await InvokePrivateTask(component, "OnNewPassword1Input", new ChangeEventArgs { Value = "new1" });
        await InvokePrivateTask(component, "OnNewPassword2Input", new ChangeEventArgs { Value = "new2" });

        Assert.Multiple(() =>
        {
            Assert.That(GetPrivateField<string>(component, "Username"), Is.EqualTo("alice"));
            Assert.That(GetPrivateField<string>(component, "Password"), Is.EqualTo("secret"));
            Assert.That(GetPrivateField<string>(component, "oldPassword"), Is.EqualTo("old"));
            Assert.That(GetPrivateField<string>(component, "newPassword1"), Is.EqualTo("new1"));
            Assert.That(GetPrivateField<string>(component, "newPassword2"), Is.EqualTo("new2"));
            Assert.That(GetPrivateField<string>(component, "InputClass"), Is.Empty);
        });
    }

    [Test]
    public async Task Login_SubmitWithContentError_ShowsInvalidInputs()
    {
        GlobalConfig globalConfig = new();
        UserConfig userConfig = UserConfig.ForTextOnly(globalConfig, registerOnChangeHandler: false);
        using BunitContext context = CreateContext(globalConfig, userConfig, out MockMiddlewareClient middlewareClient, out _);
        middlewareClient.AuthenticateUserResponse = CreateAuthenticationResponse(HttpStatusCode.BadRequest, "invalid_credentials");
        Login component = context.Render<Login>().Instance;

        await InvokePrivateTask(component, "LoginSubmit");

        Assert.Multiple(() =>
        {
            Assert.That(middlewareClient.AuthenticateUserCallCount, Is.EqualTo(1));
            Assert.That(GetPrivateField<string>(component, "errorMessage"), Is.Not.Empty);
            Assert.That(GetPrivateField<string>(component, "InputClass"), Is.EqualTo("is-invalid"));
            Assert.That(GetPrivateField<bool>(component, "loginInProgress"), Is.False);
        });
    }

    [Test]
    public async Task Login_SubmitWithoutContentError_ShowsGenericError()
    {
        GlobalConfig globalConfig = new();
        UserConfig userConfig = UserConfig.ForTextOnly(globalConfig, registerOnChangeHandler: false);
        using BunitContext context = CreateContext(globalConfig, userConfig, out MockMiddlewareClient middlewareClient, out _);
        middlewareClient.AuthenticateUserResponse = CreateAuthenticationResponse(HttpStatusCode.BadRequest, null);
        Login component = context.Render<Login>().Instance;

        await InvokePrivateTask(component, "LoginSubmit");

        Assert.That(GetPrivateField<string>(component, "errorMessage"), Is.Not.Empty);
    }

    [Test]
    public async Task Login_SubmitAuthenticationException_ShowsMappedError()
    {
        GlobalConfig globalConfig = new();
        UserConfig userConfig = UserConfig.ForTextOnly(globalConfig, registerOnChangeHandler: false);
        using BunitContext context = CreateContext(globalConfig, userConfig, out MockMiddlewareClient middlewareClient, out _);
        middlewareClient.AuthenticateUserException = new AuthenticationException("invalid_credentials");
        Login component = context.Render<Login>().Instance;

        await InvokePrivateTask(component, "LoginSubmit");

        Assert.That(GetPrivateField<string>(component, "errorMessage"), Is.Not.Empty);
    }

    [Test]
    public async Task Login_SubmitUnexpectedException_ShowsGenericError()
    {
        GlobalConfig globalConfig = new();
        UserConfig userConfig = UserConfig.ForTextOnly(globalConfig, registerOnChangeHandler: false);
        using BunitContext context = CreateContext(globalConfig, userConfig, out MockMiddlewareClient middlewareClient, out _);
        middlewareClient.AuthenticateUserException = new InvalidOperationException("unexpected failure");
        Login component = context.Render<Login>().Instance;

        await InvokePrivateTask(component, "LoginSubmit");

        Assert.Multiple(() =>
        {
            Assert.That(GetPrivateField<string>(component, "errorMessage"), Is.Not.Empty);
            Assert.That(GetPrivateField<bool>(component, "loginInProgress"), Is.False);
        });
    }

    [Test]
    public async Task Login_ChangePasswordSuccess_HidesChangeForm()
    {
        GlobalConfig globalConfig = new();
        UserConfig userConfig = UserConfig.ForTextOnly(globalConfig, registerOnChangeHandler: false);
        using BunitContext context = CreateContext(globalConfig, userConfig, out MockMiddlewareClient middlewareClient, out TokenService tokenService);
        Login component = context.Render<Login>().Instance;
        // the login stores the token pair of the new session before it asks for the required password change
        await tokenService.SetTokenPair(new TokenPair { AccessToken = "access", RefreshToken = "login-session-token" });
        SetPrivateField(component, "showPasswordChangeForm", true);
        SetPrivateField(component, "oldPassword", "OldPassword123!");
        SetPrivateField(component, "newPassword1", "NewPassword123!");
        SetPrivateField(component, "newPassword2", "NewPassword123!");

        await InvokePrivateTask(component, "ChangePassword");

        Assert.Multiple(() =>
        {
            Assert.That(middlewareClient.ChangePasswordCallCount, Is.EqualTo(1));
            Assert.That(middlewareClient.LastChangePasswordRequest?.CurrentRefreshToken, Is.EqualTo("login-session-token"));
            Assert.That(GetPrivateField<bool>(component, "showPasswordChangeForm"), Is.False);
            Assert.That(GetPrivateField<bool>(component, "passwordChangeInProgress"), Is.False);
        });
    }

    [Test]
    public async Task Login_RevocationWarningLetsUserContinueWithoutRepeatingPasswordChange()
    {
        GlobalConfig globalConfig = new();
        UserConfig userConfig = UserConfig.ForTextOnly(globalConfig, registerOnChangeHandler: false);
        using BunitContext context = CreateContext(globalConfig, userConfig, out MockMiddlewareClient middlewareClient, out _);
        middlewareClient.ChangePasswordResponse = new RestResponse<string>(new RestRequest()) { StatusCode = HttpStatusCode.FailedDependency };
        IRenderedComponent<Login> rendered = context.Render<Login>();
        SetPrivateField(rendered.Instance, "showLoginForm", false);
        SetPrivateField(rendered.Instance, "showPasswordChangeForm", true);
        SetPrivateField(rendered.Instance, "oldPassword", "OldPassword123!");
        SetPrivateField(rendered.Instance, "newPassword1", "NewPassword123!");
        SetPrivateField(rendered.Instance, "newPassword2", "NewPassword123!");

        await InvokePrivateTask(rendered.Instance, "ChangePassword");
        RenderedComponentRenderExtensions.Render(rendered, _ => { });
        Assert.That(rendered.Find("[role=alert]").TextContent, Is.EqualTo(userConfig.GetText("E5416")));
        Assert.That(rendered.FindAll("#OldPasswordInput"), Is.Empty);
        await rendered.Find(".password-change-card button").ClickAsync(new());

        Assert.That(rendered.FindAll(".password-change-card"), Is.Empty);
        Assert.That(middlewareClient.ChangePasswordCallCount, Is.EqualTo(1));
    }

    [Test]
    public async Task Login_ChangePasswordException_ShowsExceptionMessage()
    {
        GlobalConfig globalConfig = new();
        UserConfig userConfig = UserConfig.ForTextOnly(globalConfig, registerOnChangeHandler: false);
        using BunitContext context = CreateContext(globalConfig, userConfig, out MockMiddlewareClient middlewareClient, out _);
        middlewareClient.ChangePasswordException = new InvalidOperationException("password service unavailable");
        Login component = context.Render<Login>().Instance;
        SetPrivateField(component, "showPasswordChangeForm", true);
        SetPrivateField(component, "oldPassword", "OldPassword123!");
        SetPrivateField(component, "newPassword1", "NewPassword123!");
        SetPrivateField(component, "newPassword2", "NewPassword123!");

        await InvokePrivateTask(component, "ChangePassword");

        Assert.That(GetPrivateField<string>(component, "chgPwErrorMessage"), Is.EqualTo("password service unavailable"));
    }

    [Test]
    public async Task Login_ChangePasswordHandlesAuthenticationStateFailure()
    {
        GlobalConfig globalConfig = new();
        UserConfig userConfig = UserConfig.ForTextOnly(globalConfig, registerOnChangeHandler: false);
        using BunitContext context = CreateContext(globalConfig, userConfig, out _, out _);
        Login component = context.Render<Login>().Instance;
        SetPrivateField(component, "showPasswordChangeForm", true);
        SetPrivateField(component, "oldPassword", "OldPassword123!");
        SetPrivateField(component, "newPassword1", "NewPassword123!");
        SetPrivateField(component, "newPassword2", "NewPassword123!");
        SetPrivateField<ClaimsPrincipal?>(context.Services.GetRequiredService<AuthenticationStateProvider>(), "user", null);

        await InvokePrivateTask(component, "ChangePassword");

        Assert.That(GetPrivateField<string>(component, "chgPwErrorMessage"), Does.Contain("not authenticated"));
    }

    [Test]
    public async Task Login_SuccessfulAuthenticationOpensRequiredPasswordChangeForm()
    {
        FieldInfo publicKeyField = typeof(ConfigFile).GetField("jwtPublicKey", BindingFlags.NonPublic | BindingFlags.Static)!;
        RsaSecurityKey? oldPublicKey = (RsaSecurityKey?)publicKeyField.GetValue(null);
        using RSA rsa = RSA.Create(2048);
        RsaSecurityKey privateKey = new(rsa.ExportParameters(true));
        publicKeyField.SetValue(null, new RsaSecurityKey(rsa.ExportParameters(false)));

        try
        {
            JwtSecurityToken jwt = new(
                issuer: FWO.Basics.JwtConstants.Issuer,
                audience: FWO.Basics.JwtConstants.Audience,
                claims:
                [
                    new Claim("role", Roles.Reporter),
                    new Claim("x-hasura-user-id", "42"),
                    new Claim("x-hasura-allowed-roles", JsonSerializer.Serialize(new[] { Roles.Reporter }))
                ],
                expires: DateTime.UtcNow.AddMinutes(10),
                signingCredentials: new SigningCredentials(privateKey, SecurityAlgorithms.RsaSha256));
            string accessToken = new JwtSecurityTokenHandler().WriteToken(jwt);
            TokenPair pair = new()
            {
                AccessToken = accessToken,
                RefreshToken = "refresh-token",
                AccessTokenExpires = DateTime.UtcNow.AddMinutes(10),
                RefreshTokenExpires = DateTime.UtcNow.AddHours(1)
            };
            GlobalConfig globalConfig = new();
            SimulatedUserConfig userConfig = new();
            using BunitContext context = CreateContext(globalConfig, userConfig, out MockMiddlewareClient middlewareClient, out _, new PasswordChangeLoginApiConnection());
            middlewareClient.AuthenticateUserResponse = CreateAuthenticationResponse(HttpStatusCode.OK, JsonSerializer.Serialize(pair));
            IRenderedComponent<Login> rendered = context.Render<Login>();
            Login component = rendered.Instance;

            await rendered.InvokeAsync(() => InvokePrivateTask(component, "LoginSubmit"));

            Assert.Multiple(() =>
            {
                Assert.That(middlewareClient.AuthenticateUserCallCount, Is.EqualTo(1));
                Assert.That(GetPrivateField<bool>(component, "showLoginForm"), Is.False);
                Assert.That(GetPrivateField<bool>(component, "showPasswordChangeForm"), Is.True);
                Assert.That(GetPrivateField<bool>(component, "loginInProgress"), Is.False);
                Assert.That(GetPrivateField<string>(component, "errorMessage"), Is.Empty);
            });
        }
        finally
        {
            publicKeyField.SetValue(null, oldPublicKey);
        }
    }

    [Test]
    public void Login_ProgressAndErrorAreRenderedDuringAuthentication()
    {
        GlobalConfig globalConfig = new();
        UserConfig userConfig = UserConfig.ForTextOnly(globalConfig, registerOnChangeHandler: false);
        using BunitContext context = CreateContext(globalConfig, userConfig, out _, out _);
        IRenderedComponent<Login> rendered = context.Render<Login>();
        SetPrivateField(rendered.Instance, "loginInProgress", true);
        SetPrivateField(rendered.Instance, "errorMessage", "invalid credentials");

        RenderedComponentRenderExtensions.Render(rendered, _ => { });

        Assert.That(rendered.FindAll(".spinner-border"), Has.Count.EqualTo(1));
        Assert.That(rendered.Markup, Does.Contain("invalid credentials"));
        Assert.That(rendered.FindAll("button[type='submit']"), Is.Empty);
    }

    [Test]
    public void Login_PasswordChangeFormShowsFieldsAndProgress()
    {
        GlobalConfig globalConfig = new();
        UserConfig userConfig = UserConfig.ForTextOnly(globalConfig, registerOnChangeHandler: false);
        using BunitContext context = CreateContext(globalConfig, userConfig, out _, out _);
        IRenderedComponent<Login> rendered = context.Render<Login>();
        SetPrivateField(rendered.Instance, "showLoginForm", false);
        SetPrivateField(rendered.Instance, "showPasswordChangeForm", true);
        SetPrivateField(rendered.Instance, "chgPwErrorMessage", "password too short");

        RenderedComponentRenderExtensions.Render(rendered, _ => { });
        Assert.Multiple(() =>
        {
            Assert.That(rendered.FindAll("#OldPasswordInput"), Has.Count.EqualTo(1));
            Assert.That(rendered.FindAll("#NewPasswordInput1"), Has.Count.EqualTo(1));
            Assert.That(rendered.FindAll("#NewPasswordInput2"), Has.Count.EqualTo(1));
            Assert.That(rendered.FindAll(".password-change-card button"), Has.Count.EqualTo(1));
            Assert.That(rendered.Markup, Does.Contain("password too short"));
        });

        SetPrivateField(rendered.Instance, "passwordChangeInProgress", true);
        RenderedComponentRenderExtensions.Render(rendered, _ => { });
        Assert.That(rendered.FindAll(".password-change-card .spinner-border"), Has.Count.EqualTo(1));
        Assert.That(rendered.FindAll(".password-change-card button"), Is.Empty);
    }

    [Test]
    public void Logout_FirstRender_RevokesStoredTokensAndNavigatesToLogin()
    {
        GlobalConfig globalConfig = new();
        UserConfig userConfig = UserConfig.ForTextOnly(globalConfig, registerOnChangeHandler: false);
        using BunitContext context = CreateContext(globalConfig, userConfig, out MockMiddlewareClient middlewareClient, out TokenService tokenService);

        tokenService.SetTokenPair(new TokenPair
        {
            AccessToken = "access-token",
            RefreshToken = "refresh-token",
            AccessTokenExpires = DateTime.UtcNow.AddMinutes(5),
            RefreshTokenExpires = DateTime.UtcNow.AddMinutes(5)
        }).GetAwaiter().GetResult();

        IRenderedComponent<Logout> rendered = context.Render<Logout>();

        Assert.That(rendered.Markup, Does.Contain("<h3>Logout</h3>"));
        Assert.That(middlewareClient.RevokeRefreshTokenCallCount, Is.EqualTo(1));
        Assert.That(context.Services.GetRequiredService<TestNavigationManager>().Uri, Is.EqualTo("http://localhost/"));
    }

    [Test]
    public async Task Logout_SubsequentRenderDoesNotRevokeTokensAgain()
    {
        GlobalConfig globalConfig = new();
        UserConfig userConfig = UserConfig.ForTextOnly(globalConfig, registerOnChangeHandler: false);
        using BunitContext context = CreateContext(globalConfig, userConfig, out MockMiddlewareClient middlewareClient, out _);
        Logout page = context.Render<Logout>().Instance;
        int revocations = middlewareClient.RevokeRefreshTokenCallCount;

        await InvokePrivateTask(page, "OnAfterRenderAsync", false);

        Assert.That(middlewareClient.RevokeRefreshTokenCallCount, Is.EqualTo(revocations));
    }

    private static BunitContext CreateContext(GlobalConfig globalConfig, UserConfig userConfig,
        out MockMiddlewareClient middlewareClient, out TokenService tokenService, ApiConnection? apiConnection = null)
    {
        BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddScoped(_ => context.JSInterop.JSRuntime);

        middlewareClient = new MockMiddlewareClient();
        MockProtectedSessionStorage sessionStorage = new();
        tokenService = new TokenService(middlewareClient, sessionStorage);
        TestNavigationManager navigationManager = new();
        AuthStateProvider authStateProvider = new(tokenService, new EventMediator(), navigationManager);

        context.Services.AddSingleton<MiddlewareClient>(middlewareClient);
        context.Services.AddSingleton(tokenService);
        context.Services.AddSingleton<AuthenticationStateProvider>(authStateProvider);
        context.Services.AddSingleton<ApiConnection>(apiConnection ?? new MockApiConnection());
        context.Services.AddSingleton(globalConfig);
        context.Services.AddSingleton(userConfig);
        context.Services.AddSingleton(new UiClientAddress());
        context.Services.AddSingleton<NavigationManager>(navigationManager);
        context.Services.AddSingleton(navigationManager);
        return context;
    }

    private sealed class TestNavigationManager : NavigationManager
    {
        public TestNavigationManager()
        {
            Initialize("http://localhost/", "http://localhost/");
        }

        protected override void NavigateToCore(string uri, bool forceLoad)
        {
            Uri = ToAbsoluteUri(uri).ToString();
        }

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
            Uri = ToAbsoluteUri(uri).ToString();
        }
    }

    private sealed class PasswordChangeLoginApiConnection : SimulatedApiConnection
    {
        public override Task<T> SendQueryAsync<T>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            if (typeof(T) == typeof(UiUser[]))
            {
                UiUser user = new() { DbId = 42, Name = "alice", Language = "English", PasswordMustBeChanged = true };
                return Task.FromResult((T)(object)new[] { user });
            }
            throw new InvalidOperationException($"Unexpected query: {query}");
        }

        public override GraphQlApiSubscription<T> GetSubscription<T>(Action<Exception> exceptionHandler,
            GraphQlApiSubscription<T>.SubscriptionUpdate subscriptionUpdateHandler, string subscription,
            object? variables = null, string? operationName = null)
        {
            if (typeof(T) == typeof(ConfigItem[]))
            {
                subscriptionUpdateHandler((T)(object)Array.Empty<ConfigItem>());
            }
            return new SimulatedApiSubscription<T>(this,
                new GraphQLHttpClient(new GraphQLHttpClientOptions(), new SystemTextJsonSerializer(), new HttpClient()),
                new GraphQLRequest(subscription, variables, operationName), exceptionHandler, subscriptionUpdateHandler);
        }
    }

    private static RestResponse<TokenPair> CreateAuthenticationResponse(HttpStatusCode statusCode, string? content)
    {
        return new RestResponse<TokenPair>(new RestRequest())
        {
            StatusCode = statusCode,
            Content = content,
            ResponseStatus = ResponseStatus.Completed,
            IsSuccessStatusCode = statusCode == HttpStatusCode.OK
        };
    }

    private static async Task InvokePrivateTask(object instance, string methodName, params object?[] parameters)
    {
        MethodInfo method = instance.GetType().GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new MissingMethodException(instance.GetType().FullName, methodName);
        object? result = method.Invoke(instance, parameters);
        if (result is Task task)
        {
            await task;
        }
    }

    private static T GetPrivateField<T>(object instance, string fieldName)
    {
        FieldInfo field = instance.GetType().GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new MissingFieldException(instance.GetType().FullName, fieldName);
        return (T)(field.GetValue(instance) ?? throw new InvalidOperationException($"Field {fieldName} is null."));
    }

    private static void SetPrivateField<T>(object instance, string fieldName, T value)
    {
        FieldInfo field = instance.GetType().GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new MissingFieldException(instance.GetType().FullName, fieldName);
        field.SetValue(instance, value);
    }
}
