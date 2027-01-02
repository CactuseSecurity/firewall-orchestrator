using System.Net;
using AngleSharp.Dom;
using Bunit;
using Bunit.TestDoubles;
using FWO.Api.Client;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Middleware;
using FWO.ExternalSystems.FirewallWrite;
using FWO.Middleware.Client;
using FWO.Ui.Pages.Settings;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using RestSharp;

namespace FWO.Test
{
    /// <summary>
    /// Guards the danger zone of a test management: it is only shown to admins at managements with the setting, the preview
    /// lists the objects page by page, and the removal is only possible after the name of the management was typed and
    /// sends exactly the previewed ids.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class UiTestManagementResetZoneTest
    {
        private static readonly TimeSpan kRenderTimeout = TimeSpan.FromSeconds(10);
        private const string kName = "Lab PCE";

        private static readonly Management kManagement = new()
        {
            Id = 1,
            Name = kName,
            ConfigPath = "1",
            DeviceType = new DeviceType { Id = FirewallVendors.kIllumioManagement, Name = "Illumio" }
        };

        /// <summary>Answers the preview with pages of the given objects and records the removals.</summary>
        private sealed class ResetMiddlewareClient(List<TestResetObject> objects) : MiddlewareClient("http://localhost/")
        {
            public List<TestManagementResetPreviewParameters> Previews { get; } = [];
            public List<TestManagementResetExecuteParameters> Executions { get; } = [];
            public HttpStatusCode Status { get; init; } = HttpStatusCode.OK;

            /// <summary>The status of the removals, if it differs from that of the previews.</summary>
            public HttpStatusCode? ExecuteStatus { get; init; }

            /// <summary>Starts each later page one object early, as if an object was added before it between two reads.</summary>
            public bool ShiftLaterPages { get; init; }

            public override Task<RestResponse<List<TestResetObject>>> PreviewTestManagementReset(TestManagementResetPreviewParameters parameters)
            {
                Previews.Add(parameters);
                int offset = parameters.Options.Offset;
                int limit = parameters.Options.Limit;
                int start = ShiftLaterPages && offset > 0 ? offset - 1 : offset;
                List<TestResetObject> page = [.. objects.Skip(start).Take(limit)];
                RestResponse<List<TestResetObject>> response = Answer<List<TestResetObject>>(page, Status);
                response.Headers = [new HeaderParameter("X-Has-More", start + limit < objects.Count ? "true" : "false")];
                return Task.FromResult(response);
            }

            public override Task<RestResponse<TestManagementResetResult>> ExecuteTestManagementReset(TestManagementResetExecuteParameters parameters)
            {
                Executions.Add(parameters);
                List<TestResetObject> deleted = [.. objects.Where(item => parameters.ObjectIds.Contains(item.Id)).Skip(1)];
                List<TestResetFailure> failed = [new(objects[0], "in use")];
                return Task.FromResult(Answer(new TestManagementResetResult(false, deleted, failed, 0, "done"), ExecuteStatus ?? Status));
            }

            private static RestResponse<T> Answer<T>(T data, HttpStatusCode status)
            {
                bool ok = status == HttpStatusCode.OK;
                return new RestResponse<T>(new RestRequest())
                {
                    Data = ok ? data : default,
                    StatusCode = status,
                    ResponseStatus = ResponseStatus.Completed,
                    IsSuccessStatusCode = ok
                };
            }
        }

        private static List<TestResetObject> Objects(int count) =>
            [.. Enumerable.Range(0, count).Select(index => new TestResetObject(TestResetObjectKinds.kRule, $"/rules/{index}", $"FWOC{index}", "App1"))];

        private static InMemoryDeviceSpecificSettingsApiConnection Api(bool resetAllowed)
        {
            InMemoryDeviceSpecificSettingsApiConnection api = new();
            api.Managements.Add(kManagement);
            api.AddNode(1, DeviceSpecificScopeType.Global, "global");
            api.AddNode(2, DeviceSpecificScopeType.DeviceType, FirewallVendors.kIllumioManagement.ToString(), 1);
            api.AddNode(3, DeviceSpecificScopeType.Management, kManagement.Id.ToString(), 2);
            api.SetValue(3, DeviceSpecificSettingKeys.TestManagementResetAllowed, resetAllowed);
            return api;
        }

        private static IRenderedComponent<TestManagementResetZone> Render(BunitContext context, ApiConnection api, MiddlewareClient middlewareClient,
            List<(string Title, bool Error)> messages, string role = Roles.Admin, List<string>? details = null)
        {
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            SimulatedUserConfig userConfig = new();
            userConfig.User.Roles = [role];
            BunitAuthorizationContext authorization = context.AddAuthorization();
            authorization.SetAuthorized("current");
            authorization.SetRoles(role);
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddSingleton(api);
            context.Services.AddSingleton(middlewareClient);
            context.Services.AddLocalization();
            Action<Exception?, string, string, bool> displayMessage = (_, title, text, error) =>
            {
                details?.Add(text);
                messages.Add((title, error));
            };
            return context.Render<CascadingValue<Action<Exception?, string, string, bool>>>(parameters => parameters
                .Add(parameter => parameter.Value, displayMessage)
                .AddChildContent<TestManagementResetZone>(zone => zone.Add(parameter => parameter.Management, kManagement)))
                .FindComponent<TestManagementResetZone>();
        }

        /// <summary>The buttons are shown as icons in the simulated user config.</summary>
        private static IElement Button(IRenderedComponent<TestManagementResetZone> component, string icon) =>
            component.FindAll("button").Single(button => button.InnerHtml.Contains($"class=\"{icon}\"", StringComparison.Ordinal));

        [TestCase(false, Roles.Admin)]
        [TestCase(true, Roles.Modeller)]
        [TestCase(true, Roles.Auditor)]
        public void Zone_IsOnlyShownToAdminsAtManagementsWithTheSetting(bool resetAllowed, string role)
        {
            using BunitContext context = new();
            IRenderedComponent<TestManagementResetZone> component = Render(context, Api(resetAllowed), new ResetMiddlewareClient(Objects(1)), [], role);

            Assert.That(component.FindAll("[data-testid='test-management-reset']"), Is.Empty);
        }

        [Test]
        public void Preview_ReadsAllPagesAndRemovalNeedsTheName()
        {
            using BunitContext context = new();
            ResetMiddlewareClient middleware = new(Objects(TestManagementResetLimits.kMaxPreviewLimit + 1));
            List<(string Title, bool Error)> messages = [];
            IRenderedComponent<TestManagementResetZone> component = Render(context, Api(true), middleware, messages);
            component.WaitForElement("[data-testid='test-management-reset']", kRenderTimeout);

            Button(component, Icons.Display).Click();
            component.WaitForAssertion(() => Assert.That(component.FindAll("#resetConfirmName"), Has.Count.EqualTo(1)), kRenderTimeout);
            bool disabledBefore = Button(component, Icons.Delete).HasAttribute("disabled");
            component.Find("#resetConfirmName").Input("lab pce");
            bool disabledWithWrongName = Button(component, Icons.Delete).HasAttribute("disabled");
            component.Find("#resetConfirmName").Input(kName);
            Button(component, Icons.Delete).Click();
            component.WaitForAssertion(() => Assert.That(middleware.Executions, Has.Count.EqualTo(1)), kRenderTimeout);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(middleware.Previews.Select(preview => preview.Options.Offset), Is.EqualTo((List<int>)[0, TestManagementResetLimits.kMaxPreviewLimit]));
                Assert.That((disabledBefore, disabledWithWrongName), Is.EqualTo((true, true)));
                Assert.That(middleware.Executions[0].ConfirmName, Is.EqualTo(kName));
                Assert.That(middleware.Executions[0].ObjectIds, Is.EqualTo(Objects(TestManagementResetLimits.kMaxPreviewLimit + 1).Select(item => item.Id).ToList()));
                Assert.That(messages, Is.EqualTo((List<(string, bool)>)[("reset_execute", true)]));
                Assert.That(component.FindAll("#resetConfirmName"), Is.Empty, "the preview is gone after the removal");
                Assert.That(component.Markup, Does.Contain("in use"), "the failures are listed");
            }
        }

