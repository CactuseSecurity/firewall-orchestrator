using FWO.Config.Api.Data;
using System.ComponentModel;
using System.Reflection;
using System.Text.Json.Serialization;

namespace FWO.Test
{
    /// <summary>
    /// Builds the global config rows (config_user 0) a database holds for given settings, so that a simulated API
    /// connection can answer the config query of code that reads the settings as they are stored now.
    /// </summary>
    internal static class StoredConfigRows
    {
        /// <summary>
        /// Returns one global row for each setting whose value differs from its default; a setting at its default needs
        /// no row, as reading the config falls back to the default. Values are converted as the settings pages store them.
        /// </summary>
        /// <param name="settings">Settings to store, e.g. a <c>GlobalConfig</c> with the values a test configures.</param>
        public static ConfigItem[] Of(ConfigData settings)
        {
            ConfigData defaults = new();
            List<ConfigItem> rows = [];
            foreach (PropertyInfo property in typeof(ConfigData).GetProperties())
            {
                string? key = property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name;
                object? value = property.GetValue(settings);
                if (key == null || !property.CanWrite || value == null || Equals(value, property.GetValue(defaults)))
                {
                    continue;
                }
                string? storedValue = TypeDescriptor.GetConverter(property.PropertyType).ConvertToString(value);
                rows.Add(new ConfigItem { Key = key, Value = storedValue, User = 0 });
            }
            return [.. rows];
        }
    }
}
