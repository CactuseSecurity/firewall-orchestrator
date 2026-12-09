using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Bunit;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    [FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
    public class DropdownTest : BunitContext
    {
        private static readonly string[] kAlphaBetaGamma = ["Alpha", "beta", "Gamma"];
        private static readonly string[] kFirstSecondThird = ["first", "second", "third"];
        private static readonly string[] kAlphaBeta = ["Alpha", "Beta"];
        private static readonly string[] kOne = ["one"];
        private static readonly string[] kOneTwo = ["one", "two"];
        private static readonly string[] kAlphaOnly = ["Alpha"];
        private static readonly string[] kTwo = ["two"];
        private static readonly string[] kCustomLabel = ["custom label"];
        private static readonly object?[] kTestElementArgs = ["test-element"];
        private static readonly object?[] kFilterAlphaArgs = ["AL"];
        private static readonly object?[] kEmptyEnumerableArgs = [Enumerable.Empty<string>()];
        private static readonly object?[] kFirstSecondThirdArgs = [kFirstSecondThird];
        private static readonly object?[] kFocusArgs = [new FocusEventArgs()];

        private static MethodInfo GetInstanceMethod(string methodName, params Type[] parameterTypes)
        {
            MethodInfo? method = typeof(Dropdown<string>).GetMethod(
                methodName,
                BindingFlags.NonPublic | BindingFlags.Instance,
                null,
                parameterTypes,
                null);

            Assert.That(method, Is.Not.Null);
            return method!;
        }

        private static string GetSearchValue(Dropdown<string> dropdown)
        {
            FieldInfo? searchValueField = typeof(Dropdown<string>).GetField("searchValue", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.That(searchValueField, Is.Not.Null);
            return (string?)searchValueField!.GetValue(dropdown) ?? "";
        }

        private static void SetComponentParameter<TValue>(Dropdown<string> dropdown, string parameterName, TValue value)
        {
            PropertyInfo? parameter = typeof(Dropdown<string>).GetProperty(parameterName, BindingFlags.Public | BindingFlags.Instance);
            Assert.That(parameter, Is.Not.Null);
            parameter!.SetValue(dropdown, value);
        }

        /// <summary>
        /// Ensures that a global focus callback tolerates a missing JS runtime after disposal.
        /// </summary>
        [Test]
        public void OnFocusChanged_DoesNotThrow_WhenJsRuntimeIsNull()
        {
            Dropdown<string> dropdown = new();
            MethodInfo? method = typeof(Dropdown<string>).GetMethod("OnFocusChanged", BindingFlags.NonPublic | BindingFlags.Instance);

            Assert.That(method, Is.Not.Null);
            Assert.DoesNotThrow(() => method!.Invoke(dropdown, kTestElementArgs));
        }

        /// <summary>
        /// Verifies that filtering matches values without regard to input casing.
        /// </summary>
        [Test]
        public void Filter_IsCaseInsensitive()
        {
            Dropdown<string> dropdown = new();
            SetComponentParameter(dropdown, nameof(Dropdown<string>.Elements), kAlphaBetaGamma);
            MethodInfo filterMethod = GetInstanceMethod("Filter", typeof(string));

            filterMethod.Invoke(dropdown, kFilterAlphaArgs);

            Assert.That(dropdown.FilteredElements, Is.EqualTo(kAlphaOnly));
        }

        /// <summary>
        /// Verifies that the none-selected label is shown when there is no selection.
        /// </summary>
        [Test]
        public void DisplaySelection_UsesNoneSelectedText_WhenNoSelection()
        {
            Dropdown<string> dropdown = new();
            SetComponentParameter(dropdown, nameof(Dropdown<string>.NoneSelectedText), "none");
            MethodInfo displaySelectionMethod = GetInstanceMethod("DisplaySelection", typeof(IEnumerable<string>));

            displaySelectionMethod.Invoke(dropdown, kEmptyEnumerableArgs);

            Assert.That(GetSearchValue(dropdown), Is.EqualTo("none"));
        }

        /// <summary>
        /// Verifies that multiple selected values are rendered as first item plus count summary.
        /// </summary>
        [Test]
        public void DisplaySelection_FormatsSummary_WhenMultipleElementsSelected()
        {
            Dropdown<string> dropdown = new();
            MethodInfo displaySelectionMethod = GetInstanceMethod("DisplaySelection", typeof(IEnumerable<string>));

            displaySelectionMethod.Invoke(dropdown, kFirstSecondThirdArgs);

            Assert.That(GetSearchValue(dropdown), Is.EqualTo("first, ... (+ 2)"));
        }

        /// <summary>
        /// Verifies that selecting the same element twice in multiselect mode keeps a single entry.
        /// </summary>
        [Test]
        public async Task SelectElement_MultiSelect_AddsElementOnlyOnce()
        {
            Services.AddScoped<DomEventService>();
            IRenderedComponent<Dropdown<string>> renderedDropdown = Render<Dropdown<string>>(parameters => parameters
                .Add(p => p.Multiselect, true)
                .Add(p => p.SelectedElements, Array.Empty<string>()));
            Dropdown<string> dropdown = renderedDropdown.Instance;
            MethodInfo selectMethod = GetInstanceMethod("SelectElement", typeof(string));

            Task firstSelection = (Task)selectMethod.Invoke(dropdown, kOne)!;
            await firstSelection;
            Task secondSelection = (Task)selectMethod.Invoke(dropdown, kOne)!;
            await secondSelection;

            Assert.That(dropdown.SelectedElements, Is.EqualTo(kOne));
            Assert.That(dropdown.Toggled, Is.False);
        }

        /// <summary>
        /// Verifies that unselecting one item in multiselect mode removes only that item.
        /// </summary>
        [Test]
        public async Task UnselectElement_MultiSelect_RemovesElementFromSelection()
        {
            Services.AddScoped<DomEventService>();
            IRenderedComponent<Dropdown<string>> renderedDropdown = Render<Dropdown<string>>(parameters => parameters
                .Add(p => p.Multiselect, true)
                .Add(p => p.SelectedElements, kOneTwo));
            Dropdown<string> dropdown = renderedDropdown.Instance;
            MethodInfo unselectMethod = GetInstanceMethod("UnselectElement", typeof(string));

            Task unselection = (Task)unselectMethod.Invoke(dropdown, kOne)!;
            await unselection;

            Assert.That(dropdown.SelectedElements, Is.EqualTo(kTwo));
            Assert.That(dropdown.Toggled, Is.False);
        }

        /// <summary>
        /// Verifies that free text is committed on blur for string dropdowns when the feature is enabled.
        /// </summary>
        [Test]
        public async Task HandleBlur_WithFreeTextEnabled_CommitsTrimmedStringSelection()
        {
            Services.AddScoped<DomEventService>();
            JSInterop.Mode = JSRuntimeMode.Loose;
            string? selectedValue = null;
            IRenderedComponent<Dropdown<string>> renderedDropdown = Render<Dropdown<string>>(parameters => parameters
                .Add(p => p.AllowFreeText, true)
                .Add(p => p.Elements, kAlphaBeta)
                .Add(p => p.NoneSelectedText, "none")
                .Add(p => p.SelectedElements, Array.Empty<string>())
                .Add(p => p.SelectedElementChanged, value => selectedValue = value));
            Dropdown<string> dropdown = renderedDropdown.Instance;
            MethodInfo handleBlurMethod = GetInstanceMethod("HandleBlur", typeof(FocusEventArgs));
            FieldInfo searchValueField = typeof(Dropdown<string>).GetField("searchValue", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingFieldException(typeof(Dropdown<string>).FullName, "searchValue");
            searchValueField.SetValue(dropdown, "  custom label  ");

            await renderedDropdown.InvokeAsync(() => (Task)handleBlurMethod.Invoke(dropdown, kFocusArgs)!);

            Assert.Multiple(() =>
            {
                Assert.That(dropdown.SelectedElements, Is.EqualTo(kCustomLabel));
                Assert.That(selectedValue, Is.EqualTo("custom label"));
                Assert.That(GetSearchValue(dropdown), Is.EqualTo("custom label"));
            });
        }

        /// <summary>
        /// Verifies that clearing a free-text string selection removes the previous value instead of restoring it.
        /// </summary>
        [Test]
        public async Task HandleBlur_WithFreeTextEnabled_ClearsSelectionWhenInputIsEmpty()
        {
            Services.AddScoped<DomEventService>();
            JSInterop.Mode = JSRuntimeMode.Loose;
            string? selectedValue = "initial";
            IRenderedComponent<Dropdown<string>> renderedDropdown = Render<Dropdown<string>>(parameters => parameters
                .Add(p => p.AllowFreeText, true)
                .Add(p => p.Elements, kAlphaBeta)
                .Add(p => p.NoneSelectedText, "none")
                .Add(p => p.SelectedElements, kCustomLabel)
                .Add(p => p.SelectedElementChanged, value => selectedValue = value));
            Dropdown<string> dropdown = renderedDropdown.Instance;
            MethodInfo handleBlurMethod = GetInstanceMethod("HandleBlur", typeof(FocusEventArgs));
            FieldInfo searchValueField = typeof(Dropdown<string>).GetField("searchValue", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingFieldException(typeof(Dropdown<string>).FullName, "searchValue");
            searchValueField.SetValue(dropdown, "");

            await renderedDropdown.InvokeAsync(() => (Task)handleBlurMethod.Invoke(dropdown, kFocusArgs)!);

            Assert.Multiple(() =>
            {
                Assert.That(dropdown.SelectedElements, Is.Empty);
                Assert.That(selectedValue, Is.Null);
                Assert.That(GetSearchValue(dropdown), Is.EqualTo("none"));
            });
        }

        /// <summary>
        /// Verifies that opening the dropdown keeps typed free text when the feature is enabled for strings.
        /// </summary>
        [Test]
        public async Task ShowMenu_WithFreeTextEnabled_PreservesTypedString()
        {
            Services.AddScoped<DomEventService>();
            JSInterop.Mode = JSRuntimeMode.Loose;
            IRenderedComponent<Dropdown<string>> renderedDropdown = Render<Dropdown<string>>(parameters => parameters
                .Add(p => p.AllowFreeText, true)
                .Add(p => p.Elements, kAlphaBeta)
                .Add(p => p.NoneSelectedText, "none")
                .Add(p => p.SelectedElements, Array.Empty<string>()));
            Dropdown<string> dropdown = renderedDropdown.Instance;
            MethodInfo showMenuMethod = GetInstanceMethod("ShowMenu", typeof(FocusEventArgs));
            FieldInfo searchValueField = typeof(Dropdown<string>).GetField("searchValue", BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingFieldException(typeof(Dropdown<string>).FullName, "searchValue");
            searchValueField.SetValue(dropdown, "typed value");

            await renderedDropdown.InvokeAsync(() => (Task)showMenuMethod.Invoke(dropdown, kFocusArgs)!);

            Assert.Multiple(() =>
            {
                Assert.That(GetSearchValue(dropdown), Is.EqualTo("typed value"));
                Assert.That(dropdown.Toggled, Is.False);
            });
        }

        /// <summary>
        /// Verifies that opening a free-text string dropdown still shows the available values immediately.
        /// </summary>
        [Test]
        public async Task ShowMenu_WithFreeTextEnabled_InitializesVisibleOptions()
        {
            Services.AddScoped<DomEventService>();
            JSInterop.Mode = JSRuntimeMode.Loose;
            IRenderedComponent<Dropdown<string>> renderedDropdown = Render<Dropdown<string>>(parameters => parameters
                .Add(p => p.AllowFreeText, true)
                .Add(p => p.Elements, kAlphaBeta)
                .Add(p => p.NoneSelectedText, "none")
                .Add(p => p.SelectedElements, Array.Empty<string>()));
            Dropdown<string> dropdown = renderedDropdown.Instance;
            MethodInfo showMenuMethod = GetInstanceMethod("ShowMenu", typeof(FocusEventArgs));

            await renderedDropdown.InvokeAsync(() => (Task)showMenuMethod.Invoke(dropdown, kFocusArgs)!);

            Assert.Multiple(() =>
            {
                Assert.That(dropdown.FilteredElements, Is.EqualTo(kAlphaBeta));
                Assert.That(dropdown.Toggled, Is.False);
            });
        }

        [Test]
        public async Task StandardInputAndAppendRenderWhenFreeTextIsDisabled()
        {
            Services.AddSingleton(new DomEventService());
            JSInterop.Mode = JSRuntimeMode.Loose;
            IRenderedComponent<Dropdown<string>> dropdown = Render<Dropdown<string>>(parameters => parameters
                .Add(p => p.Elements, kAlphaBeta)
                .Add(p => p.Append, builder => builder.AddContent(0, "append text")));

            Assert.That(dropdown.Markup, Does.Contain("append text"));
            dropdown.Find("input").Focus();
            Assert.That(dropdown.FindAll(".dropdown-menu button"), Has.Count.EqualTo(2));
        }

        [Test]
        public async Task FocusOutsideClosesTheOpenMenuAndUsesTheMeasuredPosition()
        {
            Services.AddSingleton(new DomEventService());
            JSInterop.Mode = JSRuntimeMode.Loose;
            JSInterop.Setup<int[]>("getElementPosition", _ => true).SetResult([7, 9]);
            IRenderedComponent<Dropdown<string>> rendered = Render<Dropdown<string>>(parameters => parameters
                .Add(p => p.Elements, kAlphaBeta));
            rendered.Find("input").Focus();
            Assert.That(rendered.Instance.Toggled, Is.False);
            Assert.That(rendered.Find("ul.dropdown-menu").GetAttribute("style"), Does.Contain("top: 9px"));

            GetInstanceMethod("OnFocusChanged", typeof(string)).Invoke(rendered.Instance, ["outside"]);
            rendered.WaitForAssertion(() => Assert.That(rendered.Instance.Toggled, Is.True));
        }

        [Test]
        public async Task FreeTextBlurSkipsUnchangedInputAndClearsTheNoneLabel()
        {
            Services.AddSingleton(new DomEventService());
            JSInterop.Mode = JSRuntimeMode.Loose;
            List<string?> changes = [];
            IRenderedComponent<Dropdown<string>> rendered = Render<Dropdown<string>>(parameters => parameters
                .Add(p => p.AllowFreeText, true)
                .Add(p => p.NoneSelectedText, "none")
                .Add(p => p.SelectedElements, kAlphaOnly)
                .Add(p => p.SelectedElementChanged, value => changes.Add(value)));
            FieldInfo search = typeof(Dropdown<string>).GetField("searchValue", BindingFlags.NonPublic | BindingFlags.Instance)!;
            MethodInfo blur = GetInstanceMethod("HandleBlur", typeof(FocusEventArgs));

            search.SetValue(rendered.Instance, "Alpha");
            await rendered.InvokeAsync(() => (Task)blur.Invoke(rendered.Instance, kFocusArgs)!);
            Assert.That(changes, Is.Empty);

            search.SetValue(rendered.Instance, "none");
            await rendered.InvokeAsync(() => (Task)blur.Invoke(rendered.Instance, kFocusArgs)!);
            Assert.That(changes, Has.Count.EqualTo(1));
            Assert.That(changes[0], Is.Null);
        }

        [Test]
        public async Task NullSelectionAndNonNullableUnselectionNotifyTheirCallbacks()
        {
            Services.AddSingleton(new DomEventService());
            JSInterop.Mode = JSRuntimeMode.Loose;
            List<string?> changes = [];
            IRenderedComponent<Dropdown<string>> nullable = Render<Dropdown<string>>(parameters => parameters
                .Add(p => p.Nullable, true)
                .Add(p => p.SelectedElements, kAlphaOnly)
                .Add(p => p.SelectedElementChanged, value => changes.Add(value)));
            MethodInfo select = GetInstanceMethod("SelectElement", typeof(string));
            await nullable.InvokeAsync(() => (Task)select.Invoke(nullable.Instance, [null])!);
            Assert.That(changes, Has.Count.EqualTo(1));
            Assert.That(changes[0], Is.Null);

            IRenderedComponent<Dropdown<string>> required = Render<Dropdown<string>>(parameters => parameters
                .Add(p => p.SelectedElements, kAlphaOnly)
                .Add(p => p.SelectedElementChanged, value => changes.Add(value)));
            MethodInfo unselect = GetInstanceMethod("UnselectElement", typeof(string));
            await required.InvokeAsync(() => (Task)unselect.Invoke(required.Instance, ["Alpha"])!);
            Assert.That(changes[^1], Is.EqualTo("Alpha"));
        }

        [Test]
        public async Task RepeatedDisposalIsSafe()
        {
            Services.AddSingleton(new DomEventService());
            JSInterop.Mode = JSRuntimeMode.Loose;
            IRenderedComponent<Dropdown<string>> rendered = Render<Dropdown<string>>();

            rendered.Instance.Dispose(true);
            Assert.DoesNotThrow(() => rendered.Instance.Dispose(true));
        }

        [Test]
        public async Task ClickingAFreeTextOptionSuppressesTheFollowingBlurCommit()
        {
            Services.AddSingleton(new DomEventService());
            JSInterop.Mode = JSRuntimeMode.Loose;
            List<string?> changes = [];
            IRenderedComponent<Dropdown<string>> rendered = Render<Dropdown<string>>(parameters => parameters
                .Add(p => p.AllowFreeText, true)
                .Add(p => p.SelectedElements, kAlphaOnly)
                .Add(p => p.Elements, kAlphaBeta)
                .Add(p => p.SelectedElementChanged, value => changes.Add(value)));
            rendered.Find("input").Focus();
            rendered.Find("button[id^='dropdown-menu-selected-']").TriggerEvent("onmousedown", new MouseEventArgs());
            rendered.Find("input").Blur();

            Assert.That(changes, Is.Empty);
            Assert.That(rendered.Instance.SelectedElements, Is.EqualTo(kAlphaOnly));
        }

        [Test]
        public async Task BlurWithoutFreeTextLeavesTheSelectionAlone()
        {
            Services.AddSingleton(new DomEventService());
            JSInterop.Mode = JSRuntimeMode.Loose;
            IRenderedComponent<Dropdown<string>> rendered = Render<Dropdown<string>>(parameters => parameters
                .Add(p => p.SelectedElements, kAlphaOnly));

            await rendered.InvokeAsync(() => (Task)GetInstanceMethod("HandleBlur", typeof(FocusEventArgs))
                .Invoke(rendered.Instance, kFocusArgs)!);

            Assert.That(rendered.Instance.SelectedElements, Is.EqualTo(kAlphaOnly));
        }

        [Test]
        public async Task NullableUnselectionAndMultiselectNullUseTheirRespectiveCallbacks()
        {
            Services.AddSingleton(new DomEventService());
            JSInterop.Mode = JSRuntimeMode.Loose;
            List<string?> singleChanges = [];
            IRenderedComponent<Dropdown<string>> nullable = Render<Dropdown<string>>(parameters => parameters
                .Add(p => p.Nullable, true)
                .Add(p => p.SelectedElements, kAlphaOnly)
                .Add(p => p.SelectedElementChanged, value => singleChanges.Add(value)));
            await nullable.InvokeAsync(() => (Task)GetInstanceMethod("UnselectElement", typeof(string))
                .Invoke(nullable.Instance, ["Alpha"])!);
            Assert.That(singleChanges, Has.Count.EqualTo(1));
            Assert.That(singleChanges[0], Is.Null);

            List<IEnumerable<string>> multipleChanges = [];
            IRenderedComponent<Dropdown<string>> multiple = Render<Dropdown<string>>(parameters => parameters
                .Add(p => p.Multiselect, true)
                .Add(p => p.Nullable, true)
                .Add(p => p.SelectedElements, kAlphaOnly)
                .Add(p => p.SelectedElementsChanged, value => multipleChanges.Add(value)));
            await multiple.InvokeAsync(() => (Task)GetInstanceMethod("SelectElement", typeof(string))
                .Invoke(multiple.Instance, [null])!);
            Assert.That(multipleChanges, Has.Count.EqualTo(1));
            Assert.That(multipleChanges[0], Is.Empty);
        }
    }
}