        [Test]
        public void ObjectRepeatedOnTheNextPage_IsListedAndSentOnce()
        {
            using BunitContext context = new();
            List<TestResetObject> objects = Objects(TestManagementResetLimits.kMaxPreviewLimit + 1);
            ResetMiddlewareClient middleware = new(objects) { ShiftLaterPages = true };
            IRenderedComponent<TestManagementResetZone> component = Render(context, Api(true), middleware, []);
            component.WaitForElement("[data-testid='test-management-reset']", kRenderTimeout);

            Button(component, Icons.Display).Click();
            component.WaitForAssertion(() => Assert.That(component.FindAll("#resetConfirmName"), Has.Count.EqualTo(1)), kRenderTimeout);
            component.Find("#resetConfirmName").Input(kName);
            Button(component, Icons.Delete).Click();
            component.WaitForAssertion(() => Assert.That(middleware.Executions, Has.Count.EqualTo(1)), kRenderTimeout);

            Assert.That(middleware.Executions[0].ObjectIds, Is.EqualTo(objects.Select(item => item.Id).ToList()));
        }

        [Test]
        public void ChangingTheLabelOption_ClearsThePreviewAndIsSent()
        {
            using BunitContext context = new();
            ResetMiddlewareClient middleware = new(Objects(2));
            IRenderedComponent<TestManagementResetZone> component = Render(context, Api(true), middleware, []);
            component.WaitForElement("[data-testid='test-management-reset']", kRenderTimeout);
            Button(component, Icons.Display).Click();
            component.WaitForAssertion(() => Assert.That(component.FindAll("#resetConfirmName"), Has.Count.EqualTo(1)), kRenderTimeout);

            component.Find("#resetRemoveAppLabels").Change(true);
            bool previewGone = component.FindAll("#resetConfirmName").Count == 0;
            Button(component, Icons.Display).Click();
            component.WaitForAssertion(() => Assert.That(middleware.Previews, Has.Count.EqualTo(2)), kRenderTimeout);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(previewGone, Is.True);
                Assert.That(middleware.Previews.Select(preview => preview.Options.RemoveAppLabels), Is.EqualTo((List<bool>)[false, true]));
            }
        }

        [Test]
        public void FailedPreview_IsReported()
        {
            using BunitContext context = new();
            List<(string Title, bool Error)> messages = [];
            IRenderedComponent<TestManagementResetZone> component = Render(context, Api(true),
                new ResetMiddlewareClient(Objects(1)) { Status = HttpStatusCode.BadGateway }, messages);
            component.WaitForElement("[data-testid='test-management-reset']", kRenderTimeout);

            Button(component, Icons.Display).Click();
            component.WaitForAssertion(() => Assert.That(messages, Is.EqualTo((List<(string, bool)>)[("E5135", true)])), kRenderTimeout);

            Assert.That(component.FindAll("#resetConfirmName"), Is.Empty);
        }

        /// <summary>While another removal runs on the management, the message says so; other failures show their status.</summary>
        [TestCase(HttpStatusCode.Conflict, "E5136")]
        [TestCase(HttpStatusCode.BadGateway, "502 ")]
        public void FailedRemoval_IsReportedAndKeepsThePreview(HttpStatusCode status, string detail)
        {
            using BunitContext context = new();
            List<(string Title, bool Error)> messages = [];
            List<string> details = [];
            IRenderedComponent<TestManagementResetZone> component = Render(context, Api(true),
                new ResetMiddlewareClient(Objects(2)) { ExecuteStatus = status }, messages, details: details);
            component.WaitForElement("[data-testid='test-management-reset']", kRenderTimeout);
            Button(component, Icons.Display).Click();
            component.WaitForAssertion(() => Assert.That(component.FindAll("#resetConfirmName"), Has.Count.EqualTo(1)), kRenderTimeout);
            component.Find("#resetConfirmName").Input(kName);

            Button(component, Icons.Delete).Click();
            component.WaitForAssertion(() => Assert.That(messages, Is.EqualTo((List<(string, bool)>)[("E5135", true)])), kRenderTimeout);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(details, Is.EqualTo((List<string>)[detail]));
                Assert.That(component.FindAll("#resetConfirmName"), Has.Count.EqualTo(1));
            }
        }
    }
}
