using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Modelling;
using FWO.Data.Workflow;
using FWO.Logging;
using FWO.Middleware.Client;
using FWO.Services.Workflow;
using Microsoft.AspNetCore.Components.Authorization;
using System.Globalization;


namespace FWO.Services.Modelling
{
    public partial class ModellingConnectionHandler
    {
        public List<ModellingConnection> PreselectedInterfaces { get; set; } = [];
        public int RequesterId { get; set; } = 0;
        private ModellingConnection actInterface = new();


        public async Task RefreshPreselectedInterfaces()
        {
            try
            {
                PreselectedInterfaces = ModellingConnectionWrapper.Resolve(
                    await apiConnection.SendQueryAsync<List<ModellingConnectionWrapper>>(ModellingQueries.getSelectedConnections, new { appId = Application.Id })).ToList();
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("fetch_data"), "", true);
            }
        }

        private async Task RefreshInterfaceData()
        {
            try
            {
                if (ActConn.IsInterface)
                {
                    ActConn.PermittedOwners = await apiConnection.SendQueryAsync<List<FwoOwner>>(ModellingQueries.getPermittedOwnersForConnection, new { connectionId = ActConn.Id });
                    PermittedOwnersToAdd.Clear();
                    PermittedOwnersToDelete.Clear();
                    await InitUsingConnections(ActConn.Id);
                    if (!AddMode && !ReadOnly)
                    {
                        SrcFix = ActConn.SourceFilled();
                        DstFix = ActConn.DestinationFilled();
                    }
                }
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("fetch_data"), "", true);
            }
        }

        private bool CheckInterface()
        {
            if (string.IsNullOrWhiteSpace(ActConn.InterfacePermission))
            {
                DisplayMessageInUi(null, userConfig.GetText(EditConnection), userConfig.GetText("E9021"), true);
                return false;
            }
            int srcDummyARCount = ActConn.SourceAppRoles.Count(x => x.Content.Id == DummyAppRole.Id);
            int dstDummyARCount = ActConn.DestinationAppRoles.Count(x => x.Content.Id == DummyAppRole.Id);
            if (!(SrcFilledInWork(srcDummyARCount) || DstFilledInWork(dstDummyARCount)) || !SvcFilledInWork())
            {
                DisplayMessageInUi(null, userConfig.GetText(EditConnection), userConfig.GetText("E9004"), true);
                return false;
            }
            if (!AddMode && (SrcFilledInWork(srcDummyARCount) != ActConnOrig.SourceFilledOrLabelled() || DstFilledInWork(dstDummyARCount) != ActConnOrig.DestinationFilledOrLabelled()))
            {
                DisplayMessageInUi(null, userConfig.GetText(EditConnection), userConfig.GetText("E9005"), true);
                return false;
            }
            if (ActConn.InterfacePermission == InterfacePermissions.Private.ToString() &&
                ActConnOrig.InterfacePermission != InterfacePermissions.Private.ToString() &&
                UsingConnections.Any(c => c.AppId != ActConn.AppId))
            {
                DisplayMessageInUi(null, userConfig.GetText(EditConnection), userConfig.GetText("E9020"), true);
                return false;
            }
            return true;
        }

        /// <summary>
        /// Other users read the decommission note, so it shows the calendar day of the installation zone in the
        /// installation's default date format, never in the author's personal one. Without a global configuration
        /// the note falls back to ISO 8601, the default date format.
        /// </summary>
        internal string FormatDecommissionDate(DateTime instant)
        {
            GlobalConfig? globalConfig = userConfig.GlobalConfig;
            if (globalConfig == null)
            {
                return userConfig.InstallationDate(instant).ToString("O", CultureInfo.InvariantCulture);
            }
            return globalConfig.FormatDate(globalConfig.InstallationDate(instant));
        }

        /// <summary>Remove an interface and notify the owners of its dependent connections.</summary>
        public async Task DecommissionInterface(string reason, bool proposeAlternative, ModellingConnection? proposedInterface,
            MiddlewareClient middlewareClient)
        {
            ActConn.Removed = true;
            ActConn.Reason += $"<br>{FormatDecommissionDate(DateTime.UtcNow)} {userConfig.User.Name}: {userConfig.GetText("decomm_interface")}: {reason}";
            await Save(true, true);
            await RemoveFromAllSelections();

            List<FwoOwner> appsToNotify = UsingConnections
                .Where(c => c.AppId != null && c.AppId != ActConn.AppId)
                .Select(c => AllApps.FirstOrDefault(app => app.Id == c.AppId) ?? c.App)
                .Distinct()
                .ToList();
            if (appsToNotify.Count > 0)
            {
                await NotifyUsers(reason, proposedInterface, middlewareClient);
            }

            await AddPermittedOwnersIfMissing(proposedInterface, appsToNotify);
            await AddToSelections(proposeAlternative, proposedInterface, appsToNotify);
        }

        protected virtual async Task NotifyUsers(string reason, ModellingConnection? proposedInterface, MiddlewareClient middlewareClient)
        {
            try
            {
                RestSharp.RestResponse<NotificationDeliveryResult> response = await middlewareClient.SendInterfaceDecommissionNotification(
                    ActConn.Id, proposedInterface?.Id, reason);
                if (!response.IsSuccessful)
                {
                    throw new InvalidOperationException("Middleware interface decommission notification failed.");
                }

                switch (response.Data)
                {
                    case NotificationDeliveryResult.Delivered:
                        string successText = userConfig.GetText("U9044");
                        DisplayMessageInUi(null, userConfig.GetText("send_email"), successText, false);
                        break;
                    case NotificationDeliveryResult.Failed:
                    case NotificationDeliveryResult.NoRecipients:
                        string failureText = userConfig.GetText("E9031");
                        DisplayMessageInUi(null, userConfig.GetText("send_email"), failureText, true);
                        break;
                }
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("notification"), "", true);
            }
        }

        private async Task AddToSelections(bool proposeAlternative, ModellingConnection? proposedInterface, List<FwoOwner> appsToNotify)
        {
            if (!proposeAlternative || proposedInterface == null)
            {
                return;
            }

            foreach (var app in appsToNotify)
            {
                try
                {
                    var variables = new
                    {
                        appId = app.Id,
                        connectionId = proposedInterface.Id
                    };
                    await apiConnection.SendQueryAsync<ReturnIdWrapper>(ModellingQueries.addSelectedConnection, variables);
                }
                catch (Exception)
                {
                    Log.WriteDebug(userConfig.GetText("add_interface"), "Interface was already selected");
                }
            }
        }

        /// <summary>
        /// Checks the given interface object if it can be used with network areas that are added to the connection.
        /// </summary>
        /// <param name="interf"></param>
        /// <returns></returns>
        public bool InterfaceAllowedWithNetworkArea(ModellingConnection interf)
        {
            return ActConn.IsInterface || ActConn.IsCommonService || interf.AppId == ActConn.AppId ||
                   (ActConn.DestinationAreas.Count == 0 && DstAreasToAdd.Count == 0 && ActConn.SourceAreas.Count == 0 && SrcAreasToAdd.Count == 0);
        }

        /// <summary>
        /// Checks the selected interface if it is foreign to the modelled connection
        /// </summary>
        /// <returns></returns>
        public bool IsNotInterfaceForeignToApp()
        {
            if (!ActConn.IsInterface && !ActConn.IsCommonService && ActConn.UsedInterfaceId != null &&
                ActConn.UsedInterfaceId > 0 && PreselectedInterfaces.FirstOrDefault(_ => _.Id == ActConn.UsedInterfaceId)?.AppId != ActConn.AppId)
            {
                return false;
            }
            return true;
        }

        public async Task<long> CreateNewRequestedInterface(long ticketId, bool asSource, string name, string reason)
        {
            ActConn.TicketId = ticketId;
            ActConn.Name = name + " (Ticket: " + ActConn.TicketId.ToString() + ")";
            ActConn.Reason = $"{userConfig.GetText("from_ticket")} {ticketId} ({userConfig.GetText("U9012")}): \r\n{reason}";
            ActConn.IsInterface = true;
            ActConn.IsRequested = true;
            if (asSource)
            {
                ActConn.SourceAppRoles.Add(new() { Content = DummyAppRole });
            }
            else
            {
                ActConn.DestinationAppRoles.Add(new() { Content = DummyAppRole });
            }
            await AddConnectionToDb(true);

            ActConn.AppId = RequesterId;
            await AddToPreselectedList(ActConn);
            return ActConn.Id;
        }

        public string DisplayInterface(ModellingConnection? inter)
        {
            if (inter != null)
            {
                FwoOwner? app = AllApps.FirstOrDefault(x => x.Id == inter.AppId);
                if (app != null)
                {
                    return inter.DisplayNameWithOwner(app);
                }
                return inter.Name ?? "";
            }
            return "";
        }

        public async Task RequestReplaceInterface(ModellingConnection interf)
        {
            if (interf.SourceFilled() != ActConn.SourceFilled() || interf.DestinationFilled() != ActConn.DestinationFilled())
            {
                DisplayMessageInUi(null, userConfig.GetText("replace"), userConfig.GetText("E9017"), true);
                return;
            }
            ReplaceMode = true;
            await DisplaySelectedInterface(interf);
        }

        public async Task ReplaceInterface(Task<AuthenticationState> authenticationStateTask, MiddlewareClient middlewareClient,
            IRequestedRulePolicyChecker? requestedRulePolicyChecker = null)
        {
            try
            {
                if (IntConnHandler != null)
                {
                    await ReplaceLinks();
                    await RemoveFromAllSelections();
                    if (await DeleteRequestedInterface())
                    {
                        await UpdateTicket(authenticationStateTask, middlewareClient, requestedRulePolicyChecker);
                    }
                    await RefreshParent();
                    Close();
                }
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("replace"), "", true);
            }
        }

        private async Task ReplaceLinks()
        {
            if (UsingConnections.Count > 0)
            {
                var Variables = new
                {
                    usedInterfaceIdOld = ActConn.Id,
                    usedInterfaceIdNew = IntConnHandler?.ActConn.Id
                };
                int replacedConns = (await apiConnection.SendQueryAsync<ReturnId>(ModellingQueries.replaceUsedInterface, Variables)).AffectedRows;
                await LogChange(ModellingTypes.ChangeType.Replace, ModellingTypes.ModObjectType.Connection, ActConn.Id,
                    $"Replaced Used Interface: {ActConn.Name} by: {IntConnHandler?.ActConn.Name} for {replacedConns} Connections", Application.Id);
            }
        }

        public async Task RemoveFromAllSelections()
        {
            await apiConnection.SendQueryAsync<ReturnId>(ModellingQueries.removeSelectedConnection, new { connectionId = ActConn.Id });
        }

        private async Task<bool> DeleteRequestedInterface()
        {
            if (UsingConnections.Count > 0)
            {
                DisplayMessageInUi(null, userConfig.GetText("delete_interface"), userConfig.GetText("E9016"), true);
                return false;
            }
            if (await DeleteConnection(ActConn))
            {
                await LogChange(ModellingTypes.ChangeType.Delete, ModellingTypes.ModObjectType.Connection, ActConn.Id,
                    $"Deleted Interface: {ActConn.Name}", Application.Id);
                Connections.Remove(ActConn);
            }
            return true;
        }

        private async Task UpdateTicket(Task<AuthenticationState> authenticationStateTask, MiddlewareClient middlewareClient,
            IRequestedRulePolicyChecker? requestedRulePolicyChecker = null)
        {
            if (ActConn.TicketId != null)
            {
                try
                {
                    // change referred connId ?
                    string comment = $"{userConfig.GetText("U9016")}: {IntConnHandler?.ActConn.Name}";
                    TicketCreator ticketCreator = new(apiConnection, userConfig, authenticationStateTask!.Result.User, middlewareClient, WorkflowPhases.implementation, requestedRulePolicyChecker);
                    if (await ticketCreator.PromoteNewInterfaceImplTask((long)ActConn.TicketId, ExtStates.Done, comment))
                    {
                        DisplayMessageInUi(null, comment, userConfig.GetText("U9013"), false);
                    }
                }
                catch (Exception exception)
                {
                    DisplayMessageInUi(exception, userConfig.GetText("update_ticket"), "", true);
                }
            }
        }

        public void InterfaceToConn(ModellingConnection interf)
        {
            InterfaceName = interf.Name ?? "";
            SrcReadOnly = interf.SourceFilledOrLabelled();
            DstReadOnly = interf.DestinationFilledOrLabelled();
            SvcReadOnly = true;
            ActConn.IsInterface = false;
            ActConn.UsedInterfaceId = interf.Id;
            ActConn.InterfaceIsRequested = interf.IsRequested;
            ActConn.InterfaceIsRejected = interf.GetBoolProperty(ConState.Rejected.ToString());
            ActConn.InterfaceIsDecommissioned = interf.GetBoolProperty(ConState.Decommissioned.ToString());
            ActConn.InterfaceNoPermission = EvaluateInterfaceNoPermission(interf, ActConn.AppId ?? Application.Id);
            ActConn.TicketId = interf.TicketId;
            if (SrcReadOnly)
            {
                SrcAppServerToDelete.AddRange([.. ModellingAppServerWrapper.Resolve(ActConn.SourceAppServers)]);
                ActConn.SourceAppServers = [.. interf.SourceAppServers];
                SrcAppRolesToDelete.AddRange([.. ModellingAppRoleWrapper.Resolve(ActConn.SourceAppRoles)]);
                ActConn.SourceAppRoles = [.. interf.SourceAppRoles];
                SrcAreasToDelete.AddRange([.. ModellingNetworkAreaWrapper.Resolve(ActConn.SourceAreas)]);
                ActConn.SourceAreas = [.. interf.SourceAreas];
                SrcNwGroupsToDelete.AddRange([.. ModellingNwGroupWrapper.Resolve(ActConn.SourceOtherGroups)]);
                ActConn.SourceOtherGroups = [.. interf.SourceOtherGroups];
                ActConn.SourceLabels = [.. interf.SourceLabels];
                ActConn.SrcFromInterface = true;
            }
            else
            {
                DstAppServerToDelete.AddRange([.. ModellingAppServerWrapper.Resolve(ActConn.DestinationAppServers)]);
                ActConn.DestinationAppServers = [.. interf.DestinationAppServers];
                DstAppRolesToDelete.AddRange([.. ModellingAppRoleWrapper.Resolve(ActConn.DestinationAppRoles)]);
                ActConn.DestinationAppRoles = [.. interf.DestinationAppRoles];
                DstAreasToDelete.AddRange([.. ModellingNetworkAreaWrapper.Resolve(ActConn.DestinationAreas)]);
                ActConn.DestinationAreas = [.. interf.DestinationAreas];
                DstNwGroupsToDelete.AddRange([.. ModellingNwGroupWrapper.Resolve(ActConn.DestinationOtherGroups)]);
                ActConn.DestinationOtherGroups = [.. interf.DestinationOtherGroups];
                ActConn.DestinationLabels = [.. interf.DestinationLabels];
                ActConn.DstFromInterface = true;
            }
            SvcToDelete.AddRange([.. ModellingServiceWrapper.Resolve(ActConn.Services)]);
            ActConn.Services = [.. interf.Services];
            SvcGrpToDelete.AddRange([.. ModellingServiceGroupWrapper.Resolve(ActConn.ServiceGroups)]);
            ActConn.ServiceGroups = [.. interf.ServiceGroups];
            ActConn.ExtraConfigsFromInterface = interf.ExtraConfigs;
            RefreshLabelGroups();
        }

        public void RemoveInterf()
        {
            InterfaceName = "";
            if (SrcReadOnly)
            {
                ActConn.SourceAppServers = [];
                ActConn.SourceAppRoles = [];
                ActConn.SourceAreas = [];
                ActConn.SourceOtherGroups = [];
                ActConn.SourceLabels = [];
                ActConn.SrcFromInterface = false;
            }
            if (DstReadOnly)
            {
                ActConn.DestinationAppServers = [];
                ActConn.DestinationAppRoles = [];
                ActConn.DestinationAreas = [];
                ActConn.DestinationOtherGroups = [];
                ActConn.DestinationLabels = [];
                ActConn.DstFromInterface = false;
            }
            ActConn.Services = [];
            ActConn.ServiceGroups = [];
            ActConn.UsedInterfaceId = null;
            ActConn.InterfaceIsRequested = false;
            ActConn.InterfaceIsRejected = false;
            ActConn.InterfaceIsDecommissioned = false;
            ActConn.InterfaceNoPermission = false;
            ActConn.TicketId = null;
            SrcReadOnly = false;
            DstReadOnly = false;
            SvcReadOnly = false;
            ActConn.ExtraConfigsFromInterface = [];
            RefreshLabelGroups();
        }

        public bool PreparePublishInterface()
        {
            bool publishRequested = !AddMode && ActConn.IsInterface && ActConn.IsRequested && !ActConn.IsPublished &&
                ActConn.InterfacePermission != InterfacePermissions.Private.ToString();
            if (publishRequested)
            {
                ActConn.Creator = userConfig.User.Name;
                ActConn.IsRequested = false;
                ActConn.IsPublished = true;
                if (ActConn.AppId == null)
                {
                    ActConn.AppId = ActConn.ProposedAppId;
                    ActConn.ProposedAppId = null;
                }
            }
            return publishRequested;
        }

        private async Task DecommInterface()
        {
            await DecommInterfaceInDb();
            await UpdateStatusInterfaceUsersDecomm();
        }

        private async Task DecommInterfaceInDb()
        {
            try
            {
                var Variables = new
                {
                    id = ActConn.Id,
                    reason = ActConn.Reason,
                    connProp = ActConn.Properties,
                    removalDate = DateTime.UtcNow
                };
                await apiConnection.SendQueryAsync<ReturnId>(ModellingQueries.updateConnectionDecommission, Variables);
                await LogChange(ModellingTypes.ChangeType.Decommission, ModellingTypes.ModObjectType.Connection, ActConn.Id,
                    $"Decommissioned {kInterface}: {ActConn.Name}", Application.Id);

                Connections[Connections.FindIndex(x => x.Id == ActConn.Id)] = ActConn;
                foreach (var conn in Connections.Where(x => x.UsedInterfaceId == ActConn.Id))
                {
                    await ExtractUsedInterface(conn);
                }
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText(EditConnection), "", true);
            }
        }

        private async Task UpdateStatusInterfaceUsersDecomm()
        {
            try
            {
                foreach (var conn in UsingConnections.Where(c => !c.GetBoolProperty(ConState.InterfaceDecommissioned.ToString())))
                {
                    conn.AddProperty(ConState.InterfaceDecommissioned.ToString());
                    await apiConnection.SendQueryAsync<ReturnId>(ModellingQueries.updateConnectionProperties, new { id = conn.Id, connProp = conn.Properties });
                }
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("update_interf_user"), "", true);
            }
        }

        private async Task UpdateStatusInterfaceUsersPublished()
        {
            try
            {
                foreach (var conn in UsingConnections.Where(c => c.GetBoolProperty(ConState.InterfaceRequested.ToString())))
                {
                    conn.RemoveProperty(ConState.InterfaceRequested.ToString());
                    await apiConnection.SendQueryAsync<ReturnId>(ModellingQueries.updateConnectionProperties, new { id = conn.Id, connProp = conn.Properties });
                }
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("update_interf_user"), "", true);
            }
        }

        // Preselected Interfaces
        public void RequestRemovePreselectedInterface(ModellingConnection interf)
        {
            actInterface = interf;
            Message = userConfig.GetText("U9006") + interf.Name + "?";
            RemovePreselectedInterfaceMode = true;
        }

        public async Task RemovePreselectedInterface()
        {
            try
            {
                if ((await apiConnection.SendQueryAsync<ReturnId>(ModellingQueries.removeSelectedConnectionFromApp, new { appId = Application.Id, connectionId = actInterface.Id })).AffectedRows > 0)
                {
                    PreselectedInterfaces.Remove(PreselectedInterfaces.FirstOrDefault(x => x.Id == actInterface.Id) ?? throw new KeyNotFoundException("Did not find object."));
                    RemovePreselectedInterfaceMode = false;
                }
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("remove_interface"), "", true);
            }
        }

        public async Task DisplaySelectedInterface(ModellingConnection interf)
        {
            FwoOwner? app = AllApps.FirstOrDefault(x => x.Id == interf.AppId);
            IntConnHandler = new ModellingConnectionHandler(apiConnection, userConfig, app ?? new(), Connections, interf, false, true, DisplayMessageInUi, DefaultInit.DoNothing, false);
            await IntConnHandler.Init();
            DisplaySelectedInterfaceMode = true;
        }

        private async Task AddToPreselectedList(ModellingConnection? requestedInterface)
        {
            try
            {
                if (requestedInterface != null)
                {
                    if (PreselectedInterfaces.Any(selected => selected.Id == requestedInterface.Id))
                    {
                        return;
                    }

                    var Variables = new
                    {
                        appId = requestedInterface.AppId,
                        connectionId = requestedInterface.Id
                    };
                    await apiConnection.SendQueryAsync<ReturnIdWrapper>(ModellingQueries.addSelectedConnection, Variables);
                    PreselectedInterfaces.Add(requestedInterface);
                }
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("add_interface"), "", true);
            }
        }
    }
}
