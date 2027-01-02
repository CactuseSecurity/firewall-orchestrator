using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using FWO.Ui.Services;
using NUnit.Framework;

namespace FWO.Test;

[TestFixture]
internal sealed class PlanningImplTaskDisplayLogicTest
{
    [TestCase(WfTaskType.group_create, true, true)]
    [TestCase(WfTaskType.group_modify, true, true)]
    [TestCase(WfTaskType.group_delete, true, false)]
    [TestCase(WfTaskType.object_create, false, true)]
    public void ShowsGroupName_ForAllGroupTasksButKeepsTheNameOfADeletedGroup(WfTaskType taskType, bool showsGroupName, bool editableName)
    {
        WfImplTask implementationTask = new() { TaskType = taskType.ToString() };

        Assert.Multiple(() =>
        {
            Assert.That(PlanningImplTaskDisplayLogic.ShowsGroupName(implementationTask), Is.EqualTo(showsGroupName));
            Assert.That(PlanningImplTaskDisplayLogic.HasEditableName(implementationTask), Is.EqualTo(editableName));
        });
    }

    private static readonly List<string> kMemberIps = ["1.1.1.1", "1.1.1.2", "1.1.1.3", "1.1.1.4", "1.1.1.5", "1.1.1.6"];

    private static PlanningImplTaskDisplayLogic CreateLogic(WfHandler? handler = null, List<RuleAction>? ruleActions = null,
        List<Tracking>? trackings = null)
    {
        return new PlanningImplTaskDisplayLogic(handler ?? new WfHandler(), new SimulatedUserConfig(), ruleActions ?? [],
            trackings ?? [], [new IpProtocol { Id = 6, Name = "tcp" }]);
    }

    private static WfImplElement Source(string name, string? ip = null, string action = "create") =>
        new() { Field = ElemFieldType.source.ToString(), Name = name, IpString = ip, ImplAction = action };

    [Test]
    public void ElementsForDisplay_ShowsOnlyRequestedElementOfObjectTask()
    {
        WfImplTask task = new()
        {
            TaskType = WfTaskType.object_create.ToString(),
            ImplElements =
            [
                Source("existing", action: RequestAction.unchanged.ToString()),
                Source("created"),
                Source("second-created")
            ]
        };
        WfImplTask unmarkedTask = new()
        {
            TaskType = WfTaskType.object_create.ToString(),
            ImplElements = [Source("first", action: RequestAction.unchanged.ToString()), Source("second", action: RequestAction.unchanged.ToString())]
        };
        WfImplTask accessTask = new() { TaskType = WfTaskType.access.ToString(), ImplElements = [Source("a"), Source("b")] };

        Assert.Multiple(() =>
        {
            Assert.That(PlanningImplTaskDisplayLogic.ElementsForDisplay(task, ElemFieldType.source).Select(element => element.Name),
                Is.EqualTo(new List<string> { "created" }));
            Assert.That(PlanningImplTaskDisplayLogic.ElementsForDisplay(unmarkedTask, ElemFieldType.source).Select(element => element.Name),
                Is.EqualTo(new List<string> { "first" }));
            Assert.That(PlanningImplTaskDisplayLogic.ElementsForDisplay(accessTask, ElemFieldType.source).Count(), Is.EqualTo(2));
        });
    }

    [Test]
    public void TaskTypePredicates_ClassifyImplementationTasks()
    {
        WfImplTask groupTask = new() { TaskType = WfTaskType.group_create.ToString() };
        WfImplTask timeTask = new()
        {
            TaskType = WfTaskType.object_create.ToString(),
            ImplElements = [new WfImplElement { Field = ElemFieldType.time.ToString(), Name = "maintenance" }]
        };

        Assert.Multiple(() =>
        {
            Assert.That(PlanningImplTaskDisplayLogic.IsRuleImplementationTask(new WfImplTask { TaskType = WfTaskType.rule_delete.ToString() }), Is.True);
            Assert.That(PlanningImplTaskDisplayLogic.IsRuleTask(new WfImplTask { TaskType = WfTaskType.rule_modify.ToString() }), Is.True);
            Assert.That(PlanningImplTaskDisplayLogic.IsRuleTask(new WfImplTask { TaskType = WfTaskType.rule_delete.ToString() }), Is.False);
            Assert.That(PlanningImplTaskDisplayLogic.IsGroupTask(groupTask), Is.True);
            Assert.That(PlanningImplTaskDisplayLogic.HasFreeText(new WfImplTask { TaskType = WfTaskType.generic.ToString() }), Is.True);
            Assert.That(PlanningImplTaskDisplayLogic.HasFreeText(new WfImplTask { TaskType = WfTaskType.access.ToString() }), Is.False);
            Assert.That(PlanningImplTaskDisplayLogic.CanEditFreeText(new WfImplTask { TaskType = WfTaskType.access.ToString() }), Is.True);
            Assert.That(PlanningImplTaskDisplayLogic.CanEditFreeText(new WfImplTask { TaskType = WfTaskType.object_create.ToString() }), Is.False);
            // an empty free text is offered for adding one where the planner may, as in the list view
            Assert.That(PlanningImplTaskDisplayLogic.ShowsFreeText(new WfImplTask { TaskType = WfTaskType.access.ToString() }, true), Is.True);
            Assert.That(PlanningImplTaskDisplayLogic.ShowsFreeText(new WfImplTask { TaskType = WfTaskType.access.ToString() }, false), Is.False);
            Assert.That(PlanningImplTaskDisplayLogic.ShowsFreeText(new WfImplTask { TaskType = WfTaskType.object_create.ToString() }, true), Is.False);
            Assert.That(PlanningImplTaskDisplayLogic.ShowsFreeText(new WfImplTask { TaskType = WfTaskType.object_create.ToString(), FreeText = "kept" }, false), Is.True);
            Assert.That(PlanningImplTaskDisplayLogic.IsTimeObjectTask(timeTask), Is.True);
            Assert.That(PlanningImplTaskDisplayLogic.HasEditableName(timeTask), Is.True);
            Assert.That(PlanningImplTaskDisplayLogic.HasEditableName(groupTask), Is.True);
            Assert.That(PlanningImplTaskDisplayLogic.HasEditableName(new WfImplTask { TaskType = WfTaskType.access.ToString() }), Is.False);
        });
    }

