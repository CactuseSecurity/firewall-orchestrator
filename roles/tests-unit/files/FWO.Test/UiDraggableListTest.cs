using Bunit;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;
using System.Reflection;

namespace FWO.Test
{
    /// <summary>
    /// Covers the frame and selection styling of the draggable list.
    /// </summary>
    [TestFixture]
    internal class UiDraggableListTest
    {
        private static readonly List<string> kElements = ["first", "second"];
        private static readonly List<string> kSelectedElements = ["second"];

        private static BunitContext CreateContext()
        {
            BunitContext context = new();
            context.Services.AddSingleton(new KeyboardInputService());
            return context;
        }

        [Test]
        public async Task DraggableList_IsBorderedByDefault()
        {
            await using BunitContext context = CreateContext();

            IRenderedComponent<DraggableList<string>> component = context.Render<DraggableList<string>>(parameters => parameters
                .Add(p => p.AllElements, kElements)
                .Add(p => p.Display, element => element));

            Assert.That(component.FindAll(".bg-secondary.border"), Has.Count.EqualTo(1));
        }

        [Test]
        public async Task DraggableList_WithoutBorder_RendersNoBorderClass()
        {
            await using BunitContext context = CreateContext();

            IRenderedComponent<DraggableList<string>> component = context.Render<DraggableList<string>>(parameters => parameters
                .Add(p => p.AllElements, kElements)
                .Add(p => p.Display, element => element)
                .Add(p => p.Bordered, false));

            Assert.Multiple(() =>
            {
                Assert.That(component.FindAll(".bg-secondary"), Has.Count.EqualTo(1));
                Assert.That(component.FindAll(".border"), Is.Empty);
            });
        }

        [Test]
        public async Task DraggableList_MarksSelectedElements()
        {
            await using BunitContext context = CreateContext();

            IRenderedComponent<DraggableList<string>> component = context.Render<DraggableList<string>>(parameters => parameters
                .Add(p => p.AllElements, kElements)
                .Add(p => p.SelectedElements, kSelectedElements)
                .Add(p => p.Display, element => element));

            Assert.Multiple(() =>
            {
                Assert.That(component.FindAll(".draggable-item"), Has.Count.EqualTo(2));
                Assert.That(component.FindAll(".draggable-selected"), Has.Count.EqualTo(1));
                Assert.That(component.Find(".draggable-selected").TextContent, Is.EqualTo(kSelectedElements[0]));
            });
        }

        [Test]
        public async Task ClickSelectsOneAndClickAgainDeselectsIt()
        {
            await using BunitContext context = CreateContext();
            List<string> selected = [];
            int changeCount = 0;
            IRenderedComponent<DraggableList<string>> component = context.Render<DraggableList<string>>(parameters => parameters
                .Add(p => p.AllElements, ["first", "second"])
                .Add(p => p.SelectedElements, selected)
                .Add(p => p.SelectedElementsChanged, EventCallback.Factory.Create<List<string>>(this, _ => changeCount++)));

            component.FindAll(".draggable-item")[0].Click();
            Assert.That(selected, Is.EqualTo((List<string>)["first"]));
            component.FindAll(".draggable-item")[1].Click();
            Assert.That(selected, Is.EqualTo((List<string>)["second"]));
            component.FindAll(".draggable-item")[1].Click();
            Assert.Multiple(() =>
            {
                Assert.That(selected, Is.Empty);
                Assert.That(changeCount, Is.EqualTo(3));
            });
        }

        [Test]
        public async Task ControlClickAddsAndRemovesIndividualElements()
        {
            await using BunitContext context = CreateContext();
            KeyboardInputService keyboard = context.Services.GetRequiredService<KeyboardInputService>();
            List<string> selected = [];
            IRenderedComponent<DraggableList<string>> component = context.Render<DraggableList<string>>(parameters => parameters
                .Add(p => p.AllElements, ["first", "second"])
                .Add(p => p.SelectedElements, selected));

            component.FindAll(".draggable-item")[0].Click();
            keyboard.ControlPressed = true;
            component.FindAll(".draggable-item")[1].Click();
            Assert.That(selected, Is.EqualTo((List<string>)["first", "second"]));
            component.FindAll(".draggable-item")[0].Click();
            Assert.That(selected, Is.EqualTo((List<string>)["second"]));
        }

