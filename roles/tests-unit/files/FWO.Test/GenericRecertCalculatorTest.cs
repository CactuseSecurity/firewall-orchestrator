using FWO.Data.Generic;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    [Parallelizable]
    internal class GenericRecertCalculatorTest
    {
        private static readonly DateTime kFirstSeen = new(2026, 1, 1);
        private static readonly DateTime kNow = new(2026, 6, 1);

        private const int kInitialPeriod = 30;
        private const int kRecertPeriod = 365;

        private static GenericConfigItem Item(int mgmId, string uid, int? ownerInterval = null)
        {
            return new GenericConfigItem
            {
                MgmId = mgmId,
                ItemUid = uid,
                FirstSeen = kFirstSeen,
                Owner = new GenericItemOwner { Id = 1, RecertInterval = ownerInterval }
            };
        }

        private static GenericRecertification Decision(long id, int mgmId, string uid, DateTime date, bool recertified)
        {
            return new GenericRecertification { Id = id, MgmId = mgmId, ItemUid = uid, RecertDate = date, Recertified = recertified };
        }

        [Test]
        public void ApplyRecertifications_UsesLatestDecisionOfTheItemOverAllVersions()
        {
            GenericConfigItem item = Item(1, "r1");
            GenericConfigItem otherManagement = Item(2, "r1");
            List<GenericRecertification> decisions =
            [
                Decision(1, 1, "r1", new DateTime(2026, 2, 1), true),
                Decision(3, 1, "r1", new DateTime(2026, 3, 1), true),
                Decision(2, 1, "r1", new DateTime(2026, 3, 1), false),
            ];

            GenericRecertCalculator.ApplyRecertifications([item, otherManagement], decisions, kInitialPeriod, kRecertPeriod);

            Assert.Multiple(() =>
            {
                Assert.That(item.LastRecertification?.Id, Is.EqualTo(3));
                Assert.That(item.NextRecertDate, Is.EqualTo(new DateTime(2026, 3, 1).AddDays(kRecertPeriod)));
                Assert.That(item.IsDecertified, Is.False);
                Assert.That(otherManagement.LastRecertification, Is.Null);
                Assert.That(otherManagement.NextRecertDate, Is.EqualTo(kFirstSeen.AddDays(kInitialPeriod)));
            });
        }

        [Test]
        public void ApplyRecertifications_DueDateFollowsTheOwnerInterval()
        {
            GenericConfigItem item = Item(1, "r1", ownerInterval: 90);

            GenericRecertCalculator.ApplyRecertifications([item], [Decision(1, 1, "r1", kNow, true)], kInitialPeriod, kRecertPeriod);

            Assert.That(item.NextRecertDate, Is.EqualTo(kNow.AddDays(90)));
        }

        [Test]
        public void ApplyRecertifications_DecertifiedItemStaysDueFromTheDecertification()
        {
            GenericConfigItem item = Item(1, "r1");
            DateTime decertified = kNow.AddDays(-100);

            GenericRecertCalculator.ApplyRecertifications([item], [Decision(1, 1, "r1", decertified, false)], kInitialPeriod, kRecertPeriod);

            Assert.Multiple(() =>
            {
                Assert.That(item.IsDecertified, Is.True);
                Assert.That(item.NextRecertDate, Is.EqualTo(decertified));
                Assert.That(GenericRecertCalculator.IsDueWithin(item, kNow, 0), Is.True);
            });
        }

        [Test]
        public void ApplyRecertifications_RecertifyingADecertifiedItemMakesItDueLater()
        {
            GenericConfigItem item = Item(1, "r1");
            List<GenericRecertification> decisions = [Decision(1, 1, "r1", kNow.AddDays(-10), false), Decision(2, 1, "r1", kNow, true)];

            GenericRecertCalculator.ApplyRecertifications([item], decisions, kInitialPeriod, kRecertPeriod);

            Assert.Multiple(() =>
            {
                Assert.That(item.IsDecertified, Is.False);
                Assert.That(GenericRecertCalculator.IsDueWithin(item, kNow, 30), Is.False);
            });
        }

        [TestCase(null, 365, 365)]
        [TestCase(0, 365, 365)]
        [TestCase(90, 365, 90)]
        public void CalcNextRecertDate_PrefersOwnerInterval(int? ownerInterval, int period, int expectedDays)
        {
            Assert.That(GenericRecertCalculator.CalcNextRecertDate(kNow, ownerInterval, period), Is.EqualTo(kNow.AddDays(expectedDays)));
        }

        [TestCase(-5, 0, true)]
        [TestCase(5, 0, false)]
        [TestCase(5, 5, true)]
        [TestCase(5, 4, false)]
        public void IsDueWithin_IncludesOverdueItems(int dueInDays, int lookAheadDays, bool expected)
        {
            GenericConfigItem item = new() { NextRecertDate = kNow.AddDays(dueInDays) };

            Assert.That(GenericRecertCalculator.IsDueWithin(item, kNow, lookAheadDays), Is.EqualTo(expected));
        }

        [Test]
        public void IsDueWithin_ComparesLocalAndUtcInstantsAsUtc()
        {
            DateTime nowUtc = new(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
            DateTime nowLocal = nowUtc.ToLocalTime();

            Assert.Multiple(() =>
            {
                Assert.That(GenericRecertCalculator.IsDueWithin(new GenericConfigItem { NextRecertDate = nowUtc.AddMinutes(-1) }, nowLocal, 0), Is.True);
                Assert.That(GenericRecertCalculator.IsDueWithin(new GenericConfigItem { NextRecertDate = nowUtc.AddMinutes(1) }, nowLocal, 0), Is.False);
                Assert.That(GenericRecertCalculator.IsDueWithin(new GenericConfigItem { NextRecertDate = nowLocal.AddMinutes(-1) }, nowUtc, 0), Is.True);
                Assert.That(GenericRecertCalculator.IsDueWithin(new GenericConfigItem { NextRecertDate = nowLocal.AddMinutes(1) }, nowUtc, 0), Is.False);
            });
        }

        [Test]
        public void IsUnused_ComparesLocalAndUtcInstantsAsUtc()
        {
            DateTime cutUtc = new(2026, 5, 1, 12, 0, 0, DateTimeKind.Utc);
            DateTime cutLocal = cutUtc.ToLocalTime();

            Assert.Multiple(() =>
            {
                Assert.That(GenericRecertCalculator.IsUnused(new GenericConfigItem { LastUsed = cutUtc.AddMinutes(-1) }, cutLocal, cutLocal), Is.True);
                Assert.That(GenericRecertCalculator.IsUnused(new GenericConfigItem { LastUsed = cutUtc.AddMinutes(1) }, cutLocal, cutLocal), Is.False);
                Assert.That(GenericRecertCalculator.IsUnused(new GenericConfigItem { FirstSeen = cutUtc.AddMinutes(-1) }, cutLocal, cutLocal), Is.True);
                Assert.That(GenericRecertCalculator.IsUnused(new GenericConfigItem { FirstSeen = cutUtc.AddMinutes(1) }, cutLocal, cutLocal), Is.False);
            });
        }

        [Test]
        public void IsUnused_UsesLastUseOrFirstSeen()
        {
            DateTime cut = kNow.AddDays(-30);
            DateTime tolerance = kNow.AddDays(-10);

            Assert.Multiple(() =>
            {
                Assert.That(GenericRecertCalculator.IsUnused(new GenericConfigItem { LastUsed = kNow.AddDays(-40) }, cut, tolerance), Is.True);
                Assert.That(GenericRecertCalculator.IsUnused(new GenericConfigItem { LastUsed = kNow.AddDays(-1) }, cut, tolerance), Is.False);
                Assert.That(GenericRecertCalculator.IsUnused(new GenericConfigItem { FirstSeen = kNow.AddDays(-20) }, cut, tolerance), Is.True);
                Assert.That(GenericRecertCalculator.IsUnused(new GenericConfigItem { FirstSeen = kNow.AddDays(-5) }, cut, tolerance), Is.False);
            });
        }

        [Test]
        public void DisplayName_FallsBackToUid()
        {
            Assert.That(new GenericConfigItem { ItemUid = "u1" }.DisplayName, Is.EqualTo("u1"));
            Assert.That(new GenericConfigItem { ItemUid = "u1", ItemName = "n1" }.DisplayName, Is.EqualTo("n1"));
        }
    }
}
