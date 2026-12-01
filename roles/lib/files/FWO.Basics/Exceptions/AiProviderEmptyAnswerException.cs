namespace FWO.Basics.Exceptions
{
    /// <summary>
    /// The AI provider answered a streamed request successfully but sent no data the SDK could read, e.g. because an API
    /// gateway in front of the model answered with a page or a JSON document of its own instead of server-sent events.
    /// The SDKs end such a stream without error, so without this exception the run would end without an answer and
    /// without a trace in the log. The message names provider and model, never credentials.
    /// </summary>
    public class AiProviderEmptyAnswerException : Exception
    {
        /// <summary>
        /// Creates the exception.
        /// </summary>
        /// <param name="message">Message naming provider and model, without credentials</param>
        public AiProviderEmptyAnswerException(string message) : base(message)
        {
        }
    }
}
