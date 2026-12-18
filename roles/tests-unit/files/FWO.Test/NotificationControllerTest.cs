using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Middleware;
using FWO.Data.Modelling;
using FWO.Data.Workflow;
using FWO.Middleware.Server;
using FWO.Middleware.Server.Controllers;
using FWO.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Newtonsoft.Json;
using NUnit.Framework;
using System.Reflection;
using System.Security.Claims;

namespace FWO.Test;

[TestFixture]
internal class NotificationControllerTest
{
    [Test]
    public void InterfaceRequestEndpoint_AllowsBusinessRoles()
    {
        Assert.That(GetRoles(nameof(NotificationController.SendInterfaceRequest)),
            Is.EqualTo($"{Roles.Admin}, {Roles.Modeller}"));
    }

    [Test]
    public void InterfaceDecommissionEndpoint_AllowsBusinessRoles()
    {
        Assert.That(GetRoles(nameof(NotificationController.SendInterfaceDecommission)),
            Is.EqualTo($"{Roles.Admin}, {Roles.Modeller}"));
    }

    [TestCase("{\"requestorName\":\"Jane Doe\",\"requestorId\":\"jd42\"}", "Jane Doe (jd42)")]
    [TestCase(null, "api-user")]
    public void InterfaceRequestPlaceholders_PreferTheRequestorDeliveredWithCreateTicket(string? additionalInfo, string expectedRequester)
    {
        NotificationController controller = new(new ControllerApiConnection(), new SimulatedGlobalConfig());
        MethodInfo buildValues = typeof(NotificationController).GetMethod("BuildInterfaceRequestPlaceholderValues", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("BuildInterfaceRequestPlaceholderValues method not found.");
        WfTicket ticket = new() { Requester = new UiUser { Name = "api-user" }, AdditionalInfo = additionalInfo };
        WfReqTask requestTask = new() { Title = "Interface" };
        FwoOwner owner = new() { Name = "Owner A", ExtAppId = "APP-42" };

        NotificationPlaceholderResolver.NotificationPlaceholderValues values = (NotificationPlaceholderResolver.NotificationPlaceholderValues)
            (buildValues.Invoke(controller, [new ModellingConnection { Id = 10 }, ticket, requestTask, owner, null, null])
                ?? throw new InvalidOperationException("BuildInterfaceRequestPlaceholderValues returned null."));

        Assert.Multiple(() =>
        {
            Assert.That(values.RequesterName, Is.EqualTo(expectedRequester));
            Assert.That(values.UserName, Is.EqualTo("api-user"));
        });
    }

    [Test]
    public async Task SendInterfaceRequest_RejectsInvalidConnectionId()
    {
        NotificationController controller = CreateController(new ControllerApiConnection(), new GlobalConfig());

        ActionResult<NotificationDeliveryResult> result = await controller.SendInterfaceRequest(
            new InterfaceRequestNotificationParameters { ConnectionId = 0 });

        Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
    }

    [Test]
    public async Task SendInterfaceRequest_RejectsNonRequestedConnection()
    {
        ControllerApiConnection apiConnection = new()
        {
            Connection = new ModellingConnection { Id = 10, IsInterface = true, TicketId = 20 }
        };
        NotificationController controller = CreateController(apiConnection, new GlobalConfig());

        ActionResult<NotificationDeliveryResult> result = await controller.SendInterfaceRequest(
            new InterfaceRequestNotificationParameters { ConnectionId = 10 });

        Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
    }

    [Test]
    public async Task SendInterfaceRequest_RejectsRejectedConnection()
    {
        ModellingConnection connection = RequestedConnection();
        connection.AddProperty(ConState.Rejected.ToString());
        ControllerApiConnection apiConnection = new()
        {
            Connection = connection,
            Ticket = new WfTicket()
        };
        NotificationController controller = CreateController(apiConnection, new GlobalConfig());

        ActionResult<NotificationDeliveryResult> result = await controller.SendInterfaceRequest(
            new InterfaceRequestNotificationParameters { ConnectionId = 10 });

        Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
    }

    [Test]
    public async Task SendInterfaceRequest_RejectsModellerOutsideOwnerScope()
    {
        ControllerApiConnection apiConnection = new()
        {
            Connection = RequestedConnection(),
            Ticket = new WfTicket()
        };
        NotificationController controller = CreateController(apiConnection, new GlobalConfig(), Roles.Modeller,
            "{ 7 }");

        ActionResult<NotificationDeliveryResult> result = await controller.SendInterfaceRequest(
            new InterfaceRequestNotificationParameters { ConnectionId = 10 });

        Assert.That(result.Result, Is.TypeOf<ForbidResult>());
    }

    [Test]
    public async Task SendInterfaceRequest_RejectsUnauthorizedCallerBeforeLifecycleValidation()
    {
        ModellingConnection connection = RequestedConnection();
        connection.AddProperty(ConState.Rejected.ToString());
        ControllerApiConnection apiConnection = new()
        {
            Connection = connection,
            Ticket = new WfTicket()
        };
        NotificationController controller = CreateController(apiConnection, new GlobalConfig(), Roles.Modeller,
            "{ 7 }");

        ActionResult<NotificationDeliveryResult> result = await controller.SendInterfaceRequest(
            new InterfaceRequestNotificationParameters { ConnectionId = 10 });

        Assert.That(result.Result, Is.TypeOf<ForbidResult>());
    }

    [Test]
    public async Task SendInterfaceRequest_AllowsTheRequestCreatorWithoutTargetOwnerEditRights()
    {
        ModellingConnection connection = RequestedConnection();
        ControllerApiConnection apiConnection = new()
        {
            NotificationExists = false,
            Connection = connection,
            Ticket = new WfTicket { Requester = new UiUser { DbId = 4, Name = "modeller" } }
        };
        NotificationController controller = CreateController(apiConnection, new SimulatedGlobalConfig(), Roles.Modeller);
        List<Claim> claims =
        [
            new Claim(ClaimTypes.Role, Roles.Modeller),
            new Claim("x-hasura-user-id", "4")
        ];
        controller.ControllerContext.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));

