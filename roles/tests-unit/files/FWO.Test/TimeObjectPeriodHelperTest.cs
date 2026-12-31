using FWO.Data.Workflow;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>Tests which start a new time object is stored with, and the last day an end bound includes.</summary>
    [TestFixture]
    [Parallelizable]
    internal class TimeObjectPeriodHelperTest
    {
        private static readonly DateTime kNow = new(2026, 7, 1, 12, 0, 0, DateTimeKind.Utc);
        private static readonly DateTime kPast = kNow.AddDays(-30);
        private static readonly DateTime kFuture = kNow.AddDays(30);

        [Test]
        public void EffectiveStart_TurnsAPastStartIntoAtOnce()
        {
            Assert.Multiple(() =>
            {
                Assert.That(TimeObjectPeriodHelper.EffectiveStart(kPast, kFuture, kNow), Is.Null);
                Assert.That(TimeObjectPeriodHelper.EffectiveStart(kNow, kFuture, kNow), Is.Null);
                Assert.That(TimeObjectPeriodHelper.EffectiveStart(kPast, kPast.AddDays(1), kNow), Is.Null);
                Assert.That(TimeObjectPeriodHelper.EffectiveStart(null, kFuture, kNow), Is.Null);
            });
        }

        [Test]
        public void EffectiveStart_KeepsAFutureStartAndAStartWithoutValidEnd()
        {
            Assert.Multiple(() =>
            {
                Assert.That(TimeObjectPeriodHelper.EffectiveStart(kFuture, kFuture.AddDays(1), kNow), Is.EqualTo(kFuture));
                Assert.That(TimeObjectPeriodHelper.EffectiveStart(kPast, null, kNow), Is.EqualTo(kPast));
                Assert.That(TimeObjectPeriodHelper.EffectiveStart(kPast, kPast.AddDays(-1), kNow), Is.EqualTo(kPast));
            });
        }

        [Test]
        public void OnLastValidDay_CountsAnEndAtMidnightToTheDayBefore()
        {
            Assert.Multiple(() =>
            {
                Assert.That(TimeObjectPeriodHelper.OnLastValidDay(new DateTime(2027, 1, 1)), Is.EqualTo(new DateTime(2026, 12, 31)));
                Assert.That(TimeObjectPeriodHelper.OnLastValidDay(new DateTime(2026, 12, 31, 23, 59, 0)), Is.EqualTo(new DateTime(2026, 12, 31, 23, 59, 0)));
            });
        }
    }
}
