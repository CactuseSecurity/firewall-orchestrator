using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Flow;
using FWO.Data.Modelling;
using FWO.Data.Workflow;
using FWO.Middleware.Server.Requests;
using FWO.Middleware.Server.Responses;
using System.Globalization;
using System.Text.Json;

namespace FWO.Middleware.Server.Services;

/// <summary>
/// Converts a validated create-ticket request into the workflow ticket model.
/// </summary>
internal sealed class WorkflowTicketBuilder
{
    private readonly GlobalConfig globalConfig;
    private readonly WorkflowTicketTimeObjectNames? timeObjectNames;

    /// <summary>
    /// Initializes a new ticket builder.
    /// </summary>
    /// <param name="globalConfig">The settings read for the current request, used for time object names and task ordering.</param>
    /// <param name="timeObjectNames">
    /// The checked or generated names of the new time objects; without them, the given names only get the origin suffix.
    /// </param>
    public WorkflowTicketBuilder(GlobalConfig globalConfig, WorkflowTicketTimeObjectNames? timeObjectNames = null)
    {
        this.globalConfig = globalConfig;
        this.timeObjectNames = timeObjectNames;
    }

    /// <summary>
    /// Builds the ticket object that is persisted through the existing whole-ticket insert path.
    /// </summary>
    public WfTicket Build(CreateTicketRequest request, int ticketStateId, int requesterId, RuleTaskLookups lookups,
        Dictionary<string, int> protocolIds, FlowReferenceCatalog flowReferences, string actualRequester = "")
    {
        TicketBuildContext context = new();
        IReadOnlyDictionary<string, string> timeObjectOriginSuffixes =
            TimeObjectNamingHelper.ParseSuffixes(globalConfig.ReqTimeObjectOriginSuffixes);
        Dictionary<long, WorkflowTicketEntity> entities =
            BuildEntityIndex(request, protocolIds, context, timeObjectOriginSuffixes);
        List<WfReqTask> tasks = [];
        tasks.AddRange(BuildObjectTasks(request, entities, ticketStateId, context));
        tasks.AddRange(BuildGroupTasks(request, entities, ticketStateId, flowReferences, context));
        tasks.AddRange(BuildRuleTasks(request, entities, ticketStateId, lookups, flowReferences, context));
        if (context.ValidationErrors.Count > 0)
        {
            throw new CreateTicketValidationException(context.ValidationErrors);
        }
        CreateRequestTaskSortConfig sortConfig = CreateRequestTaskSortConfig.Parse(globalConfig.ReqCreateRequestTaskSortConfig);
        tasks = CreateRequestTaskSorter.OrderForSave(tasks, request.Options.SortTasks ?? false, sortConfig);

        return new WfTicket
        {
            Title = request.Title,
            Reason = request.Notes,
            PreWorkflowTicketReference = request.PreWorkflowTicketReference,
            StateId = ticketStateId,
            Requester = BuildRequester(requesterId),
            AdditionalInfo = BuildTicketAdditionalInfo(request, actualRequester),
            Locked = true,
            Tasks = tasks
        };
    }

    private static List<WfReqTask> BuildObjectTasks(CreateTicketRequest request,
        Dictionary<long, WorkflowTicketEntity> entities, int ticketStateId, TicketBuildContext context)
    {
        List<WfReqTask> tasks = [];
        foreach (CreateTicketRequest.CreateAddressObjectRequest addressObject in request.AddressObjects)
        {
            AddObjectTask(tasks, entities, addressObject.Id, ticketStateId, context);
        }
        foreach (CreateTicketRequest.CreateServiceObjectRequest serviceObject in request.ServiceObjects)
        {
            AddObjectTask(tasks, entities, serviceObject.Id, ticketStateId, context);
        }
        foreach (CreateTicketRequest.CreateTimeObjectRequest timeObject in request.TimeObjects)
        {
            AddObjectTask(tasks, entities, timeObject.Id, ticketStateId, context);
        }
        return tasks;
    }

    private static void AddObjectTask(List<WfReqTask> tasks, Dictionary<long, WorkflowTicketEntity> entities,
        long entityId, int ticketStateId, TicketBuildContext context)
    {
        if (!entities.TryGetValue(entityId, out WorkflowTicketEntity? entity))
        {
            return;
        }

        tasks.Add(new WfReqTask
        {
            WorkflowEntityId = entity.Id,
            Title = entity.DisplayName,
            TaskNumber = context.TaskNumber++,
            TaskType = WfTaskType.object_create.ToString(),
            RequestAction = RequestAction.create.ToString(),
            StateId = ticketStateId,
            AdditionalInfo = null,
            Elements = [BuildObjectElement(entity)],
            Approvals = [BuildApproval(ticketStateId)],
            Locked = true
        });
    }

