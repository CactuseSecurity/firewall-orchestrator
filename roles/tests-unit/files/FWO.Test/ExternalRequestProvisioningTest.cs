using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Middleware.Server;
using NUnit.Framework;

namespace FWO.Test
{
    /// <summary>
    /// Tests that ExternalRequestProvisioning, called by the state action "Create external requests", hands the
    /// provisioning of a ticket and of a single implementation task to an external request handler of its own, with
    /// the device specific settings in effect (none stored: implementation mode Automatic).
    /// </summary>
    [TestFixture]
    [NonParallelizable]
    internal class ExternalRequestProvisioningTest
    {
        private const long kTicketId = 63;
        private const long kReqTaskId = 501;
        private const long kImplTaskId = 70;
        private const int kOpenStateId = 210;

        private static WfTicket Ticket()
        {
            WfReqTask reqTask = new()
            {
                Id = kReqTaskId,
                Title = "Group",
                TicketId = kTicketId,
                TaskNumber = 1,
                TaskType = WfTaskType.group_create.ToString(),
                ManagementId = WaitForPersonTestApiConn.kManagementId,
                StateId = kOpenStateId
            };
            reqTask.ImplementationTasks.Add(new WfImplTask
            {
                Id = kImplTaskId,
                Title = "Implementation",
                ReqTaskId = kReqTaskId,
                TicketId = kTicketId,
                TaskNumber = 1,
                TaskType = reqTask.TaskType,
                ManagementId = WaitForPersonTestApiConn.kManagementId,
                StateId = kOpenStateId
            });
            return new WfTicket { Id = kTicketId, Title = "Ticket", StateId = kOpenStateId, Tasks = [reqTask] };
        }

        private static List<object?> CreatedImplTaskIds(WaitForPersonTestApiConn apiConnection)
        {
            return [.. apiConnection.VariablesOf(ExtRequestQueries.addExtRequest).Select(variables => WaitForPersonTestApiConn.Variable(variables, "implTaskId"))];
        }

        [Test]
        public async Task StartProvisioning_OpenTask_CreatesTheFirewallWriteRequest()
        {
            WaitForPersonTestApiConn apiConnection = new(Ticket());

            bool result = await new ExternalRequestProvisioning().StartProvisioning(apiConnection, new SimulatedUserConfig(), kTicketId, null);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.True);
                Assert.That(CreatedImplTaskIds(apiConnection), Is.EqualTo(new List<object?> { kImplTaskId }));
            }
        }

        [Test]
        public async Task StartProvisioning_TicketNotFound_CreatesNothing()
        {
            WaitForPersonTestApiConn apiConnection = new(null);

            bool result = await new ExternalRequestProvisioning().StartProvisioning(apiConnection, new SimulatedUserConfig(), kTicketId, null, true);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.False);
                Assert.That(CreatedImplTaskIds(apiConnection), Is.Empty);
            }
        }

        [Test]
        public async Task ProvisionImplTask_OpenTask_CreatesItsFirewallWriteRequest()
        {
            WaitForPersonTestApiConn apiConnection = new(Ticket());

            bool result = await new ExternalRequestProvisioning().ProvisionImplTask(apiConnection, new SimulatedUserConfig(), kTicketId, kImplTaskId, true);

            List<object> created = apiConnection.VariablesOf(ExtRequestQueries.addExtRequest);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.True);
                Assert.That(CreatedImplTaskIds(apiConnection), Is.EqualTo(new List<object?> { kImplTaskId }));
                Assert.That(WaitForPersonTestApiConn.Variable(created[0], "extQueryVariables")?.ToString(), Does.Contain("\"SingleImplTask\":[1]"));
            }
        }

        [Test]
        public async Task ProvisionImplTask_UnknownTask_CreatesNothing()
        {
            WaitForPersonTestApiConn apiConnection = new(Ticket());

            bool result = await new ExternalRequestProvisioning().ProvisionImplTask(apiConnection, new SimulatedUserConfig(), kTicketId, 99);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.False);
                Assert.That(CreatedImplTaskIds(apiConnection), Is.Empty);
            }
        }
    }
}
