using AngleSharp.Dom;
using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Middleware.Client;
using FWO.Test.Mocks;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using FWO.Test.Helpers;
using NUnit.Framework;
using RestSharp;
using System.Net;
using System.Reflection;

namespace FWO.Test
{
    /// <summary>
    /// Tests the compliance settings page as seen by admins and auditors: the status display of deleting all
    /// violations and of running a compliance check, the status polling, saving and the error paths.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    internal class UiSettingsComplianceTest
    {
        private const BindingFlags kPrivate = BindingFlags.NonPublic | BindingFlags.Instance;

        private readonly List<(Exception? Exception, string Title, string Message, bool Error)> messages = [];

        [SetUp]
        public void SetUp()
        {
            messages.Clear();
        }

        [Test]
        public async Task Render_AuditorSeesDisabledActionButtons()
        {
            await using BunitContext context = CreateContext(Roles.Auditor, new ComplianceApiConn(), new SimulatedGlobalConfig(), new MockMiddlewareClient(), out SimulatedUserConfig userConfig);

            IRenderedComponent<SettingsCompliance> page = RenderPage(context);

            Assert.Multiple(() =>
            {
                Assert.That(FindButton(page, userConfig.GetText("delete")).HasAttribute("disabled"), Is.True);
                Assert.That(FindButton(page, userConfig.GetText("H5850")).HasAttribute("disabled"), Is.True);
                Assert.That(FindButton(page, userConfig.GetText("save")).HasAttribute("disabled"), Is.True);
            });
        }

        [Test]
        public async Task Render_PreselectsConfiguredPolicyAndListsPoliciesInTheMenu()
        {
            SimulatedGlobalConfig globalConfig = new() { ComplianceCheckPolicyId = 6 };
            await using BunitContext context = CreateContext(Roles.Admin, new ComplianceApiConn(), globalConfig, new MockMiddlewareClient(), out _);
            IRenderedComponent<SettingsCompliance> page = RenderPage(context);

            await page.InvokeAsync(() => page.Find("input[id^='dropdown-input-']").Focus());

            Assert.Multiple(() =>
            {
                Assert.That(page.FindComponent<Dropdown<CompliancePolicy>>().Instance.SelectedElement?.Id, Is.EqualTo(6));
                Assert.That(page.Markup, Does.Contain("Policy 5"));
                Assert.That(page.Markup, Does.Contain("Policy 6"));
            });
        }

        [Test]
        public async Task Render_ConfigReadErrorShowsLoadingAndIsReported()
        {
            // a disposed config refuses to hand out its editable copy
            SimulatedGlobalConfig globalConfig = new();
            globalConfig.Dispose();
            await using BunitContext context = CreateContext(Roles.Admin, new ComplianceApiConn(), globalConfig, new MockMiddlewareClient(), out SimulatedUserConfig userConfig);

            IRenderedComponent<SettingsCompliance> page = RenderPage(context);

            Assert.Multiple(() =>
            {
                Assert.That(page.FindComponents<Loading>(), Has.Count.EqualTo(1));
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Exception != null && message.Title == userConfig.GetText("read_config") && message.Message == userConfig.GetText("E5301")));
            });
        }

        [Test]
        public async Task Save_WritesStartTimeAndSelectedPolicy()
        {
            ComplianceApiConn apiConn = new();
            SimulatedGlobalConfig globalConfig = new() { ComplianceCheckPolicyId = 5 };
            await using BunitContext context = CreateContext(Roles.Admin, apiConn, globalConfig, new MockMiddlewareClient(), out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsCompliance> page = RenderPage(context);

            await page.InvokeAsync(() => page.Find("#complianceCheckStartTime").Change("06:45:00"));
            await page.InvokeAsync(() => page.Find("input[type=date]").Change("2026-03-02"));
            await page.InvokeAsync(() => FindButton(page, userConfig.GetText("save")).Click());

            Assert.Multiple(() =>
            {
                Assert.That(apiConn.UpsertCalls, Is.EqualTo(1));
                Assert.That(globalConfig.ComplianceCheckStartAt, Is.EqualTo(new DateTime(2026, 3, 2, 6, 45, 0)));
                Assert.That(globalConfig.ComplianceCheckPolicyId, Is.EqualTo(5));
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Message == userConfig.GetText("U5301") && !message.Error));
            });
        }

        [Test]
        public async Task Save_WriteErrorIsReported()
        {
            ComplianceApiConn apiConn = new() { ThrowOnUpsert = true };
            await using BunitContext context = CreateContext(Roles.Admin, apiConn, new SimulatedGlobalConfig { ComplianceCheckSleepTime = 10 }, new MockMiddlewareClient(), out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsCompliance> page = RenderPage(context);

            await page.InvokeAsync(() => page.Find("#complianceCheckSleepTime").Change("20"));
            await page.InvokeAsync(() => FindButton(page, userConfig.GetText("save")).Click());

            Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                message => message.Exception is InvalidOperationException && message.Title == userConfig.GetText("change_default") && message.Error));
        }

        [Test]
        public async Task Save_BeforeConfigIsLoadedIsReported()
        {
            await using BunitContext context = CreateContext(Roles.Admin, new ComplianceApiConn(), new SimulatedGlobalConfig(), new MockMiddlewareClient(), out _);
            IRenderedComponent<SettingsCompliance> page = RenderPage(context);
            SetField(page.Instance, "configData", null);

            await page.InvokeAsync(() => InvokeTask(page.Instance, "Save"));

            Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                message => message.Exception is ArgumentException && message.Error));
        }

        [Test]
        public async Task DeleteAllViolations_ShowsSpinnerWhileRunningAndThenTheSuccessIcon()
        {
            ComplianceApiConn apiConn = new();
            await using BunitContext context = CreateContext(Roles.Admin, apiConn, new SimulatedGlobalConfig(), new MockMiddlewareClient(), out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsCompliance> page = RenderPage(context);
            IElement deleteButton = FindButton(page, userConfig.GetText("delete"));

            Task click = deleteButton.ClickAsync(new MouseEventArgs());

            page.WaitForAssertion(() => Assert.That(FindButton(page, userConfig.GetText("delete")).HasAttribute("disabled"), Is.True));
            Assert.That(page.FindComponents<Loading>(), Has.Count.EqualTo(1));
            await click;
            page.WaitForAssertion(() => Assert.That(FindButton(page, userConfig.GetText("delete")).HasAttribute("disabled"), Is.False));
            Assert.Multiple(() =>
            {
                Assert.That(apiConn.DeleteCalls, Is.EqualTo(1));
                Assert.That(page.FindAll(".text-success"), Has.Count.EqualTo(1));
                Assert.That(page.FindComponents<Loading>(), Is.Empty);
            });
        }

        [Test]
        [NonParallelizable] // the log is captured by redirecting the process global console output
        public async Task DeleteAllViolations_IsAuditedWithTheUser()
        {
            ComplianceApiConn apiConn = new();
            await using BunitContext context = CreateContext(Roles.Admin, apiConn, new SimulatedGlobalConfig(), new MockMiddlewareClient(), out SimulatedUserConfig userConfig);
            userConfig.User.Name = "admin1";
            userConfig.User.Dn = "uid=admin1,dc=fworch";
            IRenderedComponent<SettingsCompliance> page = RenderPage(context);

            string log = await ConsoleOutput.CaptureAsync(() => page.InvokeAsync(() => InvokeTask(page.Instance, "DeleteAllViolations")));

            Assert.That(log, Does.Contain("Deleted all compliance violations (3 rows) by User: admin1 (DN: uid=admin1,dc=fworch)"));
        }

        [Test]
        public async Task DeleteAllViolations_FailureShowsCrossAndMessage()
        {
            ComplianceApiConn apiConn = new() { ThrowOnDelete = true };
            await using BunitContext context = CreateContext(Roles.Admin, apiConn, new SimulatedGlobalConfig(), new MockMiddlewareClient(), out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsCompliance> page = RenderPage(context);

            await page.InvokeAsync(() => FindButton(page, userConfig.GetText("delete")).Click());

            page.WaitForAssertion(() => Assert.That(page.Find(".alert-danger").TextContent.Trim(), Is.EqualTo("violation deletion failed")));
            Assert.That(page.FindAll(".text-danger"), Has.Count.EqualTo(1));
        }

        [Test]
        public async Task RunComplianceCheck_RunningJobShowsSpinnerAndDisposeStopsPolling()
        {
            MockMiddlewareClient middlewareClient = new()
            {
                StartComplianceCheckResponse = CreateStartResponse("job-7"),
                ComplianceCheckStatusResponse = CreateStatusResponse(ComplianceCheckExecutionStatus.Running)
            };
            await using BunitContext context = CreateContext(Roles.Admin, new ComplianceApiConn(), new SimulatedGlobalConfig(), middlewareClient, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsCompliance> page = RenderPage(context);

            await page.InvokeAsync(() => InvokeTask(page.Instance, "RunComplianceCheck"));
            // a second start replaces the polling of the first one
            await page.InvokeAsync(() => InvokeTask(page.Instance, "RunComplianceCheck"));
            page.Render();

            Assert.Multiple(() =>
            {
                Assert.That(middlewareClient.StartComplianceCheckCallCount, Is.EqualTo(2));
                Assert.That(middlewareClient.ComplianceCheckStatusCallCount, Is.EqualTo(2));
                Assert.That(FindButton(page, userConfig.GetText("H5850")).HasAttribute("disabled"), Is.True);
                Assert.That(page.FindComponents<Loading>(), Has.Count.EqualTo(1));
                Assert.That(GetField(page.Instance, "compliancePollingCts"), Is.Not.Null);
                Assert.That(messages, Is.Empty);
            });

            page.Instance.Dispose();

            Assert.Multiple(() =>
            {
                Assert.That(GetField(page.Instance, "compliancePollingCts"), Is.Null);
                Assert.That(GetField(page.Instance, "compliancePollingTimer"), Is.Null);
            });
        }

        [Test]
        public async Task RunComplianceCheck_JobFinishedAtFirstRefreshShowsSuccessWithoutPolling()
        {
            MockMiddlewareClient middlewareClient = new()
            {
                StartComplianceCheckResponse = CreateStartResponse("job-11"),
                ComplianceCheckStatusResponse = CreateStatusResponse(ComplianceCheckExecutionStatus.Succeeded)
            };
            await using BunitContext context = CreateContext(Roles.Admin, new ComplianceApiConn(), new SimulatedGlobalConfig(), middlewareClient, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsCompliance> page = RenderPage(context);

            await page.InvokeAsync(() => FindButton(page, userConfig.GetText("H5850")).Click());

            page.WaitForAssertion(() => Assert.That(page.FindAll(".text-success"), Has.Count.EqualTo(1)));
            Assert.Multiple(() =>
            {
                Assert.That(((ComplianceCheckJobStatus)GetField(page.Instance, "complianceCheckStatus")!).Status, Is.EqualTo(ComplianceCheckExecutionStatus.Succeeded));
                Assert.That(FindButton(page, userConfig.GetText("H5850")).HasAttribute("disabled"), Is.False);
                Assert.That(page.FindAll(".alert-danger"), Is.Empty);
                Assert.That(GetField(page.Instance, "compliancePollingCts"), Is.Null);
                Assert.That(GetField(page.Instance, "compliancePollingTimer"), Is.Null);
                Assert.That(messages, Is.Empty);
            });
        }

        [Test]
        public async Task RunComplianceCheck_StatusUnreadableAtFirstRefreshShowsFailureReasonAndEnablesRun()
        {
            MockMiddlewareClient middlewareClient = new()
            {
                StartComplianceCheckResponse = CreateStartResponse("job-12"),
                ComplianceCheckStatusResponse = new RestResponse<ComplianceCheckJobStatus>(new RestRequest())
                {
                    StatusCode = HttpStatusCode.BadRequest,
                    ErrorMessage = "status unavailable",
                    ResponseStatus = ResponseStatus.Completed,
                    IsSuccessStatusCode = false
                }
            };
            await using BunitContext context = CreateContext(Roles.Admin, new ComplianceApiConn(), new SimulatedGlobalConfig(), middlewareClient, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsCompliance> page = RenderPage(context);

            await page.InvokeAsync(() => InvokeTask(page.Instance, "RunComplianceCheck"));
            page.Render();

            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Exception!.Message, Is.EqualTo("status unavailable"));
                Assert.That(GetField(page.Instance, "complianceCheckRunning"), Is.False);
                Assert.That(GetField(page.Instance, "compliancePollingCts"), Is.Null);
                Assert.That(((ComplianceCheckJobStatus)GetField(page.Instance, "complianceCheckStatus")!).Status, Is.EqualTo(ComplianceCheckExecutionStatus.Failed));
                Assert.That(page.Find(".alert-danger").TextContent.Trim(), Is.EqualTo("status unavailable"));
                Assert.That(FindButton(page, userConfig.GetText("H5850")).HasAttribute("disabled"), Is.False);
            });
        }

        [Test]
        public async Task RunComplianceCheck_StartFailureShowsCrossAndMessage()
        {
            MockMiddlewareClient middlewareClient = new() { StartComplianceCheckException = new InvalidOperationException("middleware unavailable") };
            await using BunitContext context = CreateContext(Roles.Admin, new ComplianceApiConn(), new SimulatedGlobalConfig(), middlewareClient, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsCompliance> page = RenderPage(context);

            await page.InvokeAsync(() => FindButton(page, userConfig.GetText("H5850")).Click());

            page.WaitForAssertion(() => Assert.That(page.Find(".alert-danger").TextContent.Trim(), Is.EqualTo("middleware unavailable")));
            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Title == userConfig.GetText("H5849") && message.Message == "middleware unavailable" && message.Error));
                Assert.That(GetField(page.Instance, "complianceCheckRunning"), Is.False);
                Assert.That(FindButton(page, userConfig.GetText("H5850")).HasAttribute("disabled"), Is.False);
            });
        }

        [Test]
        public async Task RunComplianceCheck_StartAnsweredAfterDisposeStartsNoPolling()
        {
            MockMiddlewareClient middlewareClient = new()
            {
                StartComplianceCheckResponse = CreateStartResponse("job-14"),
                ComplianceCheckStatusResponse = CreateStatusResponse(ComplianceCheckExecutionStatus.Running)
            };
            await using BunitContext context = CreateContext(Roles.Admin, new ComplianceApiConn(), new SimulatedGlobalConfig(), middlewareClient, out _);
            IRenderedComponent<SettingsCompliance> page = RenderPage(context);

            // the page is left while the start request is running, then the start answers with a job id
            page.Instance.Dispose();
            await page.InvokeAsync(() => InvokeTask(page.Instance, "RunComplianceCheck"));

            Assert.Multiple(() =>
            {
                Assert.That(middlewareClient.ComplianceCheckStatusCallCount, Is.Zero);
                Assert.That(GetField(page.Instance, "compliancePollingCts"), Is.Null);
                Assert.That(GetField(page.Instance, "compliancePollingTimer"), Is.Null);
            });
        }

        [Test]
        public async Task RunComplianceCheck_StatusErrorAtFirstRefreshEndsTheRunAndStopsPolling()
        {
            MockMiddlewareClient middlewareClient = new()
            {
                StartComplianceCheckResponse = CreateStartResponse("job-13"),
                ComplianceCheckStatusException = new InvalidOperationException("status lost")
            };
            await using BunitContext context = CreateContext(Roles.Admin, new ComplianceApiConn(), new SimulatedGlobalConfig(), middlewareClient, out _);
            IRenderedComponent<SettingsCompliance> page = RenderPage(context);

            await page.InvokeAsync(() => InvokeTask(page.Instance, "RunComplianceCheck"));

            Assert.Multiple(() =>
            {
                Assert.That(messages.Select(message => message.Message), Is.EqualTo(new List<string> { "status lost" }));
                Assert.That(GetField(page.Instance, "complianceCheckRunning"), Is.False);
                Assert.That(GetField(page.Instance, "compliancePollingCts"), Is.Null);
                Assert.That(GetField(page.Instance, "compliancePollingTimer"), Is.Null);
                Assert.That(((ComplianceCheckJobStatus)GetField(page.Instance, "complianceCheckStatus")!).Status, Is.EqualTo(ComplianceCheckExecutionStatus.Failed));
            });
        }

        [Test]
        public async Task Render_MissingPolicyListShowsNoPolicies()
        {
            await using BunitContext context = CreateContext(Roles.Admin, new ComplianceApiConn { ReturnNullPolicies = true }, new SimulatedGlobalConfig { ComplianceCheckPolicyId = 5 }, new MockMiddlewareClient(), out _);

            IRenderedComponent<SettingsCompliance> page = RenderPage(context);

            IRenderedComponent<Dropdown<CompliancePolicy>> dropdown = page.FindComponent<Dropdown<CompliancePolicy>>();
            Assert.Multiple(() =>
            {
                Assert.That(dropdown.Instance.Elements, Is.Empty);
                Assert.That(dropdown.Instance.SelectedElement, Is.Null);
            });
        }

        [TestCase(null, "Accepted", "Accepted")]
        [TestCase(null, null, "Compliance check start failed.")]
        public async Task RunComplianceCheck_StartWithoutJobIdReportsTheBestAvailableReason(string? errorMessage, string? statusDescription, string expectedReason)
        {
            MockMiddlewareClient middlewareClient = new()
            {
                StartComplianceCheckResponse = new RestResponse<ComplianceCheckStartResult>(new RestRequest())
                {
                    StatusCode = HttpStatusCode.OK,
                    ErrorMessage = errorMessage,
                    StatusDescription = statusDescription,
                    Content = "no job",
                    ResponseStatus = ResponseStatus.Completed,
                    IsSuccessStatusCode = true
                }
            };
            await using BunitContext context = CreateContext(Roles.Admin, new ComplianceApiConn(), new SimulatedGlobalConfig(), middlewareClient, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsCompliance> page = RenderPage(context);

            await page.InvokeAsync(() => InvokeTask(page.Instance, "RunComplianceCheck"));

            Assert.Multiple(() =>
            {
                Assert.That(middlewareClient.ComplianceCheckStatusCallCount, Is.Zero);
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Exception!.Message == expectedReason && message.Title == userConfig.GetText("H5849") && message.Message == "no job" && message.Error));
                Assert.That(GetField(page.Instance, "complianceCheckRunning"), Is.False);
                ComplianceCheckJobStatus status = (ComplianceCheckJobStatus)GetField(page.Instance, "complianceCheckStatus")!;
                Assert.That(status.Status, Is.EqualTo(ComplianceCheckExecutionStatus.Failed));
                Assert.That(status.Message, Is.EqualTo(expectedReason));
            });
        }

        [TestCase(null, "Not Found", "Not Found")]
        [TestCase(null, null, "Compliance status fetch failed.")]
        public async Task RefreshComplianceStatus_MissingStatusReportsTheBestAvailableReason(string? errorMessage, string? statusDescription, string expectedReason)
        {
            MockMiddlewareClient middlewareClient = new()
            {
                ComplianceCheckStatusResponse = new RestResponse<ComplianceCheckJobStatus>(new RestRequest())
                {
                    StatusCode = HttpStatusCode.OK,
                    ErrorMessage = errorMessage,
                    StatusDescription = statusDescription,
                    ResponseStatus = ResponseStatus.Completed,
                    IsSuccessStatusCode = true
                }
            };
            await using BunitContext context = CreateContext(Roles.Admin, new ComplianceApiConn(), new SimulatedGlobalConfig(), middlewareClient, out _);
            IRenderedComponent<SettingsCompliance> page = RenderPage(context);
            SetField(page.Instance, "complianceCheckJobId", "job-10");
            SetField(page.Instance, "complianceCheckRunning", true);

            await page.InvokeAsync(() => InvokeTask(page.Instance, "RefreshComplianceStatus"));

            Assert.Multiple(() =>
            {
                Assert.That(GetField(page.Instance, "complianceCheckRunning"), Is.False);
                Assert.That(((ComplianceCheckJobStatus)GetField(page.Instance, "complianceCheckStatus")!).Message, Is.EqualTo(expectedReason));
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Exception!.Message == expectedReason && message.Message == "" && message.Error));
            });
        }

        [Test]
        public async Task PollComplianceStatus_TickRefreshesStatusAndShowsTheSuccessIcon()
        {
            MockMiddlewareClient middlewareClient = new() { ComplianceCheckStatusResponse = CreateStatusResponse(ComplianceCheckExecutionStatus.Succeeded) };
            await using BunitContext context = CreateContext(Roles.Admin, new ComplianceApiConn(), new SimulatedGlobalConfig(), middlewareClient, out _);
            IRenderedComponent<SettingsCompliance> page = RenderPage(context);
            SetField(page.Instance, "complianceCheckJobId", "job-8");
            SetField(page.Instance, "complianceCheckRunning", true);
            SetField(page.Instance, "compliancePollingTimer", new PeriodicTimer(TimeSpan.FromMilliseconds(20)));

            await Poll(page.Instance, CancellationToken.None);

            page.WaitForAssertion(() => Assert.That(page.FindAll(".text-success"), Has.Count.EqualTo(1)));
            Assert.Multiple(() =>
            {
                Assert.That(middlewareClient.ComplianceCheckStatusCallCount, Is.EqualTo(1));
                Assert.That(GetField(page.Instance, "compliancePollingTimer"), Is.Null);
                Assert.That(messages, Is.Empty);
            });
        }

        [Test]
        public async Task PollComplianceStatus_StatusErrorIsReported()
        {
            MockMiddlewareClient middlewareClient = new() { ComplianceCheckStatusException = new InvalidOperationException("status lost") };
            await using BunitContext context = CreateContext(Roles.Admin, new ComplianceApiConn(), new SimulatedGlobalConfig(), middlewareClient, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsCompliance> page = RenderPage(context);
            SetField(page.Instance, "complianceCheckJobId", "job-9");
            SetField(page.Instance, "complianceCheckRunning", true);
            SetField(page.Instance, "compliancePollingTimer", new PeriodicTimer(TimeSpan.FromMilliseconds(20)));

            await Poll(page.Instance, CancellationToken.None);

            page.WaitForAssertion(() => Assert.That(page.Find(".alert-danger").TextContent.Trim(), Is.EqualTo("status lost")));
            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Some.Matches<(Exception? Exception, string Title, string Message, bool Error)>(
                    message => message.Exception is InvalidOperationException && message.Title == userConfig.GetText("H5849") && message.Message == "status lost" && message.Error));
                Assert.That(GetField(page.Instance, "complianceCheckRunning"), Is.False);
                Assert.That(GetField(page.Instance, "compliancePollingTimer"), Is.Null);
                Assert.That(FindButton(page, userConfig.GetText("H5850")).HasAttribute("disabled"), Is.False);
            });
            page.Instance.Dispose();
        }

        [Test]
        public async Task PollComplianceStatus_TimedOutStatusRequestShowsFailureAndEnablesRun()
        {
            MockMiddlewareClient middlewareClient = new() { ComplianceCheckStatusException = new TaskCanceledException("status timed out") };
            await using BunitContext context = CreateContext(Roles.Admin, new ComplianceApiConn(), new SimulatedGlobalConfig(), middlewareClient, out SimulatedUserConfig userConfig);
            IRenderedComponent<SettingsCompliance> page = RenderPage(context);
            SetField(page.Instance, "complianceCheckJobId", "job-timeout");
            SetField(page.Instance, "complianceCheckRunning", true);
            SetField(page.Instance, "compliancePollingTimer", new PeriodicTimer(TimeSpan.FromMilliseconds(20)));

            await Poll(page.Instance, CancellationToken.None);

            page.WaitForAssertion(() => Assert.That(page.Find(".alert-danger").TextContent.Trim(), Is.EqualTo("status timed out")));
            Assert.Multiple(() =>
            {
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(GetField(page.Instance, "complianceCheckRunning"), Is.False);
                Assert.That(GetField(page.Instance, "compliancePollingTimer"), Is.Null);
                Assert.That(FindButton(page, userConfig.GetText("H5850")).HasAttribute("disabled"), Is.False);
            });
        }

        [Test]
        public async Task PollComplianceStatus_ErrorAfterPollingCancelledDoesNotReportFailure()
        {
            DelayedStatusMiddlewareClient middlewareClient = new();
            await using BunitContext context = CreateContext(Roles.Admin, new ComplianceApiConn(), new SimulatedGlobalConfig(), middlewareClient, out _);
            IRenderedComponent<SettingsCompliance> page = RenderPage(context);
            SetField(page.Instance, "complianceCheckJobId", "job-cancelled");
            SetField(page.Instance, "compliancePollingTimer", new PeriodicTimer(TimeSpan.FromMilliseconds(20)));
            using CancellationTokenSource pollingCts = new();
            Task polling = Poll(page.Instance, pollingCts.Token);

            try
            {
                await middlewareClient.StatusRequested.Task.WaitAsync(TimeSpan.FromSeconds(5));
                pollingCts.Cancel();
                page.Instance.Dispose();
                middlewareClient.ReleaseStatus.SetResult();
                await polling;

                Assert.That(messages, Is.Empty);
            }
            finally
            {
                pollingCts.Cancel();
                middlewareClient.ReleaseStatus.TrySetResult();
                page.Instance.Dispose();
            }
        }

        [Test]
        public async Task PollComplianceStatus_CancelledTokenStopsWithoutMessage()
        {
            MockMiddlewareClient middlewareClient = new();
            await using BunitContext context = CreateContext(Roles.Admin, new ComplianceApiConn(), new SimulatedGlobalConfig(), middlewareClient, out _);
            IRenderedComponent<SettingsCompliance> page = RenderPage(context);
            SetField(page.Instance, "compliancePollingTimer", new PeriodicTimer(TimeSpan.FromMilliseconds(20)));

            await Poll(page.Instance, new CancellationToken(true));

            Assert.Multiple(() =>
            {
                Assert.That(middlewareClient.ComplianceCheckStatusCallCount, Is.Zero);
                Assert.That(messages, Is.Empty);
            });
            page.Instance.Dispose();
        }

        [Test]
        public async Task PollComplianceStatus_WithoutTimerAndRefreshWithoutJobDoNothing()
        {
            MockMiddlewareClient middlewareClient = new();
            await using BunitContext context = CreateContext(Roles.Admin, new ComplianceApiConn(), new SimulatedGlobalConfig(), middlewareClient, out _);
            IRenderedComponent<SettingsCompliance> page = RenderPage(context);

            await Poll(page.Instance, CancellationToken.None);
            await page.InvokeAsync(() => InvokeTask(page.Instance, "RefreshComplianceStatus"));

            Assert.Multiple(() =>
            {
                Assert.That(middlewareClient.ComplianceCheckStatusCallCount, Is.Zero);
                Assert.That(messages, Is.Empty);
            });
        }

        private IRenderedComponent<SettingsCompliance> RenderPage(BunitContext context)
        {
            Action<Exception?, string, string, bool> displayMessage = (exception, title, message, error) => messages.Add((exception, title, message, error));
            Task<AuthenticationState> authState = context.Services.GetRequiredService<AuthenticationStateProvider>().GetAuthenticationStateAsync();
            return context.Render<SettingsCompliance>(parameters => parameters
                .AddCascadingValue(displayMessage)
                .AddCascadingValue(authState));
        }

        private static BunitContext CreateContext(string role, ApiConnection apiConn, GlobalConfig globalConfig, MiddlewareClient middlewareClient, out SimulatedUserConfig userConfig)
        {
            BunitContext context = new();
            // the fixed criteria editor has tests of its own
            context.ComponentFactories.AddStub<ComplianceFixCriteria>();
            userConfig = new SimulatedUserConfig { ModIconify = false };
            userConfig.User.Roles = [role];
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new MonitoringTestAuthStateProvider(role));
            context.Services.AddSingleton(apiConn);
            context.Services.AddSingleton(globalConfig);
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddSingleton(middlewareClient);
            context.Services.AddScoped<DomEventService>();
            return context;
        }

        private static IElement FindButton(IRenderedComponent<SettingsCompliance> page, string text)
        {
            // a running action puts a spinner with a hidden loading text in front of the caption
            return page.FindAll("button").Single(button => button.TextContent.Trim().EndsWith(text, StringComparison.Ordinal));
        }

        private static Task Poll(SettingsCompliance page, CancellationToken token)
        {
            return (Task)typeof(SettingsCompliance).GetMethod("PollComplianceStatus", kPrivate)!.Invoke(page, [token])!;
        }

        private static Task InvokeTask(SettingsCompliance page, string methodName)
        {
            return (Task)typeof(SettingsCompliance).GetMethod(methodName, kPrivate)!.Invoke(page, null)!;
        }

        private static object? GetField(SettingsCompliance page, string fieldName)
        {
            return typeof(SettingsCompliance).GetField(fieldName, kPrivate)!.GetValue(page);
        }

        private static void SetField(SettingsCompliance page, string fieldName, object? value)
        {
            typeof(SettingsCompliance).GetField(fieldName, kPrivate)!.SetValue(page, value);
        }

        private static RestResponse<ComplianceCheckStartResult> CreateStartResponse(string jobId)
        {
            return new RestResponse<ComplianceCheckStartResult>(new RestRequest())
            {
                StatusCode = HttpStatusCode.OK,
                Data = new ComplianceCheckStartResult { JobId = jobId },
                ResponseStatus = ResponseStatus.Completed,
                IsSuccessStatusCode = true
            };
        }

        private static RestResponse<ComplianceCheckJobStatus> CreateStatusResponse(ComplianceCheckExecutionStatus status)
        {
            return new RestResponse<ComplianceCheckJobStatus>(new RestRequest())
            {
                StatusCode = HttpStatusCode.OK,
                Data = new ComplianceCheckJobStatus { JobId = "job", Status = status },
                ResponseStatus = ResponseStatus.Completed,
                IsSuccessStatusCode = true
            };
        }

        private sealed class DelayedStatusMiddlewareClient : MockMiddlewareClient
        {
            public TaskCompletionSource StatusRequested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public TaskCompletionSource ReleaseStatus { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public override async Task<RestResponse<ComplianceCheckJobStatus>> GetComplianceCheckStatus(string jobId)
            {
                StatusRequested.SetResult();
                await ReleaseStatus.Task;
                throw new InvalidOperationException("late status error");
            }
        }

        /// <summary>
        /// API connection answering the policy list, the config write and the deletion of all violations.
        /// </summary>
        private sealed class ComplianceApiConn : SimulatedApiConnection
        {
            public int UpsertCalls { get; private set; }
            public int DeleteCalls { get; private set; }
            public bool ThrowOnUpsert { get; init; }
            public bool ThrowOnDelete { get; init; }
            public bool ReturnNullPolicies { get; init; }

            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if (query == ComplianceQueries.getPolicies)
                {
                    List<CompliancePolicy>? policies = ReturnNullPolicies ? null :
                    [
                        new() { Id = 5, Name = "Policy 5" },
                        new() { Id = 6, Name = "Policy 6" }
                    ];
                    return Task.FromResult((QueryResponseType)(object)policies!);
                }
                if (query == ConfigQueries.upsertConfigItems)
                {
                    if (ThrowOnUpsert)
                    {
                        throw new InvalidOperationException("config write failed");
                    }
                    UpsertCalls++;
                    return Task.FromResult(default(QueryResponseType)!);
                }
                if (query == ComplianceQueries.deleteAllViolations)
                {
                    if (ThrowOnDelete)
                    {
                        throw new InvalidOperationException("violation deletion failed");
                    }
                    DeleteCalls++;
                    return Task.FromResult((QueryResponseType)(object)new DeleteAllViolationsResult { AffectedRows = 3 });
                }
                throw new NotImplementedException($"Unhandled query {query}");
            }
        }
    }
}