    private static WfReqElement BuildObjectElement(WorkflowTicketEntity entity)
    {
        return entity.Kind switch
        {
            WorkflowTicketEntityKind.AddressObject => new WfReqElement
            {
                ObjectTaskEntityId = entity.Id,
                Field = ElemFieldType.source.ToString(),
                RequestAction = entity.LeafRequestAction,
                Name = entity.DisplayName,
                IpString = entity.IpStart,
                IpEnd = entity.IpEnd
            },
            WorkflowTicketEntityKind.ServiceObject => new WfReqElement
            {
                ObjectTaskEntityId = entity.Id,
                Field = ElemFieldType.service.ToString(),
                RequestAction = entity.LeafRequestAction,
                Name = entity.DisplayName,
                Port = entity.PortStart,
                PortEnd = entity.PortEnd,
                ProtoId = entity.ProtocolId
            },
            WorkflowTicketEntityKind.TimeObject => new WfReqElement
            {
                ObjectTaskEntityId = entity.Id,
                Field = ElemFieldType.time.ToString(),
                RequestAction = RequestAction.create.ToString(),
                Name = entity.DisplayName,
                StartTime = entity.TimeStart,
                EndTime = entity.TimeEnd,
                TimeObjId = null,
                TimeObjectEntityId = entity.Id < 0 ? entity.Id : null,
                FlowTimeObjectId = entity.Id > 0 ? entity.Id : null
            },
            _ => throw new ArgumentException($"Entity kind {entity.Kind} cannot be emitted as an object task.")
        };
    }

    /// <summary>
    /// Resolves the authenticated caller into the user object used by the database insert.
    /// </summary>
    private static UiUser BuildRequester(int requesterId)
    {
        return new UiUser
        {
            DbId = requesterId
        };
    }

    /// <summary>
    /// Builds the ticket's additional info: the free-text contact and requestor of the request, and the
    /// authenticated caller as actual requester, so that a requestor naming another person stays traceable.
    /// </summary>
    /// <param name="request">The high-level request payload.</param>
    /// <param name="actualRequester">Dn (else login name) of the authenticated caller; empty for internal callers.</param>
    private static string BuildTicketAdditionalInfo(CreateTicketRequest request, string actualRequester)
    {
        Dictionary<string, string> additionalInfo = [];
        AddAdditionalInfoValue(additionalInfo, AdditionalInfoKeys.RequestContactName, request.RuleContactName);
        AddAdditionalInfoValue(additionalInfo, AdditionalInfoKeys.RequestContactId, request.RuleContactId);
        AddAdditionalInfoValue(additionalInfo, AdditionalInfoKeys.RequestorName, request.RequestorName);
        AddAdditionalInfoValue(additionalInfo, AdditionalInfoKeys.RequestorId, request.RequestorId);
        AddAdditionalInfoValue(additionalInfo, AdditionalInfoKeys.ActualRequester, actualRequester);
        return JsonSerializer.Serialize(additionalInfo);
    }

    /// <summary>
    /// Builds all group/entity lookup entries and checks for duplicate ids.
    /// </summary>
    private Dictionary<long, WorkflowTicketEntity> BuildEntityIndex(CreateTicketRequest request,
        Dictionary<string, int> protocolIds, TicketBuildContext context,
        IReadOnlyDictionary<string, string> timeObjectOriginSuffixes)
    {
        Dictionary<long, WorkflowTicketEntity> entities = [];

        for (int index = 0; index < request.AddressObjects.Count; index++)
        {
            try
            {
                CreateTicketRequest.CreateAddressObjectRequest addressObject = request.AddressObjects[index];
                long entityId = ParseLocalEntityId(addressObject.Id, "address object");
                AddEntity(entities, entityId, WorkflowTicketEntity.FromAddressObject(entityId, addressObject));
            }
            catch (ArgumentException exception)
            {
                context.InvalidEntityIds.Add(request.AddressObjects[index].Id);
                AddValidationError(context.ValidationErrors, $"addressObjects[{index}]", exception);
            }
        }

        for (int index = 0; index < request.ServiceObjects.Count; index++)
        {
            try
            {
                CreateTicketRequest.CreateServiceObjectRequest serviceObject = request.ServiceObjects[index];
                long entityId = ParseLocalEntityId(serviceObject.Id, "service object");
                AddEntity(entities, entityId, WorkflowTicketEntity.FromServiceObject(entityId, serviceObject, protocolIds));
            }
            catch (ArgumentException exception)
            {
                context.InvalidEntityIds.Add(request.ServiceObjects[index].Id);
                AddValidationError(context.ValidationErrors, $"serviceObjects[{index}]", exception);
            }
        }

        AddGroupEntities(request, entities, context);
        AddTimeObjectEntities(request, entities, context, timeObjectOriginSuffixes);

        return entities;
    }

