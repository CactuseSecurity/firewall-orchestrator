using BlazorTable;
using FWO.Ai.Client;
using FWO.Api.Client;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Config.File;
using FWO.Compliance;
using FWO.Data.Middleware;
using FWO.Logging;
using FWO.Middleware.Client;
using FWO.Services;
using FWO.Services.EventMediator;
using FWO.Services.EventMediator.Interfaces;
using FWO.Services.RuleTreeBuilder;
using FWO.Services.Workflow;
using FWO.Services.SystemUsage;
using FWO.Ui.Auth;
using FWO.Ui.Services;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.Components.Server.ProtectedBrowserStorage;
using RestSharp;


// Implicitly call static constructor so background lock process is started
// (static constructor is only called after class is used in any way)
Log.WriteInfo("Startup", "Starting FWO UI Server...");

var builder = WebApplication.CreateBuilder(args);

// Report readiness to systemd (Type=notify) once the web server listens. A no-op outside systemd.
builder.Services.AddSystemd();
builder.WebHost.UseWebRoot("wwwroot").UseStaticWebAssets();

// explicitly set the port to listen on
// this can be change for debugging purposes (to allow for a second instance of the UI to run)
builder.WebHost.ConfigureKestrel(serverOptions =>
{
    serverOptions.ListenLocalhost(5000); // Listen on port 5000
});

/// Add services to the container.
#region Services

// CORS configuration (allows acccess from a client to an address which is not the own address - proxies etc.)
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowRemoteOrigins", builder =>
    {
        builder.WithOrigins(ConfigFile.RemoteAddresses);
    });
});

builder.Services.AddRazorPages();
builder.Services.AddFwoServerSideBlazor();

builder.Services.AddScoped<AuthenticationStateProvider, AuthStateProvider>();
builder.Services.AddScoped<KeyboardInputService, KeyboardInputService>();
builder.Services.AddScoped<IEventMediator, EventMediator>();
builder.Services.AddScoped<IRuleTreeBuilder>(_ => new RuleTreeBuilder());
builder.Services.AddSingleton<IRequestedRulePolicyCheckerFactory, ComplianceRequestedRulePolicyCheckerFactory>();

string ApiUri = ConfigFile.ApiServerUri;
string MiddlewareUri = ConfigFile.MiddlewareServerUri;
string ProductVersion = ConfigFile.ProductVersion;

builder.Services.AddScoped<ApiConnection>(_ => new GraphQlApiConnection(ApiUri));
builder.Services.AddScoped<MiddlewareClient>(_ => new MiddlewareClient(MiddlewareUri));
builder.Services.AddScoped<ISessionStorage, SessionStorage>();
builder.Services.AddScoped<TokenService>();
builder.Services.AddScoped<UiSessionRestorer>();
builder.Services.AddScoped<IAccessTokenSource>(serviceProvider => new SessionAccessTokenSource(
    serviceProvider.GetRequiredService<TokenService>(), serviceProvider.GetRequiredService<UiSessionRestorer>().RestoreAsync));
builder.Services.AddScoped<ITokenRefreshCoordinator, TokenRefreshCoordinator>();
builder.Services.AddSingleton(_ => new FwoAgentChatClientFactory(new Uri(MiddlewareUri)));
builder.Services.AddSingleton<IFwoAgentChatClientFactory>(serviceProvider => serviceProvider.GetRequiredService<FwoAgentChatClientFactory>());
builder.Services.AddSingleton<IAiSettingsRefreshClient>(serviceProvider => serviceProvider.GetRequiredService<FwoAgentChatClientFactory>());
builder.Services.AddScoped<AiChatSession>();
builder.Services.AddScoped<AiSettingsApplyService>();
builder.Services.AddSingleton<IPeriodicTaskRunnerFactory, PeriodicTaskRunnerFactory>();
builder.Services.AddScoped<ExecutionModeStorage>();
builder.Services.AddSingleton<IInternalCaCertificateProvider, InternalCaCertificateProvider>();

// system usage monitoring: track the open circuits and sample the resource usage of this UI server
builder.Services.AddSingleton<UiSessionTracker>();
builder.Services.AddScoped<UiClientAddress>();
builder.Services.AddScoped<CircuitHandler, UiSessionCircuitHandler>();
builder.Services.AddSingleton<ISystemUsageSource, ProcSystemUsageSource>();
builder.Services.AddSingleton<ISystemUsageCollector, SystemUsageCollector>();

