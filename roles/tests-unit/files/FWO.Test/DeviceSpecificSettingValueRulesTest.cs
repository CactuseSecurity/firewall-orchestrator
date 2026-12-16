using FWO.Data.DeviceSpecificSettings;
using FWO.Services.DeviceSpecificSettings;
using NUnit.Framework;

namespace FWO.Test;

/// <summary>Covers the value rules shared by the device specific settings page and the import.</summary>
[TestFixture]
internal class DeviceSpecificSettingValueRulesTest
{
    [Test]
    public void NumberSettingsHaveTheirMinimum()
    {
        Assert.Multiple(() =>
        {
            Assert.That(DeviceSpecificSettingValueRules.MinimumNumber(DeviceSpecificSettingKeys.RequestResponseTimeout), Is.EqualTo(1));
            Assert.That(DeviceSpecificSettingValueRules.MinimumNumber(DeviceSpecificSettingKeys.RequestMaxAttempts), Is.EqualTo(1));
            Assert.That(DeviceSpecificSettingValueRules.MinimumNumber(DeviceSpecificSettingKeys.RequestCyclesBetweenAttempts), Is.Zero);
            Assert.Throws<ArgumentOutOfRangeException>(() => DeviceSpecificSettingValueRules.Normalize(DeviceSpecificSettingKeys.RequestMaxAttempts, 0));
            Assert.That(DeviceSpecificSettingValueRules.Normalize(DeviceSpecificSettingKeys.RequestCyclesBetweenAttempts, 0), Is.Zero);
        });
    }

    [Test]
    public void EndpointsAreNormalizedAndAnEmptyEndpointIsKept()
    {
        DeviceSpecificSettingKey<string> key = FirewallWriteSettingKeys.Endpoints[FirewallWriteOperation.HostCreate];

        Assert.Multiple(() =>
        {
            Assert.That(DeviceSpecificSettingValueRules.Normalize(key, " post /add-host "), Is.EqualTo("POST /add-host"));
            Assert.That(DeviceSpecificSettingValueRules.Normalize(key, ""), Is.EqualTo(""));
            Assert.Throws<ArgumentException>(() => DeviceSpecificSettingValueRules.Normalize(key, "FETCH /x"));
        });
    }

    [Test]
    public void AnInvalidSectionNameTemplateNamesItsKey()
    {
        ArgumentException? exception = Assert.Throws<ArgumentException>(() =>
            DeviceSpecificSettingValueRules.Normalize(DeviceSpecificSettingKeys.CheckPointLayerGuardSectionNameTemplate, "@@BROKEN"));

        Assert.That(exception!.ParamName, Is.EqualTo(DeviceSpecificSettingKeys.CheckPointLayerGuardSectionNameTemplate.DatabaseKey));
    }

    [Test]
    public void RulesetNameFormatsAreTrimmedAndAnEmptyFormatIsKept()
    {
        Assert.Multiple(() =>
        {
            Assert.That(DeviceSpecificSettingValueRules.Normalize(DeviceSpecificSettingKeys.RulesetNameFormat, " {name} ({id}) "), Is.EqualTo("{name} ({id})"));
            Assert.That(DeviceSpecificSettingValueRules.Normalize(DeviceSpecificSettingKeys.CommonServiceRulesetNameFormat, "ComSvc {id}"), Is.EqualTo("ComSvc {id}"));
            Assert.That(DeviceSpecificSettingValueRules.Normalize(DeviceSpecificSettingKeys.RulesetNameFormat, " "), Is.EqualTo(""), "empty stands for the default");
        });
    }

    [TestCase("no id")]
    [TestCase("{id}{id}")]
    [TestCase("ComSvc{id}")]
    [TestCase("{name}{id}")]
    [TestCase("{id} {other}")]
    public void AnInvalidRulesetNameFormatNamesItsKey(string format)
    {
        foreach (DeviceSpecificSettingKey key in DeviceSpecificSettingValueRules.RulesetNameFormatKeys)
        {
            ArgumentException? exception = Assert.Throws<ArgumentException>(() => DeviceSpecificSettingValueRules.Normalize(key, format));

            Assert.That(exception!.ParamName, Is.EqualTo(key.DatabaseKey));
        }
    }

    [TestCase(" Europe/Berlin ", "Europe/Berlin")]
    [TestCase("America/New_York", "America/New_York")]
    [TestCase("UTC", "UTC")]
    [TestCase(" ", "")]
    public void ManagementTimeZonesAreTrimmedAndAnEmptyZoneIsKept(string zone, string expected)
    {
        Assert.That(DeviceSpecificSettingValueRules.Normalize(DeviceSpecificSettingKeys.ManagementTimeZone, zone), Is.EqualTo(expected));
    }

    [TestCase("Mars/Base")]
    [TestCase("W. Europe Standard Time")]
    [TestCase("+01:00")]
    public void AManagementTimeZoneThatIsNoIanaZoneNamesItsKey(string zone)
    {
        ArgumentException? exception = Assert.Throws<ArgumentException>(
            () => DeviceSpecificSettingValueRules.Normalize(DeviceSpecificSettingKeys.ManagementTimeZone, zone));

        Assert.That(exception!.ParamName, Is.EqualTo(DeviceSpecificSettingKeys.ManagementTimeZone.DatabaseKey));
    }

    [Test]
    public void OtherValuesAreReturnedUnchanged()
    {
        Assert.That(DeviceSpecificSettingValueRules.Normalize(DeviceSpecificSettingKeys.ScUrl, " https://sc "), Is.EqualTo(" https://sc "));
    }
}
