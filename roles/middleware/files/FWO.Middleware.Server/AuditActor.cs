using System.Security.Claims;

namespace FWO.Middleware.Server
{
    /// <summary>
    /// The user who triggered an audited change, as named in the audit log: login name and distinguished name.
    /// </summary>
    /// <param name="Name">Login name of the user, empty if unknown.</param>
    /// <param name="Dn">Distinguished name of the user, empty if unknown.</param>
    public sealed record AuditActor(string Name, string Dn)
    {
        /// <summary>JWT claim holding the login name (written for <see cref="ClaimTypes.Name"/>).</summary>
        public const string kNameClaim = "unique_name";

        /// <summary>JWT claim holding the distinguished name of the user.</summary>
        public const string kDnClaim = "x-hasura-uuid";

        /// <summary>No known user; the audit log entry then names no user.</summary>
        public static readonly AuditActor None = new("", "");

        /// <summary>
        /// Reads the calling user from the claims of the request's JWT.
        /// </summary>
        /// <param name="caller">Claims of the request, null outside of a request.</param>
        /// <returns>The calling user, or <see cref="None"/> if there are no claims.</returns>
        public static AuditActor FromClaims(ClaimsPrincipal? caller)
        {
            if (caller == null)
            {
                return None;
            }
            string name = caller.FindFirstValue(kNameClaim) ?? caller.Identity?.Name ?? "";
            string dn = caller.FindFirstValue(kDnClaim) ?? "";
            return new AuditActor(name, dn);
        }
    }
}
