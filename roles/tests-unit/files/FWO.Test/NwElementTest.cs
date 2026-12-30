using FWO.Data;
using FWO.Data.Workflow;
using NetTools;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class NwElementTest
    {
        [Test]
        public void NwObjectElement_CtorWithCidrString_SetsCidrAndTaskId()
        {
            NwObjectElement element = new("10.0.0.0/24", 12);

            Assert.That(element.TaskId, Is.EqualTo(12));
            Assert.That(element.Cidr.Valid, Is.True);
            Assert.That(element.Cidr.CidrString, Is.EqualTo("10.0.0.0/24"));
        }

        [Test]
        public void NwObjectElement_CtorWithCidrRange_SetsCidrAndCidrEnd()
        {
            NwObjectElement element = new("10.0.0.0/32-10.0.0.255/32", 12);

            Assert.That(element.TaskId, Is.EqualTo(12));
            Assert.That(element.Cidr.CidrString, Is.EqualTo("10.0.0.0/32"));
            Assert.That(element.CidrEnd.CidrString, Is.EqualTo("10.0.0.255/32"));
        }

        [Test]
        public void NwObjectElement_IpStringSetterWithCidrRange_SetsCidrAndCidrEnd()
        {
            NwObjectElement element = new()
            {
                IpString = "10.0.0.0/32-10.0.0.255/32"
            };

            Assert.That(element.Cidr.CidrString, Is.EqualTo("10.0.0.0/32"));
            Assert.That(element.CidrEnd.CidrString, Is.EqualTo("10.0.0.255/32"));
        }

        [Test]
        public void NwObjectElement_CtorWithIpRange_SetsCidrAndCidrEnd()
        {
            IPAddressRange range = new(System.Net.IPAddress.Parse("10.0.0.1"), System.Net.IPAddress.Parse("10.0.0.2"));

            NwObjectElement element = new(range, 5);

            Assert.That(element.TaskId, Is.EqualTo(5));
            Assert.That(element.Cidr.CidrString, Is.EqualTo("10.0.0.1/32"));
            Assert.That(element.CidrEnd.CidrString, Is.EqualTo("10.0.0.2/32"));
        }

        [Test]
        public void NwObjectElement_ToReqElement_CopiesFields()
        {
            NwObjectElement element = new()
            {
                ElemId = 1,
                TaskId = 2,
                Cidr = new Cidr("10.0.0.1/32"),
                CidrEnd = new Cidr("10.0.0.2/32"),
                NetworkId = 3,
                FlowNetworkObjectId = 13,
                FlowNetworkGroupId = 14,
                ObjectTaskId = 15,
                GroupName = "grp",
                RequestAction = "create",
                Name = "obj"
            };

            WfReqElement reqElement = element.ToReqElement(ElemFieldType.source);

            Assert.That(reqElement.Id, Is.EqualTo(1));
            Assert.That(reqElement.TaskId, Is.EqualTo(2));
            Assert.That(reqElement.Field, Is.EqualTo(ElemFieldType.source.ToString()));
            Assert.That(reqElement.Cidr?.CidrString, Is.EqualTo("10.0.0.1/32"));
            Assert.That(reqElement.CidrEnd?.CidrString, Is.EqualTo("10.0.0.2/32"));
            Assert.That(reqElement.NetworkId, Is.EqualTo(3));
            Assert.That(reqElement.FlowNetworkObjectId, Is.EqualTo(13));
            Assert.That(reqElement.FlowNetworkGroupId, Is.EqualTo(14));
            Assert.That(reqElement.ObjectTaskId, Is.EqualTo(15));
            Assert.That(reqElement.GroupName, Is.EqualTo("grp"));
            Assert.That(reqElement.RequestAction, Is.EqualTo("create"));
            Assert.That(reqElement.Name, Is.EqualTo("obj"));
        }

        [Test]
        public void NwObjectElement_ToImplElement_CopiesFields()
        {
            NwObjectElement element = new()
            {
                ElemId = 1,
                TaskId = 2,
                Cidr = new Cidr("10.0.0.1/32"),
                CidrEnd = new Cidr("10.0.0.2/32"),
                NetworkId = 3,
                FlowNetworkObjectId = 13,
                FlowNetworkGroupId = 14,
                GroupName = "grp",
                Name = "obj"
            };

            WfImplElement implElement = element.ToImplElement(ElemFieldType.destination);

            Assert.That(implElement.Id, Is.EqualTo(1));
            Assert.That(implElement.ImplTaskId, Is.EqualTo(2));
            Assert.That(implElement.Field, Is.EqualTo(ElemFieldType.destination.ToString()));
            Assert.That(implElement.Cidr?.CidrString, Is.EqualTo("10.0.0.1/32"));
            Assert.That(implElement.CidrEnd?.CidrString, Is.EqualTo("10.0.0.2/32"));
            Assert.That(implElement.NetworkId, Is.EqualTo(3));
            Assert.That(implElement.FlowNetworkObjectId, Is.Null);
            Assert.That(implElement.FlowNetworkGroupId, Is.Null);
            Assert.That(implElement.GroupName, Is.EqualTo("grp"));
            Assert.That(implElement.Name, Is.EqualTo("obj"));
        }

        [Test]
        public void NwServiceElement_ToReqElement_CopiesFields()
        {
            NwServiceElement element = new()
            {
                ElemId = 1,
                TaskId = 2,
                Port = 80,
                PortEnd = 81,
                ProtoId = 6,
                ServiceId = 7,
                FlowServiceObjectId = 17,
                FlowServiceGroupId = 18,
                ObjectTaskId = 19,
                Name = "svc",
                GroupName = "grp",
                RequestAction = "delete"
            };

            WfReqElement reqElement = element.ToReqElement();

            Assert.That(reqElement.Id, Is.EqualTo(1));
            Assert.That(reqElement.TaskId, Is.EqualTo(2));
            Assert.That(reqElement.Field, Is.EqualTo(ElemFieldType.service.ToString()));
            Assert.That(reqElement.Port, Is.EqualTo(80));
            Assert.That(reqElement.PortEnd, Is.EqualTo(81));
            Assert.That(reqElement.ProtoId, Is.EqualTo(6));
            Assert.That(reqElement.ServiceId, Is.EqualTo(7));
            Assert.That(reqElement.FlowServiceObjectId, Is.EqualTo(17));
            Assert.That(reqElement.FlowServiceGroupId, Is.EqualTo(18));
            Assert.That(reqElement.ObjectTaskId, Is.EqualTo(19));
            Assert.That(reqElement.Name, Is.EqualTo("svc"));
            Assert.That(reqElement.GroupName, Is.EqualTo("grp"));
            Assert.That(reqElement.RequestAction, Is.EqualTo("delete"));
        }

        [Test]
        public void WfReqTask_GetServiceElements_PreservesMissingAndExplicitProtocolZero()
        {
            WfReqTask task = new()
            {
                Elements =
                [
                    new() { Id = 1, Field = ElemFieldType.service.ToString(), ProtoId = null },
                    new() { Id = 2, Field = ElemFieldType.service.ToString(), ProtoId = 0 }
                ]
            };

            List<NwServiceElement> services = task.GetServiceElements();

            Assert.Multiple(() =>
            {
                Assert.That(services[0].ProtoId, Is.EqualTo(0));
                Assert.That(services[0].HasProtocol, Is.False);
                Assert.That(services[1].ProtoId, Is.EqualTo(0));
                Assert.That(services[1].HasProtocol, Is.True);
            });
        }

        [Test]
        public void WfReqTask_GetElements_UsesTaskIdAsObjectReferenceForObjectTasks()
        {
            WfReqTask task = new()
            {
                Id = 42,
                TaskType = WfTaskType.group_create.ToString(),
                Elements =
                [
                    new() { Field = ElemFieldType.source.ToString(), Name = "member" },
                    new() { Field = ElemFieldType.service.ToString(), Name = "service" }
                ]
            };

            Assert.Multiple(() =>
            {
                Assert.That(task.GetNwObjectElements(ElemFieldType.source).Single().ObjectTaskId, Is.EqualTo(42));
                Assert.That(task.GetServiceElements().Single().ObjectTaskId, Is.EqualTo(42));
            });
        }

        [Test]
        public void NwServiceElement_ToReqElement_KeepsProtocolNullWhenMissing()
        {
            NwServiceElement element = new()
            {
                ElemId = 1,
                TaskId = 2,
                ProtoId = 0,
                HasProtocol = false
            };

            WfReqElement reqElement = element.ToReqElement();

            Assert.That(reqElement.ProtoId, Is.Null);
        }

        [Test]
        public void NwServiceElement_ToImplElement_CopiesFields()
        {
            NwServiceElement element = new()
            {
                ElemId = 1,
                TaskId = 2,
                Port = 80,
                PortEnd = 81,
                ProtoId = 6,
                ServiceId = 7,
                FlowServiceObjectId = 17,
                FlowServiceGroupId = 18,
                Name = "svc",
                GroupName = "grp"
            };

            WfImplElement implElement = element.ToImplElement();

            Assert.That(implElement.Id, Is.EqualTo(1));
            Assert.That(implElement.ImplTaskId, Is.EqualTo(2));
            Assert.That(implElement.Field, Is.EqualTo(ElemFieldType.service.ToString()));
            Assert.That(implElement.Port, Is.EqualTo(80));
            Assert.That(implElement.PortEnd, Is.EqualTo(81));
            Assert.That(implElement.ProtoId, Is.EqualTo(6));
            Assert.That(implElement.ServiceId, Is.EqualTo(7));
            Assert.That(implElement.FlowServiceObjectId, Is.Null);
            Assert.That(implElement.FlowServiceGroupId, Is.Null);
            Assert.That(implElement.Name, Is.EqualTo("svc"));
            Assert.That(implElement.GroupName, Is.EqualTo("grp"));
        }

        [Test]
        public void NwRuleElement_ToReqElement_CopiesFields()
        {
            NwRuleElement element = new()
            {
                ElemId = 1,
                TaskId = 2,
                RuleUid = "uid",
                Name = "rule"
            };

            WfReqElement reqElement = element.ToReqElement();

            Assert.That(reqElement.Id, Is.EqualTo(1));
            Assert.That(reqElement.TaskId, Is.EqualTo(2));
            Assert.That(reqElement.Field, Is.EqualTo(ElemFieldType.rule.ToString()));
            Assert.That(reqElement.RuleUid, Is.EqualTo("uid"));
            Assert.That(reqElement.Name, Is.EqualTo("rule"));
        }

        [Test]
        public void NwRuleElement_ToImplElement_CopiesFields()
        {
            NwRuleElement element = new()
            {
                ElemId = 1,
                TaskId = 2,
                RuleUid = "uid",
                Name = "rule"
            };

            WfImplElement implElement = element.ToImplElement();

            Assert.That(implElement.Id, Is.EqualTo(1));
            Assert.That(implElement.ImplTaskId, Is.EqualTo(2));
            Assert.That(implElement.Field, Is.EqualTo(ElemFieldType.rule.ToString()));
            Assert.That(implElement.RuleUid, Is.EqualTo("uid"));
            Assert.That(implElement.Name, Is.EqualTo("rule"));
        }

        [Test]
        public void WfImplTask_GetElements_KeepTheObjectTaskReference()
        {
            WfImplTask task = new()
            {
                Id = 9,
                ImplElements =
                [
                    new()
                    {
                        Id = 1, ImplTaskId = 9, Field = ElemFieldType.source.ToString(), Cidr = new Cidr("10.0.0.1"),
                        NetworkId = 5, ObjectTaskId = 42, Name = "host", GroupName = null
                    },
                    new()
                    {
                        Id = 2, ImplTaskId = 9, Field = ElemFieldType.service.ToString(), Port = 443, PortEnd = 444, ProtoId = 6,
                        ServiceId = 7, ObjectTaskId = 43, Name = "https", GroupName = "grp"
                    }
                ]
            };

            NwObjectElement network = task.GetNwObjectElements(ElemFieldType.source).Single();
            NwServiceElement service = task.GetServiceElements().Single();

            Assert.Multiple(() =>
            {
                Assert.That(task.GetNwObjectElements(ElemFieldType.destination), Is.Empty);
                Assert.That(network.ElemId, Is.EqualTo(1));
                Assert.That(network.TaskId, Is.EqualTo(9));
                Assert.That(network.NetworkId, Is.EqualTo(5));
                Assert.That(network.ObjectTaskId, Is.EqualTo(42));
                Assert.That(network.Name, Is.EqualTo("host"));
                Assert.That(network.GroupName, Is.EqualTo(""));
                Assert.That(network.IpString, Is.EqualTo("10.0.0.1/32"));
                Assert.That(service.ElemId, Is.EqualTo(2));
                Assert.That(service.TaskId, Is.EqualTo(9));
                Assert.That(service.Port, Is.EqualTo(443));
                Assert.That(service.PortEnd, Is.EqualTo(444));
                Assert.That(service.ProtoId, Is.EqualTo(6));
                Assert.That(service.HasProtocol, Is.True);
                Assert.That(service.ServiceId, Is.EqualTo(7));
                Assert.That(service.ObjectTaskId, Is.EqualTo(43));
                Assert.That(service.GroupName, Is.EqualTo("grp"));
            });
        }

        [Test]
        public void NwObjectElement_FromReqElement_PrefersTheParsedAddressesToTheAddressTexts()
        {
            WfReqElement parsed = new()
            {
                Id = 1,
                TaskId = 2,
                Field = ElemFieldType.destination.ToString(),
                Cidr = new Cidr("10.0.0.1"),
                CidrEnd = new Cidr("10.0.0.9"),
                IpString = "192.168.0.1",
                FlowNetworkObjectId = 3,
                FlowNetworkGroupId = 4,
                RequestAction = RequestAction.delete.ToString()
            };
            WfReqElement texts = new() { Cidr = new Cidr(), CidrEnd = null, IpString = "10.1.0.1", IpEnd = "10.1.0.5" };
            WfReqElement startOnly = new() { Cidr = new Cidr("10.2.0.1"), CidrEnd = null };
            WfReqElement none = new() { Cidr = null, IpString = " ", IpEnd = null };

            NwObjectElement fromParsed = NwObjectElement.FromReqElement(parsed);
            NwObjectElement fromTexts = NwObjectElement.FromReqElement(texts);
            NwObjectElement fromStartOnly = NwObjectElement.FromReqElement(startOnly);
            NwObjectElement fromNone = NwObjectElement.FromReqElement(none);

            Assert.Multiple(() =>
            {
                Assert.That(fromParsed.IpString, Is.EqualTo("10.0.0.1/32"));
                Assert.That(fromParsed.IpEndString, Is.EqualTo("10.0.0.9/32"));
                Assert.That(fromParsed.FlowNetworkObjectId, Is.EqualTo(3));
                Assert.That(fromParsed.FlowNetworkGroupId, Is.EqualTo(4));
                Assert.That(fromParsed.RequestAction, Is.EqualTo(RequestAction.delete.ToString()));
                Assert.That(fromTexts.IpString, Is.EqualTo("10.1.0.1/32"));
                Assert.That(fromTexts.IpEndString, Is.EqualTo("10.1.0.5/32"));
                Assert.That(fromStartOnly.Cidr.Valid, Is.True);
                Assert.That(fromStartOnly.CidrEnd.Valid, Is.False);
                Assert.That(fromNone.Cidr.Valid, Is.False);
            });
        }

        [Test]
        public void NwElements_FromImplElement_KeepTheDefaultRequestAction()
        {
            WfImplElement element = new() { Id = 1, ImplTaskId = 2, ImplAction = RequestAction.delete.ToString() };

            Assert.Multiple(() =>
            {
                Assert.That(NwObjectElement.FromImplElement(element).RequestAction, Is.EqualTo(RequestAction.create.ToString()));
                Assert.That(NwServiceElement.FromImplElement(element).RequestAction, Is.EqualTo(RequestAction.create.ToString()));
                Assert.That(NwServiceElement.FromImplElement(element).HasProtocol, Is.False);
            });
        }
    }
}
