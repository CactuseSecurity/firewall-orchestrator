using FWO.Middleware.Server.Services;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    [Parallelizable]
    internal class NotificationReplayGateTest
    {
        private static readonly DateTime kStart = new(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
        private static readonly TimeSpan kWindow = TimeSpan.FromHours(1);

        [Test]
        public void TryClaim_RefusesTheSameConnectionWithinTheWindow()
        {
            NotificationReplayGate gate = new(kWindow);

            Assert.Multiple(() =>
            {
                Assert.That(gate.TryClaim(10, kStart), Is.True);
                Assert.That(gate.TryClaim(10, kStart.AddMinutes(59)), Is.False);
                Assert.That(gate.TryClaim(11, kStart.AddMinutes(1)), Is.True);
            });
        }

        [Test]
        public void TryClaim_AllowsTheConnectionAgainAfterTheWindow()
        {
            NotificationReplayGate gate = new(kWindow);
            gate.TryClaim(10, kStart);

            Assert.That(gate.TryClaim(10, kStart.Add(kWindow)), Is.True);
            Assert.That(gate.TryClaim(10, kStart.Add(kWindow).AddMinutes(1)), Is.False);
        }

        [Test]
        public void Release_AllowsARetry()
        {
            NotificationReplayGate gate = new(kWindow);
            gate.TryClaim(10, kStart);

            gate.Release(10);

            Assert.That(gate.TryClaim(10, kStart.AddMinutes(1)), Is.True);
        }
    }
}
