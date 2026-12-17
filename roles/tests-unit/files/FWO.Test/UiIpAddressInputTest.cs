using Bunit;
using FWO.Config.Api;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using NetTools;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class UiIpAddressInputTest
    {
        [Test]
        public async Task ValidAndInvalidInputUpdateRangeAndValidationStyle()
        {
            await using BunitContext context = new();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());
            List<IPAddressRange?> changes = [];
            IRenderedComponent<IpAddressInput> component = context.Render<IpAddressInput>(parameters => parameters
                .Add(p => p.IpRangeChanged, EventCallback.Factory.Create<IPAddressRange?>(this, changes.Add)));

            component.Find("input").TriggerEvent("oninput", new ChangeEventArgs { Value = "192.0.2.0/24" });
            Assert.Multiple(() =>
            {
                Assert.That(component.Find("input").ClassList, Does.Contain("is-valid"));
                Assert.That(component.Instance.IpRange, Is.Not.Null);
                Assert.That(changes, Has.Count.EqualTo(1));
            });

            component.Find("input").TriggerEvent("oninput", new ChangeEventArgs { Value = "not an address" });
            Assert.Multiple(() =>
            {
                Assert.That(component.Find("input").ClassList, Does.Contain("is-invalid"));
                Assert.That(component.Instance.IpRange, Is.Null);
                Assert.That(changes, Has.Count.EqualTo(2));
                Assert.That(changes[1], Is.Null);
            });
        }

        [Test]
        public async Task ParentRangeUpdatesAndNullInputAreHandled()
        {
            await using BunitContext context = new();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());
            IPAddressRange expected = IPAddressRange.Parse("198.51.100.0/24");
            IRenderedComponent<IpAddressInput> component = context.Render<IpAddressInput>();

            component.Render(parameters => parameters.Add(p => p.IpRange, expected));
            Assert.That(component.Instance.IpRange, Is.SameAs(expected));

            component.Find("input").TriggerEvent("oninput", new ChangeEventArgs { Value = null });
            Assert.Multiple(() =>
            {
                Assert.That(component.Instance.IpRange, Is.Null);
                Assert.That(component.Find("input").ClassList, Does.Contain("is-invalid"));
            });
        }
    }
}
