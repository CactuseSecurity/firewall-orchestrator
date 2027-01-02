using Bunit;
using Bunit.TestDoubles;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Data.Workflow;
using FWO.Middleware.Client;
using FWO.Ui.Pages.Request;
using FWO.Ui.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using RestSharp;
using System.Net;

namespace FWO.Test;

/// <summary>
/// Renders the assignment dialog of workflow objects and the path analysis dialog: the candidates are the members of the
/// given roles or, in an owner based workflow, of the modeller group of the owner.
/// </summary>
[TestFixture]
internal sealed class UiAssignObjectRenderTest
{
    private const string kUserDn = "uid=current,ou=tenant0,ou=operator,ou=user,dc=fworch,dc=internal";
    private const string kFirstDn = "uid=first,ou=tenant0,ou=operator,ou=user,dc=fworch,dc=internal";
    private const string kSecondDn = "uid=second,ou=tenant0,ou=operator,ou=user,dc=fworch,dc=internal";
    private const string kOwnerName = "app1";

    /// <summary>Returns the configured roles and groups instead of asking the middleware server.</summary>
    private sealed class AssignMiddlewareClient : MiddlewareClient
    {
        public AssignMiddlewareClient() : base("http://localhost/") { }

        public List<RoleGetReturnParameters> Roles { get; set; } = [];

        public List<GroupGetReturnParameters> Groups { get; set; } = [];

        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        public bool Throw { get; set; }

        public override Task<RestResponse<List<RoleGetReturnParameters>>> GetAllRoles()
        {
            if (Throw)
            {
                throw new InvalidOperationException("middleware not available");
            }
            return Task.FromResult(Response(Roles));
        }

        public override Task<RestResponse<List<GroupGetReturnParameters>>> GetInternalGroups()
        {
            return Task.FromResult(Response(Groups));
        }

        private RestResponse<List<T>> Response<T>(List<T> data) => new(new RestRequest())
        {
            Data = Status == HttpStatusCode.OK ? data : null,
            StatusCode = Status,
            ResponseStatus = ResponseStatus.Completed,
            IsSuccessStatusCode = Status == HttpStatusCode.OK
        };
    }

    private static RoleGetReturnParameters Role(string role, params string[] users) => new()
    {
        Role = $"cn={role},ou=role,dc=fworch,dc=internal",
        Attributes = [new RoleAttribute { Key = "description", Value = role }, .. users.Select(user => new RoleAttribute { Key = "user", Value = user })]
    };

    private static BunitContext CreateContext(AssignMiddlewareClient middlewareClient, string role, bool ownerBased = false)
    {
        BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = UiRequestCoverageTest.CreateUserConfig(role);
        userConfig.User.Dn = kUserDn;
        userConfig.ReqOwnerBased = ownerBased;
        BunitAuthorizationContext authorization = context.AddAuthorization();
        authorization.SetAuthorized("current");
        authorization.SetRoles(role);
        context.Services.AddSingleton<UserConfig>(userConfig);
        context.Services.AddSingleton<MiddlewareClient>(middlewareClient);
        context.Services.AddScoped<DomEventService>();
        return context;
    }

    private static IRenderedComponent<AssignObject> RenderAssign(BunitContext context, WfStatefulObject statefulObject,
        Action<ComponentParameterCollectionBuilder<AssignObject>>? configure = null, List<string>? messages = null)
    {
        Action<Exception?, string, string, bool> displayMessage = (_, title, _, _) => messages?.Add(title);
        return context.Render<CascadingValue<Action<Exception?, string, string, bool>>>(parameters => parameters
            .Add(parameter => parameter.Value, displayMessage)
            .AddChildContent<AssignObject>(assign =>
            {
                assign.Add(parameter => parameter.Display, true)
                    .Add(parameter => parameter.StatefulObject, statefulObject)
                    .Add(parameter => parameter.ObjectName, "impl task")
                    .Add(parameter => parameter.RoleList, [Roles.Implementer, Roles.Reviewer]);
                configure?.Invoke(assign);
            }))
            .FindComponent<AssignObject>();
    }

    private static List<UiUser> Candidates(IRenderedComponent<AssignObject> component) =>
        UiRequestWorkflowTest.GetMember<List<UiUser>>(component.Instance, "userAndGroupList");

    private static List<AngleSharp.Dom.IElement> AssignButtons(IRenderedComponent<AssignObject> component) =>
        [.. component.FindAll("button.btn-success")];

