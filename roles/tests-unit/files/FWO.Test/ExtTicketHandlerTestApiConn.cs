using GraphQL;
using FWO.Basics;
using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Services;
using FWO.Services.Workflow;
using AngleSharp.Common;

namespace FWO.Test
{
    internal class ExtTicketHandlerTestApiConn : SimulatedApiConnection
    {
        public string? CloseHistoryMessage { get; set; }
        public List<string> History = [];
        public List<string> WorkflowChanges = [];
        public string? AddHistoryMessage { get; set; }
        public string? AddExtRequestVars { get; set; }
        public string? AddedExtTicketSystem { get; set; }
        public string? AddedExtQueryVariables { get; set; }
        public Credential? Credential { get; set; }
        public List<string> CredentialQueryVars { get; } = [];
        public UiUser? TicketRequester { get; set; }
        public bool OmitExtReqRequestedStateMapping { get; set; }

        /// <summary>Internal state ExtReqRejected maps to; no mapping if null.</summary>
        public int? ExtReqRejectedStateId { get; set; }

        /// <summary>Internal state ExtReqDone maps to.</summary>
        public int ExtReqDoneStateId { get; set; } = 631;

        /// <summary>Internal state ExtReqInProgress maps to; no mapping if null.</summary>
        public int? ExtReqInProgressStateId { get; set; }

        /// <summary>Variables of the requests finished (acknowledged) by the handler.</summary>
        public List<string> FinishedRequests { get; } = [];

        /// <summary>Start and stop of the request tasks as sent with their state updates.</summary>
        public List<(long Id, DateTime? Start, DateTime? Stop)> ReqTaskTimeUpdates { get; } = [];

        /// <summary>Handlers (user ids) of the request tasks as sent with their state updates.</summary>
        public List<(long Id, int? Handler)> ReqTaskHandlerUpdates { get; } = [];
        public bool ApprovalPhaseActive { get; set; }
        public bool ApprovalPhaseActiveForMasterOnly { get; set; }
        public bool ApprovalPhaseActiveForTaskTypesOnly { get; set; }

