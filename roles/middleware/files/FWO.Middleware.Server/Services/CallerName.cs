using System.Security.Claims;
using FWO.Basics;

namespace FWO.Middleware.Server.Services;

/// <summary>The name of the calling user, for audit log entries and change descriptions.</summary>
public static class CallerName
{
    private const string kUnknownCaller = "unknown user";

    /// <summary>
    /// The name of the caller: the <c>unique_name</c> claim of the token (the middleware does not map it onto the name
    /// claim type), else the name of the identity, else <c>unknown user</c>.
    /// </summary>
    /// <param name="user">The calling user.</param>
    public static string Of(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        string? name = user.FindFirstValue(JwtClaimTypes.kName) ?? user.Identity?.Name;
        return string.IsNullOrWhiteSpace(name) ? kUnknownCaller : name;
    }
}