    /// <summary>
    /// Adds the groups declared with the predicate <c>create</c> to the entity index. Groups with the predicate
    /// <c>modify</c> are existing Flow groups: they are only checked for a positive id that is modified once.
    /// </summary>
    private static void AddGroupEntities(CreateTicketRequest request, Dictionary<long, WorkflowTicketEntity> entities,
        TicketBuildContext context)
    {
        HashSet<long> modifiedAddressGroupIds = [];
        for (int index = 0; index < request.AddressGroups.Count; index++)
        {
            CreateTicketRequest.CreateAddressGroupRequest addressGroup = request.AddressGroups[index];
            string path = $"addressGroups[{index}]";
            if (!IsGroupDeclaration(new(addressGroup.Predicate, addressGroup.Id, path), modifiedAddressGroupIds, context))
            {
                continue;
            }

            try
            {
                AddEntity(entities, ParseLocalEntityId(addressGroup.Id, "address group"), WorkflowTicketEntity.FromAddressGroup(addressGroup));
            }
            catch (ArgumentException exception)
            {
                context.InvalidEntityIds.Add(addressGroup.Id);
                AddValidationError(context.ValidationErrors, path, exception);
            }
        }

        HashSet<long> modifiedServiceGroupIds = [];
        for (int index = 0; index < request.ServiceGroups.Count; index++)
        {
            CreateTicketRequest.CreateServiceGroupRequest serviceGroup = request.ServiceGroups[index];
            string path = $"serviceGroups[{index}]";
            if (!IsGroupDeclaration(new(serviceGroup.Predicate, serviceGroup.Id, path), modifiedServiceGroupIds, context))
            {
                continue;
            }

            try
            {
                AddEntity(entities, ParseLocalEntityId(serviceGroup.Id, "service group"), WorkflowTicketEntity.FromServiceGroup(serviceGroup));
            }
            catch (ArgumentException exception)
            {
                context.InvalidEntityIds.Add(serviceGroup.Id);
                AddValidationError(context.ValidationErrors, path, exception);
            }
        }
    }

    /// <summary>
    /// Checks the predicate of a group entry. Returns true for a new group declaration (<c>create</c>); for
    /// <c>modify</c> it checks the id of the existing group and returns false; an invalid predicate is reported.
    /// </summary>
    private static bool IsGroupDeclaration(GroupEntryReference entry, HashSet<long> modifiedGroupIds, TicketBuildContext context)
    {
        RequestAction requestAction;
        try
        {
            requestAction = WorkflowTicketEntity.ResolveGroupRequestAction(entry.Predicate);
        }
        catch (ArgumentException exception)
        {
            if (entry.Id < 0)
            {
                context.InvalidEntityIds.Add(entry.Id);
            }
            AddValidationError(context.ValidationErrors, entry.Path, exception);
            return false;
        }

        if (requestAction == RequestAction.create)
        {
            return true;
        }

        if (entry.Id <= 0)
        {
            context.ValidationErrors.Add(new RequestValidationError
            {
                Path = $"{entry.Path}.id",
                Message = $"The group id '{entry.Id}' must be the positive id of an existing Flow group when the predicate is 'modify'."
            });
        }
        else if (!modifiedGroupIds.Add(entry.Id))
        {
            context.ValidationErrors.Add(new RequestValidationError
            {
                Path = $"{entry.Path}.id",
                Message = $"Flow group id {entry.Id} must not be modified more than once in one request."
            });
        }
        return false;
    }

    /// <summary>The predicate, id and request path of one group entry.</summary>
    private sealed record GroupEntryReference(string? Predicate, long Id, string Path);

