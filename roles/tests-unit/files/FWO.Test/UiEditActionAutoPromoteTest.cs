using AngleSharp.Dom;
using Bunit;
using FWO.Config.Api;
using FWO.Data.Workflow;
using FWO.Ui.Pages.Settings;
using FWO.Ui.Services;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Text.Json;

namespace FWO.Test
{
    /// <summary>
    /// Renders the settings of an auto-forward action: the task selection ("all tasks" or "tasks set to manual promotion")
    /// is offered for an auto-forward of a ticket or request task into a fixed target state only (#6023).
    /// </summary>
    [TestFixture]
    internal class UiEditActionAutoPromoteTest
    {
        private const int kTargetStateId = 260;
        private static readonly List<WfState> kStates = [new() { Id = 249, Name = "Implemented" }, new() { Id = kTargetStateId, Name = "In Review" }];

        private static IRenderedComponent<EditActionAutoPromote> Render(BunitContext context, WfStateAction action)
        {
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());
            context.Services.AddSingleton<DomEventService>();
            return context.Render<EditActionAutoPromote>(parameters => parameters
                .Add(p => p.ActAction, action)
                .Add(p => p.States, kStates));
        }

        private static string ManualSelectionParams()
        {
            return JsonSerializer.Serialize(new SimpleAutoPromoteParams { ToStateId = kTargetStateId, TaskSelection = AutoPromoteTaskSelection.Manual });
        }

        [TestCase(nameof(WfObjectScopes.Ticket))]
        [TestCase(nameof(WfObjectScopes.RequestTask))]
        public async Task Render_FixedTargetOfATicketOrRequestTask_OffersTheTaskSelection(string scope)
        {
            await using BunitContext context = new();
            WfStateAction action = new() { Scope = scope, ExternalParams = ManualSelectionParams() };

            IRenderedComponent<EditActionAutoPromote> component = Render(context, action);

            UserConfig userConfig = context.Services.GetRequiredService<UserConfig>();
            Assert.Multiple(() =>
            {
                Assert.That(component.Markup, Does.Contain(userConfig.GetText("task_selection")));
                Assert.That(component.Markup, Does.Contain(userConfig.GetText("task_selection_manual")), "the stored selection");
                Assert.That(component.Markup, Does.Contain(userConfig.PureLine("H5522a")));
                Assert.That(WfStateAction.GetAutoPromoteTaskSelection(action.ExternalParams), Is.EqualTo(AutoPromoteTaskSelection.Manual));
            });
        }

        [Test]
        public async Task SelectTaskSelection_All_IsStoredInTheParameters()
        {
            await using BunitContext context = new();
            WfStateAction action = new() { Scope = nameof(WfObjectScopes.Ticket), ExternalParams = ManualSelectionParams() };
            IRenderedComponent<EditActionAutoPromote> component = Render(context, action);
            UserConfig userConfig = context.Services.GetRequiredService<UserConfig>();

            await component.InvokeAsync(() => component.FindAll("input[id^='dropdown-input-']")[1].Focus());
            IElement allTasks = component.FindAll("button.dropdown-item")
                .Single(item => item.TextContent.Trim() == userConfig.GetText("task_selection_all"));
            await allTasks.ClickAsync(new());

            Assert.That(WfStateAction.GetAutoPromoteTaskSelection(action.ExternalParams), Is.EqualTo(AutoPromoteTaskSelection.All));
        }

        [Test]
        public async Task Render_FixedTargetOfAnImplementationTask_OffersNoTaskSelection()
        {
            await using BunitContext context = new();
            WfStateAction action = new() { Scope = nameof(WfObjectScopes.ImplementationTask), ExternalParams = kTargetStateId.ToString() };

            IRenderedComponent<EditActionAutoPromote> component = Render(context, action);

            UserConfig userConfig = context.Services.GetRequiredService<UserConfig>();
            Assert.That(component.Markup, Does.Not.Contain(userConfig.PureLine("H5522a")));
        }
    }
}
