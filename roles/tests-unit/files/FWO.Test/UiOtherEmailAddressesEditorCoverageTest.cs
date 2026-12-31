using System.Reflection;
using Bunit;
using FWO.Config.Api;
using FWO.Ui.Shared;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class UiOtherEmailAddressesEditorCoverageTest
    {
        [Test]
        public async Task ListEditorRejectsBlankAndDuplicateAddressesAndRemovesExistingAddress()
        {
            await using BunitContext context = CreateContext();
            List<string> addresses = ["first@example.org"];
            int changeCount = 0;
            IRenderedComponent<OtherEmailAddressesEditor> component = context.Render<OtherEmailAddressesEditor>(parameters => parameters
                .Add(p => p.AddressList, addresses)
                .Add(p => p.ListClass, "custom-list")
                .Add(p => p.AddressListChanged, EventCallback.Factory.Create<List<string>>(this, _ => changeCount++)));

            component.Find("input").Change(" ");
            component.Find("button.btn-primary").Click();
            component.Find("input").Change("FIRST@example.org");
            component.Find("button.btn-primary").Click();
            Assert.Multiple(() =>
            {
                Assert.That(addresses, Is.EqualTo((List<string>)["first@example.org"]));
                Assert.That(changeCount, Is.Zero);
                Assert.That(component.FindAll(".custom-list"), Has.Count.EqualTo(1));
            });

            component.Find("button.btn-danger").Click();
            Assert.Multiple(() =>
            {
                Assert.That(addresses, Is.Empty);
                Assert.That(changeCount, Is.EqualTo(1));
            });
        }

        [Test]
        public async Task SanitizedAddressReportsWhatWasRemoved()
        {
            await using BunitContext context = CreateContext();
            List<string> addresses = [];
            List<(string Message, bool Error)> messages = [];
            IRenderedComponent<CascadingValue<Action<Exception?, string, string, bool>>> wrapper =
                context.Render<CascadingValue<Action<Exception?, string, string, bool>>>(parameters => parameters
                    .Add(p => p.Value, (_, _, message, isError) => messages.Add((message, isError)))
                    .AddChildContent<OtherEmailAddressesEditor>(child => child.Add(p => p.AddressList, addresses)));

            wrapper.Find("input").Change(" new@example.org ");
            wrapper.Find("button.btn-primary").Click();

            Assert.Multiple(() =>
            {
                Assert.That(addresses, Is.EqualTo((List<string>)["new@example.org"]));
                Assert.That(messages, Has.Count.EqualTo(1));
                Assert.That(messages[0].Error, Is.True);
            });
        }

        [Test]
        public async Task DirectEditorUsesDefaultLabelAndOnlyNotifiesWhenValueChanges()
        {
            await using BunitContext context = CreateContext();
            List<string> values = [];
            IRenderedComponent<OtherEmailAddressesEditor> component = context.Render<OtherEmailAddressesEditor>(parameters => parameters
                .Add(p => p.AddressValue, "old@example.org")
                .Add(p => p.TooltipText, "Enter an address")
                .Add(p => p.RowClass, "custom-row")
                .Add(p => p.AddressValueChanged, EventCallback.Factory.Create<string>(this, values.Add)));

            Assert.Multiple(() =>
            {
                Assert.That(component.Find(".custom-row").GetAttribute("title"), Is.EqualTo("Enter an address"));
                Assert.That(component.Find("label").TextContent, Is.Not.Empty);
            });
            component.Find("input").Change("old@example.org");
            component.Find("input").Change("new@example.org");
            Assert.That(values, Is.EqualTo((List<string>)["new@example.org"]));
        }

        [Test]
        public async Task NullListGuardsDoNotInvokeCallbacks()
        {
            await using BunitContext context = CreateContext();
            IRenderedComponent<OtherEmailAddressesEditor> component = context.Render<OtherEmailAddressesEditor>();
            MethodInfo add = typeof(OtherEmailAddressesEditor).GetMethod("AddAddress", BindingFlags.NonPublic | BindingFlags.Instance)!;
            MethodInfo remove = typeof(OtherEmailAddressesEditor).GetMethod("RemoveAddress", BindingFlags.NonPublic | BindingFlags.Instance)!;

            await (Task)add.Invoke(component.Instance, null)!;
            await (Task)remove.Invoke(component.Instance, ["missing@example.org"])!;

            Assert.That(component.Instance.AddressList, Is.Null);
        }

        private static BunitContext CreateContext()
        {
            BunitContext context = new();
            context.Services.AddSingleton<UserConfig>(new SimulatedUserConfig());
            return context;
        }
    }
}
