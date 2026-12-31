using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services;
using FWO.Services.Workflow;
using NUnit.Framework;
using System.Text.Json;

namespace FWO.Test
{
    /// <summary>
    /// Owner recipients of workflow send email actions on request task, implementation task and ticket level.
    /// </summary>
    internal partial class ActionHandlerTest
    {
        private const int kOwnerRecipientNotificationId = 61;
        private static readonly string[] kBothTicketOwnerNames = ["App A", "App B"];
        private static readonly string[] kSingleTicketOwnerName = ["App A"];

        [Test]
        public void GetWorkflowOptions_OffersOwnerRecipientOptions()
        {
            List<EmailRecipientOption> options = EmailRecipientGroups.GetWorkflowOptions();

            Assert.That(options, Is.SupersetOf(new[]
            {
                EmailRecipientOption.OwnerMainResponsible,
                EmailRecipientOption.AllOwnerResponsibles,
                EmailRecipientOption.OwnerGroupOnly,
                EmailRecipientOption.FallbackToMainResponsibleIfOwnerGroupEmpty
            }));
            Assert.That(options, Does.Not.Contain(EmailRecipientOption.ConfiguredResponsibles));
        }

        [TestCase(EmailRecipientOption.OwnerMainResponsible, true)]
        [TestCase(EmailRecipientOption.AllOwnerResponsibles, true)]
        [TestCase(EmailRecipientOption.OwnerGroupOnly, true)]
        [TestCase(EmailRecipientOption.FallbackToMainResponsibleIfOwnerGroupEmpty, true)]
        [TestCase(EmailRecipientOption.ConfiguredResponsibles, true)]
        [TestCase(EmailRecipientOption.None, false)]
        [TestCase(EmailRecipientOption.Requester, false)]
        [TestCase(EmailRecipientOption.CurrentHandler, false)]
        [TestCase(EmailRecipientOption.OtherAddresses, false)]
        public void IsOwnerOption_ClassifiesOwnerResponsibleOptions(EmailRecipientOption option, bool expected)
        {
            Assert.That(option.IsOwnerOption(), Is.EqualTo(expected));
        }

        [Test]
        public async Task ResolveRecipientOwners_OnTicketLevel_ReturnsDistinctOwnersOfTheRequestTasks()
        {
            FwoOwner appB = OwnerWithResponsible(2, "App B");
            FwoOwner appA = OwnerWithResponsible(1, "App A");
            ActionHandlerTestApiConn apiConn = new()
            {
                FullTicket = TicketWithTaskOwners(7, appB, appA, appB, null)
            };
            ActionHandler handler = new(apiConn, new WfHandler());

            List<FwoOwner?> owners = await ResolveRecipientOwners(handler, OwnerNotification(EmailRecipientOption.OwnerMainResponsible),
                new WfTicket { Id = 7 }, WfObjectScopes.Ticket, null);

            Assert.Multiple(() =>
            {
                Assert.That(owners.Select(owner => owner?.Name), Is.EqualTo(kBothTicketOwnerNames));
                Assert.That(owners[0]?.GetAllOwnerResponsibles(), Is.Not.Empty);
                Assert.That(apiConn.Queries, Has.Member(RequestQueries.getTicketById));
            });
        }

        [Test]
        public async Task ResolveRecipientOwners_OnTicketLevel_UsesOwnerRecipientsInCcOrBcc()
        {
            ActionHandlerTestApiConn apiConn = new()
            {
                FullTicket = TicketWithTaskOwners(7, OwnerWithResponsible(1, "App A"))
            };
            ActionHandler handler = new(apiConn, new WfHandler());
            FwoNotification notification = new()
            {
                RecipientTo = EmailRecipientOption.Requester,
                RecipientBcc = EmailRecipientOption.AllOwnerResponsibles
            };

            List<FwoOwner?> owners = await ResolveRecipientOwners(handler, notification, new WfTicket { Id = 7 }, WfObjectScopes.Ticket, null);

            Assert.That(owners.Select(owner => owner?.Name), Is.EqualTo(kSingleTicketOwnerName));
        }

        [Test]
        public async Task ResolveRecipientOwners_WithoutOwnerRecipients_SendsOnceWithoutLoadingTheTicket()
        {
            ActionHandlerTestApiConn apiConn = new()
            {
                FullTicket = TicketWithTaskOwners(7, OwnerWithResponsible(1, "App A"), OwnerWithResponsible(2, "App B"))
            };
            ActionHandler handler = new(apiConn, new WfHandler());

            List<FwoOwner?> owners = await ResolveRecipientOwners(handler, OwnerNotification(EmailRecipientOption.Requester),
                new WfTicket { Id = 7 }, WfObjectScopes.Ticket, null);

            Assert.Multiple(() =>
            {
                Assert.That(owners, Is.EqualTo(new FwoOwner?[] { null }));
                Assert.That(apiConn.Queries, Has.No.Member(RequestQueries.getTicketById));
            });
        }