    [Test]
    public async Task AssignObject_OffersTheMembersOfTheRolesOnceAndSelectsTheAssignedOne()
    {
        AssignMiddlewareClient middlewareClient = new()
        {
            Roles = [Role(Roles.Implementer, kFirstDn, kSecondDn), Role(Roles.Reviewer, kSecondDn), Role(Roles.Planner, kUserDn)]
        };
        await using BunitContext context = CreateContext(middlewareClient, Roles.Admin);

        IRenderedComponent<AssignObject> component = RenderAssign(context, new WfStatefulObject { AssignedGroup = kFirstDn });

        Assert.Multiple(() =>
        {
            Assert.That(Candidates(component).Select(user => user.Dn), Is.EqualTo(new List<string> { kFirstDn, kSecondDn }));
            Assert.That(UiRequestWorkflowTest.GetMember<UiUser?>(component.Instance, "selectedUserGroup")?.Dn, Is.EqualTo(kFirstDn));
            Assert.That(component.Markup, Does.Contain("assign1: impl task"));
            // the assigned user is selected, so there is nothing to assign
            Assert.That(AssignButtons(component), Is.Empty);
        });
    }

    [TestCase(Roles.Admin, false)]
    [TestCase(Roles.Auditor, true)]
    public async Task AssignObject_AssignsAnotherSelectedUserIfAllowed(string role, bool disabled)
    {
        AssignMiddlewareClient middlewareClient = new() { Roles = [Role(Roles.Implementer, kFirstDn, kSecondDn)] };
        await using BunitContext context = CreateContext(middlewareClient, role);
        WfStatefulObject statefulObject = new() { AssignedGroup = kFirstDn };
        WfStatefulObject? assigned = null;
        int resets = 0;
        IRenderedComponent<AssignObject> component = RenderAssign(context, statefulObject, assign => assign
            .Add(parameter => parameter.Assign, obj => { assigned = obj; return Task.CompletedTask; })
            .Add(parameter => parameter.ResetParent, () => { resets++; return Task.CompletedTask; }));

        UiRequestWorkflowTest.SetMember(component.Instance, "selectedUserGroup", Candidates(component)[1]);
        component.Render();
        AngleSharp.Dom.IElement button = AssignButtons(component).Single();
        if (!disabled)
        {
            await button.ClickAsync(new());
        }

        Assert.Multiple(() =>
        {
            Assert.That(button.HasAttribute("disabled"), Is.EqualTo(disabled));
            Assert.That(assigned, disabled ? Is.Null : Is.SameAs(statefulObject));
            Assert.That(statefulObject.AssignedGroup, Is.EqualTo(disabled ? kFirstDn : kSecondDn));
            Assert.That(resets, Is.EqualTo(disabled ? 0 : 1));
            Assert.That(component.Instance.Display, Is.EqualTo(disabled));
        });
    }

    [TestCase(Roles.Admin, false)]
    [TestCase(Roles.Auditor, true)]
    public async Task AssignObject_AssignsBackToTheRecentHandlerIfTheObjectIsAssignedToTheUser(string role, bool disabled)
    {
        AssignMiddlewareClient middlewareClient = new() { Roles = [Role(Roles.Implementer, kFirstDn)] };
        await using BunitContext context = CreateContext(middlewareClient, role);
        WfStatefulObject statefulObject = new() { AssignedGroup = kUserDn, RecentHandler = new UiUser { DbId = 5, Name = "recent" } };
        int assignedBack = 0;
        IRenderedComponent<AssignObject> component = RenderAssign(context, statefulObject, assign => assign
            .Add(parameter => parameter.AssignBack, () => { assignedBack++; return Task.CompletedTask; }));

        AngleSharp.Dom.IElement button = AssignButtons(component).Single();
        string recentHandler = component.Find("#backAssignedGroup").TextContent;
        if (!disabled)
        {
            await button.ClickAsync(new());
        }

        Assert.Multiple(() =>
        {
            Assert.That(recentHandler, Is.EqualTo("recent"));
            Assert.That(button.HasAttribute("disabled"), Is.EqualTo(disabled));
            Assert.That(assignedBack, Is.EqualTo(disabled ? 0 : 1));
        });
    }

