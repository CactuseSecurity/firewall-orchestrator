using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Config.Api.Data;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.ExternalSystems.Tufin.SecureChange;
using FWO.Middleware.Server;
using NUnit.Framework;
using RestSharp;
using System.Net;
using System.Reflection;
using System.Text.Json;

namespace FWO.Test
{
    /// <summary>
    /// Tests the handling of Tufin SecureChange requests by the external request sender beyond the regular cases of
    /// ExtRequestSenderTest: unreadable ticket systems, failing lock releases and updates, rejected and failed creations,
    /// retries after failed attempts, finished polls handed to the workflow, and the settings of the management of a
    /// request. The workflow finds no ticket here, so only the hand-over to it is visible.
    /// </summary>
    [TestFixture]
    [Parallelizable]
    internal class ExternalRequestSenderTest
    {
        private const long kRequestId = 1;
        private const string kPolledTicketId = "4711";
        private const string kTicketContent = "{ \"ticketText\": \"\" }";
        private const string kManagementQueryVariables = "{\"ManagementId\":[1]}";

        private static readonly ExternalTicketSystem kTicketSystem = new()
        {
            Id = 1,
            TypeId = BuiltInExternalTicketSystemTypes.TufinSecureChangeId,
            Name = "Tufin",
            Url = "https://tufin.example/securechangeworkflow/api/securechange/",
            MaxAttempts = 3,
            CyclesBetweenAttempts = 5
        };

        private readonly SimulatedGlobalConfig globalConfig = new();

        /// <summary>
        /// Answers the queries of the sender; the handler taking over a state finds no ticket. Lock releases and process
        /// updates can be made to fail.
        /// </summary>
        private sealed class SenderApiConn : ExtRequestSenderTestApiConn
        {
            public bool LockReleaseFails { get; init; }
            public bool ProcessUpdateFails { get; init; }

            public override async Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
            {
                if ((LockReleaseFails && query == ExtRequestQueries.updateExternalRequestLock) || (ProcessUpdateFails && query == ExtRequestQueries.updateExtRequestProcess))
                {
                    throw new InvalidOperationException("The update failed.");
                }
                if (typeof(QueryResponseType) == typeof(List<IpProtocol>))
                {
                    return (QueryResponseType)(object)new List<IpProtocol>();
                }
                if (typeof(QueryResponseType) == typeof(List<DeviceSpecificConfigNodeData>))
                {
                    return (QueryResponseType)(object)new List<DeviceSpecificConfigNodeData>();
                }
                return await base.SendQueryAsync<QueryResponseType>(query, variables, operationName, chunkingOptions);
            }
        }

        /// <summary>A SecureChange client whose calls fail, e.g. by a timeout.</summary>
        private sealed class FailingSCClient(ExternalTicketSystem ticketSystem) : SCClient(ticketSystem, true)
        {
            public override Task<RestResponse<int>> RestCall(RestRequest request, string restEndPoint)
            {
                throw new HttpRequestException("The call timed out.");
            }
        }

        private static ExternalRequest NewRequest(int attempts = 0)
        {
            return new()
            {
                Id = kRequestId,
                TicketId = 1,
                TaskNumber = 1,
                ExtTicketSystem = JsonSerializer.Serialize(kTicketSystem),
                ExtRequestState = ExtStates.ExtReqInitialized.ToString(),
                ExtRequestContent = kTicketContent,
                Attempts = attempts,
                Locked = true
            };
        }

        private static ExternalRequest PolledRequest(ExtStates state, string extQueryVariables = "")
        {
            ExternalRequest request = NewRequest();
            request.ExtRequestState = state.ToString();
            request.ExtTicketId = kPolledTicketId;
            request.ExtQueryVariables = extQueryVariables;
            return request;
        }

        private static SimulatedSCClient ClientAnswering(string restEndPoint, RestResponse<int> response)
        {
            SimulatedSCClient client = new(kTicketSystem);
            client.EnqueueResponse(restEndPoint, response);
            return client;
        }

        private static SimulatedSCClient PollClient(string status)
        {
            return ClientAnswering($"tickets/{kPolledTicketId}", new(new())
            {
                StatusCode = HttpStatusCode.OK,
                Content = $"{{\"ticket\": {{\"id\": {kPolledTicketId}, \"status\": \"{status}\" }} }}"
            });
        }

        private static SimulatedSCClient CreationClient(HttpStatusCode statusCode, string content)
        {
            return ClientAnswering("tickets.json", new(new()) { StatusCode = statusCode, Content = content });
        }

