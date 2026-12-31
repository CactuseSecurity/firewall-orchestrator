using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Config.Api.Data;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Middleware.Server;

namespace FWO.Test
{
    /// <summary>
    /// Api connection for the tests of the external request handler around the provisioning of a ticket: returns the
    /// given ticket (none if null) and the open requests, keeps the task states written in the ticket, accepts the writes
    /// of additional info, and records all calls. Queries named in <see cref="FailingQueries"/> fail.
    /// </summary>
    internal sealed class WaitForPersonTestApiConn(WfTicket? ticket) : ExtTicketHandlerTestApiConn
    {
        public const int kManagementId = 1;
        public const int kDoneStateId = 631;
        public const int kRejectedStateId = 700;

        private static readonly List<WfExtState> kExtStates =
        [
            new() { Id = 1, Name = ExtStates.ExtReqInitialized.ToString(), StateId = 1 },
            new() { Id = 2, Name = ExtStates.ExtReqRequested.ToString(), StateId = 3 },
            new() { Id = 3, Name = ExtStates.ExtReqDone.ToString(), StateId = kDoneStateId },
            new() { Id = 4, Name = ExtStates.ExtReqRejected.ToString(), StateId = kRejectedStateId }
        ];

        /// <summary>An internal LDAP connection with group handling but without server: it yields no groups at once.</summary>
        private static readonly List<Ldap> kLdaps = [new() { Id = 1, GroupSearchPath = "path", UserSearchPath = "dc=fworch,dc=internal" }];

        public List<ExternalRequest> OpenRequests { get; } = [];

        /// <summary>Requests of the ticket without finish date.</summary>
        public List<ExternalRequest> UnfinishedRequests { get; } = [];

        /// <summary>Descriptions of the alerts raised.</summary>
        public List<string> AlertDescriptions { get; } = [];

        public List<(string Query, object? Variables)> Calls { get; } = [];

        /// <summary>Queries that fail with an exception.</summary>
        public HashSet<string> FailingQueries { get; } = [];

        /// <summary>
        /// Whether a failing addExtRequest stores the request before it fails, as after a lost answer: the request is then
        /// among the <see cref="UnfinishedRequests"/>.
        /// </summary>
        public bool FailedRequestIsStored { get; init; }

        /// <summary>Called with each query before it is answered; may throw to let a single call fail.</summary>
        public Action<string>? QueryHook { get; set; }

        public override async Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, QueryChunkingOptions? chunkingOptions = null)
        {
            Calls.Add((query, variables));
            QueryHook?.Invoke(query);
            if (FailingQueries.Contains(query))
            {
                if (FailedRequestIsStored && query == ExtRequestQueries.addExtRequest)
                {
                    UnfinishedRequests.Add(new ExternalRequest
                    {
                        Id = 100,
                        TicketId = Convert.ToInt64(Variable(variables, "ticketId") ?? 0L),
                        ExtQueryVariables = Variable(variables, "extQueryVariables")?.ToString() ?? ""
                    });
                }
                throw new InvalidOperationException("The query failed.");
            }
            if (query == ExtRequestQueries.getAndLockOpenRequests)
            {
                return (QueryResponseType)(object)new ExternalRequestDataHelper { ExternalRequests = OpenRequests };
            }
            if (query == ExtRequestQueries.getUnfinishedRequestsOfTicket)
            {
                return (QueryResponseType)(object)UnfinishedRequests;
            }
            if (query == MonitorQueries.getOpenAlerts)
            {
                return (QueryResponseType)(object)new List<Alert>();
            }
            if (query == MonitorQueries.addAlert)
            {
                AlertDescriptions.Add(Variable(variables, "description")?.ToString() ?? "");
                return (QueryResponseType)(object)new ReturnIdWrapper();
            }
            if (query == DeviceQueries.getManagementHierarchy)
            {
                return (QueryResponseType)(object)new List<Management> { new() { Id = kManagementId } };
            }
            if (typeof(QueryResponseType) == typeof(WfTicket))
            {
                return ticket == null ? default! : (QueryResponseType)(object)ticket;
            }
            if (typeof(QueryResponseType) == typeof(List<WfExtState>))
            {
                return (QueryResponseType)(object)kExtStates;
            }
            if (typeof(QueryResponseType) == typeof(List<Ldap>))
            {
                return (QueryResponseType)(object)kLdaps;
            }
            if (typeof(QueryResponseType) == typeof(List<DeviceSpecificConfigNodeData>))
            {
                // no device specific settings stored: the defaults apply (implementation mode Automatic)
                return (QueryResponseType)(object)new List<DeviceSpecificConfigNodeData>();
            }
            if (typeof(QueryResponseType) == typeof(ConfigItem[]))
            {
                return (QueryResponseType)(object)SimulatedUserConfig.GetAsConfigs();
            }
            if (typeof(QueryResponseType) == typeof(List<UiText>))
            {
                return (QueryResponseType)(object)new List<UiText>();
            }
            if (query == RequestQueries.updateImplementationTaskState || query == RequestQueries.updateRequestTaskState)
            {
                return (QueryResponseType)(object)new ReturnId { UpdatedIdLong = ApplyState(query, variables) };
            }
            if (query == RequestQueries.updateImplementationTaskAdditionalInfo)
            {
                return (QueryResponseType)(object)new ReturnId { UpdatedIdLong = Convert.ToInt64(Variable(variables, "id") ?? 0L) };
            }
            return await base.SendQueryAsync<QueryResponseType>(query, variables, operationName, chunkingOptions);
        }

        public List<object> VariablesOf(string query)
        {
            return [.. Calls.Where(call => call.Query == query && call.Variables != null).Select(call => call.Variables!)];
        }

        public static object? Variable(object? variables, string name)
        {
            return variables?.GetType().GetProperty(name)?.GetValue(variables);
        }

        private long ApplyState(string query, object? variables)
        {
            long id = Convert.ToInt64(Variable(variables, "id") ?? 0L);
            int stateId = Convert.ToInt32(Variable(variables, "state") ?? 0);
            WfStatefulObject? task = query == RequestQueries.updateImplementationTaskState
                ? ticket?.Tasks.SelectMany(reqTask => reqTask.ImplementationTasks).FirstOrDefault(implTask => implTask.Id == id)
                : ticket?.Tasks.FirstOrDefault(reqTask => reqTask.Id == id);
            if (task != null)
            {
                task.StateId = stateId;
            }
            return id;
        }
    }
}
