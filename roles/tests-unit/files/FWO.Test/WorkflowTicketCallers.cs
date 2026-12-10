using FWO.Basics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

namespace FWO.Test;

/// <summary>
/// Builds the authenticated callers of the workflow ticket controller for its tests.
/// </summary>
internal static class WorkflowTicketCallers
{
    internal const int kAdminId = 1;

    /// <summary>
    /// Returns a controller context for an admin, who may read every ticket.
    /// </summary>
    internal static ControllerContext Admin()
    {
        return Caller(kAdminId, Roles.Admin);
    }

    /// <summary>
    /// Returns a controller context for a caller with the given user id claim and roles.
    /// </summary>
    /// <param name="userId">Value of the x-hasura-user-id claim; null leaves the claim out.</param>
    /// <param name="roles">Roles of the caller.</param>
    internal static ControllerContext Caller(int? userId, params string[] roles)
    {
        List<Claim> claims = [];
        if (userId != null)
        {
            claims.Add(new Claim("x-hasura-user-id", userId.Value.ToString()));
        }
        claims.AddRange(roles.Select(role => new Claim(ClaimTypes.Role, role)));
        return new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) }
        };
    }
}
