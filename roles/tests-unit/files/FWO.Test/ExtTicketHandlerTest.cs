using NUnit.Framework;
using NUnit.Framework.Legacy;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Workflow;
using FWO.Data.Modelling;
using FWO.ExternalSystems.Tufin.SecureChange;
using FWO.Middleware.Server;
using FWO.Services;
using FWO.Services.Workflow;
using System.Reflection;

namespace FWO.Test
{
    [TestFixture]
    [NonParallelizable]
    internal class ExtTicketHandlerTest
    {
        private const int kDoneStateId = 631;
        private const int kRequestedStateId = 3;
        private const int kInProgressStateId = 4;
        private const int kToImplementStateId = 200;
        private const int kRejectedStateId = 610;
        private const int kAboveRejectedStateId = 700;
        private static readonly List<long> kFinishedBeforeBundle = [1, 2, 3, 4, 5, 7];
        private static readonly ExternalCertificateChecks CertificateChecks = new(FirewallConnections: true, TicketSystems: true);
        internal readonly static ExternalTicketSystem ticketSystem = new()
        {
            Id = 1,
            TypeId = BuiltInExternalTicketSystemTypes.TufinSecureChangeId,
            Authorization = "xyz",
            Name = "Tufin",
            Url = "https://tufin-test.xxx.de/securechangeworkflow/api/securechange/",
            Templates =
            [
                new()
                {
                    TaskType = SCTaskType.NetworkObjectModify.ToString(),
                    TicketTemplate = "{\"ticket\":{\"subject\":\"@@TICKET_SUBJECT@@\",\"priority\":\"@@PRIORITY@@\",\"requester\":\"@@ONBEHALF@@\",\"domain_name\":\"\",\"workflow\":{\"name\":\"Automatische Gruppenerstellung\"},\"steps\":{\"step\":[{\"name\":\"Erfassung des Antrags\",\"tasks\":{\"task\":{\"fields\":{\"field\":[@@TASKS@@]}}}}]}}}",
                    TasksTemplate = "{\"@xsi.type\": \"multi_group_change\",\"name\": \"Modify network object group\",\"group_change\": {\"name\": \"@@GROUPNAME@@\",\"management_name\": \"@@MANAGEMENT_NAME@@\",\"members\": {\"member\": @@MEMBERS@@},\"change_action\": \"CREATE\"}}",
                    ObjectTemplate = "{\"@type\": \"@@TYPE@@\", \"name\": \"@@OBJECTNAME@@\", \"object_type\": \"@@OBJECT_TYPE@@\", \"object_details\": \"@@OBJECT_DETAILS@@\", \"status\": \"@@STATUS@@\", \"comment\": \"@@COMMENT@@\", \"object_updated_status\": \"@@OBJUPDSTATUS@@\", \"management_id\": @@MANAGEMENT_ID@@}",
                    ObjectTemplateShort = "{\"@type\": \"Object\", \"name\": \"@@OBJECTNAME@@\", \"status\": \"@@STATUS@@\", \"object_updated_status\": \"@@OBJUPDSTATUS@@\"}"
                },
                new()
                {
                    TaskType = SCTaskType.AccessRequest.ToString(),
                    TicketTemplate = "{\"ticket\":{\"subject\":\"@@TICKET_SUBJECT@@\",\"priority\":\"@@PRIORITY@@\",\"requester\":\"@@ONBEHALF@@\",\"domain_name\":\"\",\"workflow\":{\"name\":\"Standard Firewall Request\"},\"steps\":{\"step\":[{\"name\":\"Erfassung des Antrags\",\"tasks\":{\"task\":{\"fields\":{\"field\":[{\"@xsi.type\": \"multi_access_request\",\"name\": \"Zugang\",\"read_only\": false,\"access_request\":[@@TASKS@@]},{\"@xsi.type\": \"text_area\",\"name\": \"Grund für den Antrag\",\"read_only\": false,\"text\": \"@@REASON@@\"},{\"@xsi.type\": \"text_field\",\"name\": \"Anwendungs-ID\",\"text\": \"@@APPID@@\"},{\"@xsi.type\": \"checkbox\",\"name\": \"hinterlegt\",\"value\": true}]}}}}]}}}}",
                    TasksTemplate = "{\"order\": \"@@ORDERNAME@@\",\"verifier_result\": {\"status\": \"not run\"},\"use_topology\": true,\"targets\": {\"target\": {\"@type\": \"ANY\"}},\"action\": \"@@ACTION@@\",\"sources\":{\"source\":@@SOURCES@@},\"destinations\":{\"destination\":@@DESTINATIONS@@},\"services\":{\"service\":@@SERVICES@@},\"labels\":\"\",\"comment\": \"@@TASKCOMMENT@@\"}",
                    IpTemplate = "{\"@type\": \"IP\", \"ip_address\": \"@@IP@@\", \"netmask\": \"255.255.255.255\", \"cidr\": 32}",
                    NwObjGroupTemplate = "{\"@type\": \"Object\", \"object_name\": \"@@GROUPNAME@@\", \"management_name\": \"@@MANAGEMENT_NAME@@\"}",
                    ServiceTemplate = "{\"@type\": \"PROTOCOL\", \"protocol\": \"@@PROTOCOLNAME@@\", \"port\": @@PORT@@, \"name\": \"@@SERVICENAME@@\"}",
                    IcmpTemplate = "{\"@type\": \"PROTOCOL\", \"protocol\": \"ICMP\", \"type\": 8, \"name\": \"@@SERVICENAME@@\"}"
                }
            ]
        };
        readonly static ExternalTicketSystem customTicketSystem = new()
        {
            Id = 2,
            TypeId = 99,
            Authorization = "xyz",
            Name = "Custom",
            Url = "https://custom-ticket-system.example/api/",
            Templates = ticketSystem.Templates
        };
        readonly static ExternalTicketSystem checkPointTicketSystem = new()
        {
            Id = 3,
            TypeId = 9,
            Authorization = "X-chkp-sid: xyz",
            Name = "CheckPoint",
            Url = "https://checkpoint-test.xxx.de/web_api/",
            Templates =
            [
                new()
                {
                    TaskType = SCTaskType.NetworkObjectModify.ToString(),
                    TicketTemplate = "@@TASKS@@",
                    TasksTemplate = "{\"members\":@@MEMBERS@@,\"comment\":\"@@REASON@@\"}"
                },
                new()
                {
                    TaskType = SCTaskType.AccessRequest.ToString(),
                    TicketTemplate = "@@TASKS@@",
                    TasksTemplate = "{\"source\":@@SOURCES@@,\"destination\":@@DESTINATIONS@@,\"service\":@@SERVICES@@,\"action\":\"@@ACTION@@\"}"
                }
            ]
        };
        internal readonly static string reqPrios = "[{\"numeric_prio\":1,\"name\":\"Highest\",\"ticket_deadline\":1,\"approval_deadline\":1},{\"numeric_prio\":2,\"name\":\"High\",\"ticket_deadline\":3,\"approval_deadline\":2},{\"numeric_prio\":3,\"name\":\"Medium\",\"ticket_deadline\":7,\"approval_deadline\":3},{\"numeric_prio\":4,\"name\":\"Low\",\"ticket_deadline\":14,\"approval_deadline\":7},{\"numeric_prio\":5,\"name\":\"Lowest\",\"ticket_deadline\":30,\"approval_deadline\":14}]";
        internal readonly static string namingConvention = "{\"networkAreaRequired\":true,\"useAppPart\":true,\"fixedPartLength\":4,\"freePartLength\":3,\"networkAreaPattern\":\"NA\",\"appRolePattern\":\"AR\",\"applicationZone\":\"AZ\",\"appServerPrefix\":\"host_\",\"networkPrefix\":\"net_\",\"ipRangePrefix\":\"range_\"}";

