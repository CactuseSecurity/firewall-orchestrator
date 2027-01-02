using FWO.Api.Client;
using FWO.Api.Client.ExceptionHandling;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Basics.Exceptions;
using FWO.Config.Api;
using FWO.Config.File;
using FWO.Compliance;
using FWO.Compliance.RulePositioning;
using FWO.Logging;
using FWO.Middleware.Server;
using FWO.Middleware.Server.OpenApi;
using FWO.Middleware.Server.Services;
using FWO.Services.Flow;
using FWO.Services.RuleTreeBuilder;
using FWO.Services.Workflow;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using Scalar.AspNetCore;

object changesLock = new(); // LOCK
const string kApiDocsPageRoute = "/api-docs";
const string kApiDocsRoute = "/api-docs/{documentName}.json";
const string kApiStartupLogCategory = "Api startup";
// EX_CONFIG from sysexits(3): the service was configured to reach an api it cannot reach.
// Non-zero is what makes systemd's Restart=on-failure and its start rate limit apply at all.
const int kApiUnavailableExitCode = 78;
// EX_CONFIG as well: the service was configured to receive access tokens in clear text from the network.
const int kInsecureListenerExitCode = 78;
const string kListenerStartupLogCategory = "Middleware startup";
const string kListenerPurpose = "middleware server listener (middleware_native_uri)";

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

// Report readiness to systemd (Type=notify) once the web server below listens, so units ordered
// After= the middleware start against a middleware that answers. A no-op outside systemd.
builder.Services.AddSystemd();

// Every caller sends its JWT to this listener, so it must not take them in clear text from the network. The installer
// binds it to loopback behind the Apache reverse proxy, which terminates https.
string middlewareNativeUri = ConfigFile.MiddlewareServerNativeUri ?? throw new ArgumentException("Missing middleware server url on startup.");
try
{
    EndpointGuard.RequireHttpsOrLoopbackListener(middlewareNativeUri, kListenerPurpose);
}
catch (ArgumentException exception)
{
    Log.WriteError(kListenerStartupLogCategory, exception.Message);
    return kInsecureListenerExitCode;
}
builder.WebHost.UseUrls(middlewareNativeUri);

// Create Token Generator
TokenLifetimeProvider tokenLifetimeProvider = new();
JwtWriter jwtWriter = new(ConfigFile.JwtPrivateKey);
InternalApiTokenService internalApiTokenService = new(jwtWriter, tokenLifetimeProvider);

// Create JWT for middleware-server API calls (relevant part is the role middleware-server) and add it to the Api connection header.
string apiServerUri = ConfigFile.ApiServerUri ?? throw new ArgumentException("Missing api server url on startup.");
ApiConnection apiConnection = new GraphQlApiConnection(apiServerUri, internalApiTokenService.CreateInitialMiddlewareToken());

// Retried, because the graphql api may not have started yet - but bounded, because the web
// server below is not started until this succeeds, so an api that stays unreachable used to
// leave a service that reports itself as running and never answers. Giving up hands the
// decision to systemd, which restarts and reports it; see ApiStartupProbe.
List<Ldap> connectedLdaps;
try
{
    connectedLdaps = await ApiStartupProbe.RunFirstQueryAsync(
        () => apiConnection.SendQueryAsync<List<Ldap>>(AuthQueries.getAllLdapConnections), apiServerUri);
}
catch (ApiUnavailableAtStartupException exception)
{
    // The inner exception carries the last actual failure, so it is logged rather than this
    // one's own stack trace, which would only point back at this line.
    Log.WriteError(kApiStartupLogCategory, exception.Message, exception.InnerException);
    return kApiUnavailableExitCode;
}

GraphQlApiSubscription<List<Ldap>>.SubscriptionUpdate connectedLdapsSubscriptionUpdate = (List<Ldap> ldapsChanges) => { lock (changesLock) { connectedLdaps = ldapsChanges; } };

GraphQlApiSubscription<List<Ldap>> connectedLdapsSubscription = apiConnection.GetSubscription<List<Ldap>>(GraphqlExceptionHandler.Handle, connectedLdapsSubscriptionUpdate, AuthQueries.getLdapConnectionsSubscription);
Log.WriteInfo("Found ldap connection to server", string.Join("\n", connectedLdaps.ConvertAll(ldap => ldap.Host())));
AuthDirectoryBinding.WarnAboutOverlappingNamespaces(connectedLdaps);

// GlobalConfig for Quartz DI
GlobalConfig globalConfig = await GlobalConfig.ConstructAsync(apiConnection, true);

// Shared clock for Quartz and jobs, replaceable in tests
TimeProvider timeProvider = TimeProvider.System;
builder.Services.AddSingleton(timeProvider);

builder.Services.AddMiddlewareQuartz(timeProvider);

