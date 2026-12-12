using System.Text.Json.Serialization;

namespace FWO.Data.Middleware
{
    public class NormalizedConfigGetParameters
    {
        /// <summary>
        /// The number of management ids a request must name: the normalized config of exactly one management is returned.
        /// </summary>
        public const int kManagementIdCount = 1;

        /// <summary>
        /// The maximum length of <see cref="ConfigTime"/>.
        /// </summary>
        public const int kMaxConfigTimeLength = 32;

        /// <summary>
        /// Description of <see cref="ManagementIds"/>, used for the API documentation and the validation feedback.
        /// </summary>
        public static readonly string kManagementIdsDescription = $"Required. Exactly {kManagementIdCount} positive management id; "
            + "the latest normalized config of this management is returned.";

        /// <summary>
        /// Description of <see cref="ConfigTime"/>, used for the API documentation and the validation feedback.
        /// </summary>
        public static readonly string kConfigTimeDescription = "Optional, defaults to null. Point in time of the config; "
            + $"null or empty returns the latest config. At most {kMaxConfigTimeLength} characters.";

        /// <summary>
        /// The management whose config is requested, described by <see cref="kManagementIdsDescription"/>.
        /// </summary>
        [JsonPropertyName("mgm-ids")]
        public int[] ManagementIds { get; set; } = [];

        /// <summary>
        /// The point in time of the config, described by <see cref="kConfigTimeDescription"/>.
        /// </summary>
        [JsonPropertyName("config-time")]
        public string? ConfigTime { get; set; }

        /// <summary>
        /// Checks every key of the request and returns all errors found, keyed by the request key.
        /// </summary>
        /// <returns>The validation errors; empty if the request is valid.</returns>
        public Dictionary<string, string[]> Validate()
        {
            Dictionary<string, string[]> errors = [];
            if (ManagementIds == null || ManagementIds.Length != kManagementIdCount || ManagementIds.Any(id => id <= 0))
            {
                errors["mgm-ids"] = [kManagementIdsDescription];
            }
            if (ConfigTime?.Length > kMaxConfigTimeLength)
            {
                errors["config-time"] = [kConfigTimeDescription];
            }
            return errors;
        }
    }
}