    [Test]
    public async Task AssignObject_OffersTheModellersOfTheOwnerInAnOwnerBasedWorkflow()
    {
        AssignMiddlewareClient middlewareClient = new()
        {
            Groups =
            [
                new GroupGetReturnParameters { GroupDn = $"cn={GlobalConst.kModellerGroup}other,ou=group,dc=fworch,dc=internal", Members = [kSecondDn] },
                new GroupGetReturnParameters { GroupDn = $"cn={GlobalConst.kModellerGroup}{kOwnerName},ou=group,dc=fworch,dc=internal", Members = [kFirstDn] },
                new GroupGetReturnParameters { GroupDn = $"cn={GlobalConst.kModellerGroup}{kOwnerName},ou=group2,dc=fworch,dc=internal", Members = [kUserDn] }
            ]
        };
        await using BunitContext context = CreateContext(middlewareClient, Roles.Admin, ownerBased: true);

        IRenderedComponent<AssignObject> component = RenderAssign(context, new WfStatefulObject(), assign => assign
            .Add(parameter => parameter.Owner, new FwoOwner { Name = kOwnerName }));

        Assert.That(Candidates(component).Select(user => (user.Dn, user.Name)), Is.EqualTo(new List<(string, string)> { (kFirstDn, "first") }));
    }

    [Test]
    public async Task AssignObject_OffersNobodyIfTheGroupsCanNotBeRead()
    {
        AssignMiddlewareClient middlewareClient = new() { Status = HttpStatusCode.Forbidden };
        await using BunitContext context = CreateContext(middlewareClient, Roles.Admin, ownerBased: true);

        IRenderedComponent<AssignObject> component = RenderAssign(context, new WfStatefulObject(), assign => assign
            .Add(parameter => parameter.Owner, new FwoOwner { Name = kOwnerName }));

        Assert.That(Candidates(component), Is.Empty);
    }

    [Test]
    public async Task AssignObject_ReportsRolesThatCanNotBeRead()
    {
        AssignMiddlewareClient middlewareClient = new() { Throw = true };
        await using BunitContext context = CreateContext(middlewareClient, Roles.Admin);
        List<string> messages = [];

        IRenderedComponent<AssignObject> component = RenderAssign(context, new WfStatefulObject(), messages: messages);

        Assert.Multiple(() =>
        {
            Assert.That(messages, Is.EqualTo(new List<string> { "fetch_requests" }));
            Assert.That(Candidates(component), Is.Empty);
        });
    }

    [Test]
    public async Task AssignObject_CancelAndCloseResetTheParent()
    {
        AssignMiddlewareClient middlewareClient = new() { Roles = [Role(Roles.Implementer, kFirstDn)] };
        await using BunitContext context = CreateContext(middlewareClient, Roles.Admin);
        int resets = 0;
        IRenderedComponent<AssignObject> component = RenderAssign(context, new WfStatefulObject(), assign => assign
            .Add(parameter => parameter.ResetParent, () => { resets++; return Task.CompletedTask; }));

        await component.Find("button.btn-secondary").ClickAsync(new());
        bool closedByCancel = !component.Instance.Display;
        UiRequestWorkflowTest.SetMember(component.Instance, nameof(AssignObject.Display), true);
        component.Render();
        await component.Find("button.popup-close").ClickAsync(new());

        Assert.Multiple(() =>
        {
            Assert.That(closedByCancel, Is.True);
            Assert.That(component.Instance.Display, Is.False);
            Assert.That(resets, Is.EqualTo(2));
        });
    }

    [Test]
    public void AssignObject_AssignsNobodyWithoutSelection()
    {
        WfStatefulObject statefulObject = new() { AssignedGroup = kFirstDn };
        AssignObject component = new();
        UiRequestWorkflowTest.SetMember(component, nameof(AssignObject.StatefulObject), statefulObject);

        typeof(AssignObject).GetMethod("PrepAssign", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .Invoke(component, null);

        Assert.That(statefulObject.AssignedGroup, Is.Empty);
    }

    // path analysis

    /// <summary>Returns the devices on the path, or fails if requested.</summary>
    private sealed class PathApiConnection(List<Device> devices, bool failing = false) : SimulatedApiConnection
    {
        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null,
            QueryChunkingOptions? chunkingOptions = null)
        {
            if (failing)
            {
                throw new InvalidOperationException("api not available");
            }
            if (query == PathAnalysisQueries.pathAnalysis)
            {
                return Task.FromResult((QueryResponseType)(object)devices);
            }
            throw new NotImplementedException($"Unexpected query: {query}");
        }
    }

