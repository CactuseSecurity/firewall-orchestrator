using Bunit;
using FWO.Config.Api;
using FWO.Data.Report;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class UiManagementSelectionInteractionsTest
    {
        private static DeviceFilter CreateFilter()
        {
            return new DeviceFilter
            {
                Managements =
                [
                    new ManagementSelect { Id = 2, Name = "Zulu", Devices = [new DeviceSelect { Id = 21 }] },
                    new ManagementSelect { Id = 1, Name = "Alpha", Visible = false, Devices = [new DeviceSelect { Id = 11, Visible = false }] }
                ]
            };
        }

        private static BunitContext CreateContext()
        {
            BunitContext context = new();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());
            return context;
        }

        [Test]
        public async Task RendersOnlyVisibleManagementsWithRequestedLabelStyle()
        {
            await using BunitContext context = CreateContext();
            DeviceFilter filter = CreateFilter();
            IRenderedComponent<ManagementSelection> component = context.Render<ManagementSelection>(parameters => parameters
                .Add(p => p.DeviceFilter, filter)
                .Add(p => p.DeviceFilterChanged, EventCallback.Factory.Create<DeviceFilter>(this, _ => { }))
                .Add(p => p.CollapseAllChanged, EventCallback.Factory.Create<bool>(this, _ => { })));

            Assert.Multiple(() =>
            {
                Assert.That(filter.Managements[0].Name, Is.EqualTo("Alpha"));
                Assert.That(component.FindAll("input[type='checkbox']"), Has.Count.EqualTo(1));
                Assert.That(HasLightTextLabel(component), Is.True);
                Assert.That(component.FindAll("h5"), Has.Count.EqualTo(1));
            });

            component.Render(parameters => parameters
                .Add(p => p.ShowTitle, false)
                .Add(p => p.UseLightText, false));
            Assert.Multiple(() =>
            {
                Assert.That(component.FindAll("h5"), Is.Empty);
                Assert.That(HasLightTextLabel(component), Is.False);
            });
        }

        private static bool HasLightTextLabel(IRenderedComponent<ManagementSelection> component)
        {
            return component.Find("label").ClassList.Any(className => className is "text-white" or "text-on-nav");
        }

        [Test]
        public async Task SelectAllAndIndividualSelectionUpdateManagementAndDeviceState()
        {
            await using BunitContext context = CreateContext();
            DeviceFilter filter = CreateFilter();
            List<bool> states = [];
            IRenderedComponent<ManagementSelection> component = context.Render<ManagementSelection>(parameters => parameters
                .Add(p => p.DeviceFilter, filter)
                .Add(p => p.SelectAllChanged, EventCallback.Factory.Create<bool>(this, states.Add)));

            component.Find("button").Click();
            Assert.Multiple(() =>
            {
                Assert.That(filter.Managements[1].Selected, Is.True);
                Assert.That(filter.Managements[1].Devices[0].Selected, Is.True);
                Assert.That(filter.Managements[0].Selected, Is.False);
                Assert.That(states, Is.EqualTo((List<bool>)[false]));
            });

            component.Find("input[id='2']").TriggerEvent("oninput", new ChangeEventArgs());
            Assert.Multiple(() =>
            {
                Assert.That(filter.Managements[1].Selected, Is.False);
                Assert.That(filter.Managements[1].Devices[0].Selected, Is.False);
                Assert.That(states, Is.EqualTo((List<bool>)[false, true]));
            });

            component.Find("button").Click();
            Assert.That(filter.Managements[1].Selected, Is.True);
            component.Find("button").Click();
            Assert.That(filter.Managements[1].Selected, Is.False);
        }
    }
}
