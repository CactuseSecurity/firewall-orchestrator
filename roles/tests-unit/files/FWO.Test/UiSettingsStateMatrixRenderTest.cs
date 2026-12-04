using Bunit;
using Bunit.TestDoubles;
using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services.Workflow;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Reflection;

namespace FWO.Test;

/// <summary>
/// Renders the settings page of the state matrix with an active and an inactive configuration, transition groups and a
/// derived state, and uses its buttons and dialogs, also when the database refuses a change. The configuration dialogs are
/// stubbed; their callbacks are invoked.
/// </summary>
[TestFixture]
internal sealed class UiSettingsStateMatrixRenderTest
{
    private const int kDraft = 0;
    private const int kApproved = 49;
    private const int kDone = 99;
    private const int kRequestGroupId = 101;
    private const int kApprovalGroupId = 102;
    private const int kSpareGroupId = 103;

    /// <summary>Request and approval are active; the request derives "Done" from "Approved".</summary>
    private const string kMatrix = """
        {"config_value":{
          "request":{"matrix":{"0":[49]},"derived_states":{"49":99},"lowest_input_state":0,"lowest_start_state":0,"lowest_end_state":49,"active":true},
          "approval":{"matrix":{"49":[99]},"derived_states":{},"lowest_input_state":49,"lowest_start_state":49,"lowest_end_state":99,"active":true}}}
        """;

    private static RecordingWorkflowApiConnection CreateApi()
    {
        RecordingWorkflowApiConnection apiConnection = new();
        apiConnection.Respond(RequestQueries.getStates, new List<WfState>
        {
            new() { Id = kDraft, Name = "Draft" },
            new() { Id = kApproved, Name = "Approved" },
            new() { Id = kDone, Name = "Done" }
        });
        apiConnection.Respond(RequestQueries.getWorkflowConfigurations, new List<WorkflowConfiguration>
        {
            new() { Id = 1, Name = "current", IsActive = true },
            new() { Id = 2, Name = "other" }
        });
        apiConnection.Respond(RequestQueries.getStateMatrixConfigurationByName, StateMatrixConfigurationTestHelper.FromLegacyJson(kMatrix));
        apiConnection.Respond(RequestQueries.getStateMatrixTransitionGroups, new List<StateMatrixTransitionGroup>
        {
            new()
            {
                Id = kRequestGroupId, Name = "request transitions", Phase = "request", VisibilityGroupId = 1, Exclusive = true,
                VisibilityGroup = new WorkflowVisibilityGroup { Id = 1, Name = "approvers only" },
                PhaseMatrixUsages = [new() { PhaseMatrixId = 1, SortOrder = 0 }]
            },
            new()
            {
                Id = kApprovalGroupId, Name = "approval transitions", Phase = "approval",
                PhaseMatrixUsages = [new() { PhaseMatrixId = 2, SortOrder = 0 }, new() { PhaseMatrixId = 9, SortOrder = 0 }]
            },
            new() { Id = kSpareGroupId, Name = "spare transitions", Phase = "request" }
        });
        apiConnection.Respond(RequestQueries.getWorkflowConfigurationPhaseMappings, new List<WorkflowConfigurationPhase>());
        apiConnection.Respond(RequestQueries.deleteWorkflowConfiguration, new ReturnId { AffectedRows = 1 });
        apiConnection.Respond(RequestQueries.linkStateMatrixTransitionGroup, new ReturnId { AffectedRows = 1 });
        apiConnection.Respond(RequestQueries.unlinkStateMatrixTransitionGroup, new ReturnId { AffectedRows = 1 });
        apiConnection.Respond(RequestQueries.deleteStateMatrixTransitionGroup, new ReturnId { AffectedRows = 1 });
        return apiConnection;
    }

