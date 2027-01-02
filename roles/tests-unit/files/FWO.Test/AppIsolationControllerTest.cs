using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using FWO.Basics;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Middleware;
using FWO.ExternalSystems.FirewallWrite;
using FWO.Middleware.Server;
using FWO.Middleware.Server.Controllers;
using FWO.Middleware.Server.Requests;
using FWO.Middleware.Server.Responses;
using FWO.Middleware.Server.Services;
using FWO.Test.Helpers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Guards the endpoint of the isolation of an app: the request is validated as a whole, only an admin or a modeller
    /// responsible for the owner may isolate it (another role such as auditor gives no further right), and the App label
    /// of the owner is isolated on the managements that allow it, for a modeller only on those visible to them.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class AppIsolationControllerTest
    {
        private const int kOwnerId = 7;
        private const int kOtherOwnerId = 8;
        private const int kOwnerWithoutAppId = 9;
        private const string kAppId = "APP-4711";
        private const string kVisibleManagementsClaim = "x-hasura-visible-managements";

        /// <summary>The API with the owners and an Illumio management allowing isolation, and the PCE with a workload of the app.</summary>
        private sealed class Setup
        {
            public SimulatedIllumio Pce { get; } = new();
            public InMemoryDeviceSpecificSettingsApiConnection Api { get; } = new();
            public string Workload { get; }

            public Setup()
            {
                Api.Owners.Add(new FwoOwner { Id = kOwnerId, Name = "App1", ExtAppId = kAppId });
                Api.Owners.Add(new FwoOwner { Id = kOtherOwnerId, Name = "App2", ExtAppId = "APP-0815" });
                Api.Owners.Add(new FwoOwner { Id = kOwnerWithoutAppId, Name = "App3" });
                Api.Managements.Add(new Management
                {
                    Id = 1,
                    Name = "Illumio",
                    Hostname = "pce.example.test",
                    ConfigPath = "1",
                    DeviceType = new DeviceType { Id = FirewallVendors.kIllumioManagement, Name = "Illumio" },
                    ExportCredential = new Credential { Name = "export", ImportUser = "api_key", Secret = "secret" }
                });
                Api.AddNode(1, DeviceSpecificScopeType.Global, "global");
                Api.SetValue(1, DeviceSpecificSettingKeys.OwnerIsolation, true);
                Workload = Pce.AddWorkload("srv-1", ["10.0.0.1"], Pce.AddLabel("app", kAppId));
            }

            public AppIsolationController Controller(ClaimsPrincipal user, string appLabelKey = "app") => new(Api, new SimulatedGlobalConfig { AppLabelKey = appLabelKey })
            {
                ClientFactory = new SimulatedFirewallWriteClientFactory(Pce.Simulation),
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = user } }
            };
        }

        private static ClaimsPrincipal User(List<string> roles, string editableOwners = "{ }", string? visibleManagements = "{}")
        {
            List<Claim> claims = [.. roles.Select(role => new Claim(ClaimTypes.Role, role))];
            claims.Add(new Claim(ApplicationAddressQueryBuilder.kEditableOwnersClaim, editableOwners));
            if (visibleManagements != null)
            {
                claims.Add(new Claim(kVisibleManagementsClaim, visibleManagements));
            }
            claims.Add(new Claim(JwtClaimTypes.kName, "tester"));
            claims.Add(new Claim(JwtClaimTypes.kUserDn, "uid=tester,dc=fworch"));
            // the claims as the middleware has them: unmapped (unique_name) beside the default name claim type
            return new ClaimsPrincipal(new ClaimsIdentity(claims, "test", ClaimTypes.Name, ClaimTypes.Role));
        }

        private static SetAppIsolationRequest Request(int? ownerId, bool? isolate) => new() { OwnerId = ownerId, Isolate = isolate };

        private static List<string> ErrorPaths(ActionResult<List<AppIsolationResult>> result) =>
            [.. ((RequestValidationErrorResponse)((BadRequestObjectResult)result.Result!).Value!).Errors.Select(error => error.Path)];

        [Test]
        public async Task ModellerOfTheOwner_IsolatesItsWorkloads()
        {
            Setup setup = new();

            ActionResult<List<AppIsolationResult>> result = await setup.Controller(User([Roles.Modeller], "{ 7 }", "{1}")).SetAppIsolation(Request(kOwnerId, true));

            AppIsolationResult isolation = ((List<AppIsolationResult>)((OkObjectResult)result.Result!).Value!).Single();
            using (Assert.EnterMultipleScope())
            {
                Assert.That((isolation.Success, isolation.Changed), Is.EqualTo((true, 1)));
                Assert.That(setup.Pce.EnforcementModeOf(setup.Workload), Is.EqualTo(IllumioWriteClient.kIsolatedMode));
            }
        }

        /// <summary>Without a configured key FWO writes the App labels with the key "app", so the isolation finds them by it, too.</summary>
        [TestCase("")]
        [TestCase(" ")]
        public async Task EmptyAppLabelKey_IsolatesTheWorkloadsOfTheDefaultKey(string appLabelKey)
        {
            Setup setup = new();

            ActionResult<List<AppIsolationResult>> result = await setup.Controller(User([Roles.Admin]), appLabelKey).SetAppIsolation(Request(kOwnerId, true));

            AppIsolationResult isolation = ((List<AppIsolationResult>)((OkObjectResult)result.Result!).Value!).Single();
            using (Assert.EnterMultipleScope())
            {
                Assert.That((isolation.Success, isolation.Changed), Is.EqualTo((true, 1)), isolation.Message);
                Assert.That(setup.Pce.EnforcementModeOf(setup.Workload), Is.EqualTo(IllumioWriteClient.kIsolatedMode));
            }
        }

        /// <summary>A management hidden from the tenant of the modeller is neither contacted nor named, also without the claim.</summary>
        [TestCase("{2}", true)]
        [TestCase("{2}", false)]
        [TestCase("{}", true)]
        [TestCase("{}", false)]
        [TestCase(null, true)]
        [TestCase(null, false)]
        public async Task ModellerWhoMayNotSeeTheManagement_NeitherChangesNorLearnsOfIt(string? visibleManagements, bool isolate)
        {
            Setup setup = new();
            await setup.Controller(User([Roles.Admin])).SetAppIsolation(Request(kOwnerId, !isolate));
            string? mode = setup.Pce.EnforcementModeOf(setup.Workload);
            int requests = setup.Pce.Simulation.Requests.Count;

            ActionResult<List<AppIsolationResult>> result = await setup.Controller(User([Roles.Modeller, Roles.Auditor], "{ 7 }", visibleManagements))
                .SetAppIsolation(Request(kOwnerId, isolate));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(((OkObjectResult)result.Result!).Value, Is.Empty);
                Assert.That(setup.Pce.Simulation.Requests, Has.Count.EqualTo(requests), "the PCE is not contacted");
                Assert.That(setup.Pce.EnforcementModeOf(setup.Workload), Is.EqualTo(mode));
            }
        }

        [TestCase(Roles.Admin)]
        [TestCase(Roles.Admin, Roles.Modeller)]
        public async Task Admin_MayIsolateAnyOwnerOnAnyManagement(params string[] roles)
        {
            Setup setup = new();

            ActionResult<List<AppIsolationResult>> result = await setup.Controller(User([.. roles])).SetAppIsolation(Request(kOwnerId, true));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
                Assert.That(setup.Pce.EnforcementModeOf(setup.Workload), Is.EqualTo(IllumioWriteClient.kIsolatedMode));
            }
        }

        [TestCase(true, "isolated")]
        [TestCase(false, "reverted to visibility only")]
        [NonParallelizable] // the log is captured by redirecting the process global console output
        public async Task Isolation_NamesTheCallerInTheAuditLog(bool isolate, string action)
        {
            Setup setup = new();
            AppIsolationController controller = setup.Controller(User([Roles.Admin]));

            string log = await ConsoleOutput.CaptureAsync(() => controller.SetAppIsolation(Request(kOwnerId, isolate)));

            Assert.That(log, Does.Contain($"App 'App1' ({kAppId}) {action}: [Illumio: ok").And.Contain("by User: tester (DN: uid=tester,dc=fworch)"));
        }

        [TestCase(Roles.Modeller)]
        [TestCase(Roles.Modeller, Roles.Auditor)]
        [TestCase(Roles.Auditor)]
        public async Task CallerNotResponsibleForTheOwner_IsForbiddenAndNothingIsWritten(params string[] roles)
        {
            Setup setup = new();

            ActionResult<List<AppIsolationResult>> result = await setup.Controller(User([.. roles], "{ 8 }")).SetAppIsolation(Request(kOwnerId, true));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result.Result, Is.InstanceOf<ForbidResult>());
                Assert.That(setup.Pce.Simulation.Requests, Is.Empty);
            }
        }

        [Test]
        public async Task MissingAndUnsupportedKeys_AreAllReported()
        {
            Setup setup = new();
            SetAppIsolationRequest request = Request(null, null);
            request.AdditionalData = new() { ["mode"] = JsonSerializer.SerializeToElement("full") };
            request.Options.AdditionalData = new() { ["limit"] = JsonSerializer.SerializeToElement(1) };

            ActionResult<List<AppIsolationResult>> result = await setup.Controller(User([Roles.Admin])).SetAppIsolation(request);

            Assert.That(ErrorPaths(result), Is.EquivalentTo((List<string>)["ownerId", "isolate", "mode", "options.limit"]));
        }

        [Test]
        public async Task MissingBodyAndInvalidOwnerId_AreBadRequests()
        {
            Setup setup = new();
            AppIsolationController controller = setup.Controller(User([Roles.Admin]));

            ActionResult<List<AppIsolationResult>> noBody = await controller.SetAppIsolation(null);
            ActionResult<List<AppIsolationResult>> zero = await controller.SetAppIsolation(Request(0, false));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(noBody.Result, Is.InstanceOf<BadRequestObjectResult>());
                Assert.That(ErrorPaths(zero), Is.EqualTo((List<string>)["ownerId"]));
            }
        }

        [TestCase(99)]
        [TestCase(kOwnerWithoutAppId)]
        public async Task OwnerWithoutAppLabel_IsABadRequest(int ownerId)
        {
            Setup setup = new();

            ActionResult<List<AppIsolationResult>> result = await setup.Controller(User([Roles.Admin])).SetAppIsolation(Request(ownerId, true));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(ErrorPaths(result), Is.EqualTo((List<string>)["ownerId"]));
                Assert.That(setup.Pce.Simulation.Requests, Is.Empty);
            }
        }

        [Test]
        public void Endpoint_IsRestrictedToAdminsAndModellersAndRateLimited()
        {
            MethodInfo endpoint = typeof(AppIsolationController).GetMethod(nameof(AppIsolationController.SetAppIsolation))!;
            List<string> roles = [.. endpoint.GetCustomAttributes<AuthorizeAttribute>().SelectMany(attribute => (attribute.Roles ?? "").Split(',', StringSplitOptions.TrimEntries))
                .Where(role => role.Length > 0)];

            using (Assert.EnterMultipleScope())
            {
                Assert.That(roles, Is.EquivalentTo((List<string>)[Roles.Admin, Roles.Modeller]));
                Assert.That(endpoint.GetCustomAttribute<EnableRateLimitingAttribute>()?.PolicyName, Is.EqualTo(ApiRateLimiting.kExpensivePolicy));
                Assert.That(endpoint.GetCustomAttribute<RequestSizeLimitAttribute>(), Is.Not.Null);
            }
        }
    }
}
