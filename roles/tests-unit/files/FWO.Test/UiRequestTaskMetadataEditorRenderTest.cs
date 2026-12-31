using Bunit;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using FWO.Ui.Pages.Request;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test;

/// <summary>
/// Renders the metadata editor of request tasks for the task types: the selections it offers when the fields may be edited,
/// opened to show their choices, and the values it shows when they may not.
/// </summary>
[TestFixture]
internal sealed class UiRequestTaskMetadataEditorRenderTest
{
    private static readonly Device kGatewayA = new() { Id = 1, Name = "gw-a" };
    private static readonly Device kGatewayB = new() { Id = 2, Name = "gw-b" };
    private static readonly FwoOwner kOwner = new() { Id = 3, Name = "Application A" };
    private static readonly FwoOwner kRequestingOwner = new() { Id = 4, Name = "Application B" };

    private static UiRequestCoverageTest.RequestCoverageUserConfig CreateUserConfig(ReqDeviceInputOptions deviceInput = ReqDeviceInputOptions.never)
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = UiRequestCoverageTest.CreateUserConfig(Roles.Admin);
        userConfig.ReqDeviceInput = deviceInput;
        return userConfig;
    }

    /// <summary>A handler with two gateways and two owners, showing a request task of the given type.</summary>
    private static WfHandler CreateHandler(WfTaskType taskType, Action<WfReqTask>? prepare = null)
    {
        WfReqTask reqTask = new() { Id = 11, Title = "task", TaskType = taskType.ToString() };
        prepare?.Invoke(reqTask);
        return new WfHandler
        {
            Devices = [kGatewayA, kGatewayB],
            AllOwners = [new FwoOwner { Id = 0, Name = "none" }, kOwner, kRequestingOwner],
            ActReqTask = reqTask,
            ActTicket = new WfTicket { Id = 7, Tasks = [reqTask] }
        };
    }

    private static IRenderedComponent<RequestTaskMetadataEditor> RenderEditor(BunitContext context, UserConfig userConfig, WfHandler handler,
        WfTaskType taskType, bool canEdit, IEnumerable<WfTaskType>? availableTaskTypes = null, List<Management>? managements = null)
    {
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddSingleton(userConfig);
        context.Services.AddSingleton<DomEventService>();
        context.ComponentFactories.AddStub<TimeObjectSelector>();
        return context.Render<RequestTaskMetadataEditor>(parameters => parameters
            .Add(parameter => parameter.WfHandler, handler)
            .Add(parameter => parameter.TaskType, taskType)
            .Add(parameter => parameter.AvailableTaskTypes, availableTaskTypes ?? [])
            .Add(parameter => parameter.Managements, managements ?? [new Management { Id = 5, Name = "Management A" }])
            .Add(parameter => parameter.CanEditField, _ => canEdit));
    }

    /// <summary>Opens a dropdown and returns the texts of its choices.</summary>
    private static async Task<List<string>> Choices<TElement>(IRenderedComponent<RequestTaskMetadataEditor> editor, int index = 0)
    {
        IRenderedComponent<Dropdown<TElement>> dropdown = editor.FindComponents<Dropdown<TElement>>()[index];
        await editor.InvokeAsync(() => dropdown.Find("input").Focus());
        return [.. dropdown.FindAll("button[id^='dropdown-menu-element-'], button[id^='dropdown-menu-selected-']")
            .Select(button => button.TextContent.Trim())];
    }

    [Test]
    public async Task AddMode_OffersTheAvailableTaskTypesWithoutTheMaster()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig();
        await using BunitContext context = new();
        WfHandler handler = CreateHandler(WfTaskType.generic);
        handler.AddReqTaskMode = true;
        IRenderedComponent<RequestTaskMetadataEditor> editor = RenderEditor(context, userConfig, handler, WfTaskType.generic, true,
            [WfTaskType.master, WfTaskType.generic, WfTaskType.access]);

        List<string> choices = await Choices<WfTaskType>(editor);

        Assert.Multiple(() =>
        {
            Assert.That(choices, Does.Contain(userConfig.GetText("access")).And.Contain(userConfig.GetText("generic")));
            Assert.That(choices, Does.Not.Contain(userConfig.GetText("master")));
        });
    }

    [Test]
    public async Task AccessTask_OffersManagementGatewaysAndOwners()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(ReqDeviceInputOptions.enterInReqTask);
        await using BunitContext context = new();
        WfHandler handler = CreateHandler(WfTaskType.access);
        IRenderedComponent<RequestTaskMetadataEditor> editor = RenderEditor(context, userConfig, handler, WfTaskType.access, true);

        List<string> managements = await Choices<Management>(editor);
        List<string> gateways = await Choices<Device>(editor);
        List<string> owners = await Choices<FwoOwner>(editor);

        Assert.Multiple(() =>
        {
            Assert.That(managements, Does.Contain("Management A"));
            Assert.That(gateways, Does.Contain("gw-a").And.Contain("gw-b"));
            Assert.That(owners.Any(owner => owner.Contains("Application A")), Is.True);
            Assert.That(owners.Any(owner => owner.Contains("none")), Is.False);
        });
    }

    [TestCase(WfTaskType.rule_delete)]
    [TestCase(WfTaskType.rule_modify)]
    public async Task RuleTask_OffersTheGatewayOfTheRule(WfTaskType taskType)
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig();
        await using BunitContext context = new();
        WfHandler handler = CreateHandler(taskType);
        IRenderedComponent<RequestTaskMetadataEditor> editor = RenderEditor(context, userConfig, handler, taskType, true);

        List<string> gateways = await Choices<Device>(editor);

        Assert.That(gateways, Does.Contain("gw-a").And.Contain("gw-b"));
    }

    private static readonly Management kManagementA = new() { Id = 5, Name = "Management A" };
    private static readonly Management kManagementB = new() { Id = 6, Name = "Management B" };

    /// <summary>Management B and gateway B are ignored in workflows.</summary>
    private static WorkflowIgnoreList IgnoringManagementBAndGatewayB() => new([kManagementB.Id], [kGatewayB.Id]);

    [Test]
    public async Task AccessTask_DoesNotOfferWhatIsIgnoredInWorkflows()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(ReqDeviceInputOptions.enterInReqTask);
        await using BunitContext context = new();
        WfHandler handler = CreateHandler(WfTaskType.access);
        handler.IgnoredInWorkflows = IgnoringManagementBAndGatewayB();
        IRenderedComponent<RequestTaskMetadataEditor> editor = RenderEditor(context, userConfig, handler, WfTaskType.access, true,
            managements: [kManagementA, kManagementB]);

        List<string> managements = await Choices<Management>(editor);
        List<string> gateways = await Choices<Device>(editor);

        Assert.Multiple(() =>
        {
            Assert.That(managements, Does.Contain("Management A").And.Not.Contain("Management B"));
            Assert.That(gateways, Does.Contain("gw-a").And.Not.Contain("gw-b"));
        });
    }

    [Test]
    public async Task AccessTask_KeepsTheStoredManagementAndGatewayIgnoredInWorkflows()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(ReqDeviceInputOptions.enterInReqTask);
        await using BunitContext context = new();
        WfHandler handler = CreateHandler(WfTaskType.access, task =>
        {
            task.ManagementId = kManagementB.Id;
            task.SetDeviceList([kGatewayB.Id]);
        });
        handler.IgnoredInWorkflows = IgnoringManagementBAndGatewayB();
        IRenderedComponent<RequestTaskMetadataEditor> editor = RenderEditor(context, userConfig, handler, WfTaskType.access, true,
            managements: [kManagementA, kManagementB]);

        List<string> managements = await Choices<Management>(editor);

        Assert.Multiple(() =>
        {
            Assert.That(managements, Does.Contain("Management A").And.Contain("Management B"));
            Assert.That(editor.Instance.SelectableDevices.Select(device => device.Name), Does.Contain("gw-a").And.Contain("gw-b"));
        });
    }

    [Test]
    public async Task RuleTask_OffersAGatewayIgnoredInWorkflowsOnlyWhenItIsTheGatewayOfTheRule()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig();
        await using BunitContext context = new();
        WfHandler newTask = CreateHandler(WfTaskType.rule_delete);
        newTask.IgnoredInWorkflows = IgnoringManagementBAndGatewayB();
        WfHandler storedTask = CreateHandler(WfTaskType.rule_delete, task => task.Elements =
            [new WfReqElement { Field = ElemFieldType.rule.ToString(), DeviceId = kGatewayB.Id, RuleUid = "uid-1" }]);
        storedTask.IgnoredInWorkflows = IgnoringManagementBAndGatewayB();

        List<string> newTaskGateways = await Choices<Device>(RenderEditor(context, userConfig, newTask, WfTaskType.rule_delete, true));
        List<string> storedTaskGateways = await Choices<Device>(context.Render<RequestTaskMetadataEditor>(parameters => parameters
            .Add(parameter => parameter.WfHandler, storedTask)
            .Add(parameter => parameter.TaskType, WfTaskType.rule_delete)
            .Add(parameter => parameter.CanEditField, _ => true)));

        Assert.Multiple(() =>
        {
            Assert.That(newTaskGateways, Does.Contain("gw-a").And.Not.Contain("gw-b"));
            Assert.That(storedTaskGateways, Does.Contain("gw-a").And.Contain("gw-b"));
        });
    }

    [Test]
    public async Task RuleTask_ShowsTheGatewayOfTheRuleReadOnly()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig();
        await using BunitContext context = new();
        WfHandler handler = CreateHandler(WfTaskType.rule_delete, task => task.Elements =
            [new WfReqElement { Field = ElemFieldType.rule.ToString(), DeviceId = kGatewayB.Id, RuleUid = "uid-1" }]);

        IRenderedComponent<RequestTaskMetadataEditor> editor = RenderEditor(context, userConfig, handler, WfTaskType.rule_delete, false);

        Assert.Multiple(() =>
        {
            Assert.That(editor.FindComponents<Dropdown<Device>>(), Is.Empty);
            Assert.That(editor.FindAll("label.bg-secondary").Select(label => label.TextContent.Trim()), Does.Contain("gw-b"));
        });
    }

    [Test]
    public async Task NewInterface_OffersOwnerAndRequestingOwner()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig();
        await using BunitContext context = new();
        WfHandler handler = CreateHandler(WfTaskType.new_interface);
        IRenderedComponent<RequestTaskMetadataEditor> editor = RenderEditor(context, userConfig, handler, WfTaskType.new_interface, true);

        List<string> owners = await Choices<FwoOwner>(editor, 0);
        List<string> requestingOwners = await Choices<FwoOwner>(editor, 1);

        Assert.Multiple(() =>
        {
            Assert.That(owners.Any(owner => owner.Contains("Application A")), Is.True);
            // admins may request for every owner
            Assert.That(requestingOwners.Any(owner => owner.Contains("Application B")), Is.True);
        });
    }

    [Test]
    public async Task NewInterface_ShowsOwnerAndRequestingOwnerReadOnly()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig();
        await using BunitContext context = new();
        WfHandler handler = CreateHandler(WfTaskType.new_interface, task =>
        {
            task.Owners = [new FwoOwnerDataHelper { Owner = kOwner }];
            task.SetAddInfo(AdditionalInfoKeys.ReqOwner, kRequestingOwner.Id.ToString());
        });

        IRenderedComponent<RequestTaskMetadataEditor> editor = RenderEditor(context, userConfig, handler, WfTaskType.new_interface, false);
        List<string> labels = [.. editor.FindAll("label.bg-secondary").Select(label => label.TextContent.Trim())];

        Assert.Multiple(() =>
        {
            Assert.That(editor.FindComponents<Dropdown<FwoOwner>>(), Is.Empty);
            Assert.That(labels.Any(label => label.Contains("Application A")), Is.True);
            Assert.That(labels.Any(label => label.Contains("Application B")), Is.True);
            Assert.That(editor.Instance.CurrentRequestingOwner, Is.SameAs(kRequestingOwner));
        });
    }

    [Test]
    public async Task TimeObject_IsSelectedByItsFlowIdAndShownByItsName()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig();
        await using BunitContext editContext = new();
        await using BunitContext readOnlyContext = new();
        WfReqElement timeElement = new() { Field = ElemFieldType.time.ToString(), FlowTimeObjectId = 42, Name = "office hours" };

        IRenderedComponent<RequestTaskMetadataEditor> editor = RenderEditor(editContext, userConfig,
            CreateHandler(WfTaskType.access, task => task.Elements = [timeElement]), WfTaskType.access, true);
        WfHandler readOnlyHandler = CreateHandler(WfTaskType.access, task => task.Elements = [timeElement]);
        readOnlyHandler.ReadOnlyMode = true;
        IRenderedComponent<RequestTaskMetadataEditor> display = RenderEditor(readOnlyContext, userConfig, readOnlyHandler, WfTaskType.access, false);

        Assert.Multiple(() =>
        {
            Assert.That(editor.FindComponent<Bunit.TestDoubles.Stub<TimeObjectSelector>>().Instance.Parameters.Get(selector => selector.SelectedId), Is.EqualTo(42));
            Assert.That(editor.FindComponent<Bunit.TestDoubles.Stub<TimeObjectSelector>>().Instance.Parameters.Get(selector => selector.SelectedName), Is.EqualTo("office hours"));
            Assert.That(display.FindAll("label.bg-secondary").Select(label => label.TextContent.Trim()), Does.Contain("office hours"));
        });
    }

    [Test]
    public async Task SetDevices_SelectingAllAloneSelectsAll()
    {
        UiRequestCoverageTest.RequestCoverageUserConfig userConfig = CreateUserConfig(ReqDeviceInputOptions.enterInReqTask);
        await using BunitContext context = new();
        WfHandler handler = CreateHandler(WfTaskType.access, task => task.SetDeviceList([kGatewayA.Id]));
        IRenderedComponent<RequestTaskMetadataEditor> editor = RenderEditor(context, userConfig, handler, WfTaskType.access, true);
        Device all = editor.Instance.SelectableDevices.Single(device => device.Id == WfReqTaskBase.kAllDevicesId);

        await editor.InvokeAsync(() => editor.Instance.SetDevices([all]));

        Assert.That(editor.Instance.CurrentSelectedDevices.Select(device => device.Id), Is.EqualTo(new[] { WfReqTaskBase.kAllDevicesId }));
    }
}