    private static IRenderedComponent<DisplayPathAnalysis> RenderPathAnalysis(BunitContext context, ApiConnection apiConnection,
        List<string> messages, WfReqTask? analyzedTask = null, int? maxPaths = null)
    {
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLocalization();
        UserConfig userConfig = UiRequestCoverageTest.CreateUserConfig(Roles.Planner);
        userConfig.ReqPathAnalysisMaxPaths = maxPaths ?? userConfig.ReqPathAnalysisMaxPaths;
        context.Services.AddSingleton(userConfig);
        context.Services.AddSingleton(apiConnection);
        context.Services.AddScoped<DomEventService>();
        Action<Exception?, string, string, bool> displayMessage = (_, title, _, _) => messages.Add(title);
        WfReqTask reqTask = analyzedTask ?? new()
        {
            Title = "access",
            Elements =
            [
                new WfReqElement { Field = ElemFieldType.source.ToString(), Cidr = new Cidr("10.0.0.1/32") },
                new WfReqElement { Field = ElemFieldType.destination.ToString(), Cidr = new Cidr("10.0.1.1/32") }
            ]
        };
        return context.Render<CascadingValue<Action<Exception?, string, string, bool>>>(parameters => parameters
            .Add(parameter => parameter.Value, displayMessage)
            .AddChildContent<DisplayPathAnalysis>(analysis => analysis
                .Add(parameter => parameter.Display, true)
                .Add(parameter => parameter.ReqTask, reqTask)))
            .FindComponent<DisplayPathAnalysis>();
    }

    [Test]
    public async Task DisplayPathAnalysis_ListsTheGatewaysOnThePathUntilClosed()
    {
        await using BunitContext context = new();
        List<string> messages = [];

        IRenderedComponent<DisplayPathAnalysis> component = RenderPathAnalysis(context,
            new PathApiConnection([new Device { Id = 11, Name = "gw-11" }, new Device { Id = 12, Name = "gw-12" }]), messages);
        string markup = component.Markup;
        await component.Find("button.btn-primary").ClickAsync(new());

        Assert.Multiple(() =>
        {
            Assert.That(messages, Is.Empty);
            Assert.That(markup, Does.Contain("path_analysis: access"));
            Assert.That(markup, Does.Contain("gw-11").And.Contain("gw-12"));
            Assert.That(markup, Does.Not.Contain("no_gws_found"));
            Assert.That(component.Instance.Display, Is.False);
        });
    }

    [Test]
    public async Task DisplayPathAnalysis_TellsIfNoGatewayIsOnThePath()
    {
        await using BunitContext context = new();
        List<string> messages = [];

        IRenderedComponent<DisplayPathAnalysis> component = RenderPathAnalysis(context, new PathApiConnection([]), messages);
        string markup = component.Markup;
        await component.Find("button.popup-close").ClickAsync(new());

        Assert.Multiple(() =>
        {
            Assert.That(markup, Does.Contain("no_gws_found"));
            Assert.That(component.Instance.Display, Is.False);
        });
    }

    /// <summary>
    /// With more paths than configured (reqPathAnalysisMaxPaths), the popup says the analysis was not done instead of
    /// "no gateways found".
    /// </summary>
    [Test]
    public async Task DisplayPathAnalysis_WithTooManyPaths_SaysSoInsteadOfNoGateways()
    {
        await using BunitContext context = new();
        List<string> messages = [];
        WfReqTask reqTask = new()
        {
            Title = "large",
            Elements =
            [
                .. Enumerable.Range(0, 3).Select(index => new WfReqElement
                {
                    Field = ElemFieldType.source.ToString(),
                    Cidr = new Cidr($"10.0.{index / 254}.{index % 254 + 1}/32")
                }),
                new WfReqElement { Field = ElemFieldType.destination.ToString(), Cidr = new Cidr("10.9.0.1/32") }
            ]
        };

        IRenderedComponent<DisplayPathAnalysis> component = RenderPathAnalysis(context,
            new PathApiConnection([], failing: true), messages, reqTask, maxPaths: 2);

        Assert.Multiple(() =>
        {
            Assert.That(component.Find("div.text-danger").TextContent,
                Is.EqualTo("Too many paths: 3, at most 2"));
            Assert.That(component.Markup, Does.Not.Contain("no_gws_found"));
            Assert.That(messages, Is.Empty, "no query is sent, so none fails");
        });
    }