    [Test]
    public void Names_ResolveGroupObjectAndRuleUid()
    {
        WfReqTask requestTask = new() { TaskType = WfTaskType.group_create.ToString() };
        requestTask.SetAddInfo(AdditionalInfoKeys.GrpName, "web-group");
        WfImplTask groupTask = new()
        {
            TaskType = WfTaskType.group_create.ToString(),
            ImplElements = [new WfImplElement { Field = ElemFieldType.source.ToString(), GroupName = "fallback-group" }]
        };
        WfImplTask emptyGroupTask = new() { TaskType = WfTaskType.group_create.ToString() };
        WfImplTask ruleDeleteTask = new()
        {
            TaskType = WfTaskType.rule_delete.ToString(),
            ImplElements = [new WfImplElement { Field = ElemFieldType.rule.ToString(), RuleUid = "rule-1" }]
        };
        WfImplTask timeTask = new()
        {
            TaskType = WfTaskType.object_create.ToString(),
            ImplElements = [new WfImplElement { Field = ElemFieldType.time.ToString(), Name = "maintenance" }]
        };

        Assert.Multiple(() =>
        {
            Assert.That(PlanningImplTaskDisplayLogic.GroupName(groupTask, requestTask), Is.EqualTo("fallback-group"));
            Assert.That(PlanningImplTaskDisplayLogic.GroupName(emptyGroupTask, requestTask), Is.EqualTo("web-group"));
            Assert.That(PlanningImplTaskDisplayLogic.EditableName(groupTask, requestTask), Is.EqualTo("fallback-group"));
            Assert.That(PlanningImplTaskDisplayLogic.RuleUid(ruleDeleteTask), Is.EqualTo("rule-1"));
            Assert.That(PlanningImplTaskDisplayLogic.ObjectName(timeTask), Is.EqualTo("maintenance"));
            Assert.That(PlanningImplTaskDisplayLogic.EditableName(timeTask, requestTask), Is.EqualTo("maintenance"));
        });
    }

    [Test]
    public void RuleActionAndTracking_ResolveNamesOrFallBackToIds()
    {
        PlanningImplTaskDisplayLogic logic = CreateLogic(ruleActions: [new RuleAction { Id = 4, Name = "allow" }],
            trackings: [new Tracking { Id = 9, Name = "log" }]);

        Assert.Multiple(() =>
        {
            Assert.That(logic.RuleActionName(new WfImplTask { RuleAction = 4, Tracking = 9 }), Is.EqualTo("allow"));
            Assert.That(logic.TrackingName(new WfImplTask { RuleAction = 4, Tracking = 9 }), Is.EqualTo("log"));
            Assert.That(logic.RuleActionName(new WfImplTask { RuleAction = 5 }), Is.EqualTo("5"));
            Assert.That(logic.TrackingName(new WfImplTask()), Is.Empty);
        });
    }

    [Test]
    public void NetworkDisplayRows_ExpandReferencedGroupToOneRowPerMember()
    {
        WfReqTask groupRequestTask = new()
        {
            Id = 30,
            TaskType = WfTaskType.group_create.ToString(),
            Elements = [.. kMemberIps.Select(ip => new WfReqElement { Field = ElemFieldType.source.ToString(), IpString = ip })]
        };
        groupRequestTask.SetAddInfo(AdditionalInfoKeys.GrpName, "big-group");
        WfHandler handler = new() { ActTicket = new WfTicket { Tasks = [groupRequestTask] } };
        WfImplTask accessTask = new()
        {
            TaskType = WfTaskType.access.ToString(),
            ImplElements =
            [
                new WfImplElement { Field = ElemFieldType.source.ToString(), GroupName = "big-group" },
                Source("host", "10.0.0.1/32")
            ]
        };

        List<PlanningImplElementRow> rows = CreateLogic(handler).NetworkDisplayRows(accessTask, ElemFieldType.source);

        Assert.Multiple(() =>
        {
            Assert.That(rows, Has.Count.EqualTo(kMemberIps.Count + 1));
            Assert.That(rows.Take(kMemberIps.Count).Select(row => row.Content), Is.EqualTo(kMemberIps));
            Assert.That(rows.Select(row => row.Content), Has.None.Contains(","));
            Assert.That(rows[^1].Name, Is.EqualTo("host"));
            Assert.That(rows[^1].Content, Does.Contain("10.0.0.1"));
        });
    }

