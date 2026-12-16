using FWO.Basics;
using FWO.Data.DeviceSpecificSettings;
using FWO.Services.RulePositioning.CheckPoint;

namespace FWO.Services.DeviceSpecificSettings;

/// <summary>
/// Value rules of device specific settings beyond their JSON type, shared by the settings page and the import: number
/// minimums, the "METHOD path" form of firewall write endpoints, the Check Point LayerGuard section name template, the
/// ruleset name formats and the IANA name of the management time zone.
/// </summary>
public static class DeviceSpecificSettingValueRules
{
    /// <summary>Smallest response timeout in seconds.</summary>
    public const int kMinRequestResponseTimeout = 1;

    /// <summary>Smallest number of attempts of an external request.</summary>
    public const int kMinRequestMaxAttempts = 1;

    /// <summary>Smallest number of job cycles between two attempts.</summary>
    public const int kMinRequestCyclesBetweenAttempts = 0;

    private static readonly Dictionary<DeviceSpecificSettingKey, int> NumberMinimums = new()
    {
        [DeviceSpecificSettingKeys.RequestResponseTimeout] = kMinRequestResponseTimeout,
        [DeviceSpecificSettingKeys.RequestMaxAttempts] = kMinRequestMaxAttempts,
        [DeviceSpecificSettingKeys.RequestCyclesBetweenAttempts] = kMinRequestCyclesBetweenAttempts
    };

    private static readonly HashSet<DeviceSpecificSettingKey> EndpointKeys = [.. FirewallWriteSettingKeys.Endpoints.Values];

    /// <summary>Keys of the ruleset name formats, see <see cref="RulesetNameFormats"/>.</summary>
    public static readonly IReadOnlySet<DeviceSpecificSettingKey> RulesetNameFormatKeys =
        new HashSet<DeviceSpecificSettingKey> { DeviceSpecificSettingKeys.RulesetNameFormat, DeviceSpecificSettingKeys.CommonServiceRulesetNameFormat };

    /// <summary>Smallest value of a number setting; 0 for number settings without a stricter minimum.</summary>
    public static int MinimumNumber(DeviceSpecificSettingKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return NumberMinimums.GetValueOrDefault(key, 0);
    }

    /// <summary>
    /// Checks a typed value against the rules of its key and returns the value to store: a firewall write endpoint in
    /// its canonical form, every other value unchanged. An empty endpoint stands for the shipped default and is kept.
    /// </summary>
    /// <exception cref="ArgumentException">The value breaks a rule of its key.</exception>
    public static object Normalize(DeviceSpecificSettingKey key, object value)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(value);

        if (value is int number && number < MinimumNumber(key))
        {
            throw new ArgumentOutOfRangeException(nameof(value), value,
                $"Setting '{key.DatabaseKey}' requires a whole number of at least {MinimumNumber(key)}.");
        }

        if (value is string endpoint && EndpointKeys.Contains(key) && !string.IsNullOrWhiteSpace(endpoint))
        {
            return FirewallWriteEndpoint.Parse(endpoint).ToString();
        }

        if (key == DeviceSpecificSettingKeys.CheckPointLayerGuardSectionNameTemplate
            && !CheckPointSectionNameTemplate.Parse((string)value).IsSuccess)
        {
            // The settings page recognizes this error by the key as parameter name.
            throw new ArgumentException("The Check Point LayerGuard section name template is invalid.", key.DatabaseKey);
        }

        if (value is string format && RulesetNameFormatKeys.Contains(key))
        {
            return NormalizeRulesetNameFormat(key, format);
        }

        if (value is string zone && key == DeviceSpecificSettingKeys.ManagementTimeZone)
        {
            return NormalizeTimeZone(key, zone);
        }

        return value;
    }

    /// <summary>
    /// A management time zone trimmed; empty stands for the installation zone and is kept.
    /// </summary>
    /// <exception cref="ArgumentException">The zone is not empty and no IANA time zone, see <see cref="FwoTime.IsIanaZone"/>.</exception>
    private static string NormalizeTimeZone(DeviceSpecificSettingKey key, string zone)
    {
        string trimmed = zone.Trim();
        if (trimmed.Length > 0 && !FwoTime.IsIanaZone(trimmed))
        {
            // The settings page recognizes this error by the key as parameter name.
            throw new ArgumentException("The management time zone is no IANA time zone.", key.DatabaseKey);
        }
        return trimmed;
    }

    /// <summary>
    /// A ruleset name format trimmed; empty stands for the default and is kept.
    /// </summary>
    /// <exception cref="ArgumentException">The format is not empty and invalid by <see cref="RulesetNameFormats.IsValid"/>.</exception>
    private static string NormalizeRulesetNameFormat(DeviceSpecificSettingKey key, string format)
    {
        string trimmed = format.Trim();
        if (trimmed.Length > 0 && !RulesetNameFormats.IsValid(trimmed))
        {
            // The settings page recognizes this error by the key as parameter name.
            throw new ArgumentException("The ruleset name format is invalid.", key.DatabaseKey);
        }
        return trimmed;
    }
}