    private static BunitContext CreateContext(ApiConnection apiConnection, string role = Roles.Admin)
    {
        BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        SimulatedUserConfig userConfig = new() { ModIconify = false, ReqAvailableTaskTypes = "[0,2]", User = { Roles = [role] } };
        BunitAuthorizationContext authorization = context.AddAuthorization();
        authorization.SetAuthorized("admin");
        authorization.SetRoles(role);
        context.Services.AddLocalization();
        context.Services.AddSingleton(apiConnection);
        context.Services.AddSingleton<UserConfig>(userConfig);
        context.Services.AddSingleton<GlobalConfig>(new SimulatedGlobalConfig());
        context.Services.AddScoped<DomEventService>();
        context.ComponentFactories.AddStub<EditWorkflowVisibilityGroups>();
        context.ComponentFactories.AddStub<EditStateMatrixTransitionGroups>();
        context.ComponentFactories.AddStub<AddWorkflowConfiguration>();
        context.ComponentFactories.AddStub<TransferWorkflowConfiguration>();
        context.ComponentFactories.AddStub<Confirm>();
        context.ComponentFactories.AddStub<ConfirmDelete>();
        context.ComponentFactories.AddStub<Loading>();
        return context;
    }

    private static IRenderedComponent<SettingsStateMatrix> RenderPage(BunitContext context, List<string>? messages = null)
    {
        Action<Exception?, string, string, bool> displayMessage = (_, title, _, _) => messages?.Add(title);
        return context.Render<CascadingValue<Action<Exception?, string, string, bool>>>(parameters => parameters
            .Add(parameter => parameter.Value, displayMessage)
            .AddChildContent<SettingsStateMatrix>())
            .FindComponent<SettingsStateMatrix>();
    }

    private static UserConfig Texts(BunitContext context) => context.Services.GetRequiredService<UserConfig>();

    private static List<AngleSharp.Dom.IElement> Buttons(IRenderedComponent<SettingsStateMatrix> page, UserConfig userConfig, string key) =>
        [.. page.FindAll("button").Where(button => button.TextContent.Trim() == userConfig.GetText(key))];

    private static Task Click(IRenderedComponent<SettingsStateMatrix> page, UserConfig userConfig, string key, int index = 0) =>
        Buttons(page, userConfig, key)[index].ClickAsync(new());

    private static T Member<T>(SettingsStateMatrix page, string name) => UiRequestWorkflowTest.GetMember<T>(page, name);

    private static Task Invoke(IRenderedComponent<SettingsStateMatrix> page, string methodName, params object[] args) =>
        page.InvokeAsync(async () =>
        {
            object? result = typeof(SettingsStateMatrix).GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(page.Instance, args);
            if (result is Task task)
            {
                await task;
            }
        });

    /// <summary>Runs the action of the confirmation stub with the given title.</summary>
    private static Task ConfirmAction<TConfirm>(IRenderedComponent<SettingsStateMatrix> page, string title) where TConfirm : IComponent
    {
        Stub<TConfirm> stub = page.FindComponents<Stub<TConfirm>>()
            .Select(component => component.Instance)
            .Single(component => (string)component.Parameters["Title"]! == title);
        return page.InvokeAsync(() => ((Func<Task>)stub.Parameters["PerformAction"]!)());
    }

    private static GlobalStateMatrix Matrix(SettingsStateMatrix page) => Member<GlobalStateMatrix>(page, "actStateMatrix");

    /// <summary>Opens every dropdown of the given element type, so their choices are rendered.</summary>
    private static async Task OpenDropdowns<TElement>(IRenderedComponent<SettingsStateMatrix> page)
    {
        foreach (IRenderedComponent<Dropdown<TElement>> dropdown in page.FindComponents<Dropdown<TElement>>())
        {
            await page.InvokeAsync(() => dropdown.Find("input").Focus());
        }
    }

    [Test]
    public async Task Page_ShowsTheActivePhasesWithTransitionGroupsDerivedStatesAndSpecialStates()
    {
        await using BunitContext context = CreateContext(CreateApi());

        IRenderedComponent<SettingsStateMatrix> page = RenderPage(context);
        await OpenDropdowns<int>(page);
        await OpenDropdowns<WfTaskType>(page);
        await OpenDropdowns<PhaseVisibilityMode>(page);
        await OpenDropdowns<PromotionMode>(page);
        string markup = page.Markup;

        Assert.Multiple(() =>
        {
            Assert.That(markup, Does.Contain("request transitions").And.Contain("approvers only").And.Contain("approval transitions"));
            Assert.That(markup, Does.Contain("Approved (49)").And.Contain("Done (99)"));
            Assert.That(markup, Does.Contain(Texts(context).GetText("active")));
            // only the request group is used by a single phase and may be deleted
            Assert.That(Buttons(page, Texts(context), "delete"), Has.Count.EqualTo(2));
            Assert.That(page.FindComponents<Dropdown<PromotionMode>>(), Has.Count.EqualTo(1));
            Assert.That(page.FindComponents<Dropdown<PhaseVisibilityMode>>(), Has.Count.EqualTo(2));
            Assert.That(Buttons(page, Texts(context), "save"), Is.Empty);
        });
    }