    private void AddTimeObjectEntities(CreateTicketRequest request,
        Dictionary<long, WorkflowTicketEntity> entities, TicketBuildContext context,
        IReadOnlyDictionary<string, string> timeObjectOriginSuffixes)
    {
        for (int index = 0; index < request.TimeObjects.Count; index++)
        {
            try
            {
                CreateTicketRequest.CreateTimeObjectRequest timeObject = request.TimeObjects[index];
                long entityId = ParseLocalEntityId(timeObject.Id, "time object");
                WorkflowTicketEntity entity = WorkflowTicketEntity.FromTimeObject(entityId, timeObject, globalConfig.InstallationZone());
                if (timeObjectNames == null)
                {
                    entity = entity with
                    {
                        DisplayName = TimeObjectNamingHelper.BuildDisplayName(
                            entity.DisplayName, TimeObjectOrigin.Requester, timeObjectOriginSuffixes)
                    };
                }
                else if (timeObjectNames.TryGetName(entityId, $"timeObjects[{index}].name", context.ValidationErrors, out string? name))
                {
                    entity = entity with { DisplayName = name ?? entity.DisplayName };
                }
                else
                {
                    context.InvalidEntityIds.Add(entityId);
                    continue;
                }
                AddEntity(entities, entityId, entity);
            }
            catch (ArgumentException exception)
            {
                context.InvalidEntityIds.Add(request.TimeObjects[index].Id);
                AddValidationError(context.ValidationErrors, $"timeObjects[{index}]", exception);
            }
        }
    }

    private static List<WfReqTask> BuildRuleTasks(CreateTicketRequest request, Dictionary<long, WorkflowTicketEntity> entities,
        int ticketStateId, RuleTaskLookups lookups, FlowReferenceCatalog flowReferences, TicketBuildContext context)
    {
        List<WfReqTask> tasks = [];
        for (int index = 0; index < request.Rules.Count; index++)
        {
            WorkflowTicketRuleTaskContext taskContext = new(entities, ticketStateId, lookups, flowReferences,
                context.TaskNumber++, index, context);
            WfReqTask? task = BuildRuleTask(request, request.Rules[index], taskContext);
            if (task != null)
            {
                tasks.Add(task);
            }
        }
        return tasks;
    }

    private static List<WfReqTask> BuildGroupTasks(CreateTicketRequest request, Dictionary<long, WorkflowTicketEntity> entities,
        int ticketStateId, FlowReferenceCatalog flowReferences, TicketBuildContext context)
    {
        List<WfReqTask> tasks = [];
        WorkflowTicketTaskContext taskContext = new(entities, ticketStateId, flowReferences, context);
        for (int index = 0; index < request.AddressGroups.Count; index++)
        {
            CreateTicketRequest.CreateAddressGroupRequest group = request.AddressGroups[index];
            string path = $"addressGroups[{index}]";
            if (!WorkflowTicketEntity.TryResolveGroupRequestAction(group.Predicate, out RequestAction requestAction))
            {
                continue; // already reported by the entity index
            }

            try
            {
                int taskNumber = context.TaskNumber++;
                AddTask(tasks, requestAction == RequestAction.modify
                    ? WorkflowTicketGroupModifyBuilder.BuildNetworkGroupModifyTask(group, taskContext, taskNumber, path)
                    : BuildNetworkGroupTask(group, taskContext, taskNumber, path));
            }
            catch (ArgumentException exception)
            {
                AddValidationError(context.ValidationErrors, path, exception);
            }
        }

        for (int index = 0; index < request.ServiceGroups.Count; index++)
        {
            CreateTicketRequest.CreateServiceGroupRequest group = request.ServiceGroups[index];
            string path = $"serviceGroups[{index}]";
            if (!WorkflowTicketEntity.TryResolveGroupRequestAction(group.Predicate, out RequestAction requestAction))
            {
                continue; // already reported by the entity index
            }

            try
            {
                int taskNumber = context.TaskNumber++;
                AddTask(tasks, requestAction == RequestAction.modify
                    ? WorkflowTicketGroupModifyBuilder.BuildServiceGroupModifyTask(group, taskContext, taskNumber, path)
                    : BuildServiceGroupTask(group, taskContext, taskNumber, path));
            }
            catch (ArgumentException exception)
            {
                AddValidationError(context.ValidationErrors, path, exception);
            }
        }
        return tasks;
    }

    /// <summary>
    /// Adds a task unless building it failed; its validation errors are already reported.
    /// </summary>
    private static void AddTask(List<WfReqTask> tasks, WfReqTask? task)
    {
        if (task != null)
        {
            tasks.Add(task);
        }
    }

