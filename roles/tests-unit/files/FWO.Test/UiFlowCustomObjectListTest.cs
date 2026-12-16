using BlazorTable;
using Bunit;
using FWO.Config.Api;
using FWO.Data.Flow;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class UiFlowCustomObjectListTest
    {
        private const string kPayload = "<img src=x onerror=\"alert(1)\">'";

        private static BunitContext CreateContext()
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddBlazorTable();
            context.Services.AddScoped<DomEventService>();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());
            return context;
        }

        private static List<FlowCustomObjectRow> CreateRows(string objectName = "icmp-b")
        {
            return
            [
                new FlowCustomObjectRow
                {
                    FlowObjectId = 5,
                    Name = "icmp",
                    Details = "ICMP",
                    Mappings =
                    [
                        new FlowObjectMappingRow { FlowObjectId = 5, ManagementId = 10, ManagementName = "mgm A", ObjectId = 11, ObjectName = "icmp-a", IsLeading = true },
                        new FlowObjectMappingRow { FlowObjectId = 5, ManagementId = 10, ManagementName = "mgm A", ObjectId = 12, ObjectName = objectName, IsLeading = false }
                    ]
                }
            ];
        }

        [Test]
        public void ShowsTheMappedObjectsAndOffersCreatingOnlyWithWriteAccess()
        {
            using BunitContext context = CreateContext();
            SimulatedUserConfig userConfig = new();

            IRenderedComponent<FlowCustomObjectList> readOnly = context.Render<FlowCustomObjectList>(parameters => parameters
                .Add(p => p.Title, "Custom objects")
                .Add(p => p.CreateTextKey, "create_custom_service_object")
                .Add(p => p.Rows, CreateRows())
                .Add(p => p.OnCreate, () => { }));
            IRenderedComponent<FlowCustomObjectList> writable = context.Render<FlowCustomObjectList>(parameters => parameters
                .Add(p => p.Title, "Custom objects")
                .Add(p => p.CreateTextKey, "create_custom_service_object")
                .Add(p => p.Rows, CreateRows())
                .Add(p => p.WriteAllowed, true)
                .Add(p => p.OnCreate, () => { }));

            Assert.That(readOnly.Markup, Does.Contain($"mgm A: icmp-a ({userConfig.GetText("leading")}), icmp-b"));
            Assert.That(readOnly.FindAll("button.btn-success"), Is.Empty);
            Assert.That(writable.FindAll("button.btn-success"), Has.Count.EqualTo(1));
        }

        [Test]
        public void EncodesObjectNamesInTheListAndInTheMappingsDialog()
        {
            using BunitContext context = CreateContext();

            IRenderedComponent<FlowCustomObjectList> cut = context.Render<FlowCustomObjectList>(parameters => parameters
                .Add(p => p.Title, "Custom objects")
                .Add(p => p.Rows, CreateRows(kPayload))
                .Add(p => p.WriteAllowed, true));
            cut.FindAll("button.btn-primary")[0].Click();

            Assert.That(cut.Markup, Does.Not.Contain("<img src=x"));
            Assert.That(cut.Markup, Does.Contain("&lt;img src=x onerror=\"alert(1)\"&gt;'"));
        }

        [Test]
        public void MappingsDialogOffersMakeLeadingOnlyForAdditionalObjectsAndInvokesTheCallback()
        {
            using BunitContext context = CreateContext();
            FlowObjectMappingRow? madeLeading = null;

            IRenderedComponent<FlowCustomObjectList> cut = context.Render<FlowCustomObjectList>(parameters => parameters
                .Add(p => p.Title, "Custom objects")
                .Add(p => p.Rows, CreateRows())
                .Add(p => p.WriteAllowed, true)
                .Add(p => p.OnMakeLeading, mapping => madeLeading = mapping));
            cut.FindAll("button.btn-primary")[0].Click();

            Assert.That(cut.FindAll("button.btn-danger"), Has.Count.EqualTo(2));
            cut.FindAll("button.btn-warning")[^1].Click();

            Assert.That(madeLeading?.ObjectId, Is.EqualTo(12));
        }

        [Test]
        public void MappingsDialogAsksForConfirmationBeforeRemovingAMapping()
        {
            using BunitContext context = CreateContext();
            SimulatedUserConfig userConfig = new();
            FlowObjectMappingRow? removed = null;

            IRenderedComponent<FlowCustomObjectList> cut = context.Render<FlowCustomObjectList>(parameters => parameters
                .Add(p => p.Title, "Custom objects")
                .Add(p => p.Rows, CreateRows())
                .Add(p => p.WriteAllowed, true)
                .Add(p => p.OnRemoveMapping, mapping => removed = mapping));
            cut.FindAll("button.btn-primary")[0].Click();
            cut.FindAll("button.btn-danger")[^1].Click();

            // the removal itself is confirmed in ConfirmDelete, see UiFlowSettingsPagesTest
            Assert.That(removed, Is.Null);
            Assert.That(cut.Markup, Does.Contain(userConfig.GetText("U5026").Replace("@@OBJECT@@", "icmp-b").Replace("@@FLOW_OBJECT@@", "icmp")));
        }

        [Test]
        public void MappingsDialogHasNoChangeButtonsWithoutWriteAccess()
        {
            using BunitContext context = CreateContext();

            IRenderedComponent<FlowCustomObjectList> cut = context.Render<FlowCustomObjectList>(parameters => parameters
                .Add(p => p.Title, "Custom objects")
                .Add(p => p.Rows, CreateRows()));
            cut.FindAll("button.btn-primary")[0].Click();

            Assert.That(cut.FindAll("button.btn-danger"), Is.Empty);
            Assert.That(cut.FindAll("button.btn-warning"), Has.Count.EqualTo(1));
        }
    }
}
