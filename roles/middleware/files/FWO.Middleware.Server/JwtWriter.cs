using FWO.Basics;
using FWO.Data;
using FWO.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;

namespace FWO.Middleware.Server
{
    /// <summary>
    /// Class for jwt creation
    /// </summary>
    public class JwtWriter
    {
        private readonly RsaSecurityKey jwtPrivateKey;

        /// <summary>
        /// Constructor needing the private key
        /// </summary>
        public JwtWriter(RsaSecurityKey jwtPrivateKey)
        {
            this.jwtPrivateKey = jwtPrivateKey;
            JsonWebTokenHandler.DefaultInboundClaimTypeMap.Clear();
        }

        /// <summary>
		/// create jwt for the given user
		/// </summary>
		/// <returns>generated token</returns>
        public string CreateJWT(UiUser? user, TimeSpan lifetime)
        {
            if (user != null)
                Log.WriteDebug("Jwt generation", $"Generating JWT for user {user.Name} ...");
            else
                Log.WriteDebug("Jwt generation", "Generating empty JWT (startup)");

            JwtSecurityTokenHandler tokenHandler = new();

            ClaimsIdentity subject = user != null
                ? SetClaims(user)
                : SetClaims(new UiUser() { Name = "", Password = "", Dn = Roles.Anonymous, Roles = [Roles.Anonymous] });

            // Create JWToken
            JwtSecurityToken token = tokenHandler.CreateJwtSecurityToken
            (
                issuer: FWO.Basics.JwtConstants.Issuer,
                audience: FWO.Basics.JwtConstants.Audience,
                subject: subject,
                notBefore: DateTime.UtcNow.AddMinutes(-1), // we currently allow for some deviation in timing of the systems
                issuedAt: DateTime.UtcNow.AddMinutes(-1),
                expires: DateTime.UtcNow.Add(lifetime),
                signingCredentials: new SigningCredentials(jwtPrivateKey, SecurityAlgorithms.RsaSha256)
            );

            string GeneratedToken = tokenHandler.WriteToken(token);
            if (user != null)
                Log.WriteDebug("Jwt generation", $"Generated JWT for user {user.Name}. Valid until: {token.ValidTo.ToLocalTime():yyyy-MM-dd'T'HH:mm:sszzz)}.");
            else
                Log.WriteDebug("Jwt generation", $"Generated anonymous JWT. Valid until: {token.ValidTo.ToLocalTime():yyyy-MM-dd'T'HH:mm:sszzz)}.");
            return GeneratedToken;
        }

        /// <summary>
        /// Jwt creator function used within middlewareserver that does not need: user, getClaims
        /// necessary because this JWT needs to be used within getClaims
        /// </summary>
        /// <returns>JWT for middleware-server role.</returns>
        public string CreateJWTMiddlewareServer(TimeSpan lifetime)
        {
            return CreateJWTInternal(Roles.MiddlewareServer, lifetime);
        }

        /// <summary>
        /// Jwt creator function used within middlewareserver that does not need: user, getClaims
        /// necessary because this JWT needs to be used within getClaims
        /// </summary>
        /// <returns>JWT for reporter-viewall role.</returns>
        public string CreateJWTReporterViewall(TimeSpan lifetime)
        {
            return CreateJWTInternal(Roles.ReporterViewAll, lifetime);
        }

        private string CreateJWTInternal(string role, TimeSpan lifetime)
        {
            JwtSecurityTokenHandler tokenHandler = new();
            ClaimsIdentity subject = new();
            subject.AddClaim(new Claim("unique_name", role));
            subject.AddClaim(CreateJwtIdClaim());
            subject.AddClaim(new Claim("x-hasura-allowed-roles", JsonSerializer.Serialize(new string[] { role }), System.IdentityModel.Tokens.Jwt.JsonClaimValueTypes.JsonArray));
            subject.AddClaim(new Claim("x-hasura-default-role", role));

            JwtSecurityToken token = tokenHandler.CreateJwtSecurityToken
            (
                issuer: FWO.Basics.JwtConstants.Issuer,
                audience: FWO.Basics.JwtConstants.Audience,
                subject: subject,
                notBefore: DateTime.UtcNow.AddMinutes(-1), // we currently allow for some deviation in timing of the systems
                issuedAt: DateTime.UtcNow.AddMinutes(-1),
                expires: DateTime.UtcNow.Add(lifetime),
                signingCredentials: new SigningCredentials(jwtPrivateKey, SecurityAlgorithms.RsaSha256)
            );
            string GeneratedToken = tokenHandler.WriteToken(token);
            Log.WriteDebug("Jwt generation", $"Generated internal JWT for role {role}. Valid until: {token.ValidTo.ToLocalTime():yyyy-MM-dd'T'HH:mm:sszzz)}.");
            return GeneratedToken;
        }

