using BlazorTable;
using Bunit;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class UiFlowAssignToCustomObjectDialogTest
    {
        private static BunitContext CreateContext()
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddBlazorTable();
            context.Services.AddScoped<DomEventService>();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());
            return context;
        }

        private static FlowSyncSkipCauseEntry CreateEntry()
        {
            return new FlowSyncSkipCauseEntry
            {
                Id = 1,
                ManagementId = 10,
                ReasonName = nameof(FlowSyncSkipReason.ServiceWithoutPorts),
                Management = new Management { Id = 10, Name = "mgm A" },
                Service = new NetworkService { Id = 12, Name = "icmp-b", Uid = "uid-12", ProtoId = 1 }
            };
        }

        private static FlowCustomObjectRow CreateRow(bool managementHasLeadingObject)
        {
            FlowCustomObjectRow row = new() { FlowObjectId = 5, Name = "icmp" };
            if (managementHasLeadingObject)
            {
                row.Mappings = [new FlowObjectMappingRow { FlowObjectId = 5, ManagementId = 10, ManagementName = "mgm A", ObjectId = 11, ObjectName = "icmp-a", IsLeading = true }];
            }
            return row;
        }

        [Test]
        public async Task PreselectsTheOnlyCandidateAndAssignsIt()
        {
            await using BunitContext context = CreateContext();
            FlowCustomObjectRow? assigned = null;

            IRenderedComponent<FlowAssignToCustomObjectDialog> cut = context.Render<FlowAssignToCustomObjectDialog>(parameters => parameters
                .Add(p => p.Show, true)
                .Add(p => p.Entry, CreateEntry())
                .Add(p => p.Candidates, [CreateRow(false)])
                .Add(p => p.WriteAllowed, true)
                .Add(p => p.OnAssign, row => assigned = row));

            cut.Find("button.btn-primary").Click();

            Assert.That(assigned?.FlowObjectId, Is.EqualTo(5));
        }

        [Test]
        public async Task ExplainsThatTheObjectIsMappedInAdditionWhenTheManagementHasALeadingObject()
        {
            await using BunitContext context = CreateContext();
            SimulatedUserConfig userConfig = new();

            IRenderedComponent<FlowAssignToCustomObjectDialog> cut = context.Render<FlowAssignToCustomObjectDialog>(parameters => parameters
                .Add(p => p.Show, true)
                .Add(p => p.Entry, CreateEntry())
                .Add(p => p.Candidates, [CreateRow(true)])
                .Add(p => p.WriteAllowed, true));

            Assert.That(cut.Markup, Does.Contain(userConfig.GetText("U5028").Replace("@@OBJECT@@", "icmp-a")));
        }

        [Test]
        public async Task WithoutCandidatesOnlyOffersCreatingANewObject()
        {
            await using BunitContext context = CreateContext();
            SimulatedUserConfig userConfig = new();
            bool createNew = false;

            IRenderedComponent<FlowAssignToCustomObjectDialog> cut = context.Render<FlowAssignToCustomObjectDialog>(parameters => parameters
                .Add(p => p.Show, true)
                .Add(p => p.Entry, CreateEntry())
                .Add(p => p.Candidates, [])
                .Add(p => p.WriteAllowed, true)
                .Add(p => p.OnCreateNew, () => createNew = true));

            Assert.That(cut.Markup, Does.Contain(userConfig.GetText("U5027")));
            Assert.That(cut.Find("button.btn-primary").HasAttribute("disabled"), Is.True);
            cut.Find("button.btn-success").Click();
            Assert.That(createNew, Is.True);
        }

        [Test]
        public async Task WithoutWriteAccessNothingCanBeAssigned()
        {
            await using BunitContext context = CreateContext();

            IRenderedComponent<FlowAssignToCustomObjectDialog> cut = context.Render<FlowAssignToCustomObjectDialog>(parameters => parameters
                .Add(p => p.Show, true)
                .Add(p => p.Entry, CreateEntry())
                .Add(p => p.Candidates, [CreateRow(false)]));

            Assert.That(cut.Find("button.btn-primary").HasAttribute("disabled"), Is.True);
            Assert.That(cut.Find("button.btn-success").HasAttribute("disabled"), Is.True);
        }
    }
}
