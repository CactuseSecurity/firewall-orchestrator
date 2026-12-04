using FWO.Services.RulePositioning.CheckPoint;
using NUnit.Framework;

namespace FWO.Test;

[TestFixture]
[Parallelizable]
public class CheckPointZoneNameReplacerTest
{
    private static readonly IReadOnlyDictionary<string, string> kCustomerReplacements =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["DC-INTERN"] = "DCI",
            ["DC-EXTERN"] = "DCE",
            ["DC-CLOUD"] = "DCC",
            ["SERVICES"] = "SVE"
        };

    [TestCase("CUSTOMER-DC-INTERN", "CUSTOMER-DCI")]
    [TestCase("services-DC-CLOUD", "SVE-DCC")]
    [TestCase("DC-EXTERN-SERVICES", "DCE-SVE")]
    [TestCase("UNMAPPED", "UNMAPPED")]
    public void Apply_ReplacesCustomerZoneNameSubstrings(string zoneName, string expected)
    {
        string replaced = CheckPointZoneNameReplacer.Apply(zoneName, kCustomerReplacements);

        Assert.That(replaced, Is.EqualTo(expected));
    }

    [Test]
    public void Apply_UsesTheLongestMatchAtEachPosition()
    {
        Dictionary<string, string> replacements = new()
        {
            ["DC"] = "SHORT",
            ["DC-INTERN"] = "LONG"
        };

        string replaced = CheckPointZoneNameReplacer.Apply("DC-INTERN-DC", replacements);

        Assert.That(replaced, Is.EqualTo("LONG-SHORT"));
    }

    [Test]
    public void Apply_DoesNotProcessReplacementOutputAgain()
    {
        Dictionary<string, string> replacements = new()
        {
            ["A"] = "B",
            ["B"] = "C"
        };

        string replaced = CheckPointZoneNameReplacer.Apply("A", replacements);

        Assert.That(replaced, Is.EqualTo("B"));
    }

    [Test]
    public void Apply_WithNoReplacements_ReturnsTheOriginalName()
    {
        string replaced = CheckPointZoneNameReplacer.Apply("DC-INTERN", new Dictionary<string, string>());

        Assert.That(replaced, Is.EqualTo("DC-INTERN"));
    }
}
