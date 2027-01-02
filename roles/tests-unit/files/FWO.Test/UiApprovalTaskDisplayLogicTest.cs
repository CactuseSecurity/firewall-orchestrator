using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using FWO.Ui.Services;
using NetTools;
using NUnit.Framework;

namespace FWO.Test;

[TestFixture]
internal class UiApprovalTaskDisplayLogicTest
{
    [Test]
    public void RuleElementValues_ResolvesTicketObjectReferencesInEveryMode()
    {
        WfReqTask objectTask = new()
        {
            Id = 100,
            TaskType = WfTaskType.object_create.ToString(),
            Elements = [new WfReqElement
            {
                Field = ElemFieldType.source.ToString(),
                Name = "current-server",
                IpString = "192.0.2.20",
                RequestAction = RequestAction.create.ToString()
            }]
        };
        WfReqTask accessTask = new()
        {
            Id = 101,
            TaskType = WfTaskType.access.ToString(),
            Elements = [new WfReqElement
            {
                Field = ElemFieldType.source.ToString(),
                Name = "stale-server",
                IpString = "192.0.2.10",
                ObjectTaskId = objectTask.Id
            }]
        };
        WfHandler handler = new() { ActTicket = new WfTicket { Tasks = [objectTask, accessTask] } };

        List<string> resolved = GetValues(handler, accessTask, ApprovalTaskElementDisplayMode.Resolved);
        List<string> technical = GetValues(handler, accessTask, ApprovalTaskElementDisplayMode.Technical);
        List<string> unresolved = GetValues(handler, accessTask, ApprovalTaskElementDisplayMode.UnresolvedGroups);

        Assert.Multiple(() =>
        {
            Assert.That(resolved, Is.EqualTo(new List<string> { "current-server (192.0.2.20)" }));
            Assert.That(technical, Is.EqualTo(new List<string> { "192.0.2.20" }));
            Assert.That(unresolved, Is.EqualTo(new List<string> { "current-server (192.0.2.20)" }));
        });
    }

    [Test]
    public void RuleElementValues_DeduplicatesBeforeFormattingSoModesKeepObjectCount()
    {
        WfReqTask accessTask = new()
        {
            Id = 102,
            TaskType = WfTaskType.access.ToString(),
            Elements =
            [
                new WfReqElement
                {
                    Field = ElemFieldType.source.ToString(),
                    Name = "server-a",
                    IpString = "192.0.2.30"
                },
                new WfReqElement
                {
                    Field = ElemFieldType.source.ToString(),
                    Name = "server-b",
                    IpString = "192.0.2.30"
                }
            ]
        };
        WfHandler handler = new() { ActTicket = new WfTicket { Tasks = [accessTask] } };

        List<string> resolved = GetValues(handler, accessTask, ApprovalTaskElementDisplayMode.Resolved);
        List<string> technical = GetValues(handler, accessTask, ApprovalTaskElementDisplayMode.Technical);
        List<string> unresolved = GetValues(handler, accessTask, ApprovalTaskElementDisplayMode.UnresolvedGroups);

        Assert.Multiple(() =>
        {
            Assert.That(resolved, Has.Count.EqualTo(2));
            Assert.That(technical, Has.Count.EqualTo(2));
            Assert.That(unresolved, Has.Count.EqualTo(2));
        });
    }

    [Test]
    public void RuleElementValues_DoesNotExpandConcreteObjectWithMatchingGroupName()
    {
        WfReqTask groupTask = new()
        {
            Id = 103,
            TaskType = WfTaskType.group_create.ToString(),
            Elements = [new WfReqElement
            {
                Field = ElemFieldType.source.ToString(),
                GroupName = "server",
                Name = "group-member",
                IpString = "192.0.2.40"
            }]
        };
        groupTask.SetAddInfo(AdditionalInfoKeys.GrpName, "server");
        WfReqTask accessTask = new()
        {
            Id = 104,
            TaskType = WfTaskType.access.ToString(),
            Elements = [new WfReqElement
            {
                Field = ElemFieldType.source.ToString(),
                Name = "server",
                IpString = "192.0.2.41",
                FlowNetworkObjectId = 11
            }]
        };
        WfHandler handler = new() { ActTicket = new WfTicket { Tasks = [groupTask, accessTask] } };

        List<string> values = GetValues(handler, accessTask, ApprovalTaskElementDisplayMode.Resolved);

        Assert.That(values, Is.EqualTo(new List<string> { "server (192.0.2.41)" }));
    }