    private static WfReqTask BuildNetworkGroupTask(CreateTicketRequest.CreateAddressGroupRequest group,
        WorkflowTicketTaskContext taskContext, int taskNumber, string groupPath)
    {
        WorkflowTicketEntity groupEntity = GetEntity(taskContext.Entities, group.Id);
        if (groupEntity.Kind != WorkflowTicketEntityKind.AddressGroup)
        {
            throw new ArgumentException($"Group id {group.Id} must reference an address group.");
        }
        return new WfReqTask
        {
            WorkflowEntityId = group.Id,
            Title = groupEntity.DisplayName,
            TaskNumber = taskNumber,
            TaskType = WfTaskType.group_create.ToString(),
            RequestAction = RequestAction.create.ToString(),
            StateId = taskContext.TicketStateId,
            AdditionalInfo = BuildGroupAdditionalInfo(groupEntity.DisplayName, group.Id),
            Elements = WorkflowTicketElementValidation.BuildGroupMemberElements(group.MemberIds,
                CreateElementContext(taskContext, $"{groupPath}.memberIds",
                    memberId => BuildGroupMemberElement(memberId, taskContext.Entities, ElemFieldType.source, taskContext.FlowReferences))),
            Approvals = [BuildApproval(taskContext.TicketStateId)],
            Locked = true
        };
    }

    private static WfReqTask BuildServiceGroupTask(CreateTicketRequest.CreateServiceGroupRequest group,
        WorkflowTicketTaskContext taskContext, int taskNumber, string groupPath)
    {
        WorkflowTicketEntity groupEntity = GetEntity(taskContext.Entities, group.Id);
        if (groupEntity.Kind != WorkflowTicketEntityKind.ServiceGroup)
        {
            throw new ArgumentException($"Group id {group.Id} must reference a service group.");
        }
        return new WfReqTask
        {
            WorkflowEntityId = group.Id,
            Title = groupEntity.DisplayName,
            TaskNumber = taskNumber,
            TaskType = WfTaskType.group_create.ToString(),
            RequestAction = RequestAction.create.ToString(),
            StateId = taskContext.TicketStateId,
            AdditionalInfo = BuildGroupAdditionalInfo(groupEntity.DisplayName, group.Id),
            Elements = WorkflowTicketElementValidation.BuildGroupMemberElements(group.MemberIds,
                CreateElementContext(taskContext, $"{groupPath}.memberIds",
                    memberId => BuildGroupMemberElement(memberId, taskContext.Entities, ElemFieldType.service, taskContext.FlowReferences))),
            Approvals = [BuildApproval(taskContext.TicketStateId)],
            Locked = true
        };
    }

    private static WorkflowTicketElementContext CreateElementContext(WorkflowTicketTaskContext taskContext, string path,
        Func<long, WfReqElement> buildElement)
    {
        return new(taskContext.Validation.InvalidEntityIds, taskContext.Validation.ValidationErrors, path, buildElement);
    }

    private static WfReqTask? BuildRuleTask(CreateTicketRequest request, CreateTicketRequest.CreateTicketRuleRequest rule,
        WorkflowTicketRuleTaskContext taskContext)
    {
        int errorCount = taskContext.Validation.ValidationErrors.Count;
        string rulePath = $"rules[{taskContext.RuleIndex}]";
        List<WfReqElement> elements = [];
        AppendRuleReferences(elements, rule, taskContext, rulePath);

        string requestAction = RequestAction.create.ToString();
        try
        {
            requestAction = WorkflowTicketEntity.ResolveRequestAction(rule.Predicate);
        }
        catch (ArgumentException exception)
        {
            AddValidationError(taskContext.Validation.ValidationErrors, rulePath, exception);
        }

        int ruleActionId = 0;
        try
        {
            ruleActionId = ResolveRuleActionId(rule.Action, taskContext.Lookups.RuleActionIds);
        }
        catch (ArgumentException exception)
        {
            AddValidationError(taskContext.Validation.ValidationErrors, $"{rulePath}.action", exception);
        }

        int trackingId = 0;
        try
        {
            trackingId = ResolveTrackingId(rule.Logging, taskContext.Lookups.TrackingIds);
        }
        catch (ArgumentException exception)
        {
            AddValidationError(taskContext.Validation.ValidationErrors, $"{rulePath}.logging", exception);
        }

        FwoOwner? taskOwner = null;
        try
        {
            taskOwner = ResolveRuleOwner(rule.OwnerId, taskContext.Lookups.OwnersById);
        }
        catch (ArgumentException exception)
        {
            AddValidationError(taskContext.Validation.ValidationErrors, $"{rulePath}.ownerId", exception);
        }

        WorkflowTicketEntity? timeEntity = null;
        try
        {
            timeEntity = ResolveTimeObject(rule.TimeObjectId, taskContext.Entities, taskContext.FlowReferences);
        }
        catch (ArgumentException exception)
        {
            AddValidationError(taskContext.Validation.ValidationErrors, $"{rulePath}.timeObjectId", exception);
        }

        if (taskContext.Validation.ValidationErrors.Count > errorCount)
        {
            return null;
        }

        if (timeEntity != null)
        {
            elements.Add(new WfReqElement
            {
                Field = ElemFieldType.time.ToString(),
                RequestAction = RequestAction.create.ToString(),
                Name = timeEntity.DisplayName,
                StartTime = timeEntity.TimeStart,
                EndTime = timeEntity.TimeEnd,
                ObjectTaskEntityId = timeEntity.Id,
                TimeObjId = null,
                TimeObjectEntityId = timeEntity.Id < 0 ? timeEntity.Id : null,
                FlowTimeObjectId = timeEntity.Id > 0 ? timeEntity.Id : null
            });
        }

        return new WfReqTask
        {
            Title = string.IsNullOrWhiteSpace(rule.Name) ? request.Title : rule.Name,
            TaskNumber = taskContext.TaskNumber,
            TaskType = WfTaskType.access.ToString(),
            RequestAction = requestAction,
            StateId = taskContext.TicketStateId,
            RuleAction = ruleActionId,
            Tracking = trackingId,
            Reason = BuildTaskReason(rule),
            FreeText = rule.Description,
            TargetBeginDate = timeEntity?.TimeStart,
            TargetEndDate = timeEntity?.TimeEnd,
            AdditionalInfo = null,
            Elements = elements,
            Approvals = [BuildApproval(taskContext.TicketStateId)],
            Owners = taskOwner == null ? [] : [new() { Owner = taskOwner }],
            Locked = true
        };
    }

