using Bunit;
using FWO.Api.Client;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Data.Middleware;
using FWO.Data.Workflow;
using FWO.Ui.Pages.Request;
using FWO.Ui.Services;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test;

[TestFixture]
internal class UiDisplayAccessElementDetailsTest
{
    private static readonly List<IpProtocol> kProtocols = [new() { Id = 6, Name = "tcp" }];

    [Test]
    public async Task ShowNetworkDetails_OfAMemberOfAnotherGroup_ShowsTheKnownMembersInsteadOfAResolution()
    {
        await using BunitContext context = CreateContext();
        List<FlowGroupResolutionParameters> calls = [];
        IRenderedComponent<DisplayAccessElementDetails> details = Render(context, [], Recording(calls));
        NwObjectElement member = new("10.0.0.1", 1) { Name = "member", GroupName = "Outer" };

        await details.InvokeAsync(() => details.Instance.ShowNetworkDetails(member, ElemFieldType.source));

        DisplayFlowElementDetails popup = details.FindComponent<DisplayFlowElementDetails>().Instance;
        Assert.Multiple(() =>
        {
            Assert.That(popup.Display, Is.True);
            Assert.That(popup.NetworkGroupMode, Is.True);
            Assert.That(popup.ResolvedNetworkMembers, Is.Null, "neither ordered in the ticket nor a catalog group");
            Assert.That(calls, Is.Empty);
        });
    }

    [Test]
    public async Task ShowServiceDetails_OfAMemberOfAnotherGroup_ShowsTheKnownMembersInsteadOfAResolution()
    {
        await using BunitContext context = CreateContext();
        IRenderedComponent<DisplayAccessElementDetails> details = Render(context, [], null);
        NwServiceElement member = new() { Name = "member", GroupName = "Outer", Port = 22, ProtoId = 6 };

        await details.InvokeAsync(() => details.Instance.ShowServiceDetails(member));

        DisplayFlowElementDetails popup = details.FindComponent<DisplayFlowElementDetails>().Instance;
        Assert.Multiple(() =>
        {
            Assert.That(popup.ServiceGroupMode, Is.True);
            Assert.That(popup.ResolvedServiceMembers, Is.Null);
        });
    }

    [Test]
    public async Task ShowNetworkDetails_WithAFailingCatalogResolver_KeepsTheGroupAndAsksAgainNextTime()
    {
        await using BunitContext context = CreateContext();
        int calls = 0;
        IRenderedComponent<DisplayAccessElementDetails> details = Render(context, [], _ =>
        {
            calls++;
            throw new InvalidOperationException("middleware down");
        });
        NwObjectElement catalogGroup = new() { Name = "AR-Db", GroupName = "AR-Db" };

        await details.InvokeAsync(() => details.Instance.ShowNetworkDetails(catalogGroup, ElemFieldType.source));
        await details.InvokeAsync(() => details.Instance.ShowNetworkDetails(catalogGroup, ElemFieldType.source));

        Assert.Multiple(() =>
        {
            Assert.That(details.FindComponent<DisplayFlowElementDetails>().Instance.ResolvedNetworkMembers, Is.Null);
            Assert.That(calls, Is.EqualTo(2));
        });
    }

    [Test]
    public async Task ShowNetworkDetails_OfATicketGroup_ShowsANestedGroupWithoutAddressByItsName()
    {
        await using BunitContext context = CreateContext();
        WfReqTask groupTask = new() { Id = 5, TaskType = WfTaskType.group_create.ToString() };
        groupTask.SetAddInfo(AdditionalInfoKeys.GrpName, "Outer");
        groupTask.Elements =
        [
            new() { Field = ElemFieldType.source.ToString(), GroupName = "Outer", Name = "host", IpString = "10.0.0.1", IpEnd = "10.0.0.1" },
            new() { Field = ElemFieldType.source.ToString(), GroupName = "Outer", Name = "Unknown catalog group", FlowNetworkGroupId = 78 }
        ];
        IRenderedComponent<DisplayAccessElementDetails> details = Render(context, [groupTask],
            _ => Task.FromResult<FlowGroupResolutionResult?>(new FlowGroupResolutionResult()));

        await details.InvokeAsync(() => details.Instance.ShowNetworkDetails(new NwObjectElement { Name = "Outer", GroupName = "Outer" }, ElemFieldType.source));

        Assert.That(details.FindComponent<DisplayFlowElementDetails>().Instance.ResolvedNetworkMembers,
            Has.Count.EqualTo(2).And.Contains("Unknown catalog group"));
    }