        [Test]
        public async Task ShiftClickExtendsAndReplacesRangeInBothDirections()
        {
            await using BunitContext context = CreateContext();
            KeyboardInputService keyboard = context.Services.GetRequiredService<KeyboardInputService>();
            List<string> selected = [];
            IRenderedComponent<DraggableList<string>> component = context.Render<DraggableList<string>>(parameters => parameters
                .Add(p => p.AllElements, ["a", "b", "c", "d"])
                .Add(p => p.SelectedElements, selected));

            component.FindAll(".draggable-item")[1].Click();
            keyboard.ShiftPressed = true;
            component.FindAll(".draggable-item")[3].Click();
            Assert.That(selected.Distinct(), Is.EqualTo((List<string>)["b", "c", "d"]));
            component.FindAll(".draggable-item")[2].Click();
            Assert.That(selected.Distinct(), Is.EqualTo((List<string>)["b", "c"]));
            keyboard.ShiftPressed = false;
            component.FindAll(".draggable-item")[3].Click();
            keyboard.ShiftPressed = true;
            component.FindAll(".draggable-item")[0].Click();
            Assert.That(selected.Distinct(), Is.EqualTo((List<string>)["d", "c", "b", "a"]));
        }

        [Test]
        public async Task ShiftClickWithNoSelectionSelectsSingleElement()
        {
            await using BunitContext context = CreateContext();
            context.Services.GetRequiredService<KeyboardInputService>().ShiftPressed = true;
            List<string> selected = [];
            IRenderedComponent<DraggableList<string>> component = context.Render<DraggableList<string>>(parameters => parameters
                .Add(p => p.AllElements, ["first"])
                .Add(p => p.SelectedElements, selected));

            component.Find(".draggable-item").Click();
            Assert.That(selected, Is.EqualTo((List<string>)["first"]));
            component.Find(".draggable-item").Click();
            Assert.That(selected, Is.Empty);
        }

