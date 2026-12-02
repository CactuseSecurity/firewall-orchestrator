using Bunit;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Labelling;
using FWO.Data.Modelling;
using FWO.Services;
using FWO.Services.Modelling;
using FWO.Ui.Pages.NetworkModelling;
using FWO.Ui.Services;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// The label editor of a connection side: AND-groups as chips with a picker each, a picker for a new group, read-only
    /// display, adding and removing labels, encoding.
    /// </summary>
    [TestFixture]
    internal class UiConnLabelEditorTest
    {
        private const string kDropdownSelector = "div.input-group";
        private const string kMenuItemSelector = "button.dropdown-item";
        private const string kPayload = "<script>x</script>\" onmouseover=\"y' ";
        private static readonly FwoOwner Application = new() { Id = 1, Name = "App1" };

        [Test]
        public async Task ReadOnly_ShowsTheGroupsWithoutEditing()
        {
            await using BunitContext context = CreateContext(out SimulatedUserConfig userConfig);
            ModellingConnectionHandler handler = CreateHandler(userConfig, Labelled());

            IRenderedComponent<ConnLabelEditor> editor = context.Render<ConnLabelEditor>(parameters => parameters
                .Add(component => component.ConnHandler, handler)
                .Add(component => component.IsSource, true)
                .Add(component => component.ReadOnly, true));

            Assert.Multiple(() =>
            {
                Assert.That(editor.Markup, Does.Contain("Stage: Prod").And.Contain("OS: Linux").And.Contain("Stage: Test"));
                Assert.That(editor.FindAll("span.label-connector").Select(connector => connector.TextContent), Is.EqualTo((string[])["label_and"]));
                Assert.That(editor.FindAll("div.label-or-divider").Select(divider => divider.TextContent), Is.EqualTo((string[])["label_or"]));
                Assert.That(editor.FindAll("div.label-group"), Has.Count.EqualTo(2));
                Assert.That(editor.FindAll("button"), Is.Empty);
                Assert.That(editor.FindAll(kDropdownSelector), Is.Empty);
            });
        }

        [Test]
        public async Task ReadOnly_RendersNothingWithoutLabels()
        {
            await using BunitContext context = CreateContext(out SimulatedUserConfig userConfig);
            ModellingConnectionHandler handler = CreateHandler(userConfig, new ModellingConnection { Id = 5 });

            IRenderedComponent<ConnLabelEditor> editor = context.Render<ConnLabelEditor>(parameters => parameters
                .Add(component => component.ConnHandler, handler)
                .Add(component => component.IsSource, false)
                .Add(component => component.ReadOnly, true));

            Assert.That(editor.Markup.Trim(), Is.Empty);
        }

        [Test]
        public async Task Editing_RemovesALabelAndReportsTheChange()
        {
            await using BunitContext context = CreateContext(out SimulatedUserConfig userConfig);
            ModellingConnectionHandler handler = CreateHandler(userConfig, Labelled());
            int changes = 0;

            IRenderedComponent<ConnLabelEditor> editor = context.Render<ConnLabelEditor>(parameters => parameters
                .Add(component => component.ConnHandler, handler)
                .Add(component => component.IsSource, true)
                .Add(component => component.ReadOnly, false)
                .Add(component => component.Changed, () => changes++));
            editor.FindAll($"button[title='remove_label']")[2].Click();

            Assert.Multiple(() =>
            {
                Assert.That(handler.SrcLabelGroups, Has.Count.EqualTo(1));
                Assert.That(changes, Is.EqualTo(1));
                Assert.That(editor.FindAll(kDropdownSelector), Has.Count.EqualTo(2));
                Assert.That(editor.Markup, Does.Contain("label_add_and").And.Contain("label_add_or"));
                Assert.That(editor.FindAll("div.label-or-divider"), Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task Editing_WithoutLabelsOffersOneNewGroupPicker()
        {
            await using BunitContext context = CreateContext(out SimulatedUserConfig userConfig);
            ModellingConnectionHandler handler = CreateHandler(userConfig, new ModellingConnection { Id = 5 });

            IRenderedComponent<ConnLabelEditor> editor = context.Render<ConnLabelEditor>(parameters => parameters
                .Add(component => component.ConnHandler, handler)
                .Add(component => component.IsSource, false)
                .Add(component => component.ReadOnly, false));

            Assert.Multiple(() =>
            {
                Assert.That(editor.FindAll(kDropdownSelector), Has.Count.EqualTo(1));
                Assert.That(editor.Markup, Does.Contain("select_label").And.Not.Contain("label_add_or"));
                Assert.That(editor.FindAll("div.label-or-divider"), Is.Empty);
            });
        }

        [Test]
        public async Task Editing_PickerOfAGroupOffersOnlyLabelsNotInItAndAddsToIt()
        {
            await using BunitContext context = CreateContext(out SimulatedUserConfig userConfig);
            ModellingConnectionHandler handler = await CreateHandlerWithChoices(userConfig);
            int changes = 0;

            IRenderedComponent<ConnLabelEditor> editor = context.Render<ConnLabelEditor>(parameters => parameters
                .Add(component => component.ConnHandler, handler)
                .Add(component => component.IsSource, true)
                .Add(component => component.ReadOnly, false)
                .Add(component => component.Changed, () => changes++));
            editor.FindAll(kDropdownSelector)[0].QuerySelector("input")!.Focus();
            List<string> offered = [.. editor.FindAll(kMenuItemSelector).Select(item => item.TextContent.Trim())];
            editor.FindAll(kMenuItemSelector).Single(item => item.TextContent.Trim() == "Stage: Test").Click();

            Assert.Multiple(() =>
            {
                Assert.That(offered, Is.EquivalentTo((string[])["Stage: Test", "Zone: DMZ"]));
                Assert.That(handler.SrcLabelGroups, Has.Count.EqualTo(2));
                Assert.That(handler.SrcLabelGroups[0].Select(label => label.LabelId), Is.EqualTo((long[])[1, 3, 2]));
                Assert.That(handler.SrcLabelGroups[0].Select(label => label.AndGroup).Distinct(), Is.EqualTo((int[])[0]));
                Assert.That(changes, Is.EqualTo(1));
                Assert.That(editor.FindAll("span.label-connector"), Has.Count.EqualTo(2));
            });
        }

        [Test]
        public async Task Editing_NewGroupPickerAddsAnAlternative()
        {
            await using BunitContext context = CreateContext(out SimulatedUserConfig userConfig);
            ModellingConnectionHandler handler = await CreateHandlerWithChoices(userConfig);

            IRenderedComponent<ConnLabelEditor> editor = context.Render<ConnLabelEditor>(parameters => parameters
                .Add(component => component.ConnHandler, handler)
                .Add(component => component.IsSource, true)
                .Add(component => component.ReadOnly, false));
            editor.FindAll(kDropdownSelector)[^1].QuerySelector("input")!.Focus();
            List<string> offered = [.. editor.FindAll(kMenuItemSelector).Select(item => item.TextContent.Trim())];
            editor.FindAll(kMenuItemSelector).Single(item => item.TextContent.Trim() == "Zone: DMZ").Click();

            Assert.Multiple(() =>
            {
                Assert.That(offered, Has.Count.EqualTo(4));
                Assert.That(handler.SrcLabelGroups, Has.Count.EqualTo(3));
                Assert.That(handler.SrcLabelGroups[2].Single().LabelId, Is.EqualTo(4));
                Assert.That(handler.SrcLabelGroups[2].Single().AndGroup, Is.EqualTo(2));
                Assert.That(editor.FindAll("div.label-or-divider"), Has.Count.EqualTo(3));
                Assert.That(editor.FindAll(kDropdownSelector), Has.Count.EqualTo(4));
            });
        }

        [Test]
        public async Task Labels_AreEncoded()
        {
            await using BunitContext context = CreateContext(out SimulatedUserConfig userConfig);
            LabelValue payload = new() { Id = 9, Value = kPayload, Key = new() { Name = kPayload } };
            ModellingConnectionHandler handler = CreateHandler(userConfig, new ModellingConnection { Id = 5, SourceLabels = [new() { LabelId = 9, Label = payload }] });

            IRenderedComponent<ConnLabelEditor> editor = context.Render<ConnLabelEditor>(parameters => parameters
                .Add(component => component.ConnHandler, handler)
                .Add(component => component.IsSource, true)
                .Add(component => component.ReadOnly, true));

            Assert.Multiple(() =>
            {
                Assert.That(editor.Markup, Does.Not.Contain("<script>"));
                Assert.That(editor.Markup, Does.Contain("&lt;script&gt;"));
                Assert.That(editor.FindAll("[onmouseover]"), Is.Empty);
            });
        }

        private static ModellingConnection Labelled()
        {
            return new()
            {
                Id = 5,
                SourceLabels =
                [
                    Assigned(1, "Stage", "Prod", 0), Assigned(3, "OS", "Linux", 0), Assigned(2, "Stage", "Test", 1)
                ]
            };
        }

        private static ConnectionLabel Assigned(long id, string key, string value, int andGroup)
        {
            return new() { LabelId = id, AndGroup = andGroup, Label = new() { Id = id, Value = value, Key = new() { Name = key } } };
        }

        private static ModellingConnectionHandler CreateHandler(SimulatedUserConfig userConfig, ModellingConnection connection, ApiConnection? api = null)
        {
            List<ModellingConnection> connections = [connection];
            return new ModellingConnectionHandler(api ?? new SimulatedApiConnection(), userConfig, Application, connections, connection, false, false,
                DefaultInit.DoNothing, DefaultInit.DoNothing, true);
        }

        private static async Task<ModellingConnectionHandler> CreateHandlerWithChoices(SimulatedUserConfig userConfig)
        {
            List<LabelValue> choices = [.. Labelled().SourceLabels.Select(label => label.Label)];
            choices.Add(new() { Id = 4, Value = "DMZ", Key = new() { Name = "Zone" } });
            ModellingConnectionHandler handler = CreateHandler(userConfig, Labelled(), new LabelChoicesApiConnection(choices));
            handler.LoadStoredLabels();
            await handler.LoadSelectableLabels();
            return handler;
        }

        private static BunitContext CreateContext(out SimulatedUserConfig userConfig)
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            userConfig = new SimulatedUserConfig { LabelBasedModelling = true };
            context.Services.AddSingleton<UserConfig>(userConfig);
            context.Services.AddSingleton<DomEventService>();
            context.Services.AddSingleton<KeyboardInputService>(new KeyboardInputService());
            return context;
        }

        private sealed class LabelChoicesApiConnection(List<LabelValue> choices) : SimulatedApiConnection
        {
            public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                object answer = query == LabellingQueries.getModellingLabels ? choices : (List<LabelValue>)[];
                return Task.FromResult((QueryResponseType)answer);
            }
        }
    }
}
