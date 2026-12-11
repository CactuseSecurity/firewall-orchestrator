using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using NUnit.Framework;
using System.Reflection;

namespace FWO.Test
{
    /// <summary>
    /// Tests which managements the implementation tasks of a request task may be implemented on, and that a person cannot
    /// add or move an implementation task outside of them.
    /// </summary>
    [TestFixture]
    internal class WfRequestManagementScopeTest
    {
        private const int kSuperManagementId = 10;
        private const int kFirstSubManagementId = 11;
        private const int kSecondSubManagementId = 12;
        private const int kOtherManagementId = 20;
        private const int kFirstSubGatewayId = 1;
        private const int kOtherGatewayId = 2;
        private const int kOpenStateId = 1;

        private static readonly List<int> kSuperHierarchy = [kSuperManagementId, kFirstSubManagementId, kSecondSubManagementId];
        private static readonly List<int> kFirstSubWithSuper = [kFirstSubManagementId, kSuperManagementId];
        private static readonly List<int> kOtherOnly = [kOtherManagementId];
        private static readonly List<int> kUnknownOnly = [99];

        /// <summary>An MDS with two domains and an unrelated management.</summary>
        private static List<Management> CreateManagements()
        {
            return
            [
                new Management { Id = kSuperManagementId, Name = "mds" },
                new Management { Id = kFirstSubManagementId, Name = "domain-1", SuperManagerId = kSuperManagementId },
                new Management { Id = kSecondSubManagementId, Name = "domain-2", SuperManagerId = kSuperManagementId },
                new Management { Id = kOtherManagementId, Name = "guardicore" }
            ];
        }

        private static List<Device> CreateDevices()
        {
            List<Management> managements = CreateManagements();
            return
            [
                new Device { Id = kFirstSubGatewayId, Name = "gw-domain-1", Management = managements[1] },
                new Device { Id = kOtherGatewayId, Name = "gw-guardicore", Management = managements[3] }
            ];
        }

        [Test]
        public void ManagementsOf_WithoutRequestManagement_IsNotLimited()
        {
            Assert.Multiple(() =>
            {
                Assert.That(WfRequestManagementScope.ManagementsOf(null, CreateManagements()), Is.Null);
                Assert.That(WfRequestManagementScope.ManagementsOf(0, CreateManagements()), Is.Null);
                Assert.That(WfRequestManagementScope.IsWithin(null, kOtherManagementId, CreateManagements()), Is.True);
            });
        }

        [Test]
        public void ManagementsOf_SuperManagement_ContainsItsSubManagements()
        {
            Assert.That(WfRequestManagementScope.ManagementsOf(kSuperManagementId, CreateManagements()), Is.EquivalentTo(kSuperHierarchy));
        }

        /// <summary>
        /// A sub-management includes its super-management, where its objects are created with the setting Supermanager,
        /// but not its sibling sub-managements.
        /// </summary>
        [Test]
        public void ManagementsOf_SubManagement_ContainsItsSuperManagementButNoSibling()
        {
            Assert.Multiple(() =>
            {
                Assert.That(WfRequestManagementScope.ManagementsOf(kFirstSubManagementId, CreateManagements()), Is.EquivalentTo(kFirstSubWithSuper));
                Assert.That(WfRequestManagementScope.IsWithin(kFirstSubManagementId, kSecondSubManagementId, CreateManagements()), Is.False);
            });
        }

        [Test]
        public void ManagementsOf_ManagementWithoutHierarchy_ContainsOnlyItself()
        {
            Assert.Multiple(() =>
            {
                Assert.That(WfRequestManagementScope.ManagementsOf(kOtherManagementId, CreateManagements()), Is.EquivalentTo(kOtherOnly));
                Assert.That(WfRequestManagementScope.IsWithin(kOtherManagementId, kSuperManagementId, CreateManagements()), Is.False);
            });
        }

        [Test]
        public void ManagementsOf_UnknownManagement_ContainsOnlyItself()
        {
            Assert.That(WfRequestManagementScope.ManagementsOf(99, CreateManagements()), Is.EquivalentTo(kUnknownOnly));
        }

        /// <summary>
        /// A user who sees only the request management and the target decides the hierarchy from their records: the super-
        /// management of the request management, or a target whose super-management is the request management.
        /// </summary>
        [Test]
        public void IsWithin_DecidesFromTheRecordsOfRequestAndTarget()
        {
            List<Management> visible = [.. CreateManagements().Where(management => management.Id != kSuperManagementId)];

            Assert.Multiple(() =>
            {
                Assert.That(WfRequestManagementScope.IsWithin(kFirstSubManagementId, kSuperManagementId, visible), Is.True);
                Assert.That(WfRequestManagementScope.IsWithin(kSuperManagementId, kSecondSubManagementId, visible), Is.True);
                Assert.That(WfRequestManagementScope.IsWithin(kFirstSubManagementId, kOtherManagementId, visible), Is.False);
            });
        }

