using FWO.Basics;
using FWO.Data.Middleware;
using FWO.Logging;
using FWO.Middleware.Server.Requests;
using FWO.Middleware.Server.Responses;
using FWO.Middleware.Server.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace FWO.Middleware.Server.Controllers;

/// <summary>
/// Provides workflow ticket endpoints.
/// </summary>
[Authorize]
[ApiController]
[Route("api/workflow")]
[AggregatedValidationErrors]
public class WorkflowTicketController : ControllerBase
{
    private readonly WorkflowTicketService workflowTicketService;

    /// <summary>
    /// Initializes a new instance of the <see cref="WorkflowTicketController"/> class.
    /// </summary>
    /// <param name="workflowTicketService">The workflow ticket service.</param>
    public WorkflowTicketController(WorkflowTicketService workflowTicketService)
    {
        this.workflowTicketService = workflowTicketService;
    }

    /// <summary>
    /// Creates a new workflow ticket. Each addressObjects entry must supply exactly one address
    /// representation: ipHost, ipNetwork, or a two-entry ipRange. Address text follows the shared
    /// FWO parser, and CIDRs are normalized to inclusive bounds.
    /// </summary>
    /// <remarks>
    /// The request is limited to the expensive-endpoint body limit. The endpoint returns <c>400</c> for oversized
    /// strings or collections and <c>413</c> when the serialized request body exceeds the body limit.
    /// Allowed roles: admin and requester. The requester of the new ticket is always the caller, taken from the JWT,
    /// and the caller is also stored as <c>actualRequester</c> in the additional info of the ticket, next to the
    /// free-text <c>requestorName</c> / <c>requestorId</c> of the request. A caller who is not admin gets a
    /// <c>400</c> while access requests are not an available task type, and gets the configured API initial state
    /// only if it lies in the phase a request starts in; otherwise the ticket starts in the start state of that phase.
    /// </remarks>
    [Authorize(Roles = $"{Roles.Admin}, {Roles.Requester}")]
    [HttpPost("createTicket")]
    [EnableRateLimiting(ApiRateLimiting.kExpensivePolicy)]
    [RequestSizeLimit(ApiRateLimiting.kMaxExpensiveRequestBodyBytes)]
    [ProducesResponseType(typeof(CreateTicketResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(RequestValidationErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<CreateTicketResponse>> CreateTicket([FromBody] CreateTicketRequest request)
    {
        RequestValidationErrorResponse validationErrors = CreateTicketRequestValidator.Validate(request);
        if (validationErrors.Errors.Count > 0)
        {
            return BadRequest(validationErrors);
        }

        try
        {
            CreateTicketResponse response = await workflowTicketService.CreateTicketAsync(request, WorkflowTicketCaller.FromPrincipal(User),
                aggregateValidationErrors: true);
            return Ok(response);
        }
        catch (CreateTicketValidationException validationException)
        {
            return BadRequest(validationException.Errors);
        }
        catch (ArgumentException argumentException)
        {
            return BadRequest(CreateTicketRequestValidator.BuildServiceError(argumentException.Message));
        }
        catch (Exception exception)
        {
            Log.WriteError("Create Ticket", "Error while creating workflow request.", exception);
            return StatusCode(StatusCodes.Status500InternalServerError, "Internal server error");
        }
    }

    /// <summary>
    /// Checks the name of a new time object, or generates one if no name is given. The name must fit Check Point (at most
    /// 11 characters, including the origin suffix) and must not be taken by a modelled time object or by a time object
    /// with another period on a firewall, in the Flow catalog (as far as a request can select it), in an open ticket or in
    /// an implemented ticket no import has read yet. A time object with the same period may share the name.
    /// </summary>
    /// <remarks>
    /// Allowed roles: admin, requester, approver, planner and modeller. The taken names are read with the rights of the
    /// middleware, so that the caller does not need read access to all of them; therefore only the name and its status are
    /// returned, and nothing about the time object that has a taken name. The endpoint returns <c>400</c> for invalid or
    /// oversized values and <c>413</c> when the serialized request body exceeds the body limit.
    /// </remarks>
    [Authorize(Roles = $"{Roles.Admin}, {Roles.Requester}, {Roles.Approver}, {Roles.Planner}, {Roles.Modeller}")]
    [HttpPost("timeObjectName")]
    [EnableRateLimiting(ApiRateLimiting.kExpensivePolicy)]
    [RequestSizeLimit(ApiRateLimiting.kMaxExpensiveRequestBodyBytes)]
    [ProducesResponseType(typeof(TimeObjectNameResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(RequestValidationErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status413PayloadTooLarge)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<TimeObjectNameResult>> CheckOrGenerateTimeObjectName([FromBody] TimeObjectNameParameters parameters)
    {
        RequestValidationErrorResponse validationErrors = TimeObjectNameParametersValidator.Validate(parameters);
        if (validationErrors.Errors.Count > 0)
        {
            return BadRequest(validationErrors);
        }
        try
        {
            return Ok(await workflowTicketService.CheckOrGenerateTimeObjectNameAsync(parameters));
        }
        catch (Exception exception)
        {
            Log.WriteError("Time Object Name", "Error while checking or generating a time object name.", exception);
            return StatusCode(StatusCodes.Status500InternalServerError, "Internal server error");
        }
    }

    /// <summary>
    /// Returns the status of an existing workflow ticket.
    /// </summary>
    /// <remarks>
    /// Allowed roles: admin, auditor and requester. A requester who is neither admin nor auditor only gets
    /// tickets they requested themselves, and with visibility based workflows only what the request UI shows them;
    /// any other ticket answers 404 like a ticketId that names no ticket.
    /// </remarks>
    [Authorize(Roles = $"{Roles.Admin}, {Roles.Auditor}, {Roles.Requester}")]
    [HttpPost("getTicketStatus")]
    [ProducesResponseType(typeof(GetTicketStatusResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<GetTicketStatusResponse>> GetTicketStatus([FromBody] GetTicketStatusRequest request)
    {
        if (request.TicketId <= 0)
        {
            return BadRequest("'ticketId' must be greater than 0.");
        }

        try
        {
            GetTicketStatusResponse? response = await workflowTicketService.GetTicketStatusAsync(request.TicketId, WorkflowTicketCaller.FromPrincipal(User));
            return response == null ? NotFound() : Ok(response);
        }
        catch (Exception exception)
        {
            Log.WriteError("Get Ticket Status", "Error while fetching workflow ticket status.", exception);
            return StatusCode(StatusCodes.Status500InternalServerError, "Internal server error");
        }
    }

    /// <summary>
    /// Returns an existing workflow ticket with all of its details: request tasks with their elements,
    /// approvals, implementation tasks, owners and comments, and the ticket-level comments.
    /// </summary>
    /// <remarks>
    /// <c>options.filter</c> restricts the returned request tasks; the ticket itself is always
    /// returned when it exists. A ticketId that names no ticket answers 404 with the error contract
    /// of this endpoint. <c>requesterName</c> is the requestor delivered with createTicket ("name (id)"),
    /// followed by the user name of the creating user in brackets if the requestor names someone else
    /// ("name (id) [login]"), else the user name of the requester; the stored requester is in <c>requesterDn</c>.
    /// Allowed roles: admin, auditor and requester. A requester who is neither admin nor auditor only gets
    /// tickets they requested themselves, and with visibility based workflows only what the request UI shows them;
    /// any other ticket answers 404 like a ticketId that names no ticket.
    /// </remarks>
    [Authorize(Roles = $"{Roles.Admin}, {Roles.Auditor}, {Roles.Requester}")]
    [HttpPost("getTicket")]
    [ProducesResponseType(typeof(GetTicketResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(RequestValidationErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(RequestValidationErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<GetTicketResponse>> GetTicket([FromBody] GetTicketRequest request)
    {
        RequestValidationErrorResponse validationErrors = GetTicketRequestValidator.Validate(request);
        if (validationErrors.Errors.Count > 0)
        {
            return BadRequest(validationErrors);
        }

        long ticketId = request.TicketId.GetValueOrDefault();
        try
        {
            GetTicketResponse? response = await workflowTicketService.GetTicketAsync(ticketId, request.Options.Filter, WorkflowTicketCaller.FromPrincipal(User));
            if (response == null)
            {
                return NotFound(GetTicketRequestValidator.BuildUnknownTicketError(ticketId));
            }

            return Ok(response);
        }
        catch (Exception exception)
        {
            Log.WriteError("Get Ticket", $"Error while fetching workflow ticket {ticketId}.", exception);
            return StatusCode(StatusCodes.Status500InternalServerError, "Internal server error");
        }
    }
}