    [Test]
    public async Task ShowServiceDetails_OfAFlowService_SelectsItFromTheCatalog()
    {
        await using BunitContext context = CreateContext();
        FlowSvcObject flowService = new() { Id = 9, Name = "Flow https", PortStart = 443, ProtoId = 6 };
        IRenderedComponent<DisplayAccessElementDetails> details = context.Render<DisplayAccessElementDetails>(parameters => parameters
            .Add(p => p.Logic, Logic([]))
            .Add(p => p.IpProtos, kProtocols)
            .Add(p => p.FlowSvcObjects, [flowService]));

        await details.InvokeAsync(() => details.Instance.ShowServiceDetails(new NwServiceElement { FlowServiceObjectId = 9, Port = 443, ProtoId = 6 }));

        DisplayFlowElementDetails popup = details.FindComponent<DisplayFlowElementDetails>().Instance;
        Assert.Multiple(() =>
        {
            Assert.That(popup.ServiceObject, Is.SameAs(flowService));
            Assert.That(popup.ServiceGroupMode, Is.False);
            Assert.That(popup.ServiceFallback, Has.Count.EqualTo(1), "no group of its name to add members from");
        });
    }

    [Test]
    public async Task DisplayFlowElementDetails_OfACatalogNetworkGroup_ShowsTheResolvedMembersInsteadOfTheKnownOnes()
    {
        await using BunitContext context = CreateContext();
        FlowNwGroup group = new()
        {
            Id = 7,
            Name = "AR-Db",
            NwGroupMembers = [new FlowNwGroupMember { NwObjectId = 8, NwObject = new FlowNwObject { Id = 8, Name = "stale", IpStart = "10.0.0.8" } }]
        };

        IRenderedComponent<DisplayFlowElementDetails> popup = context.Render<DisplayFlowElementDetails>(parameters => parameters
            .Add(p => p.Display, true)
            .Add(p => p.NetworkGroup, group)
            .Add(p => p.ResolvedNetworkMembers, ["db-host (10.0.0.9)"]));

        Assert.Multiple(() =>
        {
            Assert.That(popup.Markup, Does.Contain("db-host (10.0.0.9)"));
            Assert.That(popup.Markup, Does.Not.Contain("stale"));
        });
    }

    [Test]
    public async Task DisplayFlowElementDetails_OfACatalogServiceGroup_ShowsTheResolvedMembersAndANestedGroupByItsName()
    {
        await using BunitContext context = CreateContext();
        FlowSvcGroup group = new()
        {
            Id = 7,
            Name = "Web",
            SvcGroupMembers = [new FlowSvcGroupMember { SvcObjectId = 8, SvcObject = new FlowSvcObject { Id = 8, Name = "stale", PortStart = 8080, ProtoId = 6 } }]
        };
        List<NwServiceElement> resolved =
        [
            new() { Name = "https", Port = 443, ProtoId = 6, HasProtocol = true },
            new() { Name = " ", GroupName = " Nested " }
        ];

        IRenderedComponent<DisplayFlowElementDetails> popup = context.Render<DisplayFlowElementDetails>(parameters => parameters
            .Add(p => p.Display, true)
            .Add(p => p.ServiceGroup, group)
            .Add(p => p.ResolvedServiceMembers, resolved)
            .Add(p => p.IpProtocols, kProtocols));

        List<string> members = [.. popup.FindAll("div.col-sm-8 > div").Select(member => member.TextContent.Trim())];
        Assert.Multiple(() =>
        {
            Assert.That(members, Has.Some.Contains("https").And.Some.Contains("443"));
            Assert.That(members, Has.Some.EqualTo("Nested"), "a member without service details is shown by its group name");
            Assert.That(popup.Markup, Does.Not.Contain("stale"));
        });
    }

    [Test]
    public async Task ShowNetworkDetails_WhoseGroupLookupEndsAfterALaterSelection_KeepsTheLaterDetails()
    {
        await using BunitContext context = CreateContext();
        TaskCompletionSource<FlowGroupResolutionResult?> slowLookup = new();
        IRenderedComponent<DisplayAccessElementDetails> details = Render(context, [], _ => slowLookup.Task);
        NwObjectElement catalogGroup = new() { Name = "AR-Db", GroupName = "AR-Db" };
        NwObjectElement host = new("10.0.0.1", 1) { Name = "host" };

        Task first = details.InvokeAsync(() => details.Instance.ShowNetworkDetails(catalogGroup, ElemFieldType.source));
        await details.InvokeAsync(() => details.Instance.ShowNetworkDetails(host, ElemFieldType.source));
        string laterTitle = details.FindComponent<DisplayFlowElementDetails>().Instance.Title;
        slowLookup.SetResult(new FlowGroupResolutionResult
        {
            NetworkGroups = [new FlowNetworkGroupResolution { Name = "AR-Db", Members = [new() { Name = "db-1", IpStart = "10.0.1.1", IpEnd = "10.0.1.1" }] }]
        });
        await first;

        DisplayFlowElementDetails popup = details.FindComponent<DisplayFlowElementDetails>().Instance;
        Assert.Multiple(() =>
        {
            Assert.That(popup.Display, Is.True);
            Assert.That(popup.Title, Is.EqualTo(laterTitle).And.EqualTo("host"));
            Assert.That(popup.NetworkGroupMode, Is.False);
            Assert.That(popup.ResolvedNetworkMembers, Is.Null);
        });
    }

