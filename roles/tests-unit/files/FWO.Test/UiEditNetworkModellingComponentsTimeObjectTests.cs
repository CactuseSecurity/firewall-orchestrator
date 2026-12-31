using Bunit;
using FWO.Data;
using FWO.Data.Modelling;
using FWO.Services.Modelling;
using FWO.Ui.Pages.NetworkModelling;
using FWO.Test.Mocks;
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
            ModellingTimeObjectHandler handler = new(apiConn, userConfig, new FwoOwner { Id = 19 }, (_, _, _, _) => { },
                TimeObjectNameMiddlewareClient.WithNameService(apiConn, userConfig));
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
        public async Task EditTimeObject_NewTimeObjectStartsImmediatelyUntilTheBoxIsUnchecked()
        {
            await using BunitContext context = CreateContext(out RecordingApiConnection apiConn, out SimulatedUserConfig userConfig);
            ModellingTimeObjectHandler handler = new(apiConn, userConfig, new FwoOwner { Id = 19 }, (_, _, _, _) => { },
                TimeObjectNameMiddlewareClient.WithNameService(apiConn, userConfig));
            handler.Create();

            IRenderedComponent<EditTimeObject> component = context.Render<EditTimeObject>(parameters => parameters
                .Add(editor => editor.Display, true)
                .Add(editor => editor.Handler, handler));
            bool startLockedWhileImmediately = component.Find("#timeObjectStart").HasAttribute("disabled");
            bool boxChecked = component.Find("#timeObjectStartImmediately").HasAttribute("checked");
            await component.InvokeAsync(() => component.Find("#timeObjectStartImmediately").Change(false));

            Assert.Multiple(() =>
            {
                Assert.That(component.Markup, Does.Contain("generated_on_save"));
                Assert.That(component.Markup, Does.Contain("immediately"));
                Assert.That(boxChecked, Is.True);
                Assert.That(startLockedWhileImmediately, Is.True);
                Assert.That(handler.StartImmediately, Is.False);
                Assert.That(component.Find("#timeObjectStart").HasAttribute("disabled"), Is.False);
                Assert.That(component.Find("#timeObjectEnd").HasAttribute("disabled"), Is.False);
                Assert.That(component.FindAll("button.btn-primary"), Has.Count.EqualTo(1));
            });
        }

        [Test]
        public async Task EditTimeObject_MarksAnEndInThePast()
        {
            await using BunitContext context = CreateContext(out RecordingApiConnection apiConn, out SimulatedUserConfig userConfig);
            ModellingTimeObjectHandler handler = new(apiConn, userConfig, new FwoOwner { Id = 19 }, (_, _, _, _) => { },
                TimeObjectNameMiddlewareClient.WithNameService(apiConn, userConfig));
            handler.Create();

            IRenderedComponent<EditTimeObject> component = context.Render<EditTimeObject>(parameters => parameters
                .Add(editor => editor.Display, true)
                .Add(editor => editor.Handler, handler));
            bool markedWithoutEnd = component.FindAll("#timeObjectEndFeedback").Count > 0;
            handler.EndDate = new DateOnly(2000, 1, 31);
            component.Render();

            Assert.Multiple(() =>
            {
                Assert.That(markedWithoutEnd, Is.False);
                Assert.That(component.Find("#timeObjectEndFeedback").TextContent, Does.Contain("E9053"));
                Assert.That(component.Find("#timeObjectEnd").ClassList, Does.Contain("is-invalid"));
            });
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
                Assert.That(markupWithTimeObject, Does.Contain("until"));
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

        [TestCase(false, ModIntegrationMode.FullyIntegrated)]
        [TestCase(true, ModIntegrationMode.WorkflowNotifications)]
        public async Task ConnTimeObject_NotOfferedOnlyLetsAnExistingTimeObjectBeRemoved(bool timeObjects, ModIntegrationMode integrationMode)
        {
            await using BunitContext context = CreateContext(out RecordingApiConnection apiConn, out SimulatedUserConfig userConfig);
            userConfig.ModTimeObjects = timeObjects;
            userConfig.ModIntegrationMode = integrationMode;
            ModellingConnection connection = new() { Id = 3, Name = "conn", TimeObjectId = 4, TimeObject = SampleTimeObject() };
            ModellingConnectionHandler connHandler = CreateConnectionHandler(apiConn, userConfig, connection);
            ModellingConnectionHandler withoutTimeHandler = CreateConnectionHandler(apiConn, userConfig, new ModellingConnection { Id = 5, Name = "plain" });
            ModellingDnDContainer container = new() { TimeObjectElement = new ModellingTimeObject { Id = 5, Name = "20310131", EndDate = new DateOnly(2031, 1, 31) } };

            IRenderedComponent<ConnTimeObject> withTime = context.Render<ConnTimeObject>(parameters => parameters
                .Add(slot => slot.ConnHandler, connHandler)
                .Add(slot => slot.Container, container));
            IRenderedComponent<ConnTimeObject> withoutTime = context.Render<ConnTimeObject>(parameters => parameters.Add(slot => slot.ConnHandler, withoutTimeHandler));
            bool dropzone = withTime.FindAll(".dropzone").Count > 0;
            await withTime.InvokeAsync(() => withTime.Find("div[class='']").Drop());
            int? afterDrop = connHandler.ActConn.TimeObjectId;
            await withTime.InvokeAsync(() => withTime.Find("button.btn-danger").Click());

            Assert.Multiple(() =>
            {
                Assert.That(withoutTime.Markup.Trim(), Is.Empty, "no time object is offered");
                Assert.That(dropzone, Is.False);
                Assert.That(afterDrop, Is.EqualTo(4), "a dropped time object is ignored");
                Assert.That(connHandler.ActConn.TimeObjectId, Is.Null, "the time object from before can be removed");
            });
        }

        [Test]
        public async Task EditConnTimeObjects_ShowsButtonsForTheSelectedTimeObjectAndAssignsItToTheConnection()
        {
            await using BunitContext context = CreateContext(out RecordingApiConnection apiConn, out SimulatedUserConfig userConfig);
            userConfig.ModTimeObjects = true;
            ModellingConnection connection = new() { Id = 3, Name = "conn" };
            ModellingConnectionHandler connHandler = CreateConnectionHandler(apiConn, userConfig, connection);
            ModellingTimeObjectHandler handler = new(apiConn, userConfig, new FwoOwner { Id = 19 }, (_, _, _, _) => { },
                TimeObjectNameMiddlewareClient.WithNameService(apiConn, userConfig));
            await handler.Load();

            IRenderedComponent<EditConnTimeObjects> component = context.Render<EditConnTimeObjects>(parameters => parameters
                .Add(library => library.ConnHandler, connHandler)
                .Add(library => library.Handler, handler));
            int buttonsWithoutSelection = component.FindAll("button").Count;
            await component.InvokeAsync(() => component.Find(".draggable-item").Click());
            string markupWithSelection = component.Markup;
            await component.InvokeAsync(() => component.Find("button.btn-primary").Click());

            Assert.Multiple(() =>
            {
                Assert.That(component.Markup, Does.Contain("20301231"));
                Assert.That(buttonsWithoutSelection, Is.EqualTo(1), "only adding needs no selection");
                Assert.That(markupWithSelection, Does.Contain("edit_time_object"));
                Assert.That(markupWithSelection, Does.Contain("remove_time_object_from_list"), "a time object of another app is only removed from the list");
                Assert.That(markupWithSelection, Does.Not.Contain("delete_time_object"));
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
            ModellingTimeObjectHandler handler = new(apiConn, userConfig, new FwoOwner { Id = 19 }, (_, _, _, _) => { },
                TimeObjectNameMiddlewareClient.WithNameService(apiConn, userConfig));
            await handler.Load();
            int handlerChangedCalls = 0;

            IRenderedComponent<EditConnTimeObjects> component = context.Render<EditConnTimeObjects>(parameters => parameters
                .Add(library => library.ConnHandler, connHandler)
                .Add(library => library.Handler, handler)
                .Add(library => library.OverviewMode, true)
                .Add(library => library.HandlerChanged, () => handlerChangedCalls++));
            await component.InvokeAsync(() => component.Find(".draggable-item").Click());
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
            ModellingTimeObjectHandler handler = new(apiConn, userConfig, new FwoOwner { Id = 19 }, (_, _, _, _) => { },
                TimeObjectNameMiddlewareClient.WithNameService(apiConn, userConfig));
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

        [Test]
        public async Task ConnTimeObject_DroppedTimeObjectReplacesTheOneOfTheConnection()
        {
            await using BunitContext context = CreateContext(out RecordingApiConnection apiConn, out SimulatedUserConfig userConfig);
            userConfig.ModTimeObjects = true;
            ModellingConnection connection = new() { Id = 3, Name = "conn", TimeObjectId = 4, TimeObject = SampleTimeObject() };
            ModellingConnectionHandler connHandler = CreateConnectionHandler(apiConn, userConfig, connection);
            ModellingDnDContainer container = new() { TimeObjectElement = new ModellingTimeObject { Id = 5, Name = "20310131", EndDate = new DateOnly(2031, 1, 31) } };
            int changedCalls = 0;

            IRenderedComponent<ConnTimeObject> component = context.Render<ConnTimeObject>(parameters => parameters
                .Add(slot => slot.ConnHandler, connHandler)
                .Add(slot => slot.Container, container)
                .Add(slot => slot.ConnHandlerChanged, _ => changedCalls++));
            await component.InvokeAsync(() => component.Find(".dropzone").Drop());

            Assert.Multiple(() =>
            {
                Assert.That(connHandler.ActConn.TimeObjectId, Is.EqualTo(5));
                Assert.That(connHandler.ActConn.TimeObject?.Name, Is.EqualTo("20310131"));
                Assert.That(container.TimeObjectElement, Is.Null);
                Assert.That(changedCalls, Is.EqualTo(1));
            });
        }

        [Test]
        public async Task ConnTimeObject_IgnoresDropsWithoutTimeObject()
        {
            await using BunitContext context = CreateContext(out RecordingApiConnection apiConn, out SimulatedUserConfig userConfig);
            userConfig.ModTimeObjects = true;
            ModellingConnection connection = new() { Id = 3, Name = "conn", TimeObjectId = 4, TimeObject = SampleTimeObject() };
            ModellingConnectionHandler connHandler = CreateConnectionHandler(apiConn, userConfig, connection);
            ModellingDnDContainer container = new() { SvcElements = [new ModellingService { Id = 1, Name = "ssh" }] };

            IRenderedComponent<ConnTimeObject> component = context.Render<ConnTimeObject>(parameters => parameters
                .Add(slot => slot.ConnHandler, connHandler)
                .Add(slot => slot.Container, container));
            await component.InvokeAsync(() => component.Find(".dropzone").Drop());

            Assert.Multiple(() =>
            {
                Assert.That(connHandler.ActConn.TimeObjectId, Is.EqualTo(4));
                Assert.That(container.SvcElements, Is.Empty, "the dragged objects are dropped");
            });
        }

        [Test]
        public async Task EditTimeObject_NamesTheTimeObjectThatIsTakenOverAndListsTheUsageInATable()
        {
            await using BunitContext context = CreateContext(out RecordingApiConnection apiConn, out SimulatedUserConfig userConfig);
            apiConn.TimeObjectUsage = [new() { Id = 1, Name = "conn", AppId = 19, App = new FwoOwner { Id = 19, Name = "own app" } }];
            ModellingTimeObjectHandler handler = new(apiConn, userConfig, new FwoOwner { Id = 19 }, (_, _, _, _) => { },
                TimeObjectNameMiddlewareClient.WithNameService(apiConn, userConfig));
            await handler.Edit(SampleTimeObject());
            IRenderedComponent<EditTimeObject> used = context.Render<EditTimeObject>(parameters => parameters
                .Add(editor => editor.Display, true)
                .Add(editor => editor.Handler, handler));
            int usageRows = used.FindAll("table tbody tr").Count;

            apiConn.TimeObjectsByEndDate =
            [
                new() { Id = 7, Name = "20311231", EndDate = new DateOnly(2031, 12, 31) },
                new() { Id = 8, Name = "20311231_2", StartDate = new DateOnly(2031, 7, 1), EndDate = new DateOnly(2031, 12, 31) }
            ];
            handler.Create();
            handler.EndDate = new DateOnly(2031, 12, 31);
            await handler.RefreshSuggestions();
            IRenderedComponent<EditTimeObject> takeOver = context.Render<EditTimeObject>(parameters => parameters
                .Add(editor => editor.Display, true)
                .Add(editor => editor.Handler, handler));

            Assert.Multiple(() =>
            {
                Assert.That(usageRows, Is.EqualTo(1));
                Assert.That(takeOver.Markup, Does.Contain("time_object_taken_over 20311231"));
                Assert.That(takeOver.Markup, Does.Not.Contain("(preliminary)"));
                Assert.That(takeOver.Markup, Does.Contain("time_object_taken_over_on_save"), "saving takes over the one with the same period");
                Assert.That(takeOver.FindAll("button").Count(button => button.InnerHtml.Contains("take_over")), Is.EqualTo(1),
                    "only the one with another start can be taken over by button");
            });
        }
    }
}
