using FWO.Logging;

namespace FWO.Api.Client.Queries
{
    public class RequestQueries : Queries
    {
        public static readonly string commentDetailsFragment;
        public static readonly string implTaskDetailsFragment;
        public static readonly string reqTaskDetailsFragment;
        public static readonly string reqElementDetailsFragment;
        public static readonly string ticketDetailsFragment;
        public static readonly string reqTaskOverviewFragment;
        public static readonly string ticketOverviewFragment;
        public static readonly string ticketDetailsReqTaskOverviewFragment;
        public static readonly string ticketDetailsReqTaskOverviewWithHandlersFragment;

        public static readonly string getTickets;
        public static readonly string getTicketsByTicketState;
        public static readonly string getTicketsWithHandlers;
        public static readonly string getTicketsWithHandlersByTicketState;
        public static readonly string getTicketsPaged;
        public static readonly string getTicketsWithHandlersPaged;
        public static readonly string getFullTickets;
        public static readonly string getFullTicketsByTicketState;
        public static readonly string getFullTicketsPaged;
        public static readonly string getTicketCount;
        public static readonly string getTicketIds;
        public static readonly string getOwnerTicketIds;
        public static readonly string getTicketById;
        public static readonly string getRequestTimeObjectsByNames;
        public static readonly string getImplementationTimeObjectsByNames;
        public static readonly string getTicketOverviewsByIds;
        public static readonly string getTicketStatesByIds;
        public static readonly string getRequestedGroupsOfOwner;
        public static readonly string getRequestTaskAdditionalInfo;
        public static readonly string getImplTaskAdditionalInfo;
        public static readonly string getTicketIdsByStates;
        public static readonly string getStateChangeExecution;
        public static readonly string getTicketRequesterId;
        public static readonly string getAuditProofCriticalChangesForTicket;
        public static readonly string getWorkflowTaskHistoryForTicket;
        public static readonly string getTicketIdIfExists;
        public static readonly string getTicketsByParameters;
        public static readonly string getRequestTasksByIds;
        public static readonly string newTicket;
        public static readonly string updateTicket;
        public static readonly string updateTicketState;
        /// <summary>
        /// Writes the ticket state only while the ticket is still in the expected state; affected_rows tells whether it did.
        /// </summary>
        public static readonly string updateTicketStateIfUnchanged;
        public static readonly string subscribeTicketStateChanges;
        public static readonly string subscribeTaskChanges;
        public static readonly string newRequestTask;
        public static readonly string updateRequestTask;
        public static readonly string updateRequestTaskFlowId;
        public static readonly string updateRequestTaskState;
        public static readonly string updateRequestTaskAdditionalInfo;
        public static readonly string deleteRequestTask;
        public static readonly string newRequestElement;
        public static readonly string updateRequestElement;
        public static readonly string updateRequestElementSnapshots;
        public static readonly string updateRequestElementFlowIds;
        public static readonly string updateRequestElementFlowTimeObjId;
        public static readonly string updateRequestElementObjectTaskId;
        public static readonly string deleteRequestElement;
        public static readonly string newImplementationTask;
        public static readonly string updateImplementationTask;
        public static readonly string updateImplementationTaskRulePosition;
        public static readonly string startImplementationTaskRulePositioning;
        public static readonly string updateImplementationTaskRulePositioningStatus;
        public static readonly string getImplTasksAwaitingRulePositioning;
        public static readonly string updateImplementationTaskAdditionalInfo;
        public static readonly string updateImplementationTaskState;
        public static readonly string deleteImplementationTask;
        public static readonly string newImplementationElement;
        public static readonly string updateImplementationElement;
        public static readonly string deleteImplementationElement;
        public static readonly string newApproval;
        public static readonly string updateApproval;
        public static readonly string getStates;
        public static readonly string createState;
        public static readonly string updateState;
        public static readonly string deleteState;
        public static readonly string getExtStates;
        public static readonly string replaceExtStates;
        public static readonly string getActions;
        public static readonly string newAction;
        public static readonly string updateAction;
        public static readonly string deleteAction;
        public static readonly string addStateAction;
        public static readonly string updateStateActionSortOrder;
        public static readonly string removeStateAction;
        public static readonly string getActiveStateMatrixConfiguration;
        public static readonly string getActiveStateMatrixConfigurationAllTaskTypes;
        public static readonly string getStateMatrixConfigurationByName;
        public static readonly string getWorkflowConfigurations;
        public static readonly string setActiveWorkflowConfiguration;
        public static readonly string replaceStateMatrixConfiguration;
        public static readonly string getWorkflowVisibilityGroups;
        public static readonly string getStateMatrixTransitionGroups;
        public static readonly string createWorkflowVisibilityGroup;
        public static readonly string updateWorkflowVisibilityGroup;
        public static readonly string deleteWorkflowVisibilityGroup;
        public static readonly string replaceWorkflowVisibilityGroupMembers;
        public static readonly string createStateMatrixTransitionGroup;
        public static readonly string updateStateMatrixTransitionGroup;
        public static readonly string deleteStateMatrixTransitionGroup;
        public static readonly string linkStateMatrixTransitionGroup;
        public static readonly string unlinkStateMatrixTransitionGroup;
        public static readonly string replaceStateMatrixTransitionGroupTransitions;
        public static readonly string getWorkflowConfigurationPage;
        public static readonly string getWorkflowConfigurationPhaseMappings;
        public static readonly string createWorkflowConfiguration;
        public static readonly string addWorkflowConfigurationPhase;
        public static readonly string deleteWorkflowConfiguration;
        public static readonly string deleteWorkflowConfigurationPhase;
        public static readonly string newComment;
        public static readonly string addCommentToReqTask;
        public static readonly string addCommentToImplTask;
        public static readonly string addCommentToTicket;
        public static readonly string addCommentToApproval;
        public static readonly string addOwnerToReqTask;
        public static readonly string removeOwnerFromReqTask;
        public static readonly string claimStateChangeExecution;
        public static readonly string recordStateChangeExecution;