    private static string BuildTaskReason(CreateTicketRequest.CreateTicketRuleRequest rule)
    {
        if (string.IsNullOrWhiteSpace(rule.ViolationJustification))
        {
            return rule.Reason ?? string.Empty;
        }

        if (string.IsNullOrWhiteSpace(rule.Reason))
        {
            return rule.ViolationJustification;
        }

        return rule.ViolationJustification + "\n" + rule.Reason;
    }

    private static FwoOwner? ResolveRuleOwner(int ownerId, Dictionary<int, FwoOwner> ownersById)
    {
        if (ownerId <= 0)
        {
            return null;
        }

        if (ownersById.TryGetValue(ownerId, out FwoOwner? owner))
        {
            return owner;
        }

        throw new ArgumentException($"Unknown owner id {ownerId}.");
    }

    private static int ResolveRuleActionId(string action, Dictionary<string, int> ruleActionIds)
    {
        if (string.IsNullOrWhiteSpace(action))
        {
            throw new ArgumentException("'action' must not be empty.");
        }

        action = action.Trim();
        if (ruleActionIds.TryGetValue(action, out int ruleActionId))
        {
            return ruleActionId;
        }

        throw new ArgumentException($"Unknown rule action '{action}'.");
    }

    private static int ResolveTrackingId(string logging, Dictionary<string, int> trackingIds)
    {
        if (string.IsNullOrWhiteSpace(logging))
        {
            throw new ArgumentException("'logging' must not be empty.");
        }

        logging = logging.Trim();
        if (trackingIds.TryGetValue(logging, out int trackingId))
        {
            return trackingId;
        }

        throw new ArgumentException($"Unknown rule logging '{logging}'.");
    }

    private static WorkflowTicketEntity? ResolveTimeObject(long timeObjectId, Dictionary<long, WorkflowTicketEntity> entities,
        FlowReferenceCatalog flowReferences)
    {
        if (timeObjectId == 0)
        {
            return null;
        }

        if (timeObjectId > 0)
        {
            if (flowReferences.TimeObjects.TryGetValue(timeObjectId, out FlowTimeObject? flowTimeObject))
            {
                if (ModellingTimeObjectNaming.IsTooLong(flowTimeObject.Name))
                {
                    throw new ArgumentException($"The Flow time object {timeObjectId} is named '{flowTimeObject.Name.Trim()}', which is longer than " +
                        $"the {ModellingTimeObjectNaming.kMaxNameLength} characters Check Point accepts. Rename it in the Flow settings or declare a new time object.");
                }
                return WorkflowTicketEntity.FromFlowTimeObject(flowTimeObject);
            }

            throw new ArgumentException($"Unknown Flow time object id {timeObjectId}.");
        }

        if (!entities.TryGetValue(timeObjectId, out WorkflowTicketEntity? entity) || entity.Kind != WorkflowTicketEntityKind.TimeObject)
        {
            throw new ArgumentException($"Time object id {timeObjectId} must reference a time object.");
        }

        return entity;
    }

