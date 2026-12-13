using Newtonsoft.Json;
using System.Text.Json.Serialization;

namespace FWO.Data.Middleware
{
    public class RefreshTokenInfo
    {
        [JsonPropertyName("user_id"), JsonProperty("user_id")]
        public int UserId { get; set; }

        [JsonPropertyName("expires_at"), JsonProperty("expires_at")]
        public DateTime ExpiresAt { get; set; }

        [JsonPropertyName("revoked_at"), JsonProperty("revoked_at")]
        public DateTime? RevokedAt { get; set; }

        [JsonPropertyName("created_at"), JsonProperty("created_at")]
        public DateTime CreatedAt { get; set; }

        /// <summary>
        /// Login time of the session the token belongs to, kept by every rotation; null for tokens issued before it
        /// was recorded.
        /// </summary>
        [JsonPropertyName("session_started_at"), JsonProperty("session_started_at")]
        public DateTime? SessionStartedAt { get; set; }

        /// <summary>
        /// Time the token was consumed by a rotation; null if it was not (yet) rotated.
        /// </summary>
        [JsonPropertyName("rotated_at"), JsonProperty("rotated_at")]
        public DateTime? RotatedAt { get; set; }

        /// <summary>
        /// Start of the session of the token: its recorded login time, for older tokens their own creation time.
        /// </summary>
        public DateTime SessionStart => SessionStartedAt ?? CreatedAt;
    }
}
