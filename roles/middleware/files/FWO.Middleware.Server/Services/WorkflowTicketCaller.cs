using FWO.Basics;
using FWO.Middleware.Server.Controllers;
using System.Security.Claims;

namespace FWO.Middleware.Server.Services;

/// <summary>
/// The authenticated caller of a workflow ticket endpoint, as taken from the JWT. The defaults describe the most
/// restricted caller: not an admin, and allowed to read only the tickets they requested themselves.
/// </summary>
public sealed class WorkflowTicketCaller
{
    private const string kUserIdClaim = "x-hasura-user-id";
    private const string kVisibilityGroupsClaim = "x-hasura-workflow-visibility-groups";

    /// <summary>
    /// Database id of the caller, 0 if the JWT carries none.
    /// </summary>
    public int Id { get; init; }

    /// <summary>
    /// Login name of the caller, recorded as changer in the change history; empty for internal callers.
    /// </summary>
    public string Name { get; init; } = "";

    /// <summary>
    /// Distinguished name of the caller; empty if the JWT carries none.
    /// </summary>
    public string Dn { get; init; } = "";

    /// <summary>
    /// Whether the caller is an admin. Only an admin gets the admin-only settings of ticket creation: the
    /// configured initial state in any phase and access requests while they are not an available task type.
    /// </summary>
    public bool IsAdmin { get; init; }

    /// <summary>
    /// Whether the caller is an auditor, who reads every ticket like an admin.
    /// </summary>
    public bool IsAuditor { get; init; }

    /// <summary>
    /// Workflow visibility groups of the caller, which decide what a caller restricted to their own tickets sees of them.
    /// </summary>
    public List<int> WorkflowVisibilityGroupIds { get; init; } = [];

    /// <summary>
    /// Whether the caller reads every ticket in full; otherwise only the visible parts of the tickets they requested.
    /// </summary>
    public bool ReadsAllTickets => IsAdmin || IsAuditor;

    /// <summary>
    /// The caller as stored as actual requester of a created ticket: the Dn, else the login name.
    /// </summary>
    public string ActualRequester => string.IsNullOrWhiteSpace(Dn) ? Name : Dn;

    /// <summary>
    /// Builds the caller from the claims of the validated JWT.
    /// </summary>
    /// <param name="user">The authenticated user of the request.</param>
    /// <returns>The caller; a claim that is missing leaves the matching property at its restricted default.</returns>
    public static WorkflowTicketCaller FromPrincipal(ClaimsPrincipal user)
    {
        return new WorkflowTicketCaller
        {
            Id = JwtClaimParser.ExtractIntClaimValues(user.Claims, kUserIdClaim).FirstOrDefault(),
            Name = user.FindFirstValue(JwtClaimTypes.kName) ?? "",
            Dn = user.FindFirstValue(JwtClaimTypes.kUserDn) ?? "",
            IsAdmin = user.IsInRole(Roles.Admin),
            IsAuditor = user.IsInRole(Roles.Auditor),
            WorkflowVisibilityGroupIds = [.. WorkflowController.GetClaimIds(user, kVisibilityGroupsClaim)]
        };
    }
}
