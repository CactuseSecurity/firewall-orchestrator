using FWO.Ui.Services;
using NUnit.Framework;
using System.Text.Json;

namespace FWO.Test
{
    [TestFixture]
    [Parallelizable]
    internal class HasuraFilterExpressionsTest
    {
        private static readonly Dictionary<int, string> kNames = new() { [3] = "Done", [1] = "Draft", [2] = "" };

        [TestCase(FancyColumnFilterOperator.NotEquals, FancyColumnFilterOperator.Equals)]
        [TestCase(FancyColumnFilterOperator.NotContains, FancyColumnFilterOperator.Contains)]
        [TestCase(FancyColumnFilterOperator.IsEmpty, FancyColumnFilterOperator.IsNotEmpty)]
        [TestCase(FancyColumnFilterOperator.StartsWith, FancyColumnFilterOperator.StartsWith)]
        public void PositiveOperator_InvertsOnlyNegatedOperators(FancyColumnFilterOperator filterOperator, FancyColumnFilterOperator expected)
        {
            Assert.That(HasuraFilterExpressions.PositiveOperator(filterOperator), Is.EqualTo(expected));
        }

        [Test]
        public void ApplyNegation_WrapsNegatedOperatorsAndKeepsIgnoredFilters()
        {
            Dictionary<string, object> condition = HasuraFilterExpressions.Field("id", HasuraFilterExpressions.Comparison(HasuraFilterExpressions.kEq, 1));

            Assert.Multiple(() =>
            {
                Assert.That(HasuraFilterExpressions.ApplyNegation(FancyColumnFilterOperator.Equals, condition), Is.SameAs(condition));
                Assert.That(JsonSerializer.Serialize(HasuraFilterExpressions.ApplyNegation(FancyColumnFilterOperator.NotEquals, condition)),
                    Is.EqualTo("""{"_not":{"id":{"_eq":1}}}"""));
                Assert.That(HasuraFilterExpressions.ApplyNegation(FancyColumnFilterOperator.NotEquals, null), Is.Null);
            });
        }

        [Test]
        public void EscapeLikePattern_EscapesWildcardsAndTheEscapeCharacter()
        {
            Assert.That(HasuraFilterExpressions.EscapeLikePattern(@"a\b%c_d"), Is.EqualTo(@"a\\b\%c\_d"));
        }

        [TestCase(FancyColumnFilterOperator.Equals, "d", new int[0])]
        [TestCase(FancyColumnFilterOperator.Equals, "DONE", new[] { 3 })]
        [TestCase(FancyColumnFilterOperator.StartsWith, "d", new[] { 1, 3 })]
        [TestCase(FancyColumnFilterOperator.EndsWith, "ft", new[] { 1 })]
        [TestCase(FancyColumnFilterOperator.Contains, "o", new[] { 3 })]
        [TestCase(FancyColumnFilterOperator.IsNotEmpty, "", new[] { 1, 3 })]
        public void MatchingKeys_ComparesTheNamesCaseInsensitively(FancyColumnFilterOperator filterOperator, string value, int[] expected)
        {
            Assert.That(HasuraFilterExpressions.MatchingKeys(filterOperator, value, kNames), Is.EqualTo(expected));
        }

        [TestCase(FancyColumnFilterOperator.GreaterThan, """{"_gte":"2026-12-22"}""")]
        [TestCase(FancyColumnFilterOperator.GreaterThanOrEqual, """{"_gte":"2026-12-21"}""")]
        [TestCase(FancyColumnFilterOperator.LessThan, """{"_lt":"2026-12-21"}""")]
        [TestCase(FancyColumnFilterOperator.LessThanOrEqual, """{"_lt":"2026-12-22"}""")]
        public void DayComparison_ComparesWholeDays(FancyColumnFilterOperator filterOperator, string expected)
        {
            Assert.That(JsonSerializer.Serialize(HasuraFilterExpressions.DayComparison(filterOperator, "2026-12-21", null)), Is.EqualTo(expected));
        }

        [Test]
        public void DayComparison_LastDay_EndsAtInfinity()
        {
            Assert.That(JsonSerializer.Serialize(HasuraFilterExpressions.DayComparison(FancyColumnFilterOperator.Equals, "9999-12-31", null)),
                Is.EqualTo("""{"_gte":"9999-12-31","_lt":"infinity"}"""));
        }

        [TestCase("2026-13-01", null)]
        [TestCase("2026-12-01", "not a day")]
        public void DayComparison_InvalidDays_AreIgnored(string value, string? valueTo)
        {
            Assert.That(HasuraFilterExpressions.DayComparison(FancyColumnFilterOperator.Between, value, valueTo), Is.Null);
        }

        [Test]
        public void NestedAndNotNull_BuildRelationshipConditions()
        {
            Dictionary<string, object> condition = HasuraFilterExpressions.Nested("reqtasks", HasuraFilterExpressions.Field("start", HasuraFilterExpressions.NotNull()));

            Assert.That(JsonSerializer.Serialize(condition), Is.EqualTo("""{"reqtasks":{"start":{"_is_null":false}}}"""));
        }
    }
}