    private static void AppendRuleReferences(List<WfReqElement> elements, CreateTicketRequest.CreateTicketRuleRequest rule,
        WorkflowTicketRuleTaskContext taskContext, string rulePath)
    {
        AppendRuleReferenceList(elements, rule.SourceObjects, new(taskContext.Entities, ElemFieldType.source,
            WorkflowTicketEntityKind.AddressObject, taskContext.FlowReferences, $"{rulePath}.sourceObjects", taskContext.Validation));
        AppendRuleReferenceList(elements, rule.SourceGroups, new(taskContext.Entities, ElemFieldType.source,
            WorkflowTicketEntityKind.AddressGroup, taskContext.FlowReferences, $"{rulePath}.sourceGroups", taskContext.Validation));
        AppendRuleReferenceList(elements, rule.DestinationObjects, new(taskContext.Entities, ElemFieldType.destination,
            WorkflowTicketEntityKind.AddressObject, taskContext.FlowReferences, $"{rulePath}.destinationObjects", taskContext.Validation));
        AppendRuleReferenceList(elements, rule.DestinationGroups, new(taskContext.Entities, ElemFieldType.destination,
            WorkflowTicketEntityKind.AddressGroup, taskContext.FlowReferences, $"{rulePath}.destinationGroups", taskContext.Validation));
        AppendRuleReferenceList(elements, rule.ServiceObjects, new(taskContext.Entities, ElemFieldType.service,
            WorkflowTicketEntityKind.ServiceObject, taskContext.FlowReferences, $"{rulePath}.serviceObjects", taskContext.Validation));
        AppendRuleReferenceList(elements, rule.ServiceGroups, new(taskContext.Entities, ElemFieldType.service,
            WorkflowTicketEntityKind.ServiceGroup, taskContext.FlowReferences, $"{rulePath}.serviceGroups", taskContext.Validation));
    }

    private static void AppendRuleReferenceList(List<WfReqElement> elements, IEnumerable<long> references,
        WorkflowTicketReferenceContext referenceContext)
    {
        WorkflowTicketElementValidation.AppendReferencedElements(elements, references,
            new(referenceContext.Validation.InvalidEntityIds, referenceContext.Validation.ValidationErrors,
                referenceContext.Path,
                reference => BuildReferencedElement(reference, referenceContext.Entities, referenceContext.Field,
                    referenceContext.ExpectedKind, referenceContext.FlowReferences)));
    }

    private static WfReqElement BuildReferencedElement(long reference, Dictionary<long, WorkflowTicketEntity> entities, ElemFieldType field,
        WorkflowTicketEntityKind expectedKind, FlowReferenceCatalog flowReferences)
    {
        if (reference > 0)
        {
            return expectedKind is WorkflowTicketEntityKind.AddressGroup or WorkflowTicketEntityKind.ServiceGroup
                ? flowReferences.BuildGroupElement(reference, field)
                : flowReferences.BuildObjectElement(reference, field);
        }

        WorkflowTicketEntity entity = GetEntity(entities, reference);
        if (entity.Kind != expectedKind)
        {
            throw new ArgumentException($"Reference id {reference} in field '{field}' must reference a {expectedKind.ToString().ToLowerInvariant()}.");
        }

        if (field == ElemFieldType.service)
        {
            return entity.Kind switch
            {
                WorkflowTicketEntityKind.ServiceObject => new WfReqElement
                {
                    ObjectTaskEntityId = entity.Id,
                    Field = field.ToString(),
                    RequestAction = entity.LeafRequestAction,
                    Name = entity.DisplayName,
                    Port = entity.PortStart,
                    PortEnd = entity.PortEnd,
                    ProtoId = entity.ProtocolId
                },
                WorkflowTicketEntityKind.ServiceGroup => new WfReqElement
                {
                    ObjectTaskEntityId = entity.Id,
                    Field = field.ToString(),
                    RequestAction = RequestAction.create.ToString(),
                    Name = entity.DisplayName,
                    GroupName = entity.DisplayName,
                },
                _ => throw new ArgumentException($"Reference id {reference} is not valid for field '{field}'. The field requires a service object or service group.")
            };
        }

        if (field == ElemFieldType.source || field == ElemFieldType.destination)
        {
            return entity.Kind switch
            {
                WorkflowTicketEntityKind.AddressObject => new WfReqElement
                {
                    ObjectTaskEntityId = entity.Id,
                    Field = field.ToString(),
                    RequestAction = entity.LeafRequestAction,
                    Name = entity.DisplayName,
                    IpString = entity.IpStart,
                    IpEnd = entity.IpEnd
                },
                WorkflowTicketEntityKind.AddressGroup => new WfReqElement
                {
                    ObjectTaskEntityId = entity.Id,
                    Field = field.ToString(),
                    RequestAction = RequestAction.create.ToString(),
                    Name = entity.DisplayName,
                    GroupName = entity.DisplayName,
                },
                _ => throw new ArgumentException($"Reference id {reference} is not valid for field '{field}'. The field requires an address object or address group.")
            };
        }

        throw new ArgumentException($"Reference id {reference} is not valid for field '{field}'.");
    }

