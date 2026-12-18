using Microsoft.AspNetCore.WebUtilities;
using System.Security.Cryptography;

namespace FWO.Ui.Services
{
    /// <summary>
    /// Binds the data a UI session keeps in the browser's session storage (such as the token pair) to the browser it
    /// was written by. Registered as scoped service, so one instance exists per circuit.
    /// </summary>
    /// <remarks>
    /// The secret is a random value in an HttpOnly cookie that page scripts cannot read. It is read while the page is
    /// requested (_Host.cshtml) and handed to the circuit as parameter of the root component, which the framework
    /// protects against the browser. The stored data is protected with a purpose that contains the secret, so a copy of
    /// it is useless in a browser without the cookie.
    /// </remarks>
    public sealed class UiSessionBinding
    {
        /// <summary>
        /// Name of the cookie that holds the secret.
        /// </summary>
        public const string kCookieName = "fwo_session_binding";

        private const int kSecretBytes = 32;
        private const int kEncodedSecretLength = 43; // base64url of 32 bytes without padding
        private const string kPurposePrefix = "FWO.Ui.SessionStorage.";

        /// <summary>
        /// The secret of this session; empty as long as it is not known.
        /// </summary>
        public string Value { get; private set; } = "";

        /// <summary>
        /// Data protection purpose for the session storage, or null as long as the secret is not known, in which case
        /// nothing must be read from or written to the session storage.
        /// </summary>
        public string? Purpose => Value == "" ? null : kPurposePrefix + Value;

        /// <summary>
        /// Stores the secret handed over by the page request; anything but a valid secret is taken as unknown.
        /// </summary>
        /// <param name="secret">The secret read from the cookie.</param>
        public void Set(string? secret)
        {
            Value = IsValidSecret(secret) ? secret! : "";
        }

        /// <summary>
        /// Returns the secret of the browser's binding cookie and creates the cookie if the request carries none or an
        /// invalid one.
        /// </summary>
        /// <param name="context">The page request.</param>
        /// <returns>The secret.</returns>
        public static string EnsureCookie(HttpContext context)
        {
            string? existing = context.Request.Cookies[kCookieName];
            if (IsValidSecret(existing))
            {
                return existing!;
            }
            string secret = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(kSecretBytes));
            context.Response.Cookies.Append(kCookieName, secret, new CookieOptions
            {
                HttpOnly = true,
                Secure = true,
                SameSite = SameSiteMode.Strict,
                Path = "/",
                IsEssential = true
            });
            return secret;
        }

        /// <summary>
        /// Tells whether a value has the format of a secret created by <see cref="EnsureCookie"/>.
        /// </summary>
        internal static bool IsValidSecret(string? value)
        {
            return value != null && value.Length == kEncodedSecretLength
                && value.All(character => char.IsAsciiLetterOrDigit(character) || character == '-' || character == '_');
        }
    }
}