    [Test]
    public void MetadataAndTimeDisplay_DeduplicatesValuesAndUsesConfiguredVisibility()
    {
        DateTime begin = new(2026, 8, 1, 8, 0, 0);
        DateTime end = new(2026, 8, 1, 17, 0, 0);
        WfReqTask first = new()
        {
            Id = 110,
            TaskType = WfTaskType.access.ToString(),
            CurrentHandler = new UiUser { Name = "handler" },
            AssignedGroup = "approvers",
            ManagementId = 8,
            RuleAction = 3,
            Tracking = 4,
            Elements = [new WfReqElement
            {
                Field = ElemFieldType.time.ToString(),
                Name = "maintenance",
                StartTime = begin,
                EndTime = end
            }]
        };
        WfReqTask second = new()
        {
            Id = 111,
            TaskType = WfTaskType.access.ToString(),
            CurrentHandler = new UiUser { Name = "handler" },
            AssignedGroup = "approvers",
            ManagementId = 8,
            RuleAction = 3,
            Tracking = 4,
            Elements = [new WfReqElement
            {
                Field = ElemFieldType.time.ToString(),
                Name = "maintenance",
                StartTime = begin,
                EndTime = end
            }]
        };
        ApprovalTaskDisplayLogic logic = new(
            new WfHandler { ActTicket = new WfTicket { Tasks = [first, second] } },
            new SimulatedUserConfig { DateTimeFormat = "dmy" },
            [new RuleAction { Id = 3, Name = "allow" }],
            [new Tracking { Id = 4, Name = "log" }],
            [],
            new ApprovalTaskZoneLookup(),
            false);

        Assert.Multiple(() =>
        {
            Assert.That(logic.Handlers([first, second]), Is.EqualTo("handler"));
            Assert.That(logic.AssignedGroups([first, second]), Is.EqualTo("approvers"));
            Assert.That(logic.ManagementIds([first, second]), Is.EqualTo("8"));
            Assert.That(logic.RuleActions([first, second]), Is.EqualTo("allow"));
            Assert.That(logic.Trackings([first, second]), Is.EqualTo("log"));
            Assert.That(logic.TimeObjectDisplay([first, second], new AccessTaskFieldVisibilityConfig
            {
                ShowValidFrom = true,
                ShowValidTo = false
            }), Is.EqualTo("maintenance (01.08.2026 08:00:00)"));
        });
    }

    [Test]
    public void RuleElementValues_ExpandsTicketGroupsAndKeepsUnresolvedGroupView()
    {
        WfReqTask groupTask = new()
        {
            Id = 120,
            TaskType = WfTaskType.group_modify.ToString(),
            Elements = [new WfReqElement
            {
                Field = ElemFieldType.source.ToString(),
                GroupName = "web-group",
                Name = "web-1",
                IpString = "192.0.2.51",
                RequestAction = RequestAction.create.ToString()
            }]
        };
        groupTask.SetAddInfo(AdditionalInfoKeys.GrpName, "web-group");
        WfReqTask accessTask = new()
        {
            Id = 121,
            TaskType = WfTaskType.access.ToString(),
            Elements = [new WfReqElement
            {
                Field = ElemFieldType.source.ToString(),
                GroupName = "web-group",
                Name = "web-group",
                ObjectTaskId = groupTask.Id
            }]
        };
        WfHandler handler = new() { ActTicket = new WfTicket { Tasks = [groupTask, accessTask] } };

        List<string> resolved = GetValues(handler, accessTask, ApprovalTaskElementDisplayMode.Resolved);
        List<string> unresolved = GetValues(handler, accessTask, ApprovalTaskElementDisplayMode.UnresolvedGroups);

        Assert.Multiple(() =>
        {
            Assert.That(resolved, Does.Contain("web-1 (192.0.2.51)"));
            Assert.That(unresolved, Does.Contain("web-group"));
        });
    }