        // the SecureChange templates are device specific settings; the tests use the templates of the test ticket system
        static readonly FixedSCTemplateSource TestSCTemplates = new(ticketSystem.Templates);
        readonly SimulatedUserConfig userConfig = new()
        {
            ExternalRequestWaitCycles = 3,
            ReqPriorities = reqPrios,
            ModNamingConvention = namingConvention,
            ModRolloutBundleTasks = true
        };
        readonly ExtTicketHandlerTestApiConn apiConnection = new();
        static readonly ModellingNamingConvention NamingConvention = new()
        {
            NetworkAreaRequired = true,
            UseAppPart = false,
            FixedPartLength = 2,
            FreePartLength = 5,
            NetworkAreaPattern = "NA",
            AppRolePattern = "AR",
            AppServerPrefix = "net_"
        };
        static readonly List<IpProtocol> ipProtos = [new() { Id = 6, Name = "TCP" }];

        readonly static WfReqElement srcASElem = new()
        {
            Id = 1,
            TaskId = 1,
            RequestAction = RequestAction.create.ToString(),
            IpString = "123.0.0.1/32",
            GroupName = "ARxx12345-100",
            Name = "AppServerX",
            Field = ElemFieldType.source.ToString()
        };

        readonly static List<WfReqTask> grpCreateReqTasks =
        [
            new()
            {
                Id = 1,
                Title = "new Group",
                TaskNumber = 1,
                TaskType = WfTaskType.group_create.ToString(),
                TicketId = 123,
                RequestAction = RequestAction.create.ToString(),
                Reason = "need it for connection",
                AdditionalInfo = "{\"GrpName\":\"ARxx12345-100\"}",
                OnManagement = new(){ Id = 1, Name = "Checkpoint", ExtMgtData = "{\"id\":\"2\",\"name\":\"CheckpointExt\"}"},
                ManagementId = 1,
                Elements = [ srcASElem ]
            }
        ];

        readonly static List<WfReqTask> accessReqTasks =
        [
            new()
            {
                Id = 2,
                Title = "new Connection",
                TaskNumber = 2,
                TaskType = WfTaskType.access.ToString(),
                TicketId = 123,
                RequestAction = RequestAction.create.ToString(),
                Reason = "connection needed",
                AdditionalInfo = "{\"ConnId\":\"1\"}",
                OnManagement = new(){ Id = 1, Name = "Checkpoint", ExtMgtData = "{\"id\":\"2\",\"name\":\"CheckpointExt\"}"},
                ManagementId = 1,
                Comments = [ new() { Comment = new() { CommentText = "FWOC1, NAT: To: 4.7.1.1" }}],
                Elements = [  ],
                SelectedDevices = "[1]"
            }
        ];


        [SetUp]
        public void Initialize()
        {
            ExtTicketHandlerTestApiConn.ResetTicketTasks();
        }

        [Test]
        public async Task TestGetWaitCycles()
        {
            SCTicket ticket = new(ticketSystem, CertificateChecks);
            await ticket.CreateRequestString(grpCreateReqTasks, ipProtos, NamingConvention);
            using ExternalRequestHandler extReqHandler = new(userConfig, apiConnection, null) { SCTemplateSource = TestSCTemplates };
            ExternalRequest oldRquestGrp = new() { ExtRequestType = ticket.GetTaskTypeAsString(grpCreateReqTasks[0]), ExtRequestContent = ticket.TicketText };
            ExternalRequest oldRquestAcc = new() { ExtRequestType = ticket.GetTaskTypeAsString(accessReqTasks[0]), ExtRequestContent = ticket.TicketText };

            ClassicAssert.AreEqual(0, extReqHandler.GetWaitCycles(WfTaskType.access.ToString(), oldRquestAcc, ticketSystem));
            ClassicAssert.AreEqual(0, extReqHandler.GetWaitCycles(WfTaskType.group_modify.ToString(), oldRquestAcc, ticketSystem));
            ClassicAssert.AreEqual(0, extReqHandler.GetWaitCycles("any", oldRquestAcc, ticketSystem));
            ClassicAssert.AreEqual(3, extReqHandler.GetWaitCycles(WfTaskType.access.ToString(), oldRquestGrp, ticketSystem));
            ClassicAssert.AreEqual(3, extReqHandler.GetWaitCycles(WfTaskType.group_modify.ToString(), oldRquestGrp, ticketSystem));
            ClassicAssert.AreEqual(3, extReqHandler.GetWaitCycles("any", oldRquestGrp, ticketSystem));
        }

        [TestCase(nameof(WfTaskType.group_create))]
        [TestCase(nameof(WfTaskType.group_modify))]
        [TestCase("GROUP_CREATE")]
        [TestCase("(networkobjectmodify, create)")]
        [TestCase("(NETWORKOBJECTMODIFY, UPDATE)")]
        public void GetWaitCyclesWaitsForAccessRequestAfterGroupChange(string oldRequestType)
        {
            using ExternalRequestHandler extReqHandler = new(userConfig, apiConnection, null) { SCTemplateSource = TestSCTemplates };
            ExternalRequest oldRequest = new() { ExtRequestType = oldRequestType, ExtRequestContent = "{}" };

            ClassicAssert.AreEqual(3, extReqHandler.GetWaitCycles(WfTaskType.access.ToString(), oldRequest, ticketSystem));
            ClassicAssert.AreEqual(0, extReqHandler.GetWaitCycles(WfTaskType.group_modify.ToString(), oldRequest, ticketSystem));
        }

        [TestCase(nameof(WfTaskType.group_create))]
        [TestCase(nameof(WfTaskType.group_modify))]
        public void GetWaitCyclesWaitsAfterGroupChangeWithNewObjects(string oldRequestType)
        {
            using ExternalRequestHandler extReqHandler = new(userConfig, apiConnection, null) { SCTemplateSource = TestSCTemplates };
            ExternalRequest oldRequest = new() { ExtRequestType = oldRequestType, ExtRequestContent = "{\"object_updated_status\":\"NEW\"}" };

            ClassicAssert.AreEqual(3, extReqHandler.GetWaitCycles(WfTaskType.group_modify.ToString(), oldRequest, ticketSystem));
        }

        [TestCase(nameof(WfTaskType.group_create), nameof(WfTaskType.rule_modify))]
        [TestCase(nameof(WfTaskType.group_modify), nameof(WfTaskType.rule_modify))]
        [TestCase(nameof(WfTaskType.group_create), nameof(WfTaskType.rule_delete))]
        [TestCase(nameof(WfTaskType.group_modify), nameof(WfTaskType.rule_delete))]
        public void GetWaitCyclesWaitsForTufinRuleChangeAfterCheckPointGroupChange(string oldRequestType, string taskType)
        {
            using ExternalRequestHandler extReqHandler = new(userConfig, apiConnection, null) { SCTemplateSource = TestSCTemplates };
            ExternalRequest oldRequest = new() { ExtRequestType = oldRequestType, ExtRequestContent = "{}" };

            ClassicAssert.AreEqual(3, extReqHandler.GetWaitCycles(taskType, oldRequest, ticketSystem));
        }

