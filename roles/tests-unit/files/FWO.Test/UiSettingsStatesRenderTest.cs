using Bunit;
using Bunit.TestDoubles;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Reflection;

namespace FWO.Test;

/// <summary>
/// Renders the settings page of the workflow states and uses its buttons: editing, deleting and adding states, ordering,
/// adding and removing their actions, also when the database refuses a change.
/// </summary>
[TestFixture]
internal sealed class UiSettingsStatesRenderTest
{
    private const int kUsedStateId = 0;
    private const int kUnusedStateId = 7;
    private const int kDerivedStateId = 8;

    /// <summary>
    /// Serves states and actions and a state matrix using states 0 and 49, deriving 8 from 9; mutations succeed unless
    /// configured to fail.
    /// </summary>
    private sealed class StatesApiConnection(List<WfState> states, List<WfStateAction> actions) : SimulatedApiConnection
    {
        private const string kStateMatrix = """
            {"config_value":{"request":{"matrix":{"0":[49]},"derived_states":{"9":8},"lowest_input_state":0,"lowest_start_state":0,"lowest_end_state":49,"active":true}}}
            """;

        public List<string> Queries { get; } = [];
        public bool FailInitialization { get; set; }
        public int CreateStateAffectedRows { get; set; } = 1;
        public bool ThrowOnDelete { get; set; }
        public bool ThrowOnRemoveAction { get; set; }
        /// <summary>Holds back the sort order write with this number (counted from 1) until <see cref="SortOrderGate"/> opens.</summary>
        public int SortOrderGateOnCallNumber { get; set; }
        public TaskCompletionSource<bool>? SortOrderGate { get; set; }
        /// <summary>The sort order writes in the order they were sent.</summary>
        public List<(int ActionId, int SortOrder)> SortOrderWrites { get; } = [];

        public override async Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null,
            QueryChunkingOptions? chunkingOptions = null)
        {
            Queries.Add(query);
            if (FailInitialization)
            {
                throw new InvalidOperationException("api not available");
            }
            if (query == RequestQueries.updateStateActionSortOrder)
            {
                SortOrderWrites.Add((Variable(variables, "actionId"), Variable(variables, "sortOrder")));
                if (SortOrderGate != null && SortOrderWrites.Count == SortOrderGateOnCallNumber)
                {
                    await SortOrderGate.Task;
                }
            }
            object result = query switch
            {
                string q when q == RequestQueries.getActions => actions,
                string q when q == RequestQueries.getStates => states,
                string q when q == RequestQueries.getExtStates => new List<WfExtState>(),
                string q when q == RequestQueries.getActiveStateMatrixConfiguration => StateMatrixConfigurationTestHelper.FromLegacyJson(kStateMatrix),
                string q when q == RequestQueries.createState => new ReturnId { AffectedRows = CreateStateAffectedRows },
                string q when q == RequestQueries.updateState => new ReturnId { AffectedRows = 1 },
                string q when q == RequestQueries.deleteState && ThrowOnDelete => throw new InvalidOperationException("delete failed"),
                string q when q == RequestQueries.removeStateAction && ThrowOnRemoveAction => throw new InvalidOperationException("remove failed"),
                _ => new ReturnId { AffectedRows = 1 }
            };
            return (QueryResponseType)result;
        }

