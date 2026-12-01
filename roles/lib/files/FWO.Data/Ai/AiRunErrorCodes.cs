namespace FWO.Data.Ai
{
    /// <summary>
    /// Error codes the AI harness (FWO.Ai.Harness) sends in the AG-UI RUN_ERROR of a run that failed for a reason the
    /// client can explain to its user. Any other failed run carries the code of the AG-UI server of the SDK. The message of
    /// the RUN_ERROR never holds details of the failure, which only the log of the harness names.
    /// </summary>
    public static class AiRunErrorCodes
    {
        /// <summary>
        /// The AI provider answered a streamed request of the run without a usable answer: with an error object, e.g. of an
        /// API gateway in front of the model, or without any content.
        /// </summary>
        public const string kProviderAnswerInvalid = "ProviderAnswerInvalid";
    }
}