    [Test]
    public void NetworkDisplayRows_ExpandCatalogGroupsWithTheResolvedMembersOfTheTicket()
    {
        WfHandler handler = new() { ActTicket = new WfTicket { Tasks = [] } };
        ApprovalTaskZoneLookup lookup = new();
        lookup.SetCatalogGroupMembers("name:AR-DB",
            [new WfReqElement { Field = ElemFieldType.source.ToString(), Name = "db-1", IpString = "10.0.1.1", IpEnd = "10.0.1.1" }]);
        WfImplTask accessTask = new()
        {
            TaskType = WfTaskType.access.ToString(),
            ImplElements = [new WfImplElement { Field = ElemFieldType.destination.ToString(), Name = "AR-Db", GroupName = "AR-Db" }]
        };

        List<PlanningImplElementRow> withLookup = new PlanningImplTaskDisplayLogic(handler, new SimulatedUserConfig(), [], [], [],
            ApprovalTaskElementDisplayMode.Resolved, lookup).NetworkDisplayRows(accessTask, ElemFieldType.destination);
        List<PlanningImplElementRow> withoutLookup = CreateLogic(handler).NetworkDisplayRows(accessTask, ElemFieldType.destination);

        Assert.Multiple(() =>
        {
            Assert.That(withLookup.Select(row => $"{row.Name}|{row.Content}"), Is.EqualTo(new List<string> { "db-1|10.0.1.1" }));
            Assert.That(withoutLookup.Select(row => row.Name), Is.EqualTo(new List<string> { "AR-Db" }));
        });
    }

    [Test]
    public void NetworkDisplayRows_ResolveGroupReferencedByObjectTaskAndLeaveOutRemovedMembers()
    {
        WfReqTask groupRequestTask = new()
        {
            Id = 31,
            TaskType = WfTaskType.group_modify.ToString(),
            Elements =
            [
                new WfReqElement { Field = ElemFieldType.source.ToString(), Name = "kept", IpString = "10.1.0.1", GroupName = "grp" },
                new WfReqElement { Field = ElemFieldType.source.ToString(), Name = "removed", IpString = "10.1.0.2", GroupName = "grp",
                    RequestAction = RequestAction.delete.ToString() }
            ]
        };
        WfHandler handler = new() { ActTicket = new WfTicket { Tasks = [groupRequestTask] } };
        WfImplTask accessTask = new()
        {
            TaskType = WfTaskType.access.ToString(),
            ImplElements = [new WfImplElement { Field = ElemFieldType.destination.ToString(), Name = "grp", ObjectTaskId = 31 }]
        };

        PlanningImplElementRow row = CreateLogic(handler).NetworkDisplayRows(accessTask, ElemFieldType.destination).Single();

        Assert.That(row, Is.EqualTo(new PlanningImplElementRow("kept", "10.1.0.1")));
    }

    [TestCase(ApprovalTaskElementDisplayMode.Resolved)]
    [TestCase(ApprovalTaskElementDisplayMode.Technical)]
    [TestCase(ApprovalTaskElementDisplayMode.UnresolvedGroups)]
    public void DisplayRows_EqualTheRowsOfTheirRequestTask(ApprovalTaskElementDisplayMode mode)
    {
        WfReqTask groupRequestTask = new()
        {
            Id = 40,
            TaskType = WfTaskType.group_create.ToString(),
            Elements =
            [
                new WfReqElement { Field = ElemFieldType.source.ToString(), Name = "member-a", IpString = "10.2.0.1", GroupName = "grp" },
                new WfReqElement { Field = ElemFieldType.source.ToString(), Name = "member-b", IpString = "10.2.0.2", GroupName = "grp" }
            ]
        };
        groupRequestTask.SetAddInfo(AdditionalInfoKeys.GrpName, "grp");
        WfReqTask accessRequestTask = new()
        {
            Id = 41,
            TaskType = WfTaskType.access.ToString(),
            Elements =
            [
                new WfReqElement { Field = ElemFieldType.source.ToString(), Name = "grp", GroupName = "grp", ObjectTaskId = 40 },
                new WfReqElement { Field = ElemFieldType.source.ToString(), IpString = "10.3.0.0/24" },
                new WfReqElement { Field = ElemFieldType.destination.ToString(), Name = "server", IpString = "10.4.0.1" },
                new WfReqElement { Field = ElemFieldType.service.ToString(), Name = "https", Port = 443, ProtoId = 6 }
            ]
        };
        WfHandler handler = new() { ActTicket = new WfTicket { Tasks = [groupRequestTask, accessRequestTask] } };
        List<IpProtocol> protocols = [new IpProtocol { Id = 6, Name = "tcp" }];
        ApprovalTaskDisplayLogic requestLogic = new(handler, new SimulatedUserConfig(), [], [], protocols, new ApprovalTaskZoneLookup(), mode);
        PlanningImplTaskDisplayLogic implLogic = new(handler, new SimulatedUserConfig(), [], [], protocols, mode);
        WfImplTask implementationTask = new(accessRequestTask, false);
        List<WfReqTask> requestTasks = [accessRequestTask];

        foreach (ElemFieldType field in kNetworkFields)
        {
            List<PlanningImplElementRow> expected = [.. requestLogic.NetworkElementRows(requestTasks, field)
                .Select(row => new PlanningImplElementRow(row.Name, row.Ip))];
            Assert.That(implLogic.NetworkDisplayRows(implementationTask, field), Is.EqualTo(expected), field.ToString());
        }
        List<PlanningImplElementRow> expectedServices = [.. requestLogic.ServiceElementRows(requestTasks, ElemFieldType.service)
            .Select(row => new PlanningImplElementRow(row.Name, row.Content))];
        Assert.That(implLogic.ServiceDisplayRows(implementationTask), Is.EqualTo(expectedServices));
    }