        [Test]
        public async Task DragInvokesCallbacksAndClearsRangeAnchor()
        {
            await using BunitContext context = CreateContext();
            string? dragged = null;
            int dragEndCount = 0;
            FieldInfo rangeAnchor = typeof(DraggableList<string>).GetField("lastSelected", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingFieldException(nameof(DraggableList<string>), "lastSelected");
            IRenderedComponent<DraggableList<string>> component = context.Render<DraggableList<string>>(parameters => parameters
                .Add(p => p.AllElements, ["first"])
                .Add(p => p.HandleDragStart, (_, element) => { dragged = element; return true; })
                .Add(p => p.OnDragEndCallback, EventCallback.Factory.Create(this, () => dragEndCount++)));

            component.Find(".draggable-item").Click();
            Assert.That(rangeAnchor.GetValue(component.Instance), Is.EqualTo(0));
            component.Find(".draggable-item").TriggerEvent("ondragstart", new DragEventArgs());
            Assert.That(rangeAnchor.GetValue(component.Instance), Is.Null);
            component.Find(".draggable-item").TriggerEvent("ondragend", new DragEventArgs());

            Assert.Multiple(() =>
            {
                Assert.That(dragged, Is.EqualTo("first"));
                Assert.That(dragEndCount, Is.EqualTo(1));
            });
        }

        [Test]
        public async Task DragEndWithoutCallbackIsHarmless()
        {
            await using BunitContext context = CreateContext();
            IRenderedComponent<DraggableList<string>> component = context.Render<DraggableList<string>>(parameters => parameters
                .Add(p => p.AllElements, ["first"]));

            component.Find(".draggable-item").TriggerEvent("ondragstart", new DragEventArgs());
            component.Find(".draggable-item").TriggerEvent("ondragend", new DragEventArgs());

            Assert.That(component.FindAll(".draggable-item"), Has.Count.EqualTo(1));
        }

        [Test]
        public async Task DragEndCallbackErrorDoesNotEscapeTheComponent()
        {
            await using BunitContext context = CreateContext();
            IRenderedComponent<DraggableList<string>> component = context.Render<DraggableList<string>>(parameters => parameters
                .Add(p => p.AllElements, ["first"])
                .Add(p => p.OnDragEndCallback, EventCallback.Factory.Create(this,
                    () => throw new InvalidOperationException("drag failed"))));

            Assert.DoesNotThrow(() => component.Find(".draggable-item").TriggerEvent("ondragend", new DragEventArgs()));
        }

        private static IRenderedComponent<DraggableList<string>> RenderList(BunitContext context, List<string> selected, bool multiselect, Action<List<string>>? onChanged = null)
        {
            return context.Render<DraggableList<string>>(parameters =>
            {
                parameters
                    .Add(p => p.AllElements, ["a", "b", "c", "d"])
                    .Add(p => p.SelectedElements, selected)
                    .Add(p => p.Multiselect, multiselect)
                    .Add(p => p.Display, element => element);
                if (onChanged != null)
                {
                    parameters.Add(p => p.SelectedElementsChanged, EventCallback.Factory.Create<List<string>>(new object(), onChanged));
                }
            });
        }

        private static void ClickItem(IRenderedComponent<DraggableList<string>> component, int index)
        {
            component.FindAll(".draggable-item")[index].Click();
        }

        private static BunitContext CreateContext(KeyboardInputService keyboard)
        {
            BunitContext context = new();
            context.Services.AddSingleton(keyboard);
            return context;
        }

        [Test]
        public async Task ToggleSelect_WithoutModifier_SelectsAndDeselectsOnlySelected()
        {
            await using BunitContext context = CreateContext(new KeyboardInputService());
            List<string> selected = [];
            int changedCount = 0;
            IRenderedComponent<DraggableList<string>> component = RenderList(context, selected, true, _ => changedCount++);

            ClickItem(component, 1);
            List<string> afterFirst = [.. selected];
            ClickItem(component, 1);

            Assert.Multiple(() =>
            {
                Assert.That(afterFirst, Is.EqualTo(new List<string> { "b" }));
                Assert.That(selected, Is.Empty);
                Assert.That(changedCount, Is.EqualTo(2));
            });
        }

        [Test]
        public async Task ToggleSelect_WithoutModifier_ClickOnOtherReplacesSelection()
        {
            await using BunitContext context = CreateContext(new KeyboardInputService());
            List<string> selected = ["a"];
            IRenderedComponent<DraggableList<string>> component = RenderList(context, selected, true);

            ClickItem(component, 2);

            Assert.That(selected, Is.EqualTo(new List<string> { "c" }));
        }

        [Test]
        public async Task ToggleSelect_NoMultiselectWithShift_SelectsSingleElement()
        {
            await using BunitContext context = CreateContext(new KeyboardInputService { ShiftPressed = true, ControlPressed = true });
            List<string> selected = ["b"];
            IRenderedComponent<DraggableList<string>> component = RenderList(context, selected, false);

            ClickItem(component, 0);

            Assert.That(selected, Is.EqualTo(new List<string> { "a" }));
        }

        [Test]
        public async Task ToggleSelect_ShiftWithEmptySelection_Selects()
        {
            await using BunitContext context = CreateContext(new KeyboardInputService { ShiftPressed = true });
            List<string> selected = [];
            IRenderedComponent<DraggableList<string>> component = RenderList(context, selected, true);

            ClickItem(component, 2);

            Assert.That(selected, Is.EqualTo(new List<string> { "c" }));
        }

        [Test]
        public async Task ToggleSelect_ShiftWithOnlyThisSelected_Deselects()
        {
            await using BunitContext context = CreateContext(new KeyboardInputService { ShiftPressed = true });
            List<string> selected = ["c"];
            IRenderedComponent<DraggableList<string>> component = RenderList(context, selected, true);

            ClickItem(component, 2);

            Assert.That(selected, Is.Empty);
        }

        [Test]
        public async Task ToggleSelect_ShiftWithOtherSelected_SelectsRangeDownwards()
        {
            KeyboardInputService keyboard = new();
            await using BunitContext context = CreateContext(keyboard);
            List<string> selected = [];
            IRenderedComponent<DraggableList<string>> component = RenderList(context, selected, true);
            ClickItem(component, 0);

            keyboard.ShiftPressed = true;
            ClickItem(component, 2);

            Assert.That(selected, Is.EqualTo(new List<string> { "a", "b", "c" }));
        }

        [Test]
        public async Task ToggleSelect_ShiftRangeChange_KeepsAnchorAndSeparatelySelectedElementsOnce()
        {
            KeyboardInputService keyboard = new();
            await using BunitContext context = CreateContext(keyboard);
            List<string> selected = [];
            IRenderedComponent<DraggableList<string>> component = RenderList(context, selected, true);
            ClickItem(component, 0);
            keyboard.ControlPressed = true;
            ClickItem(component, 2);
            keyboard.ControlPressed = false;

            keyboard.ShiftPressed = true;
            ClickItem(component, 3);
            ClickItem(component, 1);

            // the second range (2..1) replaces the first one (2..3); "a" was selected separately and stays
            Assert.That(selected.OrderBy(e => e), Is.EqualTo(new List<string> { "a", "b", "c" }));
        }

        [Test]
        public async Task ToggleSelect_ShiftAfterCtrlDeselect_SelectsClickedElement()
        {
            KeyboardInputService keyboard = new();
            await using BunitContext context = CreateContext(keyboard);
            List<string> selected = [];
            IRenderedComponent<DraggableList<string>> component = RenderList(context, selected, true);
            ClickItem(component, 0);
            keyboard.ShiftPressed = true;
            ClickItem(component, 2);
            keyboard.ShiftPressed = false;
            keyboard.ControlPressed = true;
            ClickItem(component, 1);
            keyboard.ControlPressed = false;

            // the ctrl-click removed the anchor, so the shift-click starts a new selection instead of selecting nothing
            keyboard.ShiftPressed = true;
            ClickItem(component, 3);

            Assert.That(selected, Is.EqualTo(new List<string> { "d" }));
        }

        [Test]
        public async Task ToggleSelect_ShiftWithPreselectedElementsWithoutAnchor_SelectsClickedElement()
        {
            await using BunitContext context = CreateContext(new KeyboardInputService { ShiftPressed = true });
            List<string> selected = ["a", "b"];
            IRenderedComponent<DraggableList<string>> component = RenderList(context, selected, true);

            ClickItem(component, 3);

            Assert.That(selected, Is.EqualTo(new List<string> { "d" }));
        }

        [Test]
        public async Task ToggleSelect_ShiftAndCtrl_SelectsRangeOnly()
        {
            KeyboardInputService keyboard = new();
            await using BunitContext context = CreateContext(keyboard);
            List<string> selected = [];
            IRenderedComponent<DraggableList<string>> component = RenderList(context, selected, true);
            ClickItem(component, 0);

            keyboard.ShiftPressed = true;
            keyboard.ControlPressed = true;
            ClickItem(component, 2);

            Assert.That(selected, Is.EqualTo(new List<string> { "a", "b", "c" }));
        }

        [Test]
        public async Task ToggleSelect_ShiftWithOtherSelected_SelectsRangeUpwards()
        {
            KeyboardInputService keyboard = new();
            await using BunitContext context = CreateContext(keyboard);
            List<string> selected = [];
            IRenderedComponent<DraggableList<string>> component = RenderList(context, selected, true);
            ClickItem(component, 3);

            keyboard.ShiftPressed = true;
            ClickItem(component, 1);

            Assert.That(selected, Is.EqualTo(new List<string> { "d", "c", "b" }));
        }

        [Test]
        public async Task ToggleSelect_CtrlOnSelected_Deselects()
        {
            await using BunitContext context = CreateContext(new KeyboardInputService { ControlPressed = true });
            List<string> selected = ["a", "b"];
            IRenderedComponent<DraggableList<string>> component = RenderList(context, selected, true);

            ClickItem(component, 0);

            Assert.That(selected, Is.EqualTo(new List<string> { "b" }));
        }

        [Test]
        public async Task ToggleSelect_CtrlOnUnselected_AddsToSelection()
        {
            await using BunitContext context = CreateContext(new KeyboardInputService { ControlPressed = true });
            List<string> selected = ["a"];
            IRenderedComponent<DraggableList<string>> component = RenderList(context, selected, true);

            ClickItem(component, 2);

            Assert.That(selected, Is.EqualTo(new List<string> { "a", "c" }));
        }
    }
}