        private static ClaimsIdentity SetClaims(UiUser user)
        {
            ClaimsIdentity claimsIdentity = new();
            claimsIdentity.AddClaim(new Claim(ClaimTypes.Name, user.Name));
            claimsIdentity.AddClaim(CreateJwtIdClaim());
            claimsIdentity.AddClaim(new Claim("x-hasura-user-id", user.DbId.ToString()));
            if (user.Dn != null && user.Dn.Length > 0)
                claimsIdentity.AddClaim(new Claim("x-hasura-uuid", user.Dn));   // UUID used for access to reports via API

            int[] visibleManagementIds = user.Tenant?.VisibleManagementIds ?? [];
            int[] visibleGatewayIds = user.Tenant?.VisibleGatewayIds ?? [];

            // Hasura role permissions reference these session variables. Always provide them,
            // even when tenant resolution fails, to avoid runtime "missing session variable" errors.
            // An unresolved tenant gets an id no tenant has, so tenant-scoped permissions match nothing.
            claimsIdentity.AddClaim(new Claim("x-hasura-tenant-id", (user.Tenant?.Id ?? GlobalConst.kUnresolvedTenantId).ToString()));
            claimsIdentity.AddClaim(new Claim("x-hasura-visible-managements", ToHasuraIdSet(visibleManagementIds)));
            claimsIdentity.AddClaim(new Claim("x-hasura-visible-devices", ToHasuraIdSet(visibleGatewayIds)));
            // NB: the user's ldap group dns are deliberately NOT added as a claim. The list grows with the
            // number of group memberships and pushed the "Authorization: Bearer ..." header past the web
            // server's per-header limit (apache LimitRequestFieldSize, 8190 bytes by default), which made
            // login fail with "400 Bad Request" for users with many groups. Group memberships are resolved
            // on demand instead, see WorkflowController.ResolveCallerGroups.
            claimsIdentity.AddClaim(new Claim("x-hasura-editable-owners", $"{{ {string.Join(",", user.Ownerships)} }}"));
            claimsIdentity.AddClaim(new Claim("x-hasura-recertifiable-owners", $"{{ {string.Join(",", user.RecertOwnerships)} }}"));
            claimsIdentity.AddClaim(new Claim("x-hasura-generic-recert-responsibles", ToHasuraIdSet(user.GenericRecertResponsibleIds)));
            claimsIdentity.AddClaim(new Claim("x-hasura-workflow-visibility-groups", ToHasuraIdSet(user.WorkflowVisibilityGroupIds)));
            AddRoleClaims(claimsIdentity, user);
            return claimsIdentity;
        }

        private static string ToHasuraIdSet(IEnumerable<int> ids)
        {
            int[] idList = ids.ToArray();
            return idList.Length > 0 ? $"{{{string.Join(",", idList)}}}" : "{}";
        }

        private static void AddRoleClaims(ClaimsIdentity claimsIdentity, UiUser user)
        {
            // we need to create an extra list because hasura only accepts an array of roles even if there is only one
            List<string> hasuraRolesList = [];
            foreach (string role in user.Roles)
            {
                claimsIdentity.AddClaim(new Claim(ClaimTypes.Role, role)); // Frontend Roles
                hasuraRolesList.Add(role); // Hasura Roles
            }
            // add hasura roles claim as array
            claimsIdentity.AddClaim(new Claim("x-hasura-allowed-roles", JsonSerializer.Serialize(hasuraRolesList.ToArray()), System.IdentityModel.Tokens.Jwt.JsonClaimValueTypes.JsonArray)); // Convert Hasura Roles to Array
            claimsIdentity.AddClaim(new Claim("x-hasura-default-role", GetDefaultRole(user, hasuraRolesList)));
        }

        private static string GetDefaultRole(UiUser user, List<string> hasuraRolesList)
        {
            string defaultRole = "";
            if (user.Roles.Count > 0)
            {
                if (hasuraRolesList.Contains(Roles.Admin))
                    defaultRole = Roles.Admin;
                else if (hasuraRolesList.Contains(Roles.Auditor))
                    defaultRole = Roles.Auditor;
                else if (hasuraRolesList.Contains(Roles.ReporterViewAll))
                    defaultRole = Roles.ReporterViewAll;
                else if (hasuraRolesList.Contains(Roles.Reporter))
                    defaultRole = Roles.Reporter;
                else if (hasuraRolesList.Contains(Roles.Recertifier))
                    defaultRole = Roles.Recertifier;
                else if (hasuraRolesList.Contains(Roles.Modeller))
                    defaultRole = Roles.Modeller;
                else
                    defaultRole = user.Roles[0]; // pick first role at random (todo: might need to be changed)
            }
            else
            {
                Log.WriteError("User roles", $"User {user.Name} does not have any assigned roles.");
            }
            return defaultRole;
        }

        private static Claim CreateJwtIdClaim()
        {
            return new Claim("jti", Guid.NewGuid().ToString());
        }

        /// <summary>
        /// Generates a cryptographically secure refresh token
        /// </summary>
        public static string GenerateRefreshToken()
        {
            return Convert.ToBase64String(RandomNumberGenerator.GetBytes(64));
        }
    }
}