    /// <summary>
    /// Builds the element of one group member: an existing Flow object for a positive id, otherwise the object
    /// declared in the request under the negative id.
    /// </summary>
    internal static WfReqElement BuildGroupMemberElement(long memberId, Dictionary<long, WorkflowTicketEntity> entities, ElemFieldType field,
        FlowReferenceCatalog flowReferences)
    {
        if (memberId > 0)
        {
            return flowReferences.BuildObjectElement(memberId, field);
        }

        WorkflowTicketEntity entity = GetEntity(entities, memberId);
        WorkflowTicketEntityKind expectedKind = field == ElemFieldType.service
            ? WorkflowTicketEntityKind.ServiceObject
            : WorkflowTicketEntityKind.AddressObject;
        if (entity.Kind != expectedKind)
        {
            throw new ArgumentException($"Member id {memberId} must reference a {expectedKind.ToString().ToLowerInvariant()}.");
        }

        return entity.Kind switch
        {
            WorkflowTicketEntityKind.AddressObject => new WfReqElement
            {
                ObjectTaskEntityId = entity.Id,
                Field = field.ToString(),
                RequestAction = entity.LeafRequestAction,
                Name = entity.DisplayName,
                IpString = entity.IpStart,
                IpEnd = entity.IpEnd
            },
            WorkflowTicketEntityKind.ServiceObject => new WfReqElement
            {
                ObjectTaskEntityId = entity.Id,
                Field = field.ToString(),
                RequestAction = entity.LeafRequestAction,
                Name = entity.DisplayName,
                Port = entity.PortStart,
                PortEnd = entity.PortEnd,
                ProtoId = entity.ProtocolId
            },
            _ => throw new ArgumentException($"Member id {memberId} cannot be used in a group.")
        };
    }

    /// <summary>
    /// Serializes the additional info of a group task: the group name and the group id (negative for a group
    /// declared in the request, positive for an existing Flow group).
    /// </summary>
    internal static string BuildGroupAdditionalInfo(string groupName, long groupId)
    {
        Dictionary<string, string> additionalInfo = new()
        {
            [AdditionalInfoKeys.GrpName] = groupName,
            [AdditionalInfoKeys.GroupId] = groupId.ToString(CultureInfo.InvariantCulture)
        };
        return JsonSerializer.Serialize(additionalInfo);
    }

    private static void AddAdditionalInfoValue(Dictionary<string, string> additionalInfo, string key, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            additionalInfo[key] = value;
        }
    }

    private static void AddEntity(Dictionary<long, WorkflowTicketEntity> entities, long id, WorkflowTicketEntity entity)
    {
        if (entities.TryAdd(id, entity))
        {
            return;
        }

        throw new ArgumentException($"Duplicate request object id {id}.");
    }

    private static void AddValidationError(List<RequestValidationError> validationErrors, string path, ArgumentException exception)
    {
        string errorPath = exception.Message is "not implemented yet" || exception.Message.StartsWith("Unknown predicate", StringComparison.Ordinal)
            ? $"{path}.predicate"
            : path;
        validationErrors.Add(new RequestValidationError { Path = errorPath, Message = exception.Message });
    }

    private static WorkflowTicketEntity GetEntity(Dictionary<long, WorkflowTicketEntity> entities, long id)
    {
        if (entities.TryGetValue(id, out WorkflowTicketEntity? entity))
        {
            return entity;
        }

        throw new ArgumentException($"Unknown request object id {id}.");
    }

    /// <summary>
    /// Builds the initial approval of a request task.
    /// </summary>
    internal static WfApproval BuildApproval(int stateId)
    {
        return new WfApproval
        {
            StateId = stateId,
            InitialApproval = true
        };
    }

    private static long ParseLocalEntityId(long id, string entityType)
    {
        if (id < 0)
        {
            return id;
        }

        throw new ArgumentException($"The {entityType} id '{id}' must be a negative, non-zero integer because positive ids reference existing Flow objects.");
    }
}
