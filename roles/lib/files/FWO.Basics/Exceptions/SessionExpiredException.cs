using System.Security.Authentication;

namespace FWO.Basics.Exceptions
{
    /// <summary>
    /// Raised when a session has reached its maximum lifetime counted from its login, so that its tokens must not be
    /// refreshed any more and the user has to log in again.
    /// </summary>
    public class SessionExpiredException : AuthenticationException
    {
        /// <summary>
        /// Creates the exception with the given message.
        /// </summary>
        /// <param name="message">Description of the reason.</param>
        public SessionExpiredException(string message) : base(message) { }
    }
}
