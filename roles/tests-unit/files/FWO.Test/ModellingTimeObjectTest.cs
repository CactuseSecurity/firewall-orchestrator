using FWO.Basics;
using FWO.Data.Modelling;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Tests the modelled time object: its period, the start normalized to "at once", and the instants of start and end on
    /// the clock of a management.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class ModellingTimeObjectTest
    {
        private static readonly DateOnly kToday = new(2026, 12, 16);

        private static ModellingTimeObject TimeObject(DateOnly? start, DateOnly end) => new() { Id = 1, Name = "20261231", StartDate = start, EndDate = end };

        [TestCase(null, null)]
        [TestCase("2026-12-01", null)]
        [TestCase("2026-12-16", null)]
        [TestCase("2026-12-17", "2026-12-17")]
        public void NormalizedStart_TreatsStartsUntilTodayAsAtOnce(string? start, string? expected)
        {
            DateOnly? startDate = start == null ? null : DateOnly.Parse(start);
            DateOnly? expectedDate = expected == null ? null : DateOnly.Parse(expected);
            Assert.That(ModellingTimeObject.NormalizedStart(startDate, kToday), Is.EqualTo(expectedDate));
        }

        [Test]
        public void Instants_AreMidnightAndLastMinuteOnTheClockOfTheZone()
        {
            TimeZoneInfo berlin = FwoTime.Resolve("Europe/Berlin", TimeZoneInfo.Utc);
            ModellingTimeObject timeObject = TimeObject(new DateOnly(2026, 7, 1), new DateOnly(2026, 12, 31));

            Assert.Multiple(() =>
            {
                Assert.That(timeObject.StartInstant(berlin), Is.EqualTo(new DateTime(2026, 6, 30, 22, 0, 0, DateTimeKind.Utc)));
                Assert.That(timeObject.EndInstant(berlin), Is.EqualTo(new DateTime(2026, 12, 31, 22, 59, 0, DateTimeKind.Utc)));
                Assert.That(timeObject.EndInstant(TimeZoneInfo.Utc), Is.EqualTo(new DateTime(2026, 12, 31, 23, 59, 0, DateTimeKind.Utc)));
                Assert.That(TimeObject(null, kToday).StartInstant(berlin), Is.Null);
            });
        }

        [Test]
        public void PeriodAndExpiry_AreComparedByDay()
        {
            ModellingTimeObject timeObject = TimeObject(null, new DateOnly(2026, 12, 15));
            ModellingTimeObject copy = new(timeObject);

            Assert.Multiple(() =>
            {
                Assert.That(timeObject.HasPeriod(null, new DateOnly(2026, 12, 15)), Is.True);
                Assert.That(timeObject.HasPeriod(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 15)), Is.False);
                Assert.That(timeObject.IsExpired(kToday), Is.True);
                Assert.That(timeObject.IsExpired(new DateOnly(2026, 12, 15)), Is.False);
                Assert.That(ModellingTimeObject.HasEnded(new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 15)), Is.True);
                Assert.That(ModellingTimeObject.HasEnded(new DateOnly(2026, 12, 15), new DateOnly(2026, 12, 15)), Is.False, "the end day is still valid");
                Assert.That(copy.Name, Is.EqualTo(timeObject.Name));
                Assert.That(copy.HasPeriod(timeObject.StartDate, timeObject.EndDate), Is.True);
                Assert.That(ModellingTimeObject.DbDate(new DateOnly(2026, 1, 5)), Is.EqualTo("2026-01-05"));
                Assert.That(ModellingTimeObject.DbDate(null), Is.Null);
            });
        }

        [Test]
        public void Deserialization_ReadsDatesAndTheConnectionReference()
        {
            ModellingConnection? connection = Newtonsoft.Json.JsonConvert.DeserializeObject<ModellingConnection>(
                "{\"id\":5,\"time_object_id\":7,\"time_object\":{\"id\":7,\"name\":\"20261231\",\"start_date\":null,\"end_date\":\"2026-12-31\"}}");
            ModellingConnection copy = new(connection!);

            Assert.Multiple(() =>
            {
                Assert.That(connection!.TimeObjectId, Is.EqualTo(7));
                Assert.That(connection.TimeObject?.EndDate, Is.EqualTo(new DateOnly(2026, 12, 31)));
                Assert.That(connection.TimeObject?.StartDate, Is.Null);
                Assert.That(copy.TimeObjectId, Is.EqualTo(7));
                Assert.That(copy.TimeObject, Is.Not.SameAs(connection.TimeObject));
                Assert.That(copy.TimeObject?.Name, Is.EqualTo("20261231"));
            });
        }
    }
}