        ActionResult<NotificationDeliveryResult> result = await controller.SendInterfaceRequest(
            new InterfaceRequestNotificationParameters { ConnectionId = 10 });

        Assert.That(GetResult(result), Is.EqualTo(NotificationDeliveryResult.Suppressed));
    }

    [Test]
    public async Task SendInterfaceRequest_RejectsEmptyCallerNameWhenStoredNamesAreEmpty()
    {
        ControllerApiConnection apiConnection = new()
        {
            NotificationExists = false,
            Connection = RequestedConnection(),
            Ticket = new WfTicket { Requester = new UiUser { Name = "" } }
        };
        NotificationController controller = CreateController(apiConnection, new SimulatedGlobalConfig(), Roles.Modeller);

        ActionResult<NotificationDeliveryResult> result = await controller.SendInterfaceRequest(
            new InterfaceRequestNotificationParameters { ConnectionId = 10 });

        Assert.That(result.Result, Is.TypeOf<ForbidResult>());
    }

    [Test]
    public async Task SendInterfaceRequest_RejectsSameUsernameWithoutMatchingUserId()
    {
        ModellingConnection connection = RequestedConnection();
        connection.Creator = "modeller";
        ControllerApiConnection apiConnection = new()
        {
            NotificationExists = false,
            Connection = connection,
            Ticket = new WfTicket { Requester = new UiUser { Name = "modeller" } }
        };
        NotificationController controller = CreateController(apiConnection, new SimulatedGlobalConfig(), Roles.Modeller);

        ActionResult<NotificationDeliveryResult> result = await controller.SendInterfaceRequest(
            new InterfaceRequestNotificationParameters { ConnectionId = 10 });

        Assert.That(result.Result, Is.TypeOf<ForbidResult>());
    }

    [Test]
    public async Task SendInterfaceRequest_ReturnsSuppressedWhenNoNotificationIsConfigured()
    {
        ControllerApiConnection apiConnection = new()
        {
            NotificationExists = false,
            Connection = RequestedConnection(),
            Ticket = new WfTicket()
        };
        NotificationController controller = CreateController(apiConnection, new SimulatedGlobalConfig());

        ActionResult<NotificationDeliveryResult> result = await controller.SendInterfaceRequest(
            new InterfaceRequestNotificationParameters { ConnectionId = 10 });

        Assert.That(GetResult(result), Is.EqualTo(NotificationDeliveryResult.Suppressed));
    }

    [Test]
    public async Task SendInterfaceRequest_ResolvesTicketAndRequestOwner()
    {
        ControllerApiConnection apiConnection = new()
        {
            NotificationExists = false,
            Owner = new FwoOwner { Id = 9, Name = "Request Owner" },
            Connection = RequestedConnection(),
            Ticket = new WfTicket
            {
                CreationDate = new DateTime(2026, 1, 2),
                RequesterDn = "cn=requester",
                Tasks =
                [
                    new WfReqTask
                    {
                        TaskType = WfTaskType.new_interface.ToString(),
                        Title = "Requested interface",
                        Reason = "Request reason",
                        AdditionalInfo = "{\"ReqOwner\":\"9\"}"
                    }
                ]
            }
        };
        NotificationController controller = CreateController(apiConnection, new SimulatedGlobalConfig());

        ActionResult<NotificationDeliveryResult> result = await controller.SendInterfaceRequest(
            new InterfaceRequestNotificationParameters { ConnectionId = 10 });

        Assert.That(GetResult(result), Is.EqualTo(NotificationDeliveryResult.Suppressed));
        Assert.That(apiConnection.OwnerQueryCount, Is.EqualTo(2));
    }

    [Test]
    public async Task SendInterfaceRequest_ReturnsNoRecipientsAndLogsFailure()
    {
        ControllerApiConnection apiConnection = ConfiguredNoRecipientConnection();
        NotificationController controller = CreateController(apiConnection, new GlobalConfig());

        ActionResult<NotificationDeliveryResult> result = await controller.SendInterfaceRequest(
            new InterfaceRequestNotificationParameters { ConnectionId = 10 });

        Assert.That(GetResult(result), Is.EqualTo(NotificationDeliveryResult.NoRecipients));
        Assert.That(apiConnection.InsertCount, Is.EqualTo(1));
        Assert.That(apiConnection.LastSentUpdateCount, Is.EqualTo(1));
    }

    [Test]
    public async Task SendInterfaceRequest_SuppressesNotificationForInactiveOwner()
    {
        ControllerApiConnection apiConnection = new()
        {
            Logging = NotificationLoggingMode.SendAndLog,
            Owner = new FwoOwner { Id = 9, Name = "Inactive owner", Active = false },
            Connection = RequestedConnection(),
            Ticket = new WfTicket
            {
                RequesterDn = "cn=requester",
                Tasks =
                [
                    new WfReqTask
                    {
                        TaskType = WfTaskType.new_interface.ToString(),
                        AdditionalInfo = "{\"ReqOwner\":\"9\"}"
                    }
                ]
            }
        };
        NotificationController controller = CreateController(apiConnection, new GlobalConfig());

        ActionResult<NotificationDeliveryResult> result = await controller.SendInterfaceRequest(
            new InterfaceRequestNotificationParameters { ConnectionId = 10 });

        Assert.That(GetResult(result), Is.EqualTo(NotificationDeliveryResult.Suppressed));
        Assert.That(apiConnection.InsertCount, Is.EqualTo(1));
    }

    [Test]
    public async Task SendInterfaceRequest_SuppressesNotificationForIncompleteRequest()
    {
        ControllerApiConnection apiConnection = new()
        {
            Connection = RequestedConnection(),
            Ticket = new WfTicket
            {
                RequesterDn = "cn=requester",
                Tasks =
                [
                    new WfReqTask
                    {
                        TaskType = WfTaskType.new_interface.ToString()
                    }
                ]
            }
        };
        NotificationController controller = CreateController(apiConnection, new GlobalConfig());

        ActionResult<NotificationDeliveryResult> result = await controller.SendInterfaceRequest(
            new InterfaceRequestNotificationParameters { ConnectionId = 10 });

        Assert.That(GetResult(result), Is.EqualTo(NotificationDeliveryResult.Suppressed));
        Assert.That(apiConnection.InsertCount, Is.Zero);
    }

    [Test]
    public async Task SendInterfaceRequest_SuppressesNotificationWhenRequestingOwnerCannotBeResolved()
    {
        ControllerApiConnection apiConnection = new()
        {
            ReturnNullOwner = true,
            Connection = RequestedConnection(),
            Ticket = new WfTicket
            {
                Requester = new UiUser { DbId = 4, Name = "Requester" },
                Tasks =
                [
                    new WfReqTask
                    {
                        TaskType = WfTaskType.new_interface.ToString(),
                        AdditionalInfo = "{\"ReqOwner\":\"9\"}"
                    }
                ]
            }
        };
        NotificationController controller = CreateController(apiConnection, new GlobalConfig());

        ActionResult<NotificationDeliveryResult> result = await controller.SendInterfaceRequest(
            new InterfaceRequestNotificationParameters { ConnectionId = 10 });

        Assert.That(GetResult(result), Is.EqualTo(NotificationDeliveryResult.Suppressed));
    }

    [Test]
    public void BuildUsingConnectionList_EncodesNamesOnlyForHtmlBody()
    {
        List<ModellingConnection> usingConnections =
        [
            new() { AppId = 5, Name = "<style>p{display:none}</style>" },
            new() { AppId = 5, Name = "a\"b' <i title='x'>" },
            new() { AppId = 6, Name = "other app" }
        ];

        string html = NotificationController.BuildUsingConnectionList(usingConnections, 5, NotificationLayout.HtmlInBody);
        string text = NotificationController.BuildUsingConnectionList(usingConnections, 5, NotificationLayout.SimpleText);

        Assert.Multiple(() =>
        {
            Assert.That(html, Does.StartWith("&lt;style&gt;p{display:none}&lt;/style&gt;<br>"));
            Assert.That(html, Does.Not.Contain("<i "));
            Assert.That(html, Does.Not.Contain("'x'"));
            Assert.That(html, Does.Not.Contain("other app"));
            Assert.That(text, Is.EqualTo($"<style>p{{display:none}}</style>{Environment.NewLine}a\"b' <i title='x'>"));
        });
    }

    [Test]
    public async Task SendInterfaceDecommission_RejectsMissingReason()
    {
        NotificationController controller = CreateController(new ControllerApiConnection(), new GlobalConfig());

        ActionResult<NotificationDeliveryResult> result = await controller.SendInterfaceDecommission(
            new InterfaceDecommissionNotificationParameters { ConnectionId = 10 });

        Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
    }

    [Test]
    public async Task SendInterfaceDecommission_RejectsActiveConnection()
    {
        ControllerApiConnection apiConnection = new()
        {
            Connection = new ModellingConnection { Id = 10, IsInterface = true, AppId = 8 }
        };
        NotificationController controller = CreateController(apiConnection, new GlobalConfig());

        ActionResult<NotificationDeliveryResult> result = await controller.SendInterfaceDecommission(
            new InterfaceDecommissionNotificationParameters { ConnectionId = 10, Reason = "reason" });

        Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
    }

    [Test]
    public async Task SendInterfaceDecommission_RejectsModellerOutsideOwnerScope()
    {
        ControllerApiConnection apiConnection = new() { Connection = DecommissionedConnection() };
        NotificationController controller = CreateController(apiConnection, new GlobalConfig(), Roles.Modeller,
            "{ 7 }");

        ActionResult<NotificationDeliveryResult> result = await controller.SendInterfaceDecommission(
            new InterfaceDecommissionNotificationParameters { ConnectionId = 10, Reason = "reason" });

        Assert.That(result.Result, Is.TypeOf<ForbidResult>());
    }

    [Test]
    public async Task SendInterfaceDecommission_ReturnsSuppressedWhenNoUsersOrNotificationsExist()
    {
        ControllerApiConnection apiConnection = new()
        {
            NotificationExists = false,
            Connection = DecommissionedConnection()
        };
        NotificationController controller = CreateController(apiConnection, new SimulatedGlobalConfig());

        ActionResult<NotificationDeliveryResult> result = await controller.SendInterfaceDecommission(
            new InterfaceDecommissionNotificationParameters { ConnectionId = 10, Reason = "reason" });

        Assert.That(GetResult(result), Is.EqualTo(NotificationDeliveryResult.Suppressed));
    }

    [Test]
    public async Task SendInterfaceDecommission_ReturnsNoRecipientsAndLogsFailure()
    {
        ControllerApiConnection apiConnection = ConfiguredNoRecipientConnection();
        apiConnection.Connection = DecommissionedConnection();
        apiConnection.InterfaceUsers = [new ModellingConnection
        {
            Id = 11,
            AppId = 9,
            App = new FwoOwner { Id = 9, ExtAppId = "APP-9" },
            Name = "Using interface"
        }];
        NotificationController controller = CreateController(apiConnection, new GlobalConfig());

        ActionResult<NotificationDeliveryResult> result = await controller.SendInterfaceDecommission(
            new InterfaceDecommissionNotificationParameters { ConnectionId = 10, Reason = "reason" });

        Assert.That(GetResult(result), Is.EqualTo(NotificationDeliveryResult.NoRecipients));
        Assert.That(apiConnection.InsertCount, Is.EqualTo(1));
        Assert.That(apiConnection.LastSentUpdateCount, Is.EqualTo(1));
    }

    [Test]
    public async Task SendInterfaceDecommission_SuppressesARepeatedRequestForTheSameInterface()
    {
        ControllerApiConnection apiConnection = ConfiguredNoRecipientConnection();
        apiConnection.Connection = DecommissionedConnection();
        apiConnection.InterfaceUsers = [new ModellingConnection
        {
            Id = 11,
            AppId = 9,
            App = new FwoOwner { Id = 9, ExtAppId = "APP-9" },
            Name = "Using interface"
        }];
        NotificationController.ReplayGates gates = new();
        NotificationController first = CreateController(apiConnection, new GlobalConfig(), replayGates: gates);
        NotificationController second = CreateController(apiConnection, new GlobalConfig(), replayGates: gates);
        InterfaceDecommissionNotificationParameters parameters = new() { ConnectionId = 10, Reason = "reason" };

        ActionResult<NotificationDeliveryResult> firstResult = await first.SendInterfaceDecommission(parameters);
        ActionResult<NotificationDeliveryResult> secondResult = await second.SendInterfaceDecommission(parameters);

        Assert.Multiple(() =>
        {
            Assert.That(GetResult(firstResult), Is.EqualTo(NotificationDeliveryResult.NoRecipients));
            Assert.That(GetResult(secondResult), Is.EqualTo(NotificationDeliveryResult.Suppressed));
            Assert.That(apiConnection.InsertCount, Is.EqualTo(1));
            Assert.That(apiConnection.LastSentUpdateCount, Is.EqualTo(1));
        });
    }

    [TestCase(InterfaceDecommissionNotificationParameters.kMaxReasonLength, false)]
    [TestCase(InterfaceDecommissionNotificationParameters.kMaxReasonLength + 1, true)]
    public async Task SendInterfaceDecommission_RejectsAnOverlongReason(int reasonLength, bool expectRejected)
    {
        ControllerApiConnection apiConnection = ConfiguredNoRecipientConnection();
        apiConnection.Connection = DecommissionedConnection();
        NotificationController controller = CreateController(apiConnection, new GlobalConfig());

        ActionResult<NotificationDeliveryResult> result = await controller.SendInterfaceDecommission(
            new InterfaceDecommissionNotificationParameters { ConnectionId = 10, Reason = new string('r', reasonLength) });

        Assert.That(result.Result is BadRequestObjectResult, Is.EqualTo(expectRejected));
    }

    [TestCase(10, false, true, "Public", false, null)]
    [TestCase(11, false, true, "Public", false, null)]
    [TestCase(11, true, false, "Public", false, null)]
    [TestCase(11, true, true, "Private", false, null)]
    [TestCase(11, true, true, "Public", true, "Decommissioned")]
    [TestCase(11, true, true, "Public", false, "Rejected")]
    public async Task SendInterfaceDecommission_RejectsIneligibleReplacement(
        int replacementId, bool isInterface, bool isPublished, string interfacePermission, bool removed,
        string? lifecycleProperty)
    {
        ControllerApiConnection apiConnection = new()
        {
            NotificationExists = false,
            Connection = DecommissionedConnection(),
            ReplacementConnection = new ModellingConnection
            {
                Id = replacementId,
                IsInterface = isInterface,
                IsPublished = isPublished,
                Removed = removed,
                Properties = lifecycleProperty == null ? "" : $"{{\"{lifecycleProperty}\":\"\"}}",
                InterfacePermission = interfacePermission
            }
        };
        NotificationController controller = CreateController(apiConnection, new GlobalConfig());

        ActionResult<NotificationDeliveryResult> result = await controller.SendInterfaceDecommission(
            new InterfaceDecommissionNotificationParameters
            {
                ConnectionId = 10,
                ReplacementConnectionId = replacementId,
                Reason = "reason"
            });

        Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
    }

    [Test]
    public void CombineDeliveryResults_PrioritizesPartialFailureOverDelivery()
    {
        MethodInfo method = typeof(NotificationController).GetMethod(
            "CombineDeliveryResults", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new MissingMethodException(typeof(NotificationController).FullName, "CombineDeliveryResults");
        object?[] arguments = [true, true, true];

        NotificationDeliveryResult result = (NotificationDeliveryResult)method.Invoke(null, arguments)!;

        Assert.That(result, Is.EqualTo(NotificationDeliveryResult.Failed));
    }

    [Test]
    public async Task SendInterfaceRequest_ReturnsServerErrorWhenLoadingFails()
    {
        NotificationController controller = CreateController(new ThrowingApiConnection(), new GlobalConfig());

        ActionResult<NotificationDeliveryResult> result = await controller.SendInterfaceRequest(
            new InterfaceRequestNotificationParameters { ConnectionId = 10 });

        Assert.That(result.Result, Is.TypeOf<ObjectResult>());
        Assert.That(((ObjectResult)result.Result!).StatusCode, Is.EqualTo(StatusCodes.Status500InternalServerError));
    }

    [Test]
    public async Task SendInterfaceDecommission_ReturnsServerErrorWhenLoadingFails()
    {
        NotificationController controller = CreateController(new ThrowingApiConnection(), new GlobalConfig());

        ActionResult<NotificationDeliveryResult> result = await controller.SendInterfaceDecommission(
            new InterfaceDecommissionNotificationParameters { ConnectionId = 10, Reason = "reason" });

        Assert.That(result.Result, Is.TypeOf<ObjectResult>());
        Assert.That(((ObjectResult)result.Result!).StatusCode, Is.EqualTo(StatusCodes.Status500InternalServerError));
    }

    [Test]
    public async Task SendInterfaceRequest_ForbidsWhenTheLoadedTicketHasAnotherRequester()
    {
        ControllerApiConnection apiConnection = new()
        {
            Connection = RequestedConnection(),
            RequesterIdTicket = new WfTicket { Requester = new UiUser { DbId = 4 } },
            Ticket = new WfTicket { Requester = new UiUser { DbId = 5 } }
        };
        NotificationController controller = CreateController(apiConnection, new GlobalConfig(), Roles.Modeller, userId: "4");

        ActionResult<NotificationDeliveryResult> result = await controller.SendInterfaceRequest(
            new InterfaceRequestNotificationParameters { ConnectionId = 10 });

        Assert.That(result.Result, Is.TypeOf<ForbidResult>());
    }

    [Test]
    public async Task SendInterfaceRequest_ForbidsModellerOutsideScopeForAConnectionWithoutRequest()
    {
        ControllerApiConnection apiConnection = new()
        {
            Connection = new ModellingConnection { Id = 10, IsInterface = true, AppId = 8 }
        };
        NotificationController controller = CreateController(apiConnection, new GlobalConfig(), Roles.Modeller, "{ 7 }");

        ActionResult<NotificationDeliveryResult> result = await controller.SendInterfaceRequest(
            new InterfaceRequestNotificationParameters { ConnectionId = 10 });

        Assert.That(result.Result, Is.TypeOf<ForbidResult>());
    }

    [Test]
    public async Task SendInterfaceRequest_SuppressesIncompleteRequestOfAnActiveOwner()
    {
        ControllerApiConnection apiConnection = new()
        {
            InsertedId = 9,
            Logging = NotificationLoggingMode.SendAndLog,
            Owner = new FwoOwner { Id = 8, Name = "Owner", Active = true },
            Connection = RequestedConnection(),
            Ticket = new WfTicket
            {
                RequesterDn = "cn=requester",
                Tasks = [new WfReqTask { TaskType = WfTaskType.new_interface.ToString() }]
            }
        };
        NotificationController controller = CreateController(apiConnection, new GlobalConfig());

        ActionResult<NotificationDeliveryResult> result = await controller.SendInterfaceRequest(
            new InterfaceRequestNotificationParameters { ConnectionId = 10 });

        Assert.That(GetResult(result), Is.EqualTo(NotificationDeliveryResult.Suppressed));
        Assert.That(apiConnection.InsertCount, Is.EqualTo(1));
        Assert.That(apiConnection.LastSentUpdateCount, Is.Zero);
    }

    [Test]
    public async Task SendInterfaceDecommission_ForbidsCallerWithoutModellingRole()
    {
        ControllerApiConnection apiConnection = new() { Connection = DecommissionedConnection() };
        NotificationController controller = CreateController(apiConnection, new GlobalConfig(), Roles.Requester);

        ActionResult<NotificationDeliveryResult> result = await controller.SendInterfaceDecommission(
            new InterfaceDecommissionNotificationParameters { ConnectionId = 10, Reason = "reason" });

        Assert.That(result.Result, Is.TypeOf<ForbidResult>());
    }

    [Test]
    public async Task SendInterfaceDecommission_RejectsTheDecommissionedInterfaceAsItsOwnReplacement()
    {
        ControllerApiConnection apiConnection = new() { Connection = DecommissionedConnection() };
        NotificationController controller = CreateController(apiConnection, new GlobalConfig());

        ActionResult<NotificationDeliveryResult> result = await controller.SendInterfaceDecommission(
            new InterfaceDecommissionNotificationParameters { ConnectionId = 10, ReplacementConnectionId = 99, Reason = "reason" });

        Assert.That(result.Result, Is.TypeOf<BadRequestObjectResult>());
    }

    [Test]
    public async Task SendInterfaceDecommission_NotifiesUsingOwnersAboutAnEligibleReplacement()
    {
        ControllerApiConnection apiConnection = new()
        {
            InsertedId = 9,
            Logging = NotificationLoggingMode.SendAndLog,
            RecipientTo = EmailRecipientOption.None,
            Connection = DecommissionedConnection(),
            ReplacementConnection = new ModellingConnection
            {
                Id = 11,
                Name = "New interface",
                IsInterface = true,
                IsPublished = true,
                InterfacePermission = "Public",
                App = new FwoOwner { Id = 8, ExtAppId = "APP-8" }
            },
            InterfaceUsers =
            [
                new ModellingConnection { Id = 12, AppId = 9, App = new FwoOwner { Id = 9, ExtAppId = "APP-9" }, Name = "Using connection" },
                new ModellingConnection { Id = 13, AppId = 8, Name = "Own connection" }
            ],
            Owner = new FwoOwner { Id = 9, Name = "Using owner" }
        };
        NotificationController controller = CreateController(apiConnection, new GlobalConfig());

        ActionResult<NotificationDeliveryResult> result = await controller.SendInterfaceDecommission(
            new InterfaceDecommissionNotificationParameters { ConnectionId = 10, ReplacementConnectionId = 11, Reason = "reason" });

        Assert.That(GetResult(result), Is.EqualTo(NotificationDeliveryResult.NoRecipients));
        Assert.That(apiConnection.OwnerQueryCount, Is.EqualTo(1), "the owner of the decommissioned interface is not notified");
    }

    [TestCase(true, false, false, NotificationDeliveryResult.Delivered)]
    [TestCase(false, false, true, NotificationDeliveryResult.NoRecipients)]
    [TestCase(false, false, false, NotificationDeliveryResult.Suppressed)]
    public void CombineDeliveryResults_ReturnsTheMostRelevantResult(bool delivered, bool failed, bool noRecipients,
        NotificationDeliveryResult expected)
    {
        MethodInfo method = typeof(NotificationController).GetMethod(
            "CombineDeliveryResults", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new MissingMethodException(typeof(NotificationController).FullName, "CombineDeliveryResults");
        object?[] arguments = [delivered, failed, noRecipients];

        NotificationDeliveryResult result = (NotificationDeliveryResult)method.Invoke(null, arguments)!;

        Assert.That(result, Is.EqualTo(expected));
    }

    [Test]
    public async Task SendNotifications_ReturnsSuppressedWithoutNotifications()
    {
        MethodInfo method = typeof(NotificationController).GetMethod(
            "SendNotifications", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new MissingMethodException(typeof(NotificationController).FullName, "SendNotifications");
        object?[] arguments = [null, new List<FwoNotification>(), new FwoOwner(), new NotificationPlaceholderResolver.NotificationPlaceholderValues()];

        NotificationDeliveryResult result = await (Task<NotificationDeliveryResult>)method.Invoke(null, arguments)!;

        Assert.That(result, Is.EqualTo(NotificationDeliveryResult.Suppressed));
    }

    [TestCase("cn=user", "cn=ticket", "cn=user")]
    [TestCase("", "cn=ticket", "cn=ticket")]
    [TestCase(null, null, "")]
    public void CreateRequesterContext_PrefersTheDnOfTheRequesterUser(string? userDn, string? ticketDn, string expectedDn)
    {
        WfTicket ticket = new() { Requester = new UiUser { Name = "alice", Dn = userDn! }, RequesterDn = ticketDn };

        UiUser? requester = InvokeCreateRequesterContext(ticket);

        Assert.Multiple(() =>
        {
            Assert.That(requester?.Name, Is.EqualTo("alice"));
            Assert.That(requester?.Dn, Is.EqualTo(expectedDn));
        });
    }

    [Test]
    public void CreateRequesterContext_UsesTheTicketDnWithoutRequesterUser()
    {
        UiUser? requester = InvokeCreateRequesterContext(new WfTicket { RequesterDn = "cn=ticket" });
        UiUser? missing = InvokeCreateRequesterContext(null);

        Assert.Multiple(() =>
        {
            Assert.That(requester?.Dn, Is.EqualTo("cn=ticket"));
            Assert.That(missing, Is.Null);
        });
    }

    [Test]
    public void InterfaceRequestPlaceholders_FallBackToConnectionValuesWithoutTicket()
    {
        NotificationController controller = new(new ControllerApiConnection(), new SimulatedGlobalConfig());
        MethodInfo buildValues = typeof(NotificationController).GetMethod("BuildInterfaceRequestPlaceholderValues", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("BuildInterfaceRequestPlaceholderValues method not found.");
        ModellingConnection connection = new() { Id = 10, Name = "Connection name", Reason = "Connection reason" };

        NotificationPlaceholderResolver.NotificationPlaceholderValues values = (NotificationPlaceholderResolver.NotificationPlaceholderValues)
            (buildValues.Invoke(controller, [connection, null, null, new FwoOwner { ExtAppId = "APP-42" }, null, null])
                ?? throw new InvalidOperationException("BuildInterfaceRequestPlaceholderValues returned null."));

        Assert.Multiple(() =>
        {
            Assert.That(values.InterfaceName, Is.EqualTo("Connection name"));
            Assert.That(values.Reason, Is.EqualTo("Connection reason"));
            Assert.That(values.RequesterName, Is.Empty);
            Assert.That(values.RequestDate, Is.Empty);
        });
    }

    private static UiUser? InvokeCreateRequesterContext(WfTicket? ticket)
    {
        MethodInfo method = typeof(NotificationController).GetMethod("CreateRequesterContext", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new MissingMethodException(typeof(NotificationController).FullName, "CreateRequesterContext");
        object?[] arguments = [ticket];
        return (UiUser?)method.Invoke(null, arguments);
    }

    private static string? GetRoles(string methodName)
    {
        MethodInfo method = typeof(NotificationController).GetMethod(methodName)!;
        return method.GetCustomAttribute<AuthorizeAttribute>()?.Roles;
    }

    private static NotificationDeliveryResult GetResult(ActionResult<NotificationDeliveryResult> result)
    {
        return (NotificationDeliveryResult)((OkObjectResult)result.Result!).Value!;
    }

    private static NotificationController CreateController(ApiConnection apiConnection, GlobalConfig globalConfig,
        string role = Roles.Admin, string? editableOwners = null, string? userId = null,
        NotificationController.ReplayGates? replayGates = null)
    {
        List<Claim> claims = [new Claim(ClaimTypes.Role, role)];
        if (editableOwners != null)
        {
            claims.Add(new Claim("x-hasura-editable-owners", editableOwners));
        }
        if (userId != null)
        {
            claims.Add(new Claim("x-hasura-user-id", userId));
        }
        return new NotificationController(apiConnection, globalConfig, replayGates ?? new NotificationController.ReplayGates())
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test"))
                }
            }
        };
    }

    private static ModellingConnection RequestedConnection()
    {
        return new ModellingConnection
        {
            Id = 10,
            ProposedAppId = 8,
            ProposedApp = new FwoOwner { Id = 8, ExtAppId = "APP-8" },
            IsInterface = true,
            IsRequested = true,
            TicketId = 20,
            Name = "Requested interface"
        };
    }

    private static ModellingConnection DecommissionedConnection()
    {
        return new ModellingConnection
        {
            Id = 10,
            AppId = 8,
            App = new FwoOwner { Id = 8, ExtAppId = "APP-8" },
            IsInterface = true,
            Removed = true,
            Name = "Old interface"
        };
    }

    private static ControllerApiConnection ConfiguredNoRecipientConnection()
    {
        return new ControllerApiConnection
        {
            InsertedId = 9,
            Logging = NotificationLoggingMode.SendAndLog,
            RecipientTo = EmailRecipientOption.None,
            Connection = RequestedConnection(),
            Owner = new FwoOwner { Id = 8, Name = "Owner" },
            Ticket = new WfTicket
            {
                Requester = new UiUser { DbId = 4, Name = "Requester" },
                Tasks =
                [
                    new WfReqTask
                    {
                        TaskType = WfTaskType.new_interface.ToString(),
                        AdditionalInfo = "{\"ReqOwner\":\"8\"}"
                    }
                ]
            }
        };
    }

    private sealed class ThrowingApiConnection : SimulatedApiConnection
    {
        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null,
            string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            throw new InvalidOperationException("API not reachable");
        }
    }

    private sealed class ControllerApiConnection : SimulatedApiConnection
    {
        public int InsertedId { get; init; }
        public string Logging { get; init; } = NotificationLoggingMode.SendOnly;
        public bool Active { get; init; } = true;
        public bool NotificationExists { get; init; } = true;
        public NotificationClient NotificationClient { get; init; } = NotificationClient.InterfaceRequest;
        public NotificationDeadline Deadline { get; init; } = NotificationDeadline.None;
        public EmailRecipientOption RecipientTo { get; init; } = EmailRecipientOption.OtherAddresses;
        public ModellingConnection? Connection { get; set; }
        public ModellingConnection? ReplacementConnection { get; init; }
        public List<ModellingConnection> InterfaceUsers { get; set; } = [];
        public WfTicket? Ticket { get; init; }
        public WfTicket? RequesterIdTicket { get; init; }
        public FwoOwner? Owner { get; init; }
        public bool ReturnNullOwner { get; init; }
        public int OwnerQueryCount { get; private set; }
        public int InsertCount { get; private set; }
        public int UpdateCount { get; private set; }
        public int LastSentUpdateCount { get; private set; }

        public override Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null,
            string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            if (typeof(QueryResponseType) == typeof(List<ModellingConnection>) && query == ModellingQueries.getConnectionForNotification)
            {
                int requestedId = variables?.GetType().GetProperty("id")?.GetValue(variables) is int id ? id : 0;
                ModellingConnection? selectedConnection = requestedId == ReplacementConnection?.Id
                    ? ReplacementConnection
                    : Connection;
                List<ModellingConnection> result = selectedConnection == null ? [] : [selectedConnection];
                return Task.FromResult((QueryResponseType)(object)result);
            }
            if (typeof(QueryResponseType) == typeof(List<ModellingConnection>) && query == ModellingQueries.getInterfaceUsers)
            {
                return Task.FromResult((QueryResponseType)(object)InterfaceUsers);
            }
            if (typeof(QueryResponseType) == typeof(WfTicket) && query == RequestQueries.getTicketById)
            {
                return Task.FromResult((QueryResponseType)(object)(Ticket ?? new WfTicket()));
            }
            if (typeof(QueryResponseType) == typeof(WfTicket) && query == RequestQueries.getTicketRequesterId)
            {
                return Task.FromResult((QueryResponseType)(object)(RequesterIdTicket ?? new WfTicket
                {
                    Requester = Ticket?.Requester
                }));
            }
            if (typeof(QueryResponseType) == typeof(FwoOwner)
                && (query == OwnerQueries.getOwnerById || query == OwnerQueries.getOwnerForNotification))
            {
                OwnerQueryCount++;
                if (ReturnNullOwner)
                {
                    return Task.FromResult(default(QueryResponseType)!);
                }
                return Task.FromResult((QueryResponseType)(object)(Owner ?? new FwoOwner()));
            }
            if (typeof(QueryResponseType) == typeof(List<Ldap>) && query == AuthQueries.getLdapConnections)
            {
                return Task.FromResult((QueryResponseType)(object)new List<Ldap>());
            }
            if (typeof(QueryResponseType) == typeof(List<OwnerResponsibleType>) && query == OwnerQueries.getOwnerResponsibleTypes)
            {
                return Task.FromResult((QueryResponseType)(object)new List<OwnerResponsibleType>());
            }
            if (typeof(QueryResponseType) == typeof(List<UiUser>) && query == AuthQueries.getUserEmails)
            {
                return Task.FromResult((QueryResponseType)(object)new List<UiUser>());
            }
            if (typeof(QueryResponseType) == typeof(ReturnIdWrapper))
            {
                InsertCount++;
                return Task.FromResult((QueryResponseType)(object)new ReturnIdWrapper
                {
                    ReturnIds = [new ReturnId { Id = InsertedId }]
                });
            }
            if (typeof(QueryResponseType) == typeof(ReturnId)
                && query == NotificationQueries.updateNotificationsLastSent)
            {
                LastSentUpdateCount++;
                return Task.FromResult((QueryResponseType)(object)new ReturnId { AffectedRows = 1 });
            }
            if (typeof(QueryResponseType) == typeof(ReturnId))
            {
                UpdateCount++;
                return Task.FromResult((QueryResponseType)(object)new ReturnId { AffectedRows = 1 });
            }
            if (typeof(QueryResponseType) == typeof(List<FwoNotification>))
            {
                if (!NotificationExists)
                {
                    return Task.FromResult((QueryResponseType)(object)new List<FwoNotification>());
                }
                string response = JsonConvert.SerializeObject(new
                {
                    id = 4,
                    notification_client = NotificationClient.ToString(),
                    deadline = Deadline.ToString(),
                    recipient_to = RecipientTo.ToString(),
                    email_address_to = "",
                    recipient_cc = EmailRecipientOption.None.ToString(),
                    email_address_cc = "",
                    recipient_bcc = EmailRecipientOption.None.ToString(),
                    email_address_bcc = "",
                    logging = Logging,
                    active = Active
                });
                List<FwoNotification> notifications = JsonConvert.DeserializeObject<List<FwoNotification>>($"[{response}]")!;
                return Task.FromResult((QueryResponseType)(object)notifications);
            }
            if (typeof(QueryResponseType) == typeof(List<NotificationLogEntry>)
                && (query == NotificationQueries.getNoRecipientNotificationLogs
                    || query == NotificationQueries.getNoRecipientNotificationLogsWithoutDeadline))
            {
                return Task.FromResult((QueryResponseType)(object)new List<NotificationLogEntry>());
            }
            throw new InvalidOperationException($"Unexpected query: {query}");
        }
    }
}