        [Test]
        public async Task ResolveRecipientOwners_WithKnownOwner_SendsOnceForThatOwner()
        {
            ActionHandlerTestApiConn apiConn = new();
            ActionHandler handler = new(apiConn, new WfHandler());
            FwoOwner owner = OwnerWithResponsible(3, "App C");

            List<FwoOwner?> owners = await ResolveRecipientOwners(handler, OwnerNotification(EmailRecipientOption.OwnerMainResponsible),
                new WfReqTask { Id = 11, TicketId = 7 }, WfObjectScopes.RequestTask, owner);

            Assert.Multiple(() =>
            {
                Assert.That(owners, Has.Count.EqualTo(1));
                Assert.That(owners[0], Is.SameAs(owner));
                Assert.That(apiConn.Queries, Has.No.Member(RequestQueries.getTicketById));
            });
        }

        [Test]
        public async Task ResolveRecipientOwners_OnTicketWithoutOwners_SendsOnceWithoutOwner()
        {
            ActionHandlerTestApiConn apiConn = new()
            {
                FullTicket = TicketWithTaskOwners(7, null, null)
            };
            ActionHandler handler = new(apiConn, new WfHandler());

            List<FwoOwner?> owners = await ResolveRecipientOwners(handler, OwnerNotification(EmailRecipientOption.OwnerMainResponsible),
                new WfTicket { Id = 7 }, WfObjectScopes.Ticket, null);

            Assert.That(owners, Is.EqualTo(new FwoOwner?[] { null }));
        }

        [Test]
        public async Task ResolveImplementationTaskOwner_UsesTheOwnerOfTheParentRequestTaskOfTheActiveTicket()
        {
            ActionHandlerTestApiConn apiConn = new();
            WfHandler wfHandler = new()
            {
                ActTicket = TicketWithTaskOwners(7, OwnerWithResponsible(1, "App A"), OwnerWithResponsible(2, "App B"))
            };
            ActionHandler handler = new(apiConn, wfHandler);
            WfImplTask implTask = new() { Id = 30, ReqTaskId = 102, TicketId = 7 };

            FwoOwner? owner = await ResolveImplementationTaskOwner(handler, implTask, WfObjectScopes.ImplementationTask);

            Assert.Multiple(() =>
            {
                Assert.That(owner?.Name, Is.EqualTo("App B"));
                Assert.That(apiConn.Queries, Has.No.Member(RequestQueries.getTicketById));
            });
        }

        [Test]
        public async Task ResolveImplementationTaskOwner_LoadsTheTicketIfTheParentRequestTaskIsNotLoaded()
        {
            ActionHandlerTestApiConn apiConn = new()
            {
                FullTicket = TicketWithTaskOwners(7, OwnerWithResponsible(1, "App A"))
            };
            ActionHandler handler = new(apiConn, new WfHandler());
            WfImplTask implTask = new() { Id = 30, ReqTaskId = 101, TicketId = 7 };

            FwoOwner? owner = await ResolveImplementationTaskOwner(handler, implTask, WfObjectScopes.ImplementationTask);

            Assert.Multiple(() =>
            {
                Assert.That(owner?.Name, Is.EqualTo("App A"));
                Assert.That(apiConn.Queries, Has.Member(RequestQueries.getTicketById));
            });
        }

        [Test]
        public async Task ResolveImplementationTaskOwner_ReturnsNullOutsideTheImplementationTaskScope()
        {
            ActionHandlerTestApiConn apiConn = new();
            ActionHandler handler = new(apiConn, new WfHandler());

            FwoOwner? owner = await ResolveImplementationTaskOwner(handler, new WfReqTask { Id = 101, TicketId = 7 }, WfObjectScopes.RequestTask);

            Assert.Multiple(() =>
            {
                Assert.That(owner, Is.Null);
                Assert.That(apiConn.Queries, Is.Empty);
            });
        }

        [Test]
        public async Task SendEmail_OnTicketLevelWithOwnerRecipients_SendsOneEmailPerOwner()
        {
            ActionHandlerTestApiConn apiConn = new()
            {
                Notifications = [OwnerNotification(EmailRecipientOption.AllOwnerResponsibles)],
                FullTicket = TicketWithTaskOwners(7, OwnerWithResponsible(1, "App A"), OwnerWithResponsible(2, "App B")),
                UpdateNotificationsLastSentAffectedRows = 1
            };
            WfHandler wfHandler = new(new SimulatedUserConfig(), apiConn, WorkflowPhases.implementation, null);
            ActionHandler handler = new(apiConn, wfHandler, useInMwServer: true);

            await handler.SendEmail(OwnerNotificationAction(), new WfTicket { Id = 7 }, WfObjectScopes.Ticket, null);

            List<string> loggedEntries = LoggedNotificationEntries(apiConn);
            Assert.Multiple(() =>
            {
                Assert.That(loggedEntries, Has.Count.EqualTo(2));
                Assert.That(loggedEntries[0], Does.Contain("Implementation started for App A"));
                Assert.That(loggedEntries[1], Does.Contain("Implementation started for App B"));
                Assert.That(apiConn.UpdatedNotificationLastSentIds, Is.EqualTo(new List<int> { kOwnerRecipientNotificationId }));
                // the recipient data is loaded once for the notification, not once per owner
                Assert.That(apiConn.Queries.Count(query => query == OwnerQueries.getOwnerResponsibleTypes), Is.EqualTo(1));
                Assert.That(apiConn.Queries.Count(query => query == AuthQueries.getUserEmails), Is.EqualTo(1));
            });
        }