    [Test]
    public void RuleElementValues_ResolvedGroupViewOmitsMembersMarkedForDeletion()
    {
        WfReqTask groupTask = new()
        {
            Id = 122,
            TaskType = WfTaskType.group_modify.ToString(),
            Elements =
            [
                new WfReqElement
                {
                    Field = ElemFieldType.source.ToString(),
                    GroupName = "web-group",
                    Name = "old-web-1",
                    IpString = "192.0.2.52",
                    RequestAction = RequestAction.delete.ToString()
                },
                new WfReqElement
                {
                    Field = ElemFieldType.source.ToString(),
                    GroupName = "web-group",
                    Name = "new-web-1",
                    IpString = "192.0.2.53",
                    RequestAction = RequestAction.create.ToString()
                }
            ]
        };
        groupTask.SetAddInfo(AdditionalInfoKeys.GrpName, "web-group");
        WfReqTask accessTask = new()
        {
            Id = 123,
            TaskType = WfTaskType.access.ToString(),
            Elements = [new WfReqElement
            {
                Field = ElemFieldType.source.ToString(),
                GroupName = "web-group",
                Name = "web-group",
                ObjectTaskId = groupTask.Id
            }]
        };
        WfHandler handler = new() { ActTicket = new WfTicket { Tasks = [groupTask, accessTask] } };

        List<string> resolved = GetValues(handler, accessTask, ApprovalTaskElementDisplayMode.Resolved);
        List<string> technical = GetValues(handler, accessTask, ApprovalTaskElementDisplayMode.Technical);
        List<string> unresolved = GetValues(handler, accessTask, ApprovalTaskElementDisplayMode.UnresolvedGroups);

        Assert.Multiple(() =>
        {
            Assert.That(resolved, Is.EqualTo(new List<string> { "new-web-1 (192.0.2.53)" }));
            Assert.That(resolved, Does.Not.Contain("old-web-1 (192.0.2.52)"));
            Assert.That(technical, Is.EqualTo(new List<string> { "192.0.2.53" }));
            Assert.That(technical, Does.Not.Contain("192.0.2.52"));
            Assert.That(unresolved, Does.Contain("web-group"));
        });
    }

    [Test]
    public void RuleElementValues_ResolvesServicesAndTechnicalFallbacks()
    {
        WfReqTask task = new()
        {
            Id = 130,
            TaskType = WfTaskType.access.ToString(),
            Elements = [new WfReqElement
            {
                Field = ElemFieldType.service.ToString(),
                Name = "https",
                Port = 443,
                ProtoId = 6
            }]
        };
        WfHandler handler = new() { ActTicket = new WfTicket { Tasks = [task] } };
        ApprovalTaskDisplayLogic logic = new(
            handler,
            new SimulatedUserConfig(),
            [],
            [],
            [new IpProtocol { Id = 6, Name = "tcp" }],
            new ApprovalTaskZoneLookup(),
            ApprovalTaskElementDisplayMode.Technical);

        List<string> values = [.. logic.RuleElementValues([task], ElemFieldType.service)];

        Assert.That(values, Has.Count.EqualTo(1));
        Assert.That(values[0], Does.Contain("443"));
    }

