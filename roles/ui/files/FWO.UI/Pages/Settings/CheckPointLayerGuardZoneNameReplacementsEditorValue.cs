using FWO.Data.DeviceSpecificSettings;
using Newtonsoft.Json;

namespace FWO.Ui.Pages.Settings;

/// <summary>One editable Check Point LayerGuard zone-name replacement row.</summary>
public sealed record CheckPointLayerGuardZoneNameReplacementRow(string Key, string Value);

/// <summary>Converts Check Point LayerGuard zone-name replacements between typed values and lossless editor rows.</summary>
public static class CheckPointLayerGuardZoneNameReplacementsEditorValue
{
    /// <summary>Serializes a typed map as ordered editor rows.</summary>
    public static string Serialize(IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        List<CheckPointLayerGuardZoneNameReplacementRow> rows =
            [.. values.Select(value => new CheckPointLayerGuardZoneNameReplacementRow(value.Key, value.Value))];
        return SerializeRows(rows);
    }

    /// <summary>Serializes editor rows while preserving their order and incomplete values.</summary>
    public static string SerializeRows(IEnumerable<CheckPointLayerGuardZoneNameReplacementRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return JsonConvert.SerializeObject(rows);
    }

    /// <summary>Deserializes editor rows without discarding incomplete input.</summary>
    public static List<CheckPointLayerGuardZoneNameReplacementRow> ParseRows(string value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? []
            : JsonConvert.DeserializeObject<List<CheckPointLayerGuardZoneNameReplacementRow>>(value) ?? [];
    }

    /// <summary>Converts complete editor rows to a validated case-insensitive dictionary.</summary>
    public static Dictionary<string, string> ToDictionary(string value)
    {
        Dictionary<string, string> result = new(StringComparer.OrdinalIgnoreCase);
        foreach (CheckPointLayerGuardZoneNameReplacementRow row in ParseRows(value))
        {
            string key = row.Key?.Trim() ?? "";
            string replacement = row.Value?.Trim() ?? "";
            if (key.Length == 0 || replacement.Length == 0 || !result.TryAdd(key, replacement))
            {
                throw new ArgumentException(
                    "Zone-name replacement rows require nonblank values and unique keys ignoring case.",
                    DeviceSpecificSettingKeys.CheckPointLayerGuardZoneNameReplacements.DatabaseKey);
            }
        }
        return result;
    }
}
