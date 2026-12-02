using System.Text;

namespace FWO.Services.RulePositioning.CheckPoint;

/// <summary>Applies configured literal substring replacements to one zone name.</summary>
public static class CheckPointZoneNameReplacer
{
    /// <summary>Returns the zone name with configured case-insensitive substring replacements.</summary>
    public static string Apply(
        string zoneName,
        IReadOnlyDictionary<string, string> replacements)
    {
        ArgumentNullException.ThrowIfNull(zoneName);
        ArgumentNullException.ThrowIfNull(replacements);

        List<KeyValuePair<string, string>> orderedReplacements =
        [
            .. replacements
                .Where(replacement => replacement.Key.Length > 0)
                .OrderByDescending(replacement => replacement.Key.Length)
                .ThenBy(replacement => replacement.Key, StringComparer.OrdinalIgnoreCase)
                .ThenBy(replacement => replacement.Key, StringComparer.Ordinal)
        ];
        StringBuilder result = new(zoneName.Length);
        int position = 0;
        while (position < zoneName.Length)
        {
            KeyValuePair<string, string> match = orderedReplacements.FirstOrDefault(replacement =>
                zoneName.AsSpan(position).StartsWith(replacement.Key.AsSpan(), StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(match.Key))
            {
                result.Append(match.Value);
                position += match.Key.Length;
            }
            else
            {
                result.Append(zoneName[position]);
                position++;
            }
        }
        return result.ToString();
    }
}