    private static readonly List<ElemFieldType> kNetworkFields = [ElemFieldType.source, ElemFieldType.destination];

    [Test]
    public void ToRequestElement_CopiesTheDisplayedFieldsAndFallsBackToTheCidr()
    {
        WfImplElement element = new()
        {
            Field = ElemFieldType.destination.ToString(),
            ImplAction = RequestAction.delete.ToString(),
            Name = "net",
            GroupName = "grp",
            Cidr = new Cidr("10.5.0.0/16"),
            CidrEnd = null,
            ObjectTaskId = 12,
            NetworkId = 13
        };

        WfReqElement requestElement = PlanningImplTaskDisplayLogic.ToRequestElement(element);

        Assert.Multiple(() =>
        {
            Assert.That(requestElement.Field, Is.EqualTo(ElemFieldType.destination.ToString()));
            Assert.That(requestElement.RequestAction, Is.EqualTo(RequestAction.delete.ToString()));
            Assert.That(requestElement.Name, Is.EqualTo("net"));
            Assert.That(requestElement.GroupName, Is.EqualTo("grp"));
            Assert.That(requestElement.IpString, Does.Contain("10.5.0.0"));
            Assert.That(requestElement.IpEnd, Is.Null);
            Assert.That(requestElement.ObjectTaskId, Is.EqualTo(12));
            Assert.That(requestElement.NetworkId, Is.EqualTo(13));
        });
    }

    [TestCase(ApprovalTaskElementDisplayMode.Resolved, "host", "10.0.0.1", "https", "443")]
    [TestCase(ApprovalTaskElementDisplayMode.Technical, "", "10.0.0.1", "", "443")]
    [TestCase(ApprovalTaskElementDisplayMode.UnresolvedGroups, "host", "", "", "https")]
    public void DisplayRows_FollowTheElementDisplayMode(ApprovalTaskElementDisplayMode mode, string expectedNetworkName,
        string expectedNetworkContent, string expectedServiceName, string expectedServiceContent)
    {
        WfImplTask accessTask = new()
        {
            TaskType = WfTaskType.access.ToString(),
            ImplElements =
            [
                Source("host", "10.0.0.1/32"),
                new WfImplElement { Field = ElemFieldType.service.ToString(), Name = "https", Port = 443, ProtoId = 6 }
            ]
        };
        PlanningImplTaskDisplayLogic logic = new(new WfHandler(), new SimulatedUserConfig(), [], [],
            [new IpProtocol { Id = 6, Name = "tcp" }], mode);

        PlanningImplElementRow networkRow = logic.NetworkDisplayRows(accessTask, ElemFieldType.source).Single();
        PlanningImplElementRow serviceRow = logic.ServiceDisplayRows(accessTask).Single();

        Assert.Multiple(() =>
        {
            Assert.That(logic.DisplayMode, Is.EqualTo(mode));
            Assert.That(networkRow.Name, Is.EqualTo(expectedNetworkName));
            Assert.That(networkRow.Content, expectedNetworkContent == "" ? Is.Empty : Does.Contain(expectedNetworkContent));
            Assert.That(serviceRow.Name, Is.EqualTo(expectedServiceName));
            Assert.That(serviceRow.Content, expectedServiceContent == "" ? Is.Empty : Does.Contain(expectedServiceContent));
        });
    }

    [Test]
    public void DisplayRows_UnresolvedGroupsShowGroupNameAndTheIpOfUnnamedElements()
    {
        WfReqTask groupRequestTask = new()
        {
            Id = 30,
            TaskType = WfTaskType.group_create.ToString(),
            Elements = [.. kMemberIps.Select(ip => new WfReqElement { Field = ElemFieldType.source.ToString(), IpString = ip })]
        };
        groupRequestTask.SetAddInfo(AdditionalInfoKeys.GrpName, "big-group");
        WfHandler handler = new() { ActTicket = new WfTicket { Tasks = [groupRequestTask] } };
        WfImplTask accessTask = new()
        {
            TaskType = WfTaskType.access.ToString(),
            ImplElements =
            [
                new WfImplElement { Field = ElemFieldType.source.ToString(), GroupName = "big-group" },
                new WfImplElement { Field = ElemFieldType.source.ToString(), IpString = "10.0.0.9/32" }
            ]
        };
        PlanningImplTaskDisplayLogic logic = new(handler, new SimulatedUserConfig(), [], [], [],
            ApprovalTaskElementDisplayMode.UnresolvedGroups);

        List<PlanningImplElementRow> rows = logic.NetworkDisplayRows(accessTask, ElemFieldType.source);

        Assert.Multiple(() =>
        {
            Assert.That(rows[0].Name, Is.EqualTo("big-group"));
            Assert.That(rows[0].Content, Is.Empty);
            Assert.That(rows[1].Name, Does.Contain("10.0.0.9"));
            Assert.That(rows[1].Content, Is.Empty);
        });
    }

