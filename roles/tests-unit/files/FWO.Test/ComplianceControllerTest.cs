using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Compliance.RulePositioning;
using FWO.Config.Api.Data;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Middleware.Server;
using FWO.Middleware.Server.Controllers;
using FWO.Middleware.Server.Requests;
using FWO.Middleware.Server.Responses;
using FWO.Middleware.Server.Services;
using NUnit.Framework;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.IdentityModel.Tokens;
using NetTools;
using System.Net;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Threading;

namespace FWO.Test
{
    [TestFixture]
    internal class ComplianceControllerTest
    {
        private static readonly List<int> kFirstTwoZoneIds = [10, 20];
        private static readonly List<int> kLastZoneId = [30];
        private static readonly List<int> kSingleManagement = [1];
        private static readonly List<Ldap> kNoLdaps = [];
        private static readonly List<string> kDmzIpRange = ["10.0.0.0", "10.0.0.255"];

        [Test]
        public async Task StartInitialComplianceCheck_ReturnsAcceptedAndMarksJobSucceeded()
        {
            ComplianceCheckStatusTracker tracker = new();
            ComplianceCheckController controller = new(new DummyApiConnection(), tracker);

            ActionResult<ComplianceCheckStartResult> result = controller.StartInitialComplianceCheck();

            Assert.That(result.Result, Is.InstanceOf<AcceptedResult>());
            ComplianceCheckStartResult startResult = (ComplianceCheckStartResult)((AcceptedResult)result.Result!).Value!;
            using CancellationTokenSource cancellationTokenSource = new(TimeSpan.FromSeconds(5));
            ComplianceCheckJobStatus finalStatus = await tracker.WaitForTerminalStatusAsync(startResult.JobId, cancellationTokenSource.Token);
            Assert.That(finalStatus.Status, Is.EqualTo(ComplianceCheckExecutionStatus.Succeeded));
            Assert.That(finalStatus.FinishedAt, Is.Not.Null);
        }

        [Test]
        public async Task StartInitialComplianceCheck_WhenBackgroundExecutionFails_MarksJobFailed()
        {
            ComplianceCheckStatusTracker tracker = new();
            ComplianceCheckController controller = new(new DummyApiConnection(throwOnViolationCount: true), tracker);

            ActionResult<ComplianceCheckStartResult> result = controller.StartInitialComplianceCheck();

            Assert.That(result.Result, Is.InstanceOf<AcceptedResult>());
            ComplianceCheckStartResult startResult = (ComplianceCheckStartResult)((AcceptedResult)result.Result!).Value!;
            using CancellationTokenSource cancellationTokenSource = new(TimeSpan.FromSeconds(5));
            ComplianceCheckJobStatus finalStatus = await tracker.WaitForTerminalStatusAsync(startResult.JobId, cancellationTokenSource.Token);
            Assert.That(finalStatus.Status, Is.EqualTo(ComplianceCheckExecutionStatus.Failed));
            Assert.That(finalStatus.Message, Does.Contain("Violation count query failed."));
            Assert.That(finalStatus.FinishedAt, Is.Not.Null);
        }

        [Test]
        public void GetInitialComplianceCheckStatus_ReturnsNotFoundForUnknownJob()
        {
            DummyApiConnection apiConnection = new();
            ComplianceCheckController controller = new(apiConnection, new ComplianceCheckStatusTracker());

            var result = controller.GetInitialComplianceCheckStatus("missing");

            Assert.That(result.Result, Is.InstanceOf<Microsoft.AspNetCore.Mvc.NotFoundResult>());
        }

        [Test]
        public async Task WaitForTerminalStatusAsync_ReturnsFaultedTaskForUnknownJob()
        {
            ComplianceCheckStatusTracker tracker = new();

            Task<ComplianceCheckJobStatus> result = tracker.WaitForTerminalStatusAsync("missing");

            await Assert.ThrowsAsync<KeyNotFoundException>(async () => await result);
        }

        [Test]
        public async Task WaitForTerminalStatusAsync_RemovesCanceledWaiterAndAllowsLaterWaits()
        {
            ComplianceCheckStatusTracker tracker = new();
            ComplianceCheckJobStatus jobStatus = tracker.CreateQueuedJob();
            using CancellationTokenSource cancellationTokenSource = new();

            Task<ComplianceCheckJobStatus> canceledWait = tracker.WaitForTerminalStatusAsync(jobStatus.JobId, cancellationTokenSource.Token);
            cancellationTokenSource.Cancel();

            await Assert.ThrowsAsync<TaskCanceledException>(async () => await canceledWait);

            Task<ComplianceCheckJobStatus> terminalWait = tracker.WaitForTerminalStatusAsync(jobStatus.JobId);
            tracker.SetSucceeded(jobStatus.JobId);

            ComplianceCheckJobStatus terminalStatus = await terminalWait;
            Assert.That(terminalStatus.Status, Is.EqualTo(ComplianceCheckExecutionStatus.Succeeded));
        }