    [Test]
    public void ElementRowsExposeColumnsForEachAccessDisplayMode()
    {
        WfReqTask task = new()
        {
            Id = 135,
            TaskType = WfTaskType.access.ToString(),
            Elements =
            [
                new WfReqElement
                {
                    Field = ElemFieldType.source.ToString(),
                    Name = "server",
                    IpString = "192.0.2.35"
                },
                new WfReqElement
                {
                    Field = ElemFieldType.service.ToString(),
                    Name = "https",
                    Port = 443,
                    ProtoId = 6
                }
            ]
        };
        WfHandler handler = new() { ActTicket = new WfTicket { Tasks = [task] } };
        SimulatedUserConfig config = new();

        ApprovalTaskDisplayLogic resolved = CreateDisplayLogic(handler, config, ApprovalTaskElementDisplayMode.Resolved);
        ApprovalTaskDisplayLogic technical = CreateDisplayLogic(handler, config, ApprovalTaskElementDisplayMode.Technical);
        ApprovalTaskDisplayLogic unresolved = CreateDisplayLogic(handler, config, ApprovalTaskElementDisplayMode.UnresolvedGroups);

        ApprovalTaskNetworkElementRow resolvedNetwork = resolved.NetworkElementRows([task], ElemFieldType.source).Single();
        ApprovalTaskNetworkElementRow technicalNetwork = technical.NetworkElementRows([task], ElemFieldType.source).Single();
        ApprovalTaskNetworkElementRow unresolvedNetwork = unresolved.NetworkElementRows([task], ElemFieldType.source).Single();
        ApprovalTaskServiceElementRow resolvedService = resolved.ServiceElementRows([task], ElemFieldType.service).Single();
        ApprovalTaskServiceElementRow technicalService = technical.ServiceElementRows([task], ElemFieldType.service).Single();
        ApprovalTaskServiceElementRow unresolvedService = unresolved.ServiceElementRows([task], ElemFieldType.service).Single();

        Assert.Multiple(() =>
        {
            Assert.That(resolvedNetwork, Is.EqualTo(new ApprovalTaskNetworkElementRow("server", "192.0.2.35", "")));
            Assert.That(technicalNetwork, Is.EqualTo(new ApprovalTaskNetworkElementRow("", "192.0.2.35", "")));
            Assert.That(unresolvedNetwork, Is.EqualTo(new ApprovalTaskNetworkElementRow("server", "", "")));
            Assert.That(resolvedService.Name, Is.EqualTo("https"));
            Assert.That(resolvedService.Content, Does.Contain("443"));
            Assert.That(technicalService.Name, Is.Empty);
            Assert.That(technicalService.Content, Does.Contain("443"));
            Assert.That(unresolvedService, Is.EqualTo(new ApprovalTaskServiceElementRow("", "https")));
        });
    }

    /// <summary>
    /// The approver reads the bounds on the clock of their own zone, while the generated name is the one Flow creation
    /// persists, on the installation clock.
    /// </summary>
    [Test]
    public void TimeObjectDisplay_ShowsBoundsInTheReaderZoneAndTheNameOnTheInstallationClock()
    {
        WfReqTask task = new()
        {
            Id = 141,
            TaskType = WfTaskType.access.ToString(),
            TargetBeginDate = new DateTime(2026, 7, 15, 8, 0, 0, DateTimeKind.Utc),
            TargetEndDate = new DateTime(2026, 7, 20, 16, 0, 0, DateTimeKind.Utc)
        };
        SimulatedUserConfig config = new()
        {
            InstallationTimeZone = "America/New_York",
            UserTimeZone = "Europe/Berlin",
            ReqFlowIntegration = new FlowIntegrationConfig { TimeObjectPrecision = FlowIntegrationTimePrecisionOptions.Hours }.ToConfigValue()
        };
        ApprovalTaskDisplayLogic logic = new(new WfHandler { ActTicket = new WfTicket { Tasks = [task] } }, config, [], [], [],
            new ApprovalTaskZoneLookup(), false);

        Assert.That(logic.TimeObjectDisplay([task], new AccessTaskFieldVisibilityConfig()),
            Is.EqualTo("2026-07-15 04 h - 2026-07-20 12 h (2026-07-15 10 h - 2026-07-20 18 h)"));
    }

