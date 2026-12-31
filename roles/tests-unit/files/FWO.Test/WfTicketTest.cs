using FWO.Data;
using FWO.Data.Workflow;
using NUnit.Framework;
using System.Text.Json;

namespace FWO.Test
{
    [TestFixture]
    internal class WfTicketTest
    {
        private const int kRequestingOwnerId = 7;
        private static readonly List<long> kNoTicketIds = [];
        private static readonly List<int> kRequestingOwnerIds = [kRequestingOwnerId];

        [Test]
        public void HighestTaskNumber_ReturnsMax()
        {
            WfTicket ticket = new();
            ticket.Tasks.Add(new WfReqTask { TaskNumber = 1 });
            ticket.Tasks.Add(new WfReqTask { TaskNumber = 7 });
            ticket.Tasks.Add(new WfReqTask { TaskNumber = 3 });

            int highest = ticket.HighestTaskNumber();

            Assert.That(highest, Is.EqualTo(7));
        }

        [Test]
        public void NumberImplTasks_ReturnsSum()
        {
            WfTicket ticket = new();
            WfReqTask first = new();
            first.ImplementationTasks.Add(new WfImplTask());
            first.ImplementationTasks.Add(new WfImplTask());
            WfReqTask second = new();
            second.ImplementationTasks.Add(new WfImplTask());
            ticket.Tasks.Add(first);
            ticket.Tasks.Add(second);

            int count = ticket.NumberImplTasks();

            Assert.That(count, Is.EqualTo(3));
        }

        [Test]
        public void UpdateIpStringsFromCidrInTaskElements_SetsIpStrings()
        {
            WfTicket ticket = new();
            WfReqTask reqTask = new();
            WfReqElement element = new()
            {
                Cidr = new Cidr("10.0.0.1/32"),
                CidrEnd = new Cidr("10.0.0.2/32")
            };
            reqTask.Elements.Add(element);
            ticket.Tasks.Add(reqTask);

            ticket.UpdateIpStringsFromCidrInTaskElements();

            Assert.That(element.IpString, Is.EqualTo("10.0.0.1"));
            Assert.That(element.IpEnd, Is.EqualTo("10.0.0.2"));
        }

        [Test]
        public void UpdateCidrsInTaskElements_SetsCidrsForReqAndImpl()
        {
            WfTicket ticket = new();
            WfReqTask reqTask = new();
            WfReqElement reqElem = new()
            {
                IpString = "10.0.0.1/32",
                IpEnd = "10.0.0.2/32"
            };
            reqTask.Elements.Add(reqElem);
            WfImplTask implTask = new();
            WfImplElement implElem = new()
            {
                IpString = "10.0.1.1/32",
                IpEnd = "10.0.1.2/32"
            };
            implTask.ImplElements.Add(implElem);
            reqTask.ImplementationTasks.Add(implTask);
            ticket.Tasks.Add(reqTask);

            ticket.UpdateCidrsInTaskElements();

            Assert.That(reqElem.Cidr?.Valid, Is.True);
            Assert.That(reqElem.Cidr?.CidrString, Is.EqualTo("10.0.0.1/32"));
            Assert.That(reqElem.CidrEnd?.CidrString, Is.EqualTo("10.0.0.2/32"));
            Assert.That(implElem.Cidr?.CidrString, Is.EqualTo("10.0.1.1/32"));
            Assert.That(implElem.CidrEnd?.CidrString, Is.EqualTo("10.0.1.2/32"));
        }

        [Test]
        public void IsEditableForOwner_ReturnsTrue_WhenTicketIdMatches()
        {
            WfTicket ticket = new() { Id = 5 };

            bool editable = ticket.IsEditableForOwner([5], [1], 99);

            Assert.That(editable, Is.True);
        }

        [Test]
        public void IsEditableForOwner_ReturnsTrue_WhenOwnerMatches()
        {
            WfTicket ticket = new();
            ticket.Tasks.Add(new WfReqTask
            {
                Owners = [new FwoOwnerDataHelper { Owner = new FwoOwner { Id = 7 } }]
            });

            bool editable = ticket.IsEditableForOwner([], [7], 99);

            Assert.That(editable, Is.True);
        }

        [Test]
        public void IsEditableForOwner_ReturnsTrue_WhenRequesterMatches()
        {
            WfTicket ticket = new() { Requester = new UiUser { DbId = 42 } };

            bool editable = ticket.IsEditableForOwner([], [], 42);

            Assert.That(editable, Is.True);
        }