        [Test]
        public async Task SendEmail_OnImplementationTaskLevelWithoutOwner_SendsForTheOwnerOfTheRequestTask()
        {
            ActionHandlerTestApiConn apiConn = new()
            {
                Notifications = [OwnerNotification(EmailRecipientOption.OwnerMainResponsible)],
                UpdateNotificationsLastSentAffectedRows = 1
            };
            WfHandler wfHandler = new(new SimulatedUserConfig(), apiConn, WorkflowPhases.implementation, null)
            {
                ActTicket = TicketWithTaskOwners(7, OwnerWithResponsible(1, "App A"), OwnerWithResponsible(2, "App B"))
            };
            SetMatrix(wfHandler, WfTaskType.access.ToString());
            ActionHandler handler = new(apiConn, wfHandler, useInMwServer: true);
            WfImplTask implTask = new() { Id = 30, ReqTaskId = 102, TicketId = 7, TaskType = WfTaskType.access.ToString() };

            await handler.SendEmail(OwnerNotificationAction(), implTask, WfObjectScopes.ImplementationTask, null);

            List<string> loggedEntries = LoggedNotificationEntries(apiConn);
            Assert.Multiple(() =>
            {
                Assert.That(loggedEntries, Has.Count.EqualTo(1));
                Assert.That(loggedEntries[0], Does.Contain("Implementation started for App B"));
            });
        }

        private static async Task<List<FwoOwner?>> ResolveRecipientOwners(ActionHandler handler, FwoNotification notification,
            WfStatefulObject statefulObject, WfObjectScopes scope, FwoOwner? owner)
        {
            return await (Task<List<FwoOwner?>>)GetPrivateMethod("ResolveRecipientOwners").Invoke(handler, [notification, statefulObject, scope, owner])!;
        }

        private static async Task<FwoOwner?> ResolveImplementationTaskOwner(ActionHandler handler, WfStatefulObject statefulObject, WfObjectScopes scope)
        {
            return await (Task<FwoOwner?>)GetPrivateMethod("ResolveImplementationTaskOwner").Invoke(handler, [statefulObject, scope])!;
        }

        private static FwoNotification OwnerNotification(EmailRecipientOption recipientTo)
        {
            return new FwoNotification
            {
                Id = kOwnerRecipientNotificationId,
                Name = "Implementation started",
                NotificationClient = NotificationClient.WfAction,
                RecipientTo = recipientTo,
                EmailSubject = "Implementation started for @@APPNAME@@",
                EmailBody = "The implementation of your request has started.",
                Logging = NotificationLoggingMode.LogOnly
            };
        }

        private static WfStateAction OwnerNotificationAction()
        {
            return new WfStateAction
            {
                ActionType = nameof(StateActionTypes.SendEmail),
                ExternalParams = JsonSerializer.Serialize(new EmailActionParams { NotificationIds = [kOwnerRecipientNotificationId] })
            };
        }

        private static FwoOwner OwnerWithResponsible(int id, string name)
        {
            return new FwoOwner
            {
                Id = id,
                Name = name,
                OwnerResponsibles = [new OwnerResponsible { Dn = $"uid=main{id},ou=users,dc=fworch,dc=internal", ResponsibleTypeId = 1 }]
            };
        }

        /// <summary>
        /// Builds a ticket with one request task per given owner; request task ids start at 101.
        /// </summary>
        private static WfTicket TicketWithTaskOwners(long ticketId, params FwoOwner?[] taskOwners)
        {
            WfTicket ticket = new() { Id = ticketId };
            for (int index = 0; index < taskOwners.Length; ++index)
            {
                FwoOwner? taskOwner = taskOwners[index];
                ticket.Tasks.Add(new WfReqTask
                {
                    Id = 101 + index,
                    TicketId = ticketId,
                    TaskNumber = index + 1,
                    Owners = taskOwner == null ? [] : [new FwoOwnerDataHelper { Owner = taskOwner }]
                });
            }
            return ticket;
        }

        private static List<string> LoggedNotificationEntries(ActionHandlerTestApiConn apiConn)
        {
            return [.. apiConn.Queries
                .Select((query, index) => (query, index))
                .Where(entry => entry.query == NotificationQueries.insertNotificationLog)
                .Select(entry => JsonSerializer.Serialize(apiConn.Variables[entry.index]))];
        }
    }
}