        [Test]
        public void StartInitialComplianceCheck_ReturnsConflictWhenJobAlreadyActive()
        {
            ComplianceCheckStatusTracker tracker = new();
            tracker.CreateQueuedJob();
            DummyApiConnection apiConnection = new();
            ComplianceCheckController controller = new(apiConnection, tracker);

            var result = controller.StartInitialComplianceCheck();

            Assert.That(result.Result, Is.InstanceOf<Microsoft.AspNetCore.Mvc.ConflictObjectResult>());
        }

        [Test]
        public void GetInitialComplianceCheckStatus_ReturnsOkForKnownJob()
        {
            ComplianceCheckStatusTracker tracker = new();
            ComplianceCheckJobStatus jobStatus = tracker.CreateQueuedJob();
            ComplianceCheckController controller = new(new DummyApiConnection(), tracker);

            var result = controller.GetInitialComplianceCheckStatus(jobStatus.JobId);

            Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
            ComplianceCheckJobStatus returnedJobStatus = (ComplianceCheckJobStatus)((OkObjectResult)result.Result!).Value!;
            Assert.That(returnedJobStatus.JobId, Is.EqualTo(jobStatus.JobId));
            Assert.That(returnedJobStatus.Status, Is.EqualTo(ComplianceCheckExecutionStatus.Queued));
        }

        [Test]
        public async Task InitialComplianceCheck_ReturnsTrueWhenExecutionCompletes()
        {
            ComplianceCheckExecutionController controller = new(new DummyApiConnection());

            bool result = await controller.InitialComplianceCheck();

            Assert.That(result, Is.True);
        }

        [Test]
        public async Task InitialComplianceCheck_ReturnsFalseWhenExecutionThrows()
        {
            ComplianceCheckExecutionController controller = new(new DummyApiConnection(throwOnViolationCount: true));

            bool result = await controller.InitialComplianceCheck();

            Assert.That(result, Is.False);
        }

        [Test]
        public async Task Post_ReturnsExceptionMessageWhenImportFails()
        {
            ComplianceController controller = CreateComplianceController();

            string result = await controller.Post(new ImportMatrixParameters
            {
                FileName = "matrix.csv",
                Data = "name;value",
                UserName = "tester",
                UserDn = "cn=tester"
            });

            Assert.That(result, Is.Not.Empty);
        }

        [Test]
        [NonParallelizable] // the log is captured by redirecting the process global console output
        public async Task StartInitialComplianceCheck_NamesTheCallerInTheAuditLog()
        {
            ComplianceCheckStatusTracker tracker = new();
            DefaultHttpContext httpContext = new()
            {
                User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
                [
                    new System.Security.Claims.Claim(AuditActor.kNameClaim, "jdoe"),
                    new System.Security.Claims.Claim(AuditActor.kDnClaim, "uid=jdoe,dc=fworch")
                ], "jwt"))
            };
            ComplianceCheckController controller = new(new DummyApiConnection(), tracker)
            {
                ControllerContext = new ControllerContext { HttpContext = httpContext }
            };
            ActionResult<ComplianceCheckStartResult> result = null!;

            string log = await AuditLogCapture.Capture(() =>
            {
                result = controller.StartInitialComplianceCheck();
                return Task.CompletedTask;
            });

