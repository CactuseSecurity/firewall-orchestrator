using FWO.Data.DeviceSpecificSettings;
using FWO.Ui.Pages.Settings;
using NUnit.Framework;

namespace FWO.Test;

/// <summary>
/// Covers filtering the fields of a device specific settings level by label and section title: a matching section
/// keeps all its fields, sections with matches are opened, and an empty term shows all fields.
/// </summary>
[TestFixture]
internal sealed class DeviceSpecificFieldFilterTest
{
    private static readonly IReadOnlyList<DeviceSpecificFieldDefinition> kFields = DeviceSpecificSettingsData.Fields;

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public void Apply_WithoutTerm_ShowsAllFields(string? term)
    {
        DeviceSpecificFieldFilterResult filter = DeviceSpecificFieldFilter.Apply(kFields, term, Label, SectionTitle);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(filter.IsActive, Is.False);
            Assert.That(filter.HasMatches, Is.True);
            Assert.That(kFields.All(filter.IsVisible), Is.True);
            Assert.That(Enum.GetValues<DeviceSpecificFieldSection>().Any(filter.OpensSection), Is.False);
        }
    }

    [Test]
    public void Apply_LabelMatch_ShowsOnlyThatFieldAndOpensItsSection()
    {
        DeviceSpecificFieldDefinition scUrl = Field(DeviceSpecificSettingKeys.ScUrl);

        DeviceSpecificFieldFilterResult filter = DeviceSpecificFieldFilter.Apply(kFields, "dss_sc_url", Label, SectionTitle);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(filter.HasMatches, Is.True);
            Assert.That(kFields.Where(filter.IsVisible), Is.EquivalentTo(new[] { scUrl }));
            Assert.That(filter.OpensSection(DeviceSpecificFieldSection.SecureChange), Is.True);
            Assert.That(filter.OpensSection(DeviceSpecificFieldSection.FirewallWrite), Is.False);
        }
    }

    [Test]
    public void Apply_SectionTitleMatch_KeepsAllFieldsOfTheSection()
    {
        List<DeviceSpecificFieldDefinition> firewallWriteFields =
            [.. kFields.Where(field => field.Section == DeviceSpecificFieldSection.FirewallWrite)];

        DeviceSpecificFieldFilterResult filter = DeviceSpecificFieldFilter.Apply(kFields, "Write Section", Label, SectionTitle);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(firewallWriteFields, Is.Not.Empty);
            Assert.That(kFields.Where(filter.IsVisible), Is.EquivalentTo(firewallWriteFields));
            Assert.That(filter.OpensSection(DeviceSpecificFieldSection.FirewallWrite), Is.True);
            Assert.That(filter.OpensSection(DeviceSpecificFieldSection.General), Is.False);
        }
    }

    [Test]
    public void Apply_MatchesTheDetailPartOfTheLabel()
    {
        DeviceSpecificFieldFilterResult filter = DeviceSpecificFieldFilter.Apply(kFields, "detail-of-", DetailedLabel, SectionTitle);

        Assert.That(kFields.Where(filter.IsVisible), Is.EquivalentTo(kFields.Where(field => field.LabelDetailTextKey != null)));
    }

    [TestCase("ZONE DE RESUME")]
    [TestCase("zône dé résumé")]
    public void Apply_IgnoresCaseAndDiacritics(string term)
    {
        DeviceSpecificFieldDefinition logging = Field(DeviceSpecificSettingKeys.RuleLoggingOverride);
        string AccentedLabel(DeviceSpecificFieldDefinition field) => field == logging ? "Zone de Résumé" : Label(field);

        DeviceSpecificFieldFilterResult filter = DeviceSpecificFieldFilter.Apply(kFields, term, AccentedLabel, SectionTitle);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(kFields.Where(filter.IsVisible), Is.EquivalentTo(new[] { logging }));
            Assert.That(filter.OpensSection(DeviceSpecificFieldSection.General), Is.True);
        }
    }

    [Test]
    public void Apply_NoMatch_HasNoMatchesAndOpensNothing()
    {
        DeviceSpecificFieldFilterResult filter = DeviceSpecificFieldFilter.Apply(kFields, "no-such-setting", Label, SectionTitle);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(filter.IsActive, Is.True);
            Assert.That(filter.HasMatches, Is.False);
            Assert.That(kFields.Any(filter.IsVisible), Is.False);
            Assert.That(Enum.GetValues<DeviceSpecificFieldSection>().Any(filter.OpensSection), Is.False);
        }
    }

    [Test]
    public void Inactive_ShowsEveryField()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(DeviceSpecificFieldFilterResult.Inactive.IsActive, Is.False);
            Assert.That(DeviceSpecificFieldFilterResult.Inactive.HasMatches, Is.True);
            Assert.That(kFields.All(DeviceSpecificFieldFilterResult.Inactive.IsVisible), Is.True);
        }
    }

    private static DeviceSpecificFieldDefinition Field(DeviceSpecificSettingKey key) =>
        DeviceSpecificSettingsData.FindField(key) ?? throw new AssertionException($"no field for {key.DatabaseKey}");

    private static string Label(DeviceSpecificFieldDefinition field) => field.LabelTextKey;

    private static string DetailedLabel(DeviceSpecificFieldDefinition field) =>
        field.LabelDetailTextKey == null ? field.LabelTextKey : $"detail-of-{field.LabelDetailTextKey}: {field.LabelTextKey}";

    private static string SectionTitle(DeviceSpecificFieldSection section) => section switch
    {
        DeviceSpecificFieldSection.ExternalRequests => "External Requests Section",
        DeviceSpecificFieldSection.FirewallWrite => "Firewall Write Section",
        DeviceSpecificFieldSection.SecureChange => "SecureChange Section",
        _ => ""
    };
}
