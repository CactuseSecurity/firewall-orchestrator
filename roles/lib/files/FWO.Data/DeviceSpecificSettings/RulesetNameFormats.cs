using FWO.Data.Labelling;

namespace FWO.Data.DeviceSpecificSettings;

/// <summary>
/// Formats of the rulesets the rules of a modelled connection are written to on firewalls that group rules by ruleset
/// (Guardicore), set per management by the device specific settings <see cref="DeviceSpecificSettingKeys.RulesetNameFormat"/>
/// and <see cref="DeviceSpecificSettingKeys.CommonServiceRulesetNameFormat"/>. A format has the placeholders {name} and {id}
/// of the app of the connection and follows the rules of <see cref="LabelValueFormat"/>, so that every app gets a ruleset
/// of its own, e.g. "{name} ({id})" for "Exchange (COM-1611)" or "ComSvc {id}" for "ComSvc COM-1611".
/// </summary>
public static class RulesetNameFormats
{
    /// <summary>Default format of the rulesets of connections: the external app id.</summary>
    public const string kDefault = LabelValueFormat.kIdPlaceholder;

    /// <summary>Default format of the rulesets of common services.</summary>
    public const string kDefaultCommonService = "ComSvc " + LabelValueFormat.kIdPlaceholder;

    /// <summary>True if a format can be used, see <see cref="LabelValueFormat.IsValid"/>.</summary>
    /// <param name="format">Format to check.</param>
    public static bool IsValid(string? format) => LabelValueFormat.IsValid(format);

    /// <summary>The trimmed format if it is valid, else the given default.</summary>
    /// <param name="format">Configured format.</param>
    /// <param name="defaultFormat">Format used instead of an empty or invalid one.</param>
    public static string Effective(string? format, string defaultFormat)
    {
        string trimmed = format?.Trim() ?? "";
        return IsValid(trimmed) ? trimmed : defaultFormat;
    }

    /// <summary>The ruleset of an app by a format, see <see cref="LabelValueFormat.Value"/>.</summary>
    /// <param name="format">Configured format; an empty or invalid one is replaced by the default.</param>
    /// <param name="defaultFormat">Format used instead of an empty or invalid one.</param>
    /// <param name="appName">Name of the app.</param>
    /// <param name="appId">External id of the app.</param>
    public static string Name(string? format, string defaultFormat, string? appName, string appId) =>
        new LabelValueFormat(Effective(format, defaultFormat)).Value(appName, appId);
}
