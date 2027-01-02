using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using FWO.Api.Client.Queries;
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
    /// Guards the endpoints of the removal of FWO's objects from a test management: admins only, both requests are validated
    /// as a whole, only managements with the setting may be reset, the name of the management must be typed, the preview is
    /// paged with the <c>X-Has-More</c> header, and the removal is audited and raises an alert.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class TestManagementResetControllerTest
    {
        private const int kManagementId = 1;
        private const string kManagementName = "Lab PCE";

        /// <summary>The API with an Illumio test management and the PCE with two FWO rules in an FWO rule set.</summary>
        private sealed class Setup
        {
            public SimulatedIllumio Pce { get; } = new();
            public InMemoryDeviceSpecificSettingsApiConnection Api { get; } = new();
            public SimulatedGlobalConfig Config { get; } = new();
            public string RuleSet { get; }
            public List<string> Rules { get; }

            public Setup(bool resetAllowed = true, int managementId = kManagementId)
            {
                Api.Managements.Add(new Management
                {
                    Id = managementId,
                    Name = kManagementName,
                    Hostname = "pce.example.test",
                    ConfigPath = "1",
                    DeviceType = new DeviceType { Id = FirewallVendors.kIllumioManagement, Name = "Illumio" },
                    ExportCredential = new Credential { Name = "export", ImportUser = "api_key", Secret = "secret" }
                });
                Api.AddNode(1, DeviceSpecificScopeType.Global, "global");
                Api.AddNode(2, DeviceSpecificScopeType.DeviceType, FirewallVendors.kIllumioManagement.ToString(), 1);
                Api.AddNode(3, DeviceSpecificScopeType.Management, managementId.ToString(), 2);
                Api.SetValue(3, DeviceSpecificSettingKeys.TestManagementResetAllowed, resetAllowed);
                RuleSet = Pce.AddRuleSet("App1", true);
                Rules = [Pce.AddRule(RuleSet, "FWOC1", true), Pce.AddRule(RuleSet, "FWOC2", true)];
            }

            public TestManagementResetController Controller(ClaimsPrincipal? user = null) => new(Api, Config)
            {
                ClientFactory = new SimulatedFirewallWriteClientFactory(Pce.Simulation),
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = user ?? Admin() } }
            };
        }

        private static ClaimsPrincipal Admin() => new(new ClaimsIdentity(
            [new Claim(ClaimTypes.Role, Roles.Admin), new Claim(JwtClaimTypes.kName, "tester"), new Claim(JwtClaimTypes.kUserDn, "uid=tester,dc=fworch")],
            "test", ClaimTypes.Name, ClaimTypes.Role));

        private static TestManagementResetPreviewRequest Preview(int? managementId, int? limit = TestManagementResetLimits.kMaxPreviewLimit, int? offset = null) =>
            new() { ManagementId = managementId, Options = new() { Limit = limit, Offset = offset } };

        private static TestManagementResetExecuteRequest Execute(int? managementId, string? confirmName, List<string>? objectIds) =>
            new() { ManagementId = managementId, ConfirmName = confirmName, ObjectIds = objectIds };

        private static List<string> ErrorPaths(IActionResult? result) =>
            [.. ((RequestValidationErrorResponse)((BadRequestObjectResult)result!).Value!).Errors.Select(error => error.Path)];

        private static T Ok<T>(ActionResult<T> result) => (T)((OkObjectResult)result.Result!).Value!;

        [Test]
        public async Task Preview_PagesTheObjectsAndSignalsMore()
        {
            Setup setup = new();
            TestManagementResetController controller = setup.Controller();

            List<TestResetObject> first = Ok(await controller.Preview(Preview(kManagementId, 2)));
            string? hasMore = controller.Response.Headers[ListPaging.kHasMoreHeader];
            TestManagementResetController lastController = setup.Controller();
            List<TestResetObject> last = Ok(await lastController.Preview(Preview(kManagementId, 2, 2)));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(first.Select(item => item.Name), Is.EqualTo((List<string>)["FWOC1", "FWOC2"]));
                Assert.That(hasMore, Is.EqualTo("true"));
                Assert.That(last.Select(item => item.Name), Is.EqualTo((List<string>)["App1"]));
                Assert.That(lastController.Response.Headers[ListPaging.kHasMoreHeader].ToString(), Is.EqualTo("false"));
                Assert.That(setup.Pce.Writes(), Is.Empty);
            }
        }

        [Test]
        public async Task Execute_DeletesTheObjectsAuditsAndRaisesAnAlert()
        {
            Setup setup = new();

            TestManagementResetResult result = Ok(await setup.Controller().Execute(Execute(kManagementId, kManagementName, [.. setup.Rules, setup.RuleSet])));

            object? alert = setup.Api.Calls.Single(call => call.Query == MonitorQueries.addAlert).Variables;
            JsonElement alertJson = JsonSerializer.SerializeToElement(alert);
            using (Assert.EnterMultipleScope())
            {
                Assert.That((result.Success, result.Deleted.Count), Is.EqualTo((true, 3)));
                Assert.That(setup.Pce.ActiveRuleSets, Is.Empty);
                Assert.That(JsonDocument.Parse(setup.Pce.Writes().Single(request => request.Resource == SimulatedIllumio.kOrg + "/sec_policy").Body!)
                    .RootElement.GetProperty("update_description").GetString(), Is.EqualTo("FWO test reset by tester"));
                Assert.That(alertJson.GetProperty("description").GetString(), Does.StartWith("tester removed the objects of FWO from the test management 'Lab PCE' (id 1)"));
                Assert.That((alertJson.GetProperty("alertCode").GetInt32(), alertJson.GetProperty("mgmId").GetInt32()), Is.EqualTo(((int)AlertCode.TestManagementReset, kManagementId)));
            }
        }

        [Test]
        [NonParallelizable] // the log is captured by redirecting the process global console output
        public async Task Execute_NamesTheCallerInTheAuditLog()
        {
            Setup setup = new();
            TestManagementResetController controller = setup.Controller();

            string log = await ConsoleOutput.CaptureAsync(() => controller.Execute(Execute(kManagementId, kManagementName, [.. setup.Rules, setup.RuleSet])));

            Assert.That(log, Does.Contain($"Removed the objects of FWO from the test management '{kManagementName}' (id {kManagementId})")
                .And.Contain("by User: tester (DN: uid=tester,dc=fworch)"));
        }

        [TestCase("lab pce")]
        [TestCase("Lab PCE ")]
        [TestCase("Other")]
        public async Task Execute_WithoutTheExactNameOfTheManagement_WritesNothing(string confirmName)
        {
            Setup setup = new();

            ActionResult<TestManagementResetResult> result = await setup.Controller().Execute(Execute(kManagementId, confirmName, setup.Rules));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(ErrorPaths(result.Result), Is.EqualTo((List<string>)["confirmName"]));
                Assert.That(setup.Pce.Simulation.Requests, Is.Empty);
            }
        }

        [Test]
        public async Task ManagementWithoutTheSettingOrUnknown_IsNotATestManagement()
        {
            Setup setup = new(resetAllowed: false);

            ActionResult<List<TestResetObject>> preview = await setup.Controller().Preview(Preview(kManagementId));
            ActionResult<TestManagementResetResult> execute = await setup.Controller().Execute(Execute(kManagementId, kManagementName, setup.Rules));
            ActionResult<List<TestResetObject>> unknown = await setup.Controller().Preview(Preview(99));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(ErrorPaths(preview.Result), Is.EqualTo((List<string>)["managementId"]));
                Assert.That(ErrorPaths(execute.Result), Is.EqualTo((List<string>)["managementId"]));
                Assert.That(ErrorPaths(unknown.Result), Is.EqualTo((List<string>)["managementId"]));
                Assert.That(setup.Pce.Simulation.Requests, Is.Empty);
            }
        }

        [Test]
        public async Task WithoutConnectionMarker_IsAConflict()
        {
            Setup setup = new();
            setup.Config.ModModelledMarker = " ";

            ActionResult<List<TestResetObject>> preview = await setup.Controller().Preview(Preview(kManagementId));
            ActionResult<TestManagementResetResult> execute = await setup.Controller().Execute(Execute(kManagementId, kManagementName, setup.Rules));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(((ObjectResult)preview.Result!).StatusCode, Is.EqualTo(StatusCodes.Status409Conflict));
                Assert.That(((ObjectResult)execute.Result!).StatusCode, Is.EqualTo(StatusCodes.Status409Conflict));
                Assert.That(setup.Pce.Simulation.Requests, Is.Empty);
            }
        }

        [Test]
        public async Task UnreachablePce_IsABadGateway()
        {
            Setup setup = new();
            setup.Pce.Simulation.Handler = _ => FirewallWriteTestSupport.Response(System.Net.HttpStatusCode.ServiceUnavailable, "");

            ActionResult<List<TestResetObject>> preview = await setup.Controller().Preview(Preview(kManagementId));

            Assert.That(((ObjectResult)preview.Result!).StatusCode, Is.EqualTo(StatusCodes.Status502BadGateway));
        }

        [Test]
        public async Task InvalidPreviewKeys_AreAllReported()
        {
            Setup setup = new();
            TestManagementResetPreviewRequest request = Preview(null, 0, -1);
            request.AdditionalData = new() { ["force"] = JsonSerializer.SerializeToElement(true) };
            request.Options.AdditionalData = new() { ["filter"] = JsonSerializer.SerializeToElement(1) };

            ActionResult<List<TestResetObject>> result = await setup.Controller().Preview(request);
            ActionResult<List<TestResetObject>> tooLarge = await setup.Controller().Preview(Preview(kManagementId, TestManagementResetLimits.kMaxPreviewLimit + 1));
            ActionResult<List<TestResetObject>> missing = await setup.Controller().Preview(null);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(ErrorPaths(result.Result), Is.EquivalentTo((List<string>)["managementId", "options.limit", "options.offset", "force", "options.filter"]));
                Assert.That(ErrorPaths(tooLarge.Result), Is.EqualTo((List<string>)["options.limit"]));
                Assert.That(missing.Result, Is.InstanceOf<BadRequestObjectResult>());
            }
        }

        [Test]
        public async Task InvalidExecuteKeys_AreAllReported()
        {
            Setup setup = new();
            TestManagementResetExecuteRequest request = Execute(0, "", ["a", "", "a", new string('x', TestManagementResetLimits.kMaxObjectIdLength + 1)]);
            request.Options.AdditionalData = new() { ["dryRun"] = JsonSerializer.SerializeToElement(true) };

            ActionResult<TestManagementResetResult> result = await setup.Controller().Execute(request);
            ActionResult<TestManagementResetResult> missing = await setup.Controller().Execute(Execute(null, null, null));
            ActionResult<TestManagementResetResult> tooMany = await setup.Controller().Execute(Execute(kManagementId, kManagementName,
                [.. Enumerable.Range(0, TestManagementResetLimits.kMaxResetObjects + 1).Select(index => $"id{index}")]));
            ActionResult<TestManagementResetResult> none = await setup.Controller().Execute(Execute(kManagementId, kManagementName, []));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(ErrorPaths(result.Result), Does.Contain("managementId").And.Contain("confirmName").And.Contain("options.dryRun")
                    .And.Contain("objectIds[1]").And.Contain("objectIds[2]").And.Contain("objectIds[3]"));
                Assert.That(ErrorPaths(missing.Result), Is.EquivalentTo((List<string>)["managementId", "confirmName", "objectIds"]));
                Assert.That(ErrorPaths(tooMany.Result), Is.EqualTo((List<string>)["objectIds"]));
                Assert.That(ErrorPaths(none.Result), Is.EqualTo((List<string>)["objectIds"]));
                Assert.That(setup.Pce.Simulation.Requests, Is.Empty);
            }
        }

        [TestCase(nameof(TestManagementResetController.Preview))]
        [TestCase(nameof(TestManagementResetController.Execute))]
        public void Endpoints_AreForAdminsOnlyAndRateLimited(string action)
        {
            MethodInfo method = typeof(TestManagementResetController).GetMethod(action)!;

            using (Assert.EnterMultipleScope())
            {
                Assert.That(method.GetCustomAttribute<AuthorizeAttribute>()?.Roles, Is.EqualTo(Roles.Admin));
                Assert.That(method.GetCustomAttribute<EnableRateLimitingAttribute>()?.PolicyName, Is.EqualTo(ApiRateLimiting.kExpensivePolicy));
                Assert.That(method.GetCustomAttribute<RequestSizeLimitAttribute>(), Is.Not.Null);
                Assert.That(method.GetCustomAttribute<AggregatedValidationErrorsAttribute>(), Is.Not.Null);
            }
        }

        /// <summary>
        /// A second removal of the management is refused while one is running, without a call to it; a removal of another
        /// management is not. Afterwards, also after a failed removal, the management is free again.
        /// </summary>
        [Test]
        public async Task Execute_RunsOncePerManagementAtATime()
        {
            Setup setup = new();
            Setup other = new(managementId: kManagementId + 1);
            Func<RecordedFirewallRequest, RestSharp.RestResponse> answer = setup.Pce.Simulation.Handler;
            TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using ManualResetEventSlim goOn = new();
            setup.Pce.Simulation.Handler = _ =>
            {
                started.TrySetResult();
                goOn.Wait(TimeSpan.FromSeconds(30));
                return FirewallWriteTestSupport.Response(System.Net.HttpStatusCode.ServiceUnavailable, "");
            };
            TestManagementResetExecuteRequest request = Execute(kManagementId, kManagementName, [.. setup.Rules, setup.RuleSet]);

            Task<ActionResult<TestManagementResetResult>> running = Task.Run(() => setup.Controller().Execute(request));
            await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
            int requests = setup.Pce.Simulation.Requests.Count;
            ActionResult<TestManagementResetResult> second = await setup.Controller().Execute(request);
            int requestsAfterSecond = setup.Pce.Simulation.Requests.Count;
            TestManagementResetResult otherResult = Ok(await other.Controller().Execute(Execute(kManagementId + 1, kManagementName, other.Rules)));
            goOn.Set();
            ActionResult<TestManagementResetResult> failed = await running;
            setup.Pce.Simulation.Handler = answer;
            TestManagementResetResult third = Ok(await setup.Controller().Execute(request));

            ObjectResult conflict = (ObjectResult)second.Result!;
            using (Assert.EnterMultipleScope())
            {
                Assert.That(conflict.StatusCode, Is.EqualTo(StatusCodes.Status409Conflict));
                Assert.That(((ProblemDetails)conflict.Value!).Detail, Does.Contain("already running").And.Contain(kManagementName));
                Assert.That(requestsAfterSecond, Is.EqualTo(requests), "the management is not contacted");
                Assert.That(otherResult.Success, Is.True);
                Assert.That(((ObjectResult)failed.Result!).StatusCode, Is.EqualTo(StatusCodes.Status502BadGateway));
                Assert.That((third.Success, third.Deleted.Count), Is.EqualTo((true, 3)));
            }
        }
    }
}