    [Test]
    public void TimeObjectDisplay_UsesTaskDatesWhenElementIsMissingAndHonorsPrecision()
    {
        WfReqTask task = new()
        {
            Id = 140,
            TaskType = WfTaskType.access.ToString(),
            TargetBeginDate = new DateTime(2026, 8, 1, 8, 15, 30),
            TargetEndDate = new DateTime(2026, 8, 2, 17, 45, 30)
        };
        WfHandler handler = new() { ActTicket = new WfTicket { Tasks = [task] } };

        foreach ((string precision, string expected) in new List<(string precision, string expected)>
        {
            (FlowIntegrationTimePrecisionOptions.Date, "2026-08-01 - 2026-08-02 (01.08.2026 - 02.08.2026)"),
            (FlowIntegrationTimePrecisionOptions.Hours, "2026-08-01 08 h - 2026-08-02 17 h (01.08.2026 8 h - 02.08.2026 17 h)"),
            (FlowIntegrationTimePrecisionOptions.Minutes, "2026-08-01 08:15 - 2026-08-02 17:45 (01.08.2026 08:15 - 02.08.2026 17:45)"),
            (FlowIntegrationTimePrecisionOptions.Seconds, "2026-08-01 08:15:30 - 2026-08-02 17:45:30 (01.08.2026 08:15:30 - 02.08.2026 17:45:30)")
        })
        {
            SimulatedUserConfig config = new()
            {
                DateTimeFormat = "dmy",
                ReqFlowIntegration = new FlowIntegrationConfig { TimeObjectPrecision = precision }.ToConfigValue()
            };
            ApprovalTaskDisplayLogic logic = new(handler, config, [], [], [], new ApprovalTaskZoneLookup(), false);
            Assert.That(logic.TimeObjectDisplay([task], new AccessTaskFieldVisibilityConfig()), Is.EqualTo(expected));
        }
    }

    [Test]
    public void TimeObjectDisplay_BuildsTheNameFromTheVisibleDatesOnly()
    {
        WfReqTask task = new()
        {
            Id = 141,
            TaskType = WfTaskType.access.ToString(),
            TargetBeginDate = new DateTime(2027, 1, 1),
            TargetEndDate = new DateTime(2027, 2, 1)
        };
        ApprovalTaskDisplayLogic logic = new(new WfHandler { ActTicket = new WfTicket { Tasks = [task] } }, new SimulatedUserConfig(), [], [], [], new ApprovalTaskZoneLookup(), false);

        Assert.Multiple(() =>
        {
            // shown in the planning list next to a named time restriction of another task
            Assert.That(logic.TimeObjectDisplay([task], new AccessTaskFieldVisibilityConfig { ShowValidFrom = false, ShowValidTo = false }), Is.Empty);
            Assert.That(logic.TimeObjectDisplay([task], new AccessTaskFieldVisibilityConfig { ShowValidFrom = false, ShowValidTo = true }),
                Does.Not.Contain("2027-01-01").And.Not.Contain("01.01.2027").And.Contain("2027-02-01"));
        });
    }

    private static List<string> GetValues(WfHandler handler, WfReqTask task, ApprovalTaskElementDisplayMode mode)
    {
        ApprovalTaskDisplayLogic logic = new(
            handler,
            new SimulatedUserConfig(),
            [],
            [],
            [],
            new ApprovalTaskZoneLookup(),
            mode);
        return [.. logic.RuleElementValues([task], ElemFieldType.source)];
    }

    [TestCase(ApprovalTaskElementDisplayMode.Resolved)]
    [TestCase(ApprovalTaskElementDisplayMode.Technical)]
    [TestCase(ApprovalTaskElementDisplayMode.UnresolvedGroups)]
    public void NetworkElementRows_ShowZonesInEveryMode(ApprovalTaskElementDisplayMode mode)
    {
        WfReqTask groupTask = new()
        {
            Id = 120,
            TaskType = WfTaskType.group_create.ToString(),
            Elements =
            [
                new WfReqElement { Field = ElemFieldType.source.ToString(), Name = "member-internal", IpString = "10.1.0.1" },
                new WfReqElement { Field = ElemFieldType.source.ToString(), Name = "member-dmz", IpString = "172.16.0.1" }
            ]
        };
        WfReqTask accessTask = new()
        {
            Id = 121,
            TaskType = WfTaskType.access.ToString(),
            Elements =
            [
                new WfReqElement { Field = ElemFieldType.source.ToString(), Name = "grp", GroupName = "grp", ObjectTaskId = groupTask.Id },
                new WfReqElement { Field = ElemFieldType.destination.ToString(), Name = "host", IpString = "10.2.0.1" }
            ]
        };
        WfHandler handler = new() { ActTicket = new WfTicket { Tasks = [groupTask, accessTask] } };
        List<RuleAction> ruleActions = [];
        List<Tracking> trackings = [];
        List<IpProtocol> ipProtocols = [];
        ApprovalTaskDisplayLogic logic = new(handler, new SimulatedUserConfig(), ruleActions, trackings, ipProtocols,
            ApprovalTaskZoneLookupTestData.Resolve(kZones, handler.ActTicket.Tasks), mode);
        List<WfReqTask> tasks = [accessTask];

        string sourceZones = string.Join(", ", logic.NetworkElementRows(tasks, ElemFieldType.source).Select(row => row.Zone));
        string destinationZones = string.Join(", ", logic.NetworkElementRows(tasks, ElemFieldType.destination).Select(row => row.Zone));

        Assert.Multiple(() =>
        {
            Assert.That(sourceZones, Does.Contain("internal").And.Contain("dmz"));
            Assert.That(destinationZones, Is.EqualTo("internal"));
        });
    }