        [Test]
        public void IsEditableForOwner_ReturnsFalse_WhenNoMatch()
        {
            WfTicket ticket = new() { Id = 5, Requester = new UiUser { DbId = 42 } };

            bool editable = ticket.IsEditableForOwner([1], [2], 99);

            Assert.That(editable, Is.False);
        }

        [Test]
        public void IsVisibleForOwner_ReturnsTrue_WhenReqOwnerInAdditionalInfo()
        {
            WfTicket ticket = new();
            WfReqTask reqTask = new();
            reqTask.AdditionalInfo = JsonSerializer.Serialize(new Dictionary<string, string>
            {
                { AdditionalInfoKeys.ReqOwner, "7" }
            });
            ticket.Tasks.Add(reqTask);

            bool visible = ticket.IsVisibleForOwner([], [7], 99);

            Assert.That(visible, Is.True);
        }

        [TestCase(false, false)]
        [TestCase(true, true)]
        public void IsEditableForOwner_IncludesRequestingOwnerOnlyWhenAsked(bool includeRequestingOwner, bool expected)
        {
            WfTicket ticket = new();
            WfReqTask reqTask = new();
            reqTask.SetAddInfo(AdditionalInfoKeys.ReqOwner, kRequestingOwnerId.ToString());
            ticket.Tasks.Add(reqTask);

            bool editable = ticket.IsEditableForOwner(kNoTicketIds, kRequestingOwnerIds, 99, includeRequestingOwner);

            Assert.That(editable, Is.EqualTo(expected));
        }

        [Test]
        public void GetAdditionalInfoValue_ReturnsEmptyForMalformedJson()
        {
            WfTicketBase ticket = new() { AdditionalInfo = "{malformed" };

            string value = ticket.GetAdditionalInfoValue(AdditionalInfoKeys.RequestorName);

            Assert.That(value, Is.Empty);
        }

        [Test]
        public void Sanitize_RemovesInvalidCharacters_AndReturnsTrue()
        {
            WfTicketBase ticket = new()
            {
                Title = "Bad!",
                RequesterDn = "cn=bad!,ou=users,dc=example,dc=com",
                RequesterGroup = "cn=grp!,ou=groups,dc=example,dc=com",
                Reason = "why!",
                ExternalTicketId = "ext!"
            };
            ticket.AssignedGroup = "cn=grp!,ou=groups,dc=example,dc=com";
            ticket.SetOptComment("note!");

            bool shortened = ticket.Sanitize();

            Assert.That(shortened, Is.True);
            Assert.That(ticket.Title, Is.EqualTo("Bad"));
            Assert.That(ticket.RequesterDn, Is.EqualTo("cn=bad,ou=users,dc=example,dc=com"));
            Assert.That(ticket.RequesterGroup, Is.EqualTo("cn=grp,ou=groups,dc=example,dc=com"));
            Assert.That(ticket.Reason, Is.EqualTo("why"));
            Assert.That(ticket.ExternalTicketId, Is.EqualTo("ext"));
            Assert.That(ticket.AssignedGroup, Is.EqualTo("cn=grp,ou=groups,dc=example,dc=com"));
            Assert.That(ticket.OptComment(), Is.EqualTo("note"));
        }

        [Test]
        public void CopyConstructor_CopiesWfTicketBaseFields()
        {
            WfTicketBase original = new()
            {
                Id = 10,
                Title = "title",
                CreationDate = new DateTime(2024, 1, 2),
                CompletionDate = new DateTime(2024, 2, 3),
                Requester = new UiUser { DbId = 7, Name = "user" },
                RequesterDn = "cn=user,dc=example,dc=com",
                RequesterGroup = "cn=grp,dc=example,dc=com",
                TenantId = 2,
                Reason = "reason",
                ExternalTicketId = "ext",
                ExternalTicketSource = 3,
                Deadline = new DateTime(2024, 4, 5),
                Priority = 4,
                Locked = true
            };
            original.AssignedGroup = "cn=grp,dc=example,dc=com";
            original.SetOptComment("comment");

            WfTicketBase copy = new(original);

            Assert.That(copy.Id, Is.EqualTo(original.Id));
            Assert.That(copy.Title, Is.EqualTo(original.Title));
            Assert.That(copy.CreationDate, Is.EqualTo(original.CreationDate));
            Assert.That(copy.CompletionDate, Is.EqualTo(original.CompletionDate));
            Assert.That(copy.Requester, Is.EqualTo(original.Requester));
            Assert.That(copy.RequesterDn, Is.EqualTo(original.RequesterDn));
            Assert.That(copy.RequesterGroup, Is.EqualTo(original.RequesterGroup));
            Assert.That(copy.TenantId, Is.EqualTo(original.TenantId));
            Assert.That(copy.Reason, Is.EqualTo(original.Reason));
            Assert.That(copy.ExternalTicketId, Is.EqualTo(original.ExternalTicketId));
            Assert.That(copy.ExternalTicketSource, Is.EqualTo(original.ExternalTicketSource));
            Assert.That(copy.Deadline, Is.EqualTo(original.Deadline));
            Assert.That(copy.Priority, Is.EqualTo(original.Priority));
            Assert.That(copy.Locked, Is.EqualTo(original.Locked));
            Assert.That(copy.AssignedGroup, Is.EqualTo(original.AssignedGroup));
            Assert.That(copy.OptComment(), Is.EqualTo(original.OptComment()));
        }

