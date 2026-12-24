namespace FWO.Data.RulePositioning
{
    /// <summary>
    /// Values of the rule positioning status of an implementation task (column rule_positioning_status).
    /// </summary>
    public static class RulePositioningTaskStatus
    {
        /// <summary>
        /// A calculation was started and has not ended yet, or the middleware stopped during it. Without a positioning time
        /// the task waits for its first attempt, as its gateway or management was changed (database trigger in
        /// idempotent/fworch-rule-positioning.sql).
        /// </summary>
        public const string kPending = "pending";

        /// <summary>The calculated position is stored.</summary>
        public const string kStored = "stored";

        /// <summary>The calculation ended with a definite failure; the category is stored with it.</summary>
        public const string kFailed = "failed";

        /// <summary>The calculation did not end within its time limit; it is retried.</summary>
        public const string kTimedOut = "timed_out";

        /// <summary>Attempts after which a timed out calculation is no longer retried.</summary>
        public const int kMaxAttempts = 5;
    }
}
