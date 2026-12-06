using FWO.Ai.Client.ReasonChecks;
using NUnit.Framework;

namespace FWO.Test;

/// <summary>
/// Tests reading the verdict from the answer of a reason check: verdict lines with and without markup, the verdict
/// words, NOT_GENUINE versus GENUINE, partial answers while they are streamed, and answers without verdict.
/// </summary>
[TestFixture]
[Parallelizable]
internal class ReasonVerdictParserTest
{
    /// <summary>
    /// Verifies that the verdict line of the answer format is read.
    /// </summary>
    [TestCase("Verdict: GENUINE\nCriteria:\nPurpose: met", ReasonVerdict.Genuine)]
    [TestCase("Verdict: INSUFFICIENT\r\nKriterien:", ReasonVerdict.Insufficient)]
    [TestCase("Verdict: NOT_GENUINE\nKriterien:", ReasonVerdict.NotGenuine)]
    public void Parse_WithVerdictLine_ReturnsVerdict(string answer, ReasonVerdict expectedVerdict)
    {
        Assert.That(ReasonVerdictParser.Parse(answer), Is.EqualTo(expectedVerdict));
    }

    /// <summary>
    /// Verifies that verdict lines decorated with markup, numbering or other case are read.
    /// </summary>
    [TestCase("1. **Verdict:** NOT_GENUINE", ReasonVerdict.NotGenuine)]
    [TestCase("## Verdict: INSUFFICIENT", ReasonVerdict.Insufficient)]
    [TestCase("> **verdict** - `genuine`", ReasonVerdict.Genuine)]
    [TestCase("VERDICT:NOT GENUINE", ReasonVerdict.NotGenuine)]
    [TestCase("  - Verdict = Not-Genuine.", ReasonVerdict.NotGenuine)]
    public void Parse_WithDecoratedVerdictLine_ReturnsVerdict(string answer, ReasonVerdict expectedVerdict)
    {
        Assert.That(ReasonVerdictParser.Parse(answer), Is.EqualTo(expectedVerdict));
    }

    /// <summary>
    /// Verifies that the verdict line wins over verdict words before it, e.g. in an introduction.
    /// </summary>
    [Test]
    public void Parse_WithVerdictWordBeforeVerdictLine_ReturnsVerdictOfLine()
    {
        string answer = "I check whether the reason is GENUINE.\nVerdict: INSUFFICIENT";

        Assert.That(ReasonVerdictParser.Parse(answer), Is.EqualTo(ReasonVerdict.Insufficient));
    }

    /// <summary>
    /// Verifies that without a verdict line the first standalone verdict word is read, NOT_GENUINE never being read as
    /// GENUINE.
    /// </summary>
    [TestCase("Urteil: NOT_GENUINE, da kein Zweck erkennbar ist.", ReasonVerdict.NotGenuine)]
    [TestCase("Bewertung NOT GENUINE", ReasonVerdict.NotGenuine)]
    [TestCase("The result is INSUFFICIENT; it is not GENUINE.", ReasonVerdict.Insufficient)]
    [TestCase("Ergebnis:\nGENUINE", ReasonVerdict.Genuine)]
    [TestCase("Verdict (overall): GENUINE", ReasonVerdict.Genuine)]
    public void Parse_WithoutVerdictLine_ReturnsFirstVerdictWord(string answer, ReasonVerdict expectedVerdict)
    {
        Assert.That(ReasonVerdictParser.Parse(answer), Is.EqualTo(expectedVerdict));
    }

    /// <summary>
    /// Verifies that verdict words inside other words or in lower case prose are not read as verdict.
    /// </summary>
    [TestCase("The reason is genuine and sufficient.")]
    [TestCase("GENUINELY_INSUFFICIENTX")]
    [TestCase("XGENUINE")]
    [TestCase("Criteria:\nPurpose: met")]
    public void Parse_WithoutVerdict_ReturnsUnknown(string answer)
    {
        Assert.That(ReasonVerdictParser.Parse(answer), Is.EqualTo(ReasonVerdict.Unknown));
    }