    [Test]
    public async Task Page_ShowsTheLoadingIndicatorWithoutCompleteMatrix()
    {
        RecordingWorkflowApiConnection apiConnection = CreateApi();
        apiConnection.FailOnCall(RequestQueries.getStateMatrixConfigurationByName, 1);
        await using BunitContext context = CreateContext(apiConnection);
        List<string> messages = [];

        IRenderedComponent<SettingsStateMatrix> page = RenderPage(context, messages);

        Assert.Multiple(() =>
        {
            Assert.That(page.FindComponents<Stub<Loading>>(), Has.Count.EqualTo(1));
            Assert.That(messages, Does.Contain(Texts(context).GetText("fetch_data")));
        });
    }

    [Test]
    public async Task ToolbarButtons_OpenTheConfigurationDialogs()
    {
        await using BunitContext context = CreateContext(CreateApi());
        IRenderedComponent<SettingsStateMatrix> page = RenderPage(context);
        UserConfig texts = Texts(context);

        await page.FindAll("button.btn-warning")[0].ClickAsync(new());
        await page.FindAll("button.btn-warning")[1].ClickAsync(new());
        await Click(page, texts, "export_configuration");
        bool exportMode = !page.FindComponent<Stub<TransferWorkflowConfiguration>>().Instance.Parameters.Get(dialog => dialog.ImportMode);
        await Click(page, texts, "import_configuration");
        await Click(page, texts, "add_configuration");

        Assert.Multiple(() =>
        {
            Assert.That(page.FindComponent<Stub<EditWorkflowVisibilityGroups>>().Instance.Parameters.Get(dialog => dialog.Display), Is.True);
            Assert.That(page.FindComponent<Stub<EditStateMatrixTransitionGroups>>().Instance.Parameters.Get(dialog => dialog.TransitionGroupIdToEdit), Is.Null);
            Assert.That(exportMode, Is.True);
            Assert.That(page.FindComponent<Stub<TransferWorkflowConfiguration>>().Instance.Parameters.Get(dialog => dialog.ImportMode), Is.True);
            Assert.That(page.FindComponent<Stub<AddWorkflowConfiguration>>().Instance.Parameters.Get(dialog => dialog.Display), Is.True);
        });
    }

    [Test]
    public async Task InactiveConfiguration_IsActivatedAndDeletedByItsButtons()
    {
        RecordingWorkflowApiConnection apiConnection = CreateApi();
        await using BunitContext context = CreateContext(apiConnection);
        List<string> messages = [];
        IRenderedComponent<SettingsStateMatrix> page = RenderPage(context, messages);
        UserConfig texts = Texts(context);
        await Invoke(page, "ChangeConfiguration", 2);
        page.Render();

        await Click(page, texts, "delete");
        bool deleteRequested = Member<bool>(page.Instance, "DeleteConfigurationMode");
        await Click(page, texts, "set_active");

        Assert.Multiple(() =>
        {
            Assert.That(deleteRequested, Is.True);
            Assert.That(apiConnection.Calls.Select(call => call.Query), Does.Contain(RequestQueries.setActiveWorkflowConfiguration));
            Assert.That(Member<List<WorkflowConfiguration>>(page.Instance, "workflowConfigurations").Single(configuration => configuration.IsActive).Id, Is.EqualTo(2));
            Assert.That(messages, Does.Contain(texts.GetText("save_settings")));
        });
    }

    [Test]
    public async Task InactiveConfiguration_ReportsRefusedActivationAndDeletion()
    {
        RecordingWorkflowApiConnection apiConnection = CreateApi();
        apiConnection.FailOnCall(RequestQueries.setActiveWorkflowConfiguration, 1);
        apiConnection.FailOnCall(RequestQueries.getWorkflowConfigurationPhaseMappings, 1);
        await using BunitContext context = CreateContext(apiConnection);
        List<string> messages = [];
        IRenderedComponent<SettingsStateMatrix> page = RenderPage(context, messages);
        UserConfig texts = Texts(context);
        await Invoke(page, "ChangeConfiguration", 2);

        await Invoke(page, "SetSelectedConfigurationActive");
        await ConfirmAction<ConfirmDelete>(page, texts.GetText("delete_configuration"));

        Assert.That(messages, Is.EqualTo(new List<string> { texts.GetText("save_settings"), texts.GetText("delete_configuration") }));
    }

