using FWO.Data.DeviceSpecificSettings;
using Newtonsoft.Json;

namespace FWO.Ui.Pages.Settings;

/// <summary>One editable string-to-string mapping row.</summary>
public sealed record DeviceSpecificStringMapRow(string Key, string Value);

/// <summary>Converts string-map settings between typed values and lossless editor rows.</summary>
public static class DeviceSpecificStringMap
{
    /// <summary>Serializes a typed map as ordered editor rows.</summary>
    public static string Serialize(IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        List<DeviceSpecificStringMapRow> rows =
            [.. values.Select(value => new DeviceSpecificStringMapRow(value.Key, value.Value))];
        return SerializeRows(rows);
    }

    /// <summary>Serializes editor rows while preserving their order and incomplete values.</summary>
    public static string SerializeRows(IEnumerable<DeviceSpecificStringMapRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        return JsonConvert.SerializeObject(rows);
    }

    /// <summary>Deserializes editor rows without discarding incomplete input.</summary>
    public static List<DeviceSpecificStringMapRow> ParseRows(string value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? []
            : JsonConvert.DeserializeObject<List<DeviceSpecificStringMapRow>>(value) ?? [];
    }

    /// <summary>Converts complete editor rows to a validated case-insensitive dictionary.</summary>
    public static Dictionary<string, string> ToDictionary(string value)
    {
        Dictionary<string, string> result = new(StringComparer.OrdinalIgnoreCase);
        foreach (DeviceSpecificStringMapRow row in ParseRows(value))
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
