using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Modelling;
using FWO.Data.Workflow;
using FWO.ExternalSystems.FirewallWrite;
using NUnit.Framework;
using System.Text.Json.Nodes;
using static FWO.Test.FirewallWriteTestSupport;

namespace FWO.Test
{
    /// <summary>
    /// Tests service group tasks on Check Point: new member services are created first, the group references its members
    /// by their service names, and vendors without service group calls fail before anything is sent.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class ServiceGroupStepPlannerTest
    {
        private const int kTcp = 6;
        private const int kEsp = 50;
        private const string kGroupName = "SG5001234-001";
        private static readonly List<FirewallWriteOperation> kCreateOperations =
            [FirewallWriteOperation.ServiceCreate, FirewallWriteOperation.ProtocolServiceCreate, FirewallWriteOperation.ServiceGroupCreate];
        private static readonly List<FirewallWriteOperation> kModifyOperations =
            [FirewallWriteOperation.ServiceCreate, FirewallWriteOperation.ServiceGroupAddMembers, FirewallWriteOperation.ServiceGroupRemoveMembers];

        private static string Value(FirewallWriteStep step, string placeholder) => step.Values[placeholder].Value;

        private static WfImplElement Member(WfImplElement service)
        {
            service.GroupName = kGroupName;
            return service;
        }

        private static WfImplElement Protocol(int protoId, RequestAction action = RequestAction.create) => Member(new WfImplElement
        {
            ProtoId = protoId,
            Field = ElemFieldType.service.ToString(),
            ImplAction = action.ToString()
        });

        private static List<FirewallWriteStep> Plan(WfImplTask task, int deviceTypeId = FirewallVendors.kCheckPointR8x,
            ModellingTypes.ModObjectType? groupType = null)
        {
            return ImplTaskStepPlanner.Plan(task, Context(deviceTypeId) with { GroupObjectType = groupType }, null);
        }

        private static void AssertKind(FirewallWriteErrorKind kind, TestDelegate action)
        {
            FirewallWriteException? exception = Assert.Throws<FirewallWriteException>(action);
            Assert.That(exception?.Error.Kind, Is.EqualTo(kind));
        }

        [Test]
        public void GroupCreate_CreatesAMemberSharedByTwoModelledServicesOnce()
        {
            WfImplTask task = Task(WfTaskType.group_create, Member(Service("tcp_22", kTcp, 22)), Member(Service("tcp_22", kTcp, 22)));

            List<FirewallWriteStep> steps = Plan(task);

            Assert.Multiple(() =>
            {
                Assert.That(steps.Count(step => step.Operation == FirewallWriteOperation.ServiceCreate), Is.EqualTo(1));
                Assert.That(Value(steps[^1], FirewallWritePlaceholders.Members), Is.EqualTo("[\"tcp_22\"]"));
            });
        }

        [Test]
        public void GroupCreate_CreatesNewMemberServicesFirst()
        {
            WfImplElement existing = Member(Service("ssh", kTcp, 22));
            existing.ServiceId = 4711;
            WfImplTask task = Task(WfTaskType.group_create, Member(Service(null, kTcp, 8080)), Protocol(kEsp), existing,
                Member(Service("old", kTcp, 21, action: RequestAction.delete)));

            List<FirewallWriteStep> steps = Plan(task);
            FirewallWriteStep group = steps[^1];

            using (Assert.EnterMultipleScope())
            {
                Assert.That(steps.Select(step => step.Operation), Is.EqualTo(kCreateOperations));
                Assert.That(steps[0].TargetName, Is.EqualTo("tcp_8080"));
                Assert.That(steps[1].TargetName, Is.EqualTo("esp_all"));
                Assert.That(group.TargetName, Is.EqualTo(kGroupName));
                Assert.That(Value(group, FirewallWritePlaceholders.Members), Is.EqualTo("[\"tcp_8080\",\"esp_all\",\"ssh\"]"));
                Assert.That(Value(group, FirewallWritePlaceholders.Comment), Is.EqualTo("comment"));
            }
        }

        [Test]
        public void GroupModify_AddsAndRemovesMembers()
        {
            WfImplTask task = Task(WfTaskType.group_modify, Member(Service(null, kTcp, 443)),
                Member(Service("tcp_80", kTcp, 80, action: RequestAction.delete)), Member(Service("tcp_22", kTcp, 22, action: RequestAction.unchanged)));

            List<FirewallWriteStep> steps = Plan(task);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(steps.Select(step => step.Operation), Is.EqualTo(kModifyOperations));
                Assert.That(Value(steps[1], FirewallWritePlaceholders.MembersToAdd), Is.EqualTo("[\"tcp_443\"]"));
                Assert.That(Value(steps[1], FirewallWritePlaceholders.MemberName), Is.EqualTo("tcp_443"));
                Assert.That(Value(steps[2], FirewallWritePlaceholders.MembersToRemove), Is.EqualTo("[\"tcp_80\"]"));
                Assert.That(steps[2].MembersToRemove, Is.EqualTo(new List<string> { "tcp_80" }));
            }
        }