    [Test]
    public async Task TransitionGroupRows_EditUnlinkAndDeleteTheGroup()
    {
        RecordingWorkflowApiConnection apiConnection = CreateApi();
        await using BunitContext context = CreateContext(apiConnection);
        IRenderedComponent<SettingsStateMatrix> page = RenderPage(context);
        UserConfig texts = Texts(context);

        await Click(page, texts, "edit");
        int? editedGroup = page.FindComponent<Stub<EditStateMatrixTransitionGroups>>().Instance.Parameters.Get(dialog => dialog.TransitionGroupIdToEdit);
        await Click(page, texts, "remove");
        bool unlinkRequested = Member<bool>(page.Instance, "UnlinkTransitionGroupMode");
        await ConfirmAction<ConfirmDelete>(page, texts.GetText("unlink_transition_group"));
        await Click(page, texts, "delete");
        bool deleteRequested = Member<bool>(page.Instance, "DeleteTransitionGroupMode");
        await ConfirmAction<ConfirmDelete>(page, texts.GetText("delete_transition_group"));

        Assert.Multiple(() =>
        {
            Assert.That(editedGroup, Is.EqualTo(kRequestGroupId));
            Assert.That(unlinkRequested, Is.True);
            Assert.That(deleteRequested, Is.True);
            Assert.That(apiConnection.Calls.Select(call => call.Query),
                Does.Contain(RequestQueries.unlinkStateMatrixTransitionGroup).And.Contain(RequestQueries.deleteStateMatrixTransitionGroup));
        });
    }

    [Test]
    public async Task TransitionGroupRows_ReportRefusedUnlinkAndDeletion()
    {
        RecordingWorkflowApiConnection apiConnection = CreateApi();
        apiConnection.FailOnCall(RequestQueries.unlinkStateMatrixTransitionGroup, 1);
        apiConnection.FailOnCall(RequestQueries.deleteStateMatrixTransitionGroup, 1);
        await using BunitContext context = CreateContext(apiConnection);
        List<string> messages = [];
        IRenderedComponent<SettingsStateMatrix> page = RenderPage(context, messages);
        UserConfig texts = Texts(context);

        await Click(page, texts, "remove");
        await ConfirmAction<ConfirmDelete>(page, texts.GetText("unlink_transition_group"));
        await Click(page, texts, "delete");
        await ConfirmAction<ConfirmDelete>(page, texts.GetText("delete_transition_group"));

        Assert.That(messages, Is.EqualTo(new List<string> { texts.GetText("unlink_transition_group"), texts.GetText("delete_transition_group") }));
    }

    [Test]
    public async Task LinkPopup_LinksASpareGroupOrTellsThatNoneIsAvailable()
    {
        RecordingWorkflowApiConnection apiConnection = CreateApi();
        await using BunitContext context = CreateContext(apiConnection);
        IRenderedComponent<SettingsStateMatrix> page = RenderPage(context);
        UserConfig texts = Texts(context);

        await Click(page, texts, "link_transition_group", 0);
        await OpenDropdowns<int>(page);
        bool offersSpareGroup = page.Markup.Contains("spare transitions");
        await Click(page, texts, "link");
        bool closedAfterLinking = !Member<bool>(page.Instance, "LinkTransitionGroupMode");
        await Click(page, texts, "link_transition_group", 1);
        string approvalPopup = page.Markup;
        await page.FindAll("button.btn-secondary").Last(button => button.TextContent.Trim() == texts.GetText("cancel")).ClickAsync(new());
        bool closedByCancel = !Member<bool>(page.Instance, "LinkTransitionGroupMode");
        await Click(page, texts, "link_transition_group", 1);
        await page.FindAll("button.popup-close").First().ClickAsync(new());

        Assert.Multiple(() =>
        {
            Assert.That(offersSpareGroup, Is.True);
            Assert.That(closedAfterLinking, Is.True);
            Assert.That(apiConnection.Calls.Select(call => call.Query), Does.Contain(RequestQueries.linkStateMatrixTransitionGroup));
            Assert.That(approvalPopup, Does.Contain(texts.GetText("no_transition_groups_available")));
            Assert.That(closedByCancel, Is.True);
            Assert.That(Member<bool>(page.Instance, "LinkTransitionGroupMode"), Is.False);
        });
    }