        [TestCase(nameof(WfTaskType.rule_modify))]
        [TestCase(nameof(WfTaskType.rule_delete))]
        public void GetWaitCyclesDoesNotWaitForNonTufinRuleChangeAfterGroupChange(string taskType)
        {
            using ExternalRequestHandler extReqHandler = new(userConfig, apiConnection, null) { SCTemplateSource = TestSCTemplates };
            ExternalRequest oldRequest = new() { ExtRequestType = nameof(WfTaskType.group_create), ExtRequestContent = "{}" };

            ClassicAssert.AreEqual(0, extReqHandler.GetWaitCycles(taskType, oldRequest, checkPointTicketSystem));
            ClassicAssert.AreEqual(0, extReqHandler.GetWaitCycles(taskType, oldRequest, customTicketSystem));
        }

        [TestCase(nameof(WfTaskType.rule_modify))]
        [TestCase(nameof(WfTaskType.rule_delete))]
        public void GetWaitCyclesDoesNotWaitForTufinRuleChangeAfterNonGroupChange(string taskType)
        {
            using ExternalRequestHandler extReqHandler = new(userConfig, apiConnection, null) { SCTemplateSource = TestSCTemplates };
            ExternalRequest oldRequest = new() { ExtRequestType = nameof(WfTaskType.access), ExtRequestContent = "{}" };

            ClassicAssert.AreEqual(0, extReqHandler.GetWaitCycles(taskType, oldRequest, ticketSystem));
        }

        [TestCase(nameof(WfTaskType.access))]
        [TestCase(nameof(WfTaskType.rule_delete))]
        [TestCase("group_create_extra")]
        [TestCase("")]
        public void GetWaitCyclesDoesNotWaitAfterNonGroupChange(string oldRequestType)
        {
            using ExternalRequestHandler extReqHandler = new(userConfig, apiConnection, null) { SCTemplateSource = TestSCTemplates };
            ExternalRequest oldRequest = new() { ExtRequestType = oldRequestType, ExtRequestContent = "{\"object_updated_status\":\"NEW\"}" };

            ClassicAssert.AreEqual(0, extReqHandler.GetWaitCycles(WfTaskType.access.ToString(), oldRequest, ticketSystem));
        }

        [Test]
        public void GetWaitCyclesDoesNotWaitWithoutOldRequestOrConfiguredCycles()
        {
            SimulatedUserConfig noWaitConfig = new() { ExternalRequestWaitCycles = 0, ReqPriorities = reqPrios };
            using ExternalRequestHandler extReqHandler = new(userConfig, apiConnection, null) { SCTemplateSource = TestSCTemplates };
            using ExternalRequestHandler noWaitHandler = new(noWaitConfig, apiConnection, null) { SCTemplateSource = TestSCTemplates };
            ExternalRequest oldRequest = new() { ExtRequestType = nameof(WfTaskType.group_create), ExtRequestContent = "{}" };

            ClassicAssert.AreEqual(0, extReqHandler.GetWaitCycles(WfTaskType.access.ToString(), null, ticketSystem));
            ClassicAssert.AreEqual(0, noWaitHandler.GetWaitCycles(WfTaskType.access.ToString(), oldRequest, ticketSystem));
        }

        /// <summary>Credential of the SecureChange connection in the tests.</summary>
        internal const int kTestCredentialId = 1;

        /// <summary>
        /// Settings handing every task of the tests to Tufin SecureChange, reached at the URL of the given system with the
        /// given credential.
        /// </summary>
        internal static GlobalDeviceSpecificSettings ExternalTicketSystemSettings(ExternalTicketSystem system, int? credentialId = kTestCredentialId)
        {
            return new GlobalDeviceSpecificSettings
            {
                ImplementationMode = ProvisioningImplementationMode.RerouteToExternalTicketSystem,
                ImplementationModeForRules = ProvisioningRuleImplementationMode.RerouteToExternalTicketSystem,
                RerouteToExternalTicketSystem = ExternalTicketSystemKind.TufinSecureChange,
                ScUrl = system.Url,
                ScCredential = credentialId,
                ScLookupRequesterId = system.LookupRequesterId
            };
        }

        [Test]
        public async Task HandleStateChangeUsesTheConnectionOfTheDeviceSpecificSettings()
        {
            ExternalTicketSystem tufinSystem = new()
            {
                Id = 1,
                TypeId = BuiltInExternalTicketSystemTypes.TufinSecureChangeId,
                Authorization = "xyz",
                Name = "Tufin",
                Url = "https://tufin-test.xxx.de/securechangeworkflow/api/securechange/",
                Templates = ticketSystem.Templates
            };
            SimulatedUserConfig localUserConfig = new()
            {
                ExternalRequestWaitCycles = 3,
                ReqPriorities = reqPrios,
                ModNamingConvention = namingConvention,
                ModRolloutBundleTasks = true
            };

            ExtTicketHandlerTestApiConn localApiConnection = new();

            using ExternalRequestHandler handler = new ExternalRequestHandler(localUserConfig, localApiConnection, null)
            {
                SCTemplateSource = TestSCTemplates
            }.WithProvisioningSettings(ExternalTicketSystemSettings(tufinSystem));

            // the request of task 1 is finished already
            ExtTicketHandlerTestApiConn.SetReqTaskState(1, kDoneStateId);
            await handler.HandleStateChange(new ExternalRequest
            {
                Id = 2,
                TicketId = 123,
                TaskNumber = 2,
                ExtRequestState = ExtStates.ExtReqDone.ToString(),
                ExtTicketId = "4712",
                ExtQueryVariables = "{\"BundledTasks\":[2,3]}"
            });

            StringAssert.Contains("taskNumber = 4", localApiConnection.AddExtRequestVars ?? "");
            Assert.That(localApiConnection.AddedExtTicketSystem ?? "", Does.Contain($"\"Url\":\"{tufinSystem.Url}\""));
            Assert.That(localApiConnection.AddedExtTicketSystem ?? "", Does.Contain($"\"CredentialId\":{kTestCredentialId}"));
            StringAssert.Contains("\"TypeId\":2", localApiConnection.AddedExtTicketSystem ?? "");
        }

        [Test]
        public async Task HandleStateChangeDoneCreatesNextBundledRequest()
        {
            ExternalTicketSystem tufinSystem = new()
            {
                Id = 1,
                TypeId = BuiltInExternalTicketSystemTypes.TufinSecureChangeId,
                Authorization = "xyz",
                Name = "Tufin",
                Url = "https://tufin-test.xxx.de/securechangeworkflow/api/securechange/",
                Templates = ticketSystem.Templates
            };

            SimulatedUserConfig localUserConfig = new()
            {
                ExternalRequestWaitCycles = 3,
                ReqPriorities = reqPrios,
                ModNamingConvention = namingConvention,
                ModRolloutBundleTasks = true
            };

            ExtTicketHandlerTestApiConn localApiConnection = new();

            using ExternalRequestHandler handler = new ExternalRequestHandler(localUserConfig, localApiConnection, null)
            {
                SCTemplateSource = TestSCTemplates
            }.WithProvisioningSettings(ExternalTicketSystemSettings(tufinSystem));

            ExternalRequest externalRequest = new()
            {
                Id = 2,
                TicketId = 123,
                TaskNumber = 2,
                ExtRequestState = ExtStates.ExtReqDone.ToString(),
                ExtTicketId = "4712",
                ExtQueryVariables = "{\"BundledTasks\":[2,3]}"
            };

            // the request of task 1 is finished already
            ExtTicketHandlerTestApiConn.SetReqTaskState(1, kDoneStateId);
            await handler.HandleStateChange(externalRequest);

            StringAssert.Contains("taskNumber = 4", localApiConnection.AddExtRequestVars ?? "");
            StringAssert.Contains("\"ManagementId\":[1]", localApiConnection.AddExtRequestVars ?? "");
            StringAssert.Contains("\"BundledTasks\":[4,5]", localApiConnection.AddExtRequestVars ?? "");
            ClassicAssert.IsTrue(localApiConnection.History.Any(h => h.Contains("changeType = 11") && h.Contains("Task2")));
            ClassicAssert.IsTrue(localApiConnection.History.Any(h => h.Contains("changeType = 11") && h.Contains("Task3")));
        }

