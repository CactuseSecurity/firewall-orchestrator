using FWO.Api.Client.Queries;
using FWO.Data;
using FWO.Data.Workflow;
using FWO.Logging;
using System.Text.Json;


namespace FWO.Services.Workflow
{
    public partial class ActionHandler
    {
        /// <summary>
        /// Performs a send email state action, discarding the delivery outcome.
        /// </summary>
        public async Task SendEmail(WfStateAction action, WfStatefulObject statefulObject, WfObjectScopes scope, FwoOwner? owner, string? userGrpDn = null,
            NotificationPlaceholderData? placeholderData = null)
        {
            await TrySendEmail(action, statefulObject, scope, owner, userGrpDn, placeholderData);
        }

        /// <summary>
        /// Performs a send email state action and reports whether it delivered. Callers that have to know
        /// about a failed delivery - the bundle flush above all, whose captured emails have no other
        /// delivery attempt - use this instead of <see cref="SendEmail"/>, which discards the outcome.
        /// </summary>
        /// <param name="action">State action to execute</param>
        /// <param name="statefulObject">Object the action was triggered for</param>
        /// <param name="scope">Scope the action was triggered in</param>
        /// <param name="owner">Owner the recipients are resolved for, if any</param>
        /// <param name="userGrpDn">User group DN the action was triggered for, if any</param>
        /// <param name="placeholderData">Caller-provided values for notification placeholders</param>
        /// <returns>false if the action failed or a send was attempted and failed; true otherwise</returns>
        public virtual async Task<bool> TrySendEmail(WfStateAction action, WfStatefulObject statefulObject, WfObjectScopes scope, FwoOwner? owner, string? userGrpDn = null,
            NotificationPlaceholderData? placeholderData = null)
        {
            Log.WriteDebug("SendEmail", "Perform Action");
            EmailActionParams? emailActionParams = null;
            try
            {
                emailActionParams = JsonSerializer.Deserialize<EmailActionParams>(action.ExternalParams) ?? throw new JsonException("Extparams could not be parsed.");
                // resolved before a possible capture: a bundled email is sent later, outside of the current state change
                NotificationPlaceholderData? actionPlaceholderData = WithStateChangeComment(placeholderData);
                if (CaptureBundledEmail(action, emailActionParams, statefulObject, scope, owner, userGrpDn, actionPlaceholderData))
                {
                    Log.WriteDebug("SendEmail", "Captured workflow action email for bundled delivery.");
                    return true;
                }

                return await SendActionNotifications(emailActionParams, statefulObject, scope, owner, userGrpDn, actionPlaceholderData);
            }
            catch (Exception exc)
            {
                Log.WriteError("Send Email", $"Could not send email: ", exc);
                if (emailActionParams?.ConfirmSentMail ?? false)
                {
                    wfHandler.DisplayMessage(exc, wfHandler.userConfig.GetText("send_email"), "", true);
                }
                return false;
            }
        }

        /// <summary>
        /// Sends the email of every notification the action resolves to.
        /// </summary>
        /// <returns>false if at least one send was attempted and failed</returns>
        private async Task<bool> SendActionNotifications(EmailActionParams emailActionParams, WfStatefulObject statefulObject,
            WfObjectScopes scope, FwoOwner? owner, string? userGrpDn, NotificationPlaceholderData? placeholderData)
        {
            List<FwoNotification> actionNotifications = await ResolveActionNotifications(emailActionParams);
            FwoOwner? actionOwner = owner ?? await ResolveImplementationTaskOwner(statefulObject, scope);
            int sentEmailCount = 0;
            int failedEmailCount = 0;
            int attemptedEmailCount = 0;
            List<int> sentNotificationIds = [];
            foreach (FwoNotification actionNotification in actionNotifications)
            {
                await SetScope(statefulObject, scope, actionNotification);
                WorkflowEmailContent? workflowContent = await CreateWorkflowEmailContent(emailActionParams, statefulObject, scope);
                WfStatefulObject placeholderObject = WorkflowPlaceholderObject(statefulObject);
                // one helper per notification: its recipient data (responsible types, user emails, groups) and the
                // scoped users set above apply to every owner, which is passed per send
                EmailHelper emailHelper = new(apiConnection, wfHandler.MiddlewareClient, wfHandler.userConfig, wfHandler.DisplayMessage, UserGroups, useInMwServer, workflowRecipientResolver);
                await emailHelper.Init(ScopedUserTo, ScopedUserCc, ScopedUserBcc, ScopedUserEmailTo, ScopedUserEmailCc, ScopedUserEmailBcc,
                    wfHandler.ActTicket.Requester?.Name);
                foreach (FwoOwner? recipientOwner in await ResolveRecipientOwners(actionNotification, statefulObject, scope, actionOwner))
                {
                    ++attemptedEmailCount;
                    WorkflowEmailDeliveryResult deliveryResult = await emailHelper.SendWorkflowActionEmail(actionNotification, statefulObject, recipientOwner, userGrpDn, workflowContent,
                        placeholderObject, placeholderData);
                    if (deliveryResult == WorkflowEmailDeliveryResult.Failed)
                    {
                        ++failedEmailCount;
                    }
                    else if (deliveryResult is WorkflowEmailDeliveryResult.Delivered or WorkflowEmailDeliveryResult.Suppressed)
                    {
                        AddSentNotificationId(sentNotificationIds, actionNotification);
                        if (deliveryResult == WorkflowEmailDeliveryResult.Delivered)
                        {
                            ++sentEmailCount;
                        }
                    }
                }
            }
            await UpdateSentNotificationTimestamps([.. sentNotificationIds.Distinct()]);
            Log.WriteInfo("SendEmail", $"Sent {sentEmailCount} workflow action email(s).");
            DisplaySentEmailConfirmation(emailActionParams, sentEmailCount);
            if (failedEmailCount > 0)
            {
                Log.WriteWarning("SendEmail", $"{failedEmailCount} of {attemptedEmailCount} workflow action email(s) could not be delivered.");
            }
            return failedEmailCount == 0;
        }