    [Test]
    public void ServiceRowsAndContent_DisplayServiceDefinition()
    {
        WfImplTask serviceObjectTask = new()
        {
            TaskType = WfTaskType.object_create.ToString(),
            ImplElements = [new WfImplElement { Field = ElemFieldType.service.ToString(), Name = "https", Port = 443, ProtoId = 6, ImplAction = "create" }]
        };
        WfImplTask serviceGroupTask = new()
        {
            TaskType = WfTaskType.group_modify.ToString(),
            ImplElements = [new WfImplElement { Field = ElemFieldType.service.ToString(), Name = "ssh", Port = 22, ProtoId = 6, ImplAction = "delete" }]
        };
        PlanningImplTaskDisplayLogic logic = CreateLogic();

        List<PlanningImplElementRow> serviceRows = logic.ServiceDisplayRows(serviceObjectTask);
        List<PlanningImplElementRow> members = logic.GroupMemberRows(serviceGroupTask);

        Assert.Multiple(() =>
        {
            Assert.That(serviceRows.Single().Name, Is.EqualTo("https"));
            Assert.That(serviceRows.Single().Content, Does.Contain("443"));
            Assert.That(logic.ObjectContent(serviceObjectTask), Does.Contain("443"));
            Assert.That(logic.ObjectContent(new WfImplTask { TaskType = WfTaskType.object_create.ToString() }), Is.Empty);
            Assert.That(members.Single().Name, Is.EqualTo("ssh"));
            Assert.That(members.Single().Content, Does.Contain("22"));
            Assert.That(members.Single().Action, Is.EqualTo("delete"));
        });
    }

    [Test]
    public void ObjectContent_ShowsIpOfNetworkObject()
    {
        WfImplTask networkObjectTask = new()
        {
            TaskType = WfTaskType.object_create.ToString(),
            ImplElements = [Source("host", "10.0.0.1/32")]
        };

        Assert.That(CreateLogic().ObjectContent(networkObjectTask), Does.Contain("10.0.0.1"));
    }

    [Test]
    public void ToServiceElement_CopiesServiceFields()
    {
        WfImplElement serviceElement = new() { Id = 3, Field = ElemFieldType.service.ToString(), Name = "https", Port = 443, ProtoId = 6 };

        NwServiceElement converted = PlanningImplTaskDisplayLogic.ToServiceElement(serviceElement);

        Assert.Multiple(() =>
        {
            Assert.That(converted.ElemId, Is.EqualTo(3));
            Assert.That(converted.Name, Is.EqualTo("https"));
            Assert.That(converted.Port, Is.EqualTo(443));
            Assert.That(converted.HasProtocol, Is.True);
        });
    }

    [Test]
    public void ManagementAndDevices_FallBackToDeviceAndRequestTask()
    {
        Management management = new() { Id = 4, Name = "Management A" };
        Device device = new() { Id = 8, Name = "Firewall A", Management = management };
        Device otherDevice = new() { Id = 9, Name = "Firewall B", Management = new Management { Id = 5 } };
        WfReqTask requestTask = new() { ManagementId = 3 };
        PlanningImplTaskDisplayLogic logic = CreateLogic(new WfHandler { Devices = [device, otherDevice] });

        Assert.Multiple(() =>
        {
            Assert.That(logic.EffectiveManagementId(new WfImplTask { ManagementId = 9 }, requestTask), Is.EqualTo(9));
            Assert.That(logic.EffectiveManagementId(new WfImplTask { DeviceId = 8 }, requestTask), Is.EqualTo(4));
            Assert.That(logic.EffectiveManagementId(new WfImplTask(), requestTask), Is.EqualTo(3));
            Assert.That(logic.AvailableDevices(new WfImplTask { ManagementId = 4 }, requestTask), Is.EqualTo(new List<Device> { device }));
            Assert.That(logic.AvailableDevices(new WfImplTask(), new WfReqTask()), Has.Count.EqualTo(2));
            Assert.That(logic.FindDevice(9), Is.SameAs(otherDevice));
            Assert.That(logic.FindDevice(null), Is.Null);
            Assert.That(logic.DeviceName(new WfImplTask { DeviceId = 8 }, requestTask), Is.EqualTo("Firewall A"));
            Assert.That(logic.DeviceName(new WfImplTask { TaskType = WfTaskType.generic.ToString() }, requestTask), Is.Empty);
        });
    }

