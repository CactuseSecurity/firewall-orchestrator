using FWO.Data;
using FWO.Data.Workflow;
using FWO.Ui.Services;
using NUnit.Framework;

namespace FWO.Test;

[TestFixture]
internal class AccessElementDisplayLogicTest
{
    private static readonly UiRequestWorkflowTest.RequestWorkflowUserConfig kConfig = new();
    private static readonly List<IpProtocol> kProtocols = [new() { Id = 6, Name = "tcp" }];

    [Test]
    public void DisplayNetworkObject_PrefersGroupNameThenCatalogNameThenOwnNameThenId()
    {
        List<NetworkObject> catalog = [new() { Id = 5, Name = "catalog-name", FlowNetworkObjectId = 7 }];
        AccessElementDisplayLogic logic = new(kConfig, [], 1, kProtocols, catalog, []);

        Assert.Multiple(() =>
        {
            Assert.That(logic.DisplayNetworkObject(new() { GroupName = "group", FlowNetworkObjectId = 7 }), Is.EqualTo("group"));
            Assert.That(logic.DisplayNetworkObject(new() { Name = "own", FlowNetworkObjectId = 7 }), Is.EqualTo("catalog-name"));
            Assert.That(logic.DisplayNetworkObject(new() { Name = "own", NetworkId = 5 }), Is.EqualTo("catalog-name"));
            Assert.That(logic.DisplayNetworkObject(new() { Name = "own", FlowNetworkObjectId = 8 }), Is.EqualTo("own"));
            Assert.That(logic.DisplayNetworkObject(new() { FlowNetworkObjectId = 8 }), Is.EqualTo("8"));
            Assert.That(logic.DisplayNetworkObject(new() { FlowNetworkGroupId = 9 }), Is.EqualTo("9"));
            Assert.That(logic.DisplayNetworkObject(new() { NetworkId = 10 }), Is.EqualTo("10"));
            Assert.That(logic.DisplayNetworkObject(new()), Is.Empty);
        });
    }

    [Test]
    public void DisplayNetworkService_PrefersGroupNameThenCatalogNameThenOwnNameThenId()
    {
        List<NetworkService> catalog = [new() { Id = 5, Name = "catalog-service", FlowServiceObjectId = 7 }];
        AccessElementDisplayLogic logic = new(kConfig, [], 1, kProtocols, [], catalog);

        Assert.Multiple(() =>
        {
            Assert.That(logic.DisplayNetworkService(new() { GroupName = "group", FlowServiceObjectId = 7 }), Is.EqualTo("group"));
            Assert.That(logic.DisplayNetworkService(new() { Name = "own", FlowServiceObjectId = 7 }), Is.EqualTo("catalog-service"));
            Assert.That(logic.DisplayNetworkService(new() { Name = "own", ServiceId = 5 }), Is.EqualTo("catalog-service"));
            Assert.That(logic.DisplayNetworkService(new() { Name = "own", FlowServiceObjectId = 8 }), Is.EqualTo("own"));
            Assert.That(logic.DisplayNetworkService(new() { FlowServiceObjectId = 8 }), Is.EqualTo("8"));
            Assert.That(logic.DisplayNetworkService(new() { FlowServiceGroupId = 9 }), Is.EqualTo("9"));
            Assert.That(logic.DisplayNetworkService(new() { ServiceId = 10 }), Is.EqualTo("10"));
            Assert.That(logic.DisplayNetworkService(new() { HasProtocol = false }), Is.Empty);
        });
    }

    [Test]
    public void DisplayElements_ShowTheValuesOfTheReferencedObjectTask()
    {
        WfReqTask objectTask = new()
        {
            Id = 4,
            TaskType = WfTaskType.object_create.ToString(),
            Elements =
            [
                new() { Field = ElemFieldType.source.ToString(), Name = "requested-host", IpString = "10.0.0.4", IpEnd = "10.0.0.4", RequestAction = RequestAction.create.ToString() }
            ]
        };
        WfReqTask serviceTask = new()
        {
            Id = 5,
            TaskType = WfTaskType.object_create.ToString(),
            Elements = [new() { Field = ElemFieldType.service.ToString(), Port = 8443, ProtoId = 6, RequestAction = RequestAction.create.ToString() }]
        };
        AccessElementDisplayLogic logic = new(kConfig, [objectTask, serviceTask], 1, kProtocols, [], []);

        Assert.Multiple(() =>
        {
            Assert.That(logic.DisplayNetworkElement(new() { ObjectTaskId = 4 }), Is.EqualTo("requested-host"));
            Assert.That(logic.DisplayServiceElement(new() { ObjectTaskId = 5 }),
                Is.EqualTo(DisplayBase.DisplayService(new NwServiceElement { Port = 8443, ProtoId = 6 }, kProtocols)));
        });
    }

    [Test]
    public void ElementOrigin_TellsFlowDbTicketAndManualEntryApart()
    {
        WfReqTask otherTask = new()
        {
            Id = 2,
            TaskType = WfTaskType.access.ToString(),
            Elements =
            [
                new() { Field = ElemFieldType.destination.ToString(), Name = "shared-host", IpString = "10.0.0.9" },
                new() { Field = ElemFieldType.service.ToString(), Name = "shared-service", Port = 22, ProtoId = 6 }
            ]
        };
        AccessElementDisplayLogic logic = new(kConfig, [otherTask], 1, kProtocols, [], []);
        string fromFlowDb = kConfig.GetText("FromFlowDb");
        string fromTicket = kConfig.GetText("from_ticket");
        string manually = kConfig.GetText("Manually");

        Assert.Multiple(() =>
        {
            Assert.That(logic.ElementOrigin(new NwObjectElement { FlowNetworkGroupId = 3 }), Is.EqualTo(fromFlowDb));
            Assert.That(logic.ElementOrigin(new NwObjectElement { TaskId = 2 }), Is.EqualTo(fromTicket), "an element of another task");
            Assert.That(logic.ElementOrigin(new NwObjectElement("10.0.0.9", 1) { Name = "shared-host" }), Is.EqualTo(fromTicket),
                "the same object as in another task");
            Assert.That(logic.ElementOrigin(new NwObjectElement("10.0.0.8", 1) { Name = "own-host" }), Is.EqualTo(manually));
            Assert.That(logic.ElementOrigin(new NwServiceElement { FlowServiceObjectId = 3 }), Is.EqualTo(fromFlowDb));
            Assert.That(logic.ElementOrigin(new NwServiceElement { Name = "shared-service", Port = 22, ProtoId = 6, TaskId = 1 }), Is.EqualTo(fromTicket));
            Assert.That(logic.ElementOrigin(new NwServiceElement { Name = "own-service", Port = 23, ProtoId = 6, TaskId = 1 }), Is.EqualTo(manually));
        });
    }
}
