using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Config.Api.Data;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Data.Middleware;
using FWO.Data.Workflow;
using FWO.Middleware.Server.Controllers;
using FWO.Middleware.Server.Requests;
using FWO.Middleware.Server.Responses;
using FWO.Middleware.Server.Services;
using FWO.Services.Workflow;
using FWO.Test.Helpers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NUnit.Framework;

using System.Security.Claims;

namespace FWO.Test;

[TestFixture]
internal class WorkflowTicketServiceTest
{
    private const int kTrustedCallerId = 77;
    private const int kOtherCallerId = 78;
    private const int kRestrictedVisibilityGroupId = 5;
    private const int kRestrictedStateId = 21;
    private const int kStoredZoneMatrixId = 7;
    private const string kAccessRequestsAvailable = "[0,1,2,3]";
    private static readonly DateTimeOffset kNow = new(2026, 1, 2, 0, 0, 0, TimeSpan.Zero);
    private static readonly List<string> kUnknownLoggingErrorPaths = ["rules[0].logging"];
    private static readonly List<string> kAllRuleErrorPaths =
        ["rules[0].sourceObjects[0]", "rules[0].action", "rules[0].logging", "rules[0].ownerId", "rules[0].timeObjectId"];

    [Test]
    public async Task GetTicketStatusAsync_ReturnsStateNameAndLatestComment()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            Ticket = new WfTicket
            {
                Id = 42,
                StateId = 7,
                Comments =
                [
                    NewComment("first", new DateTime(2026, 6, 1, 8, 0, 0, DateTimeKind.Utc)),
                    NewComment("latest", new DateTime(2026, 6, 1, 9, 0, 0, DateTimeKind.Utc))
                ]
            },
            States =
            [
                new WfState { Id = 7, Name = "implementation" }
            ],
            ExtStates =
            [
                new WfExtState { Name = ExtStates.ExtReqDone.ToString(), StateId = 7 },
                new WfExtState { Name = "external_implementation", StateId = 7 }
            ]
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig());
        List<string> expectedQueries = [RequestQueries.getTicketById, RequestQueries.getStates, RequestQueries.getExtStates];

        GetTicketStatusResponse? result = await service.GetTicketStatusAsync(42, WorkflowTicketCallers.AdminCaller());

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.Not.Null);
            Assert.That(result!.Status, Is.EqualTo("external_implementation"));
            Assert.That(result.StatusComment, Is.EqualTo("latest"));
            Assert.That(apiConnection.SentQueries, Is.EqualTo(expectedQueries));
            Assert.That(GetVariable(apiConnection.SentVariables[0], "id"), Is.EqualTo(42));
        });
    }

    [Test]
    public async Task GetTicketStatusAsync_RefreshesWorkflowStateNamesOnEachCall()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            Ticket = new WfTicket { Id = 42, StateId = 7 },
            States = [new WfState { Id = 7, Name = "implementation" }]
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig());

        GetTicketStatusResponse? first = await service.GetTicketStatusAsync(42, WorkflowTicketCallers.AdminCaller());
        apiConnection.States = [new WfState { Id = 7, Name = "changed" }];
        GetTicketStatusResponse? second = await service.GetTicketStatusAsync(42, WorkflowTicketCallers.AdminCaller());

        Assert.Multiple(() =>
        {
            Assert.That(first?.Status, Is.EqualTo("implementation"));
            Assert.That(second?.Status, Is.EqualTo("changed"));
            Assert.That(apiConnection.SentQueries.Count(query => query == RequestQueries.getStates), Is.EqualTo(2));
        });
    }

    [Test]
    public async Task GetTicketStatusAsync_ReturnsNullForUnknownTicket()
    {
        WorkflowTicketService service = CreateService(new WorkflowTicketServiceApiConn(), new GlobalConfig());

        GetTicketStatusResponse? result = await service.GetTicketStatusAsync(42, WorkflowTicketCallers.AdminCaller());

        Assert.That(result, Is.Null);
    }

    [Test]
    public async Task GetTicketStatusAsync_FallsBackToStateIdWhenStateNameMissing()
    {
        WorkflowTicketService service = CreateService(new WorkflowTicketServiceApiConn
        {
            Ticket = new WfTicket { Id = 42, StateId = 99 }
        }, new GlobalConfig());

        GetTicketStatusResponse? result = await service.GetTicketStatusAsync(42, WorkflowTicketCallers.AdminCaller());

        Assert.That(result?.Status, Is.EqualTo("99"));
    }

    [Test]
    public async Task GetTicketStatusAsync_ThrowsWhenExternalStatesCannotBeLoaded()
    {
        WorkflowTicketService service = CreateService(new WorkflowTicketServiceApiConn
        {
            Ticket = new WfTicket { Id = 42, StateId = 7 },
            States = [new WfState { Id = 7, Name = "implementation" }],
            ExtStateErrors = ["external state query failed"]
        }, new GlobalConfig());

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await service.GetTicketStatusAsync(42, WorkflowTicketCallers.AdminCaller()));
    }

    [Test]
    public async Task GetTicketStatusAsync_IgnoresNullCommentWrappers()
    {
        WorkflowTicketService service = CreateService(new WorkflowTicketServiceApiConn
        {
            Ticket = new WfTicket
            {
                Id = 42,
                StateId = 7,
                Comments =
                [
                    new WfCommentDataHelper { Comment = null! },
                    NewComment("latest", new DateTime(2026, 6, 1, 9, 0, 0, DateTimeKind.Utc))
                ]
            },
            States = [new WfState { Id = 7, Name = "implementation" }]
        }, new GlobalConfig());

        GetTicketStatusResponse? result = await service.GetTicketStatusAsync(42, WorkflowTicketCallers.AdminCaller());

        Assert.That(result?.StatusComment, Is.EqualTo("latest"));
    }

    [Test]
    public async Task GetTicketStatus_ReturnsBadRequestForInvalidTicketId()
    {
        WorkflowTicketServiceApiConn apiConnection = new();
        WorkflowTicketController controller = new(CreateService(apiConnection, new GlobalConfig()))
        {
            ControllerContext = WorkflowTicketCallers.Admin()
        };

        ActionResult<GetTicketStatusResponse> result = await controller.GetTicketStatus(new GetTicketStatusRequest { TicketId = 0 });

        Assert.Multiple(() =>
        {
            Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(((BadRequestObjectResult)result.Result!).Value?.ToString(), Does.Contain("ticketId"));
            Assert.That(apiConnection.SentQueries, Is.Empty);
        });
    }

    [Test]
    public async Task GetTicketStatus_ReturnsOkResponseForExistingTicket()
    {
        WorkflowTicketController controller = new(CreateService(new WorkflowTicketServiceApiConn
        {
            Ticket = new WfTicket
            {
                Id = 42,
                StateId = 7,
                Comments = [NewComment("ready", new DateTime(2026, 6, 1, 9, 0, 0, DateTimeKind.Utc))]
            },
            States = [new WfState { Id = 7, Name = "implementation" }]
        }, new GlobalConfig()))
        {
            ControllerContext = WorkflowTicketCallers.Admin()
        };

        ActionResult<GetTicketStatusResponse> result = await controller.GetTicketStatus(new GetTicketStatusRequest { TicketId = 42 });

        Assert.That(result.Result, Is.TypeOf<OkObjectResult>());
        OkObjectResult okResult = (OkObjectResult)result.Result!;
        GetTicketStatusResponse response = (GetTicketStatusResponse)okResult.Value!;
        Assert.Multiple(() =>
        {
            Assert.That(response.Status, Is.EqualTo("implementation"));
            Assert.That(response.StatusComment, Is.EqualTo("ready"));
        });
    }

    [TestCase(kTrustedCallerId, Roles.Requester)]
    [TestCase(kOtherCallerId, Roles.Auditor)]
    [TestCase(kOtherCallerId, Roles.Requester, Roles.Admin)]
    public async Task GetTicketStatus_ReturnsStatusToReadersOfAllTicketsAndToTheRequester(int callerId, params string[] roles)
    {
        WorkflowTicketController controller = new(CreateService(new WorkflowTicketServiceApiConn
        {
            Ticket = new WfTicket { Id = 42, StateId = 7, Requester = new UiUser { DbId = kTrustedCallerId } },
            States = [new WfState { Id = 7, Name = "implementation" }]
        }, new GlobalConfig()))
        {
            ControllerContext = WorkflowTicketCallers.Caller(callerId, roles)
        };

        ActionResult<GetTicketStatusResponse> result = await controller.GetTicketStatus(new GetTicketStatusRequest { TicketId = 42 });

        Assert.That(((GetTicketStatusResponse)((OkObjectResult)result.Result!).Value!).Status, Is.EqualTo("implementation"));
    }

    [TestCase(kOtherCallerId)]
    [TestCase(0)]
    [TestCase(null)]
    public async Task GetTicketStatus_AnswersAForeignTicketToARequesterLikeAnUnknownTicket(int? callerId)
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            Ticket = new WfTicket { Id = 42, StateId = 7, Requester = new UiUser { DbId = kTrustedCallerId } },
            States = [new WfState { Id = 7, Name = "implementation" }]
        };
        WorkflowTicketController controller = new(CreateService(apiConnection, new GlobalConfig()))
        {
            ControllerContext = WorkflowTicketCallers.Caller(callerId, Roles.Requester)
        };

        ActionResult<GetTicketStatusResponse> result = await controller.GetTicketStatus(new GetTicketStatusRequest { TicketId = 42 });

        Assert.Multiple(() =>
        {
            Assert.That(result.Result, Is.TypeOf<NotFoundResult>());
            Assert.That(apiConnection.SentQueries, Is.EqualTo(new List<string> { RequestQueries.getTicketById }));
        });
    }

    [Test]
    public async Task GetTicketStatusAsync_RefusesATicketWithoutRequesterToARestrictedCaller()
    {
        WorkflowTicketService service = CreateService(new WorkflowTicketServiceApiConn
        {
            Ticket = new WfTicket { Id = 42, StateId = 7 },
            States = [new WfState { Id = 7, Name = "implementation" }]
        }, new GlobalConfig());

        GetTicketStatusResponse? result = await service.GetTicketStatusAsync(42, WorkflowTicketCallers.RequesterCaller(kTrustedCallerId));

        Assert.That(result, Is.Null);
    }

    /// <summary>
    /// With visibility based workflows a requester reads of their own ticket only what the request UI shows them:
    /// a request task in a state tagged with a visibility group they lack is left out.
    /// </summary>
    [Test]
    public async Task GetTicketAsync_LeavesOutTheTasksAVisibilityGroupHidesFromTheRequester()
    {
        WorkflowTicketService service = CreateService(CreateVisibilityApiConnection(CreateTicketWithTasksInStates(7, kRestrictedStateId)),
            new GlobalConfig { ReqVisibilityBased = true });

        GetTicketResponse? result = await service.GetTicketAsync(42, null, WorkflowTicketCallers.RequesterCaller(kTrustedCallerId));

        Assert.That(result?.Tasks.Select(task => task.Id).ToList(), Is.EqualTo(new List<long> { 1 }));
    }

    [Test]
    public async Task GetTicketAsync_ShowsAHiddenTaskToARequesterInItsVisibilityGroup()
    {
        WorkflowTicketService service = CreateService(CreateVisibilityApiConnection(CreateTicketWithTasksInStates(7, kRestrictedStateId)),
            new GlobalConfig { ReqVisibilityBased = true });

        GetTicketResponse? result = await service.GetTicketAsync(42, null,
            WorkflowTicketCallers.RequesterCaller(kTrustedCallerId, kRestrictedVisibilityGroupId));

        Assert.That(result?.Tasks.Select(task => task.Id).ToList(), Is.EqualTo(new List<long> { 1, 2 }));
    }

    [Test]
    public async Task GetTicketAsync_ShowsEveryTaskToAnAdminAndWithoutVisibilityBasedWorkflow()
    {
        WorkflowTicketService visibilityService = CreateService(CreateVisibilityApiConnection(CreateTicketWithTasksInStates(7, kRestrictedStateId)),
            new GlobalConfig { ReqVisibilityBased = true });
        WorkflowTicketService plainService = CreateService(CreateVisibilityApiConnection(CreateTicketWithTasksInStates(7, kRestrictedStateId)),
            new GlobalConfig { ReqVisibilityBased = false });

        GetTicketResponse? adminResult = await visibilityService.GetTicketAsync(42, null, WorkflowTicketCallers.AdminCaller());
        GetTicketResponse? requesterResult = await plainService.GetTicketAsync(42, null, WorkflowTicketCallers.RequesterCaller(kTrustedCallerId));

        Assert.Multiple(() =>
        {
            Assert.That(adminResult?.Tasks, Has.Count.EqualTo(2));
            Assert.That(requesterResult?.Tasks, Has.Count.EqualTo(2));
        });
    }

    /// <summary>
    /// A ticket whose only request task is hidden is not shown at all, so both read endpoints answer it like an unknown ticket.
    /// </summary>
    [Test]
    public async Task ReadsAnswerAWhollyHiddenTicketToTheRequesterLikeAnUnknownTicket()
    {
        WfTicket hiddenTicket = CreateTicketWithTasksInStates(kRestrictedStateId);
        hiddenTicket.StateId = kRestrictedStateId;
        WorkflowTicketService service = CreateService(CreateVisibilityApiConnection(hiddenTicket), new GlobalConfig { ReqVisibilityBased = true });

        GetTicketResponse? ticket = await service.GetTicketAsync(42, null, WorkflowTicketCallers.RequesterCaller(kTrustedCallerId));
        GetTicketStatusResponse? status = await service.GetTicketStatusAsync(42, WorkflowTicketCallers.RequesterCaller(kTrustedCallerId));

        Assert.Multiple(() =>
        {
            Assert.That(ticket, Is.Null);
            Assert.That(status, Is.Null);
        });
    }

    [Test]
    public async Task GetTicketAsync_FailsClosedWhenTheVisibilityCannotBeDecided()
    {
        WorkflowTicketServiceApiConn apiConnection = CreateVisibilityApiConnection(CreateTicketWithTasksInStates(7, kRestrictedStateId));
        apiConnection.WorkflowConfigurations = [];
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig { ReqVisibilityBased = true });

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await service.GetTicketAsync(42, null, WorkflowTicketCallers.RequesterCaller(kTrustedCallerId)));
    }

    /// <summary>
    /// A requester gets the configured API initial state only if it lies in the phase a request starts in, an admin in any phase.
    /// </summary>
    [TestCase(false, 11, 1)]
    [TestCase(true, 11, 11)]
    [TestCase(false, 2, 2)]
    [TestCase(true, 2, 2)]
    public async Task CreateTicketAsync_StartsInTheConfiguredStateOnlyWhereTheCallerMay(bool isAdmin, int configuredStateId, int expectedStateId)
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new WfState { Id = 1, Name = "draft" }, new WfState { Id = 2, Name = "requested" }, new WfState { Id = 11, Name = "approved" }],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }],
            WorkflowConfigurations =
            [
                CreateWorkflowConfiguration("request-and-approval",
                    CreateWorkflowConfigurationPhase(WorkflowPhases.request, true, 1, 3, 21),
                    CreateWorkflowConfigurationPhase(WorkflowPhases.approval, true, 11, 12, 22))
            ]
        };
        WorkflowTicketCaller caller = isAdmin ? WorkflowTicketCallers.AdminCaller(kTrustedCallerId) : WorkflowTicketCallers.RequesterCaller(kTrustedCallerId);
        WorkflowTicketService service = CreateService(apiConnection,
            new GlobalConfig { ReqApiTicketInitialStateId = configuredStateId, ReqAvailableTaskTypes = kAccessRequestsAvailable });

        await service.CreateTicketAsync(CreateBaseRequest("Initial state"), caller);

        Assert.That(apiConnection.CreatedTicket?.StateId, Is.EqualTo(expectedStateId));
    }

    [TestCase("[0,1,3]")]
    [TestCase("[]")]
    [TestCase("")]
    public async Task CreateTicketAsync_RejectsARequesterWhileAccessRequestsAreNotAvailable(string availableTaskTypes)
    {
        WorkflowTicketServiceApiConn apiConnection = new() { Protocols = [new IpProtocol { Id = 6, Name = "tcp" }] };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig { ReqAvailableTaskTypes = availableTaskTypes });

        ArgumentException exception = (await Assert.ThrowsAsync<ArgumentException>(async () =>
            await service.CreateTicketAsync(CreateBaseRequest("No access requests"), WorkflowTicketCallers.RequesterCaller(kTrustedCallerId))))!;

        Assert.Multiple(() =>
        {
            Assert.That(exception.Message, Does.Contain("not an available task type"));
            Assert.That(apiConnection.SentQueries, Is.EqualTo(new List<string> { ConfigQueries.getConfigItemsByUser }),
                "only the settings are read before the request is refused");
            Assert.That(apiConnection.CreatedTicket, Is.Null);
        });
    }

    [Test]
    public async Task CreateTicketAsync_FailsWhenTheAvailableTaskTypesCannotBeParsed()
    {
        WorkflowTicketService service = CreateService(new WorkflowTicketServiceApiConn(), new GlobalConfig { ReqAvailableTaskTypes = "{" });

        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await service.CreateTicketAsync(CreateBaseRequest("Broken setting"), WorkflowTicketCallers.RequesterCaller(kTrustedCallerId)));
    }

    [Test]
    public async Task CreateTicketAsync_LetsAnAdminRequestAccessWhileItIsNotAnAvailableTaskType()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new WfState { Id = 17, Name = "requested" }],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }],
            WorkflowConfigurations = [CreateWorkflowConfiguration("request-active", CreateWorkflowConfigurationPhase(WorkflowPhases.request, true, 17, 18, 17))]
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig { ReqAvailableTaskTypes = "[0,1,3]" });

        await service.CreateTicketAsync(CreateBaseRequest("Admin access request"), WorkflowTicketCallers.AdminCaller(kTrustedCallerId));

        Assert.That(apiConnection.CreatedTicket, Is.Not.Null);
    }

    [Test]
    public async Task CreateTicket_AnswersARequesterWithBadRequestWhileAccessRequestsAreNotAvailable()
    {
        WorkflowTicketServiceApiConn apiConnection = new();
        WorkflowTicketController controller = new(CreateService(apiConnection, new GlobalConfig { ReqAvailableTaskTypes = "[0,1,3]" }))
        {
            ControllerContext = WorkflowTicketCallers.Caller(kTrustedCallerId, Roles.Requester)
        };

        ActionResult<CreateTicketResponse> result = await controller.CreateTicket(CreateBaseRequest("Requester access request"));

        Assert.Multiple(() =>
        {
            Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(apiConnection.CreatedTicket, Is.Null);
        });
    }

    private static WorkflowTicketServiceApiConn CreateVisibilityApiConnection(WfTicket ticket)
    {
        WorkflowConfigurationPhase requestPhase = CreateWorkflowConfigurationPhase(WorkflowPhases.request, true, 0, 49, 31);
        requestPhase.PhaseMatrix.TransitionGroups =
        [
            new StateMatrixPhaseTransitionGroup
            {
                TransitionGroup = new StateMatrixTransitionGroup
                {
                    VisibilityGroupId = kRestrictedVisibilityGroupId,
                    Transitions = [new StateMatrixTransition { FromStateId = kRestrictedStateId, ToStateId = kRestrictedStateId + 1 }]
                }
            }
        ];
        return new WorkflowTicketServiceApiConn
        {
            Ticket = ticket,
            States = [new WfState { Id = 7, Name = "requested" }, new WfState { Id = kRestrictedStateId, Name = "restricted" }],
            WorkflowConfigurations = [CreateWorkflowConfiguration("visibility", requestPhase)]
        };
    }

    private static WfTicket CreateTicketWithTasksInStates(params int[] taskStateIds)
    {
        return new WfTicket
        {
            Id = 42,
            StateId = 7,
            Requester = new UiUser { DbId = kTrustedCallerId, Name = "requester" },
            Tasks = [.. taskStateIds.Select((stateId, index) => new WfReqTask
            {
                Id = index + 1,
                TaskNumber = index + 1,
                TaskType = WfTaskType.access.ToString(),
                StateId = stateId
            })]
        };
    }

    [Test]
    public async Task GetTicketStatus_ReturnsInternalServerErrorWhenExternalStatesCannotBeLoaded()
    {
        WorkflowTicketController controller = new(CreateService(new WorkflowTicketServiceApiConn
        {
            Ticket = new WfTicket { Id = 42, StateId = 7 },
            States = [new WfState { Id = 7, Name = "implementation" }],
            ExtStateErrors = ["external state query failed"]
        }, new GlobalConfig()))
        {
            ControllerContext = WorkflowTicketCallers.Admin()
        };

        ActionResult<GetTicketStatusResponse> result = await controller.GetTicketStatus(new GetTicketStatusRequest { TicketId = 42 });

        Assert.That(result.Result, Is.TypeOf<ObjectResult>());
        ObjectResult errorResult = (ObjectResult)result.Result!;
        Assert.Multiple(() =>
        {
            Assert.That(errorResult.StatusCode, Is.EqualTo(StatusCodes.Status500InternalServerError));
            Assert.That(errorResult.Value, Is.EqualTo("Internal server error"));
        });
    }

    [TestCase("2026-07-01T08:00:00Z", "2026-07-01T18:00:00Z", DateTimeKind.Utc, "tcp", 6)]
    [TestCase("2026-07-01T08:00:00", "2026-07-01T18:00:00", DateTimeKind.Utc, "tcp", 6)]
    [TestCase("2026-07-01T08:00:00Z", "2026-07-01T18:00:00Z", DateTimeKind.Utc, "0", 0)]
    [TestCase("2026-07-01T08:00:00Z", "2026-07-01T18:00:00Z", DateTimeKind.Utc, "HOPOPT", 0)]
    public async Task CreateTicket_ReturnsCreatedTicketAndResolvesTemporaryIds(
        string startTime,
        string endTime,
        DateTimeKind expectedDateTimeKind,
        string protocol,
        int expectedProtocolId)
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new WfState { Id = 0, Name = "draft" }],
            Protocols = [new IpProtocol { Id = 0, Name = "HOPOPT" }, new IpProtocol { Id = 6, Name = "tcp" }]
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig());

        CreateTicketResponse response = await service.CreateTicketAsync(new CreateTicketRequest
        {
            RequestorName = "Alice Example",
            RequestorId = "alice",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            PreWorkflowTicketReference = "Ticket-12345",
            Title = "Allow HTTPS to app server",
            Notes = "Ticket-level notes",
            AddressObjects =
            [
                new CreateTicketRequest.CreateAddressObjectRequest
                {
                    Id = -1,
                    Name = "app-server-1",
                    IpHost = "192.0.2.10"
                }
            ],
            ServiceObjects =
            [
                new CreateTicketRequest.CreateServiceObjectRequest
                {
                    Id = -2,
                    Name = "https",
                    Protocol = protocol,
                    PortStart = 443,
                    PortEnd = 443
                }
            ],
            TimeObjects =
            [
                new CreateTicketRequest.CreateTimeObjectRequest
                {
                    Id = -3,
                    Name = "bizhours",
                    StartTime = startTime,
                    EndTime = endTime
                }
            ],
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Action = "accept",
                    Name = "Allow app traffic",
                    Description = "Task description",
                    Reason = "Task reason",
                    SourceObjects = [-1],
                    DestinationObjects = [-1],
                    ServiceObjects = [-2],
                    TimeObjectId = -3,
                    ViolationJustification = "Business approved."
                }
            ]
        }, WorkflowTicketCallers.AdminCaller(77));

        WfReqTaskWriter accessTask = apiConnection.LastTicketWriter!.Tasks.Single(task => task.TaskType == WfTaskType.access.ToString());
        List<WfReqTaskWriter> objectTasks = [.. apiConnection.LastTicketWriter.Tasks.Where(task => task.TaskType == WfTaskType.object_create.ToString())];
        List<string> expectedObjectFields = [ElemFieldType.source.ToString(), ElemFieldType.service.ToString(), ElemFieldType.time.ToString()];
        Assert.Multiple(() =>
        {
            Assert.That(response.Status, Is.EqualTo("draft"));
            Assert.That(response.TicketId, Is.EqualTo(100));
            Assert.That(response.ActionsStatus, Is.EqualTo(WfTicketCreationResult.kActionsCompleted));
            Assert.That(apiConnection.SentQueries, Does.Contain(RequestQueries.getStates));
            Assert.That(apiConnection.SentQueries, Does.Contain(StmQueries.getRuleActions));
            Assert.That(apiConnection.SentQueries, Does.Contain(StmQueries.getIpProtocols));
            Assert.That(apiConnection.SentQueries, Contains.Item(RequestQueries.newTicket));
            Assert.That(apiConnection.SentQueries, Contains.Item(RequestQueries.getTicketById));
            Assert.That(apiConnection.LastTicketWriter, Is.Not.Null);
            Assert.That(apiConnection.LastTicketWriter!.Tasks, Has.Count.EqualTo(4));
            Assert.That(objectTasks, Has.Count.EqualTo(3));
            Assert.That(GetVariable(apiConnection.NewTicketVariables, "preWorkflowTicketReference"), Is.EqualTo("Ticket-12345"));
            Assert.That(apiConnection.CreatedTicket!.PreWorkflowTicketReference, Is.EqualTo("Ticket-12345"));
            Assert.That(accessTask.RuleAction, Is.EqualTo(1));
            Assert.That(accessTask.Elements.WfElementList, Has.Count.EqualTo(4));
            Assert.That(accessTask.Elements.WfElementList.All(element => element.NetworkId == null && element.ServiceId == null), Is.True);
            Assert.That(accessTask.Elements.WfElementList.Single(element => element.Field == ElemFieldType.service.ToString()).ProtoId, Is.EqualTo(expectedProtocolId));
            Assert.That(accessTask.NetworkGroupId, Is.Null);
            Assert.That(accessTask.ServiceGroupId, Is.Null);
            Assert.That(accessTask.TargetBeginDate, Is.Not.Null);
            Assert.That(accessTask.TargetEndDate, Is.Not.Null);
            Assert.That(accessTask.TargetBeginDate!.Value.Kind, Is.EqualTo(expectedDateTimeKind));
            Assert.That(accessTask.TargetEndDate!.Value.Kind, Is.EqualTo(expectedDateTimeKind));
            Assert.That(apiConnection.CreatedTicket!.Reason, Is.EqualTo("Ticket-level notes"));
            Assert.That(accessTask.FreeText, Is.EqualTo("Task description"));
            Assert.That(accessTask.Reason, Is.EqualTo("Business approved.\nTask reason"));
            Assert.That(accessTask.Elements.WfElementList.Single(element => element.Field == ElemFieldType.time.ToString()).TimeObjId, Is.Null);
            Assert.That(accessTask.GetAddInfoValue("timeStart"), Is.EqualTo(""));
            Assert.That(accessTask.GetAddInfoValue("timeEnd"), Is.EqualTo(""));
            Assert.That(objectTasks.Select(task => task.Elements.WfElementList.Single().Field),
                Is.EquivalentTo(expectedObjectFields));
            Assert.That(objectTasks.Single(task => task.Elements.WfElementList.Single().Field == ElemFieldType.source.ToString())
                .Elements.WfElementList.Single().IpString, Is.EqualTo("192.0.2.10/32"));
            Assert.That(objectTasks.Single(task => task.Elements.WfElementList.Single().Field == ElemFieldType.service.ToString())
                .Elements.WfElementList.Single().ProtoId, Is.EqualTo(expectedProtocolId));
            Assert.That(objectTasks.Single(task => task.Elements.WfElementList.Single().Field == ElemFieldType.time.ToString())
                .Elements.WfElementList.Single().StartTime, Is.Not.Null);
        });
    }

    /// <summary>
    /// SEC-26: a ticket whose initial workflow actions fail is still saved, but the response must say so explicitly
    /// instead of looking like a plain success, and the failure must be alerted.
    /// </summary>
    [Test]
    public async Task CreateTicket_ReportsFailedInitialActions()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            // created directly in state 17: a ticket created in state 0 has no state change and runs no initial actions
            States = [new WfState { Id = 17, Name = "requested", Actions = [BrokenOnSetTicketAction()] }, new WfState { Id = 0, Name = "draft" }],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }],
            WorkflowConfigurations = [CreateWorkflowConfiguration("request-active", CreateWorkflowConfigurationPhase(WorkflowPhases.request, true, 17, 18, 17))]
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig { ReqApiTicketInitialStateId = 17 });

        CreateTicketResponse response = await service.CreateTicketAsync(new CreateTicketRequest
        {
            RequestorName = "Alice Example",
            RequestorId = "alice",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "Allow HTTPS to app server",
            AddressObjects =
            [
                new CreateTicketRequest.CreateAddressObjectRequest { Id = -1, Name = "app-server-1", IpHost = "192.0.2.10" }
            ],
            ServiceObjects =
            [
                new CreateTicketRequest.CreateServiceObjectRequest { Id = -2, Name = "https", Protocol = "tcp", PortStart = 443, PortEnd = 443 }
            ],
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Action = "accept",
                    SourceObjects = [-1],
                    DestinationObjects = [-1],
                    ServiceObjects = [-2]
                }
            ]
        }, WorkflowTicketCallers.AdminCaller(kTrustedCallerId));

        Assert.Multiple(() =>
        {
            Assert.That(response.TicketId, Is.EqualTo(100));
            Assert.That(response.ActionsStatus, Is.EqualTo(WfTicketCreationResult.kActionsFailed));
            Assert.That(apiConnection.AlertVariables, Has.Count.EqualTo(1));
        });
    }

    private static WfStateActionDataHelper BrokenOnSetTicketAction()
    {
        return new WfStateActionDataHelper
        {
            SortOrder = 1,
            Action = new WfStateAction
            {
                Name = "broken add approval",
                ActionType = StateActionTypes.AddApproval.ToString(),
                Scope = WfObjectScopes.Ticket.ToString(),
                Event = StateActionEvents.OnSet.ToString(),
                ExternalParams = "{invalid"
            }
        };
    }

    [Test]
    public async Task CreateTicket_GeneratesMissingTimeObjectNamesThatDoNotCollideWithinTheRequest()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new WfState { Id = 0, Name = "draft" }],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }]
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig());

        await service.CreateTicketAsync(TimeObjectTicketRequest(
        [
            new CreateTicketRequest.CreateTimeObjectRequest { Id = -2, EndTime = "2026-12-31" },
            new CreateTicketRequest.CreateTimeObjectRequest { Id = -3, StartTime = "2026-07-01", EndTime = "2026-12-31" }
        ], -3), WorkflowTicketCallers.AdminCaller(77));

        List<string?> timeObjectNames = [.. apiConnection.LastTicketWriter!.Tasks
            .Where(task => task.TaskType == WfTaskType.object_create.ToString())
            .Select(task => task.Elements.WfElementList.Single())
            .Where(element => element.Field == ElemFieldType.time.ToString())
            .Select(element => element.Name)];
        WfReqTaskWriter accessTask = apiConnection.LastTicketWriter.Tasks.Single(task => task.TaskType == WfTaskType.access.ToString());
        Assert.Multiple(() =>
        {
            Assert.That(timeObjectNames, Is.EqualTo((List<string?>)["20261231", "20261231_2"]));
            Assert.That(accessTask.Elements.WfElementList.Single(element => element.Field == ElemFieldType.time.ToString()).Name,
                Is.EqualTo("20261231_2"));
        });
    }

    [Test]
    public async Task CreateTicket_RefusesTooLongAndTakenTimeObjectNamesAndTooLongFlowTimeObjects()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new WfState { Id = 0, Name = "draft" }],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }],
            FirewallTimeObjects = [new TimeObject { Name = "Q1Ende", EndTime = new DateTime(2027, 3, 31, 21, 59, 0, DateTimeKind.Utc) }],
            FlowTimeObjects = [new FlowTimeObject { Id = 5, Name = "2026-07-01 - 2026-12-31" }]
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig());
        CreateTicketRequest request = TimeObjectTicketRequest(
        [
            new CreateTicketRequest.CreateTimeObjectRequest { Id = -2, Name = "ProjektQ1Ende", EndTime = "2026-12-31" },
            new CreateTicketRequest.CreateTimeObjectRequest { Id = -3, Name = "Q1Ende", EndTime = "2026-12-31" }
        ], 5);

        CreateTicketValidationException exception = (await Assert.ThrowsAsync<CreateTicketValidationException>(async () =>
            await service.CreateTicketAsync(request, WorkflowTicketCallers.AdminCaller(77), aggregateValidationErrors: true)))!;

        Assert.Multiple(() =>
        {
            Assert.That(exception.Errors.Errors.Select(error => error.Path),
                Is.EquivalentTo((List<string>)["timeObjects[0].name", "timeObjects[1].name", "rules[0].timeObjectId"]));
            Assert.That(exception.Errors.Errors[0].Message, Does.Contain("at most 11"));
            Assert.That(exception.Errors.Errors[1].Message, Does.Contain("already taken").And.Not.Contain("2027"));
            Assert.That(apiConnection.LastTicketWriter, Is.Null);
        });
    }

    [Test]
    public async Task CheckOrGenerateTimeObjectName_GeneratesANameWithTheStoredSettings()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            FirewallTimeObjects = [new TimeObject { Name = "20261231", StartTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) }]
        };
        WorkflowTicketController controller = new(CreateService(apiConnection, new GlobalConfig()));

        ActionResult<TimeObjectNameResult> result = await controller.CheckOrGenerateTimeObjectName(
            new TimeObjectNameParameters { EndTime = new DateTime(2026, 12, 31, 12, 0, 0, DateTimeKind.Utc) });

        TimeObjectNameResult name = (TimeObjectNameResult)((OkObjectResult)result.Result!).Value!;
        Assert.Multiple(() =>
        {
            Assert.That(name.Name, Is.EqualTo("20261231_2"));
            Assert.That(name.Generated, Is.True);
        });
    }

    /// <summary>
    /// The end of the ticket comes from the master matrix of the active workflow, the state of a rejected task from the
    /// external state ExtReqRejected. If that is not assigned or cannot be read, the name stays taken.
    /// </summary>
    [TestCase(600, "ExtReqRejected", false, "20261231_2", TestName = "CheckOrGenerateTimeObjectName_AvoidsTheNameOfADoneTask")]
    [TestCase(610, "ExtReqRejected", false, "20261231", TestName = "CheckOrGenerateTimeObjectName_ReusesTheNameOfARejectedTask")]
    [TestCase(610, "Rejected", false, "20261231_2", TestName = "CheckOrGenerateTimeObjectName_AvoidsTheNameIfTheRejectedStateIsNotAssigned")]
    [TestCase(610, "ExtReqRejected", true, "20261231_2", TestName = "CheckOrGenerateTimeObjectName_AvoidsTheNameIfTheExternalStatesCannotBeRead")]
    public async Task CheckOrGenerateTimeObjectName_ReadsTheStatesOfTheWorkflow(int taskState, string rejectedName, bool extStatesFail, string expectedName)
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            WorkflowConfigurations =
                [CreateWorkflowConfiguration("active", CreateWorkflowConfigurationPhase(WorkflowPhases.implementation, true, 99, 249, 1))],
            ExtStates = [new WfExtState { Name = ExtStates.ExtReqDone.ToString(), StateId = 600 }, new WfExtState { Name = rejectedName, StateId = 610 }],
            ExtStateErrors = extStatesFail ? ["no connection"] : null,
            ImplementationTimeObjects =
            [
                new ImplementationTimeObject
                {
                    Name = "20261231",
                    StartTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                    Task = new ImplementationTimeObjectTask
                    {
                        StateId = taskState,
                        Stop = kNow.UtcDateTime,
                        Management = new ImplementationTimeObjectManagement(),
                        ReqTask = new ImplementationTimeObjectRequest { Ticket = new ImplementationTimeObjectTicket { StateId = 249 } }
                    }
                }
            ]
        };

        TimeObjectNameResult result = await CreateService(apiConnection, new GlobalConfig()).CheckOrGenerateTimeObjectNameAsync(
            new TimeObjectNameParameters { EndTime = new DateTime(2026, 12, 31, 12, 0, 0, DateTimeKind.Utc) });

        Assert.That(result.Name, Is.EqualTo(expectedName));
    }

    [Test]
    public async Task CreateTicket_StoresAPastStartAsAtOnceButKeepsItWithoutEnd()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new WfState { Id = 0, Name = "draft" }],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }]
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig());

        await service.CreateTicketAsync(TimeObjectTicketRequest(
        [
            new CreateTicketRequest.CreateTimeObjectRequest { Id = -2, StartTime = "2025-12-01", EndTime = "2026-12-31" },
            new CreateTicketRequest.CreateTimeObjectRequest { Id = -3, StartTime = "2025-11-01" }
        ], -2), WorkflowTicketCallers.AdminCaller(77));

        List<WfReqElementWriter> timeElements = [.. apiConnection.LastTicketWriter!.Tasks
            .Where(task => task.TaskType == WfTaskType.object_create.ToString())
            .Select(task => task.Elements.WfElementList.Single())
            .Where(element => element.Field == ElemFieldType.time.ToString())];
        WfReqTaskWriter accessTask = apiConnection.LastTicketWriter.Tasks.Single(task => task.TaskType == WfTaskType.access.ToString());
        Assert.Multiple(() =>
        {
            Assert.That(timeElements.Select(element => element.Name), Is.EqualTo((List<string?>)["20261231", "20251101-"]));
            Assert.That(timeElements[0].StartTime, Is.Null);
            Assert.That(timeElements[1].StartTime, Is.EqualTo(new DateTime(2025, 11, 1, 0, 0, 0, DateTimeKind.Utc)));
            Assert.That(accessTask.TargetBeginDate, Is.Null);
        });
    }

    [Test]
    public async Task CreateTicket_ReportsUnreadableAndDuplicateTimeObjectsWithoutAskingForTheirNames()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new WfState { Id = 0, Name = "draft" }],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }]
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig());
        CreateTicketRequest request = TimeObjectTicketRequest(
        [
            new CreateTicketRequest.CreateTimeObjectRequest { Id = -2, Name = "Q1Ende", EndTime = "2026-03-31" },
            new CreateTicketRequest.CreateTimeObjectRequest { Id = -2, Name = "Q2Ende", EndTime = "2026-06-30" },
            new CreateTicketRequest.CreateTimeObjectRequest { Id = -3, Name = "Q3Ende", EndTime = "no date" },
            new CreateTicketRequest.CreateTimeObjectRequest { Id = 4, Name = "Q4Ende", EndTime = "2026-12-31" }
        ], -2);

        CreateTicketValidationException exception = (await Assert.ThrowsAsync<CreateTicketValidationException>(async () =>
            await service.CreateTicketAsync(request, WorkflowTicketCallers.AdminCaller(77), aggregateValidationErrors: true)))!;

        Assert.Multiple(() =>
        {
            Assert.That(exception.Errors.Errors.Select(error => error.Path), Has.Some.StartsWith("timeObjects[1]"));
            Assert.That(exception.Errors.Errors.Select(error => error.Path), Has.Some.StartsWith("timeObjects[2]"));
            Assert.That(exception.Errors.Errors.Select(error => error.Path), Has.Some.StartsWith("timeObjects[3]"));
            Assert.That(exception.Errors.Errors.Select(error => error.Path), Has.None.StartsWith("timeObjects[0]"));
            Assert.That(apiConnection.LastTicketWriter, Is.Null);
        });
    }

    private static CreateTicketRequest TimeObjectTicketRequest(List<CreateTicketRequest.CreateTimeObjectRequest> timeObjects, long ruleTimeObjectId)
    {
        return new CreateTicketRequest
        {
            RequestorName = "Alice Example",
            RequestorId = "alice",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "Time object names",
            AddressObjects = [new CreateTicketRequest.CreateAddressObjectRequest { Id = -1, Name = "server", IpHost = "192.0.2.10" }],
            TimeObjects = timeObjects,
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Action = "accept",
                    SourceObjects = [-1],
                    DestinationObjects = [-1],
                    TimeObjectId = ruleTimeObjectId
                }
            ]
        };
    }

    [Test]
    public async Task CreateTicket_DateOnlyTimeObjectUsesStartOfDayAndEndOfDay()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new WfState { Id = 0, Name = "draft" }],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }]
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig());

        await service.CreateTicketAsync(new CreateTicketRequest
        {
            RequestorName = "Alice Example",
            RequestorId = "alice",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "Date-only validity",
            AddressObjects =
            [
                new CreateTicketRequest.CreateAddressObjectRequest
                {
                    Id = -1,
                    Name = "server",
                    IpHost = "192.0.2.10"
                }
            ],
            TimeObjects =
            [
                new CreateTicketRequest.CreateTimeObjectRequest
                {
                    Id = -2,
                    Name = "Until date",
                    EndTime = "2026-12-31"
                }
            ],
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Action = "accept",
                    SourceObjects = [-1],
                    DestinationObjects = [-1],
                    TimeObjectId = -2
                }
            ]
        }, WorkflowTicketCallers.AdminCaller(77));

        WfReqTaskWriter accessTask = apiConnection.LastTicketWriter!.Tasks.Single(task => task.TaskType == WfTaskType.access.ToString());
        Assert.Multiple(() =>
        {
            Assert.That(apiConnection.LastTicketWriter, Is.Not.Null);
            Assert.That(accessTask.TargetBeginDate, Is.Null);
            Assert.That(accessTask.TargetEndDate,
                Is.EqualTo(new DateTime(2026, 12, 31, 23, 59, 59, 999, DateTimeKind.Utc).AddTicks(9999)));
        });
    }

    [Test]
    public async Task CreateTicket_ResolvesPositiveFlowObjectIdsIntoWorkflowElements()
    {
        DateTime startTime = new(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc);
        DateTime endTime = new(2026, 8, 31, 23, 59, 59, DateTimeKind.Utc);
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new WfState { Id = 0, Name = "draft" }],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }],
            FlowNetworkObjects = [new FlowNwObject { Id = 101, Name = "server", IpStart = "192.0.2.10", IpEnd = "192.0.2.10" }],
            FlowNetworkGroups = [new FlowNwGroup { Id = 101, Name = "servers" }],
            FlowServiceObjects = [new FlowSvcObject { Id = 303, Name = "https", ProtoId = 6, PortStart = 443, PortEnd = 443 }],
            FlowServiceGroups = [new FlowSvcGroup { Id = 303, Name = "web-services" }],
            FlowTimeObjects = [new FlowTimeObject { Id = 404, Name = "maintenance", StartTime = startTime, EndTime = endTime }]
        };

        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig());
        await service.CreateTicketAsync(new CreateTicketRequest
        {
            RequestorName = "Alice Example",
            RequestorId = "alice",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "Allow existing Flow objects",
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Action = "accept",
                    SourceObjects = [101],
                    DestinationGroups = [101],
                    ServiceObjects = [303],
                    ServiceGroups = [303],
                    TimeObjectId = 404
                }
            ]
        }, WorkflowTicketCallers.AdminCaller(kTrustedCallerId));

        List<WfReqElementWriter> elements = apiConnection.LastTicketWriter!.Tasks[0].Elements.WfElementList;
        Assert.Multiple(() =>
        {
            Assert.That(elements.Single(element => element.Field == ElemFieldType.source.ToString()).FlowNetworkObjectId, Is.EqualTo(101));
            Assert.That(elements.Single(element => element.Field == ElemFieldType.destination.ToString()).FlowNetworkGroupId, Is.EqualTo(101));
            Assert.That(elements.Count(element => element.Field == ElemFieldType.service.ToString()), Is.EqualTo(2));
            Assert.That(elements.Single(element => element.FlowServiceObjectId == 303).FlowServiceObjectId, Is.EqualTo(303));
            Assert.That(elements.Single(element => element.FlowServiceGroupId == 303).FlowServiceGroupId, Is.EqualTo(303));
            Assert.That(apiConnection.LastTicketWriter.Tasks[0].Elements.WfElementList
                .Single(element => element.Field == ElemFieldType.time.ToString()).FlowTimeObjectId, Is.EqualTo(404));
            Assert.That(apiConnection.LastTicketWriter.Tasks[0].TargetBeginDate, Is.EqualTo(startTime));
            Assert.That(apiConnection.LastTicketWriter.Tasks[0].TargetEndDate, Is.EqualTo(endTime));
        });
    }

    [Test]
    public async Task CreateTicket_AcceptsGroupModificationWithoutRules()
    {
        FlowNwObject currentMember = new() { Id = 11, Name = "host-11", IpStart = "192.0.2.11", IpEnd = "192.0.2.11" };
        FlowNwObject newMember = new() { Id = 12, Name = "host-12", IpStart = "192.0.2.12", IpEnd = "192.0.2.12" };
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new WfState { Id = 0, Name = "draft" }],
            FlowNetworkObjects = [newMember],
            FlowNetworkGroups =
            [
                new FlowNwGroup
                {
                    Id = 500,
                    Name = "app-servers",
                    ShowInRequestModule = true,
                    NwGroupMembers = [new FlowNwGroupMember { NwGroupId = 500, NwObjectId = 11, NwObject = currentMember }]
                }
            ]
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig());

        await service.CreateTicketAsync(new CreateTicketRequest
        {
            RequestorName = "Alice Example",
            RequestorId = "alice",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "Replace app server",
            AddressGroups =
            [
                new CreateTicketRequest.CreateAddressGroupRequest { Predicate = "modify", Id = 500, AddMemberIds = [12], RemoveMemberIds = [11] }
            ]
        }, WorkflowTicketCallers.AdminCaller(kTrustedCallerId));

        WfReqTaskWriter groupTask = apiConnection.LastTicketWriter!.Tasks.Single();
        Assert.Multiple(() =>
        {
            Assert.That(apiConnection.SentQueries, Does.Contain(FlowQueries.getFlowAddressGroups));
            Assert.That(apiConnection.SentQueries, Does.Contain(FlowQueries.getFlowAddressObjects));
            Assert.That(groupTask.TaskType, Is.EqualTo(WfTaskType.group_modify.ToString()));
            Assert.That(groupTask.Elements.WfElementList.Single(element => element.FlowNetworkObjectId == 12).RequestAction,
                Is.EqualTo(RequestAction.create.ToString()));
            Assert.That(groupTask.Elements.WfElementList.Single(element => element.FlowNetworkObjectId == 11).RequestAction,
                Is.EqualTo(RequestAction.delete.ToString()));
        });
    }

    [Test]
    public async Task CreateTicket_RequiresRulesWithoutGroupModification()
    {
        WorkflowTicketServiceApiConn apiConnection = new() { States = [new WfState { Id = 0, Name = "draft" }] };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig());

        ArgumentException exception = (await Assert.ThrowsAsync<ArgumentException>(async () => await service.CreateTicketAsync(new CreateTicketRequest
        {
            RequestorName = "Alice Example",
            RequestorId = "alice",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "No rule",
            AddressGroups = [new CreateTicketRequest.CreateAddressGroupRequest { Id = -1, Name = "new-group", MemberIds = [12] }]
        }, WorkflowTicketCallers.AdminCaller(kTrustedCallerId))))!;

        Assert.That(exception.Message, Is.EqualTo(CreateTicketRequestValidator.kRulesRequiredMessage));
    }

    [Test]
    public async Task CreateTicket_RejectsInternalObjectIdUsedAsGroupReference()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new WfState { Id = 0, Name = "draft" }],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }]
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig());

        ArgumentException exception = (await Assert.ThrowsAsync<ArgumentException>(async () => await service.CreateTicketAsync(new CreateTicketRequest
        {
            RequestorName = "Alice Example",
            RequestorId = "alice",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "Invalid group reference",
            AddressObjects =
            [
                new CreateTicketRequest.CreateAddressObjectRequest
                {
                    Id = -1,
                    Name = "app-server-1",
                    IpHost = "192.0.2.10"
                }
            ],
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Action = "accept",
                    SourceGroups = [-1]
                }
            ]
        }, WorkflowTicketCallers.AdminCaller(77))))!;

        Assert.That(exception.Message, Does.Contain("addressgroup"));
    }

    [Test]
    public async Task CreateTicket_AcceptsCanonicalAnyIpProtocolServiceWithNullPorts()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new WfState { Id = 0, Name = "draft" }],
            Protocols = [new IpProtocol { Id = -1, Name = "ANY" }, new IpProtocol { Id = 6, Name = "tcp" }]
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig());

        CreateTicketResponse response = await service.CreateTicketAsync(new CreateTicketRequest
        {
            RequestorName = "Alice Example",
            RequestorId = "alice",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "Allow any IP protocol to app server",
            AddressObjects =
            [
                new CreateTicketRequest.CreateAddressObjectRequest
                {
                    Id = -1,
                    Name = "app-server-1",
                    IpHost = "192.0.2.10"
                }
            ],
            ServiceObjects =
            [
                new CreateTicketRequest.CreateServiceObjectRequest
                {
                    Id = -2,
                    Name = "any-ip",
                    Protocol = "ANY",
                    PortStart = null,
                    PortEnd = null
                }
            ],
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Action = "accept",
                    SourceObjects = [-1],
                    DestinationObjects = [-1],
                    ServiceObjects = [-2]
                }
            ]
        }, WorkflowTicketCallers.AdminCaller(77));

        Assert.Multiple(() =>
        {
            Assert.That(response.Status, Is.EqualTo("draft"));
            Assert.That(apiConnection.LastTicketWriter, Is.Not.Null);
            WfReqElementWriter serviceElement = apiConnection.LastTicketWriter!.Tasks.Single(task => task.TaskType == WfTaskType.access.ToString()).Elements.WfElementList
                .Single(element => element.Field == ElemFieldType.service.ToString());
            Assert.That(serviceElement.ProtoId, Is.EqualTo(-1));
            Assert.That(serviceElement.Port, Is.Null);
            Assert.That(serviceElement.PortEnd, Is.Null);
        });
    }

    [Test]
    public async Task CreateTicket_RejectsPortEndWithoutPortStart()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new WfState { Id = 0, Name = "draft" }],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }]
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig());

        ArgumentException exception = (await Assert.ThrowsAsync<ArgumentException>(async () => await service.CreateTicketAsync(new CreateTicketRequest
        {
            RequestorName = "Alice Example",
            RequestorId = "alice",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "Port end without port start",
            AddressObjects =
            [
                new CreateTicketRequest.CreateAddressObjectRequest
                {
                    Id = -1,
                    Name = "app-server-1",
                    IpHost = "192.0.2.10"
                }
            ],
            ServiceObjects =
            [
                new CreateTicketRequest.CreateServiceObjectRequest
                {
                    Id = -2,
                    Name = "https",
                    Protocol = "tcp",
                    PortStart = null,
                    PortEnd = 443
                }
            ],
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Action = "accept",
                    SourceObjects = [-1],
                    DestinationObjects = [-1],
                    ServiceObjects = [-2]
                }
            ]
        }, WorkflowTicketCallers.AdminCaller(77))))!;

        Assert.Multiple(() =>
        {
            Assert.That(exception.Message, Does.Contain("portEnd"));
            Assert.That(apiConnection.LastTicketWriter, Is.Null);
        });
    }

    [Test]
    public async Task CreateTicket_AllowsPortStartWithoutPortEndAsSinglePortShorthand()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new WfState { Id = 0, Name = "draft" }],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }]
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig());

        CreateTicketResponse response = await service.CreateTicketAsync(new CreateTicketRequest
        {
            RequestorName = "Alice Example",
            RequestorId = "alice",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "Port start without port end",
            AddressObjects =
            [
                new CreateTicketRequest.CreateAddressObjectRequest
                {
                    Id = -1,
                    Name = "app-server-1",
                    IpHost = "192.0.2.10"
                }
            ],
            ServiceObjects =
            [
                new CreateTicketRequest.CreateServiceObjectRequest
                {
                    Id = -2,
                    Name = "https",
                    Protocol = "tcp",
                    PortStart = 443,
                    PortEnd = null
                }
            ],
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Action = "accept",
                    SourceObjects = [-1],
                    DestinationObjects = [-1],
                    ServiceObjects = [-2]
                }
            ]
        }, WorkflowTicketCallers.AdminCaller(77));

        Assert.Multiple(() =>
        {
            Assert.That(response.Status, Is.EqualTo("draft"));
            Assert.That(apiConnection.LastTicketWriter, Is.Not.Null);
            WfReqElementWriter serviceElement = apiConnection.LastTicketWriter!.Tasks.Single(task => task.TaskType == WfTaskType.access.ToString()).Elements.WfElementList
                .Single(element => element.Field == ElemFieldType.service.ToString());
            Assert.That(serviceElement.Port, Is.EqualTo(443));
            Assert.That(serviceElement.PortEnd, Is.Null);
        });
    }

    [Test]
    public async Task CreateTicket_KeepsAddressIpsOnWrittenElements()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new WfState { Id = 0, Name = "draft" }],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }]
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig());

        await service.CreateTicketAsync(new CreateTicketRequest
        {
            RequestorName = "Alice Example",
            RequestorId = "alice",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "Allow HTTPS to application server",
            AddressObjects =
            [
                new CreateTicketRequest.CreateAddressObjectRequest
                {
                    Id = -1,
                    Name = "app-server-1",
                    IpHost = "192.0.2.10"
                }
            ],
            AddressGroups =
            [
                new CreateTicketRequest.CreateAddressGroupRequest
                {
                    Id = -3,
                    Name = "app-servers",
                    MemberIds = [-1]
                }
            ],
            ServiceObjects =
            [
                new CreateTicketRequest.CreateServiceObjectRequest
                {
                    Id = -2,
                    Predicate = "create",
                    Name = "https",
                    Protocol = "tcp",
                    PortStart = 443,
                    PortEnd = 443
                }
            ],
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Action = "accept",
                    Name = "Allow app HTTPS",
                    SourceObjects = [-1],
                    DestinationGroups = [-3],
                    ServiceObjects = [-2]
                }
            ]
        }, WorkflowTicketCallers.AdminCaller(77));

        WfReqTaskWriter groupTask = apiConnection.LastTicketWriter!.Tasks.Single(task => task.TaskType == WfTaskType.group_create.ToString());
        WfReqTaskWriter accessTask = apiConnection.LastTicketWriter.Tasks.Single(task => task.TaskType == WfTaskType.access.ToString());
        WfReqElementWriter groupMember = groupTask.Elements.WfElementList.Single();
        WfReqElementWriter accessSource = accessTask.Elements.WfElementList.Single(element => element.Field == ElemFieldType.source.ToString());
        WfReqElementWriter accessService = accessTask.Elements.WfElementList.Single(element => element.Field == ElemFieldType.service.ToString());

        Assert.Multiple(() =>
        {
            Assert.That(accessSource.IpString, Is.EqualTo("192.0.2.10/32"));
            Assert.That(accessSource.IpEnd, Is.EqualTo("192.0.2.10/32"));
            Assert.That(groupMember.IpString, Is.EqualTo("192.0.2.10/32"));
            Assert.That(groupMember.IpEnd, Is.EqualTo("192.0.2.10/32"));
            Assert.That(groupMember.RequestAction, Is.EqualTo(RequestAction.create.ToString()));
            Assert.That(accessSource.RequestAction, Is.EqualTo(RequestAction.create.ToString()));
            Assert.That(accessService.RequestAction, Is.EqualTo(RequestAction.create.ToString()));
        });
    }

    [Test]
    public async Task CreateTicket_UsesConfiguredInitialTicketState()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States =
            [
                new() { Id = 17, Name = "requested" },
                new() { Id = 0, Name = "draft" }
            ],
            Protocols = [new() { Id = 6, Name = "tcp" }],
            WorkflowConfigurations =
            [
                CreateWorkflowConfiguration("request-active",
                    CreateWorkflowConfigurationPhase(WorkflowPhases.request, true, 17, 18, 17))
            ]
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig { ReqApiTicketInitialStateId = 17 });

        CreateTicketResponse response = await service.CreateTicketAsync(new CreateTicketRequest
        {
            RequestorName = "Alice Example",
            RequestorId = "alice",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "Configured state request",
            AddressObjects =
            [
                new CreateTicketRequest.CreateAddressObjectRequest
                {
                    Id = -1,
                    Name = "app-server-1",
                    IpHost = "192.0.2.10"
                }
            ],
            ServiceObjects =
            [
                new CreateTicketRequest.CreateServiceObjectRequest
                {
                    Id = -2,
                    Name = "https",
                    Protocol = "tcp",
                    PortStart = 443,
                    PortEnd = 443
                }
            ],
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Action = "accept",
                    SourceObjects = [-1],
                    DestinationObjects = [-1],
                    ServiceObjects = [-2]
                }
            ]
        }, WorkflowTicketCallers.AdminCaller(77));

        Assert.Multiple(() =>
        {
            Assert.That(response.Status, Is.EqualTo("requested"));
            Assert.That(apiConnection.LastTicketWriter, Is.Not.Null);
            Assert.That(GetVariable(apiConnection.NewTicketVariables, "state"), Is.EqualTo(17));
            Assert.That(apiConnection.CreatedTicket, Is.Not.Null);
            Assert.That(apiConnection.CreatedTicket!.Requester?.DbId, Is.EqualTo(77));
        });
    }

    [Test]
    public async Task CreateTicket_UsesConfiguredInitialStateFromGlobalConfig()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States =
            [
                new WfState { Id = 49, Name = "approval" },
                new WfState { Id = 0, Name = "draft" }
            ],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }],
            WorkflowConfigurations =
            [
                CreateWorkflowConfiguration("approval-active",
                    CreateWorkflowConfigurationPhase(WorkflowPhases.request, false, 1, 2, 61),
                    CreateWorkflowConfigurationPhase(WorkflowPhases.approval, true, 49, 50, 62))
            ]
        };
        GlobalConfig globalConfig = new() { ReqApiTicketInitialStateId = 49 };
        WorkflowTicketService service = CreateService(apiConnection, globalConfig);

        CreateTicketResponse response = await service.CreateTicketAsync(new CreateTicketRequest
        {
            RequestorName = "Alice Example",
            RequestorId = "alice",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "Updated config request",
            AddressObjects =
            [
                new CreateTicketRequest.CreateAddressObjectRequest
                {
                    Id = -1,
                    Name = "app-server-1",
                    IpHost = "192.0.2.10"
                }
            ],
            ServiceObjects =
            [
                new CreateTicketRequest.CreateServiceObjectRequest
                {
                    Id = -2,
                    Name = "https",
                    Protocol = "tcp",
                    PortStart = 443,
                    PortEnd = 443
                }
            ],
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Action = "accept",
                    SourceObjects = [-1],
                    DestinationObjects = [-1],
                    ServiceObjects = [-2]
                }
            ]
        }, WorkflowTicketCallers.AdminCaller(77));

        Assert.Multiple(() =>
        {
            Assert.That(response.Status, Is.EqualTo("approval"));
            Assert.That(GetVariable(apiConnection.NewTicketVariables, "state"), Is.EqualTo(49));
        });
    }

    /// <summary>
    /// The API initial state is read on every call: a value an administrator changes while the middleware runs
    /// applies to the next ticket without a restart.
    /// </summary>
    [Test]
    public async Task CreateTicket_FollowsAnInitialStateChangedAfterTheServiceStarted()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new WfState { Id = 17, Name = "requested" }, new WfState { Id = 49, Name = "approval" }],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }],
            WorkflowConfigurations =
            [
                CreateWorkflowConfiguration("request-and-approval",
                    CreateWorkflowConfigurationPhase(WorkflowPhases.request, true, 17, 18, 71),
                    CreateWorkflowConfigurationPhase(WorkflowPhases.approval, true, 49, 50, 72))
            ]
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig { ReqApiTicketInitialStateId = 17 });

        CreateTicketResponse before = await service.CreateTicketAsync(CreateBaseRequest("Before the change"), WorkflowTicketCallers.AdminCaller(kTrustedCallerId));
        apiConnection.StoredConfigItems = StoredConfigRows.Of(new GlobalConfig { ReqApiTicketInitialStateId = 49 });
        CreateTicketResponse after = await service.CreateTicketAsync(CreateBaseRequest("After the change"), WorkflowTicketCallers.AdminCaller(kTrustedCallerId));

        Assert.Multiple(() =>
        {
            Assert.That(before.Status, Is.EqualTo("requested"));
            Assert.That(after.Status, Is.EqualTo("approval"));
        });
    }

    /// <summary>
    /// The actions of the initial state work with the settings read for the call: "Create implementation tasks" plans
    /// an access task without gateways with the path analysis algorithm and the designated zone matrix stored now,
    /// not with those of the middleware start (#6129), which here would analyse no path at all.
    /// </summary>
    [Test]
    public async Task CreateTicket_InitialActionsPlanWithTheStoredPathAnalysisSettings()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [CreateImplTasksState(17), new WfState { Id = 0, Name = "draft" }],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }],
            WorkflowConfigurations = [CreateWorkflowConfiguration("request-active", CreateWorkflowConfigurationPhase(WorkflowPhases.request, true, 17, 18, 17))]
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig
        {
            ReqApiTicketInitialStateId = 17,
            PathAnalysisAlgorithm = GlobalConst.kPathAnalysisAlgorithmNetworkZoneTree,
            DesignatedZoneMatrixId = kStoredZoneMatrixId
        });

        await service.CreateTicketAsync(CreateAccessRequest("Plan with the stored algorithm"), WorkflowTicketCallers.AdminCaller(kTrustedCallerId));

        Assert.That(apiConnection.ReadZoneMatrixIds, Is.EqualTo(new List<int> { kStoredZoneMatrixId }));
    }

    /// <summary>
    /// Creates a state that creates the implementation tasks of an access request task when it is set.
    /// </summary>
    private static WfState CreateImplTasksState(int stateId)
    {
        return new WfState
        {
            Id = stateId,
            Name = "requested",
            Actions =
            [
                new WfStateActionDataHelper
                {
                    SortOrder = 1,
                    Action = new WfStateAction
                    {
                        Name = "create implementation tasks",
                        ActionType = StateActionTypes.CreateImplTasks.ToString(),
                        Scope = WfObjectScopes.RequestTask.ToString(),
                        TaskType = WfTaskType.access.ToString(),
                        Event = StateActionEvents.OnSet.ToString()
                    }
                }
            ]
        };
    }

    /// <summary>
    /// If the settings cannot be read, a requester gets neither their ticket nor its status: both reads answer 500
    /// without ticket data instead of deciding the visibility with settings that may be outdated.
    /// </summary>
    [Test]
    public async Task TicketReads_AnswerInternalServerErrorToARequesterWhenTheSettingsCannotBeRead()
    {
        WorkflowTicketServiceApiConn apiConnection = CreateVisibilityApiConnection(CreateTicketWithTasksInStates(7, kRestrictedStateId));
        apiConnection.ThrowOnConfigRead = true;
        WorkflowTicketController controller = new(CreateService(apiConnection, new GlobalConfig { ReqVisibilityBased = true }))
        {
            ControllerContext = WorkflowTicketCallers.Caller(kTrustedCallerId, Roles.Requester)
        };

        ActionResult<GetTicketResponse> ticket = await controller.GetTicket(new GetTicketRequest { TicketId = 42 });
        ActionResult<GetTicketStatusResponse> status = await controller.GetTicketStatus(new GetTicketStatusRequest { TicketId = 42 });

        Assert.Multiple(() =>
        {
            Assert.That(ticket.Result, Is.TypeOf<ObjectResult>());
            Assert.That(((ObjectResult)ticket.Result!).StatusCode, Is.EqualTo(StatusCodes.Status500InternalServerError));
            Assert.That(((ObjectResult)ticket.Result!).Value, Is.EqualTo("Internal server error"));
            Assert.That(status.Result, Is.TypeOf<ObjectResult>());
            Assert.That(((ObjectResult)status.Result!).StatusCode, Is.EqualTo(StatusCodes.Status500InternalServerError));
            Assert.That(((ObjectResult)status.Result!).Value, Is.EqualTo("Internal server error"));
        });
    }

    /// <summary>
    /// If the settings cannot be read, no ticket is created with settings that may be outdated.
    /// </summary>
    [Test]
    public async Task CreateTicket_AnswersInternalServerErrorWhenTheSettingsCannotBeRead()
    {
        WorkflowTicketServiceApiConn apiConnection = new() { ThrowOnConfigRead = true };
        WorkflowTicketController controller = new(CreateService(apiConnection, new GlobalConfig { ReqApiTicketInitialStateId = 17 }))
        {
            ControllerContext = WorkflowTicketCallers.Admin()
        };

        ActionResult<CreateTicketResponse> result = await controller.CreateTicket(CreateBaseRequest("Settings unreadable"));

        Assert.Multiple(() =>
        {
            Assert.That(result.Result, Is.TypeOf<ObjectResult>());
            Assert.That(((ObjectResult)result.Result!).StatusCode, Is.EqualTo(StatusCodes.Status500InternalServerError));
            Assert.That(apiConnection.LastTicketWriter, Is.Null);
        });
    }

    /// <summary>
    /// Whether the workflow is visibility based is read on every call, so switching it on narrows the next answer.
    /// </summary>
    [Test]
    public async Task GetTicketAsync_FollowsAVisibilitySettingChangedAfterTheServiceStarted()
    {
        WorkflowTicketServiceApiConn apiConnection = CreateVisibilityApiConnection(CreateTicketWithTasksInStates(7, kRestrictedStateId));
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig { ReqVisibilityBased = false });

        GetTicketResponse? before = await service.GetTicketAsync(42, null, WorkflowTicketCallers.RequesterCaller(kTrustedCallerId));
        apiConnection.StoredConfigItems = StoredConfigRows.Of(new GlobalConfig { ReqVisibilityBased = true });
        GetTicketResponse? after = await service.GetTicketAsync(42, null, WorkflowTicketCallers.RequesterCaller(kTrustedCallerId));

        Assert.Multiple(() =>
        {
            Assert.That(before?.Tasks, Has.Count.EqualTo(2));
            Assert.That(after?.Tasks.Select(task => task.Id).ToList(), Is.EqualTo(new List<long> { 1 }));
        });
    }

    [Test]
    public async Task CreateTicket_UsesFirstActivePhaseWhenRequestIsInactive()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States =
            [
                new WfState { Id = 1, Name = "request" },
                new WfState { Id = 11, Name = "approval" }
            ],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }],
            WorkflowConfigurations =
            [
                CreateWorkflowConfiguration("approval-active",
                    CreateWorkflowConfigurationPhase(WorkflowPhases.request, false, 1, 2, 21),
                    CreateWorkflowConfigurationPhase(WorkflowPhases.approval, true, 11, 12, 22))
            ]
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig());

        CreateTicketResponse response = await service.CreateTicketAsync(CreateBaseRequest("Approval phase request"), WorkflowTicketCallers.AdminCaller(77));

        Assert.Multiple(() =>
        {
            Assert.That(response.Status, Is.EqualTo("approval"));
            Assert.That(GetVariable(apiConnection.NewTicketVariables, "state"), Is.EqualTo(11));
            Assert.That(apiConnection.CreatedTicket, Is.Not.Null);
            Assert.That(apiConnection.CreatedTicket!.StateId, Is.EqualTo(11));
        });
    }

    [Test]
    public async Task CreateTicket_RejectsWhenNoActiveWorkflowPhaseExists()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States =
            [
                new WfState { Id = 1, Name = "request" },
                new WfState { Id = 11, Name = "approval" }
            ],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }],
            WorkflowConfigurations =
            [
                CreateWorkflowConfiguration("inactive",
                    CreateWorkflowConfigurationPhase(WorkflowPhases.request, false, 1, 2, 31),
                    CreateWorkflowConfigurationPhase(WorkflowPhases.approval, false, 11, 12, 32))
            ]
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig());

        InvalidOperationException exception = (await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await service.CreateTicketAsync(CreateBaseRequest("Inactive workflow"), WorkflowTicketCallers.AdminCaller(77))))!;

        Assert.That(exception.Message, Does.Contain("No active workflow phase is configured"));
    }

    [Test]
    public async Task CreateTicket_RejectsConfiguredInitialStateWhenConfiguredStateBelongsToInactivePhase()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States =
            [
                new WfState { Id = 1, Name = "request" },
                new WfState { Id = 11, Name = "approval" }
            ],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }],
            WorkflowConfigurations =
            [
                CreateWorkflowConfiguration("approval-active",
                    CreateWorkflowConfigurationPhase(WorkflowPhases.request, false, 1, 2, 41),
                    CreateWorkflowConfigurationPhase(WorkflowPhases.approval, true, 11, 12, 42))
            ]
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig { ReqApiTicketInitialStateId = 1 });

        InvalidOperationException exception = (await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await service.CreateTicketAsync(CreateBaseRequest("Invalid initial state"), WorkflowTicketCallers.AdminCaller(77))))!;

        Assert.That(exception.Message, Does.Contain("does not belong to any active workflow phase"));
    }

    [Test]
    public async Task CreateTicket_RejectsConfiguredInitialStateWhenStateIsUnknown()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States =
            [
                new WfState { Id = 11, Name = "approval" }
            ],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }]
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig { ReqApiTicketInitialStateId = 17 });

        InvalidOperationException exception = (await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await service.CreateTicketAsync(new CreateTicketRequest
            {
                RequestorName = "Alice Example",
                RequestorId = "alice",
                RuleContactName = "Bob Approver",
                RuleContactId = "bob",
                Title = "Unknown state request",
                AddressObjects =
                [
                    new CreateTicketRequest.CreateAddressObjectRequest
                    {
                        Id = -1,
                        Name = "app-server-1",
                        IpHost = "192.0.2.10"
                    }
                ],
                ServiceObjects =
                [
                    new CreateTicketRequest.CreateServiceObjectRequest
                    {
                        Id = -2,
                        Name = "https",
                        Protocol = "tcp",
                        PortStart = 443,
                        PortEnd = 443
                    }
                ],
                Rules =
                [
                    new CreateTicketRequest.CreateTicketRuleRequest
                    {
                        Action = "accept",
                        SourceObjects = [-1],
                        DestinationObjects = [-1],
                        ServiceObjects = [-2]
                    }
                ]
            }, WorkflowTicketCallers.AdminCaller(77))))!;

        Assert.That(exception.Message, Does.Contain("does not exist in the current state list"));
    }

    [Test]
    public async Task CreateTicket_RejectsConfiguredInitialStateWhenMultipleActivePhasesMatch()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States =
            [
                new WfState { Id = 17, Name = "shared-state" },
                new WfState { Id = 20, Name = "fallback" }
            ],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }],
            WorkflowConfigurations =
            [
                CreateWorkflowConfiguration("overlap",
                    CreateWorkflowConfigurationPhase(WorkflowPhases.request, false, 1, 2, 51),
                    CreateWorkflowConfigurationPhase(WorkflowPhases.approval, true, 10, 20, 52),
                    CreateWorkflowConfigurationPhase(WorkflowPhases.planning, true, 15, 25, 53))
            ]
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig { ReqApiTicketInitialStateId = 17 });

        InvalidOperationException exception = (await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await service.CreateTicketAsync(CreateBaseRequest("Overlapping phase request"), WorkflowTicketCallers.AdminCaller(77))))!;

        Assert.That(exception.Message, Does.Contain("matches multiple active workflow phases"));
    }

    [Test]
    public async Task CreateTicket_MapsDropActionToConfiguredRuleActionId()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new WfState { Id = 0, Name = "draft" }],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }],
            RuleActions =
            [
                new RuleAction { Id = 1, Name = "accept", Allowed = true },
                new RuleAction { Id = 2, Name = "drop", Allowed = false }
            ]
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig());

        CreateTicketResponse response = await service.CreateTicketAsync(new CreateTicketRequest
        {
            RequestorName = "Alice Example",
            RequestorId = "alice",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "Drop blocked traffic",
            AddressObjects =
            [
                new CreateTicketRequest.CreateAddressObjectRequest
                {
                    Id = -1,
                    Name = "app-server-1",
                    IpHost = "192.0.2.10"
                }
            ],
            ServiceObjects =
            [
                new CreateTicketRequest.CreateServiceObjectRequest
                {
                    Id = -2,
                    Name = "https",
                    Protocol = "tcp",
                    PortStart = 443,
                    PortEnd = 443
                }
            ],
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Action = "drop",
                    SourceObjects = [-1],
                    DestinationObjects = [-1],
                    ServiceObjects = [-2]
                }
            ]
        }, WorkflowTicketCallers.AdminCaller(77));

        Assert.Multiple(() =>
        {
            Assert.That(response.Status, Is.EqualTo("draft"));
            Assert.That(apiConnection.LastTicketWriter, Is.Not.Null);
            Assert.That(apiConnection.LastTicketWriter!.Tasks, Has.Count.EqualTo(3));
            Assert.That(apiConnection.LastTicketWriter.Tasks.Single(task => task.TaskType == WfTaskType.access.ToString()).RuleAction, Is.EqualTo(2));
        });
    }

    [Test]
    public async Task CreateTicket_AllowsGroupCreateTasks()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new WfState { Id = 0, Name = "draft" }],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }],
            RuleActions = [new RuleAction { Id = 1, Name = "accept", Allowed = true }]
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig());

        CreateTicketResponse response = await service.CreateTicketAsync(new CreateTicketRequest
        {
            RequestorName = "Alice Example",
            RequestorId = "alice",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "Grouped request",
            AddressObjects =
            [
                new CreateTicketRequest.CreateAddressObjectRequest
                {
                    Id = -1,
                    Name = "app-server-1",
                    IpHost = "192.0.2.10"
                }
            ],
            ServiceObjects =
            [
                new CreateTicketRequest.CreateServiceObjectRequest
                {
                    Id = -2,
                    Name = "https",
                    Protocol = "tcp",
                    PortStart = 443,
                    PortEnd = 443
                }
            ],
            AddressGroups =
            [
                new CreateTicketRequest.CreateAddressGroupRequest
                {
                    Id = -3,
                    Name = "app-servers",
                    MemberIds = [-1]
                }
            ],
            ServiceGroups =
            [
                new CreateTicketRequest.CreateServiceGroupRequest
                {
                    Id = -4,
                    Name = "web-services",
                    MemberIds = [-2]
                }
            ],
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Action = "accept",
                    SourceGroups = [-3],
                    DestinationGroups = [-3],
                    ServiceGroups = [-4]
                }
            ]
        }, WorkflowTicketCallers.AdminCaller(77));

        Assert.Multiple(() =>
        {
            Assert.That(response.Status, Is.EqualTo("draft"));
            Assert.That(apiConnection.LastTicketWriter, Is.Not.Null);
            Assert.That(apiConnection.LastTicketWriter!.Tasks, Has.Count.EqualTo(5));
            Assert.That(apiConnection.LastTicketWriter.Tasks.Count(task => task.TaskType == WfTaskType.object_create.ToString()), Is.EqualTo(2));
            Assert.That(apiConnection.LastTicketWriter.Tasks[2].TaskType, Is.EqualTo(WfTaskType.group_create.ToString()));
            Assert.That(apiConnection.LastTicketWriter.Tasks[2].GetAddInfoValue(AdditionalInfoKeys.GrpName), Is.EqualTo("app-servers"));
            Assert.That(apiConnection.LastTicketWriter.Tasks[3].TaskType, Is.EqualTo(WfTaskType.group_create.ToString()));
            Assert.That(apiConnection.LastTicketWriter.Tasks[3].GetAddInfoValue(AdditionalInfoKeys.GrpName), Is.EqualTo("web-services"));
            Assert.That(apiConnection.LastTicketWriter.Tasks[4].TaskType, Is.EqualTo(WfTaskType.access.ToString()));
        });
    }

    [Test]
    public async Task CreateTicket_UsesStoredTaskSortConfigWhenValid()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new WfState { Id = 0, Name = "draft" }],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }],
            RuleActions = [new RuleAction { Id = 1, Name = "accept", Allowed = true }]
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig
        {
            ReqCreateRequestTaskSortConfig = """
                {"group_create_priority":1,"group_modify_add_priority":2,"access_priority":0,"rule_modify_priority":3,"rule_delete_priority":4,"group_modify_remove_priority":5,"group_delete_priority":6,"allow_task_split":true}
                """
        });

        CreateTicketResponse response = await service.CreateTicketAsync(new CreateTicketRequest
        {
            RequestorName = "Alice Example",
            RequestorId = "alice",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "Sorted request",
            AddressObjects =
            [
                new CreateTicketRequest.CreateAddressObjectRequest
                {
                    Id = -1,
                    Name = "app-server-1",
                    IpHost = "192.0.2.10"
                }
            ],
            ServiceObjects =
            [
                new CreateTicketRequest.CreateServiceObjectRequest
                {
                    Id = -2,
                    Name = "https",
                    Protocol = "tcp",
                    PortStart = 443,
                    PortEnd = 443
                }
            ],
            AddressGroups =
            [
                new CreateTicketRequest.CreateAddressGroupRequest
                {
                    Id = -3,
                    Name = "app-servers",
                    MemberIds = [-1]
                }
            ],
            ServiceGroups =
            [
                new CreateTicketRequest.CreateServiceGroupRequest
                {
                    Id = -4,
                    Name = "web-services",
                    MemberIds = [-2]
                }
            ],
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Action = "accept",
                    SourceGroups = [-3],
                    DestinationGroups = [-3],
                    ServiceGroups = [-4]
                }
            ],
            Options = new CreateTicketRequest.CreateTicketOptions { SortTasks = true }
        }, WorkflowTicketCallers.AdminCaller(77));

        Assert.Multiple(() =>
        {
            Assert.That(response.Status, Is.EqualTo("draft"));
            Assert.That(apiConnection.LastTicketWriter, Is.Not.Null);
            Assert.That(apiConnection.LastTicketWriter!.Tasks, Has.Count.EqualTo(5));
            Assert.That(apiConnection.LastTicketWriter.Tasks[0].TaskType, Is.EqualTo(WfTaskType.object_create.ToString()));
            Assert.That(apiConnection.LastTicketWriter.Tasks[1].TaskType, Is.EqualTo(WfTaskType.object_create.ToString()));
            Assert.That(apiConnection.LastTicketWriter.Tasks[2].TaskType, Is.EqualTo(WfTaskType.access.ToString()));
            Assert.That(apiConnection.LastTicketWriter.Tasks[3].TaskType, Is.EqualTo(WfTaskType.group_create.ToString()));
            Assert.That(apiConnection.LastTicketWriter.Tasks[4].TaskType, Is.EqualTo(WfTaskType.group_create.ToString()));
        });
    }

    [Test]
    public async Task CreateTicket_FallsBackToDefaultTaskSortConfigWhenStoredConfigIsInvalid()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new WfState { Id = 0, Name = "draft" }],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }],
            RuleActions = [new RuleAction { Id = 1, Name = "accept", Allowed = true }]
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig
        {
            ReqCreateRequestTaskSortConfig = "{not valid json"
        });

        CreateTicketResponse response = await service.CreateTicketAsync(new CreateTicketRequest
        {
            RequestorName = "Alice Example",
            RequestorId = "alice",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "Fallback request",
            AddressObjects =
            [
                new CreateTicketRequest.CreateAddressObjectRequest
                {
                    Id = -1,
                    Name = "app-server-1",
                    IpHost = "192.0.2.10"
                }
            ],
            ServiceObjects =
            [
                new CreateTicketRequest.CreateServiceObjectRequest
                {
                    Id = -2,
                    Name = "https",
                    Protocol = "tcp",
                    PortStart = 443,
                    PortEnd = 443
                }
            ],
            AddressGroups =
            [
                new CreateTicketRequest.CreateAddressGroupRequest
                {
                    Id = -3,
                    Name = "app-servers",
                    MemberIds = [-1]
                }
            ],
            ServiceGroups =
            [
                new CreateTicketRequest.CreateServiceGroupRequest
                {
                    Id = -4,
                    Name = "web-services",
                    MemberIds = [-2]
                }
            ],
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Action = "accept",
                    SourceGroups = [-3],
                    DestinationGroups = [-3],
                    ServiceGroups = [-4]
                }
            ],
            Options = new CreateTicketRequest.CreateTicketOptions { SortTasks = true }
        }, WorkflowTicketCallers.AdminCaller(77));

        Assert.Multiple(() =>
        {
            Assert.That(response.Status, Is.EqualTo("draft"));
            Assert.That(apiConnection.LastTicketWriter, Is.Not.Null);
            Assert.That(apiConnection.LastTicketWriter!.Tasks, Has.Count.EqualTo(5));
            Assert.That(apiConnection.LastTicketWriter.Tasks[0].TaskType, Is.EqualTo(WfTaskType.object_create.ToString()));
            Assert.That(apiConnection.LastTicketWriter.Tasks[1].TaskType, Is.EqualTo(WfTaskType.object_create.ToString()));
            Assert.That(apiConnection.LastTicketWriter.Tasks[2].TaskType, Is.EqualTo(WfTaskType.group_create.ToString()));
            Assert.That(apiConnection.LastTicketWriter.Tasks[3].TaskType, Is.EqualTo(WfTaskType.group_create.ToString()));
            Assert.That(apiConnection.LastTicketWriter.Tasks[4].TaskType, Is.EqualTo(WfTaskType.access.ToString()));
        });
    }

    [Test]
    public async Task CreateTicket_UsesAuthenticatedRequesterAndStoresPayloadRequesterMetadata()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new WfState { Id = 0, Name = "draft" }],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }],
            Owners = [new FwoOwner { Id = 42, Name = "Finance" }]
        };
        WorkflowTicketController controller = new(CreateService(apiConnection, new GlobalConfig()));
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim("x-hasura-user-id", "77"),
                        new Claim(ClaimTypes.Role, Roles.Admin),
                        new Claim(ClaimTypes.Name, "Trusted Requester"),
                        new Claim("x-hasura-uuid", "uid=trusted,dc=fworch,dc=internal")
                    ],
                    "test"))
            }
        };

        ActionResult<CreateTicketResponse> result = await controller.CreateTicket(new CreateTicketRequest
        {
            RequestorName = "Payload Requester",
            RequestorId = "payload-requester",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "Allow HTTPS to app server",
            AddressObjects =
            [
                new CreateTicketRequest.CreateAddressObjectRequest
                {
                    Id = -1,
                    Name = "app-server-1",
                    IpHost = "192.0.2.10"
                }
            ],
            ServiceObjects =
            [
                new CreateTicketRequest.CreateServiceObjectRequest
                {
                    Id = -2,
                    Name = "https",
                    Protocol = "tcp",
                    PortStart = 443,
                    PortEnd = 443
                }
            ],
            AddressGroups =
            [
                new CreateTicketRequest.CreateAddressGroupRequest
                {
                    Id = -3,
                    Name = "app-servers",
                    MemberIds = [-1]
                }
            ],
            ServiceGroups =
            [
                new CreateTicketRequest.CreateServiceGroupRequest
                {
                    Id = -4,
                    Name = "web-services",
                    MemberIds = [-2]
                }
            ],
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Action = "accept",
                    OwnerId = 42,
                    SourceGroups = [-3],
                    DestinationGroups = [-3],
                    ServiceGroups = [-4]
                }
            ]
        });

        Assert.Multiple(() =>
        {
            Assert.That(result.Result, Is.TypeOf<OkObjectResult>());
            CreateTicketResponse response = (CreateTicketResponse)((OkObjectResult)result.Result!).Value!;
            Assert.That(response.Status, Is.EqualTo("draft"));
            Assert.That(response.TicketId, Is.EqualTo(100));
            Assert.That(apiConnection.LastTicketWriter, Is.Not.Null);
            Assert.That(apiConnection.LastTicketWriter!.Tasks, Has.Count.EqualTo(5));
            Assert.That(apiConnection.CreatedTicket!.Requester?.DbId, Is.EqualTo(77));
            Assert.That(apiConnection.CreatedTicket.AdditionalInfo, Does.Contain("\"requestorName\":\"Payload Requester\""));
            Assert.That(apiConnection.CreatedTicket.AdditionalInfo, Does.Contain("\"requestorId\":\"payload-requester\""));
            Assert.That(apiConnection.CreatedTicket.AdditionalInfo, Does.Contain("\"requestContactName\":\"Bob Approver\""));
            Assert.That(apiConnection.CreatedTicket.AdditionalInfo, Does.Contain("\"requestContactId\":\"bob\""));
            Assert.That(apiConnection.CreatedTicket.GetAdditionalInfoValue(AdditionalInfoKeys.ActualRequester), Is.EqualTo("uid=trusted,dc=fworch,dc=internal"));
            Assert.That(apiConnection.LastTicketWriter.Tasks[0].GetAddInfoValue(AdditionalInfoKeys.RequestorName), Is.Empty);
            Assert.That(apiConnection.LastTicketWriter.Tasks[0].GetAddInfoValue(AdditionalInfoKeys.ActualRequester), Is.Empty);
            Assert.That(apiConnection.LastTicketWriter.Tasks[2].GetAddInfoValue(AdditionalInfoKeys.RequestContactName), Is.Empty);
            Assert.That(apiConnection.CreatedTicket.Tasks.Single(task => task.TaskType == WfTaskType.access.ToString()).Owners, Has.Count.EqualTo(1));
            Assert.That(apiConnection.CreatedTicket.Tasks.Single(task => task.TaskType == WfTaskType.access.ToString()).Owners[0].Owner.Id, Is.EqualTo(42));
            Assert.That(apiConnection.LastTicketWriter!.Tasks.Single(task => task.TaskType == WfTaskType.access.ToString()).Owners.WfOwnerList, Has.Count.EqualTo(1));
            Assert.That(apiConnection.LastTicketWriter.Tasks.Single(task => task.TaskType == WfTaskType.access.ToString()).Owners.WfOwnerList[0].OwnerId, Is.EqualTo(42));
        });
    }

    [Test]
    public async Task CreateTicket_UsesMatrixLowestInputStateWhenInitialStateIsUnset()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States =
            [
                new WfState { Id = 3, Name = "open" },
                new WfState { Id = 17, Name = "requested" }
            ],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }],
            WorkflowConfigurations =
            [
                new WorkflowConfiguration
                {
                    Id = 1,
                    Name = "default",
                    Phases =
                    [
                        new WorkflowConfigurationPhase
                        {
                            TaskType = WfTaskType.master.ToString(),
                            Phase = WorkflowPhases.request.ToString(),
                            PhaseMatrix = new StateMatrixPhase
                            {
                                Id = 11,
                                Name = "request",
                                Phase = WorkflowPhases.request.ToString(),
                                Active = true,
                                LowestInputState = 3,
                                LowestStartState = 3,
                                LowestEndState = 17
                            }
                        }
                    ]
                }
            ]
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig());

        CreateTicketResponse response = await service.CreateTicketAsync(new CreateTicketRequest
        {
            RequestorName = "Alice Example",
            RequestorId = "alice",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "Unset state request",
            AddressObjects =
            [
                new CreateTicketRequest.CreateAddressObjectRequest
                {
                    Id = -1,
                    Name = "app-server-1",
                    IpHost = "192.0.2.10"
                }
            ],
            ServiceObjects =
            [
                new CreateTicketRequest.CreateServiceObjectRequest
                {
                    Id = -2,
                    Name = "https",
                    Protocol = "tcp",
                    PortStart = 443,
                    PortEnd = 443
                }
            ],
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Action = "accept",
                    SourceObjects = [-1],
                    DestinationObjects = [-1],
                    ServiceObjects = [-2]
                }
            ]
        }, WorkflowTicketCallers.AdminCaller(77));

        Assert.Multiple(() =>
        {
            Assert.That(response.Status, Is.EqualTo("open"));
            Assert.That(response.TicketId, Is.EqualTo(100));
            Assert.That(GetVariable(apiConnection.NewTicketVariables, "state"), Is.EqualTo(3));
            Assert.That(apiConnection.SentQueries, Does.Contain(RequestQueries.getActiveStateMatrixConfiguration));
        });
    }

    [Test]
    public async Task CreateTicket_ReturnsConfiguredInitialStateFromController()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States =
            [
                new WfState { Id = 17, Name = "requested" },
                new WfState { Id = 0, Name = "draft" }
            ],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }],
            WorkflowConfigurations =
            [
                CreateWorkflowConfiguration("request-active",
                    CreateWorkflowConfigurationPhase(WorkflowPhases.request, true, 17, 18, 17))
            ]
        };
        WorkflowTicketController controller = new(CreateService(apiConnection, new GlobalConfig { ReqApiTicketInitialStateId = 17 }));
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = CreateTrustedRequesterPrincipal() }
        };

        ActionResult<CreateTicketResponse> result = await controller.CreateTicket(new CreateTicketRequest
        {
            RequestorName = "Alice Example",
            RequestorId = "alice",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "Configured state request",
            AddressObjects =
            [
                new CreateTicketRequest.CreateAddressObjectRequest
                {
                    Id = -1,
                    Name = "app-server-1",
                    IpHost = "192.0.2.10"
                }
            ],
            ServiceObjects =
            [
                new CreateTicketRequest.CreateServiceObjectRequest
                {
                    Id = -2,
                    Name = "https",
                    Protocol = "tcp",
                    PortStart = 443,
                    PortEnd = 443
                }
            ],
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Action = "accept",
                    SourceObjects = [-1],
                    DestinationObjects = [-1],
                    ServiceObjects = [-2]
                }
            ]
        });

        Assert.Multiple(() =>
        {
            Assert.That(result.Result, Is.TypeOf<OkObjectResult>());
            CreateTicketResponse response = (CreateTicketResponse)((OkObjectResult)result.Result!).Value!;
            Assert.That(response.Status, Is.EqualTo("requested"));
            Assert.That(response.TicketId, Is.EqualTo(100));
            Assert.That(apiConnection.LastTicketWriter, Is.Not.Null);
            Assert.That(GetVariable(apiConnection.NewTicketVariables, "state"), Is.EqualTo(17));
            Assert.That(apiConnection.CreatedTicket, Is.Not.Null);
            Assert.That(apiConnection.CreatedTicket!.Id, Is.EqualTo(100));
        });
    }

    [Test]
    public async Task CreateTicket_LogsTheAuthenticatedCallerAsChanger()
    {
        WorkflowTicketServiceApiConn apiConnection = CreatePromotingApiConn();
        WorkflowTicketController controller = new(CreateService(apiConnection, new GlobalConfig { ReqApiTicketInitialStateId = 17 }));
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = CreateTrustedRequesterPrincipal() }
        };

        ActionResult<CreateTicketResponse> result = await controller.CreateTicket(CreateAccessRequest("Caller attributed request"));

        Assert.Multiple(() =>
        {
            Assert.That(result.Result, Is.TypeOf<OkObjectResult>());
            Assert.That(apiConnection.AddHistoryEntryCallCount, Is.GreaterThan(0));
            Assert.That(GetVariable(apiConnection.LastHistoryVariables, "changer"), Is.EqualTo("trusted-caller"));
        });
    }

    [Test]
    public async Task CreateTicket_LogsTheMiddlewareServerAsChangerWhenTheCallerIsUnknown()
    {
        WorkflowTicketServiceApiConn apiConnection = CreatePromotingApiConn();
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig { ReqApiTicketInitialStateId = 17 });

        await service.CreateTicketAsync(CreateAccessRequest("Unattributed request"), WorkflowTicketCallers.AdminCaller(77));

        Assert.Multiple(() =>
        {
            Assert.That(apiConnection.AddHistoryEntryCallCount, Is.GreaterThan(0));
            Assert.That(GetVariable(apiConnection.LastHistoryVariables, "changer"), Is.EqualTo(Roles.MiddlewareServer));
        });
    }

    [Test]
    public async Task CreateTicket_LogsTheAuthenticatedCallerIdAsChangerId()
    {
        WorkflowTicketServiceApiConn apiConnection = CreatePromotingApiConn();
        WorkflowTicketController controller = new(CreateService(apiConnection, new GlobalConfig { ReqApiTicketInitialStateId = 17 }));
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = CreateTrustedRequesterPrincipal() }
        };

        ActionResult<CreateTicketResponse> result = await controller.CreateTicket(CreateAccessRequest("Caller attributed request"));

        Assert.Multiple(() =>
        {
            Assert.That(result.Result, Is.TypeOf<OkObjectResult>());
            Assert.That(apiConnection.AddHistoryEntryCallCount, Is.GreaterThan(0));
            // the middleware-server role has no changer_id preset, so the caller id has to be written explicitly
            Assert.That(apiConnection.LastHistoryQuery, Is.EqualTo(ModellingQueries.addHistoryEntryAsService));
            Assert.That(GetVariable(apiConnection.LastHistoryVariables, "changerId"), Is.EqualTo(kTrustedCallerId));
        });
    }

    [Test]
    public async Task CreateTicket_LeavesTheChangerIdEmptyWhenTheCallerIsUnknown()
    {
        WorkflowTicketServiceApiConn apiConnection = CreatePromotingApiConn();
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig { ReqApiTicketInitialStateId = 17 });

        await service.CreateTicketAsync(CreateAccessRequest("Unattributed request"), WorkflowTicketCallers.AdminCaller(kTrustedCallerId));

        Assert.Multiple(() =>
        {
            Assert.That(apiConnection.AddHistoryEntryCallCount, Is.GreaterThan(0));
            // the id is the requester supplied by the internal caller, not the user who made the change
            Assert.That(GetVariable(apiConnection.LastHistoryVariables, "changerId"), Is.Null);
        });
    }

    [Test]
    public async Task CreateTicket_ReturnsInternalServerErrorWhenConfiguredInitialStateIsMissing()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new() { Id = 0, Name = "draft" }],
            Protocols = [new() { Id = 6, Name = "tcp" }]
        };
        WorkflowTicketController controller = new(CreateService(apiConnection, new GlobalConfig { ReqApiTicketInitialStateId = 17 }));
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = CreateTrustedRequesterPrincipal() }
        };

        ActionResult<CreateTicketResponse> result = await controller.CreateTicket(new CreateTicketRequest
        {
            RequestorName = "Alice Example",
            RequestorId = "alice",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "Missing configured state",
            AddressObjects =
            [
                new CreateTicketRequest.CreateAddressObjectRequest
                {
                    Id = -1,
                    Name = "app-server-1",
                    IpHost = "192.0.2.10"
                }
            ],
            ServiceObjects =
            [
                new CreateTicketRequest.CreateServiceObjectRequest
                {
                    Id = -2,
                    Name = "https",
                    Protocol = "tcp",
                    PortStart = 443,
                    PortEnd = 443
                }
            ],
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Action = "accept",
                    SourceObjects = [-1],
                    DestinationObjects = [-1],
                    ServiceObjects = [-2]
                }
            ]
        });

        Assert.Multiple(() =>
        {
            Assert.That(result.Result, Is.TypeOf<ObjectResult>());
            ObjectResult errorResult = (ObjectResult)result.Result!;
            Assert.That(errorResult.StatusCode, Is.EqualTo(StatusCodes.Status500InternalServerError));
            Assert.That(errorResult.Value, Is.EqualTo("Internal server error"));
            Assert.That(apiConnection.LastTicketWriter, Is.Null);
        });
    }

    [Test]
    public async Task CreateTicket_ReturnsSuccessWhenWorkflowActionsFail()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States =
            [
                new WfState
                {
                    Id = 17,
                    Name = "requested",
                    Actions =
                    [
                        new()
                        {
                            SortOrder = 1,
                            Action = new WfStateAction
                            {
                                Name = "broken add approval",
                                ActionType = StateActionTypes.AddApproval.ToString(),
                                Scope = WfObjectScopes.Ticket.ToString(),
                                Event = StateActionEvents.OnSet.ToString(),
                                ExternalParams = "{invalid"
                            }
                        }
                    ]
                },
                new WfState { Id = 0, Name = "draft" }
            ],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }],
            WorkflowConfigurations =
            [
                CreateWorkflowConfiguration("request-active",
                    CreateWorkflowConfigurationPhase(WorkflowPhases.request, true, 17, 18, 17))
            ]
        };
        WorkflowTicketController controller = new(CreateService(apiConnection, new GlobalConfig { ReqApiTicketInitialStateId = 17 }));
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim("x-hasura-user-id", "77"),
                        new Claim(ClaimTypes.Role, Roles.Admin),
                        new Claim(ClaimTypes.Name, "Trusted Requester"),
                        new Claim("x-hasura-uuid", "uid=trusted,dc=fworch,dc=internal")
                    ],
                    "test"))
            }
        };

        ActionResult<CreateTicketResponse> result = await controller.CreateTicket(new CreateTicketRequest
        {
            RequestorName = "Alice Example",
            RequestorId = "alice",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "Configured state request",
            AddressObjects =
            [
                new CreateTicketRequest.CreateAddressObjectRequest
                {
                    Id = -1,
                    Name = "app-server-1",
                    IpHost = "192.0.2.10"
                }
            ],
            ServiceObjects =
            [
                new CreateTicketRequest.CreateServiceObjectRequest
                {
                    Id = -2,
                    Name = "https",
                    Protocol = "tcp",
                    PortStart = 443,
                    PortEnd = 443
                }
            ],
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Action = "accept",
                    SourceObjects = [-1],
                    DestinationObjects = [-1],
                    ServiceObjects = [-2]
                }
            ]
        });

        Assert.Multiple(() =>
        {
            Assert.That(result.Result, Is.TypeOf<OkObjectResult>());
            CreateTicketResponse response = (CreateTicketResponse)((OkObjectResult)result.Result!).Value!;
            Assert.That(response.Status, Is.EqualTo("requested"));
            Assert.That(response.TicketId, Is.EqualTo(100));
            Assert.That(apiConnection.CreatedTicket, Is.Not.Null);
            Assert.That(apiConnection.CreatedTicket!.StateId, Is.EqualTo(17));
        });
    }

    [Test]
    public async Task CreateTicket_UsesNumericProtocolIdWhenConfiguredProtocolExists()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new() { Id = 0, Name = "draft" }],
            Protocols =
            [
                new() { Id = 6, Name = "tcp" },
                new() { Id = 17, Name = "udp" }
            ]
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig());

        CreateTicketResponse response = await service.CreateTicketAsync(new CreateTicketRequest
        {
            RequestorName = "Alice Example",
            RequestorId = "alice",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "Numeric protocol request",
            AddressObjects =
            [
                new CreateTicketRequest.CreateAddressObjectRequest
                {
                    Id = -1,
                    Name = "app-server-1",
                    IpHost = "192.0.2.10"
                }
            ],
            ServiceObjects =
            [
                new CreateTicketRequest.CreateServiceObjectRequest
                {
                    Id = -2,
                    Name = "https",
                    Protocol = "17",
                    PortStart = 443,
                    PortEnd = 443
                }
            ],
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Action = "accept",
                    SourceObjects = [-1],
                    DestinationObjects = [-1],
                    ServiceObjects = [-2]
                }
            ]
        }, WorkflowTicketCallers.AdminCaller(77));

        Assert.Multiple(() =>
        {
            Assert.That(response.Status, Is.EqualTo("draft"));
            Assert.That(apiConnection.LastTicketWriter, Is.Not.Null);
            Assert.That(apiConnection.LastTicketWriter!.Tasks, Has.Count.EqualTo(3));
            Assert.That(apiConnection.LastTicketWriter.Tasks.Single(task => task.TaskType == WfTaskType.access.ToString())
                .Elements.WfElementList[2].ProtoId, Is.EqualTo(17));
        });
    }

    [Test]
    public async Task CreateTicket_ReturnsBadRequestForZeroEntityId()
    {
        WorkflowTicketController controller = new(CreateService(new WorkflowTicketServiceApiConn
        {
            States = [new() { Id = 0, Name = "draft" }],
            Protocols = [new() { Id = 6, Name = "tcp" }]
        }, new GlobalConfig()));
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = CreateTrustedRequesterPrincipal() }
        };

        ActionResult<CreateTicketResponse> result = await controller.CreateTicket(new CreateTicketRequest
        {
            RequestorName = "Payload Requester",
            RequestorId = "payload-requester",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "Invalid entity id request",
            AddressObjects =
            [
                new CreateTicketRequest.CreateAddressObjectRequest
                {
                    Id = 0,
                    Name = "app-server-1",
                    IpHost = "192.0.2.10"
                }
            ],
            ServiceObjects =
            [
                new CreateTicketRequest.CreateServiceObjectRequest
                {
                    Id = -2,
                    Name = "https",
                    Protocol = "tcp",
                    PortStart = 443,
                    PortEnd = 443
                }
            ],
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Action = "accept",
                    SourceObjects = [-1],
                    DestinationObjects = [-1],
                    ServiceObjects = [-2]
                }
            ]
        });

        Assert.Multiple(() =>
        {
            Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(GetValidationResponse(result).Errors[0].Message, Does.Contain("non-zero integer"));
        });
    }

    [Test]
    public async Task CreateTicket_ReturnsBadRequestForDuplicateEntityId()
    {
        WorkflowTicketController controller = new(CreateService(new WorkflowTicketServiceApiConn
        {
            States = [new() { Id = 0, Name = "draft" }],
            Protocols = [new() { Id = 6, Name = "tcp" }]
        }, new GlobalConfig()));
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = CreateTrustedRequesterPrincipal() }
        };

        ActionResult<CreateTicketResponse> result = await controller.CreateTicket(new CreateTicketRequest
        {
            RequestorName = "Payload Requester",
            RequestorId = "payload-requester",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "Duplicate entity request",
            AddressObjects =
            [
                new CreateTicketRequest.CreateAddressObjectRequest
                {
                    Id = -1,
                    Name = "app-server-1",
                    IpHost = "192.0.2.10"
                }
            ],
            ServiceObjects =
            [
                new CreateTicketRequest.CreateServiceObjectRequest
                {
                    Id = -1,
                    Name = "https",
                    Protocol = "tcp",
                    PortStart = 443,
                    PortEnd = 443
                }
            ],
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Action = "accept",
                    SourceObjects = [-1],
                    DestinationObjects = [-1],
                    ServiceObjects = [-1]
                }
            ]
        });

        Assert.Multiple(() =>
        {
            Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(GetValidationResponse(result).Errors[0].Message, Does.Contain("Duplicate request object id -1"));
        });
    }

    [Test]
    public async Task CreateTicket_FallsBackToStateNameWhenExternalStateLookupFails()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new() { Id = 0, Name = "draft" }],
            Protocols = [new() { Id = 6, Name = "tcp" }],
            ExtStateErrors = new List<string> { "external state query failed" }.ToArray()
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig());

        CreateTicketResponse response = await service.CreateTicketAsync(new CreateTicketRequest
        {
            RequestorName = "Alice Example",
            RequestorId = "alice",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "External state fallback request",
            AddressObjects =
            [
                new CreateTicketRequest.CreateAddressObjectRequest
                {
                    Id = -1,
                    Name = "app-server-1",
                    IpHost = "192.0.2.10"
                }
            ],
            ServiceObjects =
            [
                new CreateTicketRequest.CreateServiceObjectRequest
                {
                    Id = -2,
                    Name = "https",
                    Protocol = "tcp",
                    PortStart = 443,
                    PortEnd = 443
                }
            ],
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Action = "accept",
                    SourceObjects = [-1],
                    DestinationObjects = [-1],
                    ServiceObjects = [-2]
                }
            ]
        }, WorkflowTicketCallers.AdminCaller(77));

        Assert.Multiple(() =>
        {
            Assert.That(response.Status, Is.EqualTo("draft"));
            Assert.That(apiConnection.LastTicketWriter, Is.Not.Null);
            Assert.That(apiConnection.SentQueries, Does.Contain(RequestQueries.getExtStates));
        });
    }

    /// <summary>
    /// The actual requester is the caller's Dn, else their login name, and is left out for internal callers
    /// that name no caller.
    /// </summary>
    [TestCase("svc_api", "uid=svc_api,ou=tenant0,ou=operator,ou=user,dc=fworch,dc=internal", "uid=svc_api,ou=tenant0,ou=operator,ou=user,dc=fworch,dc=internal")]
    [TestCase("svc_api", "", "svc_api")]
    [TestCase("svc_api", null, "svc_api")]
    [TestCase(null, null, "")]
    public async Task CreateTicketAsync_StoresTheCallerAsActualRequester(string? callerName, string? callerDn, string expectedActualRequester)
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new WfState { Id = 17, Name = "requested" }],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }],
            WorkflowConfigurations = [CreateWorkflowConfiguration("request-active", CreateWorkflowConfigurationPhase(WorkflowPhases.request, true, 17, 18, 17))]
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig { ReqApiTicketInitialStateId = 17 });

        await service.CreateTicketAsync(CreateBaseRequest("Actual requester"),
            WorkflowTicketCallers.AdminCaller(kTrustedCallerId, callerName ?? "", callerDn ?? ""));

        Assert.Multiple(() =>
        {
            Assert.That(apiConnection.CreatedTicket?.GetAdditionalInfoValue(AdditionalInfoKeys.ActualRequester), Is.EqualTo(expectedActualRequester));
            Assert.That(apiConnection.CreatedTicket?.GetAdditionalInfoValue(AdditionalInfoKeys.RequestorName), Is.EqualTo("Alice Example"));
        });
    }

    /// <summary>
    /// F22: failed status enrichment after persistence must return the saved identity and action outcome.
    /// </summary>
    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public async Task CreateTicket_PreservesSavedResultWhenStatusEnrichmentThrows(bool initialActionsFail, bool stateNamesFail)
    {
        List<WfStateActionDataHelper> actions = initialActionsFail ? [BrokenOnSetTicketAction()] : [];
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new WfState { Id = 17, Name = "requested", Actions = actions }, new WfState { Id = 0, Name = "draft" }],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }],
            WorkflowConfigurations = [CreateWorkflowConfiguration("request-active", CreateWorkflowConfigurationPhase(WorkflowPhases.request, true, 17, 18, 17))],
            ThrowOnStateLookupAfterCreation = stateNamesFail,
            ThrowOnExternalStateLookupAfterCreation = !stateNamesFail
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig { ReqApiTicketInitialStateId = 17 });

        CreateTicketResponse response = await service.CreateTicketAsync(CreateBaseRequest("Status enrichment failure"), WorkflowTicketCallers.AdminCaller(kTrustedCallerId));

        Assert.Multiple(() =>
        {
            Assert.That(response.TicketId, Is.EqualTo(apiConnection.CreatedTicket?.Id).And.GreaterThan(0));
            Assert.That(response.Status, Is.EqualTo("17"));
            Assert.That(response.ActionsStatus, Is.EqualTo(initialActionsFail
                ? WfTicketCreationResult.kActionsFailed : WfTicketCreationResult.kActionsCompleted));
            Assert.That(apiConnection.SentQueries.Count(query => query == RequestQueries.newTicket), Is.EqualTo(1));
        });
    }

    /// <summary>
    /// Status reads must still report unavailable state data instead of treating the read as successful creation.
    /// </summary>
    [Test]
    public async Task GetTicketStatusAsync_ThrowsWhenStateNamesCannotBeLoaded()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            Ticket = new WfTicket { Id = 42, StateId = 17 },
            ThrowOnStateLookup = true
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig());

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.GetTicketStatusAsync(42, WorkflowTicketCallers.AdminCaller()));
    }

    [TestCase("999")]
    [TestCase("-1")]
    [TestCase("ANY")]
    public async Task CreateTicket_ReturnsBadRequestForInvalidProtocol(string protocol)
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new WfState { Id = 0, Name = "draft" }],
            Protocols = [new IpProtocol { Id = -1, Name = "ANY" }, new IpProtocol { Id = 6, Name = "tcp" }]
        };
        WorkflowTicketController controller = new(CreateService(apiConnection, new GlobalConfig()));
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim("x-hasura-user-id", "77"),
                        new Claim(ClaimTypes.Role, Roles.Admin),
                        new Claim(ClaimTypes.Name, "Trusted Requester"),
                        new Claim("x-hasura-uuid", "uid=trusted,dc=fworch,dc=internal")
                    ],
                    "test"))
            }
        };

        ActionResult<CreateTicketResponse> result = await controller.CreateTicket(new CreateTicketRequest
        {
            RequestorName = "Payload Requester",
            RequestorId = "payload-requester",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "Invalid protocol request",
            AddressObjects =
            [
                new CreateTicketRequest.CreateAddressObjectRequest
                {
                    Id = -1,
                    Name = "app-server-1",
                    IpHost = "192.0.2.10"
                }
            ],
            ServiceObjects =
            [
                new CreateTicketRequest.CreateServiceObjectRequest
                {
                    Id = -2,
                    Name = "https",
                    Protocol = protocol,
                    PortStart = 443,
                    PortEnd = 443
                }
            ],
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Action = "accept",
                    SourceObjects = [-1],
                    DestinationObjects = [-1],
                    ServiceObjects = [-2]
                }
            ]
        });

        Assert.Multiple(() =>
        {
            Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(GetValidationResponse(result).Errors[0].Message, Does.Contain("protocol"));
            Assert.That(apiConnection.LastTicketWriter, Is.Null);
        });
    }

    [Test]
    public async Task CreateTicket_ReturnsAllSemanticValidationErrorsTogether()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new WfState { Id = 0, Name = "draft" }],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }]
        };
        WorkflowTicketController controller = new(CreateService(apiConnection, new GlobalConfig()));
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = CreateTrustedRequesterPrincipal() }
        };

        ActionResult<CreateTicketResponse> result = await controller.CreateTicket(new CreateTicketRequest
        {
            RequestorName = "Payload Requester",
            RequestorId = "payload-requester",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "Multiple semantic errors",
            ServiceObjects =
            [
                new CreateTicketRequest.CreateServiceObjectRequest
                {
                    Id = -2,
                    Predicate = "modify",
                    Name = "https",
                    Protocol = "tcp",
                    PortStart = 443,
                    PortEnd = 443
                }
            ],
            ServiceGroups =
            [
                new CreateTicketRequest.CreateServiceGroupRequest
                {
                    Id = -5,
                    Name = "web-services",
                    MemberIds = [-2]
                }
            ],
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Action = "accept",
                    Predicate = "modify",
                    DestinationGroups = [-99]
                }
            ]
        });

        RequestValidationErrorResponse errors = GetValidationResponse(result);
        Assert.Multiple(() =>
        {
            Assert.That(errors.Errors.Select(error => error.Path), Is.EquivalentTo(["serviceObjects[0].predicate", "rules[0].predicate", "rules[0].destinationGroups[0]"]));
            Assert.That(errors.Errors.Select(error => error.Message), Has.Some.EqualTo("not implemented yet"));
            Assert.That(errors.Errors.Select(error => error.Message), Has.Some.Contain("Unknown request object id -99"));
            Assert.That(apiConnection.LastTicketWriter, Is.Null);
        });
    }

    [Test]
    public async Task CreateTicket_ReturnsAllErrorsWithinOneRule()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new WfState { Id = 0, Name = "draft" }],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }]
        };
        WorkflowTicketController controller = new(CreateService(apiConnection, new GlobalConfig()));
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = CreateTrustedRequesterPrincipal() }
        };

        ActionResult<CreateTicketResponse> result = await controller.CreateTicket(new CreateTicketRequest
        {
            RequestorName = "Payload Requester",
            RequestorId = "payload-requester",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "Multiple rule errors",
            AddressObjects =
            [
                new CreateTicketRequest.CreateAddressObjectRequest
                {
                    Id = -1,
                    Name = "app-server-1",
                    IpHost = "192.0.2.10"
                }
            ],
            ServiceObjects =
            [
                new CreateTicketRequest.CreateServiceObjectRequest
                {
                    Id = -2,
                    Name = "https",
                    Protocol = "tcp",
                    PortStart = 443,
                    PortEnd = 443
                }
            ],
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Action = "not-a-rule-action",
                    Logging = "not-a-logging",
                    SourceObjects = [-2],
                    TimeObjectId = -2,
                    OwnerId = 999
                }
            ]
        });

        RequestValidationErrorResponse errors = GetValidationResponse(result);
        Assert.That(errors.Errors.Select(error => error.Path), Is.EquivalentTo(kAllRuleErrorPaths));
    }

    [Test]
    public async Task CreateTicket_DefaultsRuleLoggingToLog()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new WfState { Id = 0, Name = "draft" }],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }]
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig());

        await service.CreateTicketAsync(CreateBaseRequest("Default logging"), WorkflowTicketCallers.AdminCaller(77));

        WfReqTaskWriter accessTask = apiConnection.LastTicketWriter!.Tasks.Single(task => task.TaskType == WfTaskType.access.ToString());
        Assert.Multiple(() =>
        {
            Assert.That(apiConnection.SentQueries, Does.Contain(StmQueries.getTracking));
            Assert.That(accessTask.Tracking, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task CreateTicket_ResolvesRequestedRuleLoggingCaseInsensitive()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new WfState { Id = 0, Name = "draft" }],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }]
        };
        WorkflowTicketService service = CreateService(apiConnection, new GlobalConfig());
        CreateTicketRequest request = CreateBaseRequest("Explicit logging");
        request.Rules[0].Logging = " None ";

        await service.CreateTicketAsync(request, WorkflowTicketCallers.AdminCaller(77));

        WfReqTaskWriter accessTask = apiConnection.LastTicketWriter!.Tasks.Single(task => task.TaskType == WfTaskType.access.ToString());
        Assert.That(accessTask.Tracking, Is.EqualTo(2));
    }

    [Test]
    public async Task CreateTicket_ReturnsBadRequestForUnknownRuleLogging()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new WfState { Id = 0, Name = "draft" }],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }]
        };
        WorkflowTicketController controller = new(CreateService(apiConnection, new GlobalConfig()));
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = CreateTrustedRequesterPrincipal() }
        };
        CreateTicketRequest request = CreateBaseRequest("Unknown logging");
        request.Rules[0].Logging = "verbose";

        ActionResult<CreateTicketResponse> result = await controller.CreateTicket(request);

        RequestValidationErrorResponse errors = GetValidationResponse(result);
        Assert.Multiple(() =>
        {
            Assert.That(errors.Errors.Select(error => error.Path), Is.EquivalentTo(kUnknownLoggingErrorPaths));
            Assert.That(errors.Errors.Single().Message, Does.Contain("Unknown rule logging 'verbose'"));
            Assert.That(apiConnection.LastTicketWriter, Is.Null);
        });
    }

    [Test]
    public async Task CreateTicket_ReturnsBadRequestForUnknownOwnerId()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new WfState { Id = 0, Name = "draft" }],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }],
            Owners = [new FwoOwner { Id = 42, Name = "Finance" }]
        };
        WorkflowTicketController controller = new(CreateService(apiConnection, new GlobalConfig()));
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim("x-hasura-user-id", "77"),
                        new Claim(ClaimTypes.Role, Roles.Admin),
                        new Claim(ClaimTypes.Name, "Trusted Requester"),
                        new Claim("x-hasura-uuid", "uid=trusted,dc=fworch,dc=internal")
                    ],
                    "test"))
            }
        };

        ActionResult<CreateTicketResponse> result = await controller.CreateTicket(new CreateTicketRequest
        {
            RequestorName = "Payload Requester",
            RequestorId = "payload-requester",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "Unknown owner request",
            AddressObjects =
            [
                new CreateTicketRequest.CreateAddressObjectRequest
                {
                    Id = -1,
                    Name = "app-server-1",
                    IpHost = "192.0.2.10"
                }
            ],
            ServiceObjects =
            [
                new CreateTicketRequest.CreateServiceObjectRequest
                {
                    Id = -2,
                    Name = "https",
                    Protocol = "tcp",
                    PortStart = 443,
                    PortEnd = 443
                }
            ],
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Action = "accept",
                    OwnerId = 999,
                    SourceObjects = [-1],
                    DestinationObjects = [-1],
                    ServiceObjects = [-2]
                }
            ]
        });

        Assert.Multiple(() =>
        {
            Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(GetValidationResponse(result).Errors[0].Message, Does.Contain("owner"));
            Assert.That(apiConnection.LastTicketWriter, Is.Null);
        });
    }

    [Test]
    public async Task CreateTicket_ReturnsBadRequestForUnknownTimeObjectId()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new WfState { Id = 0, Name = "draft" }],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }]
        };
        WorkflowTicketController controller = new(CreateService(apiConnection, new GlobalConfig()));
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim("x-hasura-user-id", "77"),
                        new Claim(ClaimTypes.Role, Roles.Admin),
                        new Claim(ClaimTypes.Name, "Trusted Requester"),
                        new Claim("x-hasura-uuid", "uid=trusted,dc=fworch,dc=internal")
                    ],
                    "test"))
            }
        };

        ActionResult<CreateTicketResponse> result = await controller.CreateTicket(new CreateTicketRequest
        {
            RequestorName = "Payload Requester",
            RequestorId = "payload-requester",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "Unknown time object request",
            AddressObjects =
            [
                new CreateTicketRequest.CreateAddressObjectRequest
                {
                    Id = -1,
                    Name = "app-server-1",
                    IpHost = "192.0.2.10"
                }
            ],
            ServiceObjects =
            [
                new CreateTicketRequest.CreateServiceObjectRequest
                {
                    Id = -2,
                    Name = "https",
                    Protocol = "tcp",
                    PortStart = 443,
                    PortEnd = 443
                }
            ],
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Action = "accept",
                    SourceObjects = [-1],
                    DestinationObjects = [-1],
                    ServiceObjects = [-2],
                    TimeObjectId = -99
                }
            ]
        });

        Assert.Multiple(() =>
        {
            Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(GetValidationResponse(result).Errors[0].Message, Does.Contain("time object"));
            Assert.That(apiConnection.LastTicketWriter, Is.Null);
        });
    }

    [Test]
    public async Task CreateTicket_ReturnsBadRequestForWrongKindTimeObjectId()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new WfState { Id = 0, Name = "draft" }],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }]
        };
        WorkflowTicketController controller = new(CreateService(apiConnection, new GlobalConfig()));
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim("x-hasura-user-id", "77"),
                        new Claim(ClaimTypes.Role, Roles.Admin),
                        new Claim(ClaimTypes.Name, "Trusted Requester"),
                        new Claim("x-hasura-uuid", "uid=trusted,dc=fworch,dc=internal")
                    ],
                    "test"))
            }
        };

        ActionResult<CreateTicketResponse> result = await controller.CreateTicket(new CreateTicketRequest
        {
            RequestorName = "Payload Requester",
            RequestorId = "payload-requester",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "Wrong kind time object request",
            AddressObjects =
            [
                new CreateTicketRequest.CreateAddressObjectRequest
                {
                    Id = -1,
                    Name = "app-server-1",
                    IpHost = "192.0.2.10"
                }
            ],
            ServiceObjects =
            [
                new CreateTicketRequest.CreateServiceObjectRequest
                {
                    Id = -2,
                    Name = "https",
                    Protocol = "tcp",
                    PortStart = 443,
                    PortEnd = 443
                }
            ],
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Action = "accept",
                    SourceObjects = [-1],
                    DestinationObjects = [-1],
                    ServiceObjects = [-2],
                    TimeObjectId = -1
                }
            ]
        });

        Assert.Multiple(() =>
        {
            Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(GetValidationResponse(result).Errors[0].Message, Does.Contain("time object"));
            Assert.That(apiConnection.LastTicketWriter, Is.Null);
        });
    }

    [Test]
    public async Task CreateTicket_ReturnsBadRequestForServiceObjectInSourceObjects()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new WfState { Id = 0, Name = "draft" }],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }]
        };
        WorkflowTicketController controller = new(CreateService(apiConnection, new GlobalConfig()));
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim("x-hasura-user-id", "77"),
                        new Claim(ClaimTypes.Role, Roles.Admin),
                        new Claim(ClaimTypes.Name, "Trusted Requester"),
                        new Claim("x-hasura-uuid", "uid=trusted,dc=fworch,dc=internal")
                    ],
                    "test"))
            }
        };

        ActionResult<CreateTicketResponse> result = await controller.CreateTicket(new CreateTicketRequest
        {
            RequestorName = "Payload Requester",
            RequestorId = "payload-requester",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "Wrong source kind request",
            AddressObjects =
            [
                new CreateTicketRequest.CreateAddressObjectRequest
                {
                    Id = -1,
                    Name = "app-server-1",
                    IpHost = "192.0.2.10"
                }
            ],
            ServiceObjects =
            [
                new CreateTicketRequest.CreateServiceObjectRequest
                {
                    Id = -2,
                    Name = "https",
                    Protocol = "tcp",
                    PortStart = 443,
                    PortEnd = 443
                }
            ],
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Action = "accept",
                    SourceObjects = [-2],
                    DestinationObjects = [-1],
                    ServiceObjects = [-2]
                }
            ]
        });

        Assert.Multiple(() =>
        {
            Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(GetValidationResponse(result).Errors[0].Message, Does.Contain("source"));
            Assert.That(apiConnection.LastTicketWriter, Is.Null);
        });
    }

    [Test]
    public async Task CreateTicket_ReturnsBadRequestForAddressObjectInServiceObjects()
    {
        WorkflowTicketServiceApiConn apiConnection = new()
        {
            States = [new WfState { Id = 0, Name = "draft" }],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }]
        };
        WorkflowTicketController controller = new(CreateService(apiConnection, new GlobalConfig()));
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim("x-hasura-user-id", "77"),
                        new Claim(ClaimTypes.Role, Roles.Admin),
                        new Claim(ClaimTypes.Name, "Trusted Requester"),
                        new Claim("x-hasura-uuid", "uid=trusted,dc=fworch,dc=internal")
                    ],
                    "test"))
            }
        };

        ActionResult<CreateTicketResponse> result = await controller.CreateTicket(new CreateTicketRequest
        {
            RequestorName = "Payload Requester",
            RequestorId = "payload-requester",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = "Wrong service kind request",
            AddressObjects =
            [
                new CreateTicketRequest.CreateAddressObjectRequest
                {
                    Id = -1,
                    Name = "app-server-1",
                    IpHost = "192.0.2.10"
                }
            ],
            ServiceObjects =
            [
                new CreateTicketRequest.CreateServiceObjectRequest
                {
                    Id = -2,
                    Name = "https",
                    Protocol = "tcp",
                    PortStart = 443,
                    PortEnd = 443
                }
            ],
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Action = "accept",
                    SourceObjects = [-1],
                    DestinationObjects = [-1],
                    ServiceObjects = [-1]
                }
            ]
        });

        Assert.Multiple(() =>
        {
            Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
            Assert.That(GetValidationResponse(result).Errors[0].Message, Does.Contain("service"));
            Assert.That(apiConnection.LastTicketWriter, Is.Null);
        });
    }

    private static RequestValidationErrorResponse GetValidationResponse(ActionResult<CreateTicketResponse> result)
    {
        return (RequestValidationErrorResponse)((BadRequestObjectResult)result.Result!).Value!;
    }

    private static WfCommentDataHelper NewComment(string text, DateTime creationDate)
    {
        return new WfCommentDataHelper(new WfComment
        {
            CreationDate = creationDate,
            CommentText = text
        });
    }

    /// <summary>
    /// Builds a simulated api connection whose initial ticket state promotes the created request task,
    /// because only the follow-up state update writes a change history entry.
    /// </summary>
    private static WorkflowTicketServiceApiConn CreatePromotingApiConn()
    {
        return new WorkflowTicketServiceApiConn
        {
            States =
            [
                CreateAutoPromotingState(17, 18),
                new WfState { Id = 18, Name = "approved" }
            ],
            Protocols = [new IpProtocol { Id = 6, Name = "tcp" }],
            WorkflowConfigurations =
            [
                CreateWorkflowConfiguration("request-active",
                    CreateWorkflowConfigurationPhase(WorkflowPhases.request, true, 17, 18, 17))
            ]
        };
    }

    /// <summary>
    /// Creates a state that promotes an access request task to the given target state when it is set.
    /// </summary>
    private static WfState CreateAutoPromotingState(int stateId, int targetStateId)
    {
        return new WfState
        {
            Id = stateId,
            Name = "requested",
            Actions =
            [
                new WfStateActionDataHelper
                {
                    SortOrder = 1,
                    Action = new WfStateAction
                    {
                        Name = "promote created task",
                        ActionType = StateActionTypes.AutoPromote.ToString(),
                        Scope = WfObjectScopes.RequestTask.ToString(),
                        TaskType = WfTaskType.access.ToString(),
                        Event = StateActionEvents.OnSet.ToString(),
                        ExternalParams = targetStateId.ToString()
                    }
                }
            ]
        };
    }

    /// <summary>
    /// Builds the smallest valid access request payload.
    /// </summary>
    private static CreateTicketRequest CreateAccessRequest(string title)
    {
        return new CreateTicketRequest
        {
            RequestorName = "Alice Example",
            RequestorId = "alice",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = title,
            AddressObjects =
            [
                new CreateTicketRequest.CreateAddressObjectRequest
                {
                    Id = -1,
                    Name = "app-server-1",
                    IpHost = "192.0.2.10"
                }
            ],
            ServiceObjects =
            [
                new CreateTicketRequest.CreateServiceObjectRequest
                {
                    Id = -2,
                    Name = "https",
                    Protocol = "tcp",
                    PortStart = 443,
                    PortEnd = 443
                }
            ],
            Rules =
            [
                new CreateTicketRequest.CreateTicketRuleRequest
                {
                    Action = "accept",
                    SourceObjects = [-1],
                    DestinationObjects = [-1],
                    ServiceObjects = [-2]
                }
            ]
        };
    }

    private static object? GetVariable(object? variables, string propertyName)
    {
        if (variables is IDictionary<string, object?> dictionary && dictionary.TryGetValue(propertyName, out object? value))
        {
            return value;
        }

        return variables?.GetType().GetProperty(propertyName)?.GetValue(variables);
    }

    private static ClaimsPrincipal CreateTrustedRequesterPrincipal()
    {
        return new ClaimsPrincipal(new ClaimsIdentity(
            [
                new("x-hasura-user-id", $"{kTrustedCallerId}"),
                new(ClaimTypes.Role, Roles.Admin),
                new("unique_name", "trusted-caller"),
                new(ClaimTypes.Name, "Trusted Requester"),
                new("x-hasura-uuid", "uid=trusted,dc=fworch,dc=internal")
            ],
            "test"));
    }

    /// <summary>
    /// Builds a minimal create-ticket payload used by the workflow phase tests.
    /// </summary>
    private static CreateTicketRequest CreateBaseRequest(string title)
    {
        return new CreateTicketRequest
        {
            RequestorName = "Alice Example",
            RequestorId = "alice",
            RuleContactName = "Bob Approver",
            RuleContactId = "bob",
            Title = title,
            AddressObjects = [CreateAddressObjectRequest()],
            ServiceObjects = [CreateServiceObjectRequest()],
            Rules = [CreateAcceptRuleRequest()]
        };
    }

    /// <summary>
    /// Creates the default address object used by the workflow phase tests.
    /// </summary>
    private static CreateTicketRequest.CreateAddressObjectRequest CreateAddressObjectRequest()
    {
        return new CreateTicketRequest.CreateAddressObjectRequest
        {
            Id = -1,
            Name = "app-server-1",
            IpHost = "192.0.2.10"
        };
    }

    /// <summary>
    /// Creates the default service object used by the workflow phase tests.
    /// </summary>
    private static CreateTicketRequest.CreateServiceObjectRequest CreateServiceObjectRequest()
    {
        return new CreateTicketRequest.CreateServiceObjectRequest
        {
            Id = -2,
            Name = "https",
            Protocol = "tcp",
            PortStart = 443,
            PortEnd = 443
        };
    }

    /// <summary>
    /// Creates the default accept rule used by the workflow phase tests.
    /// </summary>
    private static CreateTicketRequest.CreateTicketRuleRequest CreateAcceptRuleRequest()
    {
        return new CreateTicketRequest.CreateTicketRuleRequest
        {
            Action = "accept",
            SourceObjects = [-1],
            DestinationObjects = [-1],
            ServiceObjects = [-2]
        };
    }

    /// <summary>
    /// Creates a workflow configuration with the supplied phases.
    /// </summary>
    private static WorkflowConfiguration CreateWorkflowConfiguration(string name, params WorkflowConfigurationPhase[] phases)
    {
        return new WorkflowConfiguration
        {
            Id = 1,
            Name = name,
            Phases = [.. phases]
        };
    }

    /// <summary>
    /// Creates one workflow configuration phase entry for the supplied phase.
    /// </summary>
    private static WorkflowConfigurationPhase CreateWorkflowConfigurationPhase(WorkflowPhases phase, bool active, int lowestInputState, int lowestEndState, int id)
    {
        return new WorkflowConfigurationPhase
        {
            TaskType = WfTaskType.master.ToString(),
            Phase = phase.ToString(),
            PhaseMatrix = new StateMatrixPhase
            {
                Id = id,
                Name = phase.ToString(),
                Phase = phase.ToString(),
                Active = active,
                LowestInputState = lowestInputState,
                LowestStartState = lowestInputState,
                LowestEndState = lowestEndState
            }
        };
    }

    /// <summary>
    /// Creates the service as the middleware does, with the config loaded at its start, which here holds only defaults,
    /// while the database holds <paramref name="storedSettings"/>. So every test also shows that the service reads the
    /// settings as they are stored now. Its clock stands before the periods the tests request.
    /// </summary>
    private static WorkflowTicketService CreateService(WorkflowTicketServiceApiConn apiConnection, GlobalConfig storedSettings)
    {
        apiConnection.StoredConfigItems = StoredConfigRows.Of(storedSettings);
        return new WorkflowTicketService(apiConnection, new GlobalConfig(), new FixedTimeProvider(kNow));
    }

    private sealed class WorkflowTicketServiceApiConn : SimulatedApiConnection
    {
        public List<string> SentQueries { get; } = [];
        public List<object?> SentVariables { get; } = [];
        public WfTicket? Ticket { get; set; }
        public List<WfState> States { get; set; } = [];
        public List<IpProtocol> Protocols { get; set; } = [];
        public List<FwoOwner> Owners { get; set; } = [];
        public List<RuleAction> RuleActions { get; set; } = [new RuleAction { Id = 1, Name = "accept", Allowed = true }];
        public List<Tracking> Trackings { get; set; } = [new Tracking { Id = 1, Name = "log" }, new Tracking { Id = 2, Name = "none" }];
        public List<FlowNwObject> FlowNetworkObjects { get; set; } = [];
        public List<FlowNwGroup> FlowNetworkGroups { get; set; } = [];
        public List<FlowSvcObject> FlowServiceObjects { get; set; } = [];
        public List<FlowSvcGroup> FlowServiceGroups { get; set; } = [];
        public List<FlowTimeObject> FlowTimeObjects { get; set; } = [];
        public List<TimeObject> FirewallTimeObjects { get; set; } = [];
        public List<WfReqElement> RequestedTimeObjects { get; set; } = [];
        public List<ImplementationTimeObject> ImplementationTimeObjects { get; set; } = [];
        public List<WfExtState> ExtStates { get; set; } = [];
        public List<WorkflowConfiguration> WorkflowConfigurations { get; set; } =
        [
            new WorkflowConfiguration
            {
                Id = 1,
                Name = "default",
                Phases =
                [
                    new WorkflowConfigurationPhase
                    {
                        TaskType = WfTaskType.master.ToString(),
                        Phase = WorkflowPhases.request.ToString(),
                        PhaseMatrix = new StateMatrixPhase
                        {
                            Id = 11,
                            Name = "request",
                            Phase = WorkflowPhases.request.ToString(),
                            Active = true,
                            LowestInputState = 0,
                            LowestStartState = 0,
                            LowestEndState = 0
                        }
                    }
                ]
            }
        ];
        public string[]? ExtStateErrors { get; set; }
        public bool ThrowOnStateLookup { get; set; }
        public bool ThrowOnStateLookupAfterCreation { get; set; }
        public bool ThrowOnExternalStateLookupAfterCreation { get; set; }
        public WfTicketWriter? LastTicketWriter { get; private set; }
        public int AddHistoryEntryCallCount { get; private set; }
        public List<object?> AlertVariables { get; } = [];
        public object? LastHistoryVariables { get; private set; }
        public string? LastHistoryQuery { get; private set; }
        public object? NewTicketVariables { get; private set; }
        public WfTicket? CreatedTicket { get; private set; }
        public ConfigItem[] StoredConfigItems { get; set; } = [];
        public bool ThrowOnConfigRead { get; set; }
        /// <summary>Ids of the zone matrices whose zones a path analysis read, in the order of the reads.</summary>
        public List<int> ReadZoneMatrixIds { get; } = [];
        private long nextId = 99;

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            SentQueries.Add(query);
            SentVariables.Add(variables);

            if (query == RequestQueries.getActiveStateMatrixConfigurationAllTaskTypes)
            {
                return StateMatrixConfigurationTestHelper.AnswerForAllTaskTypes<QueryResponseType>(this);
            }

            Type responseType = typeof(QueryResponseType);
            if (responseType == typeof(ConfigItem[]))
            {
                if (ThrowOnConfigRead && query == ConfigQueries.getConfigItemsByUser)
                {
                    throw new InvalidOperationException("Simulated config query failure");
                }
                ConfigItem[] configItems = query == ConfigQueries.getConfigItemsByUser ? StoredConfigItems : [];
                return Task.FromResult((QueryResponseType)(object)configItems);
            }

            if (responseType == typeof(List<UiText>))
            {
                return Task.FromResult((QueryResponseType)(object)new List<UiText>());
            }

            if (query == MonitorQueries.getOpenAlerts)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Alert>());
            }

            if (query == MonitorQueries.addAlert)
            {
                AlertVariables.Add(variables);
                return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper { ReturnIds = [new ReturnId { NewIdLong = 1 }] });
            }

            if (query == ModellingQueries.addHistoryEntry || query == ModellingQueries.addHistoryEntryAsService)
            {
                AddHistoryEntryCallCount++;
                LastHistoryVariables = variables;
                LastHistoryQuery = query;
                return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper());
            }

            if (query == ModellingQueries.getTimeObjectsByNames)
            {
                // the names of the modelling are checked in TimeObjectNameServiceTest
                return Task.FromResult(Activator.CreateInstance<QueryResponseType>());
            }

            if (query == RequestQueries.getImplementationTimeObjectsByNames)
            {
                return Task.FromResult((QueryResponseType)(object)ImplementationTimeObjects);
            }

            if (query == ModellingQueries.getFirewallTimeObjectsByNames)
            {
                return Task.FromResult((QueryResponseType)(object)FirewallTimeObjects);
            }

            if (query == RequestQueries.getRequestTimeObjectsByNames)
            {
                return Task.FromResult((QueryResponseType)(object)RequestedTimeObjects);
            }

            if (responseType == typeof(WfTicket))
            {
                // A database read hands out a fresh object graph. Rebuilding it keeps in-memory state
                // promotions from also changing the stored state the change history compares against.
                WfTicket? ticket = CreatedTicket != null ? BuildCreatedTicket(NewTicketVariables, CreatedTicket.Id) : Ticket;
                return Task.FromResult((QueryResponseType)(object?)ticket!);
            }

            if (responseType == typeof(List<WfState>))
            {
                if (ThrowOnStateLookup || (ThrowOnStateLookupAfterCreation && CreatedTicket != null))
                {
                    throw new InvalidOperationException("Simulated state name query failure");
                }
                return Task.FromResult((QueryResponseType)(object)States);
            }

            if (responseType == typeof(List<IpProtocol>))
            {
                return Task.FromResult((QueryResponseType)(object)Protocols);
            }

            if (responseType == typeof(List<FwoOwner>))
            {
                return Task.FromResult((QueryResponseType)(object)Owners);
            }

            if (responseType == typeof(List<RuleAction>))
            {
                return Task.FromResult((QueryResponseType)(object)RuleActions);
            }

            if (responseType == typeof(List<Tracking>))
            {
                return Task.FromResult((QueryResponseType)(object)Trackings);
            }

            if (responseType == typeof(List<FlowNwObject>))
            {
                return Task.FromResult((QueryResponseType)(object)FlowNetworkObjects);
            }

            if (responseType == typeof(List<FlowNwGroup>))
            {
                return Task.FromResult((QueryResponseType)(object)FlowNetworkGroups);
            }

            if (responseType == typeof(List<FlowSvcObject>))
            {
                return Task.FromResult((QueryResponseType)(object)FlowServiceObjects);
            }

            if (responseType == typeof(List<FlowSvcGroup>))
            {
                return Task.FromResult((QueryResponseType)(object)FlowServiceGroups);
            }

            if (responseType == typeof(List<FlowTimeObject>))
            {
                return Task.FromResult((QueryResponseType)(object)FlowTimeObjects);
            }

            if (responseType == typeof(List<WorkflowConfiguration>))
            {
                return Task.FromResult((QueryResponseType)(object)WorkflowConfigurations);
            }

            // an empty zone matrix: the path analysis finds no gateway, so the actions go on with the fallback task
            if (responseType == typeof(List<NetworkZone>))
            {
                if (query == NetworkZoneQueries.getNetworkZonesForMatrix)
                {
                    ReadZoneMatrixIds.Add(Convert.ToInt32(GetVariable(variables, "criterionId")));
                }
                return Task.FromResult((QueryResponseType)(object)new List<NetworkZone>());
            }

            if (responseType == typeof(List<NetworkZoneIpRange>))
            {
                return Task.FromResult((QueryResponseType)(object)new List<NetworkZoneIpRange>());
            }

            if (responseType == typeof(List<NetworkZoneDeviceIpRange>))
            {
                return Task.FromResult((QueryResponseType)(object)new List<NetworkZoneDeviceIpRange>());
            }

            if (responseType == typeof(ReturnId))
            {
                return Task.FromResult((QueryResponseType)(object)new ReturnId
                {
                    UpdatedIdLong = Convert.ToInt64(GetVariable(variables, "id") ?? 0),
                    // the guarded ticket state write reports its success in affected_rows
                    AffectedRows = query == RequestQueries.updateTicketStateIfUnchanged ? 1 : 0
                });
            }

            if (query == RequestQueries.newTicket)
            {
                NewTicketVariables = variables;
                LastTicketWriter = (WfTicketWriter?)GetVariable(variables, "requestTasks");
                CreatedTicket = BuildCreatedTicket(variables, ++nextId);
                return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper
                {
                    ReturnIds = [new ReturnId { NewIdLong = CreatedTicket.Id }]
                });
            }

            throw new NotImplementedException($"Unsupported response type {responseType.Name}");
        }

        public override Task<ApiResponse<QueryResponseType>> SendQuerySafeAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null)
        {
            SentQueries.Add(query);
            SentVariables.Add(variables);

            if (typeof(QueryResponseType) == typeof(List<WfExtState>))
            {
                if (ThrowOnExternalStateLookupAfterCreation && CreatedTicket != null)
                {
                    throw new InvalidOperationException("Simulated external state query failure");
                }
                if (ExtStateErrors != null)
                {
                    return Task.FromResult((ApiResponse<QueryResponseType>)(object)new ApiResponse<List<WfExtState>>(ExtStateErrors));
                }
                return Task.FromResult((ApiResponse<QueryResponseType>)(object)new ApiResponse<List<WfExtState>>(ExtStates));
            }

            throw new NotImplementedException($"Unsupported response type {typeof(QueryResponseType).Name}");
        }

        public override void SetAuthHeader(string jwt)
        {
        }

        public override void SetRole(string role)
        {
        }

        public override void SetBestRole(System.Security.Claims.ClaimsPrincipal user, List<string> targetRoleList)
        {
        }

        public override void SwitchBack()
        {
        }

        protected override void DisposeResources(bool disposing)
        {
        }

        /// <summary>
        /// Returns a written request element as a database read hands it out: address, port, protocol and field, which
        /// the actions of the initial state work with, e.g. the path analysis of "Create implementation tasks".
        /// </summary>
        private static WfReqElement BuildStoredElement(WfReqElementWriter elementWriter)
        {
            return new WfReqElement
            {
                Field = elementWriter.Field,
                RequestAction = elementWriter.RequestAction,
                DeviceId = elementWriter.DeviceId,
                IpString = elementWriter.IpString,
                IpEnd = elementWriter.IpEnd,
                Port = elementWriter.Port,
                PortEnd = elementWriter.PortEnd,
                ProtoId = elementWriter.ProtoId
            };
        }

        private static WfTicket BuildCreatedTicket(object? variables, long ticketId)
        {
            List<WfReqTask> tasks = [];
            WfTicketWriter? writer = (WfTicketWriter?)GetVariable(variables, "requestTasks");
            long taskId = 0;
            if (writer != null)
            {
                foreach (WfReqTaskWriter taskWriter in writer.Tasks)
                {
                    tasks.Add(new WfReqTask
                    {
                        Id = ++taskId,
                        Title = taskWriter.Title,
                        TaskNumber = taskWriter.TaskNumber,
                        TaskType = taskWriter.TaskType,
                        TicketId = ticketId,
                        StateId = taskWriter.StateId,
                        RequestAction = taskWriter.RequestAction,
                        Reason = taskWriter.Reason,
                        AdditionalInfo = taskWriter.AdditionalInfo,
                        Locked = taskWriter.Locked,
                        Tracking = taskWriter.Tracking,
                        RuleAction = taskWriter.RuleAction,
                        ManagementId = taskWriter.ManagementId,
                        Elements = [.. taskWriter.Elements.WfElementList.Select(BuildStoredElement)],
                        Approvals = [],
                        Owners = [.. taskWriter.Owners.WfOwnerList.Select(ownerWriter => new FwoOwnerDataHelper
                        {
                            Owner = new FwoOwner
                            {
                                Id = ownerWriter.OwnerId ?? 0
                            }
                        })]
                    });
                }
            }

            return new WfTicket
            {
                Id = ticketId,
                Title = Convert.ToString(GetVariable(variables, "title")) ?? "",
                AdditionalInfo = Convert.ToString(GetVariable(variables, "additionalInfo")),
                StateId = Convert.ToInt32(GetVariable(variables, "state") ?? 0),
                Reason = Convert.ToString(GetVariable(variables, "reason")) ?? "",
                PreWorkflowTicketReference = Convert.ToString(GetVariable(variables, "preWorkflowTicketReference")),
                Locked = Convert.ToBoolean(GetVariable(variables, "locked") ?? false),
                Priority = Convert.ToInt32(GetVariable(variables, "priority") ?? 0),
                Deadline = GetVariable(variables, "deadline") is DateTime deadline ? deadline : null,
                Requester = new UiUser
                {
                    DbId = Convert.ToInt32(GetVariable(variables, "requesterId") ?? 0),
                    Name = Convert.ToString(GetVariable(variables, "requesterName")) ?? "",
                    Dn = Convert.ToString(GetVariable(variables, "requesterDn")) ?? ""
                },
                Tasks = tasks
            };
        }
    }
}