    [Test]
    public void AvailableManagementsAndDevices_LeaveOutWhatIsIgnoredInWorkflowsButKeepTheValuesOfTheTask()
    {
        Management management = new() { Id = 4, Name = "Management A" };
        Management ignoredManagement = new() { Id = 5, Name = "Management B" };
        Device device = new() { Id = 8, Name = "Firewall A", Management = management };
        Device ignoredDevice = new() { Id = 9, Name = "Firewall A2", Management = management };
        Device deviceOfIgnoredManagement = new() { Id = 10, Name = "Firewall B", Management = ignoredManagement };
        WfHandler handler = new()
        {
            Managements = [management, ignoredManagement],
            Devices = [device, ignoredDevice, deviceOfIgnoredManagement],
            IgnoredInWorkflows = new WorkflowIgnoreList([ignoredManagement.Id], [ignoredDevice.Id, deviceOfIgnoredManagement.Id])
        };
        PlanningImplTaskDisplayLogic logic = CreateLogic(handler);
        WfReqTask requestTask = new();

        Assert.Multiple(() =>
        {
            Assert.That(logic.AvailableManagements(new WfImplTask { ManagementId = management.Id }, requestTask),
                Is.EqualTo(new List<Management> { management }));
            Assert.That(logic.AvailableManagements(new WfImplTask { ManagementId = ignoredManagement.Id }, requestTask),
                Is.EqualTo(new List<Management> { management, ignoredManagement }), "the management of an open task stays selectable");
            Assert.That(logic.AvailableDevices(new WfImplTask { ManagementId = management.Id }, requestTask),
                Is.EqualTo(new List<Device> { device }));
            Assert.That(logic.AvailableDevices(new WfImplTask { ManagementId = management.Id, DeviceId = ignoredDevice.Id }, requestTask),
                Is.EqualTo(new List<Device> { device, ignoredDevice }), "the device of an open task stays selectable");
            Assert.That(logic.AvailableDevices(new WfImplTask(), new WfReqTask()), Is.EqualTo(new List<Device> { device }),
                "without management all gateways taking part in workflows are offered");
        });
    }

    [Test]
    public void ApplyManagementAndDevice_KeepDeviceAndManagementConsistent()
    {
        Management managementA = new() { Id = 4 };
        Management managementB = new() { Id = 5 };
        Device deviceA = new() { Id = 8, Management = managementA };
        Device deviceB = new() { Id = 9, Management = managementB };
        WfReqTask requestTask = new();
        PlanningImplTaskDisplayLogic logic = CreateLogic(new WfHandler { Devices = [deviceA, deviceB] });
        WfImplTask task = new() { ManagementId = managementA.Id, DeviceId = deviceA.Id };
        WfImplTask taskWithoutManagement = new();

        bool rejected = PlanningImplTaskDisplayLogic.ApplyDevice(task, requestTask, deviceB);
        bool accepted = PlanningImplTaskDisplayLogic.ApplyDevice(taskWithoutManagement, requestTask, deviceB);
        logic.ApplyManagement(task, requestTask, managementB);

        Assert.Multiple(() =>
        {
            Assert.That(rejected, Is.False);
            Assert.That(accepted, Is.True);
            Assert.That(taskWithoutManagement.DeviceId, Is.EqualTo(deviceB.Id));
            Assert.That(taskWithoutManagement.ManagementId, Is.EqualTo(managementB.Id));
            Assert.That(task.ManagementId, Is.EqualTo(managementB.Id));
            Assert.That(task.DeviceId, Is.Null);
        });
    }

    [Test]
    public void ApplyName_RenamesGroupMembersOrObject()
    {
        WfImplTask groupTask = new()
        {
            TaskType = WfTaskType.group_create.ToString(),
            ImplElements =
            [
                new WfImplElement { Field = ElemFieldType.source.ToString(), GroupName = "old" },
                new WfImplElement { Field = ElemFieldType.service.ToString(), GroupName = "old" }
            ]
        };
        WfImplTask objectTask = new() { TaskType = WfTaskType.object_create.ToString(), ImplElements = [Source("old-host")] };

        PlanningImplTaskDisplayLogic.ApplyName(groupTask, "new");
        PlanningImplTaskDisplayLogic.ApplyName(objectTask, "new-host");

        Assert.Multiple(() =>
        {
            Assert.That(groupTask.ImplElements.All(element => element.GroupName == "new"), Is.True);
            Assert.That(objectTask.ImplElements.Single().Name, Is.EqualTo("new-host"));
        });
    }

    [Test]
    public void TimeRestriction_ShowsNameAndValidity()
    {
        WfImplTask namedTask = new()
        {
            TargetBeginDate = new DateTime(2027, 1, 1),
            TargetEndDate = new DateTime(2027, 2, 1),
            ImplElements = [new WfImplElement { Field = ElemFieldType.time.ToString(), Name = "maintenance" }]
        };
        WfImplTask endOnlyTask = new() { TargetEndDate = new DateTime(2027, 2, 1) };
        PlanningImplTaskDisplayLogic logic = CreateLogic();

        AccessTaskFieldVisibilityConfig visible = new();
        string named = logic.TimeRestriction(namedTask, new WfReqTask(), visible);
        string endOnly = logic.TimeRestriction(endOnlyTask, new WfReqTask(), visible);

        Assert.Multiple(() =>
        {
            Assert.That(named, Does.StartWith("maintenance ("));
            Assert.That(named, Does.Contain(" - "));
            Assert.That(endOnly, Is.Not.Empty);
            Assert.That(endOnly, Does.Not.Contain(" - "));
            Assert.That(logic.TimeRestriction(new WfImplTask(), new WfReqTask(), visible), Is.Empty);
        });
    }