        /// <summary>
        /// Determines the owners one action notification is sent for. A notification without owner recipients, or
        /// one whose owner is already known, is sent once. On ticket level a notification with owner recipients is
        /// sent once per distinct owner of the ticket's request tasks, so each email carries the owner placeholders
        /// of its own owner.
        /// </summary>
        /// <param name="notification">Notification to send</param>
        /// <param name="statefulObject">Object the action was triggered for</param>
        /// <param name="scope">Scope the action was triggered in</param>
        /// <param name="owner">Owner known for the action, if any</param>
        /// <returns>The owners to send the notification for; a single null entry if it is sent without owner.</returns>
        private async Task<List<FwoOwner?>> ResolveRecipientOwners(FwoNotification notification, WfStatefulObject statefulObject, WfObjectScopes scope, FwoOwner? owner)
        {
            if (owner != null || scope != WfObjectScopes.Ticket || statefulObject is not WfTicket ticket || !UsesOwnerRecipients(notification))
            {
                return [owner];
            }

            List<FwoOwner> ticketOwners = await GetTicketOwners(ticket);
            if (ticketOwners.Count == 0)
            {
                Log.WriteWarning("SendEmail", $"Ticket {ticket.Id} has no request task owner, so the owner recipients of notification '{notification.Name}' resolve to nobody.");
                return [null];
            }
            return [.. ticketOwners];
        }

        private static bool UsesOwnerRecipients(FwoNotification notification)
        {
            return notification.RecipientTo.IsOwnerOption()
                || notification.RecipientCc.IsOwnerOption()
                || notification.RecipientBcc.IsOwnerOption();
        }

        /// <summary>
        /// Collects the distinct owners of the request tasks of a ticket. The ticket is reloaded, because the owners
        /// of the given ticket may have been loaded without their responsibles.
        /// </summary>
        private async Task<List<FwoOwner>> GetTicketOwners(WfTicket ticket)
        {
            WfTicket fullTicket = await GetTicketForEmailContent(ticket);
            return [.. fullTicket.Tasks
                .SelectMany(task => task.Owners)
                .Select(ownerData => ownerData.Owner)
                .Where(taskOwner => taskOwner != null && taskOwner.Id > 0)
                .DistinctBy(taskOwner => taskOwner.Id)
                .OrderBy(taskOwner => taskOwner.Name, StringComparer.OrdinalIgnoreCase)];
        }

        /// <summary>
        /// Determines the owner of an implementation task: the owner of the request task it belongs to. Callers
        /// inside the middleware trigger implementation task actions without an owner, so it is looked up here.
        /// </summary>
        /// <param name="statefulObject">Object the action was triggered for</param>
        /// <param name="scope">Scope the action was triggered in</param>
        /// <returns>The owner of the parent request task; null for other scopes or if none is found.</returns>
        private async Task<FwoOwner?> ResolveImplementationTaskOwner(WfStatefulObject statefulObject, WfObjectScopes scope)
        {
            if (scope != WfObjectScopes.ImplementationTask || statefulObject is not WfImplTask implTask || implTask.ReqTaskId <= 0)
            {
                return null;
            }

            WfReqTask? reqTask = FindRequestTask(wfHandler.ActTicket, implTask.ReqTaskId);
            if (reqTask == null && implTask.TicketId > 0)
            {
                reqTask = FindRequestTask(await GetTicketForEmailContent(new WfTicket { Id = implTask.TicketId }), implTask.ReqTaskId);
            }
            return reqTask?.Owners.FirstOrDefault()?.Owner;
        }

