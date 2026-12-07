using Bunit;
using Bunit.TestDoubles;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Middleware.Client;
using FWO.Services;
using FWO.Services.Workflow;
using FWO.Ui.Pages.Request;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Reflection;
using System.Security.Claims;

namespace FWO.Test;

/// <summary>
/// Renders the element editor of request tasks for rule delete, group create and group modify tasks, read-only and editable,
/// and applies pending member changes to the request task. The selectors it hosts are stubbed.
/// </summary>
[TestFixture]
internal sealed class UiRequestTaskElementEditorRenderTest
{
    private static WfReqElement Source(long id, string name, string ip, string action = "create") =>
        new() { Id = id, Field = ElemFieldType.source.ToString(), Name = name, IpString = ip, GroupName = "grp", RequestAction = action };

    private static WfReqElement Service(long id, string name, int port, string action = "create") =>
        new() { Id = id, Field = ElemFieldType.service.ToString(), Name = name, Port = port, ProtoId = 6, GroupName = "grp", RequestAction = action };

    /// <summary>A handler editing (or showing) a request task of the given type with the given elements.</summary>
    private static WfHandler CreateHandler(WfTaskType taskType, bool edit, params WfReqElement[] elements)
    {
        WfReqTask reqTask = new() { Id = 11, Title = "task", TaskType = taskType.ToString(), Elements = [.. elements] };
        return new WfHandler
        {
            ActReqTask = reqTask,
            ActTicket = new WfTicket { Id = 7, Tasks = [reqTask] },
            EditReqTaskMode = edit
        };
    }

    private static IRenderedComponent<RequestTaskElementEditor> RenderEditor(BunitContext context, WfHandler handler, WfTaskType taskType,
        Action<ComponentParameterCollectionBuilder<RequestTaskElementEditor>>? configure = null, Func<string, bool>? canEdit = null)
    {
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddSingleton<UserConfig>(UiRequestCoverageTest.CreateUserConfig(Roles.Requester));
        context.Services.AddSingleton<DomEventService>();
        context.ComponentFactories.AddStub<DisplayAccessElements>();
        context.ComponentFactories.AddStub<DisplayRules>();
        context.ComponentFactories.AddStub<IpSelector>();
        context.ComponentFactories.AddStub<ServiceSelector>();
        context.ComponentFactories.AddStub<ObjectSelector>();
        context.ComponentFactories.AddStub<DisplayObjectTaskElement>();
        return context.Render<RequestTaskElementEditor>(parameters =>
        {
            parameters.Add(parameter => parameter.WfHandler, handler)
                .Add(parameter => parameter.TaskType, taskType)
                .Add(parameter => parameter.CanEditField, canEdit ?? (_ => true));
            configure?.Invoke(parameters);
        });
    }

    private static T Member<T>(RequestTaskElementEditor editor, string name) => UiRequestWorkflowTest.GetMember<T>(editor, name);

    private static void SetMember(RequestTaskElementEditor editor, string name, object value) => UiRequestWorkflowTest.SetMember(editor, name, value);

    [Test]
    public async Task RuleDelete_EditsTheRulesAndAppliesThemOnTheRuleDevice()
    {
        await using BunitContext context = new();
        WfHandler handler = CreateHandler(WfTaskType.rule_delete, true,
            new WfReqElement { Id = 1, Field = ElemFieldType.rule.ToString(), RuleUid = "uid-1" });
        Device? changedDevice = null;
        IRenderedComponent<RequestTaskElementEditor> editor = RenderEditor(context, handler, WfTaskType.rule_delete, parameters => parameters
            .Add(parameter => parameter.RuleDevice, new Device { Id = 4 })
            .Add(parameter => parameter.RuleDeviceChanged, device => changedDevice = device));

        IRenderedComponent<Stub<DisplayRules>> rules = editor.FindComponent<Stub<DisplayRules>>();
        editor.Instance.ApplyChanges(new Device { Id = 9 });

        Assert.Multiple(() =>
        {
            Assert.That(rules.Instance.Parameters.Get(parameter => parameter.Rules).Select(rule => rule.RuleUid), Is.EqualTo(new List<string> { "uid-1" }));
            Assert.That(rules.Instance.Parameters.Get(parameter => parameter.EditMode), Is.True);
            Assert.That(editor.Instance.RuleCount, Is.EqualTo(1));
            Assert.That(handler.ActReqTask.Elements.Single(element => element.Field == ElemFieldType.rule.ToString()).DeviceId, Is.EqualTo(9));
            Assert.That(changedDevice, Is.Null);
        });
    }