        [Test]
        public void IsWithin_UnknownRequestOrTargetManagement_CannotBeDecided()
        {
            List<Management> noManagements = [];

            Assert.Multiple(() =>
            {
                Assert.That(WfRequestManagementScope.IsWithin(kSuperManagementId, kOtherManagementId, noManagements), Is.Null);
                Assert.That(WfRequestManagementScope.IsWithin(kSuperManagementId, 99, CreateManagements()), Is.Null);
                Assert.That(WfRequestManagementScope.IsWithin(kSuperManagementId, kSuperManagementId, noManagements), Is.True);
            });
        }

        /// <summary>
        /// A UI user who may not read the managements cannot tell the hierarchy: the task is saved, and the provisioning
        /// checks it with the rights of the middleware.
        /// </summary>
        [Test]
        public async Task AddImplTask_HierarchyNotVisible_IsSaved()
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(messages);
            handler.Managements = [new Management { Id = 1000 }];
            handler.ActImplTask = CreateImplTask(kOtherGatewayId, kOtherManagementId);

            bool saved = await handler.AddImplTask();

            Assert.Multiple(() =>
            {
                Assert.That(saved, Is.True);
                Assert.That(messages, Is.Empty);
            });
        }

        [Test]
        public async Task AddImplTask_OnGatewayOfOtherManagement_IsNotSavedAndTellsTheUser()
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(messages);
            handler.ActImplTask = CreateImplTask(kOtherGatewayId, kOtherManagementId);

            bool saved = await handler.AddImplTask();

            Assert.Multiple(() =>
            {
                Assert.That(saved, Is.False);
                Assert.That(handler.ActReqTask.ImplementationTasks, Is.Empty);
                Assert.That(messages, Is.EqualTo(new List<string> { handler.userConfig.GetText("E8020") }));
            });
        }

        [Test]
        public async Task AddImplTask_OnGatewayOfSubManagement_IsSaved()
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(messages);
            handler.ActImplTask = CreateImplTask(kFirstSubGatewayId, kFirstSubManagementId);

            bool saved = await handler.AddImplTask();

            Assert.Multiple(() =>
            {
                Assert.That(saved, Is.True);
                Assert.That(handler.ActReqTask.ImplementationTasks, Has.Count.EqualTo(1));
                Assert.That(messages, Is.Empty);
            });
        }

        [Test]
        public async Task ChangeImplTask_MovedToGatewayOfOtherManagement_IsNotSaved()
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(messages);
            WfImplTask storedTask = CreateImplTask(kFirstSubGatewayId, kFirstSubManagementId);
            handler.ActReqTask.ImplementationTasks.Add(storedTask);
            handler.ActImplTask = CreateImplTask(kOtherGatewayId, kOtherManagementId);

            bool saved = await handler.ChangeImplTask();

            Assert.Multiple(() =>
            {
                Assert.That(saved, Is.False);
                Assert.That(handler.ActReqTask.ImplementationTasks.Single(), Is.SameAs(storedTask));
                Assert.That(messages, Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task AddImplTask_RequestTaskWithoutManagement_IsNotLimited()
        {
            List<string> messages = [];
            WfHandler handler = CreateHandler(messages);
            handler.ActReqTask.ManagementId = null;
            handler.ActImplTask = CreateImplTask(kOtherGatewayId, kOtherManagementId);

            bool saved = await handler.AddImplTask();

            Assert.Multiple(() =>
            {
                Assert.That(saved, Is.True);
                Assert.That(messages, Is.Empty);
            });
        }

        [Test]
        public void OutsideRequestManagementReason_NamesGatewayAndManagements()
        {
            WfReqTask reqTask = new() { ManagementId = kSuperManagementId };
            WfImplTask implTask = CreateImplTask(kOtherGatewayId, kOtherManagementId);

            string reason = WfHandler.OutsideRequestManagementReason(reqTask, implTask, kOtherManagementId);

            Assert.That(reason, Is.EqualTo($"its target gateway {kOtherGatewayId} of management {kOtherManagementId} lies outside " +
                $"management {kSuperManagementId} of the request task and its super- and sub-managements."));
        }

        /// <summary>
        /// Handler in the planning phase on an access task of the super-management, with gateways and managements loaded,
        /// recording the messages shown to the user.
        /// </summary>
        private static WfHandler CreateHandler(List<string> messages)
        {
            WfHandler handler = new(new SimulatedUserConfig(), new SimulatedApiConnection(), WorkflowPhases.planning, null,
                displayMessage: (_, _, text, _) => messages.Add(text))
            {
                Devices = CreateDevices(),
                Managements = CreateManagements(),
                ActReqTask = new WfReqTask { Id = 5, TaskType = WfTaskType.access.ToString(), StateId = kOpenStateId, ManagementId = kSuperManagementId }
            };
            FieldInfo field = typeof(WfHandler).GetField("stateMatrixDict", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingFieldException(nameof(WfHandler), "stateMatrixDict");
            ((StateMatrixDict)field.GetValue(handler)!).Matrices[WfTaskType.access.ToString()] = new StateMatrix { LowestInputState = 0, LowestEndState = 10 };
            return handler;
        }

        private static WfImplTask CreateImplTask(int gatewayId, int managementId)
        {
            return new WfImplTask
            {
                TaskType = WfTaskType.access.ToString(),
                StateId = kOpenStateId,
                TaskNumber = 1,
                Title = "Impl",
                DeviceId = gatewayId,
                ManagementId = managementId
            };
        }
    }
}