        [Test]
        public async Task StartProvisioningBundlesAcrossFinishedTasks()
        {
            SimulatedUserConfig localUserConfig = new()
            {
                ReqPriorities = reqPrios,
                ModNamingConvention = namingConvention,
                ModRolloutBundleTasks = true
            };
            ExtTicketHandlerTestApiConn localApiConnection = new();
            using ExternalRequestHandler handler = new ExternalRequestHandler(localUserConfig, localApiConnection, null)
            {
                SCTemplateSource = TestSCTemplates
            }.WithProvisioningSettings(ExternalTicketSystemSettings(ticketSystem));
            // tasks 1 to 5 are implemented, and task 7 was set to done by hand
            foreach (long finishedTaskId in kFinishedBeforeBundle)
            {
                ExtTicketHandlerTestApiConn.SetReqTaskState(finishedTaskId, kDoneStateId);
            }

            bool result = await handler.StartProvisioning(123);

            Assert.That(result, Is.True);
            Assert.That(localApiConnection.AddExtRequestVars ?? "", Does.Contain("taskNumber = 6"));
            Assert.That(localApiConnection.AddExtRequestVars ?? "", Does.Contain("\"BundledTasks\":[6,8]"));
        }

        [Test]
        public void DisposeDoesNotDisposeInjectedUserConfig()
        {
            SimulatedGlobalConfig localGlobalConfig = new()
            {
                DefaultLanguage = "English"
            };
            UserConfig localUserConfig = UserConfig.ForTextOnly(localGlobalConfig, registerOnChangeHandler: false);

            using (ExternalRequestHandler externalRequestHandler = new(localUserConfig, apiConnection, null) { SCTemplateSource = TestSCTemplates })
            {
            }

            ClassicAssert.AreEqual("on", localUserConfig.GetText("on"));
            localUserConfig.Dispose();
            localGlobalConfig.Dispose();
        }