    /// <summary>
    /// Verifies a failing path query is reported as such instead of as a path without gateway.
    /// </summary>
    [Test]
    public async Task DisplayPathAnalysis_TellsThatTheAnalysisFailedInsteadOfShowingNoGateway()
    {
        await using BunitContext context = new();
        List<string> messages = [];

        // the analyzer logs the failure itself
        IRenderedComponent<DisplayPathAnalysis> component = RenderPathAnalysis(context, new PathApiConnection([], failing: true), messages);

        Assert.Multiple(() =>
        {
            Assert.That(component.Markup, Does.Contain("Failed paths: 1 of 1"));
            Assert.That(component.Markup, Does.Not.Contain("no_gws_found"));
        });
    }

    /// <summary>
    /// Verifies the popup lists the analyzed addresses per element: a group of the ticket with its members, a plain
    /// address, and a group whose members cannot be resolved.
    /// </summary>
    [Test]
    public async Task DisplayPathAnalysis_ListsTheAnalyzedGroupMembers()
    {
        await using BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddLocalization();
        context.Services.AddSingleton<UserConfig>(UiRequestCoverageTest.CreateUserConfig(Roles.Planner));
        context.Services.AddSingleton<ApiConnection>(new PathApiConnection([]));
        context.Services.AddScoped<DomEventService>();
        WfReqTask groupTask = new()
        {
            Id = 7,
            TaskType = WfTaskType.group_create.ToString(),
            Elements =
            [
                new WfReqElement { Field = ElemFieldType.source.ToString(), Cidr = new Cidr("10.1.0.1"), GroupName = "grp-a" },
                new WfReqElement { Field = ElemFieldType.source.ToString(), Cidr = new Cidr("10.1.0.2"), GroupName = "grp-a" }
            ]
        };
        groupTask.SetAddInfo(AdditionalInfoKeys.GrpName, "grp-a");
        WfReqTask reqTask = new()
        {
            Id = 1,
            Title = "access",
            TaskType = WfTaskType.access.ToString(),
            Elements =
            [
                new WfReqElement { Field = ElemFieldType.source.ToString(), GroupName = "grp-a" },
                new WfReqElement { Field = ElemFieldType.destination.ToString(), Cidr = new Cidr("10.2.0.1") },
                new WfReqElement { Field = ElemFieldType.destination.ToString(), GroupName = "unknown-role" }
            ]
        };

        List<WfReqTask> ticketTasks = [groupTask, reqTask];
        IRenderedComponent<DisplayPathAnalysis> component = context.Render<DisplayPathAnalysis>(parameters => parameters
            .Add(parameter => parameter.Display, true)
            .Add(parameter => parameter.ReqTask, reqTask)
            .Add(parameter => parameter.TicketTasks, ticketTasks));

        List<string> items = [.. component.FindAll("li").Select(item => item.TextContent.Trim())];
        Assert.Multiple(() =>
        {
            Assert.That(items, Has.Count.EqualTo(3));
            Assert.That(items[0], Does.StartWith("grp-a").And.EndWith("10.1.0.1, 10.1.0.2"));
            Assert.That(items[1], Is.EqualTo("10.2.0.1"));
            Assert.That(items[2], Does.StartWith("unknown-role").And.EndWith("no_address_resolved"));
        });
    }

    [Test]
    public async Task DisplayPathAnalysis_ReportsAMissingRequestTask()
    {
        List<string> messages = [];
        UserConfig userConfig = UiRequestCoverageTest.CreateUserConfig(Roles.Planner);
        DisplayPathAnalysis component = new();
        UiRequestWorkflowTest.SetMember(component, "userConfig", userConfig);
        UiRequestWorkflowTest.SetMember(component, "apiConnection", new PathApiConnection([]));
        UiRequestWorkflowTest.SetMember(component, "DisplayMessageInUi", (Action<Exception?, string, string, bool>)((_, title, _, _) => messages.Add(title)));
        UiRequestWorkflowTest.SetMember(component, nameof(DisplayPathAnalysis.Display), true);
        UiRequestWorkflowTest.SetMember(component, nameof(DisplayPathAnalysis.ReqTask), null!);

        await UiRequestCoverageTest.InvokePrivateTask(typeof(DisplayPathAnalysis), component, "OnParametersSetAsync");

        Assert.That(messages, Is.EqualTo(new List<string> { userConfig.GetText("init_environment") }));
    }
}
