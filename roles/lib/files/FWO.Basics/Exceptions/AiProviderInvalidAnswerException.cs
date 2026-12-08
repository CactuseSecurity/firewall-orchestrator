namespace FWO.Basics.Exceptions
{
    /// <summary>
    /// The AI provider answered a streamed request successfully but without a usable answer: it sent an error object
    /// instead of the answer, e.g. an API gateway in front of the model refusing an option of the request, or it sent no
    /// content at all, e.g. a page or a JSON document of the gateway instead of server-sent events. The SDKs end such a
    /// stream without error, so without this exception the run would end without an answer and without a trace in the
    /// log. The message names provider and model, and the error text of the provider if it sent one, never credentials.
    /// </summary>
    public class AiProviderInvalidAnswerException : Exception
    {
        /// <summary>
        /// Creates the exception.
        /// </summary>
        /// <param name="message">Message naming provider and model, without credentials</param>
        public AiProviderInvalidAnswerException(string message) : base(message)
        {
        }
    }
}
