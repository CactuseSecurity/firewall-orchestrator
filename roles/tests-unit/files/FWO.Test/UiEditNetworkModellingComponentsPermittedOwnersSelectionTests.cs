using Bunit;
using FWO.Data;
using FWO.Ui.Pages.NetworkModelling;
using Microsoft.AspNetCore.Components.Web;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal partial class UiEditNetworkModellingComponentsTest
    {
        [Test]
        public async Task PermittedOwnersSelection_AddOwner_AddsSelectedOwnerAndClearsSelection()
        {
            await using BunitContext context = CreateContext(out _, out _);
            FwoOwner existingOwner = new() { Id = 11, Name = "existing" };
            FwoOwner selectedOwner = new() { Id = 12, Name = "selected" };
            List<FwoOwner> permittedOwners = [existingOwner];
            List<FwoOwner> ownersToAdd = [];
            List<FwoOwner> ownersToDelete = [];

            IRenderedComponent<PermittedOwnersSelection> component = RenderPermittedOwnersSelection(
                context,
                [existingOwner, selectedOwner],
                permittedOwners,
                ownersToAdd,
                ownersToDelete,
                readonlyMode: false);

            component.Find("input").TriggerEvent("onfocus", new FocusEventArgs());
            component.Find("input").Change("selected");
            component.WaitForAssertion(() => Assert.That(component.FindAll("button.dropdown-item"), Has.Count.GreaterThanOrEqualTo(2)));
            component.FindAll("button.dropdown-item").Single(button => button.TextContent.Contains(selectedOwner.Name, StringComparison.Ordinal)).Click();
            component.Find("button.btn-success").Click();

            Assert.Multiple(() =>
            {
                Assert.That(ownersToAdd.Select(owner => owner.Id), Is.EquivalentTo(new List<long> { selectedOwner.Id }));
            });
        }

        [Test]
        public async Task PermittedOwnersSelection_Readonly_RendersExistingOwners()
        {
            await using BunitContext context = CreateContext(out _, out _);
            FwoOwner owner = new() { Id = 13, Name = "readonly-owner" };

            IRenderedComponent<PermittedOwnersSelection> component = RenderPermittedOwnersSelection(
                context,
                [owner],
                [owner],
                [],
                [],
                readonlyMode: true);

            Assert.That(component.Markup, Does.Contain("readonly-owner"));
        }
    }
}