    [Test]
    public void TimeRestriction_ShowsTheTimeObjectNameOfTheRequestRow()
    {
        DateTime begin = new(2027, 1, 1);
        DateTime end = new(2027, 2, 1);
        WfReqTask timeObjectTask = new()
        {
            Id = 5,
            TaskType = WfTaskType.object_create.ToString(),
            Elements = [new WfReqElement { Id = 50, Field = ElemFieldType.time.ToString(), Name = "maintenance", StartTime = begin, EndTime = end }]
        };
        WfReqTask referencingTask = new()
        {
            Id = 6,
            TaskType = WfTaskType.access.ToString(),
            TargetBeginDate = begin,
            TargetEndDate = end,
            Elements = [new WfReqElement { Id = 60, Field = ElemFieldType.time.ToString(), ObjectTaskId = 5 }]
        };
        WfReqTask namedTask = new()
        {
            Id = 7,
            TaskType = WfTaskType.access.ToString(),
            Elements = [new WfReqElement { Id = 70, Field = ElemFieldType.time.ToString(), Name = "night" }]
        };
        WfHandler handler = new() { ActTicket = new WfTicket { Tasks = [timeObjectTask, referencingTask, namedTask] } };
        PlanningImplTaskDisplayLogic logic = CreateLogic(handler);
        ApprovalTaskDisplayLogic requestLogic = new(handler, new SimulatedUserConfig(), [], [], [], new ApprovalTaskZoneLookup(), false);
        AccessTaskFieldVisibilityConfig visible = new();
        WfImplTask unnamedImplTask = new()
        {
            TargetBeginDate = begin,
            TargetEndDate = end,
            ImplElements = [new WfImplElement { Field = ElemFieldType.time.ToString() }]
        };
        WfImplTask emptyNamedImplTask = new() { ImplElements = [new WfImplElement { Field = ElemFieldType.time.ToString(), Name = "" }] };

        string implementationRow = logic.TimeRestriction(unnamedImplTask, referencingTask, visible);

        Assert.Multiple(() =>
        {
            // the name of the time object another task of the ticket creates, not a name built from the dates
            Assert.That(implementationRow, Does.StartWith("maintenance ("));
            Assert.That(implementationRow, Is.EqualTo(requestLogic.TimeObjectDisplay([referencingTask], visible)));
            // an empty name of the implementation task falls back to the name of the request task
            Assert.That(logic.TimeRestriction(emptyNamedImplTask, namedTask, visible), Is.EqualTo("night"));
        });
    }

    [Test]
    public void TimeRestriction_ShowsBoundsInTheReaderZoneAndTheNameOnTheInstallationClock()
    {
        WfImplTask unnamedTask = new()
        {
            TargetBeginDate = new DateTime(2026, 7, 14, 22, 0, 0, DateTimeKind.Utc),
            TargetEndDate = new DateTime(2026, 7, 20, 21, 59, 59, DateTimeKind.Utc)
        };
        SimulatedUserConfig config = new()
        {
            InstallationTimeZone = "Europe/Berlin",
            UserTimeZone = "America/New_York",
            DateTimeFormat = "mdy",
            ReqFlowIntegration = new FlowIntegrationConfig { TimeObjectPrecision = FlowIntegrationTimePrecisionOptions.Date }.ToConfigValue()
        };
        PlanningImplTaskDisplayLogic logic = new(new WfHandler(), config, [], [], []);

        Assert.That(logic.TimeRestriction(unnamedTask, new WfReqTask(), new AccessTaskFieldVisibilityConfig()),
            Is.EqualTo("2026-07-15 - 2026-07-20 (07/14/2026 - 07/20/2026)"));
    }

    [Test]
    public void TimeRestriction_LeavesOutHiddenDates()
    {
        WfImplTask namedTask = new()
        {
            ImplElements = [new WfImplElement { Field = ElemFieldType.time.ToString(), Name = "maintenance", StartTime = new DateTime(2027, 1, 1), EndTime = new DateTime(2027, 12, 31) }]
        };
        WfImplTask unnamedTask = new() { TargetBeginDate = new DateTime(2027, 1, 1), TargetEndDate = new DateTime(2027, 12, 31) };
        // the bounds follow the reader's date format, the generated name does not
        PlanningImplTaskDisplayLogic logic = new(new WfHandler(), new SimulatedUserConfig { DateTimeFormat = "dmy" }, [], [], []);
        AccessTaskFieldVisibilityConfig endOnly = new() { ShowValidFrom = false, ShowValidTo = true };
        AccessTaskFieldVisibilityConfig beginOnly = new() { ShowValidFrom = true, ShowValidTo = false };
        AccessTaskFieldVisibilityConfig noDates = new() { ShowValidFrom = false, ShowValidTo = false };

        string namedEndOnly = logic.TimeRestriction(namedTask, new WfReqTask(), endOnly);
        string namedBeginOnly = logic.TimeRestriction(namedTask, new WfReqTask(), beginOnly);
        string unnamedEndOnly = logic.TimeRestriction(unnamedTask, new WfReqTask(), endOnly);

        Assert.Multiple(() =>
        {
            Assert.That(namedEndOnly, Does.StartWith("maintenance (").And.Contain("2027").And.Not.Contain("01.01.2027").And.Not.Contain(" - "));
            Assert.That(namedBeginOnly, Does.Contain("01.01.2027").And.Not.Contain("31.12.2027"));
            Assert.That(logic.TimeRestriction(namedTask, new WfReqTask(), noDates), Is.EqualTo("maintenance"));
            // the name built from the dates must not show the hidden begin either
            Assert.That(unnamedEndOnly, Is.Not.Empty.And.Not.Contain("2027-01-01").And.Not.Contain("01.01.2027"));
            Assert.That(logic.TimeRestriction(unnamedTask, new WfReqTask(), noDates), Is.Empty);
            // like for the request tasks, a name is built from the visible dates
            Assert.That(logic.TimeRestriction(unnamedTask, new WfReqTask(), new AccessTaskFieldVisibilityConfig()),
                Is.EqualTo("2027-01-01 00:00:00 - 2027-12-31 00:00:00 (01.01.2027 00:00:00 - 31.12.2027 00:00:00)"));
            Assert.That(unnamedEndOnly, Is.EqualTo("< 2027-12-31 00:00:00 (31.12.2027 00:00:00)"));
        });
    }