    [Test]
    public async Task GroupCreate_SwitchesBetweenNetworkAndServiceGroupAndKeepsALockedName()
    {
        await using BunitContext context = new();
        WfHandler handler = CreateHandler(WfTaskType.group_create, true);
        handler.ActReqTask.SetAddInfo(AdditionalInfoKeys.GrpName, "AR-New");
        IRenderedComponent<RequestTaskElementEditor> editor = RenderEditor(context, handler, WfTaskType.group_create,
            canEdit: key => key != WorkflowEditableFieldKeys.Name);

        bool networkFirst = editor.FindComponents<Stub<IpSelector>>().Count == 1;
        List<string> lockedName = [.. editor.FindAll("label.bg-secondary").Select(label => label.TextContent.Trim())];
        bool nameEditable = editor.FindAll("input[type=text]").Count > 0;
        await editor.Find("#grpKindService").ChangeAsync(new ChangeEventArgs { Value = "on" });
        bool serviceAfterwards = editor.FindComponents<Stub<ServiceSelector>>().Count == 1;
        await editor.Find("#grpKindNetwork").ChangeAsync(new ChangeEventArgs { Value = "on" });

        Assert.Multiple(() =>
        {
            Assert.That(networkFirst, Is.True);
            Assert.That(serviceAfterwards, Is.True);
            Assert.That(editor.FindComponents<Stub<IpSelector>>(), Has.Count.EqualTo(1));
            Assert.That(nameEditable, Is.False);
            Assert.That(lockedName, Does.Contain("AR-New"));
            // another kind of group starts without name
            Assert.That(editor.Instance.CurrentGroupName, Is.Null);
        });
    }

    [Test]
    public async Task GroupCreate_ReadOnlyListsTheMembersOfBothKinds()
    {
        await using BunitContext context = new();
        WfHandler handler = CreateHandler(WfTaskType.group_create, false,
            Source(1, "host-a", "10.0.0.1"), Service(2, "https", 443));

        IRenderedComponent<RequestTaskElementEditor> editor = RenderEditor(context, handler, WfTaskType.group_create);
        List<string> members = [.. editor.FindAll(".list-group-item label").Select(label => label.TextContent.Trim())];

        Assert.That(members, Is.EqualTo(new List<string> { "host-a", "https" }));
    }

    [Test]
    public async Task GroupCreate_OfAServiceGroupAddsNoAddresses()
    {
        await using BunitContext context = new();
        WfHandler handler = CreateHandler(WfTaskType.group_create, true, Service(2, "https", 443));
        IRenderedComponent<RequestTaskElementEditor> editor = RenderEditor(context, handler, WfTaskType.group_create);
        SetMember(editor.Instance, "sourcesToAdd", new List<NwObjectElement> { new() { Name = "host-a", IpString = "10.0.0.1" } });

        editor.Instance.ApplyChanges();

        Assert.That(handler.ActReqTask.Elements.Count(element => element.Field == ElemFieldType.source.ToString()), Is.Zero);
    }