        [Test]
        public async Task TestHandleStateChange()
        {
            SimulatedUserConfig localUserConfig = new()
            {
                ExternalRequestWaitCycles = 3,
                ReqPriorities = reqPrios,
                ModNamingConvention = namingConvention,
                ModRolloutBundleTasks = true
            };

            ExtTicketHandlerTestApiConn.ResetTicketTasks();
            ExtTicketHandlerTestApiConn localApiConnection = new();

            using ExternalRequestHandler externalRequestHandler = new ExternalRequestHandler(localUserConfig, localApiConnection, null)
            {
                SCTemplateSource = TestSCTemplates
            }.WithProvisioningSettings(ExternalTicketSystemSettings(ticketSystem));
            ExternalRequest externalRequest = new()
            {
                Id = 1,
                // the ticket the test api connection returns
                TicketId = 123,
                TaskNumber = 1,
                ExtRequestState = ExtStates.ExtReqRequested.ToString(),
                ExtQueryVariables = ""
            };
            await externalRequestHandler.HandleStateChange(externalRequest);

            ClassicAssert.AreEqual(0, apiConnection.History.Count);

            externalRequest.ExtRequestState = ExtStates.ExtReqDone.ToString();
            externalRequest.ExtTicketId = "4711";
            await externalRequestHandler.HandleStateChange(externalRequest);

            // { appId = , changeType = 11, objectType = 1, objectId = 1, changeText = Implemented Task1 on , changer = Tufin, changeSource = manual }
            ClassicAssert.AreEqual(3, localApiConnection.History.Count);
            ClassicAssert.IsTrue(localApiConnection.History[0].Contains("changeType = 11"));
            ClassicAssert.IsTrue(localApiConnection.History[0].Contains("Task1"));

            // { appId = , changeType = 10, objectType = 1, objectId = 1, changeText = Requested Task2 on , changer = , changeSource = manual }
            ClassicAssert.IsTrue(localApiConnection.History[1].Contains("changeType = 10"));
            ClassicAssert.IsTrue(localApiConnection.History[1].Contains("Task2"));
            ClassicAssert.IsTrue(localApiConnection.History[2].Contains("changeType = 10"));
            ClassicAssert.IsTrue(localApiConnection.History[2].Contains("Task3"));

            // { ownerId = , ticketId = 123, taskNumber = 2, extTicketSystem = {"Id":1,"ExternalTicketSystemType":1,"Authorization":"xyz","Name":"Tufin","Url":"https://tufin-test.xxx.de/securechangeworkflow/api/securechange/",
            // "LookupRequesterId":false,"Templates":[{"TaskType":"NetworkObjectModify","TicketTemplate":"{\u0022ticket\u0022:{\u0022subject\u0022:\u0022@@TICKET_SUBJECT@@\u0022,\u0022priority\u0022:\u0022@@PRIORITY@@\u0022,
            // \u0022requester\u0022:\u0022@@ONBEHALF@@\u0022,\u0022domain_name\u0022:\u0022\u0022,\u0022workflow\u0022:{\u0022name\u0022:\u0022Automatische Gruppenerstellung\u0022},\u0022steps\u0022:{\u0022step\u0022:
            // [{\u0022name\u0022:\u0022Erfassung des Antrags\u0022,\u0022tasks\u0022:{\u0022task\u0022:{\u0022fields\u0022:{\u0022field\u0022:[@@TASKS@@]}}}}]}}}","TasksTemplate":"{\u0022@xsi.type\u0022: \u0022multi_group_change\u0022,
            // \u0022name\u0022: \u0022Modify network object group\u0022,\u0022group_change\u0022: {\u0022name\u0022: \u0022@@GROUPNAME@@\u0022,\u0022management_name\u0022: \u0022@@MANAGEMENT_NAME@@\u0022,\u0022members\u0022: {\u0022member\u0022: @@MEMBERS@@},
            // \u0022change_action\u0022: \u0022CREATE\u0022}}","ObjectTemplate":"{\u0022@type\u0022: \u0022@@TYPE@@\u0022, \u0022name\u0022: \u0022@@OBJECTNAME@@\u0022, \u0022object_type\u0022: \u0022@@OBJECT_TYPE@@\u0022, \u0022object_details\u0022: \u0022@@OBJECT_DETAILS@@\u0022, 
            // \u0022status\u0022: \u0022@@STATUS@@\u0022, \u0022comment\u0022: \u0022@@COMMENT@@\u0022, \u0022object_updated_status\u0022: \u0022@@OBJUPDSTATUS@@\u0022, \u0022management_id\u0022: @@MANAGEMENT_ID@@}","ObjectTemplateShort":"{\u0022@type\u0022: \u0022Object\u0022, 
            // \u0022name\u0022: \u0022@@OBJECTNAME@@\u0022, \u0022status\u0022: \u0022@@STATUS@@\u0022, \u0022object_updated_status\u0022: \u0022@@OBJUPDSTATUS@@\u0022}","IpTemplate":"","NwObjGroupTemplate":"","ServiceTemplate":"","IcmpTemplate":""},{"TaskType":"AccessRequest",
            // "TicketTemplate":"{\u0022ticket\u0022:{\u0022subject\u0022:\u0022@@TICKET_SUBJECT@@\u0022,\u0022priority\u0022:\u0022@@PRIORITY@@\u0022,\u0022requester\u0022:\u0022@@ONBEHALF@@\u0022,\u0022domain_name\u0022:\u0022\u0022,\u0022workflow\u0022:
            // {\u0022name\u0022:\u0022Standard Firewall Request\u0022},\u0022steps\u0022:{\u0022step\u0022:[{\u0022name\u0022:\u0022Erfassung des Antrags\u0022,\u0022tasks\u0022:{\u0022task\u0022:{\u0022fields\u0022:{\u0022field\u0022:[{\u0022@xsi.type\u0022: 
            // \u0022multi_access_request\u0022,\u0022name\u0022: \u0022Zugang\u0022,\u0022read_only\u0022: false,\u0022access_request\u0022:[@@TASKS@@]},{\u0022@xsi.type\u0022: \u0022text_area\u0022,\u0022name\u0022: \u0022Grund f\u00FCr den Antrag\u0022,\u0022read_only\u0022: false,
            // \u0022text\u0022: \u0022@@REASON@@\u0022},{\u0022@xsi.type\u0022: \u0022text_field\u0022,\u0022name\u0022: \u0022Anwendungs-ID\u0022,\u0022text\u0022: \u0022@@APPID@@\u0022},{\u0022@xsi.type\u0022: \u0022checkbox\u0022,\u0022name\u0022: \u0022hinterlegt\u0022,\u0022value\u0022: true}]}}}}]}}}}",
            // "TasksTemplate":"{\u0022order\u0022: \u0022@@ORDERNAME@@\u0022,\u0022verifier_result\u0022: {\u0022status\u0022: \u0022not run\u0022},\u0022use_topology\u0022: true,\u0022targets\u0022: {\u0022target\u0022: {\u0022@type\u0022: \u0022ANY\u0022}},\u0022action\u0022: \u0022@@ACTION@@\u0022,
            // \u0022sources\u0022:{\u0022source\u0022:@@SOURCES@@},\u0022destinations\u0022:{\u0022destination\u0022:@@DESTINATIONS@@},\u0022services\u0022:{\u0022service\u0022:@@SERVICES@@},\u0022labels\u0022:\u0022\u0022,\u0022comment\u0022: \u0022@@TASKCOMMENT@@\u0022}","ObjectTemplate":"","ObjectTemplateShort":"",
            // "IpTemplate":"{\u0022@type\u0022: \u0022IP\u0022, \u0022ip_address\u0022: \u0022@@IP@@\u0022, \u0022netmask\u0022: \u0022255.255.255.255\u0022, \u0022cidr\u0022: 32}","NwObjGroupTemplate":"{\u0022@type\u0022: \u0022Object\u0022, \u0022object_name\u0022: \u0022@@GROUPNAME@@\u0022, 
            // \u0022management_name\u0022: \u0022@@MANAGEMENT_NAME@@\u0022}","ServiceTemplate":"{\u0022@type\u0022: \u0022PROTOCOL\u0022, \u0022protocol\u0022: \u0022@@PROTOCOLNAME@@\u0022, \u0022port\u0022: @@PORT@@, \u0022name\u0022: \u0022@@SERVICENAME@@\u0022}","IcmpTemplate":"{\u0022@type\u0022: \u0022PROTOCOL\u0022, 
            // \u0022protocol\u0022: \u0022ICMP\u0022, \u0022type\u0022: 8, \u0022name\u0022: \u0022@@SERVICENAME@@\u0022}"}],"TicketTemplate":"","TasksTemplate":"","ResponseTimeout":300,"MaxAttempts":3,"CyclesBetweenAttempts":5}, extTaskType = (AccessRequest, CREATE), 
            // extTaskContent = {"ticketText":"{\u0022ticket\u0022:{\u0022subject\u0022:\u0022Create Ruleon()\u0022,\u0022priority\u0022:\u0022Low\u0022,\u0022requester\u0022:\u0022\u0022,\u0022domain_name\u0022:\u0022\u0022,\u0022workflow\u0022:{\u0022name\u0022:\u0022Standard Firewall Request\u0022},
            // \u0022steps\u0022:{\u0022step\u0022:[{\u0022name\u0022:\u0022Erfassung des Antrags\u0022,\u0022tasks\u0022:{\u0022task\u0022:{\u0022fields\u0022:{\u0022field\u0022:[{\u0022@xsi.type\u0022: \u0022multi_access_request\u0022,\u0022name\u0022: \u0022Zugang\u0022,\u0022read_only\u0022: false,
            // \u0022access_request\u0022:[{\u0022order\u0022: \u0022AR2\u0022,\u0022verifier_result\u0022: {\u0022status\u0022: \u0022not run\u0022},\u0022use_topology\u0022: true,\u0022targets\u0022: {\u0022target\u0022: {\u0022@type\u0022: \u0022ANY\u0022}},\u0022action\u0022: \u0022accept\u0022,
            // \u0022sources\u0022:{\u0022source\u0022:[{\u0022@type\u0022: \u0022Object\u0022, \u0022object_name\u0022: \u0022ARxx12345-100\u0022, \u0022management_name\u0022: \u0022\u0022}]},\u0022destinations\u0022:{\u0022destination\u0022:[{\u0022@type\u0022: \u0022Object\u0022, 
            // \u0022object_name\u0022: \u0022ARxx12345-101\u0022, \u0022management_name\u0022: \u0022\u0022}]},\u0022services\u0022:{\u0022service\u0022:[{\u0022@type\u0022: \u0022PROTOCOL\u0022, \u0022protocol\u0022: \u0022TCP\u0022, \u0022port\u0022: 1000, \u0022name\u0022: \u0022Svc1\u0022}]},
            // \u0022labels\u0022:\u0022\u0022,\u0022comment\u0022: \u0022\u0022}]},{\u0022@xsi.type\u0022: \u0022text_area\u0022,\u0022name\u0022: \u0022Grund f\u00FCr den Antrag\u0022,\u0022read_only\u0022: false,\u0022text\u0022: \u0022Kommunikationsprofil der Anwendung\u0022},{\u0022@xsi.type\u0022: \u0022text_field\u0022,
            // \u0022name\u0022: \u0022Anwendungs-ID\u0022,\u0022text\u0022: \u0022\u0022},{\u0022@xsi.type\u0022: \u0022checkbox\u0022,\u0022name\u0022: \u0022hinterlegt\u0022,\u0022value\u0022: true}]}}}}]}}}}","TicketId":""}, extQueryVariables = , extRequestState = ExtReqInitialized, waitCycles = 0 }
            ClassicAssert.IsNotNull(localApiConnection.AddExtRequestVars);
            StringAssert.Contains("taskNumber = 2", localApiConnection.AddExtRequestVars ?? "");
            StringAssert.Contains("\"ManagementId\":[1]", localApiConnection.AddExtRequestVars ?? "");
            StringAssert.Contains("\"BundledTasks\":[2,3]", localApiConnection.AddExtRequestVars ?? "");

            externalRequest.Id = 2;
            externalRequest.TaskNumber = 2;
            externalRequest.ExtQueryVariables = "{\"BundledTasks\":[2,3]}";
            await externalRequestHandler.HandleStateChange(externalRequest);

            ClassicAssert.AreEqual(7, localApiConnection.History.Count);
            ClassicAssert.IsTrue(localApiConnection.History[3].Contains("changeType = 11"));
            ClassicAssert.IsTrue(localApiConnection.History[3].Contains("Task2"));
            ClassicAssert.IsTrue(localApiConnection.History[4].Contains("changeType = 11"));
            ClassicAssert.IsTrue(localApiConnection.History[4].Contains("Task3"));
            ClassicAssert.IsTrue(localApiConnection.History[5].Contains("changeType = 10"));
            ClassicAssert.IsTrue(localApiConnection.History[5].Contains("Task4"));
            ClassicAssert.IsTrue(localApiConnection.History[6].Contains("changeType = 10"));
            ClassicAssert.IsTrue(localApiConnection.History[6].Contains("Task5"));
            StringAssert.Contains("taskNumber = 4", localApiConnection.AddExtRequestVars ?? "");
            StringAssert.Contains("\"ManagementId\":[1]", localApiConnection.AddExtRequestVars ?? "");
            StringAssert.Contains("\"BundledTasks\":[4,5]", localApiConnection.AddExtRequestVars ?? "");
            StringAssert.Contains("AR4", localApiConnection.AddExtRequestVars ?? "");
            StringAssert.DoesNotContain("AR5", localApiConnection.AddExtRequestVars ?? "");

            externalRequest.Id = 3;
            externalRequest.TaskNumber = 4;
            externalRequest.ExtQueryVariables = "{\"BundledTasks\":[4,5]}";
            await externalRequestHandler.HandleStateChange(externalRequest);

            ClassicAssert.AreEqual(12, localApiConnection.History.Count);
            ClassicAssert.IsTrue(localApiConnection.History[7].Contains("changeType = 11"));
            ClassicAssert.IsTrue(localApiConnection.History[7].Contains("Task4"));
            ClassicAssert.IsTrue(localApiConnection.History[8].Contains("changeType = 11"));
            ClassicAssert.IsTrue(localApiConnection.History[8].Contains("Task5"));
            ClassicAssert.IsTrue(localApiConnection.History[9].Contains("changeType = 10"));
            ClassicAssert.IsTrue(localApiConnection.History[9].Contains("Task6"));
            ClassicAssert.IsTrue(localApiConnection.History[10].Contains("changeType = 10"));
            ClassicAssert.IsTrue(localApiConnection.History[10].Contains("Task7"));
            ClassicAssert.IsTrue(localApiConnection.History[11].Contains("changeType = 10"));
            ClassicAssert.IsTrue(localApiConnection.History[11].Contains("Task8"));
            StringAssert.Contains("taskNumber = 6", localApiConnection.AddExtRequestVars ?? "");
            StringAssert.Contains("\"ManagementId\":[1]", localApiConnection.AddExtRequestVars ?? "");
            StringAssert.Contains("\"BundledTasks\":[6,7,8]", localApiConnection.AddExtRequestVars ?? "");
            StringAssert.Contains("AR6", localApiConnection.AddExtRequestVars ?? "");
            StringAssert.DoesNotContain("AR7", localApiConnection.AddExtRequestVars ?? "");
            StringAssert.Contains("AR8", localApiConnection.AddExtRequestVars ?? "");

            // without bundling only the rule change on the other gateway is merged; the finished tasks 4 and 5 are not requested again
            localUserConfig.ModRolloutBundleTasks = false;
            await externalRequestHandler.HandleStateChange(externalRequest);
            Assert.That(localApiConnection.History, Has.Count.EqualTo(16));
            ClassicAssert.IsTrue(localApiConnection.History[12].Contains("changeType = 11"));
            ClassicAssert.IsTrue(localApiConnection.History[12].Contains("Task4"));
            ClassicAssert.IsTrue(localApiConnection.History[13].Contains("changeType = 11"));
            ClassicAssert.IsTrue(localApiConnection.History[13].Contains("Task5"));
            ClassicAssert.IsTrue(localApiConnection.History[14].Contains("changeType = 10"));
            Assert.That(localApiConnection.History[14], Does.Contain("Task6"));
            Assert.That(localApiConnection.History[15], Does.Contain("changeType = 10"));
            Assert.That(localApiConnection.History[15], Does.Contain("Task7"));
            Assert.That(localApiConnection.AddExtRequestVars ?? "", Does.Contain("taskNumber = 6"));
            Assert.That(localApiConnection.AddExtRequestVars ?? "", Does.Contain("\"BundledTasks\":[6,7]"));
        }