        private static WfReqTask? FindRequestTask(WfTicket ticket, long reqTaskId)
        {
            return ticket.Tasks.FirstOrDefault(task => task.Id == reqTaskId);
        }

        private static void AddSentNotificationId(List<int> sentNotificationIds, FwoNotification actionNotification)
        {
            if (actionNotification.Id > 0)
            {
                sentNotificationIds.Add(actionNotification.Id);
            }
        }

        private bool CaptureBundledEmail(WfStateAction action, EmailActionParams emailActionParams, WfStatefulObject statefulObject,
            WfObjectScopes scope, FwoOwner? owner, string? userGrpDn, NotificationPlaceholderData? placeholderData)
        {
            if (EmailBundleCollector == null || EmailBundleCollector.IsFlushing
                || emailActionParams.AttachedContent != EmailAttachedContent.RequestedConnections
                || emailActionParams.RequestTaskBundleMode != EmailRequestTaskBundleMode.SameTaskType
                || scope != WfObjectScopes.RequestTask || statefulObject is not WfReqTask reqTask
                || reqTask.TicketId <= 0)
            {
                return false;
            }

            if (!EmailBundleCollector.TryAdd(action, reqTask, owner, userGrpDn, placeholderData))
            {
                Log.WriteWarning("SendEmail", $"Workflow email bundle for ticket {reqTask.TicketId} is full. " +
                    $"Sending the email of request task {reqTask.TaskNumber} immediately instead of bundling it.");
                return false;
            }
            return true;
        }

        private void DisplaySentEmailConfirmation(EmailActionParams emailActionParams, int sentEmailCount)
        {
            if (emailActionParams.ConfirmSentMail && sentEmailCount > 0)
            {
                wfHandler.DisplayMessage(null, wfHandler.userConfig.GetText("send_email"), $"{sentEmailCount}{wfHandler.userConfig.GetText("emails_sent")}", false);
            }
        }

        private async Task UpdateSentNotificationTimestamps(List<int> notificationIds)
        {
            await NotificationLastSentHelper.UpdateAsync(apiConnection, notificationIds);
        }

        private async Task<List<FwoNotification>> ResolveActionNotifications(EmailActionParams emailActionParams)
        {
            List<int> notificationIds = [.. emailActionParams.NotificationIds.Where(id => id > 0).Distinct()];
            if (notificationIds.Count > 0)
            {
                List<FwoNotification> notifications = await apiConnection.SendQueryAsync<List<FwoNotification>>(NotificationQueries.getNotifications,
                    new { client = NotificationClient.WfAction.ToString() });
                List<FwoNotification> actionNotifications = [.. notifications.Where(n => n.Active && notificationIds.Contains(n.Id))];
                List<int> missingNotificationIds = [.. notificationIds.Except(actionNotifications.Select(n => n.Id))];
                if (missingNotificationIds.Count > 0)
                {
                    throw new JsonException($"Referenced notification(s) '{string.Join(", ", missingNotificationIds)}' were not found.");
                }
                return actionNotifications;
            }

            return [emailActionParams.ToNotification()];
        }

        private async Task<WorkflowEmailContent?> CreateWorkflowEmailContent(EmailActionParams emailActionParams, WfStatefulObject statefulObject, WfObjectScopes scope)
        {
            if (emailActionParams.AttachedContent != EmailAttachedContent.RequestedConnections)
            {
                return null;
            }

            Dictionary<int, string> protocolNamesById = await GetProtocolNamesByIdForEmailContent();
            return scope switch
            {
                WfObjectScopes.Ticket when statefulObject is WfTicket ticket => WorkflowEmailContent.FromRequestTasks((await GetTicketForEmailContent(ticket)).Tasks, wfHandler.userConfig, protocolNamesById),
                WfObjectScopes.RequestTask when statefulObject is WfReqTask reqTask =>
                    WorkflowEmailContent.FromRequestTasks(await GetRequestTasksForEmailContent(emailActionParams, reqTask), wfHandler.userConfig, protocolNamesById),
                WfObjectScopes.ImplementationTask when statefulObject is WfImplTask implTask => WorkflowEmailContent.FromImplementationTasks([implTask], wfHandler.userConfig, protocolNamesById),
                WfObjectScopes.Approval when wfHandler.ActReqTask.Id > 0 => WorkflowEmailContent.FromRequestTasks([wfHandler.ActReqTask], wfHandler.userConfig, protocolNamesById),
                _ => null
            };
        }

