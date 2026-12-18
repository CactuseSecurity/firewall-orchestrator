using FWO.Data.Modelling;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>Tests the id string of modelled service groups: display, firewall name, copy and sanitizing.</summary>
    [TestFixture]
    [Parallelizable]
    internal class ModellingServiceGroupTest
    {
        [Test]
        public void Display_ShowsTheIdStringAfterTheName()
        {
            ModellingServiceGroup withId = new() { Name = "Web", IdString = "SG5001234-001" };
            ModellingServiceGroup withoutId = new() { Name = "Web" };

            Assert.Multiple(() =>
            {
                Assert.That(withId.Display(), Is.EqualTo("Web (SG5001234-001)"));
                Assert.That(withoutId.Display(), Is.EqualTo("Web"));
                Assert.That(withId.FirewallName(), Is.EqualTo("SG5001234-001"));
                Assert.That(withoutId.FirewallName(), Is.EqualTo("Web"));
            });
        }

        [Test]
        public void Copy_KeepsIdStringAndNamingConvention()
        {
            ModellingNamingConvention convention = new ModellingNamingConvention { FreePartLength = 3 }.ForServiceGroups();
            ModellingServiceGroup original = new() { Name = "Web", IdString = "SG001" };
            original.ManagedIdString.NamingConvention = convention;
            ModellingServiceGroup copy = new(original);

            Assert.Multiple(() =>
            {
                Assert.That(copy.IdString, Is.EqualTo("SG001"));
                Assert.That(copy.ManagedIdString.NamingConvention, Is.SameAs(convention));
                Assert.That(copy.ManagedIdString.FixedPart, Is.EqualTo("SG"));
                Assert.That(copy.ManagedIdString.FreePart, Is.EqualTo("001"));
            });
        }

        [Test]
        public void IdString_NullBecomesEmptyAndSanitizeKeepsIt()
        {
            ModellingServiceGroup group = new() { Name = "Web", IdString = null! };
            ModellingServiceGroup withId = new() { Name = "Web", IdString = "SG001" };
            withId.ManagedIdString.NamingConvention = new ModellingNamingConvention().ForServiceGroups();

            Assert.Multiple(() =>
            {
                Assert.That(group.IdString, Is.Empty);
                Assert.That(group.Sanitize(), Is.False);
                Assert.That(withId.Sanitize(), Is.False);
                Assert.That(withId.IdString, Is.EqualTo("SG001"));
            });
        }
    }
}