    [Test]
    public void NetworkElementRows_ExpandCatalogGroupsToTheirResolvedMembersExceptInTheUnresolvedGroupView()
    {
        WfReqTask groupTask = new()
        {
            Id = 130,
            TaskType = WfTaskType.group_create.ToString(),
            Elements = [new WfReqElement { Field = ElemFieldType.source.ToString(), Name = "AR-Old", FlowNetworkGroupId = 77 }]
        };
        groupTask.SetAddInfo(AdditionalInfoKeys.GrpName, "web-group");
        WfReqTask accessTask = new()
        {
            Id = 131,
            TaskType = WfTaskType.access.ToString(),
            Elements =
            [
                new WfReqElement { Field = ElemFieldType.destination.ToString(), Name = "AR-Db", GroupName = "AR-Db" },
                new WfReqElement { Field = ElemFieldType.destination.ToString(), Name = "AR-Unknown", GroupName = "AR-Unknown" },
                new WfReqElement { Field = ElemFieldType.source.ToString(), Name = "web-group", GroupName = "web-group" }
            ]
        };
        WfHandler handler = new() { ActTicket = new WfTicket { Tasks = [groupTask, accessTask] } };
        ApprovalTaskZoneLookup lookup = new();
        lookup.SetCatalogGroupMembers("name:AR-DB",
        [
            new WfReqElement { Field = ElemFieldType.source.ToString(), Name = "db-1", IpString = "10.0.1.1", IpEnd = "10.0.1.1", FlowNetworkObjectId = 31 },
            new WfReqElement { Field = ElemFieldType.source.ToString(), Name = "db-2", IpString = "10.0.1.2", IpEnd = "10.0.1.2", FlowNetworkObjectId = 32 }
        ]);
        lookup.SetCatalogGroupMembers("id:77",
            [new WfReqElement { Field = ElemFieldType.source.ToString(), Name = "old-1", IpString = "10.0.0.9", IpEnd = "10.0.0.9", FlowNetworkObjectId = 33 }]);

        List<ApprovalTaskNetworkElementRow> Rows(ApprovalTaskElementDisplayMode mode, ElemFieldType field) =>
            [.. new ApprovalTaskDisplayLogic(handler, new SimulatedUserConfig(), [], [], [], lookup, mode).NetworkElementRows([accessTask], field)];

        Assert.Multiple(() =>
        {
            Assert.That(Rows(ApprovalTaskElementDisplayMode.Resolved, ElemFieldType.destination).Select(row => $"{row.Name}|{row.Ip}"),
                Is.EqualTo(new List<string> { "db-1|10.0.1.1", "db-2|10.0.1.2", "AR-Unknown|" }));
            Assert.That(Rows(ApprovalTaskElementDisplayMode.Technical, ElemFieldType.destination).Select(row => row.Ip),
                Is.EqualTo(new List<string> { "10.0.1.1", "10.0.1.2", "" }));
            Assert.That(Rows(ApprovalTaskElementDisplayMode.UnresolvedGroups, ElemFieldType.destination).Select(row => row.Name),
                Is.EqualTo(new List<string> { "AR-Db", "AR-Unknown" }));
            Assert.That(Rows(ApprovalTaskElementDisplayMode.Resolved, ElemFieldType.source).Select(row => $"{row.Name}|{row.Ip}"),
                Is.EqualTo(new List<string> { "old-1|10.0.0.9" }), "a catalog group in a ticket group is expanded as well");
        });
    }