        [Test]
        public async Task HandleStateChangeRequestedRaisesALowerRequestTaskState()
        {
            ExtTicketHandlerTestApiConn localApiConnection = new();
            using ExternalRequestHandler handler = new(new SimulatedUserConfig(), localApiConnection, null) { SCTemplateSource = TestSCTemplates };

            await handler.HandleStateChange(RequestOfFirstTask(ExtStates.ExtReqRequested));

            Assert.That(ExtTicketHandlerTestApiConn.GetReqTaskByNumber(1)?.StateId, Is.EqualTo(kRequestedStateId));
        }

        [Test]
        public async Task HandleStateChangeRequestedKeepsAHigherRequestTaskState()
        {
            ExtTicketHandlerTestApiConn localApiConnection = new();
            ExtTicketHandlerTestApiConn.SetReqTaskState(FirstTaskId(), kToImplementStateId);
            using ExternalRequestHandler handler = new(new SimulatedUserConfig(), localApiConnection, null) { SCTemplateSource = TestSCTemplates };

            await handler.HandleStateChange(RequestOfFirstTask(ExtStates.ExtReqRequested));

            Assert.That(ExtTicketHandlerTestApiConn.GetReqTaskByNumber(1)?.StateId, Is.EqualTo(kToImplementStateId));
        }

        [Test]
        public async Task HandleStateChangeDoneRaisesAPromotedRequestTaskState()
        {
            ExtTicketHandlerTestApiConn localApiConnection = new();
            ExtTicketHandlerTestApiConn.SetReqTaskState(FirstTaskId(), kToImplementStateId);
            using ExternalRequestHandler handler = new(new SimulatedUserConfig(), localApiConnection, null) { SCTemplateSource = TestSCTemplates };

            await handler.HandleStateChange(RequestOfFirstTask(ExtStates.ExtReqDone));

            Assert.That(ExtTicketHandlerTestApiConn.GetReqTaskByNumber(1)?.StateId, Is.EqualTo(kDoneStateId));
        }

        [Test]
        public async Task HandleStateChangeRejectedLowersTheRequestTaskStateAndRejectsTheFollowingTasks()
        {
            ExtTicketHandlerTestApiConn localApiConnection = new() { ExtReqRejectedStateId = kRejectedStateId };
            ExtTicketHandlerTestApiConn.SetReqTaskState(FirstTaskId(), kAboveRejectedStateId);
            using ExternalRequestHandler handler = new(new SimulatedUserConfig(), localApiConnection, null) { SCTemplateSource = TestSCTemplates };

            await handler.HandleStateChange(RequestOfFirstTask(ExtStates.ExtReqRejected));

            Assert.That(ExtTicketHandlerTestApiConn.GetReqTaskByNumber(1)?.StateId, Is.EqualTo(kRejectedStateId));
            Assert.That(ExtTicketHandlerTestApiConn.GetReqTaskByNumber(2)?.StateId, Is.EqualTo(kRejectedStateId));
        }