    [Test]
    public async Task ShowServiceDetails_WhoseGroupLookupEndsAfterALaterSelection_KeepsTheLaterDetails()
    {
        await using BunitContext context = CreateContext();
        TaskCompletionSource<FlowGroupResolutionResult?> slowLookup = new();
        IRenderedComponent<DisplayAccessElementDetails> details = Render(context, [], _ => slowLookup.Task);
        NwServiceElement catalogGroup = new() { Name = "Web", GroupName = "Web" };
        NwServiceElement service = new() { Name = "ssh", Port = 22, ProtoId = 6 };

        Task first = details.InvokeAsync(() => details.Instance.ShowServiceDetails(catalogGroup));
        await details.InvokeAsync(() => details.Instance.ShowServiceDetails(service));
        string laterTitle = details.FindComponent<DisplayFlowElementDetails>().Instance.Title;
        slowLookup.SetResult(new FlowGroupResolutionResult
        {
            ServiceGroups = [new FlowServiceGroupResolution { Name = "Web", Members = [new() { Name = "https", PortStart = 443, PortEnd = 443, ProtoId = 6 }] }]
        });
        await first;

        DisplayFlowElementDetails popup = details.FindComponent<DisplayFlowElementDetails>().Instance;
        Assert.Multiple(() =>
        {
            Assert.That(popup.Title, Is.EqualTo(laterTitle).And.Contains("ssh"));
            Assert.That(popup.ServiceGroupMode, Is.False);
            Assert.That(popup.ResolvedServiceMembers, Is.Null);
        });
    }

    [Test]
    public async Task ShowNetworkDetails_ClosedWhileTheGroupLookupRuns_StaysClosed()
    {
        await using BunitContext context = CreateContext();
        TaskCompletionSource<FlowGroupResolutionResult?> slowLookup = new();
        IRenderedComponent<DisplayAccessElementDetails> details = Render(context, [], _ => slowLookup.Task);
        await details.InvokeAsync(() => details.Instance.ShowNetworkDetails(new NwObjectElement("10.0.0.1", 1) { Name = "host" }, ElemFieldType.source));

        Task lookup = details.InvokeAsync(() => details.Instance.ShowNetworkDetails(new NwObjectElement { Name = "AR-Db", GroupName = "AR-Db" }, ElemFieldType.source));
        await details.InvokeAsync(() => details.FindComponent<DisplayFlowElementDetails>().Instance.DisplayChanged.InvokeAsync(false));
        slowLookup.SetResult(new FlowGroupResolutionResult());
        await lookup;
        details.Render();

        Assert.That(details.FindComponent<DisplayFlowElementDetails>().Instance.Display, Is.False);
    }

    private static BunitContext CreateContext()
    {
        BunitContext context = new();
        context.Services.AddSingleton<ApiConnection>(new UiRequestWorkflowTest.RequestWorkflowApiConn());
        context.Services.AddSingleton<UserConfig>(new UiRequestWorkflowTest.RequestWorkflowUserConfig());
        return context;
    }

    private static AccessElementDisplayLogic Logic(List<WfReqTask> tasks) =>
        new(new UiRequestWorkflowTest.RequestWorkflowUserConfig(), tasks, 1, kProtocols, [], []);

    private static IRenderedComponent<DisplayAccessElementDetails> Render(BunitContext context, List<WfReqTask> tasks,
        Func<FlowGroupResolutionParameters, Task<FlowGroupResolutionResult?>>? resolve)
    {
        return context.Render<DisplayAccessElementDetails>(parameters => parameters
            .Add(p => p.Logic, Logic(tasks))
            .Add(p => p.IpProtos, kProtocols)
            .Add(p => p.ResolveCatalogGroups, resolve));
    }

    private static Func<FlowGroupResolutionParameters, Task<FlowGroupResolutionResult?>> Recording(List<FlowGroupResolutionParameters> calls)
    {
        return parameters =>
        {
            calls.Add(parameters);
            return Task.FromResult<FlowGroupResolutionResult?>(new FlowGroupResolutionResult());
        };
    }
}
