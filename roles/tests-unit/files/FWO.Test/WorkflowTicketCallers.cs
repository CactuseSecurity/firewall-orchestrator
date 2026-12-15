using FWO.Basics;
using FWO.Middleware.Server.Services;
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
        return new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = Principal(userId, [], roles) }
        };
    }

    /// <summary>
    /// Returns an authenticated user with the given user id claim, workflow visibility groups and roles.
    /// </summary>
    /// <param name="userId">Value of the x-hasura-user-id claim; null leaves the claim out.</param>
    /// <param name="visibilityGroupIds">Ids for the x-hasura-workflow-visibility-groups claim; empty leaves the claim out.</param>
    /// <param name="roles">Roles of the caller.</param>
    internal static ClaimsPrincipal Principal(int? userId, List<int> visibilityGroupIds, params string[] roles)
    {
        List<Claim> claims = [];
        if (userId != null)
        {
            claims.Add(new Claim("x-hasura-user-id", userId.Value.ToString()));
        }
        if (visibilityGroupIds.Count > 0)
        {
            claims.Add(new Claim("x-hasura-workflow-visibility-groups", $"{{{string.Join(",", visibilityGroupIds)}}}"));
        }
        claims.AddRange(roles.Select(role => new Claim(ClaimTypes.Role, role)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
    }

    /// <summary>
    /// Returns an admin as service caller, who gets every ticket and the admin-only settings of ticket creation.
    /// </summary>
    /// <param name="userId">Database id of the admin.</param>
    /// <param name="name">Login name; empty for an internal caller that names no user.</param>
    /// <param name="dn">Distinguished name.</param>
    internal static WorkflowTicketCaller AdminCaller(int userId = kAdminId, string name = "", string dn = "")
    {
        return new WorkflowTicketCaller { Id = userId, Name = name, Dn = dn, IsAdmin = true };
    }

    /// <summary>
    /// Returns a requester as service caller, restricted to their own tickets.
    /// </summary>
    /// <param name="userId">Database id of the requester.</param>
    /// <param name="visibilityGroupIds">Workflow visibility groups of the requester.</param>
    internal static WorkflowTicketCaller RequesterCaller(int userId, params int[] visibilityGroupIds)
    {
        return new WorkflowTicketCaller { Id = userId, Name = "requester", Dn = "uid=requester", WorkflowVisibilityGroupIds = [.. visibilityGroupIds] };
    }
}