        [Test]
        public async Task HandleProgressRaisesTheRequestTaskStateWithoutFinishingTheRequest()
        {
            ExtTicketHandlerTestApiConn localApiConnection = new() { ExtReqInProgressStateId = kInProgressStateId };
            using ExternalRequestHandler handler = new(new SimulatedUserConfig(), localApiConnection, null) { SCTemplateSource = TestSCTemplates };
            ExternalRequest externalRequest = RequestOfFirstTask(ExtStates.ExtReqInProgress);
            externalRequest.ExtTicketId = "4711";

            await handler.HandleProgress(externalRequest);

            WfReqTask? firstTask = ExtTicketHandlerTestApiConn.GetReqTaskByNumber(1);
            Assert.Multiple(() =>
            {
                Assert.That(firstTask?.StateId, Is.EqualTo(kInProgressStateId));
                Assert.That(firstTask?.GetAddInfoValue(AdditionalInfoKeys.ExtIcketId), Is.EqualTo("4711"));
                Assert.That(localApiConnection.FinishedRequests, Is.Empty, "the request is still processed externally");
                Assert.That(localApiConnection.AddExtRequestVars, Is.Null, "the provisioning does not continue");
            });
        }

        [Test]
        public async Task HandleProgressKeepsAHigherRequestTaskState()
        {
            ExtTicketHandlerTestApiConn localApiConnection = new() { ExtReqInProgressStateId = kInProgressStateId };
            ExtTicketHandlerTestApiConn.SetReqTaskState(FirstTaskId(), kToImplementStateId);
            using ExternalRequestHandler handler = new(new SimulatedUserConfig(), localApiConnection, null) { SCTemplateSource = TestSCTemplates };

            await handler.HandleProgress(RequestOfFirstTask(ExtStates.ExtReqInProgress));

            Assert.That(ExtTicketHandlerTestApiConn.GetReqTaskByNumber(1)?.StateId, Is.EqualTo(kToImplementStateId));
        }

        [Test]
        public async Task HandleProgressWithoutStateMappingKeepsTheRequestTaskState()
        {
            ExtTicketHandlerTestApiConn localApiConnection = new();
            using ExternalRequestHandler handler = new(new SimulatedUserConfig(), localApiConnection, null) { SCTemplateSource = TestSCTemplates };

            await handler.HandleProgress(RequestOfFirstTask(ExtStates.ExtReqInProgress));

            Assert.That(ExtTicketHandlerTestApiConn.GetReqTaskByNumber(1)?.StateId, Is.Zero);
        }

        [Test]
        public async Task HandleProgressIgnoresRequestsOfImplementationTasks()
        {
            ExtTicketHandlerTestApiConn localApiConnection = new() { ExtReqInProgressStateId = kInProgressStateId };
            using ExternalRequestHandler handler = new(new SimulatedUserConfig(), localApiConnection, null) { SCTemplateSource = TestSCTemplates };
            ExternalRequest externalRequest = RequestOfFirstTask(ExtStates.ExtReqInProgress);
            externalRequest.ImplTaskId = 1;

            await handler.HandleProgress(externalRequest);

            Assert.Multiple(() =>
            {
                Assert.That(localApiConnection.TicketQueryCount, Is.Zero);
                Assert.That(ExtTicketHandlerTestApiConn.GetReqTaskByNumber(1)?.StateId, Is.Zero);
            });
        }

        /// <summary>A wait for a person implementing a request task leaves that task to the person.</summary>
        [Test]
        public async Task HandleProgressIgnoresWaitsForAPerson()
        {
            ExtTicketHandlerTestApiConn localApiConnection = new() { ExtReqInProgressStateId = kInProgressStateId };
            using ExternalRequestHandler handler = new(new SimulatedUserConfig(), localApiConnection, null) { SCTemplateSource = TestSCTemplates };
            ExternalRequest externalRequest = RequestOfFirstTask(ExtStates.ExtReqInProgress);
            externalRequest.ExtQueryVariables = "{\"WaitForPerson\":[1],\"ManagementId\":[1]}";

            await handler.HandleProgress(externalRequest);

            Assert.Multiple(() =>
            {
                Assert.That(localApiConnection.TicketQueryCount, Is.Zero);
                Assert.That(ExtTicketHandlerTestApiConn.GetReqTaskByNumber(1)?.StateId, Is.Zero);
            });
        }

        [Test]
        public async Task HandleStateChangeRequestedRecordsAndStoresTheStartOfTheRequestTask()
        {
            ExtTicketHandlerTestApiConn localApiConnection = new();
            using ExternalRequestHandler handler = new(new SimulatedUserConfig(), localApiConnection, null) { SCTemplateSource = TestSCTemplates };

            await handler.HandleStateChange(RequestOfFirstTask(ExtStates.ExtReqRequested));

            WfReqTask? firstTask = ExtTicketHandlerTestApiConn.GetReqTaskByNumber(1);
            Assert.Multiple(() =>
            {
                Assert.That(firstTask?.Start, Is.Not.Null);
                Assert.That(firstTask?.Stop, Is.Null);
                Assert.That(StoredStarts(localApiConnection, FirstTaskId()), Has.Some.EqualTo(firstTask?.Start));
            });
        }

        [Test]
        public async Task HandleStateChangeRequestedWithoutStateMappingStoresTheStartAnyway()
        {
            ExtTicketHandlerTestApiConn localApiConnection = new() { OmitExtReqRequestedStateMapping = true };
            using ExternalRequestHandler handler = new(new SimulatedUserConfig(), localApiConnection, null) { SCTemplateSource = TestSCTemplates };

            await handler.HandleStateChange(RequestOfFirstTask(ExtStates.ExtReqRequested));

            WfReqTask? firstTask = ExtTicketHandlerTestApiConn.GetReqTaskByNumber(1);
            Assert.Multiple(() =>
            {
                Assert.That(firstTask?.StateId, Is.Zero, "the state is left as it is");
                Assert.That(firstTask?.Start, Is.Not.Null);
                Assert.That(StoredStarts(localApiConnection, FirstTaskId()), Has.Some.Not.Null);
                Assert.That(firstTask?.CurrentHandler, Is.Null, "without a state change the task gets no handler");
            });
        }

        [Test]
        public async Task HandleStateChangeRequestedIntoAWorkingStateMakesTheMiddlewareUserTheHandler()
        {
            const int kMiddlewareUserId = 42;
            SimulatedUserConfig localUserConfig = new();
            localUserConfig.User.DbId = kMiddlewareUserId;
            ExtTicketHandlerTestApiConn localApiConnection = new();
            using ExternalRequestHandler handler = new(localUserConfig, localApiConnection, null) { SCTemplateSource = TestSCTemplates };

            await handler.HandleStateChange(RequestOfFirstTask(ExtStates.ExtReqRequested));

            WfReqTask? firstTask = ExtTicketHandlerTestApiConn.GetReqTaskByNumber(1);
            Assert.Multiple(() =>
            {
                Assert.That(firstTask?.StateId, Is.EqualTo(kRequestedStateId));
                Assert.That(firstTask?.Start, Is.Not.Null);
                Assert.That(firstTask?.CurrentHandler?.DbId, Is.EqualTo(kMiddlewareUserId));
                Assert.That(localApiConnection.ReqTaskHandlerUpdates.Where(update => update.Id == FirstTaskId()).Select(update => update.Handler),
                    Has.Some.EqualTo(kMiddlewareUserId), "the handler is stored with the start");
            });
        }