// Create "anonymous" (empty) jwt
MiddlewareClient middlewareClient = new(MiddlewareUri);

RestResponse<TokenPair> createJWTResponse = await middlewareClient.CreateInitialJWT();
bool connectionEstablished = createJWTResponse.IsSuccessful;
int connectionAttemptsCount = 1;

while (!connectionEstablished)
{
    Log.WriteError("Middleware Server Connection",
    $"Error while authenticating as anonymous user from UI (Attempt {connectionAttemptsCount}), "
    + $"Uri: {createJWTResponse.ResponseUri?.AbsoluteUri}, "
    + $"HttpStatus: {createJWTResponse.StatusDescription}, "
    + $"Error: {createJWTResponse.ErrorMessage}");

    Thread.Sleep(500 * connectionAttemptsCount++);

    createJWTResponse = await middlewareClient.CreateInitialJWT();
    connectionEstablished = createJWTResponse.IsSuccessful;
}

if (string.IsNullOrEmpty(createJWTResponse.Content))
{
    throw new ArgumentException("JWT response content is null or empty.");
}

TokenPair tokenPair = System.Text.Json.JsonSerializer.Deserialize<TokenPair>(createJWTResponse.Content) ?? throw new ArgumentException("failed to deserialize token pair");

string jwt = tokenPair.AccessToken ?? throw new ArgumentException("Received empty jwt.");

// Get all non-confidential configuration settings and add to a global service (for all users)
ApiConnection globalConfigApiConnection = new GraphQlApiConnection(ApiUri, jwt);
GlobalConfig globalConfig = await GlobalConfig.ConstructAsync(globalConfigApiConnection, true, true, owningApiConnection: true);
builder.Services.AddSingleton<GlobalConfig>(_ => globalConfig);
builder.Services.AddSingleton<IUrlSanitizer, UrlSanitizer>();
builder.Services.AddSingleton(new GlobalConfigApiConnection(globalConfigApiConnection));
builder.Services.AddSingleton(new GlobalConfigTokenState(tokenPair));
builder.Services.AddSingleton<IAnonymousGlobalConfigTokenProvider>(_ => new AnonymousGlobalConfigTokenProvider(MiddlewareUri));
builder.Services.AddSingleton(new TokenRefreshOptions());
builder.Services.AddHostedService<GlobalConfigTokenRefreshService>();

// the user's personal config
builder.Services.AddScoped<UserConfig>(_ => UserConfig.ForTextOnly(globalConfig));

builder.Services.AddScoped(_ => new NetworkZoneService());
builder.Services.AddScoped(_ => new DomEventService());

builder.Services.AddBlazorTable();

#endregion

var app = builder.Build();

// Make ServiceProvider accessible via static reference.

FWO.Services.ServiceProvider.Services = app.Services;

//// Configure the HTTP request pipeline.
#region HTTP Request Pipeline

Log.WriteInfo("Environment", $"{app.Environment.ApplicationName} runs in {app.Environment.EnvironmentName} Mode.");

// Has to run first, so that everything below sees the address of the browser instead of the local Apache
// reverse proxy. Kestrel only listens on localhost, so nobody but that proxy can send the forwarded headers.
app.UseForwardedHeaders(ReverseProxyForwardingOptions.Create());

if (app.Environment.IsDevelopment())
{
    app.UseDeveloperExceptionPage();
}
else
{
    app.UseExceptionHandler("/Error");
}

// HTTPS redirection is done by the Apache reverse proxy in front of the UI (roles/ui/templates/httpd.conf)
app.UseMiddleware<ContentSecurityPolicyMiddleware>();
app.UseStaticFiles();

app.UseRouting();

app.UseWhen(
    ctx => !ctx.Request.Path.StartsWithSegments("/_blazor") &&
           !ctx.Request.Path.StartsWithSegments("/_framework") &&
           !ctx.Request.Path.StartsWithSegments("/css") &&
           !ctx.Request.Path.StartsWithSegments("/js") &&
           !ctx.Request.Path.StartsWithSegments("/images"),
    branch =>
    {
        branch.UseMiddleware<UrlSanitizerMiddleware>();
    });

app.UseAuthentication();
app.UseAuthorization();

app.MapBlazorHub();
app.MapFallbackToPage("/_Host");

#endregion

await app.RunAsync();
