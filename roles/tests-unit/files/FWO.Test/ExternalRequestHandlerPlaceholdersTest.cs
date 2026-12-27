using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.Workflow;
using FWO.ExternalSystems.FirewallWrite;
using FWO.Middleware.Server;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Tests the handling of the implementation task of a firewall write request around its modelling placeholders
    /// (ExternalRequestHandlerPlaceholders): without the task loaded nothing is substituted or commented, data that
    /// cannot be loaded makes the task not writable, a failing comment is only logged, and a request writing a single
    /// task is discarded without continuing the provisioning.
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    internal class ExternalRequestHandlerPlaceholdersTest
    {
        private const long kTicketId = 62;
        private const long kRequestId = 6;
        private const long kReqTaskId = 401;
        private const long kImplTaskId = 50;
        private const int kOpenStateId = 210;
        private const string kCommentText = "placeholders substituted";

        /// <summary>A ticket with an access request task of a modelled connection and its implementation task.</summary>
        private static WfTicket Ticket()
        {
            WfReqTask reqTask = new()
            {
                Id = kReqTaskId,
                Title = "Connection",
                TicketId = kTicketId,
                TaskNumber = 1,
                TaskType = WfTaskType.access.ToString(),
                ManagementId = WaitForPersonTestApiConn.kManagementId,
                StateId = kOpenStateId,
                AdditionalInfo = "{\"ConnId\":\"7\"}"
            };
            reqTask.ImplementationTasks.Add(ImplTask());
            return new WfTicket { Id = kTicketId, Title = "Ticket", StateId = kOpenStateId, Tasks = [reqTask] };
        }

        private static WfImplTask ImplTask()
        {
            return new WfImplTask
            {
                Id = kImplTaskId,
                Title = "Implementation",
                ReqTaskId = kReqTaskId,
                TicketId = kTicketId,
                TaskNumber = 1,
                TaskType = WfTaskType.access.ToString(),
                ManagementId = WaitForPersonTestApiConn.kManagementId,
                StateId = kOpenStateId
            };
        }

        private static ExternalRequest WriteRequest(string extQueryVariables = "{\"ManagementId\":[1]}")
        {
            return new ExternalRequest
            {
                Id = kRequestId,
                TicketId = kTicketId,
                TaskNumber = 1,
                ImplTaskId = kImplTaskId,
                ExtRequestType = WfTaskType.access.ToString(),
                ExtRequestState = ExtStates.ExtReqInProgress.ToString(),
                ExtQueryVariables = extQueryVariables
            };
        }

        private static ExternalRequestHandler CreateHandler(WaitForPersonTestApiConn apiConnection)
        {
            return new ExternalRequestHandler(new SimulatedUserConfig(), apiConnection, null).WithProvisioningSettings(new GlobalDeviceSpecificSettings());
        }

        [Test]
        public async Task SubstituteModellingPlaceholders_NoTaskLoaded_ReturnsTheTaskUnchanged()
        {
            WaitForPersonTestApiConn apiConnection = new(Ticket());
            using ExternalRequestHandler handler = CreateHandler(apiConnection);
            WfImplTask implTask = ImplTask();

            ModellingPlaceholderResult result = await handler.SubstituteModellingPlaceholders(implTask);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result.ImplTask, Is.SameAs(implTask));
                Assert.That(result.Note, Is.Null);
                Assert.That(result.IsWritable, Is.True);
                Assert.That(apiConnection.VariablesOf(ModellingQueries.getConnectionById), Is.Empty);
            }
        }

        [Test]
        public async Task SubstituteModellingPlaceholders_ConnectionNotLoadable_IsNotWritable()
        {
            WaitForPersonTestApiConn apiConnection = new(Ticket());
            apiConnection.FailingQueries.Add(ModellingQueries.getConnectionById);
            using ExternalRequestHandler handler = CreateHandler(apiConnection);
            (WfImplTask? implTask, _) = await handler.LoadImplTaskOfRequest(WriteRequest());

            ModellingPlaceholderResult result = await handler.SubstituteModellingPlaceholders(implTask!);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result.IsWritable, Is.False);
                Assert.That(result.NotWritableReason, Does.Contain("could not be loaded; implement it manually"));
                Assert.That(result.ImplTask, Is.SameAs(implTask));
            }
        }

        [Test]
        public async Task AddImplTaskComment_TaskLoaded_AddsTheComment()
        {
            WaitForPersonTestApiConn apiConnection = new(Ticket());
            using ExternalRequestHandler handler = CreateHandler(apiConnection);
            (WfImplTask? implTask, _) = await handler.LoadImplTaskOfRequest(WriteRequest());

            await handler.AddImplTaskComment(implTask!, kCommentText);

            List<object> comments = apiConnection.VariablesOf(RequestQueries.newComment);
            Assert.That(comments, Has.Count.EqualTo(1));
            Assert.That(WaitForPersonTestApiConn.Variable(comments[0], "text"), Is.EqualTo(kCommentText));
        }

        [Test]
        public async Task AddImplTaskComment_NoTaskLoaded_AddsNothing()
        {
            WaitForPersonTestApiConn apiConnection = new(Ticket());
            using ExternalRequestHandler handler = CreateHandler(apiConnection);

            await handler.AddImplTaskComment(ImplTask(), kCommentText);

            Assert.That(apiConnection.VariablesOf(RequestQueries.newComment), Is.Empty);
        }

        [Test]
        public async Task AddImplTaskComment_TaskOfABrokenTicket_IsOnlyLogged()
        {
            WfTicket ticket = Ticket();
            ticket.Tasks[0].ImplementationTasks[0].Comments = null!;
            WaitForPersonTestApiConn apiConnection = new(ticket);
            using ExternalRequestHandler handler = CreateHandler(apiConnection);
            (WfImplTask? implTask, _) = await handler.LoadImplTaskOfRequest(WriteRequest());

            Assert.That(async () => await handler.AddImplTaskComment(implTask!, kCommentText), Throws.Nothing);
        }

        [Test]
        public async Task DiscardNotWritableRequest_SingleTaskWithoutLoadedTicket_OnlyDiscardsTheRequest()
        {
            WaitForPersonTestApiConn apiConnection = new(Ticket());
            using ExternalRequestHandler handler = CreateHandler(apiConnection);
            ExternalRequest request = WriteRequest("{\"ManagementId\":[1],\"SingleImplTask\":[1]}");

            await handler.DiscardNotWritableRequest(request, ImplTask(), "it has a placeholder.");

            List<object> finished = apiConnection.VariablesOf(ExtRequestQueries.updateExtRequestFinal);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(request.LastMessage, Is.EqualTo("Not written: it has a placeholder."));
                Assert.That(finished, Has.Count.EqualTo(1));
                Assert.That(WaitForPersonTestApiConn.Variable(finished[0], "extRequestState"), Is.EqualTo(ExtStates.ExtReqDiscarded.ToString()));
                Assert.That(apiConnection.AlertDescriptions, Is.Empty, "no task of a loaded ticket to report");
                Assert.That(apiConnection.VariablesOf(ExtRequestQueries.addExtRequest), Is.Empty, "nothing follows a single task");
            }
        }
    }
}