        [Test]
        public async Task HandleStateChangeDoneKeepsTheStartAndRecordsTheStop()
        {
            DateTime sentAt = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            ExtTicketHandlerTestApiConn localApiConnection = new();
            ExtTicketHandlerTestApiConn.SetReqTaskState(FirstTaskId(), kToImplementStateId);
            ExtTicketHandlerTestApiConn.GetReqTaskByNumber(1)!.Start = sentAt;
            using ExternalRequestHandler handler = new(new SimulatedUserConfig(), localApiConnection, null) { SCTemplateSource = TestSCTemplates };

            await handler.HandleStateChange(RequestOfFirstTask(ExtStates.ExtReqDone));

            WfReqTask? firstTask = ExtTicketHandlerTestApiConn.GetReqTaskByNumber(1);
            (long _, DateTime? storedStart, DateTime? storedStop) = localApiConnection.ReqTaskTimeUpdates.Last(update => update.Id == FirstTaskId());
            Assert.Multiple(() =>
            {
                Assert.That(firstTask?.StateId, Is.EqualTo(kDoneStateId));
                Assert.That(firstTask?.Start, Is.EqualTo(sentAt));
                Assert.That(firstTask?.Stop, Is.Not.Null);
                Assert.That(storedStart, Is.EqualTo(sentAt));
                Assert.That(storedStop, Is.Not.Null);
            });
        }

        [Test]
        public async Task HandleStateChangeDoneWithoutRecordedStartRecordsTheStopAndTheHandlerButNoStart()
        {
            const int kMiddlewareUserId = 42;
            SimulatedUserConfig localUserConfig = new();
            localUserConfig.User.DbId = kMiddlewareUserId;
            ExtTicketHandlerTestApiConn localApiConnection = new();
            using ExternalRequestHandler handler = new(localUserConfig, localApiConnection, null) { SCTemplateSource = TestSCTemplates };

            await handler.HandleStateChange(RequestOfFirstTask(ExtStates.ExtReqDone));

            WfReqTask? firstTask = ExtTicketHandlerTestApiConn.GetReqTaskByNumber(1);
            Assert.Multiple(() =>
            {
                Assert.That(firstTask?.StateId, Is.EqualTo(kDoneStateId));
                Assert.That(firstTask?.Start, Is.Null, "the begin of the work is unknown");
                Assert.That(firstTask?.Stop, Is.Not.Null);
                Assert.That(firstTask?.CurrentHandler?.DbId, Is.EqualTo(kMiddlewareUserId), "the handler is set as before");
            });
        }

        [Test]
        public async Task HandleStateChangeDoneMappedBelowTheFinishedStatesRecordsNoStop()
        {
            ExtTicketHandlerTestApiConn localApiConnection = new() { ExtReqDoneStateId = kInProgressStateId };
            using ExternalRequestHandler handler = new(new SimulatedUserConfig(), localApiConnection, null) { SCTemplateSource = TestSCTemplates };

            await handler.HandleStateChange(RequestOfFirstTask(ExtStates.ExtReqDone));

            WfReqTask? firstTask = ExtTicketHandlerTestApiConn.GetReqTaskByNumber(1);
            Assert.Multiple(() =>
            {
                Assert.That(firstTask?.StateId, Is.EqualTo(kInProgressStateId));
                Assert.That(firstTask?.Stop, Is.Null, "the task is not finished yet");
                Assert.That(localApiConnection.ReqTaskTimeUpdates.Where(update => update.Id == FirstTaskId()).Select(update => update.Stop),
                    Has.All.Null);
            });
        }

        [Test]
        public async Task HandleStateChangeRejectedLeavesTheFollowingTasksWithoutStart()
        {
            ExtTicketHandlerTestApiConn localApiConnection = new() { ExtReqRejectedStateId = kRejectedStateId };
            long secondTaskId = ExtTicketHandlerTestApiConn.GetReqTaskByNumber(2)?.Id ?? throw new InvalidOperationException("Request task 2 is missing.");
            using ExternalRequestHandler handler = new(new SimulatedUserConfig(), localApiConnection, null) { SCTemplateSource = TestSCTemplates };

            await handler.HandleStateChange(RequestOfFirstTask(ExtStates.ExtReqRejected));

            Assert.Multiple(() =>
            {
                Assert.That(ExtTicketHandlerTestApiConn.GetReqTaskByNumber(2)?.StateId, Is.EqualTo(kRejectedStateId));
                Assert.That(ExtTicketHandlerTestApiConn.GetReqTaskByNumber(2)?.Start, Is.Null, "nobody worked on the following task");
                Assert.That(StoredStarts(localApiConnection, secondTaskId), Is.Not.Empty.And.All.Null);
                Assert.That(ExtTicketHandlerTestApiConn.GetReqTaskByNumber(1)?.Stop, Is.Not.Null);
            });
        }

        private static List<DateTime?> StoredStarts(ExtTicketHandlerTestApiConn apiConnection, long reqTaskId)
        {
            return [.. apiConnection.ReqTaskTimeUpdates.Where(update => update.Id == reqTaskId).Select(update => update.Start)];
        }

        private static long FirstTaskId()
        {
            return ExtTicketHandlerTestApiConn.GetReqTaskByNumber(1)?.Id ?? throw new InvalidOperationException("Request task 1 is missing.");
        }

        private static ExternalRequest RequestOfFirstTask(ExtStates state)
        {
            return new()
            {
                Id = 1,
                TicketId = 123,
                TaskNumber = 1,
                ExtRequestState = state.ToString(),
                ExtQueryVariables = ""
            };
        }

        [Test]
        public async Task HandleStateChangeRequestedWithoutStateMappingStillUpdatesBundledExternalTicketIds()
        {
            SimulatedUserConfig localUserConfig = new();
            ExtTicketHandlerTestApiConn.ResetTicketTasks();
            ExtTicketHandlerTestApiConn localApiConnection = new()
            {
                OmitExtReqRequestedStateMapping = true
            };

            using ExternalRequestHandler handler = new(localUserConfig, localApiConnection, null) { SCTemplateSource = TestSCTemplates };

            ExternalRequest externalRequest = new()
            {
                Id = 1,
                TicketId = 123,
                TaskNumber = 1,
                ExtRequestState = ExtStates.ExtReqRequested.ToString(),
                ExtTicketId = "4711",
                ExtQueryVariables = "{\"BundledTasks\":[1,2,3]}"
            };

            await handler.HandleStateChange(externalRequest);

            for (int taskNumber = 1; taskNumber <= 3; ++taskNumber)
            {
                WfReqTask? task = ExtTicketHandlerTestApiConn.GetReqTaskByNumber(taskNumber);
                ClassicAssert.IsNotNull(task, $"Task {taskNumber} should exist.");
                ClassicAssert.AreEqual("4711", task!.GetAddInfoValue(AdditionalInfoKeys.ExtIcketId));
            }
        }
    }
}
