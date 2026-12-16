using FWO.Data;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Versions of rule, object, service and user changes: an added element has no old and a deleted element no new
    /// version. The display falls back to an empty element.
    /// </summary>
    [TestFixture]
    internal class ChangeVersionTest
    {
        [Test]
        public void RuleChange_FallsBackToAnEmptyRuleOnlyForTheMissingVersion()
        {
            Rule rule = new() { Id = 1, Name = "r1" };
            RuleChange added = new() { ChangeAction = 'I', NewRule = rule };
            RuleChange deleted = new() { ChangeAction = 'D', OldRule = rule };

            Assert.Multiple(() =>
            {
                Assert.That(added.OldRule, Is.Null);
                Assert.That(added.OldRuleOrEmpty().Id, Is.Zero);
                Assert.That(added.NewRuleOrEmpty(), Is.SameAs(rule));
                Assert.That(deleted.NewRule, Is.Null);
                Assert.That(deleted.NewRuleOrEmpty().Id, Is.Zero);
                Assert.That(deleted.OldRuleOrEmpty(), Is.SameAs(rule));
            });
        }

        [Test]
        public void ObjectChange_FallsBackToAnEmptyObjectOnlyForTheMissingVersion()
        {
            NetworkObject networkObject = new() { Id = 1, Name = "o1" };
            ObjectChange added = new() { ChangeAction = 'I', NewObject = networkObject };
            ObjectChange deleted = new() { ChangeAction = 'D', OldObject = networkObject };

            Assert.Multiple(() =>
            {
                Assert.That(added.OldObject, Is.Null);
                Assert.That(added.OldObjectOrEmpty().Id, Is.Zero);
                Assert.That(added.NewObjectOrEmpty(), Is.SameAs(networkObject));
                Assert.That(deleted.NewObject, Is.Null);
                Assert.That(deleted.NewObjectOrEmpty().Id, Is.Zero);
                Assert.That(deleted.OldObjectOrEmpty(), Is.SameAs(networkObject));
            });
        }

        [Test]
        public void ServiceChange_FallsBackToAnEmptyServiceOnlyForTheMissingVersion()
        {
            NetworkService service = new() { Id = 1, Name = "s1" };
            ServiceChange added = new() { ChangeAction = 'I', NewService = service };
            ServiceChange deleted = new() { ChangeAction = 'D', OldService = service };

            Assert.Multiple(() =>
            {
                Assert.That(added.OldService, Is.Null);
                Assert.That(added.OldServiceOrEmpty().Id, Is.Zero);
                Assert.That(added.NewServiceOrEmpty(), Is.SameAs(service));
                Assert.That(deleted.NewService, Is.Null);
                Assert.That(deleted.NewServiceOrEmpty().Id, Is.Zero);
                Assert.That(deleted.OldServiceOrEmpty(), Is.SameAs(service));
            });
        }

        [Test]
        public void UserChange_FallsBackToAnEmptyUserOnlyForTheMissingVersion()
        {
            NetworkUser user = new() { Id = 1, Name = "u1" };
            UserChange added = new() { ChangeAction = 'I', NewUser = user };
            UserChange deleted = new() { ChangeAction = 'D', OldUser = user };

            Assert.Multiple(() =>
            {
                Assert.That(added.OldUser, Is.Null);
                Assert.That(added.OldUserOrEmpty().Id, Is.Zero);
                Assert.That(added.NewUserOrEmpty(), Is.SameAs(user));
                Assert.That(deleted.NewUser, Is.Null);
                Assert.That(deleted.NewUserOrEmpty().Id, Is.Zero);
                Assert.That(deleted.OldUserOrEmpty(), Is.SameAs(user));
            });
        }
    }
}