    [Test]
    public async Task LinkPopup_ReportsARefusedLink()
    {
        RecordingWorkflowApiConnection apiConnection = CreateApi();
        apiConnection.FailOnCall(RequestQueries.linkStateMatrixTransitionGroup, 1);
        await using BunitContext context = CreateContext(apiConnection);
        List<string> messages = [];
        IRenderedComponent<SettingsStateMatrix> page = RenderPage(context, messages);
        UserConfig texts = Texts(context);
        await Click(page, texts, "link_transition_group", 0);

        await Click(page, texts, "link");

        Assert.Multiple(() =>
        {
            Assert.That(messages, Is.EqualTo(new List<string> { texts.GetText("link_transition_group") }));
            Assert.That(Member<bool>(page.Instance, "LinkTransitionGroupMode"), Is.True);
        });
    }

    [Test]
    public async Task DerivedStates_AreEditedRemovedAndAddedInTheEditor()
    {
        await using BunitContext context = CreateContext(CreateApi());
        IRenderedComponent<SettingsStateMatrix> page = RenderPage(context);
        UserConfig texts = Texts(context);
        Dictionary<int, int> derivedStates = Matrix(page.Instance).GlobalMatrix[WorkflowPhases.request].DerivedStates;

        // in the request phase the derived state row follows the transition group row
        AngleSharp.Dom.IElement editDerived = Buttons(page, texts, "edit")[1];
        await editDerived.ClickAsync(new());
        await OpenDropdowns<int>(page);
        string editorTitle = page.Markup;
        await Click(page, texts, "save");
        bool keptMapping = derivedStates[kApproved] == kDone;
        await Buttons(page, texts, "delete")[1].ClickAsync(new());
        bool removed = !derivedStates.ContainsKey(kApproved);
        bool offersSave = Buttons(page, texts, "save").Count == 1;
        await Click(page, texts, "add_derived_state", 0);
        await page.FindAll("button.popup-close").First().ClickAsync(new());
        bool closedByCloseButton = !Member<bool>(page.Instance, "EditDerivedStateMode");
        await Click(page, texts, "add_derived_state", 0);
        await page.FindAll("button.btn-secondary").Last(button => button.TextContent.Trim() == texts.GetText("cancel")).ClickAsync(new());

        Assert.Multiple(() =>
        {
            Assert.That(editorTitle, Does.Contain(texts.GetText("edit_derived_state")));
            Assert.That(keptMapping, Is.True);
            Assert.That(removed, Is.True);
            Assert.That(offersSave, Is.True);
            Assert.That(closedByCloseButton, Is.True);
            Assert.That(Member<bool>(page.Instance, "EditDerivedStateMode"), Is.False);
        });
    }

    [Test]
    public async Task DerivedStates_AreNotSavedOrAddedWithoutValidChoice()
    {
        await using BunitContext context = CreateContext(CreateApi());
        IRenderedComponent<SettingsStateMatrix> page = RenderPage(context);
        Dictionary<int, int> derivedStates = Matrix(page.Instance).GlobalMatrix[WorkflowPhases.request].DerivedStates;
        await Invoke(page, "AddDerivedState", WorkflowPhases.request);
        UiRequestWorkflowTest.SetMember(page.Instance, "selectedDerivedStateId", Member<int>(page.Instance, "selectedDerivedFromStateId"));

        await Invoke(page, "SaveDerivedState");
        bool unchanged = derivedStates.Count == 1;
        await Invoke(page, "CloseDerivedStateEditor");
        // every state derives to another one
        derivedStates[kDraft] = kApproved;
        derivedStates[kDone] = kDraft;
        await Invoke(page, "AddDerivedState", WorkflowPhases.request);

        Assert.Multiple(() =>
        {
            Assert.That(unchanged, Is.True);
            Assert.That(Member<bool>(page.Instance, "EditDerivedStateMode"), Is.False);
        });
    }

