using FWO.Basics;
using FWO.Middleware.Server.Services;
using NUnit.Framework;
using System.Security.Claims;

namespace FWO.Test;

/// <summary>
/// Pins how the caller of the workflow ticket endpoints is taken from the JWT, and that missing claims leave the
/// caller restricted.
/// </summary>
[TestFixture]
internal class WorkflowTicketCallerTest
{
    [Test]
    public void FromPrincipal_TakesIdNameDnRolesAndVisibilityGroupsFromTheClaims()
    {
        ClaimsPrincipal principal = WorkflowTicketCallers.Principal(5, [3, 7], Roles.Requester, Roles.Auditor);
        ClaimsIdentity identity = (ClaimsIdentity)principal.Identity!;
        identity.AddClaim(new Claim(JwtClaimTypes.kName, "alice"));
        identity.AddClaim(new Claim(JwtClaimTypes.kUserDn, "uid=alice,dc=fworch,dc=internal"));

        List<int> expectedVisibilityGroupIds = [3, 7];

        WorkflowTicketCaller caller = WorkflowTicketCaller.FromPrincipal(principal);

        Assert.Multiple(() =>
        {
            Assert.That(caller.Id, Is.EqualTo(5));
            Assert.That(caller.Name, Is.EqualTo("alice"));
            Assert.That(caller.Dn, Is.EqualTo("uid=alice,dc=fworch,dc=internal"));
            Assert.That(caller.IsAdmin, Is.False);
            Assert.That(caller.IsAuditor, Is.True);
            Assert.That(caller.ReadsAllTickets, Is.True);
            Assert.That(caller.WorkflowVisibilityGroupIds, Is.EquivalentTo(expectedVisibilityGroupIds));
            Assert.That(caller.ActualRequester, Is.EqualTo("uid=alice,dc=fworch,dc=internal"));
        });
    }

    [Test]
    public void FromPrincipal_LeavesACallerWithoutClaimsRestricted()
    {
        WorkflowTicketCaller caller = WorkflowTicketCaller.FromPrincipal(new ClaimsPrincipal(new ClaimsIdentity()));

        Assert.Multiple(() =>
        {
            Assert.That(caller.Id, Is.Zero);
            Assert.That(caller.Name, Is.Empty);
            Assert.That(caller.Dn, Is.Empty);
            Assert.That(caller.IsAdmin, Is.False);
            Assert.That(caller.ReadsAllTickets, Is.False);
            Assert.That(caller.WorkflowVisibilityGroupIds, Is.Empty);
        });
    }

    [Test]
    public void FromPrincipal_RecognizesTheAdmin()
    {
        WorkflowTicketCaller caller = WorkflowTicketCaller.FromPrincipal(WorkflowTicketCallers.Principal(1, [], Roles.Admin));

        Assert.Multiple(() =>
        {
            Assert.That(caller.IsAdmin, Is.True);
            Assert.That(caller.ReadsAllTickets, Is.True);
        });
    }

    [TestCase("bob", "", "bob")]
    [TestCase("bob", " ", "bob")]
    [TestCase("bob", "uid=bob", "uid=bob")]
    [TestCase("", "", "")]
    public void ActualRequester_IsTheDnElseTheLoginName(string name, string dn, string expected)
    {
        Assert.That(new WorkflowTicketCaller { Name = name, Dn = dn }.ActualRequester, Is.EqualTo(expected));
    }
}
