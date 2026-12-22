namespace FWO.Data.Middleware
{
    /// <summary>
    /// Identifies an interface decommission notification and its optional replacement.
    /// </summary>
    public class InterfaceDecommissionNotificationParameters
    {
        /// <summary>Maximum length of the decommission reason.</summary>
        public const int kMaxReasonLength = 4000;

        /// <summary>Maximum size of a notification request body in bytes.</summary>
        public const long kMaxRequestBodyBytes = 64 * 1024;

        /// <summary>
        /// Database ID of the decommissioned modelling connection.
        /// </summary>
        public int ConnectionId { get; set; }

        /// <summary>
        /// Database ID of the proposed replacement connection, if any.
        /// </summary>
        public int? ReplacementConnectionId { get; set; }

        /// <summary>
        /// Reason supplied by the user for the decommission, required, at most <see cref="kMaxReasonLength"/> characters.
        /// </summary>
        public string Reason { get; set; } = "";
    }
}
