using System.Reflection;
using FWO.Basics;
using FWO.Data.Middleware;
using FWO.Data.Workflow;
using FWO.Middleware.Server;
using FWO.Middleware.Server.Controllers;
using FWO.Middleware.Server.Requests;
using FWO.Middleware.Server.Responses;
using FWO.Middleware.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using NUnit.Framework;

namespace FWO.Test;

/// <summary>
/// Tests the contract of the endpoint that checks or generates time object names: roles, rate limiting, validation and
/// the messages for names that may not be used.
/// </summary>
[TestFixture]
[Parallelizable]
internal class TimeObjectNameEndpointTest
{
    [Test]
    public void Endpoint_IsOpenToTheWorkflowRolesThatEnterNamesAndToTheModellerAndRateLimited()
    {
        MethodInfo endpoint = typeof(WorkflowTicketController).GetMethod(nameof(WorkflowTicketController.CheckOrGenerateTimeObjectName))!;
        List<string> roles = [.. endpoint.GetCustomAttribute<AuthorizeAttribute>()!.Roles!
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)];

        Assert.Multiple(() =>
        {
            Assert.That(roles, Is.EquivalentTo((List<string>)[Roles.Admin, Roles.Requester, Roles.Approver, Roles.Planner, Roles.Modeller]));
            Assert.That(roles, Has.No.Member(Roles.MiddlewareServer));
            Assert.That(endpoint.GetCustomAttribute<HttpPostAttribute>()!.Template, Is.EqualTo("timeObjectName"));
            Assert.That(endpoint.GetCustomAttribute<EnableRateLimitingAttribute>()!.PolicyName, Is.EqualTo(ApiRateLimiting.kExpensivePolicy));
            Assert.That(endpoint.GetCustomAttribute<RequestSizeLimitAttribute>(), Is.Not.Null);
        });
    }

    [Test]
    public void Validate_AcceptsTheDefaults()
    {
        Assert.That(TimeObjectNameParametersValidator.Validate(new TimeObjectNameParameters()).Errors, Is.Empty);
    }

    [Test]
    public void Validate_ReturnsAllErrorsTogether()
    {
        List<TimeObjectNameEntry> reservedNames = [.. Enumerable.Range(0, TimeObjectNameParameters.kMaxReservedNames + 1)
            .Select(index => new TimeObjectNameEntry { Name = $"name{index}" })];
        reservedNames[1].Name = " ";
        reservedNames[2].Name = new string('x', TimeObjectNameParameters.kMaxInputNameLength + 1);
        TimeObjectNameParameters parameters = new()
        {
            Name = new string('x', TimeObjectNameParameters.kMaxInputNameLength + 1),
            StartTime = new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc),
            EndTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            Origin = (TimeObjectOrigin)99,
            TicketId = 0,
            ModellingTimeObjectId = -1,
            ReservedNames = reservedNames,
            Options = null!
        };

        RequestValidationErrorResponse result = TimeObjectNameParametersValidator.Validate(parameters);

        Assert.That(result.Errors.Select(error => error.Path), Is.EquivalentTo((List<string>)
        [
            "name", "endTime", "origin", "ticketId", "modellingTimeObjectId", "reservedNames",
            "reservedNames[1].name", "reservedNames[2].name", "options"
        ]));
    }

    [Test]
    public void Validate_RefusesMissingBodyAndReservedNameList()
    {
        Assert.Multiple(() =>
        {
            Assert.That(TimeObjectNameParametersValidator.Validate(null).Errors.Single().Path, Is.Empty);
            Assert.That(TimeObjectNameParametersValidator.Validate(new TimeObjectNameParameters { ReservedNames = null! }).Errors.Single().Path,
                Is.EqualTo("reservedNames"));
        });
    }

    [Test]
    public async Task Controller_ReturnsTheValidationErrorsBeforeCheckingTheName()
    {
        WorkflowTicketController controller = new(null!);

        ActionResult<TimeObjectNameResult> result = await controller.CheckOrGenerateTimeObjectName(new TimeObjectNameParameters { TicketId = -5 });

        RequestValidationErrorResponse errors = (RequestValidationErrorResponse)((BadRequestObjectResult)result.Result!).Value!;
        Assert.That(errors.Errors.Single().Path, Is.EqualTo("ticketId"));
    }

    [Test]
    public async Task Controller_AnswersAnUnexpectedErrorWithoutDetails()
    {
        WorkflowTicketController controller = new(null!);

        ActionResult<TimeObjectNameResult> result = await controller.CheckOrGenerateTimeObjectName(new TimeObjectNameParameters());

        ObjectResult answer = (ObjectResult)result.Result!;
        Assert.Multiple(() =>
        {
            Assert.That(answer.StatusCode, Is.EqualTo(500));
            Assert.That(answer.Value, Is.EqualTo("Internal server error"));
        });
    }

    [Test]
    public void ErrorMessage_NamesTheReason()
    {
        Assert.Multiple(() =>
        {
            Assert.That(WorkflowTicketTimeObjectNames.ErrorMessage("timeObjects[0].name",
                new TimeObjectNameResult { Name = "ProjektQ1Ende", Status = TimeObjectNameStatus.TooLong }), Does.Contain("13 characters"));
            Assert.That(WorkflowTicketTimeObjectNames.ErrorMessage("timeObjects[0].name",
                new TimeObjectNameResult { Name = "Q1Ende", Status = TimeObjectNameStatus.TakenWithOtherPeriod }),
                Does.Contain("'Q1Ende' is already taken"));
            Assert.That(WorkflowTicketTimeObjectNames.ErrorMessage("timeObjects[0].name",
                new TimeObjectNameResult { Status = TimeObjectNameStatus.NoFreeName }), Does.Contain("give a name"));
            Assert.That(WorkflowTicketTimeObjectNames.ErrorMessage("timeObjects[0].name",
                new TimeObjectNameResult { Status = TimeObjectNameStatus.InvalidPeriod }), Does.Contain("starts after it ends"));
        });
    }

    /// <summary>The caller may not be allowed to see the time object that has a taken name.</summary>
    [Test]
    public void TakenName_IsAnsweredWithoutTheTimeObjectThatHasIt()
    {
        TimeObjectNameResult result = new()
        {
            Name = "Q1Ende",
            Status = TimeObjectNameStatus.TakenWithOtherPeriod,
            Conflict = new TimeObjectNameEntry { Name = "Q1Ende", EndTime = new DateTime(2027, 3, 31, 21, 59, 0, DateTimeKind.Utc) }
        };
        List<string> answers =
        [
            System.Text.Json.JsonSerializer.Serialize(result),
            Newtonsoft.Json.JsonConvert.SerializeObject(result),
            WorkflowTicketTimeObjectNames.ErrorMessage("timeObjects[0].name", result)
        ];

        Assert.Multiple(() =>
        {
            Assert.That(answers, Has.All.Contains("Q1Ende"));
            Assert.That(answers, Has.None.Contains("conflict").IgnoreCase);
            Assert.That(answers, Has.None.Contains("2027"));
        });
    }
}