    [Test]
    public void NewTasksForDevices_CopiesTheNewTaskOncePerGateway()
    {
        WfImplElement element = new() { Field = ElemFieldType.source.ToString(), Name = "host" };
        WfImplTask newTask = new() { TaskNumber = 3, ManagementId = 4, DeviceId = 8, FreeText = "text", ImplElements = [element] };
        List<Device> devices = [new Device { Id = 8 }, new Device { Id = 9 }];

        List<WfImplTask> tasks = PlanningImplTaskDisplayLogic.NewTasksForDevices(newTask, devices, [], 4);
        List<WfImplTask> withoutGateway = PlanningImplTaskDisplayLogic.NewTasksForDevices(newTask, [], tasks, 4);

        Assert.Multiple(() =>
        {
            Assert.That(tasks.Select(task => task.DeviceId), Is.EqualTo(new List<int?> { 8, 9 }));
            Assert.That(tasks.Select(task => task.TaskNumber), Is.EqualTo(new List<int> { 3, 4 }));
            Assert.That(tasks.All(task => task.ManagementId == 4 && task.FreeText == "text"), Is.True);
            Assert.That(tasks[0].ImplElements, Is.Not.SameAs(tasks[1].ImplElements));
            Assert.That(tasks[0].ImplElements[0], Is.Not.SameAs(tasks[1].ImplElements[0]), "every task gets its own elements");
            Assert.That(tasks[1].ImplElements[0].Name, Is.EqualTo("host"));
            Assert.That(withoutGateway.Single().DeviceId, Is.Null);
            Assert.That(withoutGateway.Single(), Is.Not.SameAs(newTask));
            Assert.That(withoutGateway.Single().ManagementId, Is.EqualTo(4));
            Assert.That(withoutGateway.Single().TaskNumber, Is.EqualTo(3));
        });
    }

    [Test]
    public void NewTasksForDevices_WithoutManagement_TakesTheManagementOfEachGateway()
    {
        WfReqTask requestTask = new() { TaskType = WfTaskType.access.ToString() };
        WfImplTask newTask = new() { TaskNumber = 1, TaskType = WfTaskType.access.ToString() };
        List<Device> devices =
        [
            new Device { Id = 41, Management = new Management { Id = 4 } },
            new Device { Id = 51, Management = new Management { Id = 5 } }
        ];

        List<WfImplTask> tasks = PlanningImplTaskDisplayLogic.NewTasksForDevices(newTask, devices, [], null);
        List<WfImplTask> withoutGateway = PlanningImplTaskDisplayLogic.NewTasksForDevices(tasks[0], [], tasks, null);

        Assert.Multiple(() =>
        {
            Assert.That(tasks.Select(task => task.ManagementId), Is.EqualTo(new List<int?> { 4, 5 }));
            for (int index = 0; index < tasks.Count; index++)
            {
                bool resolved = WfImplTaskTargetManagementResolver.TryResolveManagementId(requestTask, tasks[index], devices[index], out int managementId);
                Assert.That(resolved, Is.True, $"task {index} is accepted by the provisioning");
                Assert.That(managementId, Is.EqualTo(devices[index].Management.Id));
            }
            Assert.That(withoutGateway.Single().ManagementId, Is.Null, "without gateway the management is open again");
        });
    }

    [Test]
    public void NewTasksForDevices_KeepsTheDraftsOfGatewaysStillSelected()
    {
        WfImplTask newTask = new() { TaskNumber = 2, FreeText = "from A" };
        Device gatewayA = new() { Id = 1, Management = new Management { Id = 4 } };
        Device gatewayB = new() { Id = 2, Management = new Management { Id = 4 } };
        Device gatewayC = new() { Id = 3, Management = new Management { Id = 4 } };
        List<WfImplTask> drafts = PlanningImplTaskDisplayLogic.NewTasksForDevices(newTask, [gatewayA, gatewayB], [], null);
        drafts[1].FreeText = "edited B";

        List<WfImplTask> sameSelection = PlanningImplTaskDisplayLogic.NewTasksForDevices(drafts[0], [gatewayA, gatewayB], drafts, null);
        List<WfImplTask> thirdAdded = PlanningImplTaskDisplayLogic.NewTasksForDevices(drafts[0], [gatewayA, gatewayB, gatewayC], sameSelection, null);

        Assert.Multiple(() =>
        {
            Assert.That(sameSelection.Select(task => task.FreeText), Is.EqualTo(new List<string?> { "from A", "edited B" }));
            Assert.That(thirdAdded.Select(task => task.FreeText), Is.EqualTo(new List<string?> { "from A", "edited B", "from A" }));
            Assert.That(thirdAdded.Select(task => task.TaskNumber), Is.EqualTo(new List<int> { 2, 3, 4 }));
            Assert.That(thirdAdded.Select(task => task.DeviceId), Is.EqualTo(new List<int?> { 1, 2, 3 }));
        });
    }
}
