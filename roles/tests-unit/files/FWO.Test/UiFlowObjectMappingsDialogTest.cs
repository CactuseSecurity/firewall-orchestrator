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
    internal class UiFlowObjectMappingsDialogTest
    {
        private const string kPayloadName = "<img src=x onerror=\"alert(1)\">'";

        private static BunitContext CreateContext()
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddBlazorTable();
            context.Services.AddScoped<DomEventService>();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());
            return context;
        }

        private static FlowCustomObjectRow CreateRow()
        {
            return new FlowCustomObjectRow
            {
                FlowObjectId = 100,
                Name = kPayloadName,
                Details = "tcp/80",
                Mappings =
                [
                    new FlowObjectMappingRow { FlowObjectId = 100, ManagementId = 10, ManagementName = "mgm A", ObjectId = 11, ObjectName = "http-a", IsLeading = true },
                    new FlowObjectMappingRow { FlowObjectId = 100, ManagementId = 10, ManagementName = "mgm A", ObjectId = 12, ObjectName = "http-b", IsLeading = false }
                ]
            };
        }

        private static List<AngleSharp.Dom.IElement> FindButtons(IRenderedComponent<FlowObjectMappingsDialog> cut, string textKey)
        {
            string text = new SimulatedUserConfig().GetText(textKey);
            return [.. cut.FindAll("button").Where(button => button.InnerHtml.Contains(text, StringComparison.Ordinal))];
        }

        [Test]
        public async Task WithoutRemove_OffersOnlyMakeLeadingAndShowsTheGivenExplanation()
        {
            await using BunitContext context = CreateContext();
            SimulatedUserConfig userConfig = new();
            FlowObjectMappingRow? madeLeading = null;

            IRenderedComponent<FlowObjectMappingsDialog> cut = context.Render<FlowObjectMappingsDialog>(parameters => parameters
                .Add(p => p.Row, CreateRow())
                .Add(p => p.WriteAllowed, true)
                .Add(p => p.ExplanationTextKey, "U5035")
                .Add(p => p.OnMakeLeading, mapping => madeLeading = mapping));

            Assert.Multiple(() =>
            {
                Assert.That(cut.Markup, Does.Contain(userConfig.GetText("U5035")));
                Assert.That(cut.Markup, Does.Not.Contain("<img src=x"));
                Assert.That(cut.Markup, Does.Contain("&lt;img src=x"));
                Assert.That(FindButtons(cut, "remove"), Is.Empty);
                Assert.That(FindButtons(cut, "make_leading"), Has.Count.EqualTo(1));
            });

            FindButtons(cut, "make_leading")[0].Click();

            Assert.That(madeLeading?.ObjectId, Is.EqualTo(12));
        }

        [Test]
        public async Task WithRemove_AsksBeforeRemovingAMapping()
        {
            await using BunitContext context = CreateContext();
            SimulatedUserConfig userConfig = new();

            IRenderedComponent<FlowObjectMappingsDialog> cut = context.Render<FlowObjectMappingsDialog>(parameters => parameters
                .Add(p => p.Row, CreateRow())
                .Add(p => p.WriteAllowed, true)
                .Add(p => p.AllowRemove, true));

            Assert.That(cut.Markup, Does.Contain(userConfig.GetText("U5025")));
            Assert.That(FindButtons(cut, "remove"), Has.Count.EqualTo(2));

            FindButtons(cut, "remove")[0].Click();

            cut.WaitForAssertion(() => Assert.That(cut.Markup, Does.Contain(userConfig.GetText("remove_mapping"))));
        }

        [Test]
        public async Task WithoutWriteAccess_OffersNoActions()
        {
            await using BunitContext context = CreateContext();

            IRenderedComponent<FlowObjectMappingsDialog> cut = context.Render<FlowObjectMappingsDialog>(parameters => parameters
                .Add(p => p.Row, CreateRow())
                .Add(p => p.AllowRemove, true));

            Assert.Multiple(() =>
            {
                Assert.That(FindButtons(cut, "remove"), Is.Empty);
                Assert.That(FindButtons(cut, "make_leading"), Is.Empty);
            });
        }

        [Test]
        public async Task Header_NamesNameAndTechnicalDataExplicitly()
        {
            await using BunitContext context = CreateContext();
            SimulatedUserConfig userConfig = new();

            IRenderedComponent<FlowObjectMappingsDialog> cut = context.Render<FlowObjectMappingsDialog>(parameters => parameters
                .Add(p => p.Row, CreateRow())
                .Add(p => p.DetailsTextKey, "port_protocol"));

            List<string> labels = [.. cut.FindAll("label.col-form-label").Select(label => label.TextContent.Trim())];
            List<string> expectedLabels = [$"{userConfig.GetText("name")}:", kPayloadName, $"{userConfig.GetText("port_protocol")}:", "tcp/80"];
            Assert.That(labels, Is.SupersetOf(expectedLabels));
        }
    }
}
