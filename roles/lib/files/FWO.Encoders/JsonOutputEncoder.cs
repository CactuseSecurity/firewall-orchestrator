using System.Text.Json;

namespace FWO.Encoders
{
    /// <summary>
    /// Encodes values for JSON text that is assembled as a string. Values can come from imported firewall data or
    /// user input, so quotes, backslashes and control characters must not end the string or break the document.
    /// </summary>
    public static class JsonOutputEncoder
    {
        /// <summary>
        /// Encodes a value as a complete JSON string literal, including the surrounding quotes.
        /// </summary>
        /// <param name="value">The value to write, null is treated as empty.</param>
        /// <returns>The quoted and escaped JSON string.</returns>
        public static string EncodeString(string? value)
        {
            return JsonSerializer.Serialize(value ?? "");
        }
    }
}