        private async Task<List<WfReqTask>> GetRequestTasksForEmailContent(EmailActionParams emailActionParams, WfReqTask reqTask)
        {
            if (emailActionParams.RequestTaskBundleMode != EmailRequestTaskBundleMode.SameTaskType || reqTask.TicketId <= 0)
            {
                return [reqTask];
            }
            if (RequestTaskEmailBundle != null)
            {
                return RequestTaskEmailBundle.ToList();
            }

            WfTicket fullTicket = await GetTicketForEmailContent(new WfTicket { Id = reqTask.TicketId });
            List<WfReqTask> bundledTasks = [.. fullTicket.Tasks
                .Where(task => IsSameRequestTaskEmailBundle(task, reqTask))
                .OrderBy(task => task.TaskNumber)];

            return bundledTasks.Count > 0 ? bundledTasks : [reqTask];
        }

        /// <summary>
        /// Decides whether a candidate request task of the same ticket belongs into the email of the
        /// captured request task. Only task-derived properties are compared: the action, owner and
        /// user group are identical for every candidate by construction and cannot discriminate.
        /// </summary>
        /// <param name="candidate">Request task from the ticket to test</param>
        /// <param name="reqTask">Request task the email is being built for</param>
        /// <returns>true if both tasks belong into the same email</returns>
        private static bool IsSameRequestTaskEmailBundle(WfReqTask candidate, WfReqTask reqTask)
        {
            return WorkflowEmailBundleItem.BuildTaskBundleKey(candidate)
                == WorkflowEmailBundleItem.BuildTaskBundleKey(reqTask);
        }

        private async Task<Dictionary<int, string>> GetProtocolNamesByIdForEmailContent()
        {
            try
            {
                List<IpProtocol> protocols = await apiConnection.SendQueryAsync<List<IpProtocol>>(StmQueries.getIpProtocols);
                return protocols
                    .Where(protocol => !string.IsNullOrWhiteSpace(protocol.Name))
                    .ToDictionary(protocol => protocol.Id, protocol => protocol.Name);
            }
            catch (Exception exc)
            {
                Log.WriteWarning("SendEmail", $"Could not load protocol names for workflow email content. Falling back to protocol ids. {exc.Message}");
                return [];
            }
        }

        private async Task<WfTicket> GetTicketForEmailContent(WfTicket ticket)
        {
            if (ticket.Id <= 0)
            {
                return ticket;
            }

            try
            {
                WfTicket fullTicket = await apiConnection.SendQueryAsync<WfTicket>(RequestQueries.getTicketById, new { id = ticket.Id });
                fullTicket.UpdateCidrsInTaskElements();
                return fullTicket.Id > 0 ? fullTicket : ticket;
            }
            catch (Exception exc)
            {
                Log.WriteWarning("SendEmail", $"Could not load full ticket {ticket.Id} for workflow email content. Falling back to current ticket data. {exc.Message}");
                return ticket;
            }
        }

        /// <summary>
        /// Adds the comment of the state change currently processed by the workflow handler to the placeholder values,
        /// unless the caller already provided one. The caller's object is not changed.
        /// </summary>
        /// <param name="placeholderData">Caller-provided values for notification placeholders; null if there are none.</param>
        /// <returns>The values including the state change comment; the given values if there is nothing to add.</returns>
        public NotificationPlaceholderData? WithStateChangeComment(NotificationPlaceholderData? placeholderData)
        {
            string stateChangeComment = wfHandler.StateChangeComment;
            if (string.IsNullOrWhiteSpace(stateChangeComment) || !string.IsNullOrWhiteSpace(placeholderData?.StateChangeComment))
            {
                return placeholderData;
            }

            NotificationPlaceholderData extendedData = placeholderData?.Copy() ?? new();
            extendedData.StateChangeComment = stateChangeComment;
            return extendedData;
        }

        private WfStatefulObject WorkflowPlaceholderObject(WfStatefulObject statefulObject)
        {
            return wfHandler.ActTicket.Id > 0 ? wfHandler.ActTicket : statefulObject;
        }
    }
}