// Register singletons for DI
builder.Services.AddSingleton(apiConnection);
builder.Services.AddSingleton(globalConfig);
builder.Services.AddSingleton<FlowSync>();
builder.Services.AddSingleton<ComplianceCheckStatusTracker>();
builder.Services.AddSingleton(tokenLifetimeProvider);
builder.Services.AddSingleton(internalApiTokenService);
builder.Services.AddSingleton<INotificationEmailSender, NotificationEmailSender>();
builder.Services.AddRulePositioning();
builder.Services.AddSingleton<IExternalRequestProvisioning, ExternalRequestProvisioning>();
builder.Services.AddSingleton<DeviceSpecificSettingsManager>();
builder.Services.AddHostedService<InternalApiTokenRefreshService>();

// Register config listeners as singletons (activated at startup)
builder.Services.AddSingleton<ExternalRequestSchedulerService>();
builder.Services.AddSingleton<WorkflowTicketLocks>();
builder.Services.AddSingleton<WhileSetActionSchedulerService>();
builder.Services.AddSingleton<RulePositioningRetrySchedulerService>();
builder.Services.AddSingleton<AutoDiscoverSchedulerService>();
builder.Services.AddSingleton<DailyCheckSchedulerService>();
builder.Services.AddSingleton<ImportAppDataSchedulerService>();
builder.Services.AddSingleton<ImportLogDataSchedulerService>();
builder.Services.AddSingleton<ImportRuleHitsSchedulerService>();
builder.Services.AddSingleton<ImportIpDataSchedulerService>();
builder.Services.AddSingleton<ImportChangeNotifySchedulerService>();
builder.Services.AddSingleton<VarianceAnalysisSchedulerService>();
builder.Services.AddSingleton<ReportSchedulerService>();
builder.Services.AddSingleton<ComplianceSchedulerService>();
builder.Services.AddSingleton<UpdateRuleOwnerMappingSchedulerService>();
builder.Services.AddSingleton<UpdateFlowsSchedulerService>();
builder.Services.AddSingleton<RestApiConfigService>();

// Add services to the container.
builder.Services.AddControllers()
  .AddJsonOptions(jsonOptions =>
  {
      ApiDocumentationJsonOptions.Configure(jsonOptions);
  });

// Login limits bound the LDAP work unauthenticated requests can cause (GHSA-xcfh-6hcc-m37w)
LoginThrottleSettings loginThrottleSettings = LoginThrottleSettings.FromConfigFile();
LdapAuthenticationGate.Configure(loginThrottleSettings);
builder.Services.AddSingleton(new LoginThrottle(loginThrottleSettings));

// Per-user request budget for all REST endpoints and concurrency limits for expensive ones (GHSA-m87v-j229-2g65)
builder.Services.AddApiRateLimiting(ApiRateLimitSettings.FromConfigFile());

builder.Services.AddSingleton<JwtWriter>(jwtWriter);
builder.Services.AddSingleton<List<Ldap>>(connectedLdaps);
builder.Services.AddSingleton<FlowCatalogService>();
builder.Services.AddSingleton<IFlowGroupResolver>(serviceProvider => serviceProvider.GetRequiredService<FlowCatalogService>());
builder.Services.AddSingleton<DesignatedZoneMatrixService>();
builder.Services.AddSingleton<ICreationRuleZoneResolver, CreationRuleZoneResolver>();
builder.Services.AddSingleton<FlowComplianceService>();
builder.Services.AddSingleton<WorkflowTicketService>();
builder.Services.AddSingleton<WorkflowChangeHistoryService>();
builder.Services.AddSingleton<PathAnalysisService>();
builder.Services.AddSingleton<ImplTaskTargetService>();
builder.Services.AddTransient<IRuleTreeBuilder, RuleTreeBuilder>();
builder.Services.AddSingleton<IRequestedRulePolicyCheckerFactory, ComplianceRequestedRulePolicyCheckerFactory>();

builder.Services.AddApiExamples();