    [Test]
    public void NetworkElementRows_ResolveGroupsAsThePathAnalysisDoes()
    {
        WfReqTask innerGroupTask = new()
        {
            Id = 140,
            TaskType = WfTaskType.group_create.ToString(),
            Elements = [new WfReqElement { Field = ElemFieldType.source.ToString(), GroupName = "inner", Name = "app-1", IpString = "10.0.0.1", IpEnd = "10.0.0.1" }]
        };
        innerGroupTask.SetAddInfo(AdditionalInfoKeys.GrpName, "inner");
        WfReqTask outerGroupTask = new()
        {
            Id = 141,
            TaskType = WfTaskType.group_create.ToString(),
            Elements =
            [
                new WfReqElement { Field = ElemFieldType.source.ToString(), GroupName = "outer", Name = "app-2", IpString = "10.0.0.2", IpEnd = "10.0.0.2" },
                new WfReqElement { Field = ElemFieldType.source.ToString(), GroupName = "outer", Name = "inner", ObjectTaskId = 140 },
                new WfReqElement { Field = ElemFieldType.source.ToString(), GroupName = "outer", Name = "AR-Old", FlowNetworkGroupId = 77 }
            ]
        };
        outerGroupTask.SetAddInfo(AdditionalInfoKeys.GrpName, "outer");
        WfReqTask accessTask = new()
        {
            Id = 142,
            TaskType = WfTaskType.access.ToString(),
            Elements =
            [
                new WfReqElement { Field = ElemFieldType.source.ToString(), Name = "outer" },
                new WfReqElement { Field = ElemFieldType.destination.ToString(), Name = "AR-Old", GroupName = "AR-Old", FlowNetworkGroupId = 77 }
            ]
        };
        WfHandler handler = new() { ActTicket = new WfTicket { Tasks = [innerGroupTask, outerGroupTask, accessTask] } };
        ApprovalTaskZoneLookup lookup = new();
        lookup.SetCatalogGroupMembers("id:77",
            [new WfReqElement { Field = ElemFieldType.source.ToString(), Name = "old-1", IpString = "10.0.0.9", IpEnd = "10.0.0.9", FlowNetworkObjectId = 33 }]);

        List<string> Rows(ElemFieldType field) =>
            [.. new ApprovalTaskDisplayLogic(handler, new SimulatedUserConfig(), [], [], [], lookup, ApprovalTaskElementDisplayMode.Resolved)
                .NetworkElementRows([accessTask], field).Select(row => $"{row.Name}|{row.Ip}")];

        Assert.Multiple(() =>
        {
            Assert.That(Rows(ElemFieldType.source), Is.EqualTo(new List<string> { "app-2|10.0.0.2", "app-1|10.0.0.1", "old-1|10.0.0.9" }),
                "the group named without group name, with its nested ticket and catalog groups");
            Assert.That(Rows(ElemFieldType.destination), Is.EqualTo(new List<string> { "old-1|10.0.0.9" }),
                "the catalog group, not the ticket group containing it");
        });
    }

