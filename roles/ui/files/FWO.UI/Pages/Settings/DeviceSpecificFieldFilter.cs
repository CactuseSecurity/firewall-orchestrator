using FWO.Ui.Services;

namespace FWO.Ui.Pages.Settings
{
    /// <summary>
    /// Outcome of filtering the fields of the selected device specific settings level by a search term: which fields
    /// are shown and which sections are opened so that every match can be seen. An inactive filter shows all fields.
    /// </summary>
    public sealed class DeviceSpecificFieldFilterResult
    {
        /// <summary>Filter for an empty search term, which shows all fields.</summary>
        public static readonly DeviceSpecificFieldFilterResult Inactive = new(false, []);

        private readonly HashSet<DeviceSpecificFieldDefinition> visibleFields;

        /// <summary>Creates a filter result.</summary>
        /// <param name="isActive">True when a search term was given.</param>
        /// <param name="visibleFields">Fields shown while the filter is active.</param>
        public DeviceSpecificFieldFilterResult(bool isActive, HashSet<DeviceSpecificFieldDefinition> visibleFields)
        {
            IsActive = isActive;
            this.visibleFields = visibleFields;
        }

        /// <summary>True when a search term was given.</summary>
        public bool IsActive { get; }

        /// <summary>False only when a search term was given and no field matches it.</summary>
        public bool HasMatches => !IsActive || visibleFields.Count > 0;

        /// <summary>Whether the field is shown.</summary>
        /// <param name="field">Field of the selected level.</param>
        public bool IsVisible(DeviceSpecificFieldDefinition field) => !IsActive || visibleFields.Contains(field);

        /// <summary>Whether the filter opens the section, because fields of it match.</summary>
        /// <param name="section">Section of the settings page.</param>
        public bool OpensSection(DeviceSpecificFieldSection section) =>
            IsActive && visibleFields.Any(field => field.Section == section);
    }

    /// <summary>
    /// Filters the fields of the selected device specific settings level by their labels and section titles, matching
    /// like the search of the settings navigation (case and diacritic insensitive).
    /// </summary>
    public static class DeviceSpecificFieldFilter
    {
        /// <summary>
        /// Filters the given fields. A field is shown if its label matches or if the title of its section matches, so
        /// that a matching section keeps all its fields, like a matching heading of the settings navigation.
        /// </summary>
        /// <param name="fields">Fields of the selected level.</param>
        /// <param name="searchTerm">Term typed by the user; empty or whitespace only shows all fields.</param>
        /// <param name="fieldLabel">Label shown for a field, which is what the term is matched against.</param>
        /// <param name="sectionTitle">Title shown for a section; empty for the fields without section heading.</param>
        /// <returns>The fields to show.</returns>
        public static DeviceSpecificFieldFilterResult Apply(IEnumerable<DeviceSpecificFieldDefinition> fields, string? searchTerm,
            Func<DeviceSpecificFieldDefinition, string> fieldLabel, Func<DeviceSpecificFieldSection, string> sectionTitle)
        {
            string normalizedTerm = SettingsNavigationService.NormalizeForSearch(searchTerm ?? string.Empty);
            if (normalizedTerm.Length == 0)
            {
                return DeviceSpecificFieldFilterResult.Inactive;
            }

            HashSet<DeviceSpecificFieldSection> matchingSections = [];
            foreach (DeviceSpecificFieldSection section in Enum.GetValues<DeviceSpecificFieldSection>())
            {
                if (Matches(sectionTitle(section), normalizedTerm))
                {
                    matchingSections.Add(section);
                }
            }

            HashSet<DeviceSpecificFieldDefinition> visibleFields =
                [.. fields.Where(field => matchingSections.Contains(field.Section) || Matches(fieldLabel(field), normalizedTerm))];
            return new DeviceSpecificFieldFilterResult(true, visibleFields);
        }

        private static bool Matches(string text, string normalizedTerm) =>
            text.Length > 0 && SettingsNavigationService.NormalizeForSearch(text).Contains(normalizedTerm);
    }
}