        /// <summary>Activates the planning phase of all state matrices.</summary>
        public bool PlanningPhaseActive { get; set; }
        public bool ReturnNullOnFirstTicketQuery { get; set; }
        public int TicketQueryCount { get; private set; }
        readonly string masterStateMatrix = "{\"config_value\":{\"request\":{\"matrix\":{\"0\":[0,49,620],\"49\":[49,620],\"620\":[620],\"1\":[1,2,3,4,630,631],\"2\":[1,2,3,4,630,631],\"3\":[3,4,630,631],\"4\":[4,630,631],\"630\":[630],\"631\":[631]},\"derived_states\":{\"0\":0,\"49\":49,\"620\":620,\"1\":1,\"2\":2,\"3\":3,\"4\":4,\"630\":630,\"631\":631},\"lowest_input_state\":0,\"lowest_start_state\":1,\"lowest_end_state\":49,\"active\":true},\"approval\":{\"matrix\":{\"49\":[60],\"60\":[60,99,610],\"99\":[99],\"610\":[610]},\"derived_states\":{\"49\":49,\"60\":60,\"99\":99,\"610\":610},\"lowest_input_state\":49,\"lowest_start_state\":60,\"lowest_end_state\":99,\"active\":false},\"planning\":{\"matrix\":{\"99\":[110],\"110\":[110,120,130,149],\"120\":[120,110,130,149],\"130\":[130,110,120,149,610],\"149\":[149],\"610\":[610]},\"derived_states\":{\"99\":99,\"110\":110,\"120\":110,\"130\":110,\"149\":149,\"610\":610},\"lowest_input_state\":99,\"lowest_start_state\":110,\"lowest_end_state\":149,\"active\":false},\"verification\":{\"matrix\":{\"149\":[160],\"160\":[160,199,610],\"199\":[199],\"610\":[610]},\"derived_states\":{\"149\":149,\"160\":160,\"199\":199,\"610\":610},\"lowest_input_state\":149,\"lowest_start_state\":160,\"lowest_end_state\":199,\"active\":false},\"implementation\":{\"matrix\":{\"99\":[210],\"210\":[210,220,249],\"220\":[220,210,249,610],\"249\":[249],\"610\":[610],\"49\":[49,600,610]},\"derived_states\":{\"99\":99,\"210\":210,\"220\":210,\"249\":249,\"610\":610,\"49\":49},\"lowest_input_state\":49,\"lowest_start_state\":210,\"lowest_end_state\":249,\"active\":true},\"review\":{\"matrix\":{\"249\":[260],\"260\":[260,270,299],\"270\":[210,270,260,299,610],\"299\":[299],\"610\":[610]},\"derived_states\":{\"249\":249,\"260\":260,\"270\":260,\"299\":299,\"610\":610},\"lowest_input_state\":249,\"lowest_start_state\":260,\"lowest_end_state\":299,\"active\":false},\"recertification\":{\"matrix\":{\"299\":[310],\"310\":[310,349,400],\"349\":[349],\"400\":[400]},\"derived_states\":{\"299\":299,\"310\":310,\"349\":349,\"400\":400},\"lowest_input_state\":299,\"lowest_start_state\":310,\"lowest_end_state\":349,\"active\":false}}}";
        readonly static WfReqElement srcARElem = new()
        {
            Id = 1,
            RequestAction = RequestAction.create.ToString(),
            GroupName = "ARxx12345-100",
            Field = ElemFieldType.source.ToString()
        };
        readonly static WfReqElement dstARElem = new()
        {
            Id = 2,
            RequestAction = RequestAction.create.ToString(),
            GroupName = "ARxx12345-101",
            Field = ElemFieldType.destination.ToString()
        };
        readonly static WfReqElement svcElem = new()
        {
            Id = 3,
            RequestAction = RequestAction.create.ToString(),
            Name = "Svc1",
            Port = 1000,
            ProtoId = 6,
            Field = ElemFieldType.service.ToString()
        };
        readonly static WfReqElement ruleElem = new()
        {
            Id = 3,
            RequestAction = RequestAction.create.ToString(),
            Name = "Rule1",
            RuleUid = "1234567",
            Field = ElemFieldType.rule.ToString()
        };
        readonly static WfReqElement followUpObjElem = new()
        {
            Id = 4,
            RequestAction = RequestAction.create.ToString(),
            GroupName = "ARxx12345-102",
            Name = "AppServerY",
            IpString = "123.0.0.9/32",
            Field = ElemFieldType.source.ToString()
        };