    [Test]
    public void ServiceElementRows_ResolveGroupsAsTheNetworkGroupsAre()
    {
        string service = ElemFieldType.service.ToString();
        WfReqTask innerGroupTask = new()
        {
            Id = 150,
            TaskType = WfTaskType.group_create.ToString(),
            Elements = [new WfReqElement { Field = service, GroupName = "inner-svc", Name = "ntp", Port = 123, ProtoId = 17 }]
        };
        innerGroupTask.SetAddInfo(AdditionalInfoKeys.GrpName, "inner-svc");
        WfReqTask outerGroupTask = new()
        {
            Id = 151,
            TaskType = WfTaskType.group_modify.ToString(),
            Elements =
            [
                new WfReqElement { Field = service, GroupName = "outer-svc", Name = "outer-svc" },
                new WfReqElement { Field = service, GroupName = "outer-svc", Name = "https", Port = 443, ProtoId = 6 },
                new WfReqElement { Field = service, GroupName = "outer-svc", Name = "dns", Port = 53, ProtoId = 17, RequestAction = RequestAction.delete.ToString() },
                new WfReqElement { Field = service, GroupName = "outer-svc", Name = "inner-svc", ObjectTaskId = 150 },
                new WfReqElement { Field = service, GroupName = "outer-svc", Name = "Infra", FlowServiceGroupId = 88 }
            ]
        };
        outerGroupTask.SetAddInfo(AdditionalInfoKeys.GrpName, "outer-svc");
        WfReqTask accessTask = new()
        {
            Id = 152,
            TaskType = WfTaskType.access.ToString(),
            Elements =
            [
                new WfReqElement { Field = service, Name = "outer-svc" },
                new WfReqElement { Field = service, Name = "Infra", GroupName = "Infra", FlowServiceGroupId = 88 },
                new WfReqElement { Field = service, Name = "Unknown", GroupName = "Unknown", FlowServiceGroupId = 89 }
            ]
        };
        WfHandler handler = new() { ActTicket = new WfTicket { Tasks = [innerGroupTask, outerGroupTask, accessTask] } };
        ApprovalTaskZoneLookup lookup = new();
        lookup.SetCatalogServiceGroupMembers("id:88", [new WfReqElement { Field = service, Name = "ldaps", Port = 636, ProtoId = 6, FlowServiceObjectId = 34 }]);
        List<IpProtocol> protocols = [new() { Id = 6, Name = "tcp" }, new() { Id = 17, Name = "udp" }];

        List<ApprovalTaskServiceElementRow> Rows(ApprovalTaskElementDisplayMode mode) =>
            [.. new ApprovalTaskDisplayLogic(handler, new SimulatedUserConfig(), [], [], protocols, lookup, mode)
                .ServiceElementRows([accessTask], ElemFieldType.service)];

        List<ApprovalTaskServiceElementRow> resolved = Rows(ApprovalTaskElementDisplayMode.Resolved);
        List<ApprovalTaskServiceElementRow> technical = Rows(ApprovalTaskElementDisplayMode.Technical);
        List<ApprovalTaskServiceElementRow> unresolved = Rows(ApprovalTaskElementDisplayMode.UnresolvedGroups);

        Assert.Multiple(() =>
        {
            Assert.That(resolved.Select(row => row.Name), Is.EqualTo(new List<string> { "https", "ntp", "ldaps", "Unknown" }),
                "the group named without group name, with its nested ticket and catalog groups, the same catalog group once, and a catalog group kept by name");
            Assert.That(technical.Select(row => row.Name), Is.All.Empty);
            Assert.That(technical.Take(3).Select(row => row.Content), Is.EqualTo(new List<string>
                {
                    DisplayBase.DisplayService(new NwServiceElement { Port = 443, ProtoId = 6 }, protocols),
                    DisplayBase.DisplayService(new NwServiceElement { Port = 123, ProtoId = 17 }, protocols),
                    DisplayBase.DisplayService(new NwServiceElement { Port = 636, ProtoId = 6 }, protocols)
                }));
            Assert.That(unresolved.Select(row => row.Content), Is.EqualTo(new List<string> { "outer-svc", "Infra", "Unknown" }));
        });
    }

    private static readonly IPAddressRange[] kInternalRanges = [IPAddressRange.Parse("10.0.0.0/8")];
    private static readonly IPAddressRange[] kDmzRanges = [IPAddressRange.Parse("172.16.0.0/12")];
    private static readonly List<NetworkZone> kZones =
    [
        new NetworkZone { Name = "internal", IPRanges = kInternalRanges },
        new NetworkZone { Name = "dmz", IPRanges = kDmzRanges }
    ];

    private static ApprovalTaskDisplayLogic CreateDisplayLogic(WfHandler handler, SimulatedUserConfig config,
        ApprovalTaskElementDisplayMode mode) => new(handler, config, [], [], [new IpProtocol { Id = 6, Name = "tcp" }], new ApprovalTaskZoneLookup(), mode);
}