        [Test]
        public void CopyConstructor_CopiesWfTicketFields()
        {
            WfTicket original = new()
            {
                Id = 5,
                Title = "title"
            };
            original.Tasks.Add(new WfReqTask { Id = 1 });
            original.Comments.Add(new WfCommentDataHelper(new WfComment { Id = 2 }));

            WfTicket copy = new(original);

            Assert.That(copy.Id, Is.EqualTo(original.Id));
            Assert.That(copy.Title, Is.EqualTo(original.Title));
            Assert.That(copy.Tasks, Is.EqualTo(original.Tasks));
            Assert.That(copy.Comments, Is.EqualTo(original.Comments));
        }

        [Test]
        public void RequesterDisplayName_ShowsNameAndIdOfTheDeliveredRequestor()
        {
            WfTicket ticket = new()
            {
                Requester = new UiUser { Name = "api-user" },
                AdditionalInfo = "{\"requestorName\":\"Jane Doe\",\"requestorId\":\"jd42\"}"
            };

            Assert.That(ticket.RequesterDisplayName, Is.EqualTo("Jane Doe (jd42)"));
        }

        [Test]
        public void RequesterDisplayName_ShowsTheDeliveredRequestorIdAlone()
        {
            WfTicket ticket = new()
            {
                Requester = new UiUser { Name = "api-user" },
                AdditionalInfo = "{\"requestorId\":\"jd42\"}"
            };

            Assert.That(ticket.RequesterDisplayName, Is.EqualTo("jd42"));
        }

        [Test]
        public void RequesterDisplayName_FallsBackToTheRequestorOfATask()
        {
            WfReqTask task = new();
            task.SetAddInfo(AdditionalInfoKeys.RequestorName, "Jane Doe");
            WfTicket ticket = new() { Requester = new UiUser { Name = "api-user" }, Tasks = [task] };

            Assert.That(ticket.RequesterDisplayName, Is.EqualTo("Jane Doe"));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("not json")]
        [TestCase("{\"requestorName\":\" \"}")]
        public void RequesterDisplayName_FallsBackToTheInternalRequester(string? additionalInfo)
        {
            WfTicket ticket = new() { Requester = new UiUser { Name = "alice" }, AdditionalInfo = additionalInfo };

            Assert.That(ticket.RequesterDisplayName, Is.EqualTo("alice"));
        }

        [Test]
        public void RequesterDisplayName_IsEmptyWithoutAnyRequester()
        {
            Assert.That(new WfTicket().RequesterDisplayName, Is.Empty);
        }

        /// <summary>
        /// A requestor that names someone else than the user who created the ticket through the API is followed by
        /// that user, so the free-text name cannot pass for the creator towards approvers.
        /// </summary>
        [Test]
        public void RequesterDisplayName_AppendsTheActualRequesterWhenTheRequestorNamesSomeoneElse()
        {
            WfTicket ticket = new()
            {
                Requester = new UiUser { Name = "mallory" },
                AdditionalInfo = "{\"requestorName\":\"Chief Officer\",\"requestorId\":\"ciso\",\"actualRequester\":\"uid=mallory,dc=fworch,dc=internal\"}"
            };

            Assert.That(ticket.RequesterDisplayName, Is.EqualTo("Chief Officer (ciso) [mallory]"));
        }

