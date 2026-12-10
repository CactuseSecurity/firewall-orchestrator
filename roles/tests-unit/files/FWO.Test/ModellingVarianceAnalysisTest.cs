using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Modelling;
using FWO.Data.Report;
using FWO.Data.Workflow;
using FWO.Services;
using FWO.Services.Modelling;
using FWO.Services.Workflow;
using NUnit.Framework;
using System.Reflection;
using NUnit.Framework.Legacy;

namespace FWO.Test
{
    [TestFixture]
    internal class ModellingVarianceAnalysisTest
    {
        const string stdRecogOpt = "{\"nwRegardIp\":true,\"nwRegardName\":false,\"nwRegardGroupName\":false,\"nwResolveGroup\":false,\"nwSeparateGroupAnalysis\":true,\"svcRegardPortAndProt\":true,\"svcRegardName\":false,\"svcRegardGroupName\":false,\"svcResolveGroup\":true,\"svcSplitPortRanges\":true}";
        const string oppRecogOpt = "{\"nwRegardIp\":false,\"nwRegardName\":true,\"nwRegardGroupName\":true,\"nwResolveGroup\":true,\"nwSeparateGroupAnalysis\":false,\"svcRegardPortAndProt\":false,\"svcRegardName\":true,\"svcRegardGroupName\":true,\"svcResolveGroup\":false,\"svcSplitPortRanges\":false}";
        const string noIpRecogOpt = "{\"nwRegardIp\":false,\"nwRegardName\":true,\"nwRegardGroupName\":false,\"nwResolveGroup\":false,\"nwSeparateGroupAnalysis\":true,\"svcRegardPortAndProt\":true,\"svcRegardName\":false,\"svcRegardGroupName\":false,\"svcResolveGroup\":true,\"svcSplitPortRanges\":true}";
        const string nameAndIpRecogOpt = "{\"nwRegardIp\":true,\"nwRegardName\":true,\"nwRegardGroupName\":false,\"nwResolveGroup\":false,\"nwSeparateGroupAnalysis\":true,\"svcRegardPortAndProt\":true,\"svcRegardName\":false,\"svcRegardGroupName\":false,\"svcResolveGroup\":true,\"svcSplitPortRanges\":true}";
        const string grpNameRecogOpt = "{\"nwRegardIp\":true,\"nwRegardName\":false,\"nwRegardGroupName\":true,\"nwResolveGroup\":false,\"nwSeparateGroupAnalysis\":true,\"svcRegardPortAndProt\":true,\"svcRegardName\":false,\"svcRegardGroupName\":false,\"svcResolveGroup\":true,\"svcSplitPortRanges\":true}";

        static readonly SimulatedUserConfig userConfig = new()
        {
            ModNamingConvention = "{\"networkAreaRequired\":true,\"fixedPartLength\":4,\"freePartLength\":5,\"networkAreaPattern\":\"NA\",\"appRolePattern\":\"AR\"}",
            CreateAppZones = true,
            RuleRecognitionOption = stdRecogOpt,
            ModSpecUserAreas = "[{\"area_id\":1,\"use_in_src\":true,\"use_in_dst\":false}, {\"area_id\":3,\"use_in_src\":true,\"use_in_dst\":true}]",
            ModRolloutNatHeuristic = false
        };
        static readonly ModellingVarianceAnalysisTestApiConn varianceAnalysisApiConnection = new();
        static readonly ExtStateTestApiConn extStateApiConnection = new();
        readonly ExtStateHandler extStateHandler = new(extStateApiConnection);
        static readonly FwoOwner Application = new() { Id = 1, Name = "App1" };

        static readonly ModellingAppServer AS1 = new() { Id = 1, Name = "AppServerUnchanged", Ip = "1.2.3.4" };
        static readonly ModellingAppServer AS2 = new() { Id = 2, Name = "AppServerNew1/32", Ip = "1.1.1.1", IpEnd = "1.1.1.1" };
        static readonly ModellingAppServer AS3 = new() { Id = 3, Name = "AppServerNew2", Ip = "2.2.2.2", IpEnd = "2.2.2.2" };

        static readonly ModellingAppRole AR1 = new() { Id = 1, Name = "AppRole1", IdString = "AR504711-001", AppServers = [new() { Content = AS1 }, new() { Content = AS2 }] };
        static readonly ModellingAppRole AR2 = new() { Id = 2, Name = "AppRole2", IdString = "AR504711-002", AppServers = [new() { Content = AS3 }] };
        static readonly ModellingAppRole AR3 = new() { Id = 3, Name = "AppRole3", IdString = "AR504711-003", AppServers = [new() { Content = AS1 }] };

        static readonly List<string> kRequestedNatOfConnection6 = ["NAT: To x.x.x.x"];
        static readonly ModellingService Svc1 = new() { Id = 1, Name = "Service1", Port = 1000, PortEnd = 2000, ProtoId = 6 };
        static readonly ModellingService Svc2 = new() { Id = 2, Name = "Service2", Port = 4000, ProtoId = 6 };
        // Distinct object but port/protocol-equal to Svc1, so the comparer treats both as the same service.
        static readonly ModellingService Svc1Duplicate = new() { Id = 101, Name = "Service1Duplicate", Port = 1000, PortEnd = 2000, ProtoId = 6 };

        static readonly ModellingServiceGroup SvcGrp1 = new() { Id = 1, Name = "SvcGrp1", Services = [new() { Content = Svc2 }] };

        static readonly ModellingConnection Connection1 = new()
        {
            Id = 1,
            Name = "Conn1",
            SourceAppRoles = [new() { Content = AR1 }],
            DestinationAppRoles = [new() { Content = AR2 }],
            DestinationAppServers = [new() { Content = AS1 }],
            ServiceGroups = [new() { Content = SvcGrp1 }],
            Services = [new() { Content = Svc1 }]
        };
        static readonly ModellingConnection Connection2 = new()
        {
            Id = 2,
            Name = "Conn2",
            SourceAppServers = [new() { Content = AS1 }],
            DestinationAppRoles = [new() { Content = AR3 }],
            Services = [new() { Content = Svc1 }]
        };
        static readonly ModellingConnection Connection3 = new()
        {
            Id = 3,
            Name = "Conn3",
            Services = [new() { Content = Svc2 }]
        };
        static readonly ModellingConnection Connection4 = new()
        {
            Id = 4,
            Name = "Conn4",
            SourceAppRoles = [new() { Content = AR1 }],
            SourceAppServers = [new() { Content = AS1 }],
            DestinationAppRoles = [new() { Content = AR3 }],
            Services = [new() { Content = Svc1 }],
            ExtraConfigs = [ new(){ ExtraConfigType = "IDA_user", ExtraConfigText = "SpecObj1" },
                            new(){ ExtraConfigType = "IDA_user", ExtraConfigText = "SpecObj2" },
                            new(){ ExtraConfigType = "IDA_user", ExtraConfigText = "SpecObj3" } ]
        };
        static readonly ModellingConnection Connection5 = new()
        {
            Id = 5,
            Name = "Conn5",
            SourceAppRoles = [new() { Content = AR1 }],
            SourceAppServers = [new() { Content = AS1 }],
            DestinationAppRoles = [new() { Content = AR3 }],
            Services = [new() { Content = Svc1 }],
            ExtraConfigs = [ new(){ ExtraConfigType = "IDA-user", ExtraConfigText = "SpecObj1" },
                            new(){ ExtraConfigType = "IDA_user", ExtraConfigText = "SpecObj2" } ]
        };

        static readonly ModellingConnection Connection6 = new()
        {
            Id = 6,
            Name = "Conn6",
            SourceAppRoles = [new() { Content = AR1 }],
            DestinationAppServers = [new() { Content = AS1 }],
            Services = [new() { Content = Svc1 }],
            ExtraConfigs = [new() { ExtraConfigType = "NAT", ExtraConfigText = "To x.x.x.x" }]
        };

        static readonly ModellingConnection Connection7 = new()
        {
            Id = 7,
            Name = "Conn7",
            SourceAppRoles = [new() { Content = AR1 }],
            DestinationAppServers = [new() { Content = AS1 }],
            Services = [new() { Content = Svc1 }],
            ExtraConfigs = [new() { ExtraConfigType = "NAT", ExtraConfigText = "To x.x.x.x" }]
        };


        [SetUp]
        public void Initialize()
        {
        }

        [Test]
        public async Task TestGetSuccessfulRequestState()
        {
            ModellingVarianceAnalysis varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, userConfig, Application, DefaultInit.DoNothing);

            ClassicAssert.AreEqual("Last successful: 1967-01-10 08:00:00, Implemented: 2025-06-26 08:00:00, Walter", await varianceAnalysis.GetSuccessfulRequestState());
        }

        [Test]
        public async Task TestCheckExistingAppZone_FoundWithoutVariance()
        {
            ModellingVarianceAnalysis varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, userConfig, Application, DefaultInit.DoNothing);
            await varianceAnalysis.AnalyseModelledConnectionsForRequest([]);

            (bool appZoneFound, List<ModellingAppZone?> mgtsWithVariance) = await varianceAnalysis.CheckExistingAppZone();