        readonly static WfReqTask reqTask1 = new()
        {
            Id = 1,
            Title = "Task1",
            TicketId = 123,
            TaskNumber = 1,
            TaskType = WfTaskType.group_create.ToString(),
            ManagementId = 1,
            Elements = [srcARElem],
            AdditionalInfo = "{\"ConnId\":\"1\"}"
        };
        readonly static WfReqTask reqTask2 = new()
        {
            Id = 2,
            Title = "Task2",
            TicketId = 123,
            TaskNumber = 2,
            TaskType = WfTaskType.access.ToString(),
            ManagementId = 1,
            Elements = [srcARElem, dstARElem, svcElem],
            AdditionalInfo = "{\"ConnId\":\"1\"}"
        };
        readonly static WfReqTask reqTask3 = new()
        {
            Id = 3,
            Title = "Task3",
            TicketId = 123,
            TaskNumber = 3,
            TaskType = WfTaskType.access.ToString(),
            ManagementId = 1,
            Elements = [srcARElem, dstARElem, svcElem],
            AdditionalInfo = "{\"ConnId\":\"1\"}"
        };
        readonly static WfReqTask reqTask4 = new()
        {
            Id = 4,
            Title = "Task4",
            TicketId = 123,
            TaskNumber = 4,
            TaskType = WfTaskType.rule_modify.ToString(),
            ManagementId = 1,
            Elements = [srcARElem, dstARElem, svcElem, ruleElem],
            AdditionalInfo = "{\"ConnId\":\"1\"}",
            SelectedDevices = "[2]"
        };
        readonly static WfReqTask reqTask5 = new()
        {
            Id = 5,
            Title = "Task5",
            TicketId = 123,
            TaskNumber = 5,
            TaskType = WfTaskType.rule_modify.ToString(),
            ManagementId = 1,
            Elements = [srcARElem, dstARElem, svcElem, ruleElem],
            AdditionalInfo = "{\"ConnId\":\"1\"}",
            SelectedDevices = "[2]"
        };
        readonly static WfReqTask reqTask6 = new()
        {
            Id = 6,
            Title = "Task6",
            TicketId = 123,
            TaskNumber = 6,
            TaskType = WfTaskType.rule_delete.ToString(),
            ManagementId = 1,
            Elements = [srcARElem, dstARElem, svcElem, ruleElem],
            AdditionalInfo = "{\"ConnId\":\"1\"}",
            SelectedDevices = "[1]"
        };
        readonly static WfReqTask reqTask7 = new()
        {
            Id = 7,
            Title = "Task7",
            TicketId = 123,
            TaskNumber = 7,
            TaskType = WfTaskType.rule_delete.ToString(),
            ManagementId = 1,
            Elements = [srcARElem, dstARElem, svcElem, ruleElem],
            AdditionalInfo = "{\"ConnId\":\"1\"}",
            SelectedDevices = "[2]"
        };
        readonly static WfReqTask reqTask8 = new()
        {
            Id = 8,
            Title = "Task8",
            TicketId = 123,
            TaskNumber = 8,
            TaskType = WfTaskType.rule_delete.ToString(),
            ManagementId = 1,
            Elements = [srcARElem, dstARElem, svcElem, ruleElem],
            AdditionalInfo = "{\"ConnId\":\"2\"}",
            SelectedDevices = "[1,2]"
        };
        readonly static WfReqTask reqTask9 = new()
        {
            Id = 9,
            Title = "Task9",
            TicketId = 123,
            TaskNumber = 9,
            TaskType = WfTaskType.group_create.ToString(),
            ManagementId = 1,
            Elements = [followUpObjElem],
            AdditionalInfo = "{\"ConnId\":\"3\",\"GrpName\":\"ARxx12345-102\"}"
        };

        readonly static WfTicket ticket123 = new() { Id = 123, Title = "Ticket1", Tasks = [reqTask1, reqTask2, reqTask3, reqTask4, reqTask5, reqTask6, reqTask7, reqTask8, reqTask9] };

        public ExtTicketHandlerTestApiConn()
        {
            ResetTicketTasks();
        }

        public static void ResetTicketTasks()
        {
            // the handler replaces tasks of the shared ticket by updated copies
            ticket123.Tasks = [reqTask1, reqTask2, reqTask3, reqTask4, reqTask5, reqTask6, reqTask7, reqTask8, reqTask9];
            foreach (WfReqTask reqTask in ticket123.Tasks)
            {
                reqTask.Start = null;
                reqTask.Stop = null;
                reqTask.CurrentHandler = null;
            }
            reqTask1.StateId = 0;
            reqTask1.AdditionalInfo = "{\"ConnId\":\"1\"}";
            reqTask2.StateId = 0;
            reqTask2.AdditionalInfo = "{\"ConnId\":\"1\"}";
            reqTask3.StateId = 0;
            reqTask3.AdditionalInfo = "{\"ConnId\":\"1\"}";
            reqTask4.StateId = 0;
            reqTask4.AdditionalInfo = "{\"ConnId\":\"1\"}";
            reqTask4.SelectedDevices = "[2]";
            reqTask4.ImplementationTasks =
            [
                new()
                {
                    Id = 401,
                    ReqTaskId = reqTask4.Id,
                    TaskType = reqTask4.TaskType,
                    TaskNumber = 1,
                    DeviceId = 1
                }
            ];
            reqTask5.StateId = 0;
            reqTask5.AdditionalInfo = "{\"ConnId\":\"1\"}";
            reqTask5.ImplementationTasks = [];
            reqTask6.StateId = 0;
            reqTask6.AdditionalInfo = "{\"ConnId\":\"1\"}";
            reqTask6.ImplementationTasks = [];
            reqTask7.StateId = 0;
            reqTask7.AdditionalInfo = "{\"ConnId\":\"1\"}";
            reqTask7.ImplementationTasks = [];
            reqTask8.StateId = 0;
            reqTask8.AdditionalInfo = "{\"ConnId\":\"2\"}";
            reqTask8.ImplementationTasks = [];
            reqTask9.StateId = 0;
            reqTask9.AdditionalInfo = "{\"ConnId\":\"3\",\"GrpName\":\"ARxx12345-102\"}";
            reqTask9.ImplementationTasks = [];
        }

