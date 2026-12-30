using FWO.Data;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    public class FwoOwnerIsNewTest
    {
        [Test]
        public void IsNew_ReturnsTrue_ForUnsavedRegularOwner()
        {
            FwoOwner owner = new() { Id = FwoOwner.kNewOwnerId, Name = "New Owner" };

            Assert.That(owner.IsNew, Is.True);
        }

        /// <summary>The super-owner has Id 0 but already exists in the database, also when another owner is the default owner.</summary>
        [TestCase(true)]
        [TestCase(false)]
        public void IsNew_ReturnsFalse_ForSuperOwner(bool isDefault)
        {
            FwoOwner owner = new() { Id = FwoOwner.kSuperOwnerId, Name = "super-owner", IsDefault = isDefault };

            Assert.That(owner.IsNew, Is.False);
        }

        [Test]
        public void IsNew_ReturnsFalse_ForExistingOwner()
        {
            FwoOwner owner = new() { Id = 7, Name = "Owner A", IsDefault = false };

            Assert.That(owner.IsNew, Is.False);
        }
    }
}
