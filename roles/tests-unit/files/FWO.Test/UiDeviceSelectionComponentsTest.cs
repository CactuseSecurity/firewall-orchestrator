using Bunit;
using FWO.Basics;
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
    internal class UiDeviceSelectionComponentsTest
    {
        private static BunitContext CreateContext()
        {
            BunitContext context = new();
            context.JSInterop.Mode = JSRuntimeMode.Loose;
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());
            return context;
        }

        private static DeviceFilter CreateFilter()
        {
            return new DeviceFilter
            {
                Managements =
                [
                    new ManagementSelect
                    {
                        Id = 2, Name = "Zulu", Devices =
                        [
                            new DeviceSelect { Id = 21, Name = "Visible device" },
                            new DeviceSelect { Id = 22, Name = "Hidden device", Visible = false }
                        ]
                    },
                    new ManagementSelect
                    {
                        Id = 1, Name = "Alpha", Visible = false,
                        Devices = [new DeviceSelect { Id = 11, Name = "Invisible management device" }]
                    }
                ]
            };
        }

        [Test]
        public async Task DeviceSelectionRendersVisibleDevicesAndSortsManagements()
        {
            await using BunitContext context = CreateContext();
            DeviceFilter filter = CreateFilter();
            IRenderedComponent<DeviceSelection> component = context.Render<DeviceSelection>(parameters => parameters
                .Add(p => p.DeviceFilter, filter)
                .Add(p => p.DeviceFilterChanged, EventCallback.Factory.Create<DeviceFilter>(this, _ => { }))
                .Add(p => p.CollapseAllChanged, EventCallback.Factory.Create<bool>(this, _ => { }))
                .Add(p => p.Environment, GlobalConst.kCertification));

            Assert.Multiple(() =>
            {
                Assert.That(filter.Managements[0].Name, Is.EqualTo("Alpha"));
                Assert.That(component.Find("h5").TextContent, Is.Not.Empty);
                Assert.That(component.FindAll(".sticky-marker-35"), Has.Count.EqualTo(1));
                Assert.That(component.FindAll("#gwid_21"), Has.Count.EqualTo(1));
                Assert.That(component.FindAll("#gwid_22"), Is.Empty);
                Assert.That(component.FindAll("#gwid_11"), Is.Empty);
            });
        }

        [Test]
        public async Task DeviceSelectionHandlesJavaScriptErrorWhenSettingIndeterminateState()
        {
            await using BunitContext context = CreateContext();
            context.JSInterop.Mode = JSRuntimeMode.Strict;
            List<(Exception? Exception, string Title, string Message, bool IsError)> messages = [];
            Action<Exception?, string, string, bool> displayMessage = (exception, title, message, isError) =>
                messages.Add((exception, title, message, isError));

            IRenderedComponent<DeviceSelection> component = context.Render<DeviceSelection>(parameters => parameters
                .Add(p => p.DeviceFilter, CreateFilter())
                .AddCascadingValue(displayMessage));

            component.WaitForAssertion(() => Assert.That(context.JSInterop.Invocations["setProperty"], Has.Count.EqualTo(1)));
            JSRuntimeInvocation invocation = context.JSInterop.Invocations["setProperty"].Single();
            Assert.Multiple(() =>
            {
                Assert.That(invocation.Arguments[1], Is.EqualTo("indeterminate"));
                Assert.That(invocation.Arguments[2], Is.EqualTo(false));
                Assert.That(component.FindAll("input[type='checkbox']"), Is.Not.Empty);
                Assert.That(messages, Is.Empty);
            });
        }

        [Test]
        public async Task DeviceSelectionSelectAllAndClearAllAffectOnlyVisibleEntries()
        {
            await using BunitContext context = CreateContext();
            DeviceFilter filter = CreateFilter();
            List<bool> states = [];
            IRenderedComponent<DeviceSelection> component = context.Render<DeviceSelection>(parameters => parameters
                .Add(p => p.DeviceFilter, filter)
                .Add(p => p.ShowTitle, false)
                .Add(p => p.SelectAllChanged, EventCallback.Factory.Create<bool>(this, states.Add)));

            component.FindAll("button")[0].Click();
            Assert.Multiple(() =>
            {
                Assert.That(filter.Managements[1].Devices[0].Selected, Is.True);
                Assert.That(filter.Managements[1].Devices[1].Selected, Is.False);
                Assert.That(filter.Managements[0].Selected, Is.False);
                Assert.That(states, Is.EqualTo((List<bool>)[false]));
            });

            component.FindAll("button")[0].Click();
            Assert.Multiple(() =>
            {
                Assert.That(filter.Managements[1].Devices[0].Selected, Is.False);
                Assert.That(states, Is.EqualTo((List<bool>)[false, true]));
                Assert.That(component.FindAll("h5"), Is.Empty);
            });
        }

        [Test]
        public async Task ManagementAndDeviceInputUpdateSelectionsAndCallback()
        {
            await using BunitContext context = CreateContext();
            DeviceFilter filter = CreateFilter();
            List<bool> states = [];
            IRenderedComponent<DeviceSelection> component = context.Render<DeviceSelection>(parameters => parameters
                .Add(p => p.DeviceFilter, filter)
                .Add(p => p.SelectAllChanged, EventCallback.Factory.Create<bool>(this, states.Add)));

            component.Find("input[id='2']").TriggerEvent("oninput", new ChangeEventArgs());
            Assert.That(filter.Managements[1].Devices.All(device => device.Selected), Is.True);
            component.Find("#gwid_21").TriggerEvent("oninput", new ChangeEventArgs());

            Assert.Multiple(() =>
            {
                Assert.That(filter.Managements[1].Devices[0].Selected, Is.False);
                Assert.That(filter.Managements[1].Devices[1].Selected, Is.True);
                Assert.That(states, Is.EqualTo((List<bool>)[false, false]));
            });
        }

        [Test]
        public async Task CollapseButtonTogglesChildVisibility()
        {
            await using BunitContext context = CreateContext();
            IRenderedComponent<DeviceSelection> component = context.Render<DeviceSelection>(parameters => parameters
                .Add(p => p.DeviceFilter, CreateFilter()));

            component.FindAll(".p-3 > .btn-group button")[1].Click();
            Assert.That(component.FindComponent<Collapse>().Find(".collapse").ClassList, Does.Contain("collapse"));
            component.FindAll(".p-3 > .btn-group button")[1].Click();
            Assert.That(component.Instance.CollapseAll, Is.False);
        }

        [Test]
        public async Task TenantSelectionManagementStatesControlDeviceStates()
        {
            await using BunitContext context = CreateContext();
            DeviceFilter filter = CreateFilter();
            IRenderedComponent<DeviceSelectionTenants> component = context.Render<DeviceSelectionTenants>(parameters => parameters
                .Add(p => p.DeviceFilter, filter)
                .Add(p => p.FilterInputChanged, EventCallback.Factory.Create<string>(this, _ => { }))
                .Add(p => p.DeviceFilterChanged, EventCallback.Factory.Create<DeviceFilter>(this, _ => { }))
                .Add(p => p.SelectAll, true)
                .Add(p => p.SelectAllChanged, EventCallback.Factory.Create<bool>(this, _ => { }))
                .Add(p => p.CollapseAllChanged, EventCallback.Factory.Create<bool>(this, _ => { })));

            component.Find("#mgm_2_hide").TriggerEvent("oninput", new ChangeEventArgs());
            Assert.Multiple(() =>
            {
                Assert.That(filter.Managements[1].Visible, Is.False);
                Assert.That(filter.Managements[1].Shared, Is.True);
                Assert.That(filter.Managements[1].Devices.All(device => !device.Visible && device.Shared), Is.True);
                Assert.That(component.Find("#dev_21_shared").HasAttribute("disabled"), Is.True);
            });

            component.Find("#mgm_2_unfiltered").TriggerEvent("oninput", new ChangeEventArgs());
            Assert.That(filter.Managements[1].Devices.All(device => device.Visible && !device.Shared), Is.True);

            component.Find("#mgm_2_shared").TriggerEvent("oninput", new ChangeEventArgs());
            Assert.That(component.Find("#dev_21_shared").HasAttribute("disabled"), Is.False);
        }

        [Test]
        public async Task TenantSelectionDeviceStatesCanBeChangedIndividually()
        {
            await using BunitContext context = CreateContext();
            DeviceFilter filter = CreateFilter();
            IRenderedComponent<DeviceSelectionTenants> component = context.Render<DeviceSelectionTenants>(parameters => parameters
                .Add(p => p.DeviceFilter, filter));
            DeviceSelect device = filter.Managements[1].Devices[0];

            component.Find("#dev_21_hide").TriggerEvent("oninput", new ChangeEventArgs());
            Assert.That(device.Visible, Is.False);
            component.Find("#dev_21_unfiltered").TriggerEvent("oninput", new ChangeEventArgs());
            Assert.Multiple(() =>
            {
                Assert.That(device.Visible, Is.True);
                Assert.That(device.Shared, Is.False);
            });
            component.Find("#dev_21_shared").TriggerEvent("oninput", new ChangeEventArgs());
            Assert.That(device.Shared, Is.True);
        }

        [Test]
        public async Task TenantCollapseButtonTogglesState()
        {
            await using BunitContext context = CreateContext();
            IRenderedComponent<DeviceSelectionTenants> component = context.Render<DeviceSelectionTenants>(parameters => parameters
                .Add(p => p.DeviceFilter, CreateFilter()));

            component.Find(".sticky-marker button").Click();
            Assert.That(component.Instance.CollapseAll, Is.True);
            component.Find(".sticky-marker button").Click();
            Assert.That(component.Instance.CollapseAll, Is.False);
        }
    }
}