        private static WfReqTask? FindReqTaskById(long id)
        {
            return ticket123.Tasks.FirstOrDefault(task => task.Id == id);
        }

        public static WfReqTask? GetReqTaskById(long id)
        {
            return FindReqTaskById(id);
        }

        public static WfReqTask? GetReqTaskByNumber(int taskNumber)
        {
            return ticket123.Tasks.FirstOrDefault(task => task.TaskNumber == taskNumber);
        }

        public static void SetReqTaskState(long id, int stateId)
        {
            WfReqTask? task = FindReqTaskById(id);
            if (task != null)
            {
                task.StateId = stateId;
            }
        }

        public static void SetReqTaskAddInfo(long id, string key, string value)
        {
            WfReqTask? task = FindReqTaskById(id);
            if (task != null)
            {
                task.SetAddInfo(key, value);
            }
        }

        /// <summary>
        /// Records a history entry, keeping workflow change log entries apart from modelling history entries.
        /// </summary>
        private void RecordHistoryEntry(object variables)
        {
            string? historyEntry = variables.ToString();
            if (historyEntry == null)
            {
                return;
            }
            string? module = variables.GetType().GetProperty("module")?.GetValue(variables)?.ToString();
            if (module == GlobalConst.kModuleWorkflow)
            {
                WorkflowChanges.Add(historyEntry);
            }
            else
            {
                History.Add(historyEntry);
            }
        }