            ComplianceCheckStartResult startResult = (ComplianceCheckStartResult)((AcceptedResult)result.Result!).Value!;
            using CancellationTokenSource cancellationTokenSource = new(TimeSpan.FromSeconds(5));
            await tracker.WaitForTerminalStatusAsync(startResult.JobId, cancellationTokenSource.Token);
            Assert.That(log, Does.Contain($"Started initial compliance check (job id {startResult.JobId}) by User: jdoe (DN: uid=jdoe,dc=fworch)"));
        }

        [Test]
        [NonParallelizable] // the log is captured by redirecting the process global console output
        public async Task Post_NamesTheCallerOfTheJwtNotTheUserOfTheRequestBody()
        {
            ComplianceController controller = CreateComplianceControllerWithHttpContext(out DefaultHttpContext httpContext);
            httpContext.User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            [
                new System.Security.Claims.Claim(AuditActor.kNameClaim, "jdoe"),
                new System.Security.Claims.Claim(AuditActor.kDnClaim, "uid=jdoe,dc=fworch")
            ], "jwt"));

            TextWriter originalOut = Console.Out;
            using StringWriter capturedOut = new();
            Console.SetOut(capturedOut);
            try
            {
                await controller.Post(new ImportMatrixParameters
                {
                    FileName = "matrix.json",
                    Data = "not json",
                    UserName = "someone-else",
                    UserDn = "uid=someone-else,dc=fworch"
                });
            }
            finally
            {
                Console.SetOut(originalOut);
            }

            string log = capturedOut.ToString();
            Assert.Multiple(() =>
            {
                Assert.That(log, Does.Contain("Run import from matrix.json by User: jdoe (DN: uid=jdoe,dc=fworch)"));
                Assert.That(log, Does.Not.Contain("someone-else"));
            });
        }

        [Test]
        public async Task Get_ReturnsServerErrorInsteadOfAnEmptyReportWhenReportGenerationFails()
        {
            ComplianceController controller = CreateComplianceController();

            ActionResult<string> result = await controller.Get(new ComplianceReportParameters
            {
                ManagementIds = kSingleManagement
            });

            Assert.That(result.Value, Is.Null);
            Assert.That(result.Result, Is.InstanceOf<ObjectResult>());
            Assert.That(((ObjectResult)result.Result!).StatusCode, Is.EqualTo(StatusCodes.Status500InternalServerError));
        }

        [TestCase(StatusCodes.Status429TooManyRequests, LoginCapacityException.kTooManyAttempts)]
        [TestCase(StatusCodes.Status503ServiceUnavailable, LoginCapacityException.kUnavailable)]
        public void ReportErrorResult_DirectoriesAtCapacity_AnswersTheCapacityStatusWithRetryAfter(int statusCode, string message)
        {
            ComplianceController controller = CreateComplianceControllerWithHttpContext(out DefaultHttpContext httpContext);

            ObjectResult result = controller.ReportErrorResult(new LoginCapacityException(message, statusCode));

            Assert.That(result.StatusCode, Is.EqualTo(statusCode));
            Assert.That(result.Value, Is.EqualTo(message));
            Assert.That(httpContext.Response.Headers.RetryAfter.ToString(), Is.EqualTo(LoginThrottle.kRetryAfterSeconds.ToString()));
        }

        [Test]
        public void ReportErrorResult_CallerNotFoundInDirectories_AnswersUnauthorized()
        {
            ComplianceController controller = CreateComplianceControllerWithHttpContext(out _);

            ObjectResult result = controller.ReportErrorResult(new AuthenticationException("A0002 Invalid credentials"));

            Assert.That(result.StatusCode, Is.EqualTo(StatusCodes.Status401Unauthorized));
        }

        [Test]
        public void ReportErrorResult_RequestAbortedByCaller_AnswersClientClosedRequest()
        {
            ComplianceController controller = CreateComplianceControllerWithHttpContext(out DefaultHttpContext httpContext);
            using CancellationTokenSource aborted = new();
            aborted.Cancel();
            httpContext.RequestAborted = aborted.Token;

            ObjectResult result = controller.ReportErrorResult(new OperationCanceledException(aborted.Token));

            Assert.That(result.StatusCode, Is.EqualTo(StatusCodes.Status499ClientClosedRequest));
        }

        [Test]
        public void ReportErrorResult_CancellationWithoutAbortedRequestAndOtherErrors_AnswerServerError()
        {
            ComplianceController controller = CreateComplianceControllerWithHttpContext(out _);

            Assert.That(controller.ReportErrorResult(new OperationCanceledException()).StatusCode, Is.EqualTo(StatusCodes.Status500InternalServerError));
            Assert.That(controller.ReportErrorResult(new InvalidOperationException("boom")).StatusCode, Is.EqualTo(StatusCodes.Status500InternalServerError));
        }

        [Test]
        public async Task GetDesignatedZoneMatrixZones_ReturnsZonesForConfiguredMatrix()
        {
            DummyApiConnection apiConnection = new(
                [new ConfigItem { Key = "designatedZoneMatrix", Value = "12", User = 0 }],
                [new ComplianceCriterion { Id = 12, Name = "Designated Matrix" }],
                [new NetworkZone
                {
                    Id = 99,
                    Name = "DMZ",
                    Description = "Demilitarized zone",
                    IPRanges = [new IPAddressRange(IPAddress.Parse("10.0.0.0"), IPAddress.Parse("10.0.0.255"))]
                }]);
            ComplianceZoneController controller = new(CreateZoneService(apiConnection, 12), new SimulatedGlobalConfig());

            ActionResult<List<ComplianceDesignatedZoneResponse>> result = await controller.GetDesignatedZoneMatrixZones();

            Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
            List<ComplianceDesignatedZoneResponse> zones = ((OkObjectResult)result.Result!).Value as List<ComplianceDesignatedZoneResponse> ?? [];
            Assert.That(zones, Has.Count.EqualTo(1));
            Assert.That(zones[0].Id, Is.EqualTo(99));
            Assert.That(zones[0].Name, Is.EqualTo("DMZ"));
            Assert.That(zones[0].Description, Is.EqualTo("Demilitarized zone"));
            Assert.That(zones[0].IpRanges, Has.Count.EqualTo(1));
            Assert.That(zones[0].IpRanges[0].IpRange, Is.EqualTo(kDmzIpRange));
            Assert.That(apiConnection.LastMatrixQuery, Is.EqualTo(ComplianceQueries.getMatrixById));
            Assert.That(GetAnonymousProperty<int>(apiConnection.LastMatrixQueryVariables, "criterionId"), Is.EqualTo(12));
            Assert.That(apiConnection.MatrixQueryCount, Is.EqualTo(1));
        }

        [Test]
        public async Task GetDesignatedZoneMatrixZones_PagesTheZonesOrderedById()
        {
            ComplianceZoneController firstPageController = CreatePagingZoneController(new SimulatedGlobalConfig());
            ComplianceZoneController lastPageController = CreatePagingZoneController(new SimulatedGlobalConfig());

            ActionResult<List<ComplianceDesignatedZoneResponse>> firstPage = await firstPageController.GetDesignatedZoneMatrixZones(limit: 2);
            ActionResult<List<ComplianceDesignatedZoneResponse>> lastPage = await lastPageController.GetDesignatedZoneMatrixZones(limit: 2, offset: 2);

            Assert.Multiple(() =>
            {
                Assert.That(ZoneIds(firstPage), Is.EqualTo(kFirstTwoZoneIds));
                Assert.That(firstPageController.HttpContext.Response.Headers["X-Has-More"].ToString(), Is.EqualTo("true"));
                Assert.That(ZoneIds(lastPage), Is.EqualTo(kLastZoneId));
                Assert.That(lastPageController.HttpContext.Response.Headers["X-Has-More"].ToString(), Is.EqualTo("false"));
            });
        }

        [TestCase(0, null)]
        [TestCase(GlobalConst.kMinRestResponseObjectLimit + 1, null)]
        [TestCase(null, -1)]
        public async Task GetDesignatedZoneMatrixZones_RejectsPagingOutOfRange(int? limit, int? offset)
        {
            ComplianceZoneController controller = CreatePagingZoneController(new SimulatedGlobalConfig { MaxRestResponseObjectLimit = GlobalConst.kMinRestResponseObjectLimit });

            ActionResult<List<ComplianceDesignatedZoneResponse>> result = await controller.GetDesignatedZoneMatrixZones(limit, offset);

            Assert.Multiple(() =>
            {
                Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
                Assert.That(((BadRequestObjectResult)result.Result!).Value, Is.TypeOf<ValidationProblemDetails>());
            });
        }

        private static ComplianceZoneController CreatePagingZoneController(SimulatedGlobalConfig globalConfig)
        {
            DummyApiConnection apiConnection = new(
                [new ConfigItem { Key = "designatedZoneMatrix", Value = "12", User = 0 }],
                [new ComplianceCriterion { Id = 12, Name = "Designated Matrix" }],
                [
                    new NetworkZone { Id = 30, Name = "C" },
                    new NetworkZone { Id = 10, Name = "A" },
                    new NetworkZone { Id = 20, Name = "B" }
                ]);
            return new ComplianceZoneController(CreateZoneService(apiConnection, 12), globalConfig)
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
            };
        }

        private static IEnumerable<int> ZoneIds(ActionResult<List<ComplianceDesignatedZoneResponse>> result)
        {
            return ((List<ComplianceDesignatedZoneResponse>)((OkObjectResult)result.Result!).Value!).Select(zone => zone.Id);
        }

        [Test]
        public async Task GetDesignatedZoneMatrixZones_PassesConfiguredMatrixIdToGraphQl()
        {
            DummyApiConnection apiConnection = new(
                [new ConfigItem { Key = "designatedZoneMatrix", Value = "12", User = 0 }],
                [new ComplianceCriterion { Id = 12, Name = "Designated Matrix" }],
                [new NetworkZone { Id = 99, Name = "DMZ" }]);
            ComplianceZoneController controller = new(CreateZoneService(apiConnection, 12), new SimulatedGlobalConfig());

            _ = await controller.GetDesignatedZoneMatrixZones();

            Assert.That(apiConnection.LastMatrixQuery, Is.EqualTo(ComplianceQueries.getMatrixById));
            Assert.That(GetAnonymousProperty<int>(apiConnection.LastMatrixQueryVariables, "criterionId"), Is.EqualTo(12));
            Assert.That(apiConnection.LastNetworkZoneQuery, Is.EqualTo(NetworkZoneQueries.getNetworkZonesForMatrix));
            Assert.That(GetAnonymousProperty<int>(apiConnection.LastNetworkZoneQueryVariables, "criterionId"), Is.EqualTo(12));
        }

        [Test]
        public async Task GetDesignatedZoneMatrixZones_ReturnsEmptyListWhenConfiguredMatrixWasDeleted()
        {
            DummyApiConnection apiConnection = new(
                [new ConfigItem { Key = "designatedZoneMatrix", Value = "12", User = 0 }],
                [],
                [new NetworkZone { Id = 99, Name = "DMZ" }]);
            ComplianceZoneController controller = new(CreateZoneService(apiConnection, 12), new SimulatedGlobalConfig());

            ActionResult<List<ComplianceDesignatedZoneResponse>> result = await controller.GetDesignatedZoneMatrixZones();

            Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
            List<ComplianceDesignatedZoneResponse> zones = ((OkObjectResult)result.Result!).Value as List<ComplianceDesignatedZoneResponse> ?? [];
            Assert.That(zones, Is.Empty);
            Assert.That(apiConnection.LastMatrixQuery, Is.EqualTo(ComplianceQueries.getMatrixById));
            Assert.That(apiConnection.LastNetworkZoneQuery, Is.Null);
            Assert.That(apiConnection.MatrixQueryCount, Is.EqualTo(1));
            Assert.That(apiConnection.NetworkZoneQueryCount, Is.EqualTo(0));
        }

        [Test]
        public async Task GetDesignatedZoneMatrixZones_ReturnsEmptyListWhenNoMatrixConfigured()
        {
            DummyApiConnection apiConnection = new();
            ComplianceZoneController controller = new(CreateZoneService(apiConnection), new SimulatedGlobalConfig());

            ActionResult<List<ComplianceDesignatedZoneResponse>> result = await controller.GetDesignatedZoneMatrixZones();

            Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
            List<ComplianceDesignatedZoneResponse> zones = ((OkObjectResult)result.Result!).Value as List<ComplianceDesignatedZoneResponse> ?? [];
            Assert.That(zones, Is.Empty);
            Assert.That(apiConnection.LastNetworkZoneQuery, Is.Null);
            Assert.That(apiConnection.NetworkZoneQueryCount, Is.EqualTo(0));
        }

        [Test]
        public async Task GetDesignatedZoneMatrixZones_ReturnsServerErrorWhenServiceFails()
        {
            DummyApiConnection apiConnection = new(
                [new ConfigItem { Key = "designatedZoneMatrix", Value = "12", User = 0 }],
                [new ComplianceCriterion { Id = 12, Name = "Designated Matrix" }],
                [new NetworkZone { Id = 99, Name = "DMZ" }],
                throwOnNetworkZoneQuery: true);
            ComplianceZoneController controller = new(CreateZoneService(apiConnection, 12), new SimulatedGlobalConfig());

            ActionResult<List<ComplianceDesignatedZoneResponse>> result = await controller.GetDesignatedZoneMatrixZones();

            Assert.That(result.Result, Is.TypeOf<StatusCodeResult>());
            Assert.That(((StatusCodeResult)result.Result!).StatusCode, Is.EqualTo(500));
        }

        [Test]
        public async Task ResolveZonesForObjects_ReturnsZonesForNestedGroups()
        {
            DummyApiConnection apiConnection = new(
                [new ConfigItem { Key = "designatedZoneMatrix", Value = "12", User = 0 }],
                [new ComplianceCriterion { Id = 12, Name = "Designated Matrix" }],
                [
                    new NetworkZone
                    {
                        Id = 20,
                        Name = "Backend",
                        Description = "Backend zone",
                        IPRanges = [new IPAddressRange(IPAddress.Parse("10.0.0.1"), IPAddress.Parse("10.0.0.1"))]
                    },
                    new NetworkZone
                    {
                        Id = 10,
                        Name = "DMZ",
                        Description = "Demilitarized zone",
                        IPRanges = [new IPAddressRange(IPAddress.Parse("10.0.1.1"), IPAddress.Parse("10.0.1.1"))]
                    }
                ]);
            ComplianceZoneController controller = new(CreateZoneService(apiConnection, 12), new SimulatedGlobalConfig());

            ActionResult<List<ComplianceDesignatedZoneResponse>> result = await controller.ResolveZonesForObjects(new ResolveZonesForObjectsRequest
            {
                Objects =
                [
                    new ResolveZonesForObjectsRequest.GroupObjectRequest
                    {
                        Name = "Root Group",
                        Members =
                        [
                            new ResolveZonesForObjectsRequest.GroupObjectRequest
                            {
                                Name = "Sub Group",
                                Members =
                                [
                                    new ResolveZonesForObjectsRequest.LeafObjectRequest
                                    {
                                        Name = "Backend Host",
                                        Type = "host",
                                        IpRange = ["10.0.0.1", "10.0.0.1"]
                                    },
                                    new ResolveZonesForObjectsRequest.LeafObjectRequest
                                    {
                                        Name = "Backend Host Duplicate",
                                        Type = "network",
                                        IpRange = ["10.0.0.1", "10.0.0.1"]
                                    },
                                    new ResolveZonesForObjectsRequest.LeafObjectRequest
                                    {
                                        Name = "DMZ Host",
                                        Type = "ip_range",
                                        IpRange = ["10.0.1.1", "10.0.1.1"]
                                    }
                                ]
                            }
                        ]
                    }
                ]
            });

            Assert.That(result.Result, Is.InstanceOf<OkObjectResult>());
            List<ComplianceDesignatedZoneResponse> zones = ((OkObjectResult)result.Result!).Value as List<ComplianceDesignatedZoneResponse> ?? [];
            Assert.That(zones, Has.Count.EqualTo(2));
            Assert.That(zones.Select(zone => zone.Name), Is.EqualTo(["Backend", "DMZ"]));
            Assert.That(apiConnection.MatrixQueryCount, Is.EqualTo(1));
            Assert.That(apiConnection.NetworkZoneQueryCount, Is.EqualTo(1));
        }

        [Test]
        public async Task ResolveZonesForObjects_ReturnsServerErrorWhenServiceFails()
        {
            DummyApiConnection apiConnection = new(
                [new ConfigItem { Key = "designatedZoneMatrix", Value = "12", User = 0 }],
                [new ComplianceCriterion { Id = 12, Name = "Designated Matrix" }],
                [new NetworkZone { Id = 99, Name = "DMZ" }],
                throwOnNetworkZoneQuery: true);
            ComplianceZoneController controller = new(CreateZoneService(apiConnection, 12), new SimulatedGlobalConfig());

            ActionResult<List<ComplianceDesignatedZoneResponse>> result = await controller.ResolveZonesForObjects(new ResolveZonesForObjectsRequest
            {
                Objects =
                [
                    new ResolveZonesForObjectsRequest.LeafObjectRequest
                    {
                        Name = "Leaf",
                        Type = "network",
                        IpRange = ["10.0.0.1", "10.0.0.1"]
                    }
                ]
            });

            Assert.That(result.Result, Is.TypeOf<StatusCodeResult>());
            Assert.That(((StatusCodeResult)result.Result!).StatusCode, Is.EqualTo(500));
        }

        [Test]
        public async Task ResolveZonesForObjects_ReturnsBadRequestListingUnassignableRanges()
        {
            ConfigItem[] configItems = [new ConfigItem { Key = "designatedZoneMatrix", Value = "12", User = 0 }];
            List<ComplianceCriterion> matrices = [new ComplianceCriterion { Id = 12, Name = "Designated Matrix" }];
            IPAddressRange[] ipv4ZoneRanges = [new IPAddressRange(IPAddress.Parse("10.0.0.1"), IPAddress.Parse("10.0.0.1"))];
            List<NetworkZone> zones =
            [
                new NetworkZone
                {
                    Id = 10,
                    Name = "IPv4 Zone",
                    IPRanges = ipv4ZoneRanges
                }
            ];
            DummyApiConnection apiConnection = new(configItems, matrices, zones);
            ComplianceZoneController controller = new(CreateZoneService(apiConnection, 12), new SimulatedGlobalConfig());
            List<ResolveZonesForObjectsRequest.ObjectRequest> requestedObjects =
            [
                new ResolveZonesForObjectsRequest.LeafObjectRequest
                {
                    Name = "IPv6 Host",
                    Type = "host",
                    IpRange = ["2001:db8::1", "2001:db8::1"]
                }
            ];

            ActionResult<List<ComplianceDesignatedZoneResponse>> result = await controller.ResolveZonesForObjects(new ResolveZonesForObjectsRequest
            {
                Objects = requestedObjects
            });

            Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(
                ((BadRequestObjectResult)result.Result!).Value?.ToString(),
                Does.Contain("2001:db8::1-2001:db8::1"));
        }

        [Test]
        public async Task ResolveZonesForObjects_ReturnsServerErrorForOtherArgumentException()
        {
            // Only the deliberate unassignable-ranges signal may reach the client. Any other argument exception
            // raised inside the service is a defect and must be logged as a server error instead of echoed as 400.
            ConfigItem[] configItems = [new ConfigItem { Key = "designatedZoneMatrix", Value = "12", User = 0 }];
            List<ComplianceCriterion> matrices = [new ComplianceCriterion { Id = 12, Name = "Designated Matrix" }];
            List<NetworkZone> zones = [new NetworkZone { Id = 99, Name = "DMZ" }];
            DummyApiConnection apiConnection = new(
                configItems,
                matrices,
                zones,
                networkZoneQueryException: new ArgumentException("Zone query argument rejected."));
            ComplianceZoneController controller = new(CreateZoneService(apiConnection, 12), new SimulatedGlobalConfig());
            List<ResolveZonesForObjectsRequest.ObjectRequest> requestedObjects =
            [
                new ResolveZonesForObjectsRequest.LeafObjectRequest
                {
                    Name = "Leaf",
                    Type = "network",
                    IpRange = ["10.0.0.1", "10.0.0.1"]
                }
            ];

            ActionResult<List<ComplianceDesignatedZoneResponse>> result = await controller.ResolveZonesForObjects(new ResolveZonesForObjectsRequest
            {
                Objects = requestedObjects
            });

            Assert.That(result.Result, Is.TypeOf<StatusCodeResult>());
            Assert.That(((StatusCodeResult)result.Result!).StatusCode, Is.EqualTo(500));
        }

        [Test]
        public async Task ResolveZonesForObjects_ReturnsBadRequestWhenValidationFails()
        {
            ComplianceZoneController controller = new(CreateZoneService(new DummyApiConnection(), 12), new SimulatedGlobalConfig());

            ActionResult<List<ComplianceDesignatedZoneResponse>> result = await controller.ResolveZonesForObjects(new ResolveZonesForObjectsRequest
            {
                Objects = []
            });

            Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(((BadRequestObjectResult)result.Result!).Value?.ToString(), Does.Contain("must contain at least one entry"));
        }

        private static ComplianceController CreateComplianceController()
        {
            return new ComplianceController(new DummyApiConnection(), new JwtWriter(new RsaSecurityKey(RSA.Create(2048))), kNoLdaps);
        }

        private static ComplianceController CreateComplianceControllerWithHttpContext(out DefaultHttpContext httpContext)
        {
            ComplianceController controller = CreateComplianceController();
            httpContext = new DefaultHttpContext();
            controller.ControllerContext = new ControllerContext { HttpContext = httpContext };
            return controller;
        }

        private sealed class DummyApiConnection : ApiConnection
        {
            private readonly ConfigItem[] configItems;
            private readonly List<ComplianceCriterion> matrices;
            private readonly List<NetworkZone> zones;
            private readonly Language[] languages =
            [
                new Language
                {
                    Name = GlobalConst.kEnglish,
                    CultureInfo = "en-US"
                }
            ];
            private readonly List<UiText> uiTexts =
            [
                new UiText
                {
                    Id = "internet_local_zone",
                    Txt = "Internet/Local",
                    Language = GlobalConst.kEnglish
                }
            ];

            public string? LastMatrixQuery { get; private set; }
            public object? LastMatrixQueryVariables { get; private set; }
            public int MatrixQueryCount { get; private set; }
            public string? LastNetworkZoneQuery { get; private set; }
            public object? LastNetworkZoneQueryVariables { get; private set; }
            public int NetworkZoneQueryCount { get; private set; }

            public DummyApiConnection(
                ConfigItem[]? configItems = null,
                List<ComplianceCriterion>? matrices = null,
                List<NetworkZone>? zones = null,
                bool throwOnMatrixQuery = false,
                bool throwOnNetworkZoneQuery = false,
                bool throwOnViolationCount = false,
                Exception? networkZoneQueryException = null)
            {
                this.configItems = configItems ?? [];
                this.matrices = matrices ?? [];
                this.zones = zones ?? [];
                this.throwOnMatrixQuery = throwOnMatrixQuery;
                this.throwOnNetworkZoneQuery = throwOnNetworkZoneQuery || networkZoneQueryException != null;
                this.throwOnViolationCount = throwOnViolationCount;
                this.networkZoneQueryException = networkZoneQueryException;
            }

            private readonly bool throwOnMatrixQuery;
            private readonly bool throwOnNetworkZoneQuery;
            private readonly bool throwOnViolationCount;
            private readonly Exception? networkZoneQueryException;

            public override void SetAuthHeader(string jwt) { }
            public override void SetRole(string role) { }
            public override void SetBestRole(System.Security.Claims.ClaimsPrincipal user, List<string> targetRoleList) { }
            public override void SwitchBack() { }
            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, FWO.Api.Client.QueryChunkingOptions? chunkingOptions = null)
            {
                if (typeof(QueryResponseType) == typeof(Language[]) && query == ConfigQueries.getLanguages)
                {
                    return Task.FromResult((QueryResponseType)(object)languages);
                }

                if (typeof(QueryResponseType) == typeof(List<UiText>) &&
                    (query == ConfigQueries.getTextsPerLanguage || query == ConfigQueries.getCustomTextsPerLanguage))
                {
                    return Task.FromResult((QueryResponseType)(object)uiTexts);
                }

                if (typeof(QueryResponseType) == typeof(ConfigItem[]) && query == ConfigQueries.getConfigItemsByUser)
                {
                    return Task.FromResult((QueryResponseType)(object)configItems);
                }

                if (typeof(QueryResponseType) == typeof(AggregateCount) && query == ComplianceQueries.getViolationCount)
                {
                    if (throwOnViolationCount)
                    {
                        throw new InvalidOperationException("Violation count query failed.");
                    }

                    return Task.FromResult((QueryResponseType)(object)new AggregateCount
                    {
                        Aggregate = new Aggregate { Count = 0 }
                    });
                }

                if (typeof(QueryResponseType) == typeof(List<ComplianceCriterion>) && query == ComplianceQueries.getMatrixById)
                {
                    if (throwOnMatrixQuery)
                    {
                        throw new InvalidOperationException("Matrix query failed.");
                    }

                    LastMatrixQuery = query;
                    LastMatrixQueryVariables = variables;
                    MatrixQueryCount++;
                    return Task.FromResult((QueryResponseType)(object)matrices);
                }

                if (typeof(QueryResponseType) == typeof(List<NetworkZone>) && query == NetworkZoneQueries.getNetworkZonesForMatrix)
                {
                    if (throwOnNetworkZoneQuery)
                    {
                        throw networkZoneQueryException ?? new InvalidOperationException("Network zone query failed.");
                    }

                    LastNetworkZoneQuery = query;
                    LastNetworkZoneQueryVariables = variables;
                    NetworkZoneQueryCount++;
                    return Task.FromResult((QueryResponseType)(object)zones);
                }

                throw new NotImplementedException();
            }
            public override Task<ApiResponse<QueryResponseType>> SendQuerySafeAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null) => throw new NotImplementedException();
            public override GraphQlApiSubscription<SubscriptionResponseType> GetSubscription<SubscriptionResponseType>(Action<Exception> exceptionHandler, GraphQlApiSubscription<SubscriptionResponseType>.SubscriptionUpdate subscriptionUpdateHandler, string subscription, object? variables = null, string? operationName = null) => throw new NotImplementedException();
            protected override void DisposeResources(bool disposing) { }
            public override void DisposeSubscriptions<T>() { }
            public override Task ReconnectSubscriptionsAsync(string jwt, CancellationToken ct) => throw new NotImplementedException();
        }

        private static T GetAnonymousProperty<T>(object? obj, string propertyName)
        {
            Assert.That(obj, Is.Not.Null);
            object? value = obj!.GetType().GetProperty(propertyName)?.GetValue(obj);
            Assert.That(value, Is.Not.Null, $"Expected property '{propertyName}' to exist and have a value.");
            return (T)value!;
        }

        private static DesignatedZoneMatrixService CreateZoneService(ApiConnection apiConnection, int matrixId = 0)
        {
            SimulatedGlobalConfig globalConfig = new()
            {
                DesignatedZoneMatrixId = matrixId
            };

            return new DesignatedZoneMatrixService(new DesignatedZoneMatrixReader(apiConnection), globalConfig);
        }

    }
}