        static RequestQueries()
        {
            try
            {
                commentDetailsFragment = GetQueryText("request/fragments/commentDetails.graphql");
                implTaskDetailsFragment = commentDetailsFragment + GetQueryText("request/fragments/implTaskDetails.graphql");
                reqElementDetailsFragment = GetQueryText("request/fragments/reqElementDetails.graphql");
                reqTaskDetailsFragment = OwnerQueries.ownerDetailsFragment + reqElementDetailsFragment + implTaskDetailsFragment + GetQueryText("request/fragments/reqTaskDetails.graphql");
                ticketDetailsFragment = reqTaskDetailsFragment + GetQueryText("request/fragments/ticketDetails.graphql");
                reqTaskOverviewFragment = OwnerQueries.ownerDetailsFragment + GetQueryText("request/fragments/reqTaskOverview.graphql");
                ticketOverviewFragment = reqTaskOverviewFragment + GetQueryText("request/fragments/ticketOverview.graphql");
                ticketDetailsReqTaskOverviewFragment = commentDetailsFragment + reqTaskOverviewFragment + GetQueryText("request/fragments/ticketDetailsReqTaskOverview.graphql");
                ticketDetailsReqTaskOverviewWithHandlersFragment = commentDetailsFragment + reqTaskOverviewFragment
                    + GetQueryText("request/fragments/reqTaskOverviewWithHandlers.graphql")
                    + GetQueryText("request/fragments/ticketDetailsReqTaskOverviewWithHandlers.graphql");

                getTickets = ticketDetailsReqTaskOverviewFragment + GetQueryText("request/getTickets.graphql");
                getTicketsByTicketState = ticketDetailsReqTaskOverviewFragment + GetQueryText("request/getTicketsByTicketState.graphql");
                getTicketsWithHandlers = ticketDetailsReqTaskOverviewWithHandlersFragment + GetQueryText("request/getTicketsWithHandlers.graphql");
                getTicketsWithHandlersByTicketState = ticketDetailsReqTaskOverviewWithHandlersFragment
                    + GetQueryText("request/getTicketsWithHandlersByTicketState.graphql");
                getTicketsPaged = ticketDetailsReqTaskOverviewFragment + GetQueryText("request/getTicketsPaged.graphql");
                getTicketsWithHandlersPaged = ticketDetailsReqTaskOverviewWithHandlersFragment + GetQueryText("request/getTicketsWithHandlersPaged.graphql");
                getFullTickets = ticketDetailsFragment + GetQueryText("request/getFullTickets.graphql");
                getFullTicketsByTicketState = ticketDetailsFragment + GetQueryText("request/getFullTicketsByTicketState.graphql");
                getFullTicketsPaged = ticketDetailsFragment + GetQueryText("request/getFullTicketsPaged.graphql");
                getTicketCount = GetQueryText("request/getTicketCount.graphql");
                getTicketIds = GetQueryText("request/getTicketIds.graphql");
                getOwnerTicketIds = GetQueryText("monitor/getOwnerTicketIds.graphql");
                getTicketsByParameters = ticketDetailsReqTaskOverviewFragment + GetQueryText("request/getTicketsByParameters.graphql");
                getRequestTasksByIds = reqTaskDetailsFragment + GetQueryText("request/getRequestTasksByIds.graphql");
                getTicketById = ticketDetailsFragment + GetQueryText("request/getTicketById.graphql");
                getRequestTimeObjectsByNames = GetQueryText("request/getRequestTimeObjectsByNames.graphql");
                getImplementationTimeObjectsByNames = GetQueryText("request/getImplementationTimeObjectsByNames.graphql");
                getTicketOverviewsByIds = GetQueryText("request/getTicketOverviewsByIds.graphql");
                getTicketStatesByIds = GetQueryText("request/getTicketStatesByIds.graphql");
                getRequestedGroupsOfOwner = GetQueryText("request/getRequestedGroupsOfOwner.graphql");
                getRequestTaskAdditionalInfo = GetQueryText("request/getRequestTaskAdditionalInfo.graphql");
                getImplTaskAdditionalInfo = GetQueryText("request/getImplTaskAdditionalInfo.graphql");
                getTicketIdsByStates = GetQueryText("request/getTicketIdsByStates.graphql");
                getStateChangeExecution = GetQueryText("request/getStateChangeExecution.graphql");
                getTicketRequesterId = GetQueryText("request/getTicketRequesterId.graphql");
                getAuditProofCriticalChangesForTicket = GetQueryText("request/getAuditProofCriticalChangesForTicket.graphql");
                getWorkflowTaskHistoryForTicket = GetQueryText("request/getWorkflowTaskHistoryForTicket.graphql");
                getTicketIdIfExists = GetQueryText("request/getTicketIdIfExists.graphql");
                newTicket = GetQueryText("request/newTicket.graphql");
                updateTicket = GetQueryText("request/updateTicket.graphql");
                updateTicketState = GetQueryText("request/updateTicketState.graphql");
                updateTicketStateIfUnchanged = GetQueryText("request/updateTicketStateIfUnchanged.graphql");
                subscribeTicketStateChanges = GetQueryText("request/subscribeTicketStateChanges.graphql");
                subscribeTaskChanges = reqElementDetailsFragment + GetQueryText("request/subscribeTaskChanges.graphql");
                newRequestTask = GetQueryText("request/newRequestTask.graphql");
                updateRequestTask = GetQueryText("request/updateRequestTask.graphql");
                updateRequestTaskFlowId = GetQueryText("request/updateRequestTaskFlowId.graphql");
                updateRequestTaskState = GetQueryText("request/updateRequestTaskState.graphql");
                updateRequestTaskAdditionalInfo = GetQueryText("request/updateRequestTaskAdditionalInfo.graphql");
                deleteRequestTask = GetQueryText("request/deleteRequestTask.graphql");
                newRequestElement = GetQueryText("request/newRequestElement.graphql");
                updateRequestElement = GetQueryText("request/updateRequestElement.graphql");
                updateRequestElementSnapshots = GetQueryText("request/updateRequestElementSnapshots.graphql");
                updateRequestElementFlowIds = GetQueryText("request/updateRequestElementFlowIds.graphql");
                updateRequestElementFlowTimeObjId = GetQueryText("request/updateRequestElementFlowTimeObjId.graphql");
                updateRequestElementObjectTaskId = GetQueryText("request/updateRequestElementObjectTaskId.graphql");
                deleteRequestElement = GetQueryText("request/deleteRequestElement.graphql");
                newImplementationTask = GetQueryText("request/newImplementationTask.graphql");
                updateImplementationTask = GetQueryText("request/updateImplementationTask.graphql");
                updateImplementationTaskRulePosition = GetQueryText("request/updateImplementationTaskRulePosition.graphql");
                startImplementationTaskRulePositioning = GetQueryText("request/startImplementationTaskRulePositioning.graphql");
                updateImplementationTaskRulePositioningStatus = GetQueryText("request/updateImplementationTaskRulePositioningStatus.graphql");
                getImplTasksAwaitingRulePositioning = GetQueryText("request/getImplTasksAwaitingRulePositioning.graphql");
                updateImplementationTaskAdditionalInfo = GetQueryText("request/updateImplementationTaskAdditionalInfo.graphql");
                updateImplementationTaskState = GetQueryText("request/updateImplementationTaskState.graphql");
                deleteImplementationTask = GetQueryText("request/deleteImplementationTask.graphql");
                newImplementationElement = GetQueryText("request/newImplementationElement.graphql");
                updateImplementationElement = GetQueryText("request/updateImplementationElement.graphql");
                deleteImplementationElement = GetQueryText("request/deleteImplementationElement.graphql");
                newApproval = GetQueryText("request/newApproval.graphql");
                updateApproval = GetQueryText("request/updateApproval.graphql");
                getStates = GetQueryText("request/getStates.graphql");
                createState = GetQueryText("request/createState.graphql");
                updateState = GetQueryText("request/updateState.graphql");
                deleteState = GetQueryText("request/deleteState.graphql");
                getExtStates = GetQueryText("request/getExtStates.graphql");
                replaceExtStates = GetQueryText("request/replaceExtStates.graphql");
                getActions = GetQueryText("request/getActions.graphql");
                newAction = GetQueryText("request/newAction.graphql");
                updateAction = GetQueryText("request/updateAction.graphql");
                deleteAction = GetQueryText("request/deleteAction.graphql");
                addStateAction = GetQueryText("request/addStateAction.graphql");
                updateStateActionSortOrder = GetQueryText("request/updateStateActionSortOrder.graphql");
                removeStateAction = GetQueryText("request/removeStateAction.graphql");
                string workflowConfigurationPhaseDetailsFragment = GetQueryText("request/fragments/workflowConfigurationPhaseDetails.graphql");
                string stateMatrixConfigurationDetailsFragment = workflowConfigurationPhaseDetailsFragment
                    + GetQueryText("request/fragments/stateMatrixConfigurationDetails.graphql");
                getActiveStateMatrixConfiguration = stateMatrixConfigurationDetailsFragment + GetQueryText("request/getActiveStateMatrixConfiguration.graphql");
                getActiveStateMatrixConfigurationAllTaskTypes = workflowConfigurationPhaseDetailsFragment
                    + GetQueryText("request/getActiveStateMatrixConfigurationAllTaskTypes.graphql");
                getStateMatrixConfigurationByName = stateMatrixConfigurationDetailsFragment + GetQueryText("request/getStateMatrixConfigurationByName.graphql");
                getWorkflowConfigurations = GetQueryText("request/getWorkflowConfigurations.graphql");
                setActiveWorkflowConfiguration = GetQueryText("request/setActiveWorkflowConfiguration.graphql");
                replaceStateMatrixConfiguration = GetQueryText("request/replaceStateMatrixConfiguration.graphql");
                getWorkflowVisibilityGroups = GetQueryText("request/getWorkflowVisibilityGroups.graphql");
                getStateMatrixTransitionGroups = GetQueryText("request/getStateMatrixTransitionGroups.graphql");
                claimStateChangeExecution = GetQueryText("request/claimStateChangeExecution.graphql");
                recordStateChangeExecution = GetQueryText("request/recordStateChangeExecution.graphql");
                createWorkflowVisibilityGroup = GetQueryText("request/createWorkflowVisibilityGroup.graphql");
                updateWorkflowVisibilityGroup = GetQueryText("request/updateWorkflowVisibilityGroup.graphql");
                deleteWorkflowVisibilityGroup = GetQueryText("request/deleteWorkflowVisibilityGroup.graphql");
                replaceWorkflowVisibilityGroupMembers = GetQueryText("request/replaceWorkflowVisibilityGroupMembers.graphql");
                createStateMatrixTransitionGroup = GetQueryText("request/createStateMatrixTransitionGroup.graphql");
                updateStateMatrixTransitionGroup = GetQueryText("request/updateStateMatrixTransitionGroup.graphql");
                deleteStateMatrixTransitionGroup = GetQueryText("request/deleteStateMatrixTransitionGroup.graphql");
                linkStateMatrixTransitionGroup = GetQueryText("request/linkStateMatrixTransitionGroup.graphql");
                unlinkStateMatrixTransitionGroup = GetQueryText("request/unlinkStateMatrixTransitionGroup.graphql");
                replaceStateMatrixTransitionGroupTransitions = GetQueryText("request/replaceStateMatrixTransitionGroupTransitions.graphql");
                getWorkflowConfigurationPage = GetQueryText("request/getWorkflowConfigurationPage.graphql");
                getWorkflowConfigurationPhaseMappings = GetQueryText("request/getWorkflowConfigurationPhaseMappings.graphql");
                createWorkflowConfiguration = GetQueryText("request/createWorkflowConfiguration.graphql");
                addWorkflowConfigurationPhase = GetQueryText("request/addWorkflowConfigurationPhase.graphql");
                deleteWorkflowConfiguration = GetQueryText("request/deleteWorkflowConfiguration.graphql");
                deleteWorkflowConfigurationPhase = GetQueryText("request/deleteWorkflowConfigurationPhase.graphql");
                newComment = GetQueryText("request/newComment.graphql");
                addCommentToReqTask = GetQueryText("request/addCommentToReqTask.graphql");
                addCommentToImplTask = GetQueryText("request/addCommentToImplTask.graphql");
                addCommentToTicket = GetQueryText("request/addCommentToTicket.graphql");
                addCommentToApproval = GetQueryText("request/addCommentToApproval.graphql");
                addOwnerToReqTask = GetQueryText("request/addOwnerToReqTask.graphql");
                removeOwnerFromReqTask = GetQueryText("request/removeOwnerFromReqTask.graphql");
            }
            catch (Exception exception)
            {
                Log.WriteError("Initialize RequestQueries", "Api RequestQueries could not be loaded.", exception);
#if RELEASE
                Environment.Exit(-1);
#else
                throw;
#endif
            }
        }
    }
}
