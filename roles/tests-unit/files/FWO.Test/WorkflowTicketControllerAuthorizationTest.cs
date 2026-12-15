using FWO.Basics;
using FWO.Middleware.Server;
using FWO.Middleware.Server.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using NUnit.Framework;
using System.Reflection;

namespace FWO.Test;

/// <summary>
/// Pins the roles each workflow ticket endpoint accepts, so that a change to them is deliberate.
/// </summary>
[TestFixture]
internal class WorkflowTicketControllerAuthorizationTest
{
    [Test]
    public void Controller_RequiresAnAuthenticatedUser()
    {
        AuthorizeAttribute? authorize = typeof(WorkflowTicketController).GetCustomAttribute<AuthorizeAttribute>();

        Assert.Multiple(() =>
        {
            Assert.That(authorize, Is.Not.Null);
            Assert.That(authorize!.Roles, Is.Null);
            Assert.That(typeof(WorkflowTicketController).GetCustomAttribute<AllowAnonymousAttribute>(), Is.Null);
        });
    }

    [Test]
    public void CreateTicket_AllowsAdminAndRequester()
    {
        Assert.That(GetRoles(nameof(WorkflowTicketController.CreateTicket)), Is.EqualTo($"{Roles.Admin}, {Roles.Requester}"));
    }

    [TestCase(nameof(WorkflowTicketController.GetTicketStatus))]
    [TestCase(nameof(WorkflowTicketController.GetTicket))]
    public void ReadEndpoints_AllowAdminAuditorAndRequester(string methodName)
    {
        Assert.That(GetRoles(methodName), Is.EqualTo($"{Roles.Admin}, {Roles.Auditor}, {Roles.Requester}"));
    }

    [TestCase(nameof(WorkflowTicketController.CreateTicket))]
    [TestCase(nameof(WorkflowTicketController.GetTicketStatus))]
    [TestCase(nameof(WorkflowTicketController.GetTicket))]
    public void Endpoints_DoNotAllowOtherWorkflowRoles(string methodName)
    {
        List<string> allowedRoles = [.. GetRoles(methodName).Split(',', StringSplitOptions.TrimEntries)];

        Assert.Multiple(() =>
        {
            Assert.That(allowedRoles, Does.Not.Contain(Roles.Approver));
            Assert.That(allowedRoles, Does.Not.Contain(Roles.Planner));
            Assert.That(allowedRoles, Does.Not.Contain(Roles.Implementer));
            Assert.That(allowedRoles, Does.Not.Contain(Roles.Reviewer));
            Assert.That(allowedRoles, Does.Not.Contain(Roles.Modeller));
            Assert.That(allowedRoles, Does.Not.Contain(Roles.Recertifier));
        });
    }

    [Test]
    public void CreateTicket_KeepsTheExpensiveRateLimitAndBodyLimit()
    {
        MethodInfo method = typeof(WorkflowTicketController).GetMethod(nameof(WorkflowTicketController.CreateTicket))!;

        Assert.Multiple(() =>
        {
            Assert.That(method.GetCustomAttribute<EnableRateLimitingAttribute>()?.PolicyName, Is.EqualTo(ApiRateLimiting.kExpensivePolicy));
            Assert.That(method.GetCustomAttribute<RequestSizeLimitAttribute>(), Is.Not.Null);
        });
    }

    private static string GetRoles(string methodName)
    {
        MethodInfo method = typeof(WorkflowTicketController).GetMethod(methodName)!;
        AuthorizeAttribute? authorize = method.GetCustomAttribute<AuthorizeAttribute>();

        Assert.That(authorize, Is.Not.Null, $"Expected [Authorize] on WorkflowTicketController.{methodName}.");
        return authorize!.Roles ?? "";
    }
}