    [Test]
    public async Task GroupModify_ReadOnlyMarksTheChangeOfEachMember()
    {
        await using BunitContext context = new();
        WfHandler handler = CreateHandler(WfTaskType.group_modify, false,
            Source(1, "host-a", "10.0.0.1", RequestAction.delete.ToString()), Service(2, "https", 443), Service(3, "ssh", 22, RequestAction.unchanged.ToString()));

        IRenderedComponent<RequestTaskElementEditor> editor = RenderEditor(context, handler, WfTaskType.group_modify);
        List<string> members = [.. editor.FindAll(".list-group-item label").Select(label => label.TextContent.Trim())];

        Assert.Multiple(() =>
        {
            Assert.That(members, Is.EqualTo(new List<string> { "host-a", "https", "ssh" }));
            Assert.That(editor.FindAll(".list-group-item .badge"), Has.Count.EqualTo(3));
        });
    }

    [Test]
    public async Task GroupModify_SearchesTheGroupOfTheManagementAndSwitchesTheKind()
    {
        await using BunitContext context = new();
        WfHandler handler = CreateHandler(WfTaskType.group_modify, true, Source(1, "host-a", "10.0.0.1", RequestAction.unchanged.ToString()));
        IRenderedComponent<RequestTaskElementEditor> editor = RenderEditor(context, handler, WfTaskType.group_modify,
            parameters => parameters.Add(parameter => parameter.ManagementId, 5));

        ObjectTaskKind networkKind = editor.FindComponent<Stub<ObjectSelector>>().Instance.Parameters.Get(selector => selector.Kind);
        bool networkMembers = editor.FindComponents<Stub<IpSelector>>().Count == 1;
        await editor.Find("#modifyGrpKindService").ChangeAsync(new ChangeEventArgs { Value = "on" });
        ObjectTaskKind serviceKind = editor.FindComponent<Stub<ObjectSelector>>().Instance.Parameters.Get(selector => selector.Kind);
        bool serviceMembers = editor.FindComponents<Stub<ServiceSelector>>().Count == 1;
        await editor.Find("#modifyGrpKindNetwork").ChangeAsync(new ChangeEventArgs { Value = "on" });

        Assert.Multiple(() =>
        {
            Assert.That(networkKind, Is.EqualTo(ObjectTaskKind.Network));
            Assert.That(networkMembers, Is.True);
            Assert.That(serviceKind, Is.EqualTo(ObjectTaskKind.Service));
            Assert.That(serviceMembers, Is.True);
            Assert.That(editor.FindComponents<Stub<IpSelector>>(), Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task GroupModify_AsksForTheManagementFirst()
    {
        await using BunitContext context = new();
        WfHandler handler = CreateHandler(WfTaskType.group_modify, true);

        IRenderedComponent<RequestTaskElementEditor> editor = RenderEditor(context, handler, WfTaskType.group_modify);

        Assert.Multiple(() =>
        {
            Assert.That(editor.FindComponents<Stub<ObjectSelector>>(), Is.Empty);
            Assert.That(editor.Markup, Does.Contain("select_management_first"));
        });
    }

    [Test]
    public async Task GroupModify_AppliesRemovedAndAddedMembersAsChangesOfTheGroup()
    {
        await using BunitContext context = new();
        WfReqElement storedSource = Source(1, "host-a", "10.0.0.1", RequestAction.unchanged.ToString());
        WfReqElement newSource = Source(0, "host-new", "10.0.0.2");
        WfReqElement storedService = Service(2, "https", 443, RequestAction.unchanged.ToString());
        WfReqElement unsavedService = Service(0, "ssh", 22, RequestAction.unchanged.ToString());
        WfHandler handler = CreateHandler(WfTaskType.group_modify, true, storedSource, newSource, storedService, unsavedService);
        handler.ActReqTask.SetAddInfo(AdditionalInfoKeys.GrpName, "AR-Group");
        IRenderedComponent<RequestTaskElementEditor> editor = RenderEditor(context, handler, WfTaskType.group_modify,
            parameters => parameters.Add(parameter => parameter.ManagementId, 5));
        List<NwObjectElement> sources = Member<List<NwObjectElement>>(editor.Instance, "actSources");
        List<NwServiceElement> services = Member<List<NwServiceElement>>(editor.Instance, "actServices");
        SetMember(editor.Instance, "sourcesToDelete", new List<NwObjectElement>
        {
            sources.Single(source => source.Name == "host-a"),
            sources.Single(source => source.Name == "host-new"),
            new() { Name = "missing", IpString = "10.9.9.9" },
            // same name, but no or another address: not the member of the group
            new() { Name = "host-a" },
            new() { Name = "host-a", IpString = "10.0.0.9" }
        });
        SetMember(editor.Instance, "servicesToDelete", new List<NwServiceElement>
        {
            services.Single(service => service.Name == "https"),
            services.Single(service => service.Name == "ssh"),
            new() { Name = "missing" }
        });
        SetMember(editor.Instance, "sourcesToAdd", new List<NwObjectElement> { new() { Name = "host-b", IpString = "10.0.0.3" } });

        editor.Instance.ApplyChanges();
        List<WfReqElement> elements = handler.ActReqTask.Elements;

        Assert.Multiple(() =>
        {
            Assert.That(storedSource.RequestAction, Is.EqualTo(RequestAction.delete.ToString()));
            // a member added in this change is dropped instead of being removed from the group
            Assert.That(elements, Does.Not.Contain(newSource));
            Assert.That(storedService.RequestAction, Is.EqualTo(RequestAction.delete.ToString()));
            Assert.That(unsavedService.RequestAction, Is.EqualTo(RequestAction.delete.ToString()));
            Assert.That(elements.Single(element => element.Name == "host-b").GroupName, Is.EqualTo("AR-Group"));
        });
    }

    [Test]
    public async Task ClassicApprovalEditsTheMembersOfAGroup()
    {
        await using BunitContext context = new();
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = UiRequestCoverageTest.CreateUserConfig(Roles.Approver);
        WfHandler handler = new(DefaultInit.DoNothing, userConfig, new ClaimsPrincipal(), new SimulatedApiConnection(),
            new MiddlewareClient("http://localhost/"), WorkflowPhases.approval);
        WfReqTask reqTask = new() { Id = 11, Title = "task", TaskType = WfTaskType.group_create.ToString() };
        handler.ActReqTask = reqTask;
        handler.ActTicket = new WfTicket { Id = 7, Tasks = [reqTask] };
        handler.EditTicketMode = true;

        IRenderedComponent<RequestTaskElementEditor> editor = RenderEditor(context, handler, WfTaskType.group_create);

        Assert.That(editor.FindAll("#grpKindNetwork"), Has.Count.EqualTo(1));
    }

    [Test]
    public void DisplayElements_FallBackToTheFlowIds()
    {
        RequestTaskElementEditor editor = new();
        MethodInfo displayObject = typeof(RequestTaskElementEditor).GetMethod("DisplayObjectElement", BindingFlags.NonPublic | BindingFlags.Instance)!;
        MethodInfo displayService = typeof(RequestTaskElementEditor).GetMethod("DisplayServiceElement", BindingFlags.NonPublic | BindingFlags.Instance)!;

        string flowObject = (string)displayObject.Invoke(editor, [new NwObjectElement { FlowNetworkObjectId = 12 }])!;
        string flowGroup = (string)displayObject.Invoke(editor, [new NwObjectElement { FlowNetworkGroupId = 13 }])!;
        string flowService = (string)displayService.Invoke(editor, [new NwServiceElement { FlowServiceObjectId = 14 }])!;
        string flowServiceGroup = (string)displayService.Invoke(editor, [new NwServiceElement { FlowServiceGroupId = 15 }])!;

        Assert.Multiple(() =>
        {
            Assert.That(flowObject, Is.EqualTo("12"));
            Assert.That(flowGroup, Is.EqualTo("13"));
            Assert.That(flowService, Is.EqualTo("14"));
            Assert.That(flowServiceGroup, Is.EqualTo("15"));
        });
    }
}
