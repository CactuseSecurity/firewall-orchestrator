using Bunit;
using FWO.Data;
using FWO.Data.Modelling;
using FWO.Services.Modelling;
using FWO.Ui.Pages.NetworkModelling;
using NUnit.Framework;

namespace FWO.Test
{
    internal partial class UiEditNetworkModellingComponentsTest
    {
        private const string kElementPayload = "<b>x</b>";
        private const string kQuotePayload = "a\"b";

        private static ModellingTimeObject SampleTimeObject() =>
            new() { Id = 4, Name = kElementPayload, StartDate = null, EndDate = new DateOnly(2030, 12, 31) };

        [Test]
        public async Task EditTimeObject_ShowsUsageAndIsReadOnlyForTimeObjectsOfOtherApps()
        {
            await using BunitContext context = CreateContext(out RecordingApiConnection apiConn, out SimulatedUserConfig userConfig);
            userConfig.User.Ownerships = [19];
            apiConn.TimeObjectUsage =
            [
                new() { Id = 1, Name = "own", AppId = 19, App = new FwoOwner { Id = 19, Name = "own app" } },
                new() { Id = 2, Name = kQuotePayload, AppId = 99, App = new FwoOwner { Id = 99, Name = kElementPayload } }
            ];
            ModellingTimeObjectHandler handler = new(apiConn, userConfig, new FwoOwner { Id = 19 }, (_, _, _, _) => { });
            await handler.Edit(SampleTimeObject());

            IRenderedComponent<EditTimeObject> component = context.Render<EditTimeObject>(parameters => parameters
                .Add(editor => editor.Display, true)
                .Add(editor => editor.Handler, handler));

            Assert.Multiple(() =>
            {
                Assert.That(component.Markup, Does.Contain("&lt;b&gt;x&lt;/b&gt;"));
                Assert.That(component.Markup, Does.Not.Contain(kElementPayload));
                Assert.That(component.Markup, Does.Contain("other_app"));
                Assert.That(component.Markup, Does.Contain("time_object_not_editable"));
                Assert.That(component.FindAll("input[type=date]").All(input => input.HasAttribute("disabled")), Is.True);
                Assert.That(component.FindAll("button.btn-primary"), Is.Empty);
            });
        }

        [Test]
        public async Task EditTimeObject_NewTimeObjectHasEditableDatesAndAGeneratedName()
        {
            await using BunitContext context = CreateContext(out RecordingApiConnection apiConn, out SimulatedUserConfig userConfig);
            ModellingTimeObjectHandler handler = new(apiConn, userConfig, new FwoOwner { Id = 19 }, (_, _, _, _) => { });
            handler.Create();

            IRenderedComponent<EditTimeObject> component = context.Render<EditTimeObject>(parameters => parameters
                .Add(editor => editor.Display, true)
                .Add(editor => editor.Handler, handler));

            Assert.Multiple(() =>
            {
                Assert.That(component.Markup, Does.Contain("generated_on_save"));
                Assert.That(component.Markup, Does.Contain("at_once"));
                Assert.That(component.FindAll("input[type=date]").Any(input => input.HasAttribute("disabled")), Is.False);
                Assert.That(component.FindAll("button.btn-primary"), Has.Count.EqualTo(1));
            });
            await Task.CompletedTask;
        }

        [Test]
        public async Task ConnTimeObject_ShowsAndRemovesTheTimeObjectOfTheConnection()
        {
            await using BunitContext context = CreateContext(out RecordingApiConnection apiConn, out SimulatedUserConfig userConfig);
            userConfig.ModTimeObjects = true;
            ModellingConnection connection = new() { Id = 3, Name = "conn", TimeObjectId = 4, TimeObject = SampleTimeObject() };
            ModellingConnectionHandler connHandler = CreateConnectionHandler(apiConn, userConfig, connection);
            int changedCalls = 0;

            IRenderedComponent<ConnTimeObject> component = context.Render<ConnTimeObject>(parameters => parameters
                .Add(slot => slot.ConnHandler, connHandler)
                .Add(slot => slot.ConnHandlerChanged, _ => changedCalls++));
            string markupWithTimeObject = component.Markup;
            await component.InvokeAsync(() => component.Find("button.btn-danger").Click());

            Assert.Multiple(() =>
            {
                Assert.That(markupWithTimeObject, Does.Contain("&lt;b&gt;x&lt;/b&gt;"));
                Assert.That(markupWithTimeObject, Does.Contain("at_once"));
                Assert.That(connHandler.ActConn.TimeObjectId, Is.Null);
                Assert.That(connHandler.ActConn.TimeObject, Is.Null);
                Assert.That(changedCalls, Is.EqualTo(1));
                Assert.That(component.Markup, Does.Contain("no_time_object"));
            });
        }