        [TestCase("not json")]
        [TestCase("null")]
        public async Task Run_TicketSystemNotReadable_DiscardsTheRequest(string extTicketSystem)
        {
            ExternalRequest request = NewRequest();
            request.ExtTicketSystem = extTicketSystem;
            SenderApiConn apiConnection = new() { OpenRequests = [request] };
            using ExternalRequestSender sender = new(apiConnection, globalConfig);

            List<string> failedRequests = await sender.Run();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(failedRequests, Is.Empty);
                Assert.That(apiConnection.UpdateExtRequestFinal.Single(), Does.Contain(ExtStates.ExtReqDiscarded.ToString()));
                Assert.That(request.Locked, Is.False);
            }
        }

        [Test]
        public async Task Run_LockReleaseFails_ReportsTheRequestAndEndsTheRun()
        {
            ExternalRequest request = NewRequest();
            request.ExtTicketSystem = "not json";
            SenderApiConn apiConnection = new() { OpenRequests = [request], LockReleaseFails = true };
            using ExternalRequestSender sender = new(apiConnection, globalConfig);

            List<string> failedRequests = await sender.Run();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(failedRequests.Single(), Does.Contain($"Request Id: {kRequestId}"));
                Assert.That(request.Locked, Is.True, "neither release succeeded");
            }
        }

        [Test]
        public async Task Run_CreationRejectedPermanently_RejectsTheRequest()
        {
            SenderApiConn apiConnection = new() { OpenRequests = [NewRequest()] };
            using ExternalRequestSender sender = new(apiConnection, globalConfig, CreationClient(HttpStatusCode.BadRequest, "ILLEGAL_ARGUMENT_ERROR"));

            List<string> failedRequests = await sender.Run();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(failedRequests.Single(), Does.Contain($"Request Id: {kRequestId}"));
                Assert.That(apiConnection.UpdateExtRequestCreation.Single(), Does.Contain(ExtStates.ExtReqRejected.ToString()));
                Assert.That(apiConnection.TriedToGetLdapsForHandleStateChange, Is.EqualTo(1), "the rejection is handed to the workflow");
            }
        }

        [Test]
        public async Task Run_CreationFailedTemporarily_KeepsTheRequestForTheNextAttempt()
        {
            SenderApiConn apiConnection = new() { OpenRequests = [NewRequest()] };
            using ExternalRequestSender sender = new(apiConnection, globalConfig,
                CreationClient(HttpStatusCode.InternalServerError, "GENERAL_ERROR Unable to rollback against JDBC Connection"));

            List<string> failedRequests = await sender.Run();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(failedRequests.Single(), Does.Contain($"Request Id: {kRequestId}"));
                Assert.That(apiConnection.UpdateExtRequestCreation.Single(), Does.Contain(ExtStates.ExtReqFailed.ToString()).And.Contain("attempts = 1"));
                Assert.That(apiConnection.TriedToGetLdapsForHandleStateChange, Is.Zero);
            }
        }

        [Test]
        public async Task Run_CreatedWithTheIdInARelativeLocation_StoresTheExternalTicketId()
        {
            SenderApiConn apiConnection = new() { OpenRequests = [NewRequest()] };
            SimulatedSCClient client = ClientAnswering("tickets.json", new(new())
            {
                StatusCode = HttpStatusCode.Created,
                Content = "{}",
                Headers = [new HeaderParameter("Location", "tickets/4714")]
            });
            using ExternalRequestSender sender = new(apiConnection, globalConfig, client);

            List<string> failedRequests = await sender.Run();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(failedRequests, Is.Empty);
                Assert.That(apiConnection.UpdateExtRequestCreation.Single(), Does.Contain(ExtStates.ExtReqRequested.ToString()).And.Contain("extTicketId = 4714"));
                Assert.That(apiConnection.TriedToGetLdapsForHandleStateChange, Is.EqualTo(1));
            }
        }

        [Test]
        public async Task Run_SendingFailsBeforeTheLastAttempt_WaitsBeforeTheNextOne()
        {
            SenderApiConn apiConnection = new() { OpenRequests = [NewRequest()] };
            using ExternalRequestSender sender = new(apiConnection, globalConfig, new FailingSCClient(kTicketSystem));

            List<string> failedRequests = await sender.Run();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(failedRequests, Is.Empty);
                Assert.That(apiConnection.UpdateExtRequestCreation.Single(), Does.Contain(ExtStates.ExtReqFailed.ToString())
                    .And.Contain("waitCycles = 5").And.Contain("attempts = 1"));
            }
        }

        [Test]
        public async Task Run_SendingFailsAtTheLastAttempt_RejectsTheRequest()
        {
            SenderApiConn apiConnection = new() { OpenRequests = [NewRequest(kTicketSystem.MaxAttempts - 1)] };
            using ExternalRequestSender sender = new(apiConnection, globalConfig, new FailingSCClient(kTicketSystem));

            List<string> failedRequests = await sender.Run();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(failedRequests.Single(), Does.Contain($"Request Id: {kRequestId}"));
                Assert.That(apiConnection.UpdateExtRequestCreation.Single(), Does.Contain(ExtStates.ExtReqRejected.ToString()).And.Contain("attempts = 3"));
                Assert.That(apiConnection.TriedToGetLdapsForHandleStateChange, Is.EqualTo(1));
            }
        }

        [TestCase("Closed", ExtStates.ExtReqDone)]
        [TestCase("Rejected", ExtStates.ExtReqRejected)]
        public async Task Run_PolledFinished_HandsTheRequestToTheWorkflow(string status, ExtStates expectedState)
        {
            SenderApiConn apiConnection = new() { OpenRequests = [PolledRequest(ExtStates.ExtReqInProgress)] };
            using ExternalRequestSender sender = new(apiConnection, globalConfig, PollClient(status));

            List<string> failedRequests = await sender.Run();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(failedRequests, Is.Empty);
                Assert.That(apiConnection.UpdateExtRequestProcess.Single(), Does.Contain(expectedState.ToString()));
                Assert.That(apiConnection.TriedToGetLdapsForHandleStateChange, Is.EqualTo(1));
            }
        }

        [Test]
        public async Task Run_PolledInProgressAfterRequested_TakesTheProgressOver()
        {
            SenderApiConn apiConnection = new() { OpenRequests = [PolledRequest(ExtStates.ExtReqRequested)] };
            using ExternalRequestSender sender = new(apiConnection, globalConfig, PollClient("In Progress"));

            List<string> failedRequests = await sender.Run();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(failedRequests, Is.Empty);
                Assert.That(apiConnection.TriedToGetLdapsForHandleStateChange, Is.EqualTo(1));
            }
        }

        [Test]
        public async Task Run_ProcessUpdateFails_IsOnlyLogged()
        {
            ExternalRequest request = PolledRequest(ExtStates.ExtReqInProgress);
            SenderApiConn apiConnection = new() { OpenRequests = [request], ProcessUpdateFails = true };
            using ExternalRequestSender sender = new(apiConnection, globalConfig, PollClient("In Progress"));

            List<string> failedRequests = await sender.Run();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(failedRequests, Is.Empty);
                Assert.That(request.LastProcessingResponse, Does.Contain("In Progress"));
                Assert.That(request.Locked, Is.False);
            }
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task Run_ManagementSettingsNotAvailable_PollsWithTheStoredSystem(bool settingsLoadingFails)
        {
            SenderApiConn apiConnection = new() { OpenRequests = [PolledRequest(ExtStates.ExtReqInProgress, kManagementQueryVariables)] };
            List<int> loadedManagementIds = [];
            using ExternalRequestSender sender = new(apiConnection, globalConfig, PollClient("In Progress"))
            {
                ManagementSettingsLoader = management =>
                {
                    loadedManagementIds.Add(management.Id);
                    return settingsLoadingFails
                        ? throw new InvalidOperationException("The settings cannot be read.")
                        : Task.FromResult<GlobalDeviceSpecificSettings?>(null);
                }
            };

            List<string> failedRequests = await sender.Run();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(failedRequests, Is.Empty);
                Assert.That(loadedManagementIds, Is.EqualTo(new List<int> { 1 }));
                Assert.That(apiConnection.UpdateExtRequestProcess.Single(), Does.Contain(ExtStates.ExtReqInProgress.ToString()));
            }
        }

        [Test]
        public async Task Run_ManagementWithoutStoredSettings_PollsWithTheDefaults()
        {
            SenderApiConn apiConnection = new() { OpenRequests = [PolledRequest(ExtStates.ExtReqInProgress, kManagementQueryVariables)] };
            using ExternalRequestSender sender = new(apiConnection, globalConfig, PollClient("In Progress"));

            List<string> failedRequests = await sender.Run();

            using (Assert.EnterMultipleScope())
            {
                Assert.That(failedRequests, Is.Empty);
                Assert.That(apiConnection.UpdateExtRequestProcess.Single(), Does.Contain(ExtStates.ExtReqInProgress.ToString()));
            }
        }

        /// <summary>The steps of a request need the ticket system read by the run; without it they stop at once.</summary>
        [TestCase("SendRequest")]
        [TestCase("PollState")]
        public async Task Step_WithoutTicketSystem_Fails(string methodName)
        {
            using ExternalRequestSender sender = new(new SenderApiConn(), globalConfig);
            MethodInfo method = typeof(ExternalRequestSender).GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Instance)
                ?? throw new InvalidOperationException($"{methodName} not found.");

            InvalidOperationException? exception = await Assert.ThrowsAsync<InvalidOperationException>(async () => await (Task)method.Invoke(sender, [NewRequest()])!);

            Assert.That(exception?.Message, Is.EqualTo("No external ticket system loaded."));
        }

        [Test]
        public void Dispose_Twice_DisposesOnce()
        {
            ExternalRequestSender sender = new(new SenderApiConn(), globalConfig);

            sender.Dispose();

            Assert.That(sender.Dispose, Throws.Nothing);
        }
    }
}
