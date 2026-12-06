using Bunit;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using FWO.Ui.Pages.Request;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal sealed class ImplTaskViewOptionsTest
    {
        private static readonly ImplTaskPageView[] kTicketsOnly = [ImplTaskPageView.Tickets];
        private static readonly ImplTaskPageView[] kTasksOnly = [ImplTaskPageView.ImplementationTasks];
        private static readonly ImplTaskPageView[] kBothViews = [ImplTaskPageView.Tickets, ImplTaskPageView.ImplementationTasks];
        private static readonly long[] kTicketsOfOwnerOne = [1];
        private static readonly int[] kMyOwnerIds = [1, 2];
        private static readonly int[] kOwnerTwo = [2];
        private static readonly int[] kOwnerOptionIds = [-1, 1, 2];
        private static readonly int[] kDeviceOptionIds = [0, 11];

        private static WfHandler CreateHandler(PromotionMode promotionMode)
        {
            return new WfHandler
            {
                Phase = WorkflowPhases.review,
                MasterStateMatrix = new StateMatrix { PromotionMode = promotionMode }
            };
        }

        private static UiRequestCoverageTest.RequestCoverageUserConfig CreateUserConfig(bool ownerBased, bool reducedView = false, string role = Roles.Reviewer)
        {
            UiRequestCoverageTest.RequestCoverageUserConfig userConfig = UiRequestCoverageTest.CreateUserConfig(role);
            userConfig.ReqOwnerBased = ownerBased;
            userConfig.ReqReducedView = reducedView;
            return userConfig;
        }

        [TestCase(PromotionMode.Ticket)]
        [TestCase(PromotionMode.ActionButtonsOnly)]
        public void OfferedViews_OnlyTheTicketsIfThePhaseDoesNotPromoteTasks(PromotionMode promotionMode)
        {
            Assert.Multiple(() =>
            {
                Assert.That(ImplTaskViewOptions.OfferedViews(CreateUserConfig(true), CreateHandler(promotionMode)), Is.EqualTo(kTicketsOnly));
                // also in the reduced view, as the tasks can not be promoted on their own
                Assert.That(ImplTaskViewOptions.OfferedViews(CreateUserConfig(true, true), CreateHandler(promotionMode)), Is.EqualTo(kTicketsOnly));
            });
        }

        [TestCase(PromotionMode.Task)]
        [TestCase(PromotionMode.Both)]
        public void OfferedViews_StartWithTheTicketsIfThePhasePromotesTasks(PromotionMode promotionMode)
        {
            Assert.Multiple(() =>
            {
                Assert.That(ImplTaskViewOptions.OfferedViews(CreateUserConfig(true), CreateHandler(promotionMode)), Is.EqualTo(kBothViews));
                Assert.That(ImplTaskViewOptions.OfferedViews(CreateUserConfig(true, true), CreateHandler(promotionMode)), Is.EqualTo(kTasksOnly));
                Assert.That(ImplTaskViewOptions.OfferedViews(CreateUserConfig(true, true, Roles.Admin), CreateHandler(promotionMode)), Is.EqualTo(kBothViews));
            });
        }

        [Test]
        public void Filter_StartsWithAllOwnersAllGatewaysAndAllHandlers()
        {
            ImplTaskFilter filter = new();

            Assert.Multiple(() =>
            {
                Assert.That(filter.Owner, Is.EqualTo(ImplTaskViewOptions.kAllMyOwners));
                Assert.That(filter.Gateway, Is.EqualTo(ImplTaskViewOptions.kAllGateways));
                Assert.That(filter.AssignedToMe, Is.False);
            });
        }

        [Test]
        public void Filter_SelectsTheOwnersOfTheUserOrASingleOwnerOnlyIfOwnerBased()
        {
            List<FwoOwner> myOwners = [new() { Id = 1 }, new() { Id = 2 }];

            WfTaskSelection allMyOwners = new ImplTaskFilter().ToSelection(CreateUserConfig(true), myOwners);
            WfTaskSelection singleOwner = new ImplTaskFilter { Owner = 2 }.ToSelection(CreateUserConfig(true), myOwners);
            WfTaskSelection notOwnerBased = new ImplTaskFilter { Owner = 2 }.ToSelection(CreateUserConfig(false), myOwners);

            Assert.Multiple(() =>
            {
                Assert.That(allMyOwners.OwnerIds, Is.EqualTo(kMyOwnerIds));
                Assert.That(singleOwner.OwnerIds, Is.EqualTo(kOwnerTwo));
                Assert.That(notOwnerBased.OwnerIds, Is.Null);
            });
        }

        [TestCase(Roles.Admin, true)]
        [TestCase(Roles.Auditor, true)]
        [TestCase(Roles.Reviewer, false)]
        public void Filter_SelectsTasksWithoutOwnerOnlyForUsersSeeingAllTickets(string role, bool seesAllTickets)
        {
            List<FwoOwner> myOwners = [new() { Id = 1 }, new() { Id = 2 }];

            WfTaskSelection allMyOwners = new ImplTaskFilter().ToSelection(CreateUserConfig(true, role: role), myOwners);
            WfTaskSelection withoutOwner = new ImplTaskFilter { Owner = ImplTaskViewOptions.kWithoutOwner }.ToSelection(CreateUserConfig(true, role: role), myOwners);
            WfTaskSelection singleOwner = new ImplTaskFilter { Owner = 2 }.ToSelection(CreateUserConfig(true, role: role), myOwners);

            Assert.Multiple(() =>
            {
                Assert.That(allMyOwners.OwnerIds, Is.EqualTo(kMyOwnerIds));
                Assert.That(allMyOwners.WithoutOwner, Is.EqualTo(seesAllTickets));
                Assert.That(withoutOwner.OwnerIds, Is.Empty);
                Assert.That(withoutOwner.WithoutOwner, Is.EqualTo(seesAllTickets));
                Assert.That(singleOwner.WithoutOwner, Is.False);
            });
        }

        [TestCase(true)]
        [TestCase(false)]
        public void Filter_SelectsGatewayAndAssignmentInBothModes(bool ownerBased)
        {
            WfTaskSelection allGateways = new ImplTaskFilter().ToSelection(CreateUserConfig(ownerBased), []);
            WfTaskSelection gateway = new ImplTaskFilter { Gateway = 11, AssignedToMe = true }.ToSelection(CreateUserConfig(ownerBased), []);

            Assert.Multiple(() =>
            {
                Assert.That(allGateways.DeviceId, Is.Null);
                Assert.That(allGateways.AssignedToMe, Is.False);
                Assert.That(gateway.DeviceId, Is.EqualTo(11));
                Assert.That(gateway.AssignedToMe, Is.True);
            });
        }

        [Test]
        public void Select_SelectsTheTicketsOfTheFilters()
        {
            UserConfig userConfig = CreateUserConfig(true);
            WfHandler handler = CreateHandler(PromotionMode.Both);
            handler.TicketList = [CreateTicket(1, ownerId: 1, deviceId: 11), CreateTicket(2, ownerId: 2, deviceId: 11), CreateTicket(3, ownerId: 1, deviceId: 12)];

            ImplTaskViewOptions.Select(handler, userConfig, new ImplTaskFilter { Owner = 1, Gateway = 11 }, [new() { Id = 1 }, new() { Id = 2 }]);

            Assert.That(handler.GetSelectedTickets().Select(ticket => ticket.Id), Is.EqualTo(kTicketsOfOwnerOne));
        }

        [Test]
        public void ImplOptSelection_OffersAllMyOwnersAndTheOwners()
        {
            ImplOptSelection component = CreateSelection(CreateUserConfig(true), new WfHandler(), [new() { Id = 2, Name = "Beta" }, new() { Id = 1, Name = "Alpha" }]);

            Assert.That(UiRequestCoverageTest.GetMember<List<FwoOwner>>(component, "ownerOptions").Select(owner => owner.Id), Is.EqualTo(kOwnerOptionIds));
        }

        [TestCase(Roles.Admin)]
        [TestCase(Roles.Auditor)]
        public void ImplOptSelection_OffersWithoutOwnerAfterAllMyOwnersToUsersSeeingAllTickets(string role)
        {
            ImplOptSelection component = CreateSelection(CreateUserConfig(true, role: role), new WfHandler(), [new() { Id = 2, Name = "Beta" }, new() { Id = 1, Name = "Alpha" }]);

            Assert.That(UiRequestCoverageTest.GetMember<List<FwoOwner>>(component, "ownerOptions").Select(owner => owner.Id),
                Is.EqualTo(new[] { ImplTaskViewOptions.kAllMyOwners, ImplTaskViewOptions.kWithoutOwner, 1, 2 }));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ImplOptSelection_OffersAllGatewaysAndTheGatewaysInBothModes(bool ownerBased)
        {
            ImplOptSelection component = CreateSelection(CreateUserConfig(ownerBased), new WfHandler { Devices = [new Device { Id = 11, Name = "gw-11" }] }, []);

            Assert.That(UiRequestCoverageTest.GetMember<List<Device>>(component, "deviceOptions").Select(device => device.Id), Is.EqualTo(kDeviceOptionIds));
        }

        [TestCase(true, true, true)]
        [TestCase(false, true, false)]
        [TestCase(true, false, true)]
        [TestCase(false, false, false)]
        public async Task ImplOptSelection_ShowsTheViewSelectionForMoreThanOneViewAndTheOwnersIfOwnerBased(bool bothViews, bool ownerBased, bool expectedView)
        {
            await using BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddSingleton<UserConfig>(CreateUserConfig(ownerBased));
            context.Services.AddSingleton<DomEventService>();

            IRenderedComponent<ImplOptSelection> cut = context.Render<ImplOptSelection>(parameters => parameters
                .Add(parameter => parameter.Views, bothViews ? kBothViews : kTicketsOnly));

            Assert.Multiple(() =>
            {
                Assert.That(cut.FindAll("#dropdown-sel_impl_page_view").Count > 0, Is.EqualTo(expectedView));
                Assert.That(cut.FindAll("#dropdown-sel_impl_page_owner").Count > 0, Is.EqualTo(ownerBased));
                Assert.That(cut.FindAll("#dropdown-sel_impl_page_gateway"), Is.Not.Empty);
                Assert.That(cut.FindAll("#dropdown-sel_impl_page_assignment"), Is.Not.Empty);
            });
        }

        [Test]
        public async Task ImplOptSelection_ChangesTheFilterAndAppliesIt()
        {
            ImplOptSelection component = CreateSelection(CreateUserConfig(true), new WfHandler(), [new() { Id = 5, Name = "Owner" }]);
            ImplTaskFilter filter = new();
            int applied = 0;
            UiRequestCoverageTest.SetMember(component, nameof(ImplOptSelection.Filter), filter);
            UiRequestCoverageTest.SetMember(component, nameof(ImplOptSelection.FilterChanged), (Func<Task>)(() =>
            {
                applied++;
                return Task.CompletedTask;
            }));

            await UiRequestCoverageTest.InvokePrivateTask(typeof(ImplOptSelection), component, "SelectOwner", new FwoOwner { Id = 5 });
            await UiRequestCoverageTest.InvokePrivateTask(typeof(ImplOptSelection), component, "SelectDevice", new Device { Id = 11 });
            await UiRequestCoverageTest.InvokePrivateTask(typeof(ImplOptSelection), component, "SelectAssignment", true);

            Assert.Multiple(() =>
            {
                Assert.That(filter.Owner, Is.EqualTo(5));
                Assert.That(filter.Gateway, Is.EqualTo(11));
                Assert.That(filter.AssignedToMe, Is.True);
                Assert.That(applied, Is.EqualTo(3));
            });
        }

        private static WfTicket CreateTicket(long ticketId, int ownerId = 0, int deviceId = 0)
        {
            WfReqTask reqTask = new()
            {
                Id = ticketId * 10,
                Owners = ownerId > 0 ? [new FwoOwnerDataHelper { Owner = new FwoOwner { Id = ownerId } }] : [],
                ImplementationTasks = [new WfImplTask { Id = ticketId * 100, DeviceId = deviceId }]
            };
            return new WfTicket { Id = ticketId, Tasks = [reqTask] };
        }

        private static ImplOptSelection CreateSelection(UserConfig userConfig, WfHandler handler, List<FwoOwner> owners)
        {
            ImplOptSelection component = new();
            UiRequestCoverageTest.SetMember(component, "userConfig", userConfig);
            UiRequestCoverageTest.SetMember(component, nameof(ImplOptSelection.WfHandler), handler);
            UiRequestCoverageTest.SetMember(component, nameof(ImplOptSelection.Owners), owners);
            UiRequestCoverageTest.GetPrivateMethod(typeof(ImplOptSelection), "OnInitialized").Invoke(component, []);
            return component;
        }
    }
}