    /// <summary>
    /// Verifies that partial answers while they are streamed give no verdict until the verdict word is complete.
    /// </summary>
    [TestCase("", ReasonVerdict.Unknown)]
    [TestCase("Verd", ReasonVerdict.Unknown)]
    [TestCase("Verdict: ", ReasonVerdict.Unknown)]
    [TestCase("Verdict: NOT", ReasonVerdict.Unknown)]
    [TestCase("Verdict: NOT_GEN", ReasonVerdict.Unknown)]
    [TestCase("Verdict: INSUFF", ReasonVerdict.Unknown)]
    [TestCase("Verdict: NOT_GENUINE", ReasonVerdict.NotGenuine)]
    public void Parse_WithPartialAnswer_ReturnsVerdictOnceComplete(string answer, ReasonVerdict expectedVerdict)
    {
        Assert.That(ReasonVerdictParser.Parse(answer), Is.EqualTo(expectedVerdict));
    }

    /// <summary>
    /// Verifies that no answer gives no verdict.
    /// </summary>
    [Test]
    public void Parse_WithNull_ReturnsUnknown()
    {
        Assert.That(ReasonVerdictParser.Parse(null), Is.EqualTo(ReasonVerdict.Unknown));
    }

    /// <summary>
    /// Verifies that only the verdict line is read, not verdict words outside of it, and a partial verdict line not
    /// before its word is complete.
    /// </summary>
    [TestCase("Verdict: INSUFFICIENT\nGENUINE", ReasonVerdict.Insufficient)]
    [TestCase("1. **Verdict:** NOT_GENUINE", ReasonVerdict.NotGenuine)]
    [TestCase("Urteil: NOT_GENUINE, da kein Zweck erkennbar ist.", ReasonVerdict.Unknown)]
    [TestCase("Verdict: NOT_GEN", ReasonVerdict.Unknown)]
    [TestCase("", ReasonVerdict.Unknown)]
    [TestCase(null, ReasonVerdict.Unknown)]
    public void ParseVerdictLine_ReadsOnlyTheVerdictLine(string? answer, ReasonVerdict expectedVerdict)
    {
        Assert.That(ReasonVerdictParser.ParseVerdictLine(answer), Is.EqualTo(expectedVerdict));
    }

    /// <summary>
    /// Verifies that the verdict line is removed with the blank lines around it, keeping the indentation of the next
    /// line, a text following the verdict on its line, with an opening bracket, and the text before a verdict line that
    /// does not start the answer.
    /// </summary>
    [TestCase("Verdict: NOT_GENUINE\n\nKriterien:\nZweck: nicht erfüllt", "Kriterien:\nZweck: nicht erfüllt")]
    [TestCase("Verdict: GENUINE\r\n\r\nKriterien:", "Kriterien:")]
    [TestCase("1. **Verdict:** INSUFFICIENT\n  Kriterien:", "  Kriterien:")]
    [TestCase("\n \nVerdict: GENUINE\nKriterien:", "Kriterien:")]
    [TestCase("Verdict: GENUINE", "")]
    [TestCase("Verdict: INSUFFICIENT – Zweck unklar\nKriterien:", "Zweck unklar\nKriterien:")]
    [TestCase("Verdict: INSUFFICIENT („Zweck“ fehlt)", "(„Zweck“ fehlt)")]
    [TestCase("Einleitung\nVerdict: NOT_GENUINE\n\nKriterien:", "Einleitung\nKriterien:")]
    [TestCase("Verdict: GENUINE\nVerdict: NOT_GENUINE", "Verdict: NOT_GENUINE")]
    public void RemoveVerdictLine_RemovesTheFirstVerdictLine(string answer, string expectedAnswer)
    {
        Assert.That(ReasonVerdictParser.RemoveVerdictLine(answer), Is.EqualTo(expectedAnswer));
    }

    /// <summary>
    /// Verifies that an answer without a verdict line is kept unchanged, also one with a verdict word outside a verdict
    /// line or with a partial verdict line, and that no answer gives an empty text.
    /// </summary>
    [TestCase("Urteil: NOT_GENUINE, da kein Zweck erkennbar ist.")]
    [TestCase("Verdict (overall): GENUINE")]
    [TestCase("Verdict: NOT_GEN")]
    [TestCase("Verdict: GENUINELY")]
    [TestCase("Kriterien:\nZweck: erfüllt")]
    public void RemoveVerdictLine_WithoutVerdictLine_KeepsTheAnswer(string answer)
    {
        Assert.Multiple(() =>
        {
            Assert.That(ReasonVerdictParser.RemoveVerdictLine(answer), Is.EqualTo(answer));
            Assert.That(ReasonVerdictParser.RemoveVerdictLine(null), Is.Empty);
            Assert.That(ReasonVerdictParser.RemoveVerdictLine(""), Is.Empty);
        });
    }
}