        [Test]
        public async Task ConnTimeObject_IsHiddenForInterfacesAndWithoutTheSwitch()
        {
            await using BunitContext context = CreateContext(out RecordingApiConnection apiConn, out SimulatedUserConfig userConfig);
            ModellingConnectionHandler connHandler = CreateConnectionHandler(apiConn, userConfig, new ModellingConnection { Id = 3, Name = "conn" });
            IRenderedComponent<ConnTimeObject> withoutSwitch = context.Render<ConnTimeObject>(parameters => parameters.Add(slot => slot.ConnHandler, connHandler));
            userConfig.ModTimeObjects = true;
            ModellingConnectionHandler interfaceHandler = CreateConnectionHandler(apiConn, userConfig, new ModellingConnection { Id = 4, Name = "int", IsInterface = true });
            IRenderedComponent<ConnTimeObject> forInterface = context.Render<ConnTimeObject>(parameters => parameters.Add(slot => slot.ConnHandler, interfaceHandler));

            Assert.Multiple(() =>
            {
                Assert.That(withoutSwitch.Markup.Trim(), Is.Empty);
                Assert.That(forInterface.Markup.Trim(), Is.Empty);
            });
        }

        [Test]
        public async Task EditConnTimeObjects_ListsTheTimeObjectsAndAssignsOneToTheConnection()
        {
            await using BunitContext context = CreateContext(out RecordingApiConnection apiConn, out SimulatedUserConfig userConfig);
            userConfig.ModTimeObjects = true;
            ModellingConnection connection = new() { Id = 3, Name = "conn" };
            ModellingConnectionHandler connHandler = CreateConnectionHandler(apiConn, userConfig, connection);
            ModellingTimeObjectHandler handler = new(apiConn, userConfig, new FwoOwner { Id = 19 }, (_, _, _, _) => { });
            await handler.Load();

            IRenderedComponent<EditConnTimeObjects> component = context.Render<EditConnTimeObjects>(parameters => parameters
                .Add(library => library.ConnHandler, connHandler)
                .Add(library => library.Handler, handler));
            await component.InvokeAsync(() => component.FindAll("button.btn-primary")[0].Click());

            Assert.Multiple(() =>
            {
                Assert.That(component.Markup, Does.Contain("20301231"));
                Assert.That(connHandler.ActConn.TimeObjectId, Is.EqualTo(4));
                Assert.That(connHandler.ActConn.TimeObject?.Name, Is.EqualTo("20301231"));
            });
        }

        [Test]
        public async Task EditConnTimeObjects_InTheOverviewOpensTheDialogsButGivesNoTimeObjectToAConnection()
        {
            await using BunitContext context = CreateContext(out RecordingApiConnection apiConn, out SimulatedUserConfig userConfig);
            userConfig.ModTimeObjects = true;
            ModellingConnectionHandler connHandler = CreateConnectionHandler(apiConn, userConfig, new ModellingConnection { Id = 3, Name = "conn" });
            ModellingTimeObjectHandler handler = new(apiConn, userConfig, new FwoOwner { Id = 19 }, (_, _, _, _) => { });
            await handler.Load();
            int handlerChangedCalls = 0;

            IRenderedComponent<EditConnTimeObjects> component = context.Render<EditConnTimeObjects>(parameters => parameters
                .Add(library => library.ConnHandler, connHandler)
                .Add(library => library.Handler, handler)
                .Add(library => library.OverviewMode, true)
                .Add(library => library.HandlerChanged, () => handlerChangedCalls++));
            await component.InvokeAsync(() => component.Find("button.btn-warning").Click());
            bool editOpened = handler.EditMode;
            handler.EditMode = false;
            await component.InvokeAsync(() => component.Find("button.btn-success").Click());

            Assert.Multiple(() =>
            {
                Assert.That(component.FindAll("button.btn-primary"), Is.Empty);
                Assert.That(editOpened, Is.True);
                Assert.That(handler.EditMode && handler.AddMode, Is.True);
                Assert.That(handlerChangedCalls, Is.EqualTo(2), "the parent shows the dialogs outside of the sidebar");
            });
        }

        [Test]
        public async Task EditTimeObject_ShowsThePreliminaryNameAndAnUnusedTimeObject()
        {
            await using BunitContext context = CreateContext(out RecordingApiConnection apiConn, out SimulatedUserConfig userConfig);
            ModellingTimeObjectHandler handler = new(apiConn, userConfig, new FwoOwner { Id = 19 }, (_, _, _, _) => { });
            await handler.Edit(new ModellingTimeObject { Id = 4, Name = "20301231", EndDate = new DateOnly(2030, 12, 31) });
            IRenderedComponent<EditTimeObject> unused = context.Render<EditTimeObject>(parameters => parameters
                .Add(editor => editor.Display, true)
                .Add(editor => editor.Handler, handler));
            string unusedMarkup = unused.Markup;

            handler.Create();
            handler.EndDate = new DateOnly(2031, 1, 31);
            await handler.RefreshSuggestions();
            IRenderedComponent<EditTimeObject> preview = context.Render<EditTimeObject>(parameters => parameters
                .Add(editor => editor.Display, true)
                .Add(editor => editor.Handler, handler));

            Assert.Multiple(() =>
            {
                Assert.That(unusedMarkup, Does.Contain("not_used_anywhere"));
                Assert.That(unusedMarkup, Does.Contain("start_date"));
                Assert.That(unusedMarkup, Does.Contain("end_date"));
                Assert.That(preview.Markup, Does.Contain("20310131 (preliminary)"));
            });
        }
    }
}
