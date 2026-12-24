using BlazorTable;
using FWO.Ui.Shared;
using NUnit.Framework;

namespace FWO.Test;

[TestFixture]
internal class TicketIdFilterTest
{
    private static readonly List<long?> kTicketIds = [null, 0, 5, 7, 9];

    private static List<long?> Matches(string text, NumberCondition condition, string? prefix = "FWOT")
    {
        TicketIdFilter<long?>.Selection selection = new(text, condition, prefix, value => value);
        return [.. kTicketIds.Where(selection.Predicate().Compile())];
    }

    [TestCase("FWOT7")]
    [TestCase("fwot7")]
    [TestCase(" 7 ")]
    public void EqualTo_AcceptsTheIdWithAndWithoutPrefix(string text)
    {
        Assert.That(Matches(text, NumberCondition.IsEqualTo), Is.EqualTo(new List<long?> { 7 }));
    }

    [Test]
    public void Comparisons_UseTheNumericId()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Matches("FWOT7", NumberCondition.IsNotEqualTo), Is.EqualTo(new List<long?> { 5, 9 }));
            Assert.That(Matches("FWOT7", NumberCondition.IsGreaterThan), Is.EqualTo(new List<long?> { 9 }));
            Assert.That(Matches("FWOT7", NumberCondition.IsGreaterThanOrEqualTo), Is.EqualTo(new List<long?> { 7, 9 }));
            Assert.That(Matches("FWOT7", NumberCondition.IsLessThan), Is.EqualTo(new List<long?> { 5 }));
            Assert.That(Matches("FWOT7", NumberCondition.IsLessThanOrEqualTo), Is.EqualTo(new List<long?> { 5, 7 }));
        });
    }

    [Test]
    public void MissingIds_CountAsEmpty()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Matches("", NumberCondition.IsNull), Is.EqualTo(new List<long?> { null, 0 }));
            Assert.That(Matches("", NumberCondition.IsNotNull), Is.EqualTo(new List<long?> { 5, 7, 9 }));
        });
    }

    [TestCase("XY7", "FWOT")]
    [TestCase("", "FWOT")]
    [TestCase("FWOT7", "")]
    public void OtherText_MatchesNoTicket(string text, string prefix)
    {
        Assert.That(Matches(text, NumberCondition.IsNotEqualTo, prefix), Is.Empty);
    }

    [Test]
    public void ConditionTexts_AreTheTextsOfTheOtherFilters()
    {
        Assert.Multiple(() =>
        {
            Assert.That(Enum.GetValues<NumberCondition>().Select(FilterConditionText.Key), Is.Unique);
            Assert.That(() => FilterConditionText.Key((NumberCondition)99), Throws.InstanceOf<ArgumentOutOfRangeException>());
        });
    }
}