builder.Services.AddAuthentication(confOptions =>
{
    confOptions.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    confOptions.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
})
.AddJwtBearer(confOptions =>
{
    confOptions.TokenValidationParameters = new TokenValidationParameters
    {
        RequireExpirationTime = true,
        RequireSignedTokens = true,
        ValidateAudience = true,
        ValidAudiences = [FWO.Basics.JwtConstants.Audience],
        ValidateIssuer = true,
        ValidIssuers = [FWO.Basics.JwtConstants.Issuer],
        ValidateLifetime = true,
        RoleClaimType = "role",
        IssuerSigningKey = ConfigFile.JwtPublicKey
    };
});
builder.Services.AddOpenApi("v1", options =>
{
    options.AddOperationTransformer<OpenApiOperationNameTransformer>();
    options.AddOperationTransformer<OpenApiAuthorizationOperationTransformer>();
    options.AddOperationTransformer<OpenApiApiExampleOperationTransformer>();
    options.AddSchemaTransformer<OpenApiRequiredSchemaTransformer>();
    options.AddSchemaTransformer<OpenApiAddressInputSchemaTransformer>();
    options.AddDocumentTransformer((document, context, cancellationToken) =>
    {
        document.Info = new OpenApiInfo
        {
            Title = "FWO Middleware API Documentation",
            // Top-level Markdown headings ("# ...") in the description are rendered by Scalar as
            // their own sidebar sections at the same level as the auto-generated "Introduction".
            // The "Authentication" section documents the single, top-level bearer scheme.
            Description =
                "This is the REST API interface for the Firewall Orchestrator (FWO) Middleware Server. " +
                "The middleware server brokers communication between the FWO UI, the data layer and the " +
                "automation routines. It exposes endpoints for authentication and JWT issuance, " +
                "authorization (roles, groups and tenants), user and credential management, scheduling, " +
                "rule compliance checks, reporting and change-request workflows.\n\n" +
                "Use this interactive documentation to explore the available endpoints, inspect their " +
                "request and response schemas, and send live test requests directly from your browser. " +
                "Every request requires a valid JWT — see the **Authentication** section below on how to " +
                "obtain and apply one.\n\n" +
                "## Authentication\n\n" +
                "All endpoints are protected by a single JWT bearer scheme. In this API documentation, there is no need to " +
                "add an individual authorization header to each endpoint. Instead, set the token " +
                "once in the top-level **Authentication** field at the top of this page and it is " +
                "automatically applied to every request you send.\n\n" +
                "To obtain a token, call `POST /api/AuthenticationToken/GetTokenPair` and paste only " +
                "the returned `accessToken` value into the Authentication field (without the " +
                "`Bearer` prefix and without the `refreshToken`).",
            Version = "v1"
        };

        OpenApiComponents components = document.Components ??= new OpenApiComponents();
        components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        components.SecuritySchemes["bearer"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            Description = "JWT Authorization header using the Bearer scheme."
        };

        return Task.CompletedTask;
    });
});

WebApplication app = builder.Build();

FWO.Services.ServiceProvider.Services = app.Services;

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseDeveloperExceptionPage();
}

app.UseForwardedHeaders(FWO.Basics.ReverseProxyForwardingOptions.Create());

app.MapOpenApi(kApiDocsRoute);
app.MapScalarApiReference(kApiDocsPageRoute, options =>
{
    options.WithTitle("FWO Middleware API Documentation")
        .WithOpenApiRoutePattern(kApiDocsRoute)
        .AddPreferredSecuritySchemes(["bearer"])
        .AddHttpAuthentication("bearer", scheme =>
        {
            scheme.WithDescription("Paste only the accessToken value returned by /api/AuthenticationToken/GetTokenPair. Do not paste the refreshToken or add the Bearer prefix.");
        })
        .EnablePersistentAuthentication();
});
app.UseSwaggerRedirect(kApiDocsPageRoute);

app.UseRouting();

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapControllers();

// Activate config listeners so they attach subscriptions after startup
app.Services.GetRequiredService<ExternalRequestSchedulerService>();
app.Services.GetRequiredService<WhileSetActionSchedulerService>();
app.Services.GetRequiredService<RulePositioningRetrySchedulerService>();
app.Services.GetRequiredService<AutoDiscoverSchedulerService>();
app.Services.GetRequiredService<DailyCheckSchedulerService>();
app.Services.GetRequiredService<ImportAppDataSchedulerService>();
app.Services.GetRequiredService<ImportLogDataSchedulerService>();
app.Services.GetRequiredService<ImportRuleHitsSchedulerService>();
app.Services.GetRequiredService<ImportIpDataSchedulerService>();
app.Services.GetRequiredService<ImportChangeNotifySchedulerService>();
app.Services.GetRequiredService<VarianceAnalysisSchedulerService>();
app.Services.GetRequiredService<ReportSchedulerService>();
app.Services.GetRequiredService<ComplianceSchedulerService>();
app.Services.GetRequiredService<UpdateRuleOwnerMappingSchedulerService>();
app.Services.GetRequiredService<UpdateFlowsSchedulerService>();
app.Services.GetRequiredService<RestApiConfigService>();

await app.RunAsync();

// A shut down web server is an ordinary stop, so systemd must not see it as a failure and
// restart it. Only the startup give-up above exits non-zero.
return 0;

namespace FWO.Middleware.ServerTest
{
    /// <summary>
    /// Entry point for the FWO Middleware Server application to make it accessible for testing
    /// </summary>
    public partial class Program
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="Program"/> class.
        /// Protected constructor to allow partial class for testing.
        /// </summary>
        protected Program()
        {

        }
    }
}