        [Test]
        public void GroupModify_WithoutChangesPlansNothing()
        {
            WfImplTask task = Task(WfTaskType.group_modify, Member(Service("tcp_22", kTcp, 22, action: RequestAction.unchanged)));
            Assert.That(Plan(task), Is.Empty);
        }

        [Test]
        public void ServiceGroup_RendersTheShippedCheckPointCalls()
        {
            List<FirewallWriteStep> steps = Plan(Task(WfTaskType.group_create, Member(Service(null, kTcp, 8080)), Member(Service(null, kTcp, 8443))));
            FirewallWriteDefault shipped = FirewallWriteDefaults.Get(FirewallVendors.kCheckPointR8x, FirewallWriteOperation.ServiceGroupCreate)!;
            RenderedFirewallRequest request = FirewallTemplateRenderer.Render(steps[^1], shipped.Endpoint, shipped.Template);
            JsonNode body = JsonNode.Parse(request.Body!)!;

            using (Assert.EnterMultipleScope())
            {
                Assert.That(request.Path, Is.EqualTo("add-service-group"));
                Assert.That(body["name"]!.GetValue<string>(), Is.EqualTo(kGroupName));
                Assert.That(body["members"]!.AsArray().Select(member => member!.GetValue<string>()), Is.EqualTo(new List<string> { "tcp_8080", "tcp_8443" }));
                Assert.That(Value(steps[^1], FirewallWritePlaceholders.MemberName), Is.Empty);
                Assert.That(steps[^1].Values[FirewallWritePlaceholders.MemberName].MissingReason, Is.Not.Null);
            }
        }

        [Test]
        public void ServiceGroupType_WithoutServiceElementsIsAServiceGroup()
        {
            WfImplTask withNetwork = Task(WfTaskType.group_create, Network("h1", "10.0.0.1"));
            WfImplTask withoutMembers = Task(WfTaskType.group_create);

            using (Assert.EnterMultipleScope())
            {
                AssertKind(FirewallWriteErrorKind.InvalidTaskData, () => Plan(withNetwork, groupType: ModellingTypes.ModObjectType.ServiceGroup));
                AssertKind(FirewallWriteErrorKind.InvalidTaskData, () => Plan(withoutMembers, groupType: ModellingTypes.ModObjectType.ServiceGroup));
            }
        }

        [Test]
        public void VendorWithoutServiceGroupCalls_HasNoShippedDefault()
        {
            List<FirewallWriteStep> steps = Plan(Task(WfTaskType.group_create, Member(Service("tcp_80", kTcp, 80, action: RequestAction.unchanged))),
                FirewallVendors.kFortiOsGateway);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(steps.Single().Operation, Is.EqualTo(FirewallWriteOperation.ServiceGroupCreate));
                Assert.That(FirewallWriteDefaults.Get(FirewallVendors.kFortiOsGateway, FirewallWriteOperation.ServiceGroupCreate), Is.Null);
            }
        }
    }
}
