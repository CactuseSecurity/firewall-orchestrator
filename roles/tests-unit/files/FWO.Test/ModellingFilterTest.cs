using FWO.Data;
using FWO.Data.Report;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    internal class ModellingFilterTest
    {
        [Test]
        public void RestrictSelectedOwnersToRemovesOwnersThatAreNotAllowed()
        {
            FwoOwner ownApp = new() { Id = 1, Name = "own app" };
            ModellingFilter filter = new() { SelectedOwners = [ownApp, new FwoOwner { Id = 2, Name = "foreign app" }] };

            bool anyRemoved = filter.RestrictSelectedOwnersTo([new FwoOwner { Id = 1 }, new FwoOwner { Id = 3 }]);

            Assert.Multiple(() =>
            {
                Assert.That(anyRemoved, Is.True);
                Assert.That(filter.SelectedOwners, Is.EqualTo((List<FwoOwner>)[ownApp]));
            });
        }

        [Test]
        public void RestrictSelectedOwnersToKeepsTheSelectionIfAllOwnersAreAllowed()
        {
            List<FwoOwner> selectedOwners = [new FwoOwner { Id = 1 }, new FwoOwner { Id = 3 }];
            ModellingFilter filter = new() { SelectedOwners = selectedOwners };

            bool anyRemoved = filter.RestrictSelectedOwnersTo([new FwoOwner { Id = 3 }, new FwoOwner { Id = 1 }]);

            Assert.Multiple(() =>
            {
                Assert.That(anyRemoved, Is.False);
                Assert.That(filter.SelectedOwners, Is.SameAs(selectedOwners));
            });
        }

        [Test]
        public void RestrictSelectedOwnersToWithoutAllowedOwnersClearsTheSelection()
        {
            ModellingFilter filter = new() { SelectedOwner = new FwoOwner { Id = 2 } };

            bool anyRemoved = filter.RestrictSelectedOwnersTo([]);

            Assert.Multiple(() =>
            {
                Assert.That(anyRemoved, Is.True);
                Assert.That(filter.SelectedOwners, Is.Empty);
                Assert.That(filter.SelectedOwner.Id, Is.EqualTo(0));
            });
        }
    }
}