        private static int Variable(object? variables, string name)
        {
            return (int)variables!.GetType().GetProperty(name)!.GetValue(variables)!;
        }
    }

    private static List<WfStateAction> Actions() => [new() { Id = 1, Name = "first action" }, new() { Id = 2, Name = "second action" }, new() { Id = 3, Name = "third action" }];

    /// <summary>A used state with two actions and an unused state without actions.</summary>
    private static List<WfState> States(List<WfStateAction> actions) =>
    [
        new()
        {
            Id = kUsedStateId,
            Name = "Draft",
            Actions = [new() { SortOrder = 1, Action = actions[0] }, new() { SortOrder = 2, Action = actions[1] }]
        },
        new() { Id = kUnusedStateId, Name = "Unused" }
    ];

    private static BunitContext CreateContext(ApiConnection apiConnection, string role)
    {
        BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        SimulatedUserConfig userConfig = new() { ModIconify = false, User = { Roles = [role] } };
        BunitAuthorizationContext authorization = context.AddAuthorization();
        authorization.SetAuthorized("admin");
        authorization.SetRoles(role);
        context.Services.AddLocalization();
        context.Services.AddSingleton<ApiConnection>(apiConnection);
        context.Services.AddSingleton<UserConfig>(userConfig);
        context.Services.AddSingleton<GlobalConfig>(new SimulatedGlobalConfig());
        context.Services.AddScoped<FWO.Ui.Services.DomEventService>();
        context.ComponentFactories.AddStub<EditExtStates>();
        context.ComponentFactories.AddStub<Loading>();
        return context;
    }

    private static IRenderedComponent<SettingsStates> RenderPage(BunitContext context, List<string>? messages = null)
    {
        Action<Exception?, string, string, bool> displayMessage = (_, title, _, _) => messages?.Add(title);
        return context.Render<CascadingValue<Action<Exception?, string, string, bool>>>(parameters => parameters
            .Add(parameter => parameter.Value, displayMessage)
            .AddChildContent<SettingsStates>())
            .FindComponent<SettingsStates>();
    }

    private static UserConfig Texts(BunitContext context) => context.Services.GetRequiredService<UserConfig>();

    private static List<AngleSharp.Dom.IElement> Buttons(IRenderedComponent<SettingsStates> page, UserConfig userConfig, string key) =>
        [.. page.FindAll("button").Where(button => button.TextContent.Trim() == userConfig.GetText(key))];

    private static T Member<T>(SettingsStates page, string name) => UiRequestWorkflowTest.GetMember<T>(page, name);

    private static Task Invoke(IRenderedComponent<SettingsStates> page, string methodName, params object[] args) =>
        page.InvokeAsync(async () =>
        {
            object? result = typeof(SettingsStates).GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(page.Instance, args);
            if (result is Task task)
            {
                await task;
            }
        });

    [Test]
    public async Task SettingsStates_ShowsTheLoadingIndicatorAndReportsAFailingInitialization()
    {
        List<WfStateAction> actions = Actions();
        StatesApiConnection apiConnection = new(States(actions), actions) { FailInitialization = true };
        await using BunitContext context = CreateContext(apiConnection, Roles.Admin);
        List<string> messages = [];

        IRenderedComponent<SettingsStates> page = RenderPage(context, messages);

        Assert.Multiple(() =>
        {
            Assert.That(page.FindComponents<Stub<Loading>>(), Has.Count.EqualTo(1));
            Assert.That(messages, Is.EqualTo(new List<string> { Texts(context).GetText("fetch_data") }));
        });
    }

    [Test]
    public async Task SettingsStates_OffersTheDeletionOnlyForStatesNotUsedInTheStateMatrix()
    {
        List<WfStateAction> actions = Actions();
        List<WfState> states = States(actions);
        states.Add(new WfState { Id = kDerivedStateId, Name = "Derived" });
        await using BunitContext context = CreateContext(new StatesApiConnection(states, actions), Roles.Admin);

        IRenderedComponent<SettingsStates> page = RenderPage(context);
        List<int> usedStateIds = Member<List<int>>(page.Instance, "usedStateIds");
        await Buttons(page, Texts(context), "delete").Single().ClickAsync(new());

        Assert.Multiple(() =>
        {
            Assert.That(usedStateIds, Does.Contain(kUsedStateId).And.Contain(49).And.Contain(kDerivedStateId).And.Contain(9));
            Assert.That(Member<bool>(page.Instance, "DeleteStateMode"), Is.True);
            Assert.That(Member<WfState>(page.Instance, "actState").Id, Is.EqualTo(kUnusedStateId));
        });
    }

    [Test]
    public async Task SettingsStates_ReportsAFailingDeletionAndKeepsTheState()
    {
        List<WfStateAction> actions = Actions();
        List<WfState> states = States(actions);
        await using BunitContext context = CreateContext(new StatesApiConnection(states, actions) { ThrowOnDelete = true }, Roles.Admin);
        List<string> messages = [];
        IRenderedComponent<SettingsStates> page = RenderPage(context, messages);
        await Buttons(page, Texts(context), "delete").Single().ClickAsync(new());

        await Invoke(page, "DeleteState");

        Assert.Multiple(() =>
        {
            Assert.That(messages, Is.EqualTo(new List<string> { Texts(context).GetText("delete_state") }));
            Assert.That(Member<List<WfState>>(page.Instance, "states").Select(state => state.Id), Does.Contain(kUnusedStateId));
            Assert.That(Member<bool>(page.Instance, "DeleteStateMode"), Is.True);
        });
    }

    [Test]
    public async Task EditDialog_OrdersAndRemovesTheActionsOfTheState()
    {
        List<WfStateAction> actions = Actions();
        StatesApiConnection apiConnection = new(States(actions), actions);
        await using BunitContext context = CreateContext(apiConnection, Roles.Admin);
        IRenderedComponent<SettingsStates> page = RenderPage(context);
        await Buttons(page, Texts(context), "edit")[0].ClickAsync(new());

        // drag the first action row below the second one
        RowDragSimulation.DragRow(() => page.FindAll(".modal-body table tr.reorderable-row"), 0, 1);
        List<string> moved = [.. Member<WfState>(page.Instance, "actState").Actions.Select(action => action.Action.Name)];
        await Buttons(page, Texts(context), "remove")[0].ClickAsync(new());

        Assert.Multiple(() =>
        {
            Assert.That(moved, Is.EqualTo(new List<string> { "second action", "first action" }));
            Assert.That(Member<WfState>(page.Instance, "actState").Actions.Select(action => action.Action.Name), Is.EqualTo(new List<string> { "first action" }));
            Assert.That(apiConnection.Queries, Does.Contain(RequestQueries.updateStateActionSortOrder).And.Contain(RequestQueries.removeStateAction));
        });
    }

    [Test]
    public async Task EditDialog_ReportsAFailingRemovalOfAnAction()
    {
        List<WfStateAction> actions = Actions();
        await using BunitContext context = CreateContext(new StatesApiConnection(States(actions), actions) { ThrowOnRemoveAction = true }, Roles.Admin);
        List<string> messages = [];
        IRenderedComponent<SettingsStates> page = RenderPage(context, messages);
        await Buttons(page, Texts(context), "edit")[0].ClickAsync(new());

        await Buttons(page, Texts(context), "remove")[0].ClickAsync(new());

        Assert.Multiple(() =>
        {
            Assert.That(messages, Is.EqualTo(new List<string> { Texts(context).GetText("edit_state") }));
            Assert.That(Member<WfState>(page.Instance, "actState").Actions, Has.Count.EqualTo(2));
        });
    }

    [Test]
    public async Task SelectActionPopup_AddsTheSelectedActionAndCloses()
    {
        List<WfStateAction> actions = Actions();
        StatesApiConnection apiConnection = new(States(actions), actions);
        await using BunitContext context = CreateContext(apiConnection, Roles.Admin);
        IRenderedComponent<SettingsStates> page = RenderPage(context);
        await Buttons(page, Texts(context), "edit")[0].ClickAsync(new());

        await Buttons(page, Texts(context), "add_action").Single().ClickAsync(new());
        bool offersTheMissingAction = page.FindComponents<Dropdown<WfStateAction>>().Count == 1 && page.Markup.Contains("third action");
        await Buttons(page, Texts(context), "add").Single().ClickAsync(new());
        bool closedAfterAdding = !Member<bool>(page.Instance, "SelectActionMode");
        await Buttons(page, Texts(context), "add_action").Single().ClickAsync(new());

        Assert.Multiple(() =>
        {
            Assert.That(offersTheMissingAction, Is.True);
            Assert.That(closedAfterAdding, Is.True);
            Assert.That(Member<WfState>(page.Instance, "actState").Actions.Select(action => action.Action.Id), Is.EqualTo(new List<int> { 1, 2, 3 }));
            Assert.That(apiConnection.Queries, Does.Contain(RequestQueries.addStateAction));
            // all actions are used, so there is nothing left to select
            Assert.That(Member<bool>(page.Instance, "SelectActionMode"), Is.False);
        });
    }

    [Test]
    public async Task SelectActionPopup_ClosesByItsCloseAndCancelButtons()
    {
        List<WfStateAction> actions = Actions();
        await using BunitContext context = CreateContext(new StatesApiConnection(States(actions), actions), Roles.Admin);
        IRenderedComponent<SettingsStates> page = RenderPage(context);
        await Buttons(page, Texts(context), "edit")[0].ClickAsync(new());

        await Buttons(page, Texts(context), "add_action").Single().ClickAsync(new());
        // the select popup is the last one opened
        await page.FindAll("button.popup-close")[^1].ClickAsync(new());
        bool closedByCloseButton = !Member<bool>(page.Instance, "SelectActionMode");
        await Buttons(page, Texts(context), "add_action").Single().ClickAsync(new());
        await Buttons(page, Texts(context), "cancel").Last().ClickAsync(new());

        Assert.Multiple(() =>
        {
            Assert.That(closedByCloseButton, Is.True);
            Assert.That(Member<bool>(page.Instance, "SelectActionMode"), Is.False);
            Assert.That(Member<bool>(page.Instance, "EditStateMode"), Is.True);
        });
    }

    [Test]
    public async Task AuditorSeesSaveAndAddDisabled()
    {
        List<WfStateAction> actions = Actions();
        await using BunitContext context = CreateContext(new StatesApiConnection(States(actions), actions), Roles.Auditor);
        IRenderedComponent<SettingsStates> page = RenderPage(context);
        await Buttons(page, Texts(context), "edit")[0].ClickAsync(new());
        await Buttons(page, Texts(context), "add_action").Single().ClickAsync(new());

        Assert.Multiple(() =>
        {
            Assert.That(Buttons(page, Texts(context), "save").Single().HasAttribute("disabled"), Is.True);
            Assert.That(Buttons(page, Texts(context), "add").Single().HasAttribute("disabled"), Is.True);
        });
    }

    [Test]
    public async Task AuditorCannotDragTheActionsOfAState()
    {
        List<WfStateAction> actions = Actions();
        StatesApiConnection apiConnection = new(States(actions), actions);
        await using BunitContext context = CreateContext(apiConnection, Roles.Auditor);
        IRenderedComponent<SettingsStates> page = RenderPage(context);
        await Buttons(page, Texts(context), "edit")[0].ClickAsync(new());

        IReadOnlyList<AngleSharp.Dom.IElement> rows = page.FindAll(".modal-body table tbody tr");
        RowDragSimulation.DragRow(() => page.FindAll(".modal-body table tbody tr"), 0, 1);

        Assert.Multiple(() =>
        {
            Assert.That(rows, Has.Count.EqualTo(2));
            Assert.That(rows.Select(row => row.GetAttribute("draggable")), Is.All.EqualTo("false"));
            Assert.That(rows.Select(row => row.ClassList.Contains("reorderable-row")), Is.All.False);
            Assert.That(Member<WfState>(page.Instance, "actState").Actions.Select(action => action.Action.Name),
                Is.EqualTo(new List<string> { "first action", "second action" }));
            Assert.That(apiConnection.Queries, Does.Not.Contain(RequestQueries.updateStateActionSortOrder));
        });
    }

    [Test]
    public async Task EditDialog_BlocksFurtherChangesUntilTheNewOrderIsStored()
    {
        List<WfStateAction> actions = Actions();
        List<WfState> states =
        [
            new()
            {
                Id = kUsedStateId,
                Name = "Draft",
                Actions = [.. actions.Select((action, index) => new WfStateActionDataHelper { SortOrder = index + 1, Action = action })]
            }
        ];
        TaskCompletionSource<bool> gate = new();
        StatesApiConnection apiConnection = new(states, actions) { SortOrderGate = gate, SortOrderGateOnCallNumber = 2 };
        await using BunitContext context = CreateContext(apiConnection, Roles.Admin);
        IRenderedComponent<SettingsStates> page = RenderPage(context);
        await Buttons(page, Texts(context), "edit")[0].ClickAsync(new());
        IReadOnlyList<AngleSharp.Dom.IElement> Rows() => page.FindAll(".modal-body table tbody tr");

        // drag the first action to the end; its second write is held back
        RowDragSimulation.DragRow(Rows, 0, 2);
        List<string> draggedOrder = ActionNames(page);
        bool rowsDraggableWhileSaving = Rows().Any(row => row.GetAttribute("draggable") == "true");
        bool removeEnabledWhileSaving = Buttons(page, Texts(context), "remove").Any(button => !button.HasAttribute("disabled"));
        // a second drag and a removal while the first order is written must not start further writes
        RowDragSimulation.DragRow(Rows, 2, 1);
        await Buttons(page, Texts(context), "remove")[0].ClickAsync(new());
        List<string> orderWhileSaving = ActionNames(page);

        gate.SetResult(true);
        page.WaitForAssertion(() => Assert.That(Rows().All(row => row.GetAttribute("draggable") == "true"), Is.True));
        List<string> storedOrder = [.. apiConnection.SortOrderWrites
            .GroupBy(write => write.ActionId)
            .Select(writes => writes.Last())
            .OrderBy(write => write.SortOrder)
            .Select(write => actions.Single(action => action.Id == write.ActionId).Name)];

        Assert.Multiple(() =>
        {
            Assert.That(draggedOrder, Is.EqualTo(new List<string> { "second action", "third action", "first action" }));
            Assert.That(rowsDraggableWhileSaving, Is.False);
            Assert.That(removeEnabledWhileSaving, Is.False);
            Assert.That(orderWhileSaving, Is.EqualTo(draggedOrder));
            Assert.That(apiConnection.Queries, Does.Not.Contain(RequestQueries.removeStateAction));
            Assert.That(apiConnection.SortOrderWrites, Has.Count.EqualTo(3));
            Assert.That(storedOrder, Is.EqualTo(ActionNames(page)));
            Assert.That(Buttons(page, Texts(context), "remove").All(button => !button.HasAttribute("disabled")), Is.True);
        });
    }

    private static List<string> ActionNames(IRenderedComponent<SettingsStates> page)
    {
        return [.. Member<WfState>(page.Instance, "actState").Actions.Select(action => action.Action.Name)];
    }

    [Test]
    public async Task AddDialog_EntersTheIdOfTheNewStateAndReportsARefusedCreation()
    {
        List<WfStateAction> actions = Actions();
        await using BunitContext context = CreateContext(new StatesApiConnection(States(actions), actions) { CreateStateAffectedRows = 0 }, Roles.Admin);
        List<string> messages = [];
        IRenderedComponent<SettingsStates> page = RenderPage(context, messages);

        await Buttons(page, Texts(context), "add_state").Single().ClickAsync(new());
        bool entersId = page.FindAll(".modal-body input[type=number]").Count == 1;
        await Buttons(page, Texts(context), "save").Single().ClickAsync(new());

        Assert.Multiple(() =>
        {
            Assert.That(entersId, Is.True);
            Assert.That(messages, Has.Count.EqualTo(1));
            Assert.That(Member<bool>(page.Instance, "NewStatePersisted"), Is.False);
            Assert.That(Member<bool>(page.Instance, "EditStateMode"), Is.True);
        });
    }

    [Test]
    public async Task EditDialog_ReportsAStateDeletedInTheMeantime()
    {
        List<WfStateAction> actions = Actions();
        await using BunitContext context = CreateContext(new StatesApiConnection(States(actions), actions), Roles.Admin);
        List<string> messages = [];
        IRenderedComponent<SettingsStates> page = RenderPage(context, messages);
        await Invoke(page, "EditState", new WfState { Id = 55, Name = "gone" });
        page.Render();

        await Buttons(page, Texts(context), "save").Single().ClickAsync(new());

        Assert.That(messages, Has.Count.EqualTo(1));
    }

    [Test]
    public async Task AddActionToState_OfAStoredNewStateRemembersTheStoredAction()
    {
        List<WfStateAction> actions = Actions();
        await using BunitContext context = CreateContext(new StatesApiConnection(States(actions), actions), Roles.Admin);
        IRenderedComponent<SettingsStates> page = RenderPage(context);
        await Buttons(page, Texts(context), "add_state").Single().ClickAsync(new());
        UiRequestWorkflowTest.SetMember(page.Instance, "NewStatePersisted", true);
        UiRequestWorkflowTest.SetMember(page.Instance, "selectedAction", actions[2]);

        await Invoke(page, "AddActionToState");

        Assert.That(Member<HashSet<int>>(page.Instance, "persistedNewStateActionIds"), Does.Contain(3));
    }

    [Test]
    public async Task AddActionToState_WithoutSelectionReportsTheError()
    {
        List<WfStateAction> actions = Actions();
        await using BunitContext context = CreateContext(new StatesApiConnection(States(actions), actions), Roles.Admin);
        List<string> messages = [];
        IRenderedComponent<SettingsStates> page = RenderPage(context, messages);
        await Buttons(page, Texts(context), "edit")[0].ClickAsync(new());

        await Invoke(page, "AddActionToState");

        Assert.That(messages, Is.EqualTo(new List<string> { Texts(context).GetText("edit_state") }));
    }

    [Test]
    public async Task ExtStatesButtonOpensTheExternalStates()
    {
        List<WfStateAction> actions = Actions();
        await using BunitContext context = CreateContext(new StatesApiConnection(States(actions), actions), Roles.Admin);
        IRenderedComponent<SettingsStates> page = RenderPage(context);

        await page.FindAll("button.btn-warning").First(button => button.TextContent.Contains(Texts(context).GetText("ext_states"))).ClickAsync(new());

        Assert.That(page.FindComponent<Stub<EditExtStates>>().Instance.Parameters.Get(dialog => dialog.Display), Is.True);
    }
}
