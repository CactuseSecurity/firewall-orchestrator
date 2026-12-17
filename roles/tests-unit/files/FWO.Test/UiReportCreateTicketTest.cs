using AngleSharp.Dom;
using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Report;
using FWO.Data.Workflow;
using FWO.Middleware.Client;
using FWO.Ui.Pages.Reporting;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    internal class UiReportCreateTicketTest
    {
        // gateways and rulebases have separate id sequences; the ticket test harness knows gateway 5 as "FW1"
        private const int kGatewayId = 5;
        private const string kGatewayName = "FW1";
        private const int kSecondGatewayId = 6;
        private const int kRulebaseId = 21;
        private const int kUnlinkedRulebaseId = 22;

        private readonly List<bool> displayChanges = [];

        private static BunitContext CreateContext(ApiConnection? apiConnection = null, params string[] roles)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddAuthorizationCore();
            context.Services.AddLocalization();
            context.Services.AddScoped<DomEventService>();
            context.Services.AddSingleton<IAuthorizationService, AllowAllAuthorizationService>();
            context.Services.AddSingleton<AuthenticationStateProvider>(new MonitoringTestAuthStateProvider(roles));
            context.Services.AddSingleton(apiConnection ?? new SimulatedApiConnection());
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig { User = { Roles = [.. roles] } });
            context.Services.AddSingleton(new MiddlewareClient("http://localhost/"));
            return context;
        }

        /// <summary>
        /// Report data with one management whose gateways are linked to the shared rulebase. A second rulebase is
        /// part of the management, but no gateway uses it.
        /// </summary>
        private static List<ManagementReport> Managements(params int[] gatewayIds)
        {
            return
            [
                new ManagementReport
                {
                    Id = 1,
                    Rulebases = [new RulebaseReport { Id = kRulebaseId }, new RulebaseReport { Id = kUnlinkedRulebaseId }],
                    Devices = [.. gatewayIds.Select(gatewayId => new DeviceReport
                    {
                        Id = gatewayId,
                        Name = $"gateway {gatewayId}",
                        RulebaseLinks = [new RulebaseLink { GatewayId = gatewayId, NextRulebaseId = kRulebaseId, IsInitial = true }]
                    })]
                }
            ];
        }

        private IRenderedComponent<ReportCreateTicket> Render(BunitContext context, bool display, List<Rule> selectedRules, List<ManagementReport>? managements = null)
        {
            IRenderedComponent<CascadingAuthenticationState> wrapper = context.Render<CascadingAuthenticationState>(parameters => parameters
                .AddChildContent<ReportCreateTicket>(dialog => dialog
                    .Add(p => p.Display, display)
                    .Add(p => p.DisplayChanged, (bool shown) => displayChanges.Add(shown))
                    .Add(p => p.SelectedRules, selectedRules)
                    .Add(p => p.Managements, managements ?? Managements(kGatewayId))));
            return wrapper.FindComponent<ReportCreateTicket>();
        }

        private static IElement CreateButton(IRenderedComponent<ReportCreateTicket> component)
        {
            return component.FindComponent<PopUp>().FindAll("button.btn-danger").Single();
        }

        private static Rule BuildRule(long id, string? uid, int rulebaseId = kRulebaseId, string? name = null)
        {
            return new Rule { Id = id, RulebaseId = rulebaseId, Uid = uid, Name = name };
        }

        /// <summary>
        /// The title and the request tasks of every ticket written through the harness.
        /// </summary>
        private static List<(string Title, WfTicketWriter Tasks)> CreatedTickets(TicketCreatorTest.TicketCreatorTestApiConn apiConnection)
        {
            return [.. apiConnection.Queries
                .Select((query, index) => (query, variables: apiConnection.Variables[index]))
                .Where(entry => entry.query == RequestQueries.newTicket)
                .Select(entry => ((string)ReadVariable(entry.variables!, "title")!, (WfTicketWriter)ReadVariable(entry.variables!, "requestTasks")!))];
        }

        /// <summary>
        /// Reads a query variable, whether the variables were passed as dictionary or as anonymous object.
        /// </summary>
        private static object? ReadVariable(object variables, string name)
        {
            return variables is IDictionary<string, object?> dictionary
                ? dictionary[name]
                : variables.GetType().GetProperty(name)?.GetValue(variables);
        }

        private static List<int?> ElementDeviceIds(WfTicketWriter ticket)
        {
            return [.. ticket.Tasks.SelectMany(task => task.Elements.WfElementList).Select(element => element.DeviceId)];
        }

        [Test]
        public async Task AHiddenDialogShowsNothing()
        {
            await using BunitContext context = CreateContext(roles: Roles.Requester);

            IRenderedComponent<ReportCreateTicket> component = Render(context, display: false, [BuildRule(1, "uid-1")]);

            Assert.That(component.FindComponent<PopUp>().Instance.Show, Is.False);
            Assert.That(component.Instance.Message, Is.Empty);
        }

        [Test]
        public async Task TheDialogListsTheRulesToDeleteWithTheirUidOrNameOrId()
        {
            await using BunitContext context = CreateContext(roles: Roles.Requester);
            UserConfig userConfig = context.Services.GetRequiredService<UserConfig>();
            List<Rule> rules = [BuildRule(1, "uid-1"), BuildRule(2, null, name: "named rule"), BuildRule(3, null)];

            IRenderedComponent<ReportCreateTicket> component = Render(context, display: true, rules);

            Assert.That(component.Instance.MessageHeader, Is.EqualTo(userConfig.GetText("rules_to_delete") + ":"));
            Assert.That(component.Instance.Message, Is.EqualTo("uid-1<br>named rule<br>3"));
            Assert.That(component.Find("p").TextContent, Is.EqualTo(component.Instance.MessageHeader));
            Assert.That(component.FindAll("div.alert-warning"), Is.Empty);
        }

        [Test]
        public async Task ARuleOfASharedRulebaseIsListedOnce()
        {
            await using BunitContext context = CreateContext(roles: Roles.Requester);

            IRenderedComponent<ReportCreateTicket> component = Render(context, display: true, [BuildRule(1, "uid-1")], Managements(kGatewayId, kSecondGatewayId));

            Assert.That(component.Instance.Message, Is.EqualTo("uid-1"));
        }

        [Test]
        public async Task RulesActiveOnNoGatewayOfTheReportArePointedOut()
        {
            await using BunitContext context = CreateContext(roles: Roles.Requester);
            UserConfig userConfig = context.Services.GetRequiredService<UserConfig>();

            IRenderedComponent<ReportCreateTicket> component = Render(context, display: true,
                [BuildRule(1, "uid-1"), BuildRule(2, "uid-2", kUnlinkedRulebaseId)]);

            Assert.That(component.Instance.Message, Is.EqualTo("uid-1"));
            Assert.That(component.Find("div.alert-warning").TextContent, Is.EqualTo(userConfig.GetText("E4005") + "uid-2"));
        }

        [Test]
        public async Task RuleUidsAreEncodedBeforeTheyAreShownAsMarkup()
        {
            await using BunitContext context = CreateContext(roles: Roles.Requester);

            IRenderedComponent<ReportCreateTicket> component = Render(context, display: true, [BuildRule(1, "<b onclick=\"x\">uid</b>")]);

            Assert.That(component.FindAll("b"), Is.Empty);
            Assert.That(component.FindAll("p")[1].TextContent, Is.EqualTo("<b onclick=\"x\">uid</b>"));
        }

        [Test]
        public async Task OpeningTheDialogAgainClearsTheReason()
        {
            await using BunitContext context = CreateContext(roles: Roles.Requester);
            IRenderedComponent<ReportCreateTicket> component = Render(context, display: true, [BuildRule(1, "uid-1")]);
            component.Find("textarea").Change("old reason");

            component.Render(parameters => parameters.Add(p => p.Display, true));

            Assert.That(component.Find("textarea").GetAttribute("value"), Is.Empty);
        }

        [Test]
        public async Task CancellingClosesTheDialog()
        {
            await using BunitContext context = CreateContext(roles: Roles.Requester);
            IRenderedComponent<ReportCreateTicket> component = Render(context, display: true, [BuildRule(1, "uid-1")]);

            component.FindComponent<PopUp>().Find("button.btn-secondary").Click();

            Assert.That(displayChanges, Is.EqualTo((List<bool>)[false]));
            Assert.That(component.Instance.Display, Is.False);
        }

        [TestCase(Roles.Requester, false)]
        [TestCase(Roles.Admin, false)]
        [TestCase(Roles.Auditor, true)]
        public async Task OnlyRequestersAndAdminsMayCreateTheTicket(string role, bool disabled)
        {
            await using BunitContext context = CreateContext(roles: role);

            IRenderedComponent<ReportCreateTicket> component = Render(context, display: true, [BuildRule(1, "uid-1")]);

            Assert.That(CreateButton(component).HasAttribute("disabled"), Is.EqualTo(disabled));
        }

        [Test]
        public async Task TheDeleteTicketTargetsTheGatewayOfTheRuleNotItsRulebase()
        {
            TicketCreatorTest.TicketCreatorTestApiConn apiConnection = new();
            await using BunitContext context = CreateContext(apiConnection, Roles.Requester);
            IRenderedComponent<ReportCreateTicket> component = Render(context, display: true, [BuildRule(1, "uid-1"), BuildRule(2, "uid-2")]);

            CreateButton(component).Click();

            component.WaitForState(() => displayChanges.Count > 0);
            (string title, WfTicketWriter tasks) = CreatedTickets(apiConnection).Single();
            Assert.That(title, Does.EndWith(kGatewayName));
            Assert.That(ElementDeviceIds(tasks), Is.EqualTo(new List<int?> { kGatewayId, kGatewayId }));
            Assert.That(tasks.Tasks.SelectMany(task => task.Elements.WfElementList).Select(element => element.RuleUid), Is.EqualTo((List<string?>)["uid-1", "uid-2"]));
            Assert.That(displayChanges, Is.EqualTo((List<bool>)[false]));
        }

        [Test]
        public async Task ARuleOfASharedRulebaseGetsADeleteTicketPerGateway()
        {
            TicketCreatorTest.TicketCreatorTestApiConn apiConnection = new();
            await using BunitContext context = CreateContext(apiConnection, Roles.Requester);
            IRenderedComponent<ReportCreateTicket> component = Render(context, display: true, [BuildRule(1, "uid-1")], Managements(kGatewayId, kSecondGatewayId));

            CreateButton(component).Click();

            component.WaitForState(() => displayChanges.Count > 0);
            Assert.That(CreatedTickets(apiConnection).Select(ticket => ElementDeviceIds(ticket.Tasks).Single()),
                Is.EqualTo(new List<int?> { kGatewayId, kSecondGatewayId }));
        }

        /// <summary>
        /// The ticket harness with gateway 5 and the second gateway of one management, the second ignored in workflows.
        /// </summary>
        private static TicketCreatorTest.TicketCreatorTestApiConn ApiIgnoringSecondGateway()
        {
            InMemoryDeviceSpecificSettingsApiConnection settings = new();
            Management management = IgnoreInWorkflowsTestData.AddManagement(settings, 1, "mgm", new DeviceType { Id = 9, Name = "Check Point", Version = "R8x" });
            Device gateway = IgnoreInWorkflowsTestData.AddGateway(settings, management, kGatewayId, kGatewayName);
            Device ignoredGateway = IgnoreInWorkflowsTestData.AddGateway(settings, management, kSecondGatewayId, "FW2");
            IgnoreInWorkflowsTestData.SetIgnored(settings, ignoredGateway, true);
            return new TicketCreatorTest.TicketCreatorTestApiConn { Gateways = [gateway, ignoredGateway], SettingsNodes = settings.Nodes };
        }

        [Test]
        public async Task RulesOnGatewaysIgnoredInWorkflowsOnlyGetNoDeleteTicketAndAreNamed()
        {
            TicketCreatorTest.TicketCreatorTestApiConn apiConnection = ApiIgnoringSecondGateway();
            await using BunitContext context = CreateContext(apiConnection, Roles.Requester);
            IRenderedComponent<ReportCreateTicket> component = Render(context, display: true, [BuildRule(1, "uid-1")], Managements(kSecondGatewayId));
            SimulatedUserConfig userConfig = new();

            Assert.That(component.Find("div.alert-warning").TextContent, Is.EqualTo(userConfig.GetText("E4006") + "uid-1"));

            CreateButton(component).Click();

            component.WaitForState(() => displayChanges.Count > 0);
            Assert.That(CreatedTickets(apiConnection), Is.Empty);
        }

        [Test]
        public async Task ARuleAlsoActiveOnAnotherGatewayIsDeletedThereOnly()
        {
            TicketCreatorTest.TicketCreatorTestApiConn apiConnection = ApiIgnoringSecondGateway();
            await using BunitContext context = CreateContext(apiConnection, Roles.Requester);
            IRenderedComponent<ReportCreateTicket> component = Render(context, display: true, [BuildRule(1, "uid-1")], Managements(kGatewayId, kSecondGatewayId));

            Assert.That(component.FindAll("div.alert-warning"), Is.Empty);

            CreateButton(component).Click();

            component.WaitForState(() => displayChanges.Count > 0);
            Assert.That(CreatedTickets(apiConnection).Select(ticket => ElementDeviceIds(ticket.Tasks).Single()),
                Is.EqualTo(new List<int?> { kGatewayId }));
        }

        [Test]
        public async Task RulesActiveOnNoGatewayGetNoDeleteTicket()
        {
            TicketCreatorTest.TicketCreatorTestApiConn apiConnection = new();
            await using BunitContext context = CreateContext(apiConnection, Roles.Requester);
            IRenderedComponent<ReportCreateTicket> component = Render(context, display: true, [BuildRule(1, "uid-1", kUnlinkedRulebaseId)]);

            CreateButton(component).Click();

            component.WaitForState(() => displayChanges.Count > 0);
            Assert.That(CreatedTickets(apiConnection), Is.Empty);
        }
    }
}