            ClassicAssert.IsTrue(appZoneFound);
            ClassicAssert.AreEqual(0, mgtsWithVariance.Count);
        }

        [Test]
        public async Task TestAnalyseModelledConnectionsForRequest()
        {
            List<ModellingConnection> Connections = [Connection1, Connection6];
            ModellingVarianceAnalysis varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, userConfig, Application, DefaultInit.DoNothing);
            List<WfReqTask> TaskList = await varianceAnalysis.AnalyseModelledConnectionsForRequest(Connections);

            ClassicAssert.AreEqual(10, TaskList.Count);

            ClassicAssert.AreEqual(WfTaskType.group_modify.ToString(), TaskList[0].TaskType);
            ClassicAssert.AreEqual("{\"GrpName\":\"AZ4711\",\"GrpType\":\"AppZone\",\"AppRoleId\":\"3\"}", TaskList[0].AdditionalInfo);
            ClassicAssert.AreEqual("modify", TaskList[0].RequestAction);
            ClassicAssert.AreEqual(1, TaskList[0].TaskNumber);
            ClassicAssert.AreEqual("Update AppZone: AZ4711: Add Members", TaskList[0].Title);
            ClassicAssert.AreEqual(4, TaskList[0].Elements.Count);
            ClassicAssert.AreEqual("AppServerNew1_32", TaskList[0].Elements[0].Name);
            ClassicAssert.AreEqual("AppServerNew2", TaskList[0].Elements[1].Name);
            ClassicAssert.AreEqual("AppServerUnchanged", TaskList[0].Elements[2].Name);
            ClassicAssert.AreEqual("AZ4711", TaskList[0].Elements[0].GroupName);
            ClassicAssert.AreEqual("create", TaskList[0].Elements[0].RequestAction);
            ClassicAssert.AreEqual("1.1.1.1/32", TaskList[0].Elements[0].IpString);
            ClassicAssert.AreEqual("1.1.1.1/32", TaskList[0].Elements[0].IpEnd);
            ClassicAssert.AreEqual("create", TaskList[0].Elements[1].RequestAction);
            ClassicAssert.AreEqual("2.2.2.2/32", TaskList[0].Elements[1].IpString);
            ClassicAssert.AreEqual("2.2.2.2/32", TaskList[0].Elements[1].IpEnd);
            ClassicAssert.AreEqual("source", TaskList[0].Elements[0].Field);
            ClassicAssert.AreEqual("unchanged", TaskList[0].Elements[2].RequestAction);
            ClassicAssert.AreEqual("1.2.3.4", TaskList[0].Elements[2].IpString);
            ClassicAssert.AreEqual("unchanged", TaskList[0].Elements[3].RequestAction);
            ClassicAssert.AreEqual("1.0.0.0", TaskList[0].Elements[3].IpString);

            ClassicAssert.AreEqual(WfTaskType.group_modify.ToString(), TaskList[1].TaskType);
            ClassicAssert.AreEqual("{\"GrpName\":\"AR504711-001\",\"GrpType\":\"AppRole\",\"AppRoleId\":\"1\"}", TaskList[1].AdditionalInfo);
            ClassicAssert.AreEqual("modify", TaskList[1].RequestAction);
            ClassicAssert.AreEqual(2, TaskList[1].TaskNumber);
            ClassicAssert.AreEqual("Update AppRole: AR504711-001: Add Members", TaskList[1].Title);
            ClassicAssert.AreEqual(1, TaskList[1].ManagementId);
            ClassicAssert.AreEqual("Checkpoint1", TaskList[1].OnManagement?.Name);
            ClassicAssert.AreEqual(3, TaskList[1].Elements.Count);
            ClassicAssert.AreEqual("AppServerNew1/32", TaskList[1].Elements[0].Name);
            ClassicAssert.AreEqual("AR504711-001", TaskList[1].Elements[0].GroupName);
            ClassicAssert.AreEqual("1.1.1.1", TaskList[1].Elements[0].IpString);
            ClassicAssert.AreEqual("source", TaskList[1].Elements[0].Field);
            ClassicAssert.AreEqual("addAfterCreation", TaskList[1].Elements[0].RequestAction);
            ClassicAssert.AreEqual("AppServerUnchanged", TaskList[1].Elements[1].Name);
            ClassicAssert.AreEqual("AR504711-001", TaskList[1].Elements[1].GroupName);
            ClassicAssert.AreEqual("1.2.3.4", TaskList[1].Elements[1].IpString);
            ClassicAssert.AreEqual("source", TaskList[1].Elements[1].Field);
            ClassicAssert.AreEqual("unchanged", TaskList[1].Elements[1].RequestAction);
            ClassicAssert.AreEqual("AppServerOld", TaskList[1].Elements[2].Name);
            ClassicAssert.AreEqual("AR504711-001", TaskList[1].Elements[2].GroupName);
            ClassicAssert.AreEqual("1.0.0.0", TaskList[1].Elements[2].IpString);
            ClassicAssert.AreEqual("source", TaskList[1].Elements[2].Field);
            ClassicAssert.AreEqual("unchanged", TaskList[1].Elements[2].RequestAction);

            ClassicAssert.AreEqual(WfTaskType.group_create.ToString(), TaskList[2].TaskType);
            ClassicAssert.AreEqual("{\"GrpName\":\"AR504711-002\",\"GrpType\":\"AppRole\",\"AppRoleId\":\"2\"}", TaskList[2].AdditionalInfo);
            ClassicAssert.AreEqual("create", TaskList[2].RequestAction);
            ClassicAssert.AreEqual(3, TaskList[2].TaskNumber);
            ClassicAssert.AreEqual("New AppRole: AR504711-002", TaskList[2].Title);
            ClassicAssert.AreEqual(1, TaskList[2].Elements.Count);
            ClassicAssert.AreEqual("AppServerNew2", TaskList[2].Elements[0].Name);
            ClassicAssert.AreEqual("AR504711-002", TaskList[2].Elements[0].GroupName);
            ClassicAssert.AreEqual("2.2.2.2", TaskList[2].Elements[0].IpString);
            ClassicAssert.AreEqual("2.2.2.2", TaskList[2].Elements[0].IpEnd);
            ClassicAssert.AreEqual("source", TaskList[2].Elements[0].Field);
            ClassicAssert.AreEqual("addAfterCreation", TaskList[2].Elements[0].RequestAction);

            ClassicAssert.AreEqual(WfTaskType.access.ToString(), TaskList[3].TaskType);
            Assert.That(TaskList[3].GetAddInfoValue(AdditionalInfoKeys.ConnId), Is.EqualTo("6"));
            Assert.That(ModellingRequestExtraConfigs.Read(TaskList[3], AdditionalInfoKeys.ExtraConfigs)?.Select(config => config.Display()),
                Is.EqualTo(kRequestedNatOfConnection6), "the extra configurations are saved with the request task as requested");
            Assert.That(ModellingRequestExtraConfigs.Read(TaskList[3], AdditionalInfoKeys.InterfaceExtraConfigs), Is.Empty);
            ClassicAssert.AreEqual(1, TaskList[3].Comments.Count);
            ClassicAssert.AreEqual("FWOC6, Implementation Instructions: NAT: To x.x.x.x", TaskList[3].Comments[0].Comment.CommentText);
            ClassicAssert.AreEqual("create", TaskList[3].RequestAction);
            ClassicAssert.AreEqual(4, TaskList[3].TaskNumber);
            ClassicAssert.AreEqual("New Connection: Conn6 (FWOC6)", TaskList[3].Title);
            ClassicAssert.AreEqual(1, TaskList[3].Owners.Count);
            ClassicAssert.AreEqual("App1", TaskList[3].Owners[0].Owner.Name);
            ClassicAssert.AreEqual(3, TaskList[3].Elements.Count);
            ClassicAssert.AreEqual(null, TaskList[3].Elements[0].Name);
            ClassicAssert.AreEqual("AR504711-001", TaskList[3].Elements[0].GroupName);
            ClassicAssert.AreEqual(null, TaskList[3].Elements[0].IpString);
            ClassicAssert.AreEqual("source", TaskList[3].Elements[0].Field);
            ClassicAssert.AreEqual("create", TaskList[3].Elements[0].RequestAction);
            ClassicAssert.AreEqual("AppServerUnchanged", TaskList[3].Elements[1].Name);
            ClassicAssert.AreEqual(null, TaskList[3].Elements[1].GroupName);
            ClassicAssert.AreEqual("1.2.3.4", TaskList[3].Elements[1].IpString);
            ClassicAssert.AreEqual("destination", TaskList[3].Elements[1].Field);
            ClassicAssert.AreEqual("create", TaskList[3].Elements[1].RequestAction);
            ClassicAssert.AreEqual("Service1", TaskList[3].Elements[2].Name);
            ClassicAssert.AreEqual(null, TaskList[3].Elements[2].GroupName);
            ClassicAssert.AreEqual(6, TaskList[3].Elements[2].ProtoId);
            ClassicAssert.AreEqual(1000, TaskList[3].Elements[2].Port);
            ClassicAssert.AreEqual(2000, TaskList[3].Elements[2].PortEnd);
            ClassicAssert.AreEqual("service", TaskList[3].Elements[2].Field);
            ClassicAssert.AreEqual("create", TaskList[3].Elements[2].RequestAction);

            ClassicAssert.AreEqual(WfTaskType.rule_modify.ToString(), TaskList[4].TaskType);
            ClassicAssert.AreEqual("Change Rule: FWOC1", TaskList[4].Title);
            ClassicAssert.AreEqual(WfTaskType.rule_modify.ToString(), TaskList[5].TaskType);
            ClassicAssert.AreEqual("Change Rule: FWOC1again", TaskList[5].Title);

            ClassicAssert.AreEqual(WfTaskType.rule_delete.ToString(), TaskList[6].TaskType);
            ClassicAssert.AreEqual("Delete Rule: xxxFWOC2yyy", TaskList[6].Title);
            ClassicAssert.AreEqual(WfTaskType.rule_delete.ToString(), TaskList[7].TaskType);
            ClassicAssert.AreEqual("Delete Rule: FWOC4", TaskList[7].Title);

            ClassicAssert.AreEqual(WfTaskType.group_modify.ToString(), TaskList[8].TaskType);
            ClassicAssert.AreEqual("{\"GrpName\":\"AZ4711\",\"GrpType\":\"AppZone\",\"AppRoleId\":\"3\"}", TaskList[8].AdditionalInfo);
            ClassicAssert.AreEqual("modify", TaskList[8].RequestAction);
            ClassicAssert.AreEqual(4, TaskList[8].Elements.Count);
            ClassicAssert.AreEqual("AppServerOld", TaskList[8].Elements[0].Name);
            ClassicAssert.AreEqual("delete", TaskList[8].Elements[0].RequestAction);
            ClassicAssert.AreEqual("AppServerUnchanged", TaskList[8].Elements[1].Name);
            ClassicAssert.AreEqual("unchanged", TaskList[8].Elements[1].RequestAction);
            ClassicAssert.AreEqual("AppServerNew1_32", TaskList[8].Elements[2].Name);
            ClassicAssert.AreEqual("unchanged", TaskList[8].Elements[2].RequestAction);
            ClassicAssert.AreEqual("AppServerNew2", TaskList[8].Elements[3].Name);

            ClassicAssert.AreEqual(WfTaskType.group_modify.ToString(), TaskList[9].TaskType);
            ClassicAssert.AreEqual("{\"GrpName\":\"AR504711-001\",\"GrpType\":\"AppRole\",\"AppRoleId\":\"1\"}", TaskList[9].AdditionalInfo);
            ClassicAssert.AreEqual("modify", TaskList[9].RequestAction);
            ClassicAssert.AreEqual(10, TaskList[9].TaskNumber);
            ClassicAssert.AreEqual("Update AppRole: AR504711-001: Remove Members", TaskList[9].Title);
            ClassicAssert.AreEqual(1, TaskList[9].ManagementId);
            ClassicAssert.AreEqual("Checkpoint1", TaskList[9].OnManagement?.Name);
            ClassicAssert.AreEqual(3, TaskList[9].Elements.Count);
            ClassicAssert.AreEqual("AppServerOld", TaskList[9].Elements[0].Name);
            ClassicAssert.AreEqual("AR504711-001", TaskList[9].Elements[0].GroupName);
            ClassicAssert.AreEqual("1.0.0.0", TaskList[9].Elements[0].IpString);
            ClassicAssert.AreEqual("source", TaskList[9].Elements[0].Field);
            ClassicAssert.AreEqual("delete", TaskList[9].Elements[0].RequestAction);
            ClassicAssert.AreEqual("AppServerUnchanged", TaskList[9].Elements[1].Name);
            ClassicAssert.AreEqual("AR504711-001", TaskList[9].Elements[1].GroupName);
            ClassicAssert.AreEqual("1.2.3.4", TaskList[9].Elements[1].IpString);
            ClassicAssert.AreEqual("source", TaskList[9].Elements[1].Field);
            ClassicAssert.AreEqual("unchanged", TaskList[9].Elements[1].RequestAction);
            ClassicAssert.AreEqual("AppServerNew1/32", TaskList[9].Elements[2].Name);
            ClassicAssert.AreEqual("AR504711-001", TaskList[9].Elements[2].GroupName);
            ClassicAssert.AreEqual("1.1.1.1", TaskList[9].Elements[2].IpString);
            ClassicAssert.AreEqual("source", TaskList[9].Elements[2].Field);
            ClassicAssert.AreEqual("unchanged", TaskList[9].Elements[2].RequestAction);
        }

        /// <summary>Checks that access tasks carry the common-service marker and the application ID used for positioning.</summary>
        [Test]
        public async Task TestAnalyseModelledConnectionsForRequest_CarriesCommonServiceMarkerAndAppId()
        {
            FwoOwner app = new() { Id = 1, Name = "App1", ExtAppId = "APP-0042" };
            ModellingConnection ordinaryConnection = new()
            {
                Id = 74,
                Name = "Ordinary connection",
                App = app,
                IsCommonService = false,
                SourceAppServers = [new() { Content = AS1 }],
                DestinationAppServers = [new() { Content = AS2 }],
                Services = [new() { Content = Svc1 }]
            };
            ModellingConnection commonServiceConnection = new(ordinaryConnection)
            {
                Id = 75,
                Name = "Common service connection",
                IsCommonService = true
            };
            ModellingVarianceAnalysis analysis = new(new ModellingVarianceAnalysisTestApiConn(), extStateHandler, userConfig, app, DefaultInit.DoNothing);

            List<WfReqTask> tasks = await analysis.AnalyseModelledConnectionsForRequest([ordinaryConnection, commonServiceConnection]);

            WfReqTask ordinaryTask = tasks.Single(task => task.TaskType == nameof(WfTaskType.access)
                && task.GetAddInfoValue(AdditionalInfoKeys.ConnId) == "74");
            WfReqTask commonServiceTask = tasks.Single(task => task.TaskType == nameof(WfTaskType.access)
                && task.GetAddInfoValue(AdditionalInfoKeys.ConnId) == "75");
            List<string> expectedOwnerAppIds = ["APP-0042"];
            Assert.Multiple(() =>
            {
                Assert.That(ordinaryTask.GetAddInfoBoolValue(AdditionalInfoKeys.IsCommonServiceRule), Is.False);
                Assert.That(commonServiceTask.GetAddInfoBoolValue(AdditionalInfoKeys.IsCommonServiceRule), Is.True);
                Assert.That(ordinaryTask.Owners.Select(owner => owner.Owner.ExtAppId), Is.EqualTo(expectedOwnerAppIds));
                Assert.That(commonServiceTask.Owners.Select(owner => owner.Owner.ExtAppId), Is.EqualTo(expectedOwnerAppIds));
            });
        }

        [Test]
        public async Task TestAnalyseModelledConnectionsForRequestWithServiceGroups()
        {
            List<ModellingConnection> Connections = [Connection1];
            ModellingVarianceAnalysisTestApiConn apiConnection = new();
            apiConnection.Settings.SetValue(1, DeviceSpecificSettingKeys.ResolveServiceGroups, false);
            ModellingVarianceAnalysis varianceAnalysis = new(apiConnection, extStateHandler, userConfig, Application, DefaultInit.DoNothing);
            List<WfReqTask> TaskList = await varianceAnalysis.AnalyseModelledConnectionsForRequest(Connections);

            ClassicAssert.AreEqual(10, TaskList.Count);
            ClassicAssert.AreEqual(WfTaskType.group_modify.ToString(), TaskList[0].TaskType);
            ClassicAssert.AreEqual(WfTaskType.group_modify.ToString(), TaskList[1].TaskType);
            ClassicAssert.AreEqual(WfTaskType.group_create.ToString(), TaskList[2].TaskType);
            ClassicAssert.AreEqual(WfTaskType.group_create.ToString(), TaskList[3].TaskType);
            ClassicAssert.AreEqual(WfTaskType.rule_modify.ToString(), TaskList[4].TaskType);
            ClassicAssert.AreEqual(WfTaskType.rule_modify.ToString(), TaskList[5].TaskType);
            ClassicAssert.AreEqual(WfTaskType.rule_delete.ToString(), TaskList[6].TaskType);
            ClassicAssert.AreEqual(WfTaskType.rule_delete.ToString(), TaskList[7].TaskType);
            ClassicAssert.AreEqual(WfTaskType.group_modify.ToString(), TaskList[8].TaskType);
            ClassicAssert.AreEqual(WfTaskType.group_modify.ToString(), TaskList[9].TaskType);

            ClassicAssert.AreEqual("{\"GrpName\":\"SvcGrp1\",\"GrpType\":\"ServiceGroup\",\"SvcGrpId\":\"1\"}", TaskList[3].AdditionalInfo);
            ClassicAssert.AreEqual("create", TaskList[3].RequestAction);
            ClassicAssert.AreEqual(4, TaskList[3].TaskNumber);
            ClassicAssert.AreEqual("New Servicegroup: SvcGrp1", TaskList[3].Title);
            ClassicAssert.AreEqual(1, TaskList[3].Elements.Count);
            ClassicAssert.AreEqual("Service2", TaskList[3].Elements[0].Name);
            ClassicAssert.AreEqual("SvcGrp1", TaskList[3].Elements[0].GroupName);
            ClassicAssert.AreEqual(6, TaskList[3].Elements[0].ProtoId);
            ClassicAssert.AreEqual(4000, TaskList[3].Elements[0].Port);
            ClassicAssert.AreEqual("service", TaskList[3].Elements[0].Field);
            ClassicAssert.AreEqual("create", TaskList[3].Elements[0].RequestAction);
        }

        [Test]
        public async Task TestAnalyseModelledConnectionsForRequest_DoesNotTreatHashCollisionAsExistingAppServer()
        {
            ModellingNamingConvention namingConvention = new() { AppServerPrefix = "", NetworkPrefix = "", IpRangePrefix = "" };
            AppServerComparer appServerComparer = new(namingConvention);
            (ModellingAppServer existingAppServer, ModellingAppServer modelledAppServer) = CreateDifferentAppServersWithSameHash(appServerComparer);
            SimulatedUserConfig localUserConfig = new()
            {
                ModNamingConvention = "{\"appServerPrefix\":\"\",\"networkPrefix\":\"\",\"ipRangePrefix\":\"\"}",
                CreateAppZones = false,
                RuleRecognitionOption = stdRecogOpt
            };
            ModellingConnection connection = new()
            {
                Id = 500,
                Name = "HashCollisionConnection",
                SourceAppRoles =
                [
                    new()
                    {
                        Content = new()
                        {
                            Id = 600,
                            AppId = Application.Id,
                            IdString = "AR-HASH-COLLISION",
                            AppServers = [new() { Content = modelledAppServer }]
                        }
                    }
                ]
            };
            ModellingVarianceAnalysis varianceAnalysis = new(
                new HashCollisionVarianceAnalysisApiConn(existingAppServer),
                extStateHandler,
                localUserConfig,
                Application,
                DefaultInit.DoNothing);

            List<WfReqTask> taskList = await varianceAnalysis.AnalyseModelledConnectionsForRequest([connection]);
            WfReqTask groupCreateTask = taskList.First(t => t.TaskType == WfTaskType.group_create.ToString());
            WfReqElement appServerElement = groupCreateTask.Elements[0];

            ClassicAssert.AreEqual(RequestAction.create.ToString(), appServerElement.RequestAction);
            ClassicAssert.IsNull(appServerElement.NetworkId);
            ClassicAssert.AreEqual(modelledAppServer.Name, appServerElement.Name);
        }

        [Test]
        public async Task TestAnalyseModelledConnectionsForRequest_ContainsNetworkAreaElementsInAccessTask()
        {
            ModellingConnection connection = new()
            {
                Id = 72,
                Name = "Conn72",
                SourceAreas = [new() { Content = new() { Id = 72, Name = "AreaSrc72", IdString = "NA5072-001" } }],
                DestinationAreas = [new() { Content = new() { Id = 73, Name = "AreaDst72", IdString = "NA5072-002" } }],
                Services = [new() { Content = Svc1 }]
            };

            ModellingVarianceAnalysis varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, userConfig, Application, DefaultInit.DoNothing);
            List<WfReqTask> taskList = await varianceAnalysis.AnalyseModelledConnectionsForRequest([connection]);
            WfReqTask? accessTask = taskList.FirstOrDefault(t => t.GetAddInfoValue(AdditionalInfoKeys.ConnId) == "72");

            ClassicAssert.IsNotNull(accessTask);
            ClassicAssert.IsNotNull(accessTask!.Elements.FirstOrDefault(e =>
                e.Field == ElemFieldType.source.ToString() &&
                e.GroupName == "NA5072-001" &&
                e.RequestAction == RequestAction.create.ToString()));
            ClassicAssert.IsNotNull(accessTask.Elements.FirstOrDefault(e =>
                e.Field == ElemFieldType.destination.ToString() &&
                e.GroupName == "NA5072-002" &&
                e.RequestAction == RequestAction.create.ToString()));
        }

        [Test]
        public async Task TestAnalyseModelledConnectionsForRequest_ContainsAppServerElementsInAccessTask()
        {
            ModellingConnection connection = new()
            {
                Id = 73,
                Name = "Conn73",
                SourceAppServers = [new() { Content = new() { Id = 731, Name = "Src73", Ip = "10.73.0.1", IpEnd = "10.73.0.1" } }],
                DestinationAppServers = [new() { Content = new() { Id = 732, Name = "Dst73", Ip = "10.73.0.2", IpEnd = "10.73.0.2" } }],
                Services = [new() { Content = Svc1 }]
            };

            ModellingVarianceAnalysis varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, userConfig, Application, DefaultInit.DoNothing);
            List<WfReqTask> taskList = await varianceAnalysis.AnalyseModelledConnectionsForRequest([connection]);
            WfReqTask? accessTask = taskList.FirstOrDefault(t => t.GetAddInfoValue(AdditionalInfoKeys.ConnId) == "73");

            ClassicAssert.IsNotNull(accessTask);
            ClassicAssert.IsNotNull(accessTask!.Elements.FirstOrDefault(e =>
                e.Field == ElemFieldType.source.ToString() &&
                e.Name == "Src73" &&
                e.IpString == "10.73.0.1"));
            ClassicAssert.IsNotNull(accessTask.Elements.FirstOrDefault(e =>
                e.Field == ElemFieldType.destination.ToString() &&
                e.Name == "Dst73" &&
                e.IpString == "10.73.0.2"));
        }

        [Test]
        public async Task TestAnalyseModelledConnectionsForRequest_DeleteRuleContainsModelledElementsFromDeletedConn()
        {
            ModellingConnection dokuConn = new()
            {
                Id = 5,
                Name = "DokuConn5",
                SourceAreas = [new() { Content = new() { Id = 81, Name = "AreaSrc5", IdString = "NA5005-001" } }],
                DestinationAreas = [new() { Content = new() { Id = 82, Name = "AreaDst5", IdString = "NA5005-002" } }],
                SourceAppRoles = [new() { Content = new() { Id = 91, Name = "RoleSrc5", IdString = "AR5005-001", AppServers = [new() { Content = AS1 }] } }],
                DestinationAppRoles = [new() { Content = new() { Id = 92, Name = "RoleDst5", IdString = "AR5005-002", AppServers = [new() { Content = AS1 }] } }],
                SourceAppServers = [new() { Content = new() { Id = 93, Name = "Src5", Ip = "10.5.0.1", IpEnd = "10.5.0.1" } }],
                DestinationAppServers = [new() { Content = new() { Id = 94, Name = "Dst5", Ip = "10.5.0.2", IpEnd = "10.5.0.2" } }],
                Services = [new() { Content = Svc1 }],
                ExtraConfigs =
                [
                    new() { ExtraConfigType = "Doku_Reason", ExtraConfigText = "doc only" },
                    new() { ExtraConfigType = "IDA_user", ExtraConfigText = "SpecObjX" },
                    new() { ExtraConfigType = "updatable_nwobj", ExtraConfigText = "ObjY" }
                ]
            };

            ModellingVarianceAnalysis varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, userConfig, Application, DefaultInit.DoNothing);
            List<WfReqTask> taskList = await varianceAnalysis.AnalyseModelledConnectionsForRequest([Connection1, dokuConn]);
            WfReqTask? deleteTask = taskList.FirstOrDefault(t => t.Title == "Delete Rule: FWOC5");

            ClassicAssert.IsNotNull(deleteTask);
            ClassicAssert.IsNotNull(deleteTask!.Elements.FirstOrDefault(e =>
                e.Field == ElemFieldType.modelled_source.ToString() &&
                e.GroupName == "NA5005-001" &&
                e.RequestAction == RequestAction.unchanged.ToString()));
            ClassicAssert.IsNotNull(deleteTask.Elements.FirstOrDefault(e =>
                e.Field == ElemFieldType.modelled_destination.ToString() &&
                e.GroupName == "NA5005-002" &&
                e.RequestAction == RequestAction.unchanged.ToString()));
            ClassicAssert.IsNotNull(deleteTask.Elements.FirstOrDefault(e =>
                e.Field == ElemFieldType.modelled_source.ToString() &&
                e.Name == "Src5" &&
                e.IpString == "10.5.0.1" &&
                e.RequestAction == RequestAction.unchanged.ToString()));
            ClassicAssert.IsNotNull(deleteTask.Elements.FirstOrDefault(e =>
                e.Field == ElemFieldType.modelled_destination.ToString() &&
                e.Name == "Dst5" &&
                e.IpString == "10.5.0.2" &&
                e.RequestAction == RequestAction.unchanged.ToString()));
        }

        [Test]
        public async Task TestAnalyseModelledConnectionsForRequest_RequestOnlyOwnObjectsKeepsForeignAppRolesInAccessTask()
        {
            userConfig.ModRequestOnlyOwnObjects = true;
            try
            {
                ModellingConnection connection = new()
                {
                    Id = 67,
                    AppId = 1,
                    UsedInterfaceId = 101,
                    Name = "Conn67",
                    SourceAppRoles =
                    [
                        new() { Content = new() { Name = "OwnAppRole", IdString = "OWN-AR", AppId = 1 } },
                        new() { Content = new() { Name = "ForeignAppRole", IdString = "AZ4711", AppId = 2 } }
                    ],
                    DestinationAppServers = [new() { Content = AS1 }],
                    Services = [new() { Content = Svc1 }]
                };

                ModellingVarianceAnalysis varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, userConfig, Application, DefaultInit.DoNothing);
                List<WfReqTask> taskList = await varianceAnalysis.AnalyseModelledConnectionsForRequest([connection]);
                WfReqTask? accessTask = taskList.FirstOrDefault(t => t.GetAddInfoValue(AdditionalInfoKeys.ConnId) == "67");

                ClassicAssert.IsNotNull(accessTask);
                List<string> sourceGroups = accessTask!.Elements
                    .Where(e => e.Field == ElemFieldType.source.ToString() && !string.IsNullOrEmpty(e.GroupName))
                    .Select(e => e.GroupName!)
                    .ToList();
                CollectionAssert.Contains(sourceGroups, "OWN-AR");
                CollectionAssert.Contains(sourceGroups, "AZ4711");
                ClassicAssert.IsNull(taskList.FirstOrDefault(t => t.Title == "New AppRole: AZ4711"));
                ClassicAssert.IsNull(taskList.FirstOrDefault(t => t.Title == "Update AppRole: AZ4711" + userConfig.GetText("add_members")));
                ClassicAssert.IsFalse(connection.GetBoolProperty(ConState.ForeignNonProdObjects.ToString()));
            }
            finally
            {
                userConfig.ModRequestOnlyOwnObjects = false;
            }
        }

        [Test]
        public async Task TestAnalyseModelledConnectionsForRequest_RequestOnlyOwnObjectsKeepsForeignServiceGroupsInAccessTask()
        {
            userConfig.ModRequestOnlyOwnObjects = true;
            ModellingVarianceAnalysisTestApiConn apiConnection = new();
            apiConnection.Settings.SetValue(1, DeviceSpecificSettingKeys.ResolveServiceGroups, false);
            try
            {
                ModellingServiceGroup ownSvcGrp = new() { Id = 10, Name = "OwnSvcGrp", AppId = 1, Services = [new() { Content = Svc1 }] };
                ModellingServiceGroup foreignSvcGrp = new() { Id = 11, Name = "ForeignSvcGrp", AppId = 2, Services = [new() { Content = Svc2 }] };
                ModellingConnection connection = new()
                {
                    Id = 69,
                    AppId = 1,
                    UsedInterfaceId = 101,
                    Name = "Conn69",
                    DestinationAppServers = [new() { Content = AS1 }],
                    ServiceGroups =
                    [
                        new() { Content = ownSvcGrp },
                        new() { Content = foreignSvcGrp }
                    ]
                };

                ModellingVarianceAnalysis varianceAnalysis = new(apiConnection, extStateHandler, userConfig, Application, DefaultInit.DoNothing);
                List<WfReqTask> taskList = await varianceAnalysis.AnalyseModelledConnectionsForRequest([connection]);
                WfReqTask? accessTask = taskList.FirstOrDefault(t => t.GetAddInfoValue(AdditionalInfoKeys.ConnId) == "69");

                ClassicAssert.IsNotNull(accessTask);
                List<string> serviceGroups = accessTask!.Elements
                    .Where(e => e.Field == ElemFieldType.service.ToString() && !string.IsNullOrEmpty(e.GroupName))
                    .Select(e => e.GroupName!)
                    .ToList();
                CollectionAssert.Contains(serviceGroups, "OwnSvcGrp");
                CollectionAssert.Contains(serviceGroups, "ForeignSvcGrp");
                ClassicAssert.IsNotNull(taskList.FirstOrDefault(t => t.Title == "New Servicegroup: OwnSvcGrp"));
                ClassicAssert.IsNull(taskList.FirstOrDefault(t => t.Title == "New Servicegroup: ForeignSvcGrp"));
            }
            finally
            {
                userConfig.ModRequestOnlyOwnObjects = false;
            }
        }

        [Test]
        public async Task TestAnalyseModelledConnectionsForRequest_RequestOnlyOwnObjectsAnalysesInterfaceAppRoles()
        {
            userConfig.ModRequestOnlyOwnObjects = true;
            userConfig.CreateAppZones = false;
            try
            {
                ModellingAppRole ownAppRole = new() { Id = 2, Name = "AppRole2", IdString = "AR504711-002", AppId = 1, AppServers = [new() { Content = AS3 }] };
                ModellingConnection interfaceConnection = new()
                {
                    Id = 68,
                    AppId = 1,
                    IsInterface = true,
                    IsPublished = true,
                    Name = "Interface68",
                    SourceAppRoles = [new() { Content = ownAppRole }]
                };

                ModellingVarianceAnalysis varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, userConfig, Application, DefaultInit.DoNothing);
                List<WfReqTask> taskList = await varianceAnalysis.AnalyseModelledConnectionsForRequest([interfaceConnection]);

                WfReqTask? appRoleCreateTask = taskList.FirstOrDefault(t =>
                    t.TaskType == WfTaskType.group_create.ToString() &&
                    t.Title == "New AppRole: AR504711-002");

                ClassicAssert.IsNotNull(appRoleCreateTask);
            }
            finally
            {
                userConfig.CreateAppZones = true;
                userConfig.ModRequestOnlyOwnObjects = false;
            }
        }

        [Test]
        public async Task TestAnalyseModelledConnectionsForRequest_RequestOnlyOwnObjectsAvoidsDuplicateInterfaceAppRoleTasks()
        {
            userConfig.ModRequestOnlyOwnObjects = true;
            userConfig.CreateAppZones = false;
            try
            {
                ModellingAppRole ownAppRole = new() { Id = 2, Name = "AppRole2", IdString = "AR504711-002", AppId = 1, AppServers = [new() { Content = AS3 }] };
                ModellingConnection interfaceConn1 = new()
                {
                    Id = 70,
                    AppId = 1,
                    IsInterface = true,
                    IsPublished = true,
                    Name = "Interface70",
                    SourceAppRoles = [new() { Content = ownAppRole }]
                };

                ModellingConnection interfaceConn2 = new()
                {
                    Id = 71,
                    AppId = 1,
                    IsInterface = true,
                    IsPublished = true,
                    Name = "Interface71",
                    DestinationAppRoles = [new() { Content = ownAppRole }]
                };

                ModellingVarianceAnalysis varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, userConfig, Application, DefaultInit.DoNothing);
                List<WfReqTask> taskList = await varianceAnalysis.AnalyseModelledConnectionsForRequest([interfaceConn1, interfaceConn2]);

                ClassicAssert.AreEqual(1, taskList.Count(t => t.Title == "New AppRole: AR504711-002"));
            }
            finally
            {
                userConfig.CreateAppZones = true;
                userConfig.ModRequestOnlyOwnObjects = false;
            }
        }

        [Test]
        public async Task TestAnalyseRules()
        {
            // open: NA, Enabled, Negated, DropRule

            List<ModellingConnection> Connections = [Connection1, Connection2, Connection3];
            ModellingVarianceAnalysis varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, userConfig, Application, DefaultInit.DoNothing);
            ModellingFilter modellingFilter = new();
            ModellingVarianceResult result = await varianceAnalysis.AnalyseRulesVsModelledConnections(Connections, modellingFilter);

            ClassicAssert.AreEqual(1, result.UnModelledRules.Count);
            ClassicAssert.AreEqual(1, result.UnModelledRules[1].Count);
            ClassicAssert.AreEqual("NonModelledRule", result.UnModelledRules[1][0].Name);
            ClassicAssert.AreEqual("Checkpoint1", result.UnModelledRules[1][0].ManagementName);
            ClassicAssert.AreEqual("Gateway3", result.UnModelledRules[1][0].DeviceName);

            ClassicAssert.AreEqual(1, result.ConnsNotImplemented.Count);
            ClassicAssert.AreEqual(3, result.ConnsNotImplemented[0].Id);
            ClassicAssert.AreEqual("Conn3", result.ConnsNotImplemented[0].Name);

            ClassicAssert.AreEqual(1, result.OkRules.Count);
            ClassicAssert.AreEqual("Conn2", result.OkRules[0].ModelledConnection.Name);
            ClassicAssert.AreEqual(1, result.OkRules[0].ImplementedRules.Count);
            ClassicAssert.AreEqual("xxxFWOC2yyy", result.OkRules[0].ImplementedRules[0].Name);
            ClassicAssert.AreEqual("Checkpoint1", result.OkRules[0].ImplementedRules[0].ManagementName);
            ClassicAssert.AreEqual("", result.OkRules[0].ImplementedRules[0].DeviceName);

            ClassicAssert.AreEqual(1, result.RuleDifferences.Count);
            ClassicAssert.AreEqual("Conn1", result.RuleDifferences[0].ModelledConnection.Name);
            ClassicAssert.AreEqual(2, result.RuleDifferences[0].ImplementedRules.Count);
            ClassicAssert.AreEqual("Checkpoint1", result.RuleDifferences[0].ImplementedRules[0].ManagementName);
            ClassicAssert.AreEqual("Gateway1, Gateway2", result.RuleDifferences[0].ImplementedRules[0].DeviceName);
            ClassicAssert.AreEqual(1, result.RuleDifferences[0].ImplementedRules[0].DisregardedFroms.Length);
            ClassicAssert.AreEqual("AR504711-001", result.RuleDifferences[0].ImplementedRules[0].DisregardedFroms[0].Object.Name);
            ClassicAssert.AreEqual(1, result.RuleDifferences[0].ImplementedRules[0].DisregardedTos.Length);
            ClassicAssert.AreEqual("AppServerUnchanged", result.RuleDifferences[0].ImplementedRules[0].DisregardedTos[0].Object.Name);
            ClassicAssert.AreEqual(1, result.RuleDifferences[0].ImplementedRules[0].DisregardedServices.Length);
            ClassicAssert.AreEqual("Service2", result.RuleDifferences[0].ImplementedRules[0].DisregardedServices[0].Name);
            ClassicAssert.AreEqual(1, result.RuleDifferences[0].ImplementedRules[0].Froms.Length);
            ClassicAssert.AreEqual("AppServerOld", result.RuleDifferences[0].ImplementedRules[0].Froms[0].Object.Name);
            ClassicAssert.IsTrue(result.RuleDifferences[0].ImplementedRules[0].Froms[0].Object.IsSurplus);
            ClassicAssert.AreEqual(1, result.RuleDifferences[0].ImplementedRules[0].Tos.Length);
            ClassicAssert.AreEqual("AR504711-001", result.RuleDifferences[0].ImplementedRules[0].Tos[0].Object.Name);
            ClassicAssert.IsFalse(result.RuleDifferences[0].ImplementedRules[0].Tos[0].Object.IsSurplus);
            ClassicAssert.AreEqual(1, result.RuleDifferences[0].ImplementedRules[0].Services.Length);
            ClassicAssert.AreEqual("Service1", result.RuleDifferences[0].ImplementedRules[0].Services[0].Content.Name);
            ClassicAssert.IsFalse(result.RuleDifferences[0].ImplementedRules[0].Services[0].Content.IsSurplus);
            ClassicAssert.AreEqual(2, result.RuleDifferences[0].ImplementedRules[1].DisregardedServices.Length);
            ClassicAssert.AreEqual(1999, result.RuleDifferences[0].ImplementedRules[1].DisregardedServices[0].DestinationPort);
            ClassicAssert.AreEqual(2000, result.RuleDifferences[0].ImplementedRules[1].DisregardedServices[0].DestinationPortEnd);
            ClassicAssert.AreEqual(4000, result.RuleDifferences[0].ImplementedRules[1].DisregardedServices[1].DestinationPort);
            ClassicAssert.AreEqual(2, result.RuleDifferences[0].ImplementedRules[1].Services.Length);
            ClassicAssert.AreEqual(990, result.RuleDifferences[0].ImplementedRules[1].Services[0].Content.DestinationPort);
            ClassicAssert.AreEqual(999, result.RuleDifferences[0].ImplementedRules[1].Services[0].Content.DestinationPortEnd);
            ClassicAssert.IsTrue(result.RuleDifferences[0].ImplementedRules[1].Services[0].Content.IsSurplus);
            ClassicAssert.AreEqual(1000, result.RuleDifferences[0].ImplementedRules[1].Services[1].Content.DestinationPort);
            ClassicAssert.AreEqual(1998, result.RuleDifferences[0].ImplementedRules[1].Services[1].Content.DestinationPortEnd);
            ClassicAssert.IsFalse(result.RuleDifferences[0].ImplementedRules[1].Services[1].Content.IsSurplus);

            ClassicAssert.AreEqual(1, result.DifferingAppRoles.Count);
            ClassicAssert.AreEqual(1, result.DifferingAppRoles[1].Count);
            ClassicAssert.AreEqual("AR504711-001", result.DifferingAppRoles[1][0].IdString);
            ClassicAssert.AreEqual(1, result.DifferingAppRoles[1][0].SurplusAppServers.Count);
            ClassicAssert.AreEqual("AppServerOld", result.DifferingAppRoles[1][0].SurplusAppServers[0].Content.Name);
            ClassicAssert.AreEqual("1.0.0.0", result.DifferingAppRoles[1][0].SurplusAppServers[0].Content.Ip);
            ClassicAssert.AreEqual(2, result.DifferingAppRoles[1][0].AppServers.Count);
            ClassicAssert.AreEqual("AppServerUnchanged", result.DifferingAppRoles[1][0].AppServers[0].Content.Name);
            ClassicAssert.AreEqual("1.2.3.4", result.DifferingAppRoles[1][0].AppServers[0].Content.Ip);
            ClassicAssert.IsFalse(result.DifferingAppRoles[1][0].AppServers[0].Content.NotImplemented);
            ClassicAssert.AreEqual("AppServerNew1/32", result.DifferingAppRoles[1][0].AppServers[1].Content.Name);
            ClassicAssert.IsTrue(result.DifferingAppRoles[1][0].AppServers[1].Content.NotImplemented);
        }

        [Test]
        public async Task TestAnalyseRules_DetectsGroupMemberWithDifferingIp()
        {
            ModellingVarianceResult result = await AnalyseAppRoleWithChangedMemberIp(stdRecogOpt);

            ClassicAssert.AreEqual(1, result.DifferingAppRoles[1].Count);
            ModellingAppRole differingAppRole = result.DifferingAppRoles[1][0];
            ClassicAssert.AreEqual("AR504711-001", differingAppRole.IdString);
            ClassicAssert.AreEqual(1, differingAppRole.SurplusAppServers.Count);
            ClassicAssert.AreEqual("AppServerUnchanged", differingAppRole.SurplusAppServers[0].Content.Name);
            ClassicAssert.AreEqual("1.2.3.4", differingAppRole.SurplusAppServers[0].Content.Ip);
            ClassicAssert.AreEqual(2, differingAppRole.AppServers.Count);
            ClassicAssert.AreEqual("AppServerUnchanged", differingAppRole.AppServers[0].Content.Name);
            ClassicAssert.IsTrue(differingAppRole.AppServers[0].Content.NotImplemented);
            ClassicAssert.AreEqual("AppServerOld", differingAppRole.AppServers[1].Content.Name);
            ClassicAssert.IsFalse(differingAppRole.AppServers[1].Content.NotImplemented);
            ClassicAssert.AreEqual(1, result.AppRoleStats.AppRolesDifferenceCount);
        }

        [Test]
        public async Task TestAnalyseRules_IgnoresGroupMemberIpIfNotRegarded()
        {
            ModellingVarianceResult result = await AnalyseAppRoleWithChangedMemberIp(noIpRecogOpt);

            ClassicAssert.AreEqual(0, result.DifferingAppRoles[1].Count);
            ClassicAssert.AreEqual(0, result.AppRoleStats.AppRolesDifferenceCount);
            ClassicAssert.AreEqual(1, result.AppRoleStats.AppRolesOk);
        }

        [Test]
        public async Task TestAnalyseModelledConnectionsForRequest_ReplacesGroupMemberWithDifferingIp()
        {
            List<ModellingConnection> connections = [CreateConnectionWithChangedMemberIp()];
            ModellingVarianceAnalysis varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, CreateUserConfigForMemberIp(stdRecogOpt), Application, DefaultInit.DoNothing);

            List<WfReqTask> taskList = await varianceAnalysis.AnalyseModelledConnectionsForRequest(connections);

            WfReqTask? addTask = taskList.FirstOrDefault(t => t.Title == "Update AppRole: AR504711-001: Add Members");
            WfReqTask? removeTask = taskList.FirstOrDefault(t => t.Title == "Update AppRole: AR504711-001: Remove Members");
            Assert.That(addTask, Is.Not.Null);
            Assert.That(removeTask, Is.Not.Null);
            // the existing object keeps its ip, as it may be used elsewhere: a new object is created under an ip suffixed name
            WfReqElement newMember = addTask!.Elements.First(e => e.RequestAction == RequestAction.create.ToString());
            ClassicAssert.AreEqual("AppServerUnchanged_1.2.3.5", newMember.Name);
            ClassicAssert.AreEqual("1.2.3.5/32", newMember.IpString);
            ClassicAssert.IsNull(newMember.NetworkId);
            ClassicAssert.AreEqual(1, addTask.Elements.Count(e => e.RequestAction == RequestAction.create.ToString()));
            ClassicAssert.AreEqual(RequestAction.unchanged.ToString(), addTask.Elements.First(e => e.Name == "AppServerOld").RequestAction);
            WfReqElement oldMember = removeTask!.Elements.First(e => e.RequestAction == RequestAction.delete.ToString());
            ClassicAssert.AreEqual("AppServerUnchanged", oldMember.Name);
            ClassicAssert.AreEqual("1.2.3.4", oldMember.IpString);
            ClassicAssert.AreEqual(1, removeTask.Elements.Count(e => e.RequestAction == RequestAction.delete.ToString()));
            ClassicAssert.AreEqual(RequestAction.unchanged.ToString(), removeTask.Elements.First(e => e.Name == "AppServerUnchanged_1.2.3.5").RequestAction);
            ClassicAssert.AreEqual(0, taskList.SelectMany(t => t.Elements).Count(e => e.RequestAction == RequestAction.modify.ToString()));
        }

        [Test]
        public async Task TestAnalyseModelledConnectionsForRequest_DuplicateNameDoesNotRemoveMatchingMember()
        {
            ModellingConnection connection = CreateConnectionWithChangedMemberIp();
            ModellingAppRole appRole = connection.SourceAppRoles[0].Content;
            // AppServerUnchanged is modelled twice: once with the production ip, once with a new ip
            appRole.AppServers =
            [
                new() { Content = new() { Id = 953, Name = "AppServerUnchanged", Ip = "1.2.3.4/32", IpEnd = "1.2.3.4/32" } },
                .. appRole.AppServers
            ];
            List<ModellingConnection> connections = [connection];
            ModellingVarianceAnalysis varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, CreateUserConfigForMemberIp(stdRecogOpt), Application, DefaultInit.DoNothing);

            List<WfReqTask> taskList = await varianceAnalysis.AnalyseModelledConnectionsForRequest(connections);

            List<WfReqElement> appRoleElements = [.. taskList.Where(t => t.Title.StartsWith("Update AppRole: AR504711-001")).SelectMany(t => t.Elements)];
            ClassicAssert.AreEqual(0, appRoleElements.Count(e => e.RequestAction == RequestAction.delete.ToString()));
            ClassicAssert.AreEqual(1, appRoleElements.Count(e => e.RequestAction == RequestAction.create.ToString()
                && e.Name == "AppServerUnchanged_1.2.3.5" && e.IpString == "1.2.3.5/32"));
        }

        [Test]
        public async Task TestAnalyseModelledConnectionsForRequest_NewMembersWithSameNameGetIpSuffix()
        {
            ModellingConnection connection = CreateConnectionWithChangedMemberIp();
            ModellingAppRole appRole = connection.SourceAppRoles[0].Content;
            appRole.IdString = "AR504711-099";
            appRole.AppServers =
            [
                new() { Content = new() { Id = 958, Name = "NewDup", Ip = "10.9.9.1/32", IpEnd = "10.9.9.1/32" } },
                new() { Content = new() { Id = 959, Name = "NewDup", Ip = "10.9.9.2/32", IpEnd = "10.9.9.2/32" } }
            ];
            List<ModellingConnection> connections = [connection];
            ModellingVarianceAnalysis varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, CreateUserConfigForMemberIp(stdRecogOpt), Application, DefaultInit.DoNothing);

            List<WfReqTask> taskList = await varianceAnalysis.AnalyseModelledConnectionsForRequest(connections);

            WfReqTask? createTask = taskList.FirstOrDefault(t => t.Title == "New AppRole: AR504711-099");
            Assert.That(createTask, Is.Not.Null);
            ClassicAssert.AreEqual(2, createTask!.Elements.Count);
            ClassicAssert.AreEqual("NewDup", createTask.Elements[0].Name);
            ClassicAssert.AreEqual(RequestAction.create.ToString(), createTask.Elements[0].RequestAction);
            ClassicAssert.AreEqual("NewDup_10.9.9.2", createTask.Elements[1].Name);
            ClassicAssert.AreEqual("10.9.9.2/32", createTask.Elements[1].IpString);
            ClassicAssert.AreEqual(RequestAction.create.ToString(), createTask.Elements[1].RequestAction);
        }

        [Test]
        public async Task TestAnalyseRules_IpSuffixedNameCountsAsSameNameIfNamesRegarded()
        {
            ModellingConnection connection = CreateConnectionWithChangedMemberIp();
            ModellingAppRole appRole = connection.SourceAppRoles[0].Content;
            appRole.AppServers =
            [
                new() { Content = new() { Id = 954, Name = "AppServerUnchanged", Ip = "1.2.3.4/32", IpEnd = "1.2.3.4/32" } },
                new() { Content = new() { Id = 955, Name = "AppServerOld_1.0.0.0", Ip = "1.0.0.0/32", IpEnd = "1.0.0.0/32" } }
            ];
            List<ModellingConnection> connections = [connection];
            ModellingVarianceAnalysis varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, CreateUserConfigForMemberIp(nameAndIpRecogOpt), Application, DefaultInit.DoNothing);

            ModellingVarianceResult result = await varianceAnalysis.AnalyseRulesVsModelledConnections(connections, new());

            ClassicAssert.AreEqual(0, result.DifferingAppRoles[1].Count);
            ClassicAssert.AreEqual(1, result.AppRoleStats.AppRolesOk);
        }

        [Test]
        public async Task TestAnalyseRules_DifferingNameIsIgnoredIfOnlyIpRegarded()
        {
            ModellingConnection connection = CreateConnectionWithChangedMemberIp();
            ModellingAppRole appRole = connection.SourceAppRoles[0].Content;
            appRole.AppServers =
            [
                new() { Content = new() { Id = 956, Name = "RenamedServer", Ip = "1.2.3.4/32", IpEnd = "1.2.3.4/32" } },
                new() { Content = new() { Id = 957, Name = "AppServerOld", Ip = "1.0.0.0/32", IpEnd = "1.0.0.0/32" } }
            ];
            List<ModellingConnection> connections = [connection];
            ModellingVarianceAnalysis varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, CreateUserConfigForMemberIp(stdRecogOpt), Application, DefaultInit.DoNothing);

            ModellingVarianceResult ipOnlyResult = await varianceAnalysis.AnalyseRulesVsModelledConnections(connections, new());
            ModellingVarianceAnalysis nameAndIpAnalysis = new(varianceAnalysisApiConnection, extStateHandler, CreateUserConfigForMemberIp(nameAndIpRecogOpt), Application, DefaultInit.DoNothing);
            ModellingVarianceResult nameAndIpResult = await nameAndIpAnalysis.AnalyseRulesVsModelledConnections(connections, new());

            ClassicAssert.AreEqual(0, ipOnlyResult.DifferingAppRoles[1].Count);
            ClassicAssert.AreEqual(1, nameAndIpResult.DifferingAppRoles[1].Count);
        }

        [Test]
        public async Task TestAnalyseModelledConnectionsForRequest_UnchangedMembersKeepExistingName()
        {
            ModellingConnection connection = CreateConnectionWithChangedMemberIp();
            ModellingAppRole appRole = connection.SourceAppRoles[0].Content;
            // RenamedServer matches the existing member AppServerUnchanged by ip, NewServer forces an update of the group
            appRole.AppServers =
            [
                new() { Content = new() { Id = 960, Name = "RenamedServer", Ip = "1.2.3.4/32", IpEnd = "1.2.3.4/32" } },
                new() { Content = new() { Id = 961, Name = "AppServerOld", Ip = "1.0.0.0/32", IpEnd = "1.0.0.0/32" } },
                new() { Content = new() { Id = 962, Name = "NewServer", Ip = "10.9.9.9/32", IpEnd = "10.9.9.9/32" } }
            ];
            List<ModellingConnection> connections = [connection];
            ModellingVarianceAnalysis varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, CreateUserConfigForMemberIp(stdRecogOpt), Application, DefaultInit.DoNothing);

            List<WfReqTask> taskList = await varianceAnalysis.AnalyseModelledConnectionsForRequest(connections);

            WfReqTask? addTask = taskList.FirstOrDefault(t => t.Title == "Update AppRole: AR504711-001: Add Members");
            Assert.That(addTask, Is.Not.Null);
            List<WfReqElement> unchangedMembers = [.. addTask!.Elements.Where(e => e.RequestAction == RequestAction.unchanged.ToString())];
            ClassicAssert.AreEqual(2, unchangedMembers.Count);
            ClassicAssert.AreEqual("AppServerUnchanged", unchangedMembers[0].Name);
            ClassicAssert.AreEqual("1.2.3.4", unchangedMembers[0].IpString);
            ClassicAssert.AreEqual("AppServerOld", unchangedMembers[1].Name);
            ClassicAssert.AreEqual(0, taskList.SelectMany(t => t.Elements).Count(e => e.Name == "RenamedServer"));
            ClassicAssert.AreEqual(0, taskList.Count(t => t.Title == "Update AppRole: AR504711-001: Remove Members"));
        }

        [Test]
        public void TestIsSameGroupMember_ExistingIpSuffixedNameMatchesModelledName()
        {
            ModellingVarianceAnalysis varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, CreateUserConfigForMemberIp(nameAndIpRecogOpt), Application, DefaultInit.DoNothing);
            // state after a replacement: the firewall object got the ip suffixed name, the modelled app server keeps its name
            ModellingAppServer existingReplacement = new() { Name = "AppServerX_1.2.3.5", Ip = "1.2.3.5/32", IpEnd = "1.2.3.5/32" };
            ModellingAppServer existingOld = new() { Name = "AppServerX", Ip = "1.2.3.4/32", IpEnd = "1.2.3.4/32" };
            ModellingAppServer otherSuffix = new() { Name = "AppServerX_1.2.3.6", Ip = "1.2.3.5/32", IpEnd = "1.2.3.5/32" };
            ModellingAppServer modelled = new() { Name = "AppServerX", Ip = "1.2.3.5/32", IpEnd = "1.2.3.5/32" };

            ClassicAssert.IsTrue(InvokeIsSameGroupMember(varianceAnalysis, existingReplacement, modelled));
            ClassicAssert.IsTrue(InvokeIsSameGroupMember(varianceAnalysis, modelled, existingReplacement));
            ClassicAssert.IsFalse(InvokeIsSameGroupMember(varianceAnalysis, existingOld, modelled));
            ClassicAssert.IsFalse(InvokeIsSameGroupMember(varianceAnalysis, otherSuffix, modelled));
        }

        private static bool InvokeIsSameGroupMember(ModellingVarianceAnalysis varianceAnalysis, ModellingAppServer appServer1, ModellingAppServer appServer2)
        {
            MethodInfo method = typeof(ModellingVarianceAnalysis).GetMethod("IsSameGroupMember", BindingFlags.NonPublic | BindingFlags.Instance)!;
            object[] arguments = [appServer1, appServer2];
            return (bool)method.Invoke(varianceAnalysis, arguments)!;
        }

        [Test]
        public async Task TestAnalyseModelledConnectionsForRequest_IgnoresGroupMemberIpIfNotRegarded()
        {
            List<ModellingConnection> connections = [CreateConnectionWithChangedMemberIp()];
            ModellingVarianceAnalysis varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, CreateUserConfigForMemberIp(noIpRecogOpt), Application, DefaultInit.DoNothing);

            List<WfReqTask> taskList = await varianceAnalysis.AnalyseModelledConnectionsForRequest(connections);

            ClassicAssert.AreEqual(0, taskList.Count(t => t.Title.StartsWith("Update AppRole: AR504711-001")));
        }

        private async Task<ModellingVarianceResult> AnalyseAppRoleWithChangedMemberIp(string recognitionOption)
        {
            List<ModellingConnection> connections = [CreateConnectionWithChangedMemberIp()];
            ModellingVarianceAnalysis varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, CreateUserConfigForMemberIp(recognitionOption), Application, DefaultInit.DoNothing);
            return await varianceAnalysis.AnalyseRulesVsModelledConnections(connections, new());
        }

        private static SimulatedUserConfig CreateUserConfigForMemberIp(string recognitionOption)
        {
            return new()
            {
                ModNamingConvention = userConfig.ModNamingConvention,
                CreateAppZones = false,
                RuleRecognitionOption = recognitionOption,
                ModSpecUserAreas = userConfig.ModSpecUserAreas,
                ModRolloutNatHeuristic = false
            };
        }

        /// <summary>
        /// Same members as the production group AR504711-001, but AppServerUnchanged has a different ip
        /// and AppServerOld uses another notation of the same ip.
        /// </summary>
        private static ModellingConnection CreateConnectionWithChangedMemberIp()
        {
            ModellingAppRole appRole = new()
            {
                Id = 950,
                Name = "AppRoleIpChanged",
                IdString = "AR504711-001",
                AppServers =
                [
                    new() { Content = new() { Id = 951, Name = "AppServerUnchanged", Ip = "1.2.3.5/32", IpEnd = "1.2.3.5/32" } },
                    new() { Content = new() { Id = 952, Name = "AppServerOld", Ip = "1.0.0.0/32", IpEnd = "1.0.0.0/32" } }
                ]
            };
            return new()
            {
                Id = 950,
                Name = "ConnIpChanged",
                SourceAppRoles = [new() { Content = appRole }],
                DestinationAppServers = [new() { Content = AS3 }],
                Services = [new() { Content = new() { Id = 950, Name = "Service950", Port = 950, ProtoId = 6 } }]
            };
        }

        [Test]
        public async Task TestAnalyseRulesSpecialUserObjects()
        {
            List<ModellingConnection> Connections = [Connection4];
            ModellingVarianceAnalysis varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, userConfig, Application, DefaultInit.DoNothing);
            ModellingFilter modellingFilter = new();
            ModellingVarianceResult result = await varianceAnalysis.AnalyseRulesVsModelledConnections(Connections, modellingFilter);

            ClassicAssert.AreEqual(0, result.ConnsNotImplemented.Count);
            ClassicAssert.AreEqual(1, result.RuleDifferences.Count);
            ClassicAssert.AreEqual("Conn4", result.RuleDifferences[0].ModelledConnection.Name);
            ClassicAssert.AreEqual(1, result.RuleDifferences[0].ImplementedRules.Count);
            ClassicAssert.AreEqual(0, result.RuleDifferences[0].ImplementedRules[0].DisregardedFroms.Length);
            ClassicAssert.AreEqual(0, result.RuleDifferences[0].ImplementedRules[0].DisregardedTos.Length);
            ClassicAssert.AreEqual(2, result.RuleDifferences[0].ImplementedRules[0].Froms.Length);
            ClassicAssert.AreEqual("SpecObj1", result.RuleDifferences[0].ImplementedRules[0].Froms[0].Object.Name);
            ClassicAssert.IsFalse(result.RuleDifferences[0].ImplementedRules[0].Froms[0].Object.IsSurplus);
            ClassicAssert.AreEqual("AppServerUnchanged", result.RuleDifferences[0].ImplementedRules[0].Froms[1].Object.Name);
            ClassicAssert.IsFalse(result.RuleDifferences[0].ImplementedRules[0].Froms[1].Object.IsSurplus);
            ClassicAssert.AreEqual(1, result.RuleDifferences[0].ImplementedRules[0].Tos.Length);
            ClassicAssert.AreEqual("SpecObj2", result.RuleDifferences[0].ImplementedRules[0].Tos[0].Object.Name);
            ClassicAssert.IsFalse(result.RuleDifferences[0].ImplementedRules[0].Tos[0].Object.IsSurplus);
            ClassicAssert.AreEqual(1, result.RuleDifferences[0].ImplementedRules[0].UnusedSpecialUserObjects.Count);
            ClassicAssert.AreEqual("specobj3", result.RuleDifferences[0].ImplementedRules[0].UnusedSpecialUserObjects[0]);

            userConfig.RuleRecognitionOption = grpNameRecogOpt;
            varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, userConfig, Application, DefaultInit.DoNothing);
            result = await varianceAnalysis.AnalyseRulesVsModelledConnections(Connections, modellingFilter);

            ClassicAssert.AreEqual(0, result.ConnsNotImplemented.Count);
            ClassicAssert.AreEqual(1, result.RuleDifferences.Count);
            ClassicAssert.AreEqual("Conn4", result.RuleDifferences[0].ModelledConnection.Name);
            ClassicAssert.AreEqual(1, result.RuleDifferences[0].ImplementedRules.Count);
            ClassicAssert.AreEqual(0, result.RuleDifferences[0].ImplementedRules[0].DisregardedFroms.Length);
            ClassicAssert.AreEqual(0, result.RuleDifferences[0].ImplementedRules[0].DisregardedTos.Length);
            ClassicAssert.AreEqual(2, result.RuleDifferences[0].ImplementedRules[0].Froms.Length);
            ClassicAssert.AreEqual("SpecObj1", result.RuleDifferences[0].ImplementedRules[0].Froms[0].Object.Name);
            ClassicAssert.IsFalse(result.RuleDifferences[0].ImplementedRules[0].Froms[0].Object.IsSurplus);
            ClassicAssert.AreEqual("AppServerUnchanged", result.RuleDifferences[0].ImplementedRules[0].Froms[1].Object.Name);
            ClassicAssert.IsFalse(result.RuleDifferences[0].ImplementedRules[0].Froms[1].Object.IsSurplus);
            ClassicAssert.AreEqual(1, result.RuleDifferences[0].ImplementedRules[0].Tos.Length);
            ClassicAssert.AreEqual("SpecObj2", result.RuleDifferences[0].ImplementedRules[0].Tos[0].Object.Name);
            ClassicAssert.IsFalse(result.RuleDifferences[0].ImplementedRules[0].Tos[0].Object.IsSurplus);
            ClassicAssert.AreEqual(1, result.RuleDifferences[0].ImplementedRules[0].UnusedSpecialUserObjects.Count);
            ClassicAssert.AreEqual("specobj3", result.RuleDifferences[0].ImplementedRules[0].UnusedSpecialUserObjects[0]);

            userConfig.RuleRecognitionOption = stdRecogOpt;
        }

        [Test]
        public async Task TestAnalyseRulesOppositeRecogOptions()
        {
            List<ModellingConnection> Connections = [Connection1, Connection2, Connection3];
            userConfig.RuleRecognitionOption = oppRecogOpt;
            ModellingVarianceAnalysis varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, userConfig, Application, DefaultInit.DoNothing);
            ModellingFilter modellingFilter = new();
            ModellingVarianceResult result = await varianceAnalysis.AnalyseRulesVsModelledConnections(Connections, modellingFilter);

            ClassicAssert.AreEqual(1, result.UnModelledRules.Count);
            ClassicAssert.AreEqual(1, result.UnModelledRules[1].Count);
            ClassicAssert.AreEqual("NonModelledRule", result.UnModelledRules[1][0].Name);

            ClassicAssert.AreEqual(1, result.ConnsNotImplemented.Count);
            ClassicAssert.AreEqual(3, result.ConnsNotImplemented[0].Id);
            ClassicAssert.AreEqual("Conn3", result.ConnsNotImplemented[0].Name);

            ClassicAssert.AreEqual(1, result.RuleDifferences.Count);
            ClassicAssert.AreEqual("Conn1", result.RuleDifferences[0].ModelledConnection.Name);
            ClassicAssert.AreEqual(2, result.RuleDifferences[0].ImplementedRules.Count);
            ClassicAssert.AreEqual(2, result.RuleDifferences[0].ImplementedRules[0].DisregardedFroms.Length);
            ClassicAssert.AreEqual("AppServerUnchanged", result.RuleDifferences[0].ImplementedRules[0].DisregardedFroms[0].Object.Name);
            ClassicAssert.AreEqual("AppServerNew1/32", result.RuleDifferences[0].ImplementedRules[0].DisregardedFroms[1].Object.Name);
            ClassicAssert.AreEqual(1, result.RuleDifferences[0].ImplementedRules[0].DisregardedTos.Length);
            ClassicAssert.AreEqual("AppServerNew2", result.RuleDifferences[0].ImplementedRules[0].DisregardedTos[0].Object.Name);
            ClassicAssert.AreEqual(1, result.RuleDifferences[0].ImplementedRules[0].DisregardedServices.Length);
            ClassicAssert.AreEqual("SvcGrp1", result.RuleDifferences[0].ImplementedRules[0].DisregardedServices[0].Name);
            ClassicAssert.AreEqual(1, result.RuleDifferences[0].ImplementedRules[0].Froms.Length);
            ClassicAssert.AreEqual("AppServerOld", result.RuleDifferences[0].ImplementedRules[0].Froms[0].Object.Name);
            ClassicAssert.IsTrue(result.RuleDifferences[0].ImplementedRules[0].Froms[0].Object.IsSurplus);
            ClassicAssert.AreEqual(1, result.RuleDifferences[0].ImplementedRules[0].Tos.Length);
            ClassicAssert.AreEqual("AR504711-001", result.RuleDifferences[0].ImplementedRules[0].Tos[0].Object.Name);
            // groups are resolved: the group holds the surplus member AppServerOld, so the group is marked
            ClassicAssert.IsTrue(result.RuleDifferences[0].ImplementedRules[0].Tos[0].Object.IsSurplus);
            ClassicAssert.AreEqual(1, result.RuleDifferences[0].ImplementedRules[0].Services.Length);
            ClassicAssert.AreEqual("Service1", result.RuleDifferences[0].ImplementedRules[0].Services[0].Content.Name);
            ClassicAssert.IsFalse(result.RuleDifferences[0].ImplementedRules[0].Services[0].Content.IsSurplus);
            ClassicAssert.AreEqual(1, result.RuleDifferences[0].ImplementedRules[1].DisregardedServices.Length);
            ClassicAssert.AreEqual("SvcGrp1", result.RuleDifferences[0].ImplementedRules[1].DisregardedServices[0].Name);

            ClassicAssert.AreEqual(0, result.DifferingAppRoles.Count);
            userConfig.RuleRecognitionOption = stdRecogOpt;
        }

        [Test]
        public async Task TestAnalyseRulesOtherMarkerLocation()
        {
            List<ModellingConnection> Connections = [Connection1, Connection2, Connection3];
            userConfig.ModModelledMarker = "XXX";
            userConfig.ModModelledMarkerLocation = MarkerLocation.Comment;
            try
            {
                ModellingVarianceAnalysis varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, userConfig, Application, DefaultInit.DoNothing);
                ModellingFilter modellingFilter = new() { AnalyseRemainingRules = true };
                ModellingVarianceResult result = await varianceAnalysis.AnalyseRulesVsModelledConnections(Connections, modellingFilter);

                ClassicAssert.AreEqual(2, result.ConnsNotImplemented.Count);
                ClassicAssert.AreEqual("Conn1", result.ConnsNotImplemented[0].Name);
                ClassicAssert.AreEqual("Conn2", result.ConnsNotImplemented[1].Name);
                ClassicAssert.AreEqual(1, result.RuleDifferences.Count);
                ClassicAssert.AreEqual("Conn3", result.RuleDifferences[0].ModelledConnection.Name);
                ClassicAssert.AreEqual(1, result.UnModelledRules.Count);
                ClassicAssert.AreEqual(14, result.UnModelledRules[1].Count);
                ClassicAssert.AreEqual("FWOC1", result.UnModelledRules[1][0].Name);
                ClassicAssert.AreEqual("xxxFWOC2yyy", result.UnModelledRules[1][1].Name);
            }
            finally
            {
                userConfig.ModModelledMarker = "FWOC";
                userConfig.ModModelledMarkerLocation = MarkerLocation.Rulename;
            }
        }

        [Test]
        public async Task TestAnalyseRulesToReport()
        {
            List<ModellingConnection> Connections = [Connection1];
            ModellingVarianceAnalysis varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, userConfig, Application, DefaultInit.DoNothing);
            ModellingFilter modellingFilter = new() { RulesForDeletedConns = true };
            ModellingVarianceResult result = await varianceAnalysis.AnalyseRulesVsModelledConnections(Connections, modellingFilter);

            ClassicAssert.AreEqual(1, result.UnModelledRules.Count);
            ClassicAssert.AreEqual("NonModelledRule", result.UnModelledRules[1][0].Name);

            List<ManagementReport> reports = result.UnmodelledRuleDataToReport();

            ClassicAssert.AreEqual(1, reports.Count);
            ClassicAssert.AreEqual(1, reports[0].Devices.Length);
            ClassicAssert.AreEqual(1, reports[0].Devices[0].GetRuleList().Count);
            ClassicAssert.AreEqual("NonModelledRule", reports[0].Devices[0].GetRuleList()?[0].Name);
            ClassicAssert.AreEqual("XXX3", reports[0].Devices[0].GetRuleList()?[0].Comment);
            ClassicAssert.AreEqual(1, reports[0].Devices[0].GetRuleList()?[0].Froms.Length);
            ClassicAssert.AreEqual("AppServerUnchanged", reports[0].Devices[0].GetRuleList()?[0].Froms[0].Object.Name);
        }

        [Test]
        public async Task TestAnalyseRuleStatus()
        {
            List<ModellingConnection> Connections = [Connection1, Connection2, Connection3];
            ModellingVarianceAnalysis varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, userConfig, Application, DefaultInit.DoNothing);
            ModellingFilter modellingFilter = new();
            ModellingVarianceResult result = await varianceAnalysis.AnalyseRulesVsModelledConnections(Connections, modellingFilter, false);

            ClassicAssert.AreEqual(1, result.UnModelledRules.Count);
            ClassicAssert.AreEqual(1, result.UnModelledRules[1].Count);
            ClassicAssert.AreEqual("NonModelledRule", result.UnModelledRules[1][0].Name);
            ClassicAssert.AreEqual(1, result.ConnsNotImplemented.Count);
            ClassicAssert.AreEqual(3, result.ConnsNotImplemented[0].Id);
            ClassicAssert.AreEqual("Conn3", result.ConnsNotImplemented[0].Name);
            ClassicAssert.AreEqual(1, result.RuleDifferences.Count);
            ClassicAssert.AreEqual("Conn1", result.RuleDifferences[0].ModelledConnection.Name);
            ClassicAssert.AreEqual(2, result.RuleDifferences[0].ImplementedRules.Count);
            ClassicAssert.AreEqual(0, result.DifferingAppRoles.Count);
        }

        [Test]
        public async Task TestAnalyseRuleStatusServiceMultiplicity()
        {
            // Object multiplicity must never count as a variance: the modelled connection lists the
            // same service twice while its production rule (Rule2, matched via ConnId 2) lists it once.
            // Both the status/quick path (fullAnalysis = false) and the report/full path
            // (fullAnalysis = true) must therefore treat the connection as implemented.
            ModellingConnection connDuplicateSvc = new()
            {
                Id = 2,
                Name = "Conn2Duplicate",
                SourceAppServers = [new() { Content = AS1 }],
                DestinationAppRoles = [new() { Content = AR3 }],
                Services = [new() { Content = Svc1 }, new() { Content = Svc1Duplicate }]
            };
            List<ModellingConnection> Connections = [connDuplicateSvc];
            ModellingFilter modellingFilter = new();

            ModellingVarianceAnalysis statusAnalysis = new(varianceAnalysisApiConnection, extStateHandler, userConfig, Application, DefaultInit.DoNothing);
            ModellingVarianceResult statusResult = await statusAnalysis.AnalyseRulesVsModelledConnections(Connections, modellingFilter, false);

            ClassicAssert.AreEqual(0, statusResult.ConnsNotImplemented.Count);
            ClassicAssert.AreEqual(0, statusResult.RuleDifferences.Count);

            ModellingVarianceAnalysis reportAnalysis = new(varianceAnalysisApiConnection, extStateHandler, userConfig, Application, DefaultInit.DoNothing);
            ModellingVarianceResult reportResult = await reportAnalysis.AnalyseRulesVsModelledConnections(Connections, modellingFilter);

            ClassicAssert.AreEqual(0, reportResult.ConnsNotImplemented.Count);
            ClassicAssert.AreEqual(0, reportResult.RuleDifferences.Count);
        }

        [Test]
        public async Task TestAnalyseRuleStatusSingleUpdatableObject()
        {
            // Control case: one updatable object mapped to one placeholder area is recognized.
            userConfig.ModUpdatableObjAreas = "[{\"area_id\":3,\"use_in_src\":false,\"use_in_dst\":true}]";
            try
            {
                ModellingConnection connOneUpdObj = new()
                {
                    Id = 9,
                    Name = "Conn9",
                    SourceAppServers = [new() { Content = AS1 }],
                    DestinationAreas = [new() { Content = new ModellingNetworkArea() { Id = 3, Name = "NA-UpdArea" } }],
                    Services = [new() { Content = Svc1 }],
                    ExtraConfigs = [new() { ExtraConfigType = "updatable_obj", ExtraConfigText = "UpdObj1" }]
                };
                List<ModellingConnection> connections = [connOneUpdObj];
                ModellingVarianceAnalysis varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, userConfig, Application, DefaultInit.DoNothing);
                ModellingVarianceResult result = await varianceAnalysis.AnalyseRulesVsModelledConnections(connections, new(), false);

                ClassicAssert.AreEqual(0, result.ConnsNotImplemented.Count);
                ClassicAssert.AreEqual(0, result.RuleDifferences.Count);
            }
            finally
            {
                userConfig.ModUpdatableObjAreas = "";
            }
        }

        [Test]
        public async Task TestAnalyseRuleStatusMultipleUpdatableObjects()
        {
            // Issue #4979: two updatable objects (rule FWOC8: UpdObj1 + UpdObj2) modelled by a single
            // placeholder area must still be recognized as implementation.
            userConfig.ModUpdatableObjAreas = "[{\"area_id\":3,\"use_in_src\":false,\"use_in_dst\":true}]";
            try
            {
                ModellingConnection connTwoUpdObj = new()
                {
                    Id = 8,
                    Name = "Conn8",
                    SourceAppServers = [new() { Content = AS1 }],
                    DestinationAreas = [new() { Content = new ModellingNetworkArea() { Id = 3, Name = "NA-UpdArea" } }],
                    Services = [new() { Content = Svc1 }],
                    ExtraConfigs = [new() { ExtraConfigType = "updatable_obj", ExtraConfigText = "UpdObj1" },
                                    new() { ExtraConfigType = "updatable_obj", ExtraConfigText = "UpdObj2" }]
                };
                List<ModellingConnection> connections = [connTwoUpdObj];
                ModellingVarianceAnalysis varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, userConfig, Application, DefaultInit.DoNothing);
                ModellingVarianceResult result = await varianceAnalysis.AnalyseRulesVsModelledConnections(connections, new(), false);

                ClassicAssert.AreEqual(0, result.ConnsNotImplemented.Count);
                ClassicAssert.AreEqual(0, result.RuleDifferences.Count);
            }
            finally
            {
                userConfig.ModUpdatableObjAreas = "";
            }
        }

        [Test]
        public async Task TestAnalyseRuleStatusSingleUpdatableObjectDoesNotMatchMultipleAreas()
        {
            userConfig.ModUpdatableObjAreas = "[{\"area_id\":1,\"use_in_src\":false,\"use_in_dst\":true}, {\"area_id\":3,\"use_in_src\":false,\"use_in_dst\":true}]";
            try
            {
                ModellingConnection connWithMultipleAreas = new()
                {
                    Id = 9,
                    Name = "Conn9",
                    SourceAppServers = [new() { Content = AS1 }],
                    DestinationAreas = [new() { Content = new ModellingNetworkArea() { Id = 1, Name = "NA-UpdArea1" } },
                                        new() { Content = new ModellingNetworkArea() { Id = 3, Name = "NA-UpdArea3" } }],
                    Services = [new() { Content = Svc1 }],
                    ExtraConfigs = [new() { ExtraConfigType = "updatable_obj", ExtraConfigText = "UpdObj1" }]
                };
                List<ModellingConnection> connections = [connWithMultipleAreas];
                ModellingVarianceAnalysis varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, userConfig, Application, DefaultInit.DoNothing);
                ModellingVarianceResult result = await varianceAnalysis.AnalyseRulesVsModelledConnections(connections, new(), false);

                ClassicAssert.AreEqual(0, result.ConnsNotImplemented.Count);
                ClassicAssert.AreEqual(1, result.RuleDifferences.Count);
            }
            finally
            {
                userConfig.ModUpdatableObjAreas = "";
            }
        }

        [Test]
        public async Task TestAnalyseRuleStatusMultipleSpecialUserObjects()
        {
            // Issue #4979: two special user objects (rule FWOC10: SpecObj1 + SpecObj2 in source) modelled
            // by a single placeholder area must still be recognized as implementation.
            ModellingConnection connTwoSpecUsers = new()
            {
                Id = 10,
                Name = "Conn10",
                SourceAppServers = [new() { Content = AS1 }],
                SourceAreas = [new() { Content = new ModellingNetworkArea() { Id = 1, Name = "NA-SpecUserArea" } }],
                DestinationAppRoles = [new() { Content = AR3 }],
                Services = [new() { Content = Svc1 }],
                ExtraConfigs = [new() { ExtraConfigType = "IDA_user", ExtraConfigText = "SpecObj1" },
                                new() { ExtraConfigType = "IDA_user", ExtraConfigText = "SpecObj2" }]
            };
            List<ModellingConnection> connections = [connTwoSpecUsers];
            ModellingVarianceAnalysis varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, userConfig, Application, DefaultInit.DoNothing);
            ModellingVarianceResult result = await varianceAnalysis.AnalyseRulesVsModelledConnections(connections, new(), false);

            ClassicAssert.AreEqual(0, result.ConnsNotImplemented.Count);
            ClassicAssert.AreEqual(0, result.RuleDifferences.Count);
        }

        [Test]
        public async Task TestAnalyseRuleStatusSpecialUserObjectWithoutIp()
        {
            ModellingConnection connSpecUserWithoutIp = new()
            {
                Id = 12,
                Name = "Conn12",
                SourceAppServers = [new() { Content = AS1 }],
                SourceAreas = [new() { Content = new ModellingNetworkArea() { Id = 1, Name = "NA-SpecUserArea" } }],
                DestinationAppRoles = [new() { Content = AR3 }],
                Services = [new() { Content = Svc1 }],
                ExtraConfigs = [new() { ExtraConfigType = "IDA_user", ExtraConfigText = "SpecObjWithoutIp" }]
            };

            List<ModellingConnection> connections = [connSpecUserWithoutIp];
            ModellingVarianceAnalysis varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, userConfig, Application, DefaultInit.DoNothing);
            ModellingVarianceResult result = await varianceAnalysis.AnalyseRulesVsModelledConnections(connections, new(), false);

            ClassicAssert.AreEqual(0, result.ConnsNotImplemented.Count);
            ClassicAssert.AreEqual(0, result.RuleDifferences.Count);
        }

        [Test]
        public async Task TestAnalyseRuleStatusSingleSpecialUserDoesNotMatchMultipleAreas()
        {
            ModellingConnection connWithMultipleAreas = new()
            {
                Id = 11,
                Name = "Conn11",
                SourceAppServers = [new() { Content = AS1 }],
                SourceAreas = [new() { Content = new ModellingNetworkArea() { Id = 1, Name = "NA-SpecUserArea1" } },
                               new() { Content = new ModellingNetworkArea() { Id = 3, Name = "NA-SpecUserArea3" } }],
                DestinationAppRoles = [new() { Content = AR3 }],
                Services = [new() { Content = Svc1 }],
                ExtraConfigs = [new() { ExtraConfigType = "IDA_user", ExtraConfigText = "SpecObj1" }]
            };
            List<ModellingConnection> connections = [connWithMultipleAreas];
            ModellingVarianceAnalysis varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, userConfig, Application, DefaultInit.DoNothing);
            ModellingVarianceResult result = await varianceAnalysis.AnalyseRulesVsModelledConnections(connections, new(), false);

            ClassicAssert.AreEqual(0, result.ConnsNotImplemented.Count);
            ClassicAssert.AreEqual(1, result.RuleDifferences.Count);
        }

        [TestCase("IDA_user")]
        [TestCase("updatable_obj")]
        public async Task TestAnalyseRuleStatusNormallyMatchedObjectDoesNotMatchPlaceholder(string extraConfigType)
        {
            bool isUpdatableObject = extraConfigType == "updatable_obj";
            if (isUpdatableObject)
            {
                userConfig.ModUpdatableObjAreas = "[{\"area_id\":1,\"use_in_src\":true,\"use_in_dst\":false}]";
            }
            try
            {
                ModellingConnection connWithNormallyMatchedObject = new()
                {
                    Id = 2,
                    Name = "Conn2",
                    SourceAppServers = [new() { Content = AS1 }],
                    SourceAreas = [new() { Content = new ModellingNetworkArea() { Id = 1, Name = "NA-PlaceholderArea" } }],
                    DestinationAppRoles = [new() { Content = AR3 }],
                    Services = [new() { Content = Svc1 }],
                    ExtraConfigs = [new() { ExtraConfigType = extraConfigType, ExtraConfigText = "AppServerUnchanged" }]
                };
                List<ModellingConnection> connections = [connWithNormallyMatchedObject];
                ModellingVarianceAnalysis varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, userConfig, Application, DefaultInit.DoNothing);
                ModellingVarianceResult result = await varianceAnalysis.AnalyseRulesVsModelledConnections(connections, new(), false);

                ClassicAssert.AreEqual(0, result.ConnsNotImplemented.Count);
                ClassicAssert.AreEqual(1, result.RuleDifferences.Count);
            }
            finally
            {
                if (isUpdatableObject)
                {
                    userConfig.ModUpdatableObjAreas = "";
                }
            }
        }

        [Test]
        public async Task TestAnalyseRuleStatusMultipleIpLessSpecialUserObjectsOutsideSpecialTypeAllowList()
        {
            ModellingConnection connWithIpLessHostObjects = new()
            {
                Id = 15,
                Name = "Conn15",
                SourceAppServers = [new() { Content = AS1 }],
                SourceAreas = [new() { Content = new ModellingNetworkArea() { Id = 1, Name = "NA-SpecUserArea" } }],
                DestinationAppRoles = [new() { Content = AR3 }],
                Services = [new() { Content = Svc1 }],
                ExtraConfigs =
                [
                    new() { ExtraConfigType = "IDA_user", ExtraConfigText = "HostObjWithoutIp1" },
                    new() { ExtraConfigType = "IDA_user", ExtraConfigText = "HostObjWithoutIp2" }
                ]
            };

            List<ModellingConnection> connections = [connWithIpLessHostObjects];
            ModellingVarianceAnalysis varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, userConfig, Application, DefaultInit.DoNothing);
            ModellingVarianceResult result = await varianceAnalysis.AnalyseRulesVsModelledConnections(connections, new(), false);

            ClassicAssert.AreEqual(0, result.ConnsNotImplemented.Count);
            ClassicAssert.AreEqual(0, result.RuleDifferences.Count);
        }

        [Test]
        public async Task TestAnalyseRuleStatusSpecialUserObjects()
        {
            List<ModellingConnection> Connections = [Connection4];
            ModellingVarianceAnalysis varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, userConfig, Application, DefaultInit.DoNothing);
            ModellingFilter modellingFilter = new();
            ModellingVarianceResult result = await varianceAnalysis.AnalyseRulesVsModelledConnections(Connections, modellingFilter, false);

            ClassicAssert.AreEqual(0, result.ConnsNotImplemented.Count);
            ClassicAssert.AreEqual(1, result.RuleDifferences.Count);
            ClassicAssert.AreEqual("Conn4", result.RuleDifferences[0].ModelledConnection.Name);
            ClassicAssert.AreEqual(1, result.RuleDifferences[0].ImplementedRules.Count);
            ClassicAssert.AreEqual(0, result.RuleDifferences[0].ImplementedRules[0].DisregardedFroms.Length);
            ClassicAssert.AreEqual(0, result.RuleDifferences[0].ImplementedRules[0].DisregardedTos.Length);
            ClassicAssert.AreEqual(2, result.RuleDifferences[0].ImplementedRules[0].Froms.Length);
            ClassicAssert.AreEqual(1, result.RuleDifferences[0].ImplementedRules[0].Tos.Length);
            ClassicAssert.AreEqual("SpecObj2", result.RuleDifferences[0].ImplementedRules[0].Tos[0].Object.Name);
            ClassicAssert.AreEqual(1, result.RuleDifferences[0].ImplementedRules[0].UnusedSpecialUserObjects.Count);

            userConfig.RuleRecognitionOption = grpNameRecogOpt;
            varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, userConfig, Application, DefaultInit.DoNothing);
            result = await varianceAnalysis.AnalyseRulesVsModelledConnections(Connections, modellingFilter);

            ClassicAssert.AreEqual(0, result.ConnsNotImplemented.Count);
            ClassicAssert.AreEqual(1, result.RuleDifferences.Count);
            ClassicAssert.AreEqual("Conn4", result.RuleDifferences[0].ModelledConnection.Name);
            ClassicAssert.AreEqual(1, result.RuleDifferences[0].ImplementedRules.Count);
            ClassicAssert.AreEqual(0, result.RuleDifferences[0].ImplementedRules[0].DisregardedFroms.Length);
            ClassicAssert.AreEqual(0, result.RuleDifferences[0].ImplementedRules[0].DisregardedTos.Length);
            ClassicAssert.AreEqual(2, result.RuleDifferences[0].ImplementedRules[0].Froms.Length);
            ClassicAssert.AreEqual("SpecObj1", result.RuleDifferences[0].ImplementedRules[0].Froms[0].Object.Name);
            ClassicAssert.IsFalse(result.RuleDifferences[0].ImplementedRules[0].Froms[0].Object.IsSurplus);
            ClassicAssert.AreEqual("AppServerUnchanged", result.RuleDifferences[0].ImplementedRules[0].Froms[1].Object.Name);
            ClassicAssert.IsFalse(result.RuleDifferences[0].ImplementedRules[0].Froms[1].Object.IsSurplus);
            ClassicAssert.AreEqual(1, result.RuleDifferences[0].ImplementedRules[0].Tos.Length);
            ClassicAssert.AreEqual("SpecObj2", result.RuleDifferences[0].ImplementedRules[0].Tos[0].Object.Name);
            ClassicAssert.IsFalse(result.RuleDifferences[0].ImplementedRules[0].Tos[0].Object.IsSurplus);
            ClassicAssert.AreEqual(1, result.RuleDifferences[0].ImplementedRules[0].UnusedSpecialUserObjects.Count);
            ClassicAssert.AreEqual("specobj3", result.RuleDifferences[0].ImplementedRules[0].UnusedSpecialUserObjects[0]);

            userConfig.RuleRecognitionOption = stdRecogOpt;
        }

        [Test]
        public async Task TestAnalyseRuleStatusAsync()
        {
            List<ModellingConnection> Connections = [new(Connection1), new(Connection2), new(Connection3), new(Connection4), new(Connection5)];
            ModellingVarianceAnalysis varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, userConfig, Application, DefaultInit.DoNothing);
            await varianceAnalysis.AnalyseConnsForStatusAsync(Connections, 0);

            ClassicAssert.IsTrue(Connections[0].Props?.ContainsKey(ConState.VarianceChecked.ToString()));
            ClassicAssert.IsTrue(Connections[0].Props?.ContainsKey(ConState.VarianceFound.ToString()));
            ClassicAssert.IsFalse(Connections[0].Props?.ContainsKey(ConState.NotImplemented.ToString()));

            ClassicAssert.IsTrue(Connections[1].Props?.ContainsKey(ConState.VarianceChecked.ToString()));
            ClassicAssert.IsFalse(Connections[1].Props?.ContainsKey(ConState.VarianceFound.ToString()));
            ClassicAssert.IsFalse(Connections[1].Props?.ContainsKey(ConState.NotImplemented.ToString()));

            ClassicAssert.IsTrue(Connections[2].Props?.ContainsKey(ConState.VarianceChecked.ToString()));
            ClassicAssert.IsFalse(Connections[2].Props?.ContainsKey(ConState.VarianceFound.ToString()));
            ClassicAssert.IsTrue(Connections[2].Props?.ContainsKey(ConState.NotImplemented.ToString()));

            ClassicAssert.IsTrue(Connections[3].Props?.ContainsKey(ConState.VarianceChecked.ToString()));
            ClassicAssert.IsTrue(Connections[3].Props?.ContainsKey(ConState.VarianceFound.ToString()));
            ClassicAssert.IsFalse(Connections[3].Props?.ContainsKey(ConState.NotImplemented.ToString()));

            ClassicAssert.IsTrue(Connections[4].Props?.ContainsKey(ConState.VarianceChecked.ToString()));
            ClassicAssert.IsFalse(Connections[4].Props?.ContainsKey(ConState.VarianceFound.ToString()));
            ClassicAssert.IsFalse(Connections[4].Props?.ContainsKey(ConState.NotImplemented.ToString()));
        }

        [Test]
        public async Task TestNameFieldRuleOwnerPreFilterRouting()
        {
            SimulatedUserConfig config = CreateNameFieldPreFilterUserConfig();

            RuleOwnerPreFilterRoutingApiConn apiWithRules = new() { ReturnRuleOwnerRules = true };
            ModellingVarianceAnalysis analysisWithRules = new(apiWithRules, extStateHandler, config, Application, DefaultInit.DoNothing);

            await analysisWithRules.AnalyseRulesVsModelledConnections([], new(), false);

            Assert.That(apiWithRules.Queries, Does.Contain(RuleQueries.getModelledRulesByRuleOwnerNameField));
            Assert.That(apiWithRules.Queries, Does.Not.Contain(RuleQueries.getModelledRulesByManagementName));

            // an empty result is the correct answer once a mapping exists, so no marker query follows
            RuleOwnerPreFilterRoutingApiConn apiWithoutRules = new() { ReturnRuleOwnerRules = false };
            ModellingVarianceAnalysis analysisWithoutRules = new(apiWithoutRules, extStateHandler, config, Application, DefaultInit.DoNothing);

            await analysisWithoutRules.AnalyseRulesVsModelledConnections([], new(), false);

            Assert.That(apiWithoutRules.Queries, Does.Contain(RuleQueries.getModelledRulesByRuleOwnerNameField));
            Assert.That(apiWithoutRules.Queries, Does.Not.Contain(RuleQueries.getModelledRulesByManagementName));
        }

        [Test]
        public async Task TestNameFieldRuleOwnerPreFilterUsedForRequestFlow()
        {
            SimulatedUserConfig config = CreateNameFieldPreFilterUserConfig();
            RuleOwnerPreFilterRoutingApiConn apiConnection = new();
            ModellingVarianceAnalysis analysis = new(apiConnection, extStateHandler, config, Application, DefaultInit.DoNothing);

            await analysis.AnalyseModelledConnectionsForRequest([]);

            Assert.That(apiConnection.Queries, Does.Contain(RuleQueries.getModelledRulesByRuleOwnerNameField));
            Assert.That(apiConnection.Queries, Does.Not.Contain(RuleQueries.getModelledRulesByManagementName));
        }

        [Test]
        public void TestNameFieldRuleOwnerMappingQueriesIncludeRemovedConnections()
        {
            Assert.That(ModellingQueries.getOwnersForRuleOwnerNameField, Does.Not.Contain("removed:"));
            Assert.That(ModellingQueries.getOwnersForRuleOwnerNameFieldFilteredByOwner, Does.Not.Contain("removed:"));
        }

        [Test]
        public void TestNameFieldRuleOwnerPreFilterCompletenessQueryExcludesExistingOwnerMappings()
        {
            Assert.That(RuleQueries.getNameFieldRuleOwnerPreFilterCompletenessRules, Does.Contain("_not:"));
            Assert.That(RuleQueries.getNameFieldRuleOwnerPreFilterCompletenessRules, Does.Contain("rule_owners:"));
            Assert.That(RuleQueries.getNameFieldRuleOwnerPreFilterCompletenessRules, Does.Contain("owner_id: { _eq: $ownerId }"));
            Assert.That(RuleQueries.getNameFieldRuleOwnerPreFilterCompletenessRules, Does.Contain("owner_mapping_source_id: { _eq: $ownerMappingSourceId }"));
            Assert.That(RuleQueries.getNameFieldRuleOwnerPreFilterCompletenessRules, Does.Contain("removed: { _is_null: true }"));
        }

        [Test]
        public void TestRelevantImportQueryIncludesSubManagementsForRuleOwnerPendingImportScope()
        {
            Assert.That(ReportQueries.getRelevantImportIdsAtTime, Does.Contain("managementByMultiDeviceManagerId"));
            Assert.That(ReportQueries.getRelevantImportIdsAtTime, Does.Contain("id: mgm_id"));
        }

        [Test]
        public async Task TestNameFieldRuleOwnerPreFilterFindsDeletedConnectionForRequestFlow()
        {
            SimulatedUserConfig config = CreateNameFieldPreFilterUserConfig();
            RuleOwnerPreFilterDeletedConnectionApiConn apiConnection = new();
            ModellingVarianceAnalysis analysis = new(apiConnection, extStateHandler, config, Application, DefaultInit.DoNothing);

            ModellingConnection deletedConnection = new()
            {
                Id = 5047,
                Name = "DeletedConn5047",
                Removed = true,
                Services = [new() { Content = Svc1 }],
                ExtraConfigs = [new() { ExtraConfigType = "Doku_Reason", ExtraConfigText = "deleted model reference" }]
            };

            List<WfReqTask> taskList = await analysis.AnalyseModelledConnectionsForRequest([deletedConnection]);

            Assert.That(apiConnection.Queries, Does.Contain(RuleQueries.getModelledRulesByRuleOwnerNameField));
            Assert.That(apiConnection.Queries, Does.Not.Contain(RuleQueries.getModelledRulesByManagementName));
            Assert.That(taskList, Has.Some.Matches<WfReqTask>(task =>
                task.TaskType == WfTaskType.rule_delete.ToString()
                && task.Title == "Delete Rule: FWOC5047"));
        }

        [Test]
        public async Task TestNameFieldRuleOwnerPreFilterSkippedForPendingRuleOwnerMapping()
        {
            SimulatedUserConfig config = CreateNameFieldPreFilterUserConfig();
            RuleOwnerPreFilterRoutingApiConn apiConnection = new() { HasPendingRuleOwnerMappingImport = true };
            ModellingVarianceAnalysis analysis = new(apiConnection, extStateHandler, config, Application, DefaultInit.DoNothing);

            await analysis.AnalyseRulesVsModelledConnections([], new(), false);

            Assert.That(apiConnection.Queries, Does.Contain(ImportQueries.getPendingRuleAffectingImports));
            Assert.That(apiConnection.Queries, Does.Not.Contain(RuleQueries.getModelledRulesByRuleOwnerNameField));
            Assert.That(apiConnection.Queries, Does.Contain(RuleQueries.getModelledRulesByManagementName));
        }

        [Test]
        public async Task TestNameFieldRuleOwnerPreFilterSkippedForPendingRuleOwnerMappingOnSameManagement()
        {
            SimulatedUserConfig config = CreateNameFieldPreFilterUserConfig();
            RuleOwnerPreFilterRoutingApiConn apiConnection = new()
            {
                HasPendingRuleOwnerMappingImport = true,
                PendingRuleOwnerMappingMgmId = 1
            };
            ModellingVarianceAnalysis analysis = new(apiConnection, extStateHandler, config, Application, DefaultInit.DoNothing);

            await analysis.AnalyseRulesVsModelledConnections([], new(), false);

            Assert.That(apiConnection.Queries, Does.Contain(ImportQueries.getPendingRuleAffectingImports));
            Assert.That(apiConnection.Queries, Does.Not.Contain(RuleQueries.getModelledRulesByRuleOwnerNameField));
            Assert.That(apiConnection.Queries, Does.Contain(RuleQueries.getModelledRulesByManagementName));
        }

        [Test]
        public async Task TestNameFieldRuleOwnerPreFilterUsedForPendingRuleOwnerMappingOnForeignManagement()
        {
            SimulatedUserConfig config = CreateNameFieldPreFilterUserConfig();
            RuleOwnerPreFilterRoutingApiConn apiConnection = new()
            {
                HasPendingRuleOwnerMappingImport = true,
                PendingRuleOwnerMappingMgmId = 2
            };
            ModellingVarianceAnalysis analysis = new(apiConnection, extStateHandler, config, Application, DefaultInit.DoNothing);

            await analysis.AnalyseRulesVsModelledConnections([], new(), false);

            Assert.That(apiConnection.Queries, Does.Contain(ImportQueries.getPendingRuleAffectingImports));
            Assert.That(apiConnection.Queries, Does.Contain(RuleQueries.getModelledRulesByRuleOwnerNameField));
            Assert.That(apiConnection.Queries, Does.Not.Contain(RuleQueries.getModelledRulesByManagementName));
        }

        [Test]
        public async Task TestNameFieldRuleOwnerPreFilterSkippedForPendingRuleOwnerMappingOnSubManagement()
        {
            SimulatedUserConfig config = CreateNameFieldPreFilterUserConfig();
            RuleOwnerPreFilterRoutingApiConn apiConnection = new()
            {
                HasPendingRuleOwnerMappingImport = true,
                PendingRuleOwnerMappingMgmId = 2,
                RelevantImportSubManagementIds = [2]
            };
            ModellingVarianceAnalysis analysis = new(apiConnection, extStateHandler, config, Application, DefaultInit.DoNothing);

            await analysis.AnalyseRulesVsModelledConnections([], new(), false);

            Assert.That(apiConnection.Queries, Does.Contain(ImportQueries.getPendingRuleAffectingImports));
            Assert.That(apiConnection.Queries, Does.Not.Contain(RuleQueries.getModelledRulesByRuleOwnerNameField));
            Assert.That(apiConnection.Queries, Does.Contain(RuleQueries.getModelledRulesByManagementName));
        }

        [Test]
        public async Task TestNameFieldRuleOwnerPreFilterFallsBackWhenPrefilterQueryFails()
        {
            SimulatedUserConfig config = CreateNameFieldPreFilterUserConfig();
            RuleOwnerPreFilterRoutingApiConn apiConnection = new() { ThrowOnRuleOwnerPreFilter = true };
            ModellingVarianceAnalysis analysis = new(apiConnection, extStateHandler, config, Application, DefaultInit.DoNothing);

            await analysis.AnalyseRulesVsModelledConnections([], new(), false);

            Assert.That(apiConnection.Queries, Does.Contain(ImportQueries.getPendingRuleAffectingImports));
            Assert.That(apiConnection.Queries, Does.Contain(RuleQueries.getModelledRulesByRuleOwnerNameField));
            Assert.That(apiConnection.Queries, Does.Contain(RuleQueries.getModelledRulesByManagementName));
        }

        [Test]
        public async Task TestNameFieldRuleOwnerPreFilterSkippedForAnalyseRemainingRules()
        {
            SimulatedUserConfig config = CreateNameFieldPreFilterUserConfig();
            RuleOwnerPreFilterRoutingApiConn apiConnection = new();
            ModellingVarianceAnalysis analysis = new(apiConnection, extStateHandler, config, Application, DefaultInit.DoNothing);

            await analysis.AnalyseRulesVsModelledConnections([], new() { AnalyseRemainingRules = true }, false);

            Assert.That(apiConnection.Queries, Does.Not.Contain(RuleQueries.getModelledRulesByRuleOwnerNameField));
        }

        [Test]
        public async Task TestNameFieldRuleOwnerPreFilterStrictCompletenessFallsBackForMissingMapping()
        {
            SimulatedUserConfig config = CreateNameFieldPreFilterUserConfig();
            RuleOwnerPreFilterRoutingApiConn apiConnection = new()
            {
                HasMissingRuleOwnerPreFilterCompletenessMapping = true
            };
            ModellingVarianceAnalysis analysis = new(apiConnection, extStateHandler, config, Application, DefaultInit.DoNothing);

            await analysis.AnalyseRulesVsModelledConnections([], new() { RulesForDeletedConns = true, VerifyRuleOwnerPreFilterCompleteness = true }, false);

            Assert.That(apiConnection.Queries, Does.Contain(ModellingQueries.getOwnersForRuleOwnerNameFieldFilteredByOwner));
            Assert.That(apiConnection.Queries, Does.Contain(RuleQueries.getNameFieldRuleOwnerPreFilterCompletenessRules));
            Assert.That(apiConnection.Queries, Does.Not.Contain(RuleQueries.getModelledRulesByRuleOwnerNameField));
            Assert.That(apiConnection.Queries, Does.Contain(RuleQueries.getModelledRulesByManagementName));
        }

        [Test]
        public async Task TestNameFieldRuleOwnerPreFilterSkippedWhileRebuildRunning()
        {
            SimulatedUserConfig config = CreateNameFieldPreFilterUserConfig();
            RuleOwnerPreFilterRoutingApiConn apiConnection = new() { HasRunningRuleOwnerRebuild = true };
            ModellingVarianceAnalysis analysis = new(apiConnection, extStateHandler, config, Application, DefaultInit.DoNothing);

            await analysis.AnalyseRulesVsModelledConnections([], new(), false);

            Assert.That(apiConnection.Queries, Does.Contain(ImportQueries.getRunningRuleOwnerRebuild));
            Assert.That(apiConnection.Queries, Does.Not.Contain(RuleQueries.getModelledRulesByRuleOwnerNameField));
            Assert.That(apiConnection.Queries, Does.Contain(RuleQueries.getModelledRulesByManagementName));
        }

        [Test]
        public async Task TestNameFieldRuleOwnerPreFilterFallsBackWhenNoMappingExists()
        {
            SimulatedUserConfig config = CreateNameFieldPreFilterUserConfig();
            RuleOwnerPreFilterRoutingApiConn apiConnection = new()
            {
                ReturnRuleOwnerRules = false,
                HasAnyActiveRuleOwnerMapping = false
            };
            ModellingVarianceAnalysis analysis = new(apiConnection, extStateHandler, config, Application, DefaultInit.DoNothing);

            await analysis.AnalyseRulesVsModelledConnections([], new(), false);

            Assert.That(apiConnection.Queries, Does.Contain(RuleQueries.getModelledRulesByRuleOwnerNameField));
            Assert.That(apiConnection.Queries, Does.Contain(RuleQueries.getModelledRulesByManagementName));
        }

        [Test]
        public async Task TestNameFieldRuleOwnerPreFilterWaitsForPendingMappingWhenAllowed()
        {
            SimulatedUserConfig config = CreateNameFieldPreFilterUserConfig();
            config.VarianceNameFieldWaitTime = 10;
            RuleOwnerPreFilterRoutingApiConn apiConnection = new()
            {
                HasPendingRuleOwnerMappingImport = true,
                ClearPendingAfterStateReads = 1
            };
            ModellingVarianceAnalysis analysis = new(apiConnection, extStateHandler, config, Application, DefaultInit.DoNothing)
            {
                DelayAsync = (_, _) => Task.CompletedTask
            };

            await analysis.AnalyseRulesVsModelledConnections([], new() { AllowWaitForRuleOwnerMapping = true }, false);

            Assert.That(apiConnection.PrefilterStateReads, Is.GreaterThan(1));
            Assert.That(apiConnection.Queries, Does.Contain(RuleQueries.getModelledRulesByRuleOwnerNameField));
            Assert.That(apiConnection.Queries, Does.Not.Contain(RuleQueries.getModelledRulesByManagementName));
        }

        [Test]
        public async Task TestNameFieldRuleOwnerPreFilterDoesNotWaitWithoutPermission()
        {
            SimulatedUserConfig config = CreateNameFieldPreFilterUserConfig();
            config.VarianceNameFieldWaitTime = 10;
            RuleOwnerPreFilterRoutingApiConn apiConnection = new()
            {
                HasPendingRuleOwnerMappingImport = true,
                ClearPendingAfterStateReads = 1
            };
            ModellingVarianceAnalysis analysis = new(apiConnection, extStateHandler, config, Application, DefaultInit.DoNothing)
            {
                DelayAsync = (_, _) => Task.CompletedTask
            };

            await analysis.AnalyseRulesVsModelledConnections([], new(), false);

            Assert.That(apiConnection.PrefilterStateReads, Is.EqualTo(1));
            Assert.That(apiConnection.Queries, Does.Contain(RuleQueries.getModelledRulesByManagementName));
        }

        [Test]
        public async Task TestNameFieldRuleOwnerPreFilterDoesNotWaitWhenWaitTimeIsZero()
        {
            SimulatedUserConfig config = CreateNameFieldPreFilterUserConfig();
            config.VarianceNameFieldWaitTime = 0;
            RuleOwnerPreFilterRoutingApiConn apiConnection = new()
            {
                HasPendingRuleOwnerMappingImport = true,
                ClearPendingAfterStateReads = 1
            };
            ModellingVarianceAnalysis analysis = new(apiConnection, extStateHandler, config, Application, DefaultInit.DoNothing)
            {
                DelayAsync = (_, _) => Task.CompletedTask
            };

            await analysis.AnalyseRulesVsModelledConnections([], new() { AllowWaitForRuleOwnerMapping = true }, false);

            Assert.That(apiConnection.PrefilterStateReads, Is.EqualTo(1));
            Assert.That(apiConnection.Queries, Does.Contain(RuleQueries.getModelledRulesByManagementName));
        }

        [Test]
        public async Task TestNameFieldRuleOwnerPreFilterStopsWaitingWhenCancelled()
        {
            SimulatedUserConfig config = CreateNameFieldPreFilterUserConfig();
            config.VarianceNameFieldWaitTime = 10;
            RuleOwnerPreFilterRoutingApiConn apiConnection = new() { HasPendingRuleOwnerMappingImport = true };
            using CancellationTokenSource tokenSource = new();
            tokenSource.Cancel();
            ModellingVarianceAnalysis analysis = new(apiConnection, extStateHandler, config, Application, DefaultInit.DoNothing)
            {
                DelayAsync = (_, _) => Task.CompletedTask,
                CancellationToken = tokenSource.Token
            };

            await analysis.AnalyseRulesVsModelledConnections([], new() { AllowWaitForRuleOwnerMapping = true }, false);

            Assert.That(apiConnection.PrefilterStateReads, Is.EqualTo(1));
            Assert.That(apiConnection.Queries, Does.Contain(RuleQueries.getModelledRulesByManagementName));
        }

        [Test]
        public async Task TestPreFilterFallbackIsReportedOncePerAnalysisOverSeveralManagements()
        {
            SimulatedUserConfig config = CreateNameFieldPreFilterUserConfig();
            RuleOwnerPreFilterRoutingApiConn apiConnection = new()
            {
                ManagementCount = 2,
                HasRunningRuleOwnerRebuild = true
            };
            int userMessages = 0;
            ModellingVarianceAnalysis analysis = new(apiConnection, extStateHandler, config, Application,
                (_, _, _, _) => userMessages++);

            await analysis.AnalyseRulesVsModelledConnections([], new(), false);

            Assert.That(userMessages, Is.EqualTo(1), "the user is told once, not once per management");
            Assert.That(apiConnection.LoggedReasons, Has.Count.EqualTo(1), "the same reason is logged once, not once per management");
            Assert.That(apiConnection.PrefilterStateReads, Is.EqualTo(1), "the state is read once and reused");
            Assert.That(apiConnection.Queries.Count(query => query == RuleQueries.getModelledRulesByManagementName), Is.EqualTo(2));
        }

        [Test]
        public async Task TestPreFilterFallbackIsNotWrittenToDbLogWhenTurnedOff()
        {
            SimulatedUserConfig config = CreateNameFieldPreFilterUserConfig();
            RuleOwnerPreFilterRoutingApiConn apiConnection = new() { HasRunningRuleOwnerRebuild = true };
            int userMessages = 0;
            ModellingVarianceAnalysis analysis = new(apiConnection, extStateHandler, config, Application,
                (_, _, _, _) => userMessages++)
            {
                LogPrefilterFallbackToDb = false
            };

            await analysis.AnalyseRulesVsModelledConnections([], new(), false);

            // the background job: the fall back still happens, only the database log is left out
            Assert.That(apiConnection.LoggedReasons, Is.Empty);
            Assert.That(userMessages, Is.EqualTo(1));
            Assert.That(apiConnection.Queries, Does.Contain(RuleQueries.getModelledRulesByManagementName));
        }

        [Test]
        public async Task TestRuleOwnerMappingIsWaitedForOnlyOncePerAnalysis()
        {
            SimulatedUserConfig config = CreateNameFieldPreFilterUserConfig();
            config.VarianceNameFieldWaitTime = 10;
            RuleOwnerPreFilterRoutingApiConn apiConnection = new()
            {
                ManagementCount = 2,
                HasPendingRuleOwnerMappingImport = true
            };
            int delays = 0;
            ModellingVarianceAnalysis analysis = new(apiConnection, extStateHandler, config, Application, DefaultInit.DoNothing)
            {
                DelayAsync = (_, _) =>
                {
                    delays++;
                    return Task.CompletedTask;
                }
            };

            await analysis.AnalyseRulesVsModelledConnections([], new() { AllowWaitForRuleOwnerMapping = true }, false);

            // 10 seconds at a 2 second poll interval, and only for the first management
            Assert.That(delays, Is.EqualTo(5));
        }

        [Test]
        public async Task TestSharedRuleOwnerWaitStateWaitsAndReportsOnceOverSeveralOwners()
        {
            SimulatedUserConfig config = CreateNameFieldPreFilterUserConfig();
            config.VarianceNameFieldWaitTime = 10;
            RuleOwnerPreFilterRoutingApiConn apiConnection = new() { HasPendingRuleOwnerMappingImport = true };
            RuleOwnerWaitState sharedState = new();
            int delays = 0;
            int userMessages = 0;

            // a report over two owners: one analysis per owner, one state for the report
            for (int ownerIndex = 0; ownerIndex < 2; ownerIndex++)
            {
                ModellingVarianceAnalysis analysis = new(apiConnection, extStateHandler, config, Application,
                    (_, _, _, _) => userMessages++)
                {
                    DelayAsync = (_, _) =>
                    {
                        delays++;
                        return Task.CompletedTask;
                    },
                    WaitState = sharedState
                };
                await analysis.AnalyseRulesVsModelledConnections([], new() { AllowWaitForRuleOwnerMapping = true }, false);
            }

            Assert.Multiple(() =>
            {
                Assert.That(delays, Is.EqualTo(5), "the backlog does not drain, so only the first owner waits");
                Assert.That(userMessages, Is.EqualTo(1), "the user is told once per report, not once per owner");
                Assert.That(apiConnection.LoggedReasons, Has.Count.EqualTo(1), "the same reason is logged once per report");
                Assert.That(apiConnection.Queries.Count(query => query == RuleQueries.getModelledRulesByManagementName), Is.EqualTo(2),
                    "every owner still falls back to the marker query");
            });
        }

        [Test]
        public async Task TestRuleOwnerWaitStateIsPerAnalysisByDefault()
        {
            SimulatedUserConfig config = CreateNameFieldPreFilterUserConfig();
            config.VarianceNameFieldWaitTime = 10;
            RuleOwnerPreFilterRoutingApiConn apiConnection = new() { HasPendingRuleOwnerMappingImport = true };
            int delays = 0;
            int userMessages = 0;

            // separate requests, such as two popups opened one after the other, keep their own state
            for (int request = 0; request < 2; request++)
            {
                ModellingVarianceAnalysis analysis = new(apiConnection, extStateHandler, config, Application,
                    (_, _, _, _) => userMessages++)
                {
                    DelayAsync = (_, _) =>
                    {
                        delays++;
                        return Task.CompletedTask;
                    }
                };
                await analysis.AnalyseRulesVsModelledConnections([], new() { AllowWaitForRuleOwnerMapping = true }, false);
            }

            Assert.Multiple(() =>
            {
                Assert.That(delays, Is.EqualTo(10));
                Assert.That(userMessages, Is.EqualTo(2));
                Assert.That(apiConnection.LoggedReasons, Has.Count.EqualTo(2));
            });
        }

        [Test]
        public async Task TestPreFilterFallbackNamesTheRebuildThatStartedWhileWaiting()
        {
            SimulatedUserConfig config = CreateNameFieldPreFilterUserConfig();
            config.VarianceNameFieldWaitTime = 4;
            RuleOwnerPreFilterRoutingApiConn apiConnection = new()
            {
                HasPendingRuleOwnerMappingImport = true,
                ClearPendingAfterStateReads = 1,
                StartRebuildAfterStateReads = 1
            };
            ModellingVarianceAnalysis analysis = new(apiConnection, extStateHandler, config, Application, DefaultInit.DoNothing)
            {
                DelayAsync = (_, _) => Task.CompletedTask
            };

            await analysis.AnalyseRulesVsModelledConnections([], new() { AllowWaitForRuleOwnerMapping = true }, false);

            // the backlog cleared but a rebuild took over, so that is what has to be recorded
            Assert.That(apiConnection.LoggedReasons, Has.Exactly(1).Contains("reinitialize"));
            Assert.That(apiConnection.LoggedReasons, Has.None.Contains("still waiting"));
            Assert.That(apiConnection.Queries, Does.Contain(RuleQueries.getModelledRulesByManagementName));
        }

        private static readonly List<int> kNonNameFieldMappingSources =
        [
            (int)OwnerMappingSourceStm.IpBased,
            (int)OwnerMappingSourceStm.CustomField,
            (int)OwnerMappingSourceStm.Disabled
        ];

        [Test]
        public async Task TestRuleOwnerPrefilterStateNotReadForOtherMappingSources()
        {
            foreach (int source in kNonNameFieldMappingSources)
            {
                SimulatedUserConfig config = CreateNameFieldPreFilterUserConfig();
                config.OwnerSoruceMappingID = source;
                RuleOwnerPreFilterRoutingApiConn apiConnection = new();
                ModellingVarianceAnalysis analysis = new(apiConnection, extStateHandler, config, Application, DefaultInit.DoNothing);

                await analysis.AnalyseRulesVsModelledConnections([], new() { AllowWaitForRuleOwnerMapping = true }, false);

                Assert.That(apiConnection.Queries, Does.Not.Contain(ImportQueries.getPendingRuleAffectingImports));
                Assert.That(apiConnection.Queries, Does.Not.Contain(RuleQueries.getModelledRulesByRuleOwnerNameField));
                Assert.That(apiConnection.Queries, Does.Contain(RuleQueries.getModelledRulesByManagementName));
            }
        }

        [Test]
        public void TestRuleOwnerPrefilterStateQueriesCheckRebuildAgeAndPolicyChanges()
        {
            Assert.That(ImportQueries.getRunningRuleOwnerRebuild, Does.Contain("stop_time: {_is_null: true}"));
            Assert.That(ImportQueries.getRunningRuleOwnerRebuild, Does.Contain("start_time: {_gt: $rebuildCutoff}"));
            Assert.That(ImportQueries.getPendingRuleAffectingImports, Does.Contain("policy_changes_found: {_eq: true}"));
            Assert.That(ImportQueries.getPendingRuleAffectingImports, Does.Contain("rule_owner_mapping_done: {_eq: false}"));
            Assert.That(OwnerQueries.getAnyActiveRuleOwnerMapping, Does.Contain("removed: {_is_null: true}"));
            Assert.That(OwnerQueries.getAnyActiveRuleOwnerMapping, Does.Contain("limit: 1"));
        }

        private static SimulatedUserConfig CreateNameFieldPreFilterUserConfig()
        {
            return new()
            {
                ModNamingConvention = "{\"networkAreaRequired\":true,\"fixedPartLength\":4,\"freePartLength\":5,\"networkAreaPattern\":\"NA\",\"appRolePattern\":\"AR\"}",
                RuleRecognitionOption = oppRecogOpt,
                OwnerSoruceMappingID = (int)OwnerMappingSourceStm.NameField,
                ModModelledMarker = "FWOC",
                ModModelledMarkerLocation = MarkerLocation.Rulename
            };
        }

        private class RuleOwnerPreFilterRoutingApiConn : SimulatedApiConnection
        {
            public List<string> Queries { get; } = [];
            public bool ReturnRuleOwnerRules { get; init; } = true;
            public bool HasPendingRuleOwnerMappingImport { get; init; } = false;
            public bool ThrowOnRuleOwnerPreFilter { get; init; } = false;
            public int? PendingRuleOwnerMappingMgmId { get; init; }
            public List<int> RelevantImportSubManagementIds { get; init; } = [];
            public bool HasMissingRuleOwnerPreFilterCompletenessMapping { get; init; } = false;
            public bool HasRunningRuleOwnerRebuild { get; init; } = false;
            public bool HasAnyActiveRuleOwnerMapping { get; init; } = true;
            public int PrefilterStateReads { get; private set; }
            public int ClearPendingAfterStateReads { get; init; } = int.MaxValue;
            public int ManagementCount { get; init; } = 1;
            public int StartRebuildAfterStateReads { get; init; } = int.MaxValue;
            public List<string> LoggedReasons { get; } = [];

            public override async Task<QueryResponseType> SendQueryAsync<QueryResponseType>(
                string query,
                object? variables = null,
                string? operationName = null,
                FWO.Api.Client.QueryChunkingOptions? chunkingOptions = null)
            {
                await DefaultInit.DoNothing();
                Queries.Add(query);

                Type responseType = typeof(QueryResponseType);

                if (responseType == typeof(List<ManagementReport>) && query == ReportQueries.getRelevantImportIdsAtTime)
                {
                    List<ManagementReport> managementReports =
                    [
                        new()
                        {
                            Id = 1,
                            Import = new()
                            {
                                ImportAggregate = new()
                                {
                                    ImportAggregateMax = new()
                                    {
                                        RelevantImportId = 1
                                    }
                                }
                            },
                            SubManagements = RelevantImportSubManagementIds
                                .Select(id => new Management { Id = id })
                                .ToList()
                        }
                    ];

                    return (QueryResponseType)(object)managementReports;
                }

                if (responseType == typeof(List<Management>))
                {
                    List<Management> managements = [];
                    for (int managementId = 1; managementId <= ManagementCount; managementId++)
                    {
                        managements.Add(new()
                        {
                            Id = managementId,
                            Name = $"Checkpoint{managementId}",
                            ExtMgtData = $"{{\"id\":\"{managementId}\",\"name\":\"CheckpointExt\"}}"
                        });
                    }

                    return (QueryResponseType)(object)managements;
                }

                if (responseType == typeof(List<ModellingNetworkArea>))
                {
                    return (QueryResponseType)(object)new List<ModellingNetworkArea>();
                }

                if (responseType == typeof(List<ModellingConnection>))
                {
                    if (query == ModellingQueries.getOwnersForRuleOwnerNameFieldFilteredByOwner)
                    {
                        List<ModellingConnection> connections = HasMissingRuleOwnerPreFilterCompletenessMapping
                            ? [new() { Id = 1, AppId = Application.Id }]
                            : [];

                        return (QueryResponseType)(object)connections;
                    }

                    return (QueryResponseType)(object)new List<ModellingConnection>();
                }
                if (responseType == typeof(List<RuleOwner>) && query == OwnerQueries.getAnyActiveRuleOwnerMapping)
                {
                    List<RuleOwner> mapping = HasAnyActiveRuleOwnerMapping ? [new() { RuleId = 1 }] : [];
                    return (QueryResponseType)(object)mapping;
                }

                if (responseType == typeof(ReturnIdWrapper))
                {
                    // AddLogEntry carries the fallback reason as suspectedCause
                    object? cause = variables?.GetType().GetProperty("suspectedCause")?.GetValue(variables);
                    if (cause != null)
                    {
                        LoggedReasons.Add(cause.ToString() ?? "");
                    }

                    return (QueryResponseType)(object)new ReturnIdWrapper();
                }

                if (responseType == typeof(List<ImportControl>) && query == ImportQueries.getRunningRuleOwnerRebuild)
                {
                    bool rebuilding = HasRunningRuleOwnerRebuild || PrefilterStateReads >= StartRebuildAfterStateReads;
                    List<ImportControl> rebuild = rebuilding ? [new() { ControlId = 9 }] : [];
                    return (QueryResponseType)(object)rebuild;
                }

                if (responseType == typeof(List<ImportControl>))
                {
                    if (query == ImportQueries.getPendingRuleAffectingImports)
                    {
                        PrefilterStateReads++;
                    }

                    bool stillPending = HasPendingRuleOwnerMappingImport && PrefilterStateReads <= ClearPendingAfterStateReads;
                    List<ImportControl> imports = stillPending
                        ? [new() { ControlId = 1, MgmId = PendingRuleOwnerMappingMgmId }]
                        : [];
                    return (QueryResponseType)(object)imports;
                }

                if (responseType == typeof(List<NetworkObject>))
                {
                    return (QueryResponseType)(object)new List<NetworkObject>();
                }
                if (responseType == typeof(List<DeviceReport>))
                {
                    return (QueryResponseType)(object)new List<DeviceReport>();
                }

                if (responseType == typeof(List<Rule>))
                {
                    if (query == RuleQueries.getModelledRulesByRuleOwnerNameField && ThrowOnRuleOwnerPreFilter)
                    {
                        throw new InvalidOperationException("Simulated rule_owner prefilter failure.");
                    }

                    if (query == RuleQueries.getNameFieldRuleOwnerPreFilterCompletenessRules)
                    {
                        List<Rule> completenessRules = HasMissingRuleOwnerPreFilterCompletenessMapping
                            ? [new() { Id = 1, Name = "FWOC1", MgmtId = 1 }]
                            : [];

                        return (QueryResponseType)(object)completenessRules;
                    }

                    List<Rule> rules = query == RuleQueries.getModelledRulesByRuleOwnerNameField && !ReturnRuleOwnerRules
                        ? []
                        : [new() { Id = 1, Name = "FWOC1", MgmtId = 1 }];

                    return (QueryResponseType)(object)rules;
                }

                throw new NotImplementedException(query);
            }
        }

        private sealed class RuleOwnerPreFilterDeletedConnectionApiConn : RuleOwnerPreFilterRoutingApiConn
        {
            private const int kDeletedConnectionId = 5047;

            public override async Task<QueryResponseType> SendQueryAsync<QueryResponseType>(
                string query,
                object? variables = null,
                string? operationName = null,
                QueryChunkingOptions? chunkingOptions = null)
            {
                await DefaultInit.DoNothing();

                if (typeof(QueryResponseType) == typeof(List<Rule>) && query == RuleQueries.getModelledRulesByRuleOwnerNameField)
                {
                    Queries.Add(query);
                    List<Rule> rules =
                    [
                        new()
                {
                    Id = kDeletedConnectionId,
                    Name = "FWOC5047",
                    MgmtId = 1
                }
                    ];
                    return (QueryResponseType)(object)rules;
                }

                if (typeof(QueryResponseType) == typeof(List<ModellingConnection>) && query == ModellingQueries.getDeletedConnections)
                {
                    Queries.Add(query);
                    List<ModellingConnection> connections =
                    [
                        new()
                {
                    Id = kDeletedConnectionId,
                    Name = "DeletedConn5047",
                    Removed = true,
                    Services = [new() { Content = Svc1 }]
                }
                    ];
                    return (QueryResponseType)(object)connections;
                }

                return await base.SendQueryAsync<QueryResponseType>(query, variables, operationName, chunkingOptions);
            }
        }

        [Test]
        public async Task TestNATHeuristic()
        {
            List<ModellingConnection> Connections = [Connection7];
            userConfig.ModRolloutNatHeuristic = true;

            ModellingVarianceAnalysis varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, userConfig, Application, DefaultInit.DoNothing);
            ModellingFilter modellingFilter = new();
            ModellingVarianceResult result = await varianceAnalysis.AnalyseRulesVsModelledConnections(Connections, modellingFilter);

            ClassicAssert.AreEqual(0, result.ConnsNotImplemented.Count);
            ClassicAssert.AreEqual(1, result.OkRules.Count);
            ClassicAssert.AreEqual("FWOC7_mgt1", result.OkRules[0].ImplementedRules[0].Name);
            ClassicAssert.AreEqual(1, result.RuleDifferences.Count);
            ClassicAssert.AreEqual("Conn7", result.RuleDifferences[0].ModelledConnection.Name);
            ClassicAssert.AreEqual(1, result.RuleDifferences[0].ImplementedRules.Count);
            ClassicAssert.AreEqual("FWOC7_mgt3", result.RuleDifferences[0].ImplementedRules[0].Name);

            userConfig.ModRolloutNatHeuristic = false;

            varianceAnalysis = new(varianceAnalysisApiConnection, extStateHandler, userConfig, Application, DefaultInit.DoNothing);
            result = await varianceAnalysis.AnalyseRulesVsModelledConnections(Connections, modellingFilter);

            ClassicAssert.AreEqual(0, result.ConnsNotImplemented.Count);
            ClassicAssert.AreEqual(1, result.OkRules.Count);
            ClassicAssert.AreEqual("FWOC7_mgt1", result.OkRules[0].ImplementedRules[0].Name);
            ClassicAssert.AreEqual(1, result.RuleDifferences.Count);
            ClassicAssert.AreEqual("Conn7", result.RuleDifferences[0].ModelledConnection.Name);
            ClassicAssert.AreEqual(2, result.RuleDifferences[0].ImplementedRules.Count);
            ClassicAssert.AreEqual("FWOC7_mgt2", result.RuleDifferences[0].ImplementedRules[0].Name);
            ClassicAssert.AreEqual("FWOC7_mgt3", result.RuleDifferences[0].ImplementedRules[1].Name);
        }

        private static (ModellingAppServer, ModellingAppServer) CreateDifferentAppServersWithSameHash(AppServerComparer appServerComparer)
        {
            Dictionary<int, ModellingAppServer> appServersByHash = [];
            const int kMaxCandidates = 400000;
            for (int candidateIndex = 0; candidateIndex < kMaxCandidates; candidateIndex++)
            {
                ModellingAppServer candidate = new()
                {
                    Id = candidateIndex,
                    Name = $"HashCollisionCandidate{candidateIndex}",
                    Ip = $"10.{candidateIndex / 65536}.{candidateIndex / 256 % 256}.{candidateIndex % 256}",
                    IpEnd = $"10.{candidateIndex / 65536}.{candidateIndex / 256 % 256}.{candidateIndex % 256}"
                };
                int hash = appServerComparer.GetHashCode(candidate);
                if (appServersByHash.TryGetValue(hash, out ModellingAppServer? existingAppServer) &&
                    !appServerComparer.Equals(existingAppServer, candidate))
                {
                    return (existingAppServer, candidate);
                }
                appServersByHash.TryAdd(hash, candidate);
            }
            Assert.Fail($"No app-server hash collision found in {kMaxCandidates} candidates.");
            return (new(), new());
        }

        private class HashCollisionVarianceAnalysisApiConn(ModellingAppServer existingAppServer) : SimulatedApiConnection
        {
            private readonly NetworkObject existingNetworkObject = new()
            {
                Id = 700,
                Name = existingAppServer.Name,
                IP = existingAppServer.Ip,
                IpEnd = existingAppServer.IpEnd,
                Type = new() { Name = ObjectType.Host }
            };

            public override async Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                await DefaultInit.DoNothing();
                Type responseType = typeof(QueryResponseType);
                if (responseType == typeof(List<ManagementReport>))
                {
                    if (query == ReportQueries.getRelevantImportIdsAtTime)
                    {
                        return (QueryResponseType)(object)new List<ManagementReport>
                        {
                            new() { Import = new() { ImportAggregate = new() { ImportAggregateMax = new() { RelevantImportId = 1 } } } }
                        };
                    }
                }
                if (responseType == typeof(List<Management>))
                {
                    return (QueryResponseType)(object)new List<Management>
                    {
                        new() { Id = 1, Name = "Checkpoint1", ExtMgtData = "{\"id\":\"1\"}" }
                    };
                }
                if (responseType == typeof(List<NetworkObject>))
                {
                    int[] objTypeIds = variables?.GetType().GetProperties().First(o => o.Name == "objTypeIds").GetValue(variables, null) as int[] ?? [];
                    List<NetworkObject> networkObjects = objTypeIds.Length > 0 && objTypeIds[0] == 2 ? [] : [existingNetworkObject];
                    return (QueryResponseType)(object)networkObjects;
                }
                if (responseType == typeof(List<Rule>))
                {
                    return (QueryResponseType)(object)new List<Rule>();
                }
                if (responseType == typeof(List<ModellingConnection>))
                {
                    return (QueryResponseType)(object)new List<ModellingConnection>();
                }
                if (responseType == typeof(List<ModellingNetworkArea>))
                {
                    return (QueryResponseType)(object)new List<ModellingNetworkArea>();
                }

                throw new NotImplementedException();
            }
        }
    }
}