        /// <summary>
        /// A requestor whose name and id contradict each other is not taken as the creator just because one of them
        /// matches: the other one would still be displayed as the creator's, so the creator follows in brackets.
        /// </summary>
        [TestCase("{\"requestorName\":\"Chief Officer\",\"requestorId\":\"mallory\",\"actualRequester\":\"uid=mallory\"}", "Chief Officer (mallory) [mallory]")]
        [TestCase("{\"requestorName\":\"mallory\",\"requestorId\":\"ciso\",\"actualRequester\":\"uid=mallory\"}", "mallory (ciso) [mallory]")]
        [TestCase("{\"requestorName\":\"uid=mallory\",\"requestorId\":\"ciso\",\"actualRequester\":\"uid=mallory\"}", "uid=mallory (ciso) [mallory]")]
        [TestCase("{\"requestorName\":\"Mallory Example\",\"requestorId\":\"MALLORY\",\"actualRequester\":\"uid=mallory\"}", "Mallory Example (MALLORY) [mallory]")]
        public void RequesterDisplayName_AppendsTheActualRequesterWhenOnlyOneRequestorFieldNamesIt(string additionalInfo, string expected)
        {
            WfTicket ticket = new() { Requester = new UiUser { Name = "mallory" }, AdditionalInfo = additionalInfo };

            Assert.That(ticket.RequesterDisplayName, Is.EqualTo(expected));
        }

        [Test]
        public void RequesterDisplayName_AppendsTheActualRequesterWhenTheTaskRequestorIdNamesSomeoneElse()
        {
            WfReqTask task = new();
            task.SetAddInfo(AdditionalInfoKeys.RequestorId, "ciso");
            WfTicket ticket = new()
            {
                Requester = new UiUser { Name = "mallory" },
                AdditionalInfo = "{\"requestorName\":\"mallory\",\"actualRequester\":\"uid=mallory\"}",
                Tasks = [task]
            };

            Assert.That(ticket.RequesterDisplayName, Is.EqualTo("mallory (ciso) [mallory]"));
        }

        [Test]
        public void RequesterDisplayName_AppendsTheStoredActualRequesterWhenTheRequesterIsNotLoaded()
        {
            WfTicket ticket = new() { AdditionalInfo = "{\"requestorName\":\"Chief Officer\",\"actualRequester\":\"uid=mallory\"}" };

            Assert.That(ticket.RequesterDisplayName, Is.EqualTo("Chief Officer [uid=mallory]"));
        }

        [TestCase("{\"requestorName\":\"uid=alice\",\"requestorId\":\" ALICE \",\"actualRequester\":\"uid=alice\"}", "uid=alice ( ALICE )")]
        [TestCase("{\"requestorName\":\"uid=alice\",\"actualRequester\":\"uid=alice\"}", "uid=alice")]
        [TestCase("{\"requestorId\":\"alice\",\"actualRequester\":\"uid=alice\"}", "alice")]
        [TestCase("{\"requestorName\":\"Alice Example\",\"requestorId\":\"a1\"}", "Alice Example (a1)")]
        [TestCase("{\"requestorName\":\"Alice Example\",\"actualRequester\":\" \"}", "Alice Example")]
        public void RequesterDisplayName_KeepsTheRequestorWhenItNamesTheActualRequesterOrNoneIsStored(string additionalInfo, string expected)
        {
            WfTicket ticket = new() { Requester = new UiUser { Name = "alice" }, AdditionalInfo = additionalInfo };

            Assert.That(ticket.RequesterDisplayName, Is.EqualTo(expected));
        }

        [Test]
        public void RequesterDisplayName_ShowsOnlyTheInternalRequesterWithoutDeliveredRequestor()
        {
            WfTicket ticket = new() { Requester = new UiUser { Name = "alice" }, AdditionalInfo = "{\"actualRequester\":\"uid=alice\"}" };

            Assert.That(ticket.RequesterDisplayName, Is.EqualTo("alice"));
        }

        [Test]
        public void RequesterDisplayName_IsNotSerialized()
        {
            WfTicket ticket = new() { Requester = new UiUser { Name = "alice" } };

            string systemTextJson = JsonSerializer.Serialize(ticket);
            string newtonsoftJson = Newtonsoft.Json.JsonConvert.SerializeObject(ticket);

            Assert.Multiple(() =>
            {
                Assert.That(systemTextJson, Does.Not.Contain(nameof(WfTicket.RequesterDisplayName)));
                Assert.That(newtonsoftJson, Does.Not.Contain(nameof(WfTicket.RequesterDisplayName)));
            });
        }
    }
}
