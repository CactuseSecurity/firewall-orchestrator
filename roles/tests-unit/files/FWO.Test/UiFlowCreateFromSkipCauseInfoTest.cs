using Bunit;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Ui.Shared;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class UiFlowCreateFromSkipCauseInfoTest
    {
        private static BunitContext CreateContext()
        {
            BunitContext context = new();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());
            return context;
        }

        private static FlowSyncSkipCauseEntry CreateEntry(string objectName, string managementName)
        {
            return new FlowSyncSkipCauseEntry
            {
                Id = 1,
                ManagementId = 10,
                ReasonName = nameof(FlowSyncSkipReason.ServiceWithoutPorts),
                Management = new Management { Id = 10, Name = managementName },
                Service = new NetworkService { Id = 11, Name = objectName, Uid = "svc-a", ProtoId = 1 }
            };
        }

        [Test]
        public async Task NamesTheSourceObjectAndTheProtocolFilter()
        {
            await using BunitContext context = CreateContext();

            IRenderedComponent<FlowCreateFromSkipCauseInfo> cut = context.Render<FlowCreateFromSkipCauseInfo>(parameters => parameters
                .Add(p => p.Entry, CreateEntry("icmp-time-exceeded", "Flow-Gaps-HAM"))
                .Add(p => p.ProtocolFilter, "ICMP"));

            List<string> highlighted = [.. cut.FindAll("span.fw-bold").Select(span => span.TextContent)];
            Assert.Multiple(() =>
            {
                Assert.That(highlighted, Is.EqualTo(new List<string> { "icmp-time-exceeded", "(Flow-Gaps-HAM)", "ICMP" }));
                Assert.That(cut.Markup, Does.Contain("Source object:"));
                Assert.That(cut.Markup, Does.Contain("Protocol filter:"));
                Assert.That(cut.Markup, Does.Contain("only services with this protocol can be mapped together"));
                Assert.That(cut.FindAll(".alert"), Is.Empty);
            });
        }

        [Test]
        public async Task LeavesOutTheProtocolFilterWithoutOne()
        {
            await using BunitContext context = CreateContext();

            IRenderedComponent<FlowCreateFromSkipCauseInfo> cut = context.Render<FlowCreateFromSkipCauseInfo>(parameters => parameters
                .Add(p => p.Entry, CreateEntry("host-a", "mgm A")));

            Assert.Multiple(() =>
            {
                Assert.That(cut.Markup, Does.Contain("host-a"));
                Assert.That(cut.Markup, Does.Not.Contain("Protocol filter"));
            });
        }

        [Test]
        public async Task RendersNothingWithoutSourceObject()
        {
            await using BunitContext context = CreateContext();

            IRenderedComponent<FlowCreateFromSkipCauseInfo> cut = context.Render<FlowCreateFromSkipCauseInfo>(parameters => parameters
                .Add(p => p.ProtocolFilter, "ICMP"));

            Assert.That(cut.Markup.Trim(), Is.Empty);
        }

        [Test]
        public async Task EncodesObjectManagementAndProtocolNames()
        {
            await using BunitContext context = CreateContext();
            const string kPayload = "<img src=x onerror=\"alert(1)\">'";

            IRenderedComponent<FlowCreateFromSkipCauseInfo> cut = context.Render<FlowCreateFromSkipCauseInfo>(parameters => parameters
                .Add(p => p.Entry, CreateEntry(kPayload, kPayload))
                .Add(p => p.ProtocolFilter, kPayload));

            Assert.Multiple(() =>
            {
                Assert.That(cut.FindAll("img"), Is.Empty);
                Assert.That(cut.Markup, Does.Not.Contain("<img"));
                Assert.That(cut.Markup, Does.Contain("&lt;img src=x onerror=\"alert(1)\"&gt;'"));
            });
        }
    }
}
