using System.Security.Authentication;

namespace FWO.Basics.Exceptions
{
    /// <summary>
    /// Raised when the directory entry of a user marks the account as disabled, locked by an administrator or expired,
    /// so that no session may be started or continued for it.
    /// </summary>
    public class AccountDisabledException : AuthenticationException
    {
        /// <summary>
        /// Creates the exception with the given message.
        /// </summary>
        /// <param name="message">Description of the account state.</param>
        public AccountDisabledException(string message) : base(message) { }
    }
}
