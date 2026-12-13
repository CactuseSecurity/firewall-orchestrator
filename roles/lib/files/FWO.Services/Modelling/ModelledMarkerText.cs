namespace FWO.Services.Modelling
{
    /// <summary>
    /// Handles the modelled marker (e.g. "FWOC") in texts that users partly choose, such as connection and rule names. The
    /// marker followed by a connection id links a rule to its connection, so it must not come from a user-chosen name.
    /// Only a marker followed by a digit counts, as only that can be read as a link.
    /// </summary>
    public static class ModelledMarkerText
    {
        /// <summary>
        /// Removes every marker followed by a digit from a text, ignoring case.
        /// </summary>
        /// <param name="text">Text that may contain the marker.</param>
        /// <param name="marker">Configured modelled marker.</param>
        /// <returns>The text without such markers; an empty string for a missing text.</returns>
        public static string Strip(string? text, string? marker)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(marker))
            {
                return text ?? "";
            }
            string stripped = text;
            int index = FindMarkedId(stripped, marker, 0);
            while (index >= 0)
            {
                stripped = stripped.Remove(index, marker.Length);
                index = FindMarkedId(stripped, marker, index);
            }
            return stripped;
        }

        /// <summary>
        /// Counts the markers followed by a digit in a text, ignoring case.
        /// </summary>
        /// <param name="text">Text that may contain the marker.</param>
        /// <param name="marker">Configured modelled marker.</param>
        /// <returns>Number of such markers; 0 for a missing text or marker.</returns>
        public static int CountMarkedIds(string? text, string? marker)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(marker))
            {
                return 0;
            }
            int count = 0;
            int index = FindMarkedId(text, marker, 0);
            while (index >= 0)
            {
                count++;
                index = FindMarkedId(text, marker, index + marker.Length);
            }
            return count;
        }

        private static int FindMarkedId(string text, string marker, int startIndex)
        {
            int index = text.IndexOf(marker, startIndex, StringComparison.OrdinalIgnoreCase);
            while (index >= 0)
            {
                int idStart = index + marker.Length;
                if (idStart < text.Length && char.IsAsciiDigit(text[idStart]))
                {
                    return index;
                }
                index = text.IndexOf(marker, index + 1, StringComparison.OrdinalIgnoreCase);
            }
            return -1;
        }
    }
}