        public override async Task<QueryResponseType> SendQueryAsync<QueryResponseType>(string query, object? variables = null, string? operationName = null, FWO.Api.Client.QueryChunkingOptions? chunkingOptions = null)
        {
            if (query == FWO.Api.Client.Queries.RequestQueries.getActiveStateMatrixConfigurationAllTaskTypes)
            {
                return await StateMatrixConfigurationTestHelper.AnswerForAllTaskTypes<QueryResponseType>(this);
            }
            await DefaultInit.DoNothing(); // qad avoid compiler warning
            Type responseType = typeof(QueryResponseType);
            if (responseType == typeof(List<WfExtState>))
            {
                List<WfExtState>? extStates =
                [
                    new(){ Id = 1, Name = "ExtReqInitialized", StateId = 1 }
                ];

                if (!OmitExtReqRequestedStateMapping)
                {
                    extStates.Add(new() { Id = 2, Name = "ExtReqRequested", StateId = 3 });
                }

                extStates.Add(new() { Id = 3, Name = "ExtReqDone", StateId = ExtReqDoneStateId });
                if (ExtReqRejectedStateId != null)
                {
                    extStates.Add(new() { Id = 4, Name = "ExtReqRejected", StateId = ExtReqRejectedStateId });
                }
                if (ExtReqInProgressStateId != null)
                {
                    extStates.Add(new() { Id = 5, Name = "ExtReqInProgress", StateId = ExtReqInProgressStateId });
                }
                GraphQLResponse<dynamic> response = new() { Data = extStates };
                return response.Data;
            }
            else if (responseType == typeof(List<IpProtocol>))
            {
                List<IpProtocol>? ipProtocols =
                [
                    new(){ Id = 6, Name = "TCP"},
                    new(){ Id = 17, Name = "UDP" }
                ];
                GraphQLResponse<dynamic> response = new() { Data = ipProtocols };
                return response.Data;
            }
            else if (responseType == typeof(List<Device>))
            {
                List<Device>? devices =
                [
                    new(){ Id = 1, Name = "TestGw1", Package = "Standard", Management = new() { Id = 1 } },
                    new(){ Id = 2, Name = "TestGw2", Package = "Standard", Management = new() { Id = 1 } }
                ];
                GraphQLResponse<dynamic> response = new() { Data = devices };
                return response.Data;
            }
            else if (responseType == typeof(List<Management>))
            {
                // the management hierarchy: management 1 of the test gateways and management 2, both without hierarchy
                List<Management>? managements =
                [
                    new(){ Id = 1, Name = "TestMgmt1" },
                    new(){ Id = 2, Name = "TestMgmt2" }
                ];
                GraphQLResponse<dynamic> response = new() { Data = managements };
                return response.Data;
            }
            else if (responseType == typeof(List<FwoOwner>))
            {
                List<FwoOwner>? owners =
                [
                    new(){ Id = 1, Name = "Owner1" }
                ];
                GraphQLResponse<dynamic> response = new() { Data = owners };
                return response.Data;
            }
            else if (responseType == typeof(List<OwnerResponsibleType>))
            {
                GraphQLResponse<dynamic> response = new() { Data = new List<OwnerResponsibleType>() };
                return response.Data;
            }
            else if (responseType == typeof(List<UiUser>))
            {
                GraphQLResponse<dynamic> response = new() { Data = new List<UiUser>() };
                return response.Data;
            }
            else if (responseType == typeof(List<WfState>))
            {
                List<WfState>? states =
                [
                    new(){ Id = 0, Name = "Draft" },
                    new(){ Id = 1, Name = "ExtInit" },
                    new(){ Id = 3, Name = "ExtRequested" },
                    new(){ Id = 631, Name = "ExtDone" }
                ];
                GraphQLResponse<dynamic> response = new() { Data = states };
                return response.Data;
            }
            else if (responseType == typeof(List<WorkflowConfiguration>))
            {
                WfTaskType taskType = WfTaskType.master;
                string? taskTypeName = variables?.GetType().GetProperty("taskType")?.GetValue(variables)?.ToString();
                if (!string.IsNullOrWhiteSpace(taskTypeName))
                {
                    if (!Enum.TryParse(taskTypeName, out taskType))
                    {
                        taskType = WfTaskType.master;
                    }
                }

                List<WorkflowConfiguration> configurations = StateMatrixConfigurationTestHelper.FromLegacyJson(masterStateMatrix, taskType);
                if (ApprovalPhaseActive
                    || (ApprovalPhaseActiveForMasterOnly && taskType == WfTaskType.master)
                    || (ApprovalPhaseActiveForTaskTypesOnly && taskType != WfTaskType.master))
                {
                    foreach (WorkflowConfigurationPhase phase in configurations.SelectMany(configuration => configuration.Phases)
                        .Where(phase => phase.Phase == WorkflowPhases.approval.ToString()))
                    {
                        phase.PhaseMatrix.Active = true;
                    }
                }
                if (PlanningPhaseActive)
                {
                    foreach (WorkflowConfigurationPhase phase in configurations.SelectMany(configuration => configuration.Phases)
                        .Where(phase => phase.Phase == WorkflowPhases.planning.ToString()))
                    {
                        phase.PhaseMatrix.Active = true;
                    }
                }
                GraphQLResponse<dynamic> response = new() { Data = configurations };
                return response.Data;
            }
            else if (responseType == typeof(List<WfTicket>))
            {
                List<WfTicket>? tickets = [ticket123];
                GraphQLResponse<dynamic> response = new() { Data = tickets };
                return response.Data;
            }
            else if (responseType == typeof(WfTicket))
            {
                ++TicketQueryCount;
                if (ReturnNullOnFirstTicketQuery && TicketQueryCount == 1)
                {
                    return default!;
                }
                // the shared ticket stays unchanged, a requester is only set on a copy
                WfTicket ticket = TicketRequester == null ? ticket123 : new(ticket123) { Requester = TicketRequester };
                GraphQLResponse<dynamic> response = new() { Data = ticket };
                return response.Data;
            }
            else if (responseType == typeof(ReturnId))
            {
                if (query == RequestQueries.updateTicketStateIfUnchanged)
                {
                    GraphQLResponse<dynamic> ticketStateResponse = new() { Data = new ReturnId { AffectedRows = 1 } };
                    return ticketStateResponse.Data;
                }

                if (query == RequestQueries.updateRequestTaskAdditionalInfo && variables != null)
                {
                    long reqTaskId = Convert.ToInt64(
                        variables.GetType().GetProperty("id")?.GetValue(variables) ?? 0L);

                    string? additionalInfo = variables.GetType().GetProperty("additionalInfo")?.GetValue(variables)?.ToString();

                    WfReqTask? task = FindReqTaskById(reqTaskId);
                    if (task != null)
                    {
                        task.AdditionalInfo = additionalInfo;
                    }

                    ReturnId updatedReturnId = new() { UpdatedIdLong = reqTaskId };
                    GraphQLResponse<dynamic> updatedResponse = new() { Data = updatedReturnId };
                    return updatedResponse.Data;
                }

                if (query == RequestQueries.updateRequestTaskState && variables != null)
                {
                    long reqTaskId = Convert.ToInt64(
                        variables.GetType().GetProperty("id")?.GetValue(variables) ?? 0L);

                    int stateId = Convert.ToInt32(
                        variables.GetType().GetProperty("state")?.GetValue(variables) ?? 0);
                    ReqTaskTimeUpdates.Add((reqTaskId,
                        (DateTime?)variables.GetType().GetProperty("start")?.GetValue(variables),
                        (DateTime?)variables.GetType().GetProperty("stop")?.GetValue(variables)));
                    ReqTaskHandlerUpdates.Add((reqTaskId, (int?)variables.GetType().GetProperty("handler")?.GetValue(variables)));

                    WfReqTask? task = FindReqTaskById(reqTaskId);
                    if (task != null)
                    {
                        task.StateId = stateId;
                    }

                    ReturnId stateReturnId = new() { UpdatedIdLong = reqTaskId };
                    GraphQLResponse<dynamic> stateResponse = new() { Data = stateReturnId };
                    return stateResponse.Data;
                }

                if (query == ExtRequestQueries.updateExtRequestFinal)
                {
                    FinishedRequests.Add(variables?.ToString() ?? "");
                }

                ReturnId returnId = new() { UpdatedIdLong = 1 };
                GraphQLResponse<dynamic> response = new() { Data = returnId };
                return response.Data;
            }
            else if (responseType == typeof(List<ExternalRequest>) && query == ExtRequestQueries.getUnfinishedRequestsOfTicket)
            {
                // the requests of the tests are acknowledged at once, so none is still being processed
                GraphQLResponse<dynamic> response = new() { Data = new List<ExternalRequest>() };
                return response.Data;
            }
            else if (responseType == typeof(Credential) && query == DeviceQueries.getCredentialById)
            {
                CredentialQueryVars.Add(variables?.ToString() ?? "");
                GraphQLResponse<dynamic> response = new() { Data = Credential! };
                return response.Data;
            }
            else if (responseType == typeof(ReturnIdWrapper))
            {
                if (query == ModellingQueries.addHistoryEntry && variables != null)
                {
                    RecordHistoryEntry(variables);
                }
                else if (query == ExtRequestQueries.addExtRequest && variables != null)
                {
                    AddExtRequestVars = variables.ToString();
                    AddedExtTicketSystem = variables.GetType().GetProperty("extTicketSystem")?.GetValue(variables)?.ToString();
                    AddedExtQueryVariables = variables.GetType().GetProperty("extQueryVariables")?.GetValue(variables)?.ToString();
                }
                ReturnIdWrapper ReturnIdWrap = new() { ReturnIds = [new()] };
                GraphQLResponse<dynamic> response = new() { Data = ReturnIdWrap };
                return response.Data;
            }

            throw new NotImplementedException();
        }
    }
}
