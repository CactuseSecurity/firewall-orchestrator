using System.Reflection;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Modelling;
using FWO.Data.Workflow;
using FWO.ExternalSystems.FirewallWrite;
using FWO.Services;
using FWO.Services.Modelling;
using FWO.Services.Workflow;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Tests the variance analysis for time objects, services requested as objects and service groups written as groups:
    /// object tasks before the rule tasks, generated names, time elements of rules, the refusal of connections with time
    /// objects on managements that cannot write them, and kept names of services and foreign time objects of rules.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class ModellingVarianceAnalysisObjectRequestTest
    {
        private const string kRecognition = "{\"nwRegardIp\":true,\"nwRegardName\":false,\"nwRegardGroupName\":false,\"nwResolveGroup\":false," +
            "\"nwSeparateGroupAnalysis\":true,\"svcRegardPortAndProt\":true,\"svcRegardName\":false,\"svcRegardGroupName\":false,\"svcResolveGroup\":true,\"svcSplitPortRanges\":true}";
        private const string kTimeName = "20301231";
        private static readonly FwoOwner Application = new() { Id = 1, Name = "App1" };
        private static readonly ModellingTimeObject TimeObject = new() { Id = 7, Name = kTimeName, EndDate = new DateOnly(2030, 12, 31) };
        private static readonly ModellingService Web = new() { Id = 5, Name = "Web8080", Port = 8080, ProtoId = 6, AppId = 1, Protocol = new() { Id = 6, Name = "TCP" } };
        private static readonly ModellingService WebAgain = new() { Id = 8, Name = "Proxy8080", Port = 8080, ProtoId = 6, AppId = 1, Protocol = new() { Id = 6, Name = "TCP" } };
        private static readonly ModellingService Esp = new() { Id = 6, Name = "IPsec", ProtoId = 50, IsGlobal = true, Protocol = new() { Id = 50, Name = "ESP" } };
        private static readonly ModellingAppServer Server = new() { Id = 13, Name = "AppServerUnchanged", Ip = "1.2.3.4/32", IpEnd = "1.2.3.4/32" };
        private static readonly List<string> kGeneratedNames = ["tcp_8080", "esp_all"];
        private static readonly List<string> kModelledNames = ["Web8080", "IPsec"];
        private static readonly List<string?> kOneGeneratedName = ["tcp_8080"];
        private static readonly List<string?> kTwoModelledNames = ["Web8080", "Proxy8080"];
        private static readonly List<string> kOnlyAccess = [WfTaskType.access.ToString()];
        private static readonly ModellingService Foreign = new() { Id = 10, Name = "Foreign9000", Port = 9000, ProtoId = 6, AppId = 2, Protocol = new() { Id = 6, Name = "TCP" } };
        private static readonly List<(string?, string)> kGroupChanges = [("tcp_8080", "addAfterCreation"), ("tcp_22", "delete")];
        private static readonly List<(string?, string)> kMembersCreatedSeparately = [("tcp_8080", "addAfterCreation"), ("esp_all", "addAfterCreation"), ("tcp_9000", "create")];
        private static readonly List<(string?, string)> kMembersCreatedByTheGroup = [("Web8080", "create"), ("IPsec", "create"), ("Foreign9000", "create")];
        private static readonly List<(string?, string)> kOwnRemovedForeignKept = [("20291231", "delete"), ("Weekend", "unchanged")];
        private static readonly List<(string?, string)> kForeignRemoved = [("Weekend", "delete")];
        private static readonly List<string?> kKeptServiceNames = ["http-alt", "tcp_443", null];
        private static readonly List<string?> kGeneratedServiceNames = ["tcp_8080", "tcp_443", null];
        private static readonly List<string?> kKeptModelledServiceNames = ["Web8080", "tcp_443", null];

        private readonly ExtStateHandler extStateHandler = new(new ExtStateTestApiConn());

        private static SimulatedUserConfig Config(bool timeObjects = true, bool regardServiceNames = false,
            ModIntegrationMode integrationMode = ModIntegrationMode.FullyIntegrated, bool servicesAsObjects = true) => new()
            {
                ModNamingConvention = "{}",
                RuleRecognitionOption = regardServiceNames ? kRecognition.Replace("\"svcRegardName\":false", "\"svcRegardName\":true") : kRecognition,
                ModTimeObjects = timeObjects,
                ModRequestServicesAsObjects = servicesAsObjects,
                ModIntegrationMode = integrationMode
            };

        private static ModellingConnection Connection(bool withTime = true) => new()
        {
            Id = 9,
            Name = "TimedConn",
            AppId = 1,
            SourceAppServers = [new() { Content = Server }],
            DestinationAppServers = [new() { Content = Server }],
            Services = [new() { Content = Web }, new() { Content = Esp }],
            TimeObjectId = withTime ? TimeObject.Id : null,
            TimeObject = withTime ? TimeObject : null
        };

        private async Task<List<WfReqTask>> Request(ModellingVarianceAnalysisTestApiConn apiConnection, SimulatedUserConfig userConfig, ModellingConnection connection)
        {
            ModellingVarianceAnalysis varianceAnalysis = new(apiConnection, extStateHandler, userConfig, Application, DefaultInit.DoNothing);
            return await varianceAnalysis.AnalyseModelledConnectionsForRequest([connection]);
        }

        private static ModellingVarianceAnalysisTestApiConn CheckPoint() =>
            new() { ManagementDeviceTypeId = FirewallVendors.kCheckPointR8x, Rules = [] };

        [Test]
        public async Task NewConnection_RequestsTimeObjectAndServicesBeforeTheRule()
        {
            SimulatedUserConfig userConfig = Config();
            List<WfReqTask> tasks = await Request(CheckPoint(), userConfig, Connection());

            WfReqTask timeTask = tasks.Single(task => task.Title == userConfig.GetText("new_time_object") + kTimeName);
            WfReqTask accessTask = tasks.Single(task => task.TaskType == WfTaskType.access.ToString());
            List<string> serviceTasks = [.. tasks.Where(task => task.Title.StartsWith(userConfig.GetText("new_service"))).Select(task => task.Elements.Single().Name!)];
            WfReqElement timeElement = accessTask.Elements.Single(element => element.Field == ElemFieldType.time.ToString());

            Assert.Multiple(() =>
            {
                Assert.That(timeTask.TaskType, Is.EqualTo(WfTaskType.object_create.ToString()));
                Assert.That(timeTask.Elements.Single().StartTime, Is.Null);
                Assert.That(timeTask.Elements.Single().EndTime, Is.EqualTo(new DateTime(2030, 12, 31, 23, 59, 0, DateTimeKind.Utc)));
                Assert.That(serviceTasks, Is.EquivalentTo(kGeneratedNames));
                Assert.That(tasks.IndexOf(timeTask), Is.LessThan(tasks.IndexOf(accessTask)));
                Assert.That(timeElement.Name, Is.EqualTo(kTimeName));
                Assert.That(accessTask.Elements.Where(element => element.Field == ElemFieldType.service.ToString()).Select(element => element.Name),
                    Is.EquivalentTo(kGeneratedNames));
            });
        }

        [Test]
        public async Task ExistingObjects_AreNotRequestedAgain()
        {
            ModellingVarianceAnalysisTestApiConn apiConnection = CheckPoint();
            apiConnection.ManagementServices = [new() { Id = 1, Name = "tcp_8080" }, new() { Id = 2, Name = "esp_all" }];
            apiConnection.ManagementTimeObjects = [new() { Id = 3, Name = kTimeName, EndTime = new DateTime(2030, 12, 31, 23, 59, 0, DateTimeKind.Utc) }];
            apiConnection.ModelledTimeObjects = [TimeObject];
            List<WfReqTask> tasks = await Request(apiConnection, Config(), Connection());

            Assert.That(tasks.Select(task => task.TaskType), Is.EqualTo(kOnlyAccess));
        }

        [Test]
        public async Task ChangedTimeObject_IsModifiedWithTheAffectedRules()
        {
            SimulatedUserConfig userConfig = Config();
            ModellingVarianceAnalysisTestApiConn apiConnection = CheckPoint();
            apiConnection.ManagementServices = [new() { Id = 1, Name = "tcp_8080" }, new() { Id = 2, Name = "esp_all" }];
            apiConnection.ManagementTimeObjects = [new() { Id = 3, Name = kTimeName, EndTime = new DateTime(2030, 6, 30, 23, 59, 0, DateTimeKind.Utc) }];
            apiConnection.ModelledTimeObjects = [TimeObject];
            List<WfReqTask> tasks = await Request(apiConnection, userConfig, Connection());

            WfReqTask modifyTask = tasks.Single(task => task.TaskType == WfTaskType.object_modify.ToString());
            Assert.Multiple(() =>
            {
                Assert.That(modifyTask.Title, Is.EqualTo(userConfig.GetText("change_time_object") + kTimeName));
                Assert.That(modifyTask.Elements.Single().RequestAction, Is.EqualTo(RequestAction.modify.ToString()));
                Assert.That(modifyTask.Elements.Single().TimeObjId, Is.EqualTo(3));
                Assert.That(modifyTask.Comments.Single().Comment.CommentText, Does.StartWith(userConfig.GetText("time_object_change_affects")));
            });
        }

        [TestCase(FirewallVendors.kFortiOsGateway)]
        [TestCase(FirewallVendors.kGuardicoreManagement)]
        public async Task ConnectionWithTimeObject_IsNotRequestedOnManagementsWithoutTimeObjects(int deviceTypeId)
        {
            List<WfReqTask> tasks = await Request(new() { ManagementDeviceTypeId = deviceTypeId, Rules = [] }, Config(), Connection());
            Assert.That(tasks, Is.Empty);
        }

        [Test]
        public async Task ConnectionWithTimeObject_IsNotRequestedOnTufinManagements()
        {
            ModellingVarianceAnalysisTestApiConn apiConnection = CheckPoint();
            apiConnection.Settings.SetValue(1, DeviceSpecificSettingKeys.RerouteToExternalTicketSystem, ExternalTicketSystemKind.TufinSecureChange);
            apiConnection.Settings.SetValue(1, DeviceSpecificSettingKeys.ImplementationModeForRules, ProvisioningRuleImplementationMode.RerouteToExternalTicketSystem);
            List<WfReqTask> tasks = await Request(apiConnection, Config(), Connection());
            Assert.That(tasks, Is.Empty);
        }

        [TestCase(false, ModIntegrationMode.FullyIntegrated)]
        [TestCase(true, ModIntegrationMode.WorkflowNotifications)]
        public async Task ConnectionWithTimeObject_IsNotRequestedWhileTimeObjectsAreNotRequested(bool timeObjects, ModIntegrationMode integrationMode)
        {
            List<WfReqTask> withTime = await Request(CheckPoint(), Config(timeObjects: timeObjects, integrationMode: integrationMode), Connection());
            List<WfReqTask> withoutTime = await Request(CheckPoint(), Config(timeObjects: timeObjects, integrationMode: integrationMode), Connection(withTime: false));

            Assert.Multiple(() =>
            {
                Assert.That(withTime, Is.Empty, "a rule without the time of the connection would be valid at all times");
                Assert.That(withoutTime.Any(task => task.TaskType == WfTaskType.access.ToString()), Is.True);
            });
        }

        [Test]
        public async Task TufinManagement_KeepsModelledServiceNamesAndRequestsNoObjects()
        {
            ModellingVarianceAnalysisTestApiConn apiConnection = CheckPoint();
            apiConnection.Settings.SetValue(1, DeviceSpecificSettingKeys.RerouteToExternalTicketSystem, ExternalTicketSystemKind.TufinSecureChange);
            apiConnection.Settings.SetValue(1, DeviceSpecificSettingKeys.ImplementationModeForRules, ProvisioningRuleImplementationMode.RerouteToExternalTicketSystem);
            List<WfReqTask> tasks = await Request(apiConnection, Config(timeObjects: false), Connection(withTime: false));
            WfReqTask accessTask = tasks.Single();

            Assert.Multiple(() =>
            {
                Assert.That(accessTask.TaskType, Is.EqualTo(WfTaskType.access.ToString()));
                Assert.That(accessTask.Elements.Any(element => element.Field == ElemFieldType.time.ToString()), Is.False);
                Assert.That(accessTask.Elements.Where(element => element.Field == ElemFieldType.service.ToString()).Select(element => element.Name),
                    Is.EquivalentTo(kModelledNames));
            });
        }

        [Test]
        public async Task SwitchesOff_KeepModelledNamesAndRequestNoObjects()
        {
            List<WfReqTask> tasks = await Request(CheckPoint(), Config(timeObjects: false, servicesAsObjects: false), Connection(withTime: false));
            WfReqTask accessTask = tasks.Single();

            Assert.Multiple(() =>
            {
                Assert.That(accessTask.TaskType, Is.EqualTo(WfTaskType.access.ToString()));
                Assert.That(accessTask.Elements.Any(element => element.Field == ElemFieldType.time.ToString()), Is.False);
                Assert.That(accessTask.Elements.Where(element => element.Field == ElemFieldType.service.ToString()).Select(element => element.Name),
                    Is.EquivalentTo(kModelledNames));
            });
        }

        [Test]
        public async Task NotificationMode_KeepsModelledServiceNamesAndRequestsNoServiceObjects()
        {
            List<WfReqTask> tasks = await Request(CheckPoint(), Config(timeObjects: false, integrationMode: ModIntegrationMode.WorkflowNotifications), Connection(withTime: false));

            Assert.Multiple(() =>
            {
                Assert.That(tasks.Any(task => task.Title.StartsWith(Config().GetText("new_service"))), Is.False);
                Assert.That(tasks.SelectMany(task => task.Elements).Where(element => element.Field == ElemFieldType.service.ToString()).Select(element => element.Name),
                    Is.SubsetOf(kModelledNames));
            });
        }

        [Test]
        public async Task ServiceGroup_IsCreatedUnderItsIdStringAndChangedIfMembersDiffer()
        {
            SimulatedUserConfig userConfig = Config(false);
            ModellingServiceGroup group = new() { Id = 4, Name = "Web", IdString = "SG001", AppId = 1, Services = [new() { Content = Web }] };
            ModellingConnection connection = Connection(false);
            connection.Services = [];
            connection.ServiceGroups = [new() { Content = group }];
            ModellingVarianceAnalysisTestApiConn missing = CheckPoint();
            missing.Settings.SetValue(1, DeviceSpecificSettingKeys.ResolveServiceGroups, false);
            ModellingVarianceAnalysisTestApiConn differing = CheckPoint();
            differing.Settings.SetValue(1, DeviceSpecificSettingKeys.ResolveServiceGroups, false);
            differing.ManagementServices =
            [
                new() { Id = 9, Name = "SG001", ServiceGroups = [new() { Id = 1, Object = new() { Id = 1, Name = "tcp_22" } }] },
                new() { Id = 1, Name = "tcp_8080" }
            ];

            List<WfReqTask> created = await Request(missing, userConfig, connection);
            List<WfReqTask> changed = await Request(differing, userConfig, connection);

            WfReqTask createTask = created.Single(task => task.TaskType == WfTaskType.group_create.ToString());
            WfReqTask modifyTask = changed.Single(task => task.TaskType == WfTaskType.group_modify.ToString());
            Assert.Multiple(() =>
            {
                Assert.That(createTask.Title, Is.EqualTo(userConfig.GetText("new_svc_grp") + "SG001"));
                Assert.That(createTask.Elements.Single().Name, Is.EqualTo("tcp_8080"));
                Assert.That(createTask.Elements.Single().GroupName, Is.EqualTo("SG001"));
                Assert.That(modifyTask.Elements.Select(element => (element.Name, element.RequestAction)),
                    Is.EquivalentTo(kGroupChanges));
                Assert.That(created.Single(task => task.TaskType == WfTaskType.access.ToString()).Elements
                    .Single(element => element.Field == ElemFieldType.service.ToString()).GroupName, Is.EqualTo("SG001"));
            });
        }

        [Test]
        public async Task ServiceGroup_RemovedMemberCarriesItsValuesOnce()
        {
            SimulatedUserConfig userConfig = Config(false);
            ModellingServiceGroup group = new() { Id = 4, Name = "Web", IdString = "SG001", AppId = 1, Services = [new() { Content = Web }] };
            ModellingConnection connection = Connection(false);
            connection.Services = [];
            connection.ServiceGroups = [new() { Content = group }];
            ModellingVarianceAnalysisTestApiConn apiConnection = CheckPoint();
            apiConnection.Settings.SetValue(1, DeviceSpecificSettingKeys.ResolveServiceGroups, false);
            NetworkService ssh = new() { Id = 1, Name = "tcp_22", ProtoId = 6, DestinationPort = 22 };
            apiConnection.ManagementServices =
            [
                new() { Id = 9, Name = "SG001", ServiceGroups = [new() { Id = 1, Object = ssh }, new() { Id = 1, Object = ssh }] },
                new() { Id = 2, Name = "tcp_8080" }
            ];

            List<WfReqTask> tasks = await Request(apiConnection, userConfig, connection);

            WfReqElement removed = tasks.Single(task => task.TaskType == WfTaskType.group_modify.ToString()).Elements
                .Single(element => element.RequestAction == RequestAction.delete.ToString());
            Assert.Multiple(() =>
            {
                Assert.That(removed.Name, Is.EqualTo("tcp_22"));
                Assert.That(removed.ProtoId, Is.EqualTo(6));
                Assert.That(removed.Port, Is.EqualTo(22));
                Assert.That(removed.PortEnd, Is.Null);
                Assert.That(removed.GroupName, Is.EqualTo("SG001"));
            });
        }

        private static T Invoke<T>(ModellingVarianceAnalysis analysis, string method, params object?[] arguments) =>
            (T)typeof(ModellingVarianceAnalysis).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(analysis, arguments)!;

        private ModellingVarianceAnalysis Analysis(SimulatedUserConfig userConfig, params string[] modelledTimeNames)
        {
            ModellingVarianceAnalysis analysis = new(new ModellingVarianceAnalysisTestApiConn(), extStateHandler, userConfig, Application, DefaultInit.DoNothing);
            typeof(ModellingVarianceAnalysis).GetField("modelledTimeObjectNames", BindingFlags.NonPublic | BindingFlags.Instance)!
                .SetValue(analysis, new HashSet<string>(modelledTimeNames, StringComparer.OrdinalIgnoreCase));
            return analysis;
        }

        private static Rule RuleWithTimes(params string[] timeNames) => new()
        {
            Uid = "r1",
            Name = "FWOC9",
            RuleTimes = [.. timeNames.Select(name => new RuleTime { TimeObj = new() { Name = name } })],
            Services = [new() { Content = new NetworkService { Name = "http-alt", ProtoId = 6, DestinationPort = 8080, Type = new() { Name = ServiceType.SimpleService } } }]
        };

        private static readonly Management CheckPointManagement = new() { Id = 1, DeviceType = new() { Id = FirewallVendors.kCheckPointR8x } };

        [TestCase(true, new string[0], false)]
        [TestCase(true, new[] { kTimeName }, true)]
        [TestCase(true, new[] { "Any", kTimeName }, true)]
        [TestCase(true, new[] { "Weekend", kTimeName }, false)]
        [TestCase(false, new string[0], true)]
        [TestCase(false, new[] { "Weekend" }, true)]
        [TestCase(false, new[] { "20291231" }, false)]
        public void TimePart_ComparesTheTimeObjectsOfTheRule(bool withTime, string[] ruleTimes, bool expected)
        {
            ModellingVarianceAnalysis analysis = Analysis(Config(), kTimeName, "20291231");
            bool isImpl = Invoke<bool>(analysis, "IsTimePartImplementation", RuleWithTimes(ruleTimes), Connection(withTime), CheckPointManagement);
            Assert.That(isImpl, Is.EqualTo(expected));
        }

        [Test]
        public void TimePart_IsNotComparedWithoutSwitchOrOnOtherVendors()
        {
            Management forti = new() { Id = 2, DeviceType = new() { Id = FirewallVendors.kFortiOsGateway } };
            Assert.Multiple(() =>
            {
                Assert.That(Invoke<bool>(Analysis(Config(false)), "IsTimePartImplementation", RuleWithTimes(), Connection(), CheckPointManagement), Is.True);
                Assert.That(Invoke<bool>(Analysis(Config()), "IsTimePartImplementation", RuleWithTimes(), Connection(), forti), Is.True);
            });
        }

        [Test]
        public void RuleTimeElements_RemoveOwnAndKeepForeignTimeObjects()
        {
            ModellingVarianceAnalysis analysis = Analysis(Config(), kTimeName, "20291231");
            List<WfReqElement> withoutConnTime = Invoke<List<WfReqElement>>(analysis, "RuleTimeElements", RuleWithTimes("20291231", "Weekend"), Connection(false), CheckPointManagement);
            List<WfReqElement> onlyForeign = Invoke<List<WfReqElement>>(analysis, "RuleTimeElements", RuleWithTimes("Weekend"), Connection(false), CheckPointManagement);
            List<WfReqElement> withConnTime = Invoke<List<WfReqElement>>(analysis, "RuleTimeElements", RuleWithTimes("Weekend", kTimeName), Connection(), CheckPointManagement);

            Assert.Multiple(() =>
            {
                Assert.That(withoutConnTime.Select(element => (element.Name, element.RequestAction)),
                    Is.EquivalentTo(kOwnRemovedForeignKept));
                Assert.That(onlyForeign, Is.Empty);
                Assert.That(withConnTime.Select(element => (element.Name, element.RequestAction)),
                    Is.EquivalentTo(kForeignRemoved));
            });
        }

        [Test]
        public void RuleChange_KeepsTheNamesOfServicesTheRuleHas()
        {
            ModellingVarianceAnalysis analysis = Analysis(Config());
            List<WfReqElement> elements =
            [
                new() { Field = ElemFieldType.service.ToString(), Name = "tcp_8080", ProtoId = 6, Port = 8080 },
                new() { Field = ElemFieldType.service.ToString(), Name = "tcp_443", ProtoId = 6, Port = 443 },
                new() { Field = ElemFieldType.service.ToString(), GroupName = "SG001" }
            ];
            ModellingVarianceAnalysis regardingNames = Analysis(Config(regardServiceNames: true));
            Rule ruleWithModelledName = RuleWithTimes();
            ruleWithModelledName.Services[0].Content.Name = "Web8080";

            List<WfReqElement> kept = Invoke<List<WfReqElement>>(analysis, "KeepRuleServiceNames", elements, RuleWithTimes(), CheckPointManagement, Connection());
            List<WfReqElement> foreignReplaced = Invoke<List<WfReqElement>>(regardingNames, "KeepRuleServiceNames", elements, RuleWithTimes(), CheckPointManagement, Connection());
            List<WfReqElement> modelledKept = Invoke<List<WfReqElement>>(regardingNames, "KeepRuleServiceNames", elements, ruleWithModelledName, CheckPointManagement, Connection());

            Assert.Multiple(() =>
            {
                Assert.That(kept.Select(element => element.Name), Is.EqualTo(kKeptServiceNames));
                Assert.That(elements[0].Name, Is.EqualTo("tcp_8080"), "the shared request elements stay unchanged");
                Assert.That(foreignReplaced.Select(element => element.Name), Is.EqualTo(kGeneratedServiceNames), "a comparison regarding names accepts no foreign name");
                Assert.That(modelledKept.Select(element => element.Name), Is.EqualTo(kKeptModelledServiceNames));
            });
        }

        [TestCase("tcp_8080", true, true)]
        [TestCase("tcp_8080", false, false)]
        [TestCase("Web8080", true, true)]
        [TestCase("http-alt", true, false)]
        public void ServiceComparisonRegardingNames_AcceptsModelledAndGeneratedNames(string ruleServiceName, bool generatedNames, bool expected)
        {
            ModellingVarianceAnalysis analysis = Analysis(Config(regardServiceNames: true));
            typeof(ModellingVarianceAnalysis).GetField("networkServiceComparer", BindingFlags.NonPublic | BindingFlags.Instance)!
                .SetValue(analysis, new NetworkServiceComparer(new RuleRecognitionOption { SvcRegardName = true }));
            ModellingConnection connection = Connection(false);
            connection.Services = [new() { Content = Web }];
            Rule rule = new()
            {
                Uid = "r1",
                Services = [new() { Content = new NetworkService { Name = ruleServiceName, ProtoId = 6, DestinationPort = 8080, Type = new() { Name = ServiceType.SimpleService } } }]
            };

            bool isImpl = Invoke<bool>(analysis, "IsSvcPartImplementation", new List<Rule> { rule }, connection, true, generatedNames, false);

            Assert.That(isImpl, Is.EqualTo(expected));
        }

        [Test]
        public void GeneratedNames_AreComparedOnlyIfTheRecognitionRegardsServiceNames()
        {
            Assert.Multiple(() =>
            {
                Assert.That(Invoke<bool>(Analysis(Config(regardServiceNames: true)), "ComparesGeneratedServiceNames", CheckPointManagement), Is.True);
                Assert.That(Invoke<bool>(Analysis(Config()), "ComparesGeneratedServiceNames", CheckPointManagement), Is.False);
                Assert.That(Invoke<bool>(Analysis(Config(regardServiceNames: true, servicesAsObjects: false)), "ComparesGeneratedServiceNames",
                    CheckPointManagement), Is.False);
            });
        }

        [Test]
        public void ServiceFragment_LoadsTheAppOfTheService()
        {
            Assert.That(ModellingQueries.serviceDetailsFragment, Does.Contain("app_id"),
                "without the app the variance analysis finds no own services and requests none of them as objects");
        }

        [Test]
        public async Task ServicesWithTheSameValues_AreRequestedOnce()
        {
            ModellingConnection connection = Connection(false);
            connection.Services = [new() { Content = Web }, new() { Content = WebAgain }];
            ModellingServiceGroup group = new() { Id = 4, Name = "Web", IdString = "SG001", AppId = 1, Services = [new() { Content = Web }, new() { Content = WebAgain }] };
            ModellingConnection withGroup = Connection(false);
            withGroup.Services = [];
            withGroup.ServiceGroups = [new() { Content = group }];
            ModellingVarianceAnalysisTestApiConn groupsWritten = CheckPoint();
            groupsWritten.Settings.SetValue(1, DeviceSpecificSettingKeys.ResolveServiceGroups, false);

            List<WfReqTask> tasks = await Request(CheckPoint(), Config(false), connection);
            List<WfReqTask> withoutSwitch = await Request(CheckPoint(), Config(false, servicesAsObjects: false), connection);
            List<WfReqTask> groupTasks = await Request(groupsWritten, Config(false), withGroup);

            Assert.Multiple(() =>
            {
                Assert.That(tasks.Count(task => task.TaskType == WfTaskType.object_create.ToString()), Is.EqualTo(1));
                Assert.That(ServiceNames(tasks.Single(task => task.TaskType == WfTaskType.access.ToString())), Is.EqualTo(kOneGeneratedName));
                Assert.That(ServiceNames(withoutSwitch.Single()), Is.EquivalentTo(kTwoModelledNames), "different names are different objects on the firewall");
                Assert.That(groupTasks.Single(task => task.TaskType == WfTaskType.group_create.ToString()).Elements.Select(element => element.Name),
                    Is.EqualTo(kOneGeneratedName));
            });
        }

        [Test]
        public async Task MissingGroupMembers_AreRequestedAsObjectsAndOnlyAddedToTheGroup()
        {
            SimulatedUserConfig userConfig = Config(false);
            ModellingServiceGroup group = new()
            {
                Id = 4,
                Name = "Web",
                IdString = "SG001",
                AppId = 1,
                Services = [new() { Content = Web }, new() { Content = Esp }, new() { Content = Foreign }]
            };
            ModellingConnection connection = Connection(false);
            connection.Services = [new() { Content = Web }];
            connection.ServiceGroups = [new() { Content = group }];
            ModellingVarianceAnalysisTestApiConn apiConnection = CheckPoint();
            apiConnection.Settings.SetValue(1, DeviceSpecificSettingKeys.ResolveServiceGroups, false);
            apiConnection.ManagementServices = [new() { Id = 2, Name = "esp_all" }];

            List<WfReqTask> tasks = await Request(apiConnection, userConfig, connection);
            List<WfReqTask> withoutSwitch = await Request(apiConnection, Config(false, servicesAsObjects: false), connection);

            WfReqTask objectTask = tasks.Single(task => task.TaskType == WfTaskType.object_create.ToString());
            WfReqTask groupTask = tasks.Single(task => task.TaskType == WfTaskType.group_create.ToString());
            Assert.Multiple(() =>
            {
                Assert.That(objectTask.Title, Is.EqualTo(userConfig.GetText("new_service") + "tcp_8080"), "the own service once, also used directly; the global one is present, the foreign one not requested");
                Assert.That(tasks.IndexOf(objectTask), Is.LessThan(tasks.IndexOf(groupTask)));
                Assert.That(groupTask.Elements.Select(element => (element.Name, element.RequestAction)), Is.EquivalentTo(kMembersCreatedSeparately));
                Assert.That(withoutSwitch.Any(task => task.TaskType == WfTaskType.object_create.ToString()), Is.False);
                Assert.That(withoutSwitch.Single(task => task.TaskType == WfTaskType.group_create.ToString()).Elements.Select(element => (element.Name, element.RequestAction)),
                    Is.EquivalentTo(kMembersCreatedByTheGroup));
            });
        }

        private static List<string?> ServiceNames(WfReqTask task) =>
            [.. task.Elements.Where(element => element.Field == ElemFieldType.service.ToString()).Select(element => element.Name)];
    }
}