    [Test]
    public async Task UnsavedChanges_AreSavedAndARefusedSaveIsReported()
    {
        RecordingWorkflowApiConnection apiConnection = CreateApi();
        apiConnection.FailOnCall(RequestQueries.replaceStateMatrixConfiguration, 1);
        await using BunitContext context = CreateContext(apiConnection);
        List<string> messages = [];
        IRenderedComponent<SettingsStateMatrix> page = RenderPage(context, messages);
        UserConfig texts = Texts(context);
        Matrix(page.Instance).GlobalMatrix[WorkflowPhases.request].DerivedStates.Remove(kApproved);
        page.Render();

        await Click(page, texts, "save");
        bool confirmationRequested = Member<bool>(page.Instance, "SaveMatrixMode");
        await ConfirmAction<Confirm>(page, texts.GetText("save_settings"));

        Assert.Multiple(() =>
        {
            Assert.That(confirmationRequested, Is.True);
            Assert.That(messages, Is.EqualTo(new List<string> { texts.GetText("save_settings") }));
        });
    }

    [Test]
    public async Task UnsavedChanges_AreDiscardedBeforeAddingOrTransferringAConfiguration()
    {
        await using BunitContext context = CreateContext(CreateApi());
        IRenderedComponent<SettingsStateMatrix> page = RenderPage(context);
        UserConfig texts = Texts(context);
        Matrix(page.Instance).GlobalMatrix[WorkflowPhases.request].DerivedStates.Remove(kApproved);

        await Invoke(page, "OpenAddConfiguration");
        bool discardRequested = Member<bool>(page.Instance, "DiscardChangesMode");
        await ConfirmAction<Confirm>(page, texts.GetText("unsaved_changes"));
        bool addOpened = Member<bool>(page.Instance, "AddConfigurationMode");
        Matrix(page.Instance).GlobalMatrix[WorkflowPhases.request].DerivedStates.Remove(kApproved);
        await Invoke(page, "OpenConfigurationTransfer", true);
        await ConfirmAction<Confirm>(page, texts.GetText("unsaved_changes"));

        Assert.Multiple(() =>
        {
            Assert.That(discardRequested, Is.True);
            Assert.That(addOpened, Is.True);
            Assert.That(Member<bool>(page.Instance, "TransferConfigurationMode"), Is.True);
            Assert.That(Member<bool>(page.Instance, "transferImportMode"), Is.True);
            Assert.That(Matrix(page.Instance).GlobalMatrix[WorkflowPhases.request].DerivedStates, Does.ContainKey(kApproved));
        });
    }

    [Test]
    public async Task CreatedConfiguration_IsSelected()
    {
        await using BunitContext context = CreateContext(CreateApi());
        IRenderedComponent<SettingsStateMatrix> page = RenderPage(context);

        EventCallback<int> created = page.FindComponent<Stub<AddWorkflowConfiguration>>().Instance.Parameters.Get(dialog => dialog.ConfigurationCreated);
        await page.InvokeAsync(() => created.InvokeAsync(2));

        Assert.That(Member<int>(page.Instance, "selectedConfigurationId"), Is.EqualTo(2));
    }

    [Test]
    public async Task Navigation_WithUnsavedChangesWaitsForTheDiscardAndThenLeaves()
    {
        await using BunitContext context = CreateContext(CreateApi());
        IRenderedComponent<SettingsStateMatrix> page = RenderPage(context);
        UserConfig texts = Texts(context);
        NavigationManager navigationManager = context.Services.GetRequiredService<NavigationManager>();
        Matrix(page.Instance).GlobalMatrix[WorkflowPhases.request].DerivedStates.Remove(kApproved);

        await page.InvokeAsync(() => navigationManager.NavigateTo("/settings/other"));
        bool stayed = !navigationManager.Uri.EndsWith("/settings/other", StringComparison.Ordinal);
        bool discardRequested = Member<bool>(page.Instance, "DiscardChangesMode");
        await ConfirmAction<Confirm>(page, texts.GetText("unsaved_changes"));

        Assert.Multiple(() =>
        {
            Assert.That(stayed, Is.True);
            Assert.That(discardRequested, Is.True);
            Assert.That(navigationManager.Uri, Does.EndWith("/settings/other"));
        });
    }
}
