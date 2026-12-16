using AngleSharp.Dom;
using Bunit;
using FWO.Api.Client;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data.Workflow;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Collections;
using System.Reflection;

namespace FWO.Test;

[TestFixture]
internal sealed class UiTaskListColumnsConfigPopupTest
{
    private const string kAccess = nameof(TaskListTable.Access);
    private const WorkflowPhases kPhase = WorkflowPhases.planning;
    private const string kRowSelector = ".task-list-columns-config-row";

    private SimulatedUserConfig userConfig = new();
    private RecordingSettingsApiConn apiConnection = new();
    private bool display;
    private string? savedValue;

    [SetUp]
    public void SetUp()
    {
        userConfig = new SimulatedUserConfig();
        userConfig.User.Roles = [Roles.Admin];
        apiConnection = new RecordingSettingsApiConn();
        display = true;
        savedValue = null;
    }

    /// <summary>Fails every query, e.g. the save of the layout.</summary>
    private sealed class FailingApiConn : SimulatedApiConnection
    {
        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null,
            QueryChunkingOptions? chunkingOptions = null)
        {
            throw new InvalidOperationException("api not available");
        }
    }

    private BunitContext CreateContext(ApiConnection? api = null)
    {
        BunitContext context = new();
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddSingleton<UserConfig>(userConfig);
        context.Services.AddSingleton<ApiConnection>(api ?? apiConnection);
        context.Services.AddSingleton<GlobalConfig>(new SimulatedGlobalConfig());
        context.Services.AddSingleton<DomEventService>();
        return context;
    }

    private IRenderedComponent<TaskListColumnsConfigPopup> RenderPopup(BunitContext context, string configValue = "", WorkflowPhases phase = kPhase)
    {
        return context.Render<TaskListColumnsConfigPopup>(parameters => parameters
            .Add(p => p.Display, true)
            .Add(p => p.Phase, phase)
            .Add(p => p.DisplayChanged, EventCallback.Factory.Create<bool>(this, value => display = value))
            .Add(p => p.ConfigValue, configValue)
            .Add(p => p.ConfigValueChanged, EventCallback.Factory.Create<string>(this, value => savedValue = value)));
    }

    private static List<IElement> Rows(IRenderedComponent<TaskListColumnsConfigPopup> popup) => [.. popup.FindAll(kRowSelector)];

    private IElement RowOf(IRenderedComponent<TaskListColumnsConfigPopup> popup, string textKey) =>
        Rows(popup).First(row => row.Children[1].TextContent.Trim() == userConfig.GetText(textKey));

    /// <summary>Returns the secondary button showing the icon, e.g. the default or the cancel button of the footer.</summary>
    private static IElement FooterButton(IRenderedComponent<TaskListColumnsConfigPopup> popup, string icon)
    {
        string iconSelector = "." + string.Join('.', icon.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return popup.FindAll("button.btn.btn-secondary").First(button => button.QuerySelector(iconSelector) != null);
    }

    private static List<string> DefaultAccessKeys() => [.. TaskListColumnLayout.AllColumns(kPhase, TaskListTable.Access).Select(column => column.Key)];

    private static TaskListPhaseColumnConfig SavedPhase(string? savedValue, WorkflowPhases phase = kPhase) =>
        TaskListColumnConfig.Parse(savedValue).ForPhase(phase);

    [Test]
    public async Task Popup_ShowsTheAccessColumnsInDefaultOrderAndLocksColumnsWithRequestInformationOnly()
    {
        await using BunitContext context = CreateContext();

        IRenderedComponent<TaskListColumnsConfigPopup> popup = RenderPopup(context);

        List<IElement> rows = Rows(popup);
        IElement zoneCheckbox = RowOf(popup, "source_zone").QuerySelector("input[type=checkbox]")!;
        IElement sourceCheckbox = RowOf(popup, "source").QuerySelector("input[type=checkbox]")!;
        Assert.Multiple(() =>
        {
            Assert.That(rows, Has.Count.EqualTo(DefaultAccessKeys().Count));
            Assert.That(rows[0].Children[1].TextContent.Trim(), Is.EqualTo(userConfig.GetText(TaskListColumnLayout.AllColumns(kPhase, TaskListTable.Access)[0].TextKey)));
            Assert.That(rows[0].QuerySelectorAll("button")[0].HasAttribute("disabled"), Is.True);
            Assert.That(rows[^1].QuerySelectorAll("button")[1].HasAttribute("disabled"), Is.True);
            Assert.That(zoneCheckbox.HasAttribute("disabled"), Is.True);
            Assert.That(zoneCheckbox.HasAttribute("checked"), Is.True);
            Assert.That(sourceCheckbox.HasAttribute("disabled"), Is.False);
            Assert.That(popup.Markup, Does.Contain(userConfig.GetText("hide_in_impl_view")));
        });
    }

    [Test]
    public async Task Popup_SavesTheChangedOrderAndHiddenColumnsAsDefaultOfAllUsers()
    {
        await using BunitContext context = CreateContext();
        IRenderedComponent<TaskListColumnsConfigPopup> popup = RenderPopup(context);
        List<string> defaultKeys = DefaultAccessKeys();

        Rows(popup)[0].QuerySelectorAll("button")[1].Click();
        RowOf(popup, "owner").QuerySelector("input[type=checkbox]")!.Change(true);
        popup.Find("button.btn.btn-primary").Click();

        TaskListTableColumnConfig saved = SavedPhase(savedValue).ForTable(kAccess);
        Assert.Multiple(() =>
        {
            Assert.That(display, Is.False);
            Assert.That(apiConnection.UpsertConfigCallCount, Is.EqualTo(1));
            Assert.That(apiConnection.LastUpsertConfigItems.Single(item => item.Key == "reqTaskListColumns").Value, Is.EqualTo(savedValue));
            Assert.That(saved.Order[0], Is.EqualTo(defaultKeys[1]));
            Assert.That(saved.Order[1], Is.EqualTo(defaultKeys[0]));
            Assert.That(saved.HiddenInImplementationView, Is.EqualTo(new List<string> { ApprovalTaskListRowBuilder.kOwner }));
            Assert.That(SavedPhase(savedValue).Tables.Keys, Is.EquivalentTo(Enum.GetNames<TaskListTable>()));
            Assert.That(TaskListColumnConfig.Parse(savedValue).Phases.Keys, Is.EquivalentTo(new[] { kPhase.ToString() }));
        });
    }

    [Test]
    public async Task Popup_LoadsTheConfiguredLayoutAndRestoresTheDefaultOfTheTable()
    {
        await using BunitContext context = CreateContext();
        TaskListColumnConfig config = new()
        {
            Phases =
            {
                [kPhase.ToString()] = new TaskListPhaseColumnConfig
                {
                    Tables =
                    {
                        [kAccess] = new TaskListTableColumnConfig
                        {
                            Order = [ApprovalTaskListRowBuilder.kService],
                            HiddenInImplementationView = [ApprovalTaskListRowBuilder.kOwner]
                        }
                    }
                }
            }
        };
        IRenderedComponent<TaskListColumnsConfigPopup> popup = RenderPopup(context, config.ToConfigValue());
        int serviceIndex = Rows(popup).FindIndex(row => row.Children[1].TextContent.Trim() == userConfig.GetText("service"));
        bool ownerHidden = RowOf(popup, "owner").QuerySelector("input[type=checkbox]")!.HasAttribute("checked");

        FooterButton(popup, Icons.Undo).Click();

        Assert.Multiple(() =>
        {
            // a single ordered column has no other ordered column to swap with, so it keeps its default position
            Assert.That(serviceIndex, Is.EqualTo(DefaultAccessKeys().IndexOf(ApprovalTaskListRowBuilder.kService)));
            Assert.That(ownerHidden, Is.True);
            Assert.That(RowOf(popup, "owner").QuerySelector("input[type=checkbox]")!.HasAttribute("checked"), Is.False);
            Assert.That(apiConnection.UpsertConfigCallCount, Is.EqualTo(0));
        });
    }

    [Test]
    public async Task Popup_MovesAColumnUp()
    {
        await using BunitContext context = CreateContext();
        IRenderedComponent<TaskListColumnsConfigPopup> popup = RenderPopup(context);
        List<string> defaultKeys = DefaultAccessKeys();

        Rows(popup)[1].QuerySelectorAll("button")[0].Click();
        popup.Find("button.btn.btn-primary").Click();

        List<string> order = SavedPhase(savedValue).ForTable(kAccess).Order;
        Assert.That(order.Take(2), Is.EqualTo(new List<string> { defaultKeys[1], defaultKeys[0] }));
    }

    [Test]
    public async Task Popup_DoesNotSaveForNonAdmins()
    {
        userConfig.User.Roles = [Roles.Auditor];
        await using BunitContext context = CreateContext();
        IRenderedComponent<TaskListColumnsConfigPopup> popup = RenderPopup(context);

        IElement saveButton = popup.Find("button.btn.btn-primary");
        saveButton.Click();

        Assert.Multiple(() =>
        {
            Assert.That(saveButton.HasAttribute("disabled"), Is.True);
            Assert.That(apiConnection.UpsertConfigCallCount, Is.EqualTo(0));
            Assert.That(savedValue, Is.Null);
        });
    }

    [Test]
    public async Task Popup_CancelClosesWithoutSaving()
    {
        await using BunitContext context = CreateContext();
        IRenderedComponent<TaskListColumnsConfigPopup> popup = RenderPopup(context);

        FooterButton(popup, Icons.Cancel).Click();

        Assert.Multiple(() =>
        {
            Assert.That(display, Is.False);
            Assert.That(apiConnection.UpsertConfigCallCount, Is.EqualTo(0));
        });
    }

    [Test]
    public async Task Popup_ShowsAFailureOfTheParentOnClose()
    {
        await using BunitContext context = CreateContext();
        List<string> errors = [];
        Action<Exception?, string, string, bool> displayMessage = (exception, title, _, isError) =>
        {
            if (isError)
            {
                errors.Add($"{title}: {exception?.Message}");
            }
        };
        IRenderedComponent<TaskListColumnsConfigPopup> popup = context.Render<TaskListColumnsConfigPopup>(parameters => parameters
            .Add(p => p.Display, true)
            .Add(p => p.DisplayChanged, EventCallback.Factory.Create<bool>(this, _ => throw new InvalidOperationException("parent failed")))
            .Add(p => p.ConfigValue, "")
            .Add(p => p.DisplayMessageInUi, displayMessage));

        FooterButton(popup, Icons.Cancel).Click();

        Assert.That(errors, Is.EqualTo(new List<string> { $"{userConfig.GetText("reqTaskListColumns")}: parent failed" }));
    }

    [Test]
    public async Task Popup_KeepsTheLayoutsOfTheOtherPhasesStoredMeanwhile()
    {
        await using BunitContext context = CreateContext();
        SimulatedGlobalConfig globalConfig = (SimulatedGlobalConfig)context.Services.GetRequiredService<GlobalConfig>();
        IRenderedComponent<TaskListColumnsConfigPopup> popup = RenderPopup(context);
        TaskListColumnConfig stored = new()
        {
            Phases =
            {
                [nameof(WorkflowPhases.review)] = new TaskListPhaseColumnConfig
                {
                    Tables = { [kAccess] = new TaskListTableColumnConfig { Order = [ApprovalTaskListRowBuilder.kService] } }
                }
            }
        };
        globalConfig.ReqTaskListColumns = stored.ToConfigValue();

        popup.Find("button.btn.btn-primary").Click();

        Assert.Multiple(() =>
        {
            Assert.That(SavedPhase(savedValue, WorkflowPhases.review).ForTable(kAccess).Order, Is.EqualTo(new List<string> { ApprovalTaskListRowBuilder.kService }));
            Assert.That(SavedPhase(savedValue).ForTable(kAccess).Order, Is.EqualTo(DefaultAccessKeys()));
        });
    }

    [Test]
    public async Task Popup_OffersOnlyTheApprovalColumnsWithoutTheImplementationView()
    {
        await using BunitContext context = CreateContext();
        IRenderedComponent<TaskListColumnsConfigPopup> popup = RenderPopup(context, phase: WorkflowPhases.approval);
        int rowCount = Rows(popup).Count;
        string markup = popup.Markup;
        int checkboxCount = popup.FindAll("input[type=checkbox]").Count;

        popup.Find("button.btn.btn-primary").Click();

        TaskListTableColumnConfig saved = SavedPhase(savedValue, WorkflowPhases.approval).ForTable(kAccess);
        Assert.Multiple(() =>
        {
            Assert.That(rowCount, Is.EqualTo(TaskListColumnLayout.AllColumns(WorkflowPhases.approval, TaskListTable.Access).Count));
            Assert.That(markup, Does.Not.Contain(userConfig.GetText("hide_in_impl_view")));
            Assert.That(checkboxCount, Is.Zero);
            Assert.That(markup, Does.Contain($"{userConfig.GetText("reqTaskListColumns")}: {userConfig.GetText("approval")}"));
            Assert.That(saved.Order, Does.Contain(ApprovalTaskListRowBuilder.kCompliance).And.Not.Contain(PlanningTaskListRowBuilder.kDevice));
            Assert.That(saved.HiddenInImplementationView, Is.Null);
        });
    }

    [Test]
    public async Task Popup_ShowsTheColumnsOfTheTableSelectedInTheDropdown()
    {
        await using BunitContext context = CreateContext();
        IRenderedComponent<TaskListColumnsConfigPopup> popup = RenderPopup(context);
        string addressTableName = userConfig.GetText(TaskListHelper.TitleKey(TaskListTable.Address));

        popup.Find("input.form-control").Focus();
        popup.FindAll("button.dropdown-item").First(button => button.TextContent.Trim() == addressTableName).Click();

        List<string> labels = [.. Rows(popup).Select(row => row.Children[1].TextContent.Trim())];
        List<string> expectedLabels = [.. TaskListColumnLayout.AllColumns(kPhase, TaskListTable.Address).Select(column => userConfig.GetText(column.TextKey))];
        Assert.That(labels, Is.EqualTo(expectedLabels));
    }

    [Test]
    public async Task Popup_CloseButtonOfThePopupClosesWithoutSaving()
    {
        await using BunitContext context = CreateContext();
        IRenderedComponent<TaskListColumnsConfigPopup> popup = RenderPopup(context);

        popup.Find("button.popup-close").Click();

        Assert.Multiple(() =>
        {
            Assert.That(display, Is.False);
            Assert.That(apiConnection.UpsertConfigCallCount, Is.EqualTo(0));
        });
    }

    [Test]
    public async Task Popup_KeepsTheEditedLayoutWhileOpenWhenTheParentRendersAgain()
    {
        await using BunitContext context = CreateContext();
        IRenderedComponent<TaskListColumnsConfigPopup> popup = RenderPopup(context);
        List<string> defaultKeys = DefaultAccessKeys();
        TaskListColumnConfig otherConfig = new()
        {
            Phases =
            {
                [kPhase.ToString()] = new TaskListPhaseColumnConfig
                {
                    Tables = { [kAccess] = new TaskListTableColumnConfig { Order = [.. Enumerable.Reverse(defaultKeys)] } }
                }
            }
        };

        Rows(popup)[0].QuerySelectorAll("button")[1].Click();
        popup.Render(parameters => parameters.Add(p => p.ConfigValue, otherConfig.ToConfigValue()));
        popup.Find("button.btn.btn-primary").Click();

        List<string> order = SavedPhase(savedValue).ForTable(kAccess).Order;
        Assert.That(order.Take(2), Is.EqualTo(new List<string> { defaultKeys[1], defaultKeys[0] }));
    }

    [Test]
    public async Task Popup_DoesNotMoveTheFirstColumnUpOrTheLastColumnDown()
    {
        await using BunitContext context = CreateContext();
        IRenderedComponent<TaskListColumnsConfigPopup> popup = RenderPopup(context);
        Type popupType = typeof(TaskListColumnsConfigPopup);
        IDictionary itemsByTable = (IDictionary)popupType.GetField("itemsByTable", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(popup.Instance)!;
        IList items = (IList)itemsByTable[TaskListTable.Access]!;
        MethodInfo move = popupType.GetMethod("Move", BindingFlags.NonPublic | BindingFlags.Static)!;

        // the buttons for these moves are disabled; this checks the guard behind them
        move.Invoke(null, [items, 0, -1]);
        move.Invoke(null, [items, items.Count - 1, 1]);
        popup.Find("button.btn.btn-primary").Click();

        Assert.That(SavedPhase(savedValue).ForTable(kAccess).Order, Is.EqualTo(DefaultAccessKeys()));
    }

    [Test]
    public async Task Popup_ShowsAFailedSaveAndStaysOpen()
    {
        await using BunitContext context = CreateContext(new FailingApiConn());
        List<string> errors = [];
        Action<Exception?, string, string, bool> displayMessage = (exception, title, _, isError) =>
        {
            if (isError)
            {
                errors.Add($"{title}: {exception?.Message}");
            }
        };
        IRenderedComponent<TaskListColumnsConfigPopup> popup = context.Render<TaskListColumnsConfigPopup>(parameters => parameters
            .Add(p => p.Display, true)
            .Add(p => p.Phase, kPhase)
            .Add(p => p.DisplayChanged, EventCallback.Factory.Create<bool>(this, value => display = value))
            .Add(p => p.ConfigValue, "")
            .Add(p => p.ConfigValueChanged, EventCallback.Factory.Create<string>(this, value => savedValue = value))
            .Add(p => p.DisplayMessageInUi, displayMessage));

        popup.Find("button.btn.btn-primary").Click();

        Assert.Multiple(() =>
        {
            Assert.That(errors, Is.EqualTo(new List<string> { $"{userConfig.GetText("change_default")}: api not available" }));
            Assert.That(display, Is.True);
            Assert.That(savedValue, Is.Null);
        });
    }
}
