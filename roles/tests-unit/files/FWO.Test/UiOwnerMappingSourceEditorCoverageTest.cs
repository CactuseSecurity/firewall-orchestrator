using System.Reflection;
using Bunit;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data.Enums;
using FWO.Ui.Services;
using FWO.Ui.Shared;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class UiOwnerMappingSourceEditorCoverageTest
    {
        [Test]
        public async Task SourceSelectionShowsTheCorrespondingEditorAndClearsKeyErrors()
        {
            await using BunitContext context = CreateContext();
            OwnerMappingSourceHandler handler = new();
            handler.SelectSource(OwnerMappingSourceStm.Disabled);
            IRenderedComponent<OwnerMappingSourceEditor> component = context.Render<OwnerMappingSourceEditor>(parameters => parameters
                .Add(p => p.Handler, handler));

            component.FindComponent<Dropdown<OwnerMappingSourceStm?>>().Find("input").Focus();
            Assert.That(component.FindAll("#dropdown-menu-ownerMappingSourceDropdown button"), Is.Not.Empty);

            Assert.Multiple(() =>
            {
                Assert.That(component.FindComponents<EditList<string>>(), Is.Empty);
                Assert.That(component.FindAll("#modelledMarker"), Is.Empty);
                Assert.That(component.FindComponents<Dropdown<RuleOwnerMappingLogLevel?>>(), Is.Empty);
            });

            await SelectSource(component, OwnerMappingSourceStm.CustomField);
            Assert.That(component.FindComponents<EditList<string>>(), Has.Count.EqualTo(1));
            component.Find("button.btn-primary").Click();
            Assert.That(component.FindAll(".text-danger"), Has.Count.EqualTo(1));

            await SelectSource(component, OwnerMappingSourceStm.NameField);
            Assert.Multiple(() =>
            {
                Assert.That(component.FindAll(".text-danger"), Is.Empty);
                Assert.That(component.FindAll("#modelledMarker"), Has.Count.EqualTo(1));
            });
            component.Find("#modelledMarker").Change("modelled");
            Assert.That(handler.ModelledMarker, Is.EqualTo("modelled"));
        }

        [Test]
        public async Task CustomFieldEditorQueuesOwnerKeysAndLogLevelSelection()
        {
            await using BunitContext context = CreateContext();
            OwnerMappingSourceHandler handler = new();
            handler.SelectSource(OwnerMappingSourceStm.CustomField);
            IRenderedComponent<OwnerMappingSourceEditor> component = context.Render<OwnerMappingSourceEditor>(parameters => parameters
                .Add(p => p.Handler, handler));

            component.Find("input.form-control:not([id])").Change("owner-id");
            component.Find("button.btn-primary").Click();
            Assert.That(handler.OwnerKeysToAdd, Is.EqualTo((List<string>)["owner-id"]));

            component.Find("input.form-control:not([id])").Change("owner-id");
            component.Find("button.btn-primary").Click();
            Assert.That(component.FindAll(".text-danger"), Has.Count.EqualTo(1));

            IRenderedComponent<Dropdown<RuleOwnerMappingLogLevel?>> logLevel = component.FindComponent<Dropdown<RuleOwnerMappingLogLevel?>>();
            logLevel.Find("input").Focus();
            Assert.That(component.FindAll("#dropdown-menu-ruleOwnerMappingLogLevelDropdown button"), Is.Not.Empty);
            await logLevel.InvokeAsync(() => logLevel.Instance.SelectedElementChanged.InvokeAsync(RuleOwnerMappingLogLevel.Error));
            Assert.That(handler.LogLevel, Is.EqualTo(RuleOwnerMappingLogLevel.Error));
        }

        [Test]
        public async Task DisplayTextHelpersHandleNullAndKnownValues()
        {
            await using BunitContext context = CreateContext();
            IRenderedComponent<OwnerMappingSourceEditor> component = context.Render<OwnerMappingSourceEditor>();
            MethodInfo sourceText = GetMethod("GetOwnerMappingSourceText");
            MethodInfo logText = GetMethod("GetLogLevelText");

            Assert.Multiple(() =>
            {
                Assert.That(sourceText.Invoke(component.Instance, [null]), Is.Not.Null);
                Assert.That(sourceText.Invoke(component.Instance, [OwnerMappingSourceStm.IpBased]), Is.Not.Null);
                Assert.That(logText.Invoke(component.Instance, [null]), Is.Not.Null);
                Assert.That(logText.Invoke(component.Instance, [RuleOwnerMappingLogLevel.Warning]), Is.Not.Null);
            });
        }

        private static MethodInfo GetMethod(string name)
        {
            return typeof(OwnerMappingSourceEditor).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new MissingMethodException(nameof(OwnerMappingSourceEditor), name);
        }

        private static async Task SelectSource(IRenderedComponent<OwnerMappingSourceEditor> component, OwnerMappingSourceStm source)
        {
            IRenderedComponent<Dropdown<OwnerMappingSourceStm?>> selector = component.FindComponent<Dropdown<OwnerMappingSourceStm?>>();
            await component.InvokeAsync(() => selector.Instance.SelectedElementChanged.InvokeAsync(source));
        }

        private static BunitContext CreateContext()
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());
            context.Services.AddSingleton(new DomEventService());
            return context;
        }
    }
}
