using FWO.Basics;
using FWO.Data;
using FWO.Data.Modelling;
using FWO.Data.Workflow;
using FWO.Logging;
using NetTools;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text.Json;

namespace FWO.Services.Modelling
{
    /// <summary>
    /// Part of Variance Analysis Class analysing the rules, network and service objects for request
    /// </summary>
    public partial class ModellingVarianceAnalysis
    {
        private ModellingAppRole? existingAppRole;
        private List<ModellingAppServerWrapper> newAppServers = [];
        private List<ModellingAppServerWrapper> deletedAppServers = [];
        private List<ModellingAppServerWrapper> unchangedAppServers = [];
        private List<WfReqElement> newGroupMembers = [];
        private List<WfReqElement> newCreatedGroupMembers = [];
        private List<WfReqElement> deletedGroupMembers = [];
        private List<WfReqElement> unchangedGroupMembersDuringCreate = [];
        private List<WfReqElement> unchangedGroupMembers = [];

        private void AnalyseConnectionForRequest(Management mgt, ModellingConnection conn)
        {
            varianceResult = new() { Managements = RelevantManagements };
            AnalyseRules(conn);
            if (varianceResult.ConnsNotImplemented.Count > 0 || IsMissingOnLabelWriter(mgt, conn))
            {
                AddAccessTaskList.Add(ConstructCreateTask(mgt, conn));
            }
            else if (varianceResult.RuleDifferences.Count > 0)
            {
                IEnumerable<Rule> differingRules = varianceResult.RuleDifferences[0].ImplementedRules.Where(r => r.MgmtId == mgt.Id);
                // a management that writes labels writes all rules of the connection with one task, see LabelRuleStepPlanner
                foreach (var rule in WritesLabels(mgt) ? differingRules.Take(1) : differingRules)
                {
                    ChangeAccessTaskList.Add(ConstructRuleTask(mgt, rule, conn, false, ReqElements));
                }
            }
        }

        private void AnalyseDeletedConnsForRequest(Management mgt, List<ModellingConnection> dokuOnlyConnections)
        {
            List<ModellingConnection> RegardedAsDeletedConns = [.. DeletedConns, .. dokuOnlyConnections];
            List<int> RegardedDeletedConnectionIds = RegardedAsDeletedConns.ConvertAll(c => c.Id);
            HashSet<int> requestedConnIds = [];
            foreach (var rule in allModelledRules[mgt.Id].Where(r => !r.ModellFound))
            {
                if (int.TryParse(FindConnectionMarker(rule, mgt.Id), out int connId) && RegardedDeletedConnectionIds.Contains(connId)
                    && (!WritesLabels(mgt) || requestedConnIds.Add(connId)))
                {
                    ModellingConnection deletedConn = RegardedAsDeletedConns.FirstOrDefault(c => c.Id == connId) ?? throw new KeyNotFoundException("Connection not found.");
                    DeleteAccessTaskList.Add(ConstructRuleTask(mgt, rule, deletedConn, true, GetElementsFromRule(rule, deletedConn)));
                }
            }
        }

        private List<WfReqElement> GetElementsFromRule(Rule rule, ModellingConnection deletedConn)
        {
            List<WfReqElement> ruleElements = [];
            Dictionary<string, bool> specialUserObjects = deletedConn.GetSpecialUserObjectNames();
            Dictionary<string, bool> updatableObjects = deletedConn.GetUpdatableObjectNames();
            if (specialUserObjects.Count > 0 || updatableObjects.Count > 0)
            {
                // Get from deleted conn as modelled objects are expected instead of specUser (Then deletion of links is suppressed in this case)
                ruleElements.AddRange(GetNwObjElementsFromConn(deletedConn));
            }
            foreach (var src in rule.Froms.Select(src => src.Object))
            {
                ruleElements.Add(new()
                {
                    RequestAction = RequestAction.unchanged.ToString(),
                    Field = ElemFieldType.source.ToString(),
                    Name = src.Name,
                    IpString = src.IP,
                    IpEnd = src.IpEnd,
                    GroupName = src.Type.Name == ObjectType.Group ? src.Name : null
                });
            }
            foreach (var dest in rule.Tos.Select(dest => dest.Object))
            {
                ruleElements.Add(new()
                {
                    RequestAction = RequestAction.unchanged.ToString(),
                    Field = ElemFieldType.destination.ToString(),
                    Name = dest.Name,
                    IpString = dest.IP,
                    IpEnd = dest.IpEnd,
                    GroupName = dest.Type.Name == ObjectType.Group ? dest.Name : null
                });
            }
            foreach (var svc in rule.Services.Select(svc => svc.Content))
            {
                ruleElements.Add(new()
                {
                    RequestAction = RequestAction.unchanged.ToString(),
                    Field = ElemFieldType.service.ToString(),
                    Name = svc.Name,
                    Port = svc.DestinationPort,
                    PortEnd = svc.DestinationPortEnd,
                    ProtoId = svc.ProtoId,
                    GroupName = svc.Type.Name == ServiceType.Group ? svc.Name : null
                });
            }
            return ruleElements;
        }

        private List<WfReqElement> GetNwObjElementsFromConn(ModellingConnection deletedConn)
        {
            ReqElements = [];
            AnalyseNetworkAreasForRequest(deletedConn, true);
            foreach (ModellingAppRole srcAppRole in ModellingAppRoleWrapper.Resolve(deletedConn.SourceAppRoles))
            {
                ReqElements.Add(new()
                {
                    RequestAction = RequestAction.create.ToString(),
                    Field = ElemFieldType.modelled_source.ToString(),
                    GroupName = srcAppRole.IdString
                });
            }
            foreach (ModellingAppRole dstAppRole in ModellingAppRoleWrapper.Resolve(deletedConn.DestinationAppRoles))
            {
                ReqElements.Add(new()
                {
                    RequestAction = RequestAction.create.ToString(),
                    Field = ElemFieldType.modelled_destination.ToString(),
                    GroupName = dstAppRole.IdString
                });
            }
            AnalyseAppServersForRequest(deletedConn, true);
            return ReqElements.ConvertAll(e => new WfReqElement(e) { RequestAction = RequestAction.unchanged.ToString() });
        }

        private WfReqTask ConstructCreateTask(Management mgt, ModellingConnection conn)
        {
            Dictionary<string, string> addInfo = RuleTaskAdditionalInfo(conn);
            return new()
            {
                Title = ConstructCreateTaskTitle(conn),
                TaskType = WfTaskType.access.ToString(),
                ManagementId = mgt.Id,
                OnManagement = mgt,
                Elements = ReqElements,
                RuleAction = 1,  // Todo ??
                Tracking = 1,  // Todo ??
                AdditionalInfo = JsonSerializer.Serialize(addInfo),
                Comments = [new() { Comment = new() { CommentText = ConstructComment(conn) } }]
            };
        }

        private string ConstructCreateTaskTitle(ModellingConnection conn)
        {
            string commentString = $" ({userConfig.ModModelledMarker + conn.Id.ToString()})";
            // the marker is only taken from the connection id: one in the user-chosen name would point to another connection
            string name = ModelledMarkerText.Strip(conn.Name, userConfig.ModModelledMarker);
            return (conn.IsCommonService ? userConfig.GetText("new_common_service") : userConfig.GetText("new_connection")) + ": " + name + commentString;
        }

        private WfReqTask ConstructRuleTask(Management mgt, Rule rule, ModellingConnection conn, bool delete, List<WfReqElement> elements)
        {
            Dictionary<string, string> addInfo = RuleTaskAdditionalInfo(conn);
            List<WfReqElement> ruleElements =
            [
                .. elements,
                new()
                {
                    Field = ElemFieldType.rule.ToString(),
                    RuleUid = rule.Uid,
                    DeviceId = rule.EnforcingGateways.FirstOrDefault()?.Content?.Id,
                    Name = rule.Name
                }
            ];
            WfReqTask ruleTask = new()
            {
                Title = (delete ? userConfig.GetText("delete_rule") : userConfig.GetText("change_rule")) + ": " + (rule.Name ?? ""),
                TaskType = delete ? WfTaskType.rule_delete.ToString() : WfTaskType.rule_modify.ToString(),
                RequestAction = delete ? RequestAction.delete.ToString() : RequestAction.modify.ToString(),
                ManagementId = mgt.Id,
                OnManagement = mgt,
                Elements = ruleElements,
                RuleAction = 1,  // Todo ??
                Tracking = 1,  // Todo ??
                AdditionalInfo = JsonSerializer.Serialize(addInfo),
                Comments = [new() { Comment = new() { CommentText = ConstructComment(conn) } }]
            };
            Device? device = mgt.Devices.FirstOrDefault(d => d.Id == rule.EnforcingGateways.FirstOrDefault()?.Content?.Id);
            ruleTask.SetDeviceList(device != null ? [device] : []);
            return ruleTask;
        }

        private void AnalyseNetworkAreasForRequest(ModellingConnection conn, bool modelled = false)
        {
            foreach (var area in ModellingNetworkAreaWrapper.Resolve(conn.SourceAreas))
            {
                ReqElements.Add(new()
                {
                    RequestAction = RequestAction.create.ToString(),
                    Field = modelled ? ElemFieldType.modelled_source.ToString() : ElemFieldType.source.ToString(),
                    GroupName = area.IdString
                });
            }
            foreach (var area in ModellingNetworkAreaWrapper.Resolve(conn.DestinationAreas))
            {
                ReqElements.Add(new()
                {
                    RequestAction = RequestAction.create.ToString(),
                    Field = modelled ? ElemFieldType.modelled_destination.ToString() : ElemFieldType.destination.ToString(),
                    GroupName = area.IdString
                });
            }
        }

        private void AnalyseAppRolesForRequest(ModellingConnection conn, Management mgt)
        {
            foreach (ModellingAppRole srcAppRole in ModellingAppRoleWrapper.Resolve(conn.SourceAppRoles))
            {
                AnalyseAppRoleForRequest(srcAppRole, mgt, true);
            }
            foreach (ModellingAppRole dstAppRole in ModellingAppRoleWrapper.Resolve(conn.DestinationAppRoles))
            {
                AnalyseAppRoleForRequest(dstAppRole, mgt);
            }
        }

        private void AnalyseAppRoleForRequest(ModellingAppRole appRole, Management mgt, bool isSource = false)
        {
            bool requestsAppRole = (!userConfig.ModRequestOnlyOwnObjects || appRole.AppId == owner.Id) && !IsExcluded(mgt, ModellingTypes.ModObjectType.AppRole);
            if (requestsAppRole)
            {
                RequestAppRoleChanges(appRole, mgt);
            }

            ReqElements.Add(new()
            {
                RequestAction = RequestAction.create.ToString(),
                Field = isSource ? ElemFieldType.source.ToString() : ElemFieldType.destination.ToString(),
                GroupName = WritesLabels(mgt) ? RuleLabelName(appRole, mgt, requestsAppRole) : appRole.IdString
            });
        }

        /// <summary>
        /// Requests the app role on a management, if it is missing there, its members changed or its label is to be renamed,
        /// unless the same task is requested already.
        /// </summary>
        private void RequestAppRoleChanges(ModellingAppRole appRole, Management mgt)
        {
            if (ResolveProdAppRole(appRole, mgt) == null)
            {
                if (!IsRequested(TaskList, userConfig.GetText("new_app_role") + appRole.IdString, mgt))
                {
                    RequestNewAppRole(appRole, mgt);
                }
            }
            else if (AppRoleChanged(appRole, mgt))
            {
                string updateTitle = userConfig.GetText("update_app_role") + appRole.IdString;
                if (!IsRequested(TaskList, updateTitle + userConfig.GetText("add_members"), mgt)
                    && !IsRequested(DeleteObjectTasksList, updateTitle + userConfig.GetText("remove_members"), mgt))
                {
                    RequestUpdateAppRole(appRole, mgt);
                }
            }
            else if (WritesLabels(mgt) && IsRenamed(existingAppRole, AppRoleLabel(appRole)))
            {
                RequestLabelRename(AppRoleLabel(appRole), existingAppRole!, mgt, appRole.AppServers, AppRoleAddInfo(appRole, mgt));
            }
        }

        private static bool IsRequested(List<WfReqTask> tasks, string title, Management mgt) =>
            tasks.Exists(task => task.Title == title && task.OnManagement?.Id == mgt.Id);

        private async Task AnalyseAppZoneForRequest(Management mgt)
        {
            if (!userConfig.CreateAppZones)
            {
                return;
            }
            ModellingAppZone? oldAppZone = await AppZoneHandler.GetExistingModelledAppZone();
            PlannedAppZoneDbUpdate = await AppZoneHandler.PlanAppZoneDbUpdate(oldAppZone);
            if (IsExcluded(mgt, ModellingTypes.ModObjectType.AppZone) || !SettingsOf(mgt).ModellingCreateAppZones)
            {
                return;
            }
            if (WritesLabels(mgt))
            {
                AnalyseAppZoneLabelForRequest(PlannedAppZoneDbUpdate, mgt);
                return;
            }

            ModellingAppRole? prodAppZone = oldAppZone == null ? null : ResolveProdAppRole(oldAppZone, mgt);
            if (prodAppZone == null)
            {
                RequestNewAppRole(AppZoneHandler.CreateNewAppZone(), mgt);
            }
            else
            {
                ModellingAppZone appZoneToRequest = AppZoneHandler.PlanAppZoneRequest(new ModellingAppZone(prodAppZone));
                if (appZoneToRequest.AppServersNew.Count > 0 || appZoneToRequest.AppServersRemoved.Count > 0)
                {
                    newAppServers = appZoneToRequest.AppServersNew;
                    deletedAppServers = appZoneToRequest.AppServersRemoved;
                    unchangedAppServers = appZoneToRequest.AppServersUnchanged;
                    RequestUpdateAppRole(appZoneToRequest, mgt);
                }
            }
        }

        private ModellingAppRole? ResolveProdAppRole(ModellingAppRole appRole, Management mgt)
        {
            string nwGroupType = appRole.GetType() == typeof(ModellingAppZone) ? "AppZone" : "AppRole";
            Log.WriteDebug($"Search {nwGroupType}", $"Name: {appRole.Name}, IdString: {appRole.IdString}, Management: {mgt.Name}");

            bool shortened = false;
            string prodName = ProdGroupName(appRole, mgt);
            string sanitizedARName = appRole.IdString.SanitizeJsonFieldMand(ref shortened);
            existingAppRole = null;
            if (WritesLabels(mgt))
            {
                // a label of another name or format stands for the app role as well, it is renamed
                existingAppRole = FindProdLabel(mgt, AppRoleLabel(appRole), appRole.IdString);
            }
            else if (allProdAppRoles.TryGetValue(mgt.Id, out List<ModellingAppRole>? prodAppRolesOfMgt))
            {
                existingAppRole = prodAppRolesOfMgt.FirstOrDefault(a => a.Name == prodName || a.Name == sanitizedARName);
            }
            if (existingAppRole != null)
            {
                Log.WriteDebug($"Search {nwGroupType}", $"Found!!");
            }
            return existingAppRole;
        }

        /// <summary>
        /// Resolves the object to request for a modelled app server: an existing object (by name) or one already requested in this run.
        /// Returns the network id of an existing object, if it has already been requested and the name to be used.
        /// </summary>
        private (long?, bool, string) ResolveAppServerId(ModellingAppServer appServer, Management mgt)
        {
            ModellingAppServer requestedAppServer = GetAppServerToRequest(appServer, mgt);
            string requestedName = AppServerHelper.ConstructAppServerName(requestedAppServer, namingConvention);
            Log.WriteDebug("Search AppServer", $"Name: {requestedName}, Ip: {requestedAppServer.Ip}, Management: {mgt.Name}");

            if (allExistingAppServers[mgt.Id].TryGetValue(requestedAppServer, out ModellingAppServer? existingAppServer))
            {
                Log.WriteDebug("Search AppServer", $"Found!!");
                return (existingAppServer.Id, true, requestedName);
            }
            else if (alreadyCreatedAppServers[mgt.Id].FirstOrDefault(a => appServerComparer.Equals(a, requestedAppServer)) != null)
            {
                return (null, true, requestedName);
            }
            else
            {
                alreadyCreatedAppServers[mgt.Id].Add(requestedAppServer);
                return (null, false, requestedName);
            }
        }

        /// <summary>
        /// If ip addresses are regarded and the name of the modelled app server is already used by an existing or already requested
        /// object with another ip, a new object with the ip appended to the name is requested instead.
        /// The existing object is not changed, as it may be used in further rules or groups.
        /// </summary>
        private ModellingAppServer GetAppServerToRequest(ModellingAppServer appServer, Management mgt)
        {
            if (!ruleRecognitionOption.NwRegardIp)
            {
                return appServer;
            }
            ModellingAppServer? sameNameAppServer = allExistingAppServers[mgt.Id].TryGetValue(appServer, out ModellingAppServer? existingAppServer)
                ? existingAppServer
                : alreadyCreatedAppServers[mgt.Id].FirstOrDefault(a => appServerComparer.Equals(a, appServer));
            if (sameNameAppServer == null || HasSameIpRange(sameNameAppServer, appServer))
            {
                return appServer;
            }
            return WithIpSuffixedName(appServer);
        }

        private bool AppRoleChanged(ModellingAppRole appRole, Management mgt)
        {
            newAppServers = [];
            deletedAppServers = [];
            unchangedAppServers = [];

            if (existingAppRole is null)
            {
                return false;
            }
            if (WritesLabels(mgt))
            {
                return LabelMembersChanged(appRole.AppServers, existingAppRole, mgt);
            }

            if (appRole is ModellingAppZone appZone)
            {
                return appZone.AppServersNew.Count > 0 || appZone.AppServersRemoved.Count > 0;
            }

            foreach (ModellingAppServerWrapper appserver in appRole.AppServers)
            {
                ModellingAppServerWrapper? matchingAppServer = existingAppRole.AppServers.FirstOrDefault(a => IsSameGroupMember(a.Content, appserver.Content));
                if (matchingAppServer == null)
                {
                    newAppServers.Add(appserver);
                }
                // keep the existing member: its name may differ from the modelled one (ip only comparison or ip suffixed name)
                else if (!unchangedAppServers.Contains(matchingAppServer))
                {
                    unchangedAppServers.Add(matchingAppServer);
                }
            }
            foreach (ModellingAppServerWrapper exAppserver in existingAppRole.AppServers)
            {
                if (appRole.AppServers.FirstOrDefault(a => IsSameGroupMember(exAppserver.Content, a.Content)) == null)
                {
                    deletedAppServers.Add(exAppserver);
                }
            }
            return newAppServers.Count > 0 || deletedAppServers.Count > 0;
        }

        /// <summary>
        /// Checks if two app servers represent the same group member according to the rule recognition options,
        /// as the rule comparison does: by ip only if only ips are regarded, by name and ip if both are regarded, otherwise by name.
        /// </summary>
        private bool IsSameGroupMember(ModellingAppServer appServer1, ModellingAppServer appServer2)
        {
            bool regardName = ruleRecognitionOption.NwRegardName || !ruleRecognitionOption.NwRegardIp;
            return (!regardName || HasSameName(appServer1, appServer2))
                && (!ruleRecognitionOption.NwRegardIp || HasSameIpRange(appServer1, appServer2));
        }

        /// <summary>
        /// Names are the same, if they are equal or if one is the ip suffixed variant of the other (see GetAppServerToRequest).
        /// </summary>
        private bool HasSameName(ModellingAppServer appServer1, ModellingAppServer appServer2)
        {
            return appServerComparer.Equals(appServer1, appServer2)
                || appServerComparer.Equals(appServer1, WithIpSuffixedName(appServer2))
                || appServerComparer.Equals(WithIpSuffixedName(appServer1), appServer2);
        }

        private ModellingAppServer WithIpSuffixedName(ModellingAppServer appServer)
        {
            return new(appServer) { Name = AppServerHelper.ConstructIpSuffixedAppServerName(appServer, namingConvention) };
        }

        /// <summary>
        /// Compares the ip ranges of two app servers independent of the notation (with or without netmask, empty or set ip end).
        /// Falls back to a string comparison if an address cannot be parsed.
        /// </summary>
        private static bool HasSameIpRange(ModellingAppServer appServer1, ModellingAppServer appServer2)
        {
            if (TryGetIpRange(appServer1, out IPAddressRange? ipRange1) && TryGetIpRange(appServer2, out IPAddressRange? ipRange2))
            {
                return ipRange1.Begin.Equals(ipRange2.Begin) && ipRange1.End.Equals(ipRange2.End);
            }
            return string.Equals(appServer1.Ip, appServer2.Ip, StringComparison.Ordinal)
                && string.Equals(appServer1.IpEnd, appServer2.IpEnd, StringComparison.Ordinal);
        }

        private static bool TryGetIpRange(ModellingAppServer appServer, [NotNullWhen(true)] out IPAddressRange? ipRange)
        {
            ipRange = null;
            if (string.IsNullOrEmpty(appServer.Ip))
            {
                return false;
            }
            try
            {
                (string ipStart, _) = IpOperations.SplitIpToRange(appServer.Ip);
                (_, string ipEnd) = IpOperations.SplitIpToRange(string.IsNullOrEmpty(appServer.IpEnd) ? appServer.Ip : appServer.IpEnd);
                if (IPAddress.TryParse(ipStart, out IPAddress? startAddress) && IPAddress.TryParse(ipEnd, out IPAddress? endAddress))
                {
                    ipRange = new(startAddress, endAddress);
                    return true;
                }
            }
            catch (Exception exception) when (exception is FormatException or ArgumentException)
            {
                Log.WriteDebug("Compare AppServer Ip", $"Ip {appServer.Ip} - {appServer.IpEnd} of {appServer.Name} not parsable: {exception.Message}");
            }
            return false;
        }

        /// <summary>
        /// The additional info of a task of an app role or app zone: its id string, its object type, which the firewall
        /// write takes instead of guessing it from the name, and its id. For a management that writes labels also the label
        /// the group is written as and, if the existing label found last (<see cref="existingAppRole"/>) has another name,
        /// the label to rename.
        /// </summary>
        private Dictionary<string, string> AppRoleAddInfo(ModellingAppRole appRole, Management mgt)
        {
            ModellingTypes.ModObjectType objectType = appRole is ModellingAppZone ? ModellingTypes.ModObjectType.AppZone : ModellingTypes.ModObjectType.AppRole;
            Dictionary<string, string> addInfo = new()
            {
                { AdditionalInfoKeys.GrpName, appRole.IdString },
                { AdditionalInfoKeys.GrpType, objectType.ToString() },
                { AdditionalInfoKeys.AppRoleId, appRole.Id.ToString() }
            };
            if (WritesLabels(mgt))
            {
                AddLabelInfo(addInfo, AppRoleLabel(appRole), existingAppRole);
            }
            return addInfo;
        }

        private void RequestNewAppRole(ModellingAppRole appRole, Management mgt)
        {
            string title = appRole.GetType() == typeof(ModellingAppZone) ? userConfig.GetText("new_app_zone") : userConfig.GetText("new_app_role");
            List<WfReqElement> groupMembers = [];
            foreach (ModellingAppServer appServer in ModellingAppServerWrapper.Resolve(appRole.AppServers))
            {
                (long? networkId, bool alreadyRequested, string requestedName) = ResolveAppServerId(appServer, mgt);
                groupMembers.Add(new()
                {
                    RequestAction = alreadyRequested ? RequestAction.addAfterCreation.ToString() : RequestAction.create.ToString(),
                    Field = ElemFieldType.source.ToString(),
                    Name = requestedName,
                    IpString = appServer.Ip,
                    IpEnd = appServer.IpEnd,
                    GroupName = appRole.IdString,
                    NetworkId = networkId
                });
            }
            Dictionary<string, string>? addInfo = AppRoleAddInfo(appRole, mgt);
            TaskList.Add(new()
            {
                Title = title + appRole.IdString,
                TaskType = WfTaskType.group_create.ToString(),
                RequestAction = RequestAction.create.ToString(),
                ManagementId = mgt.Id,
                OnManagement = mgt,
                Elements = groupMembers,
                AdditionalInfo = JsonSerializer.Serialize(addInfo)
            });
        }

        private void RequestUpdateAppRole(ModellingAppRole appRole, Management mgt)
        {
            string title = appRole.GetType() == typeof(ModellingAppZone) ? userConfig.GetText("update_app_zone") : userConfig.GetText("update_app_role");
            FillGroupMembers(appRole.IdString, mgt);
            Dictionary<string, string>? addInfo = AppRoleAddInfo(appRole, mgt);
            if (newGroupMembers.Count > 0)
            {
                newGroupMembers.AddRange(unchangedGroupMembers);
                newGroupMembers.AddRange(unchangedGroupMembersDuringCreate); // will be deleted later
                TaskList.Add(new()
                {
                    Title = title + appRole.IdString + userConfig.GetText("add_members"),
                    TaskType = WfTaskType.group_modify.ToString(),
                    RequestAction = RequestAction.modify.ToString(),
                    ManagementId = mgt.Id,
                    OnManagement = mgt,
                    Elements = newGroupMembers,
                    AdditionalInfo = JsonSerializer.Serialize(addInfo)
                });
            }
            if (deletedGroupMembers.Count > 0)
            {
                deletedGroupMembers.AddRange(unchangedGroupMembers);
                deletedGroupMembers.AddRange(newCreatedGroupMembers);
                DeleteObjectTasksList.Add(new()
                {
                    Title = title + appRole.IdString + userConfig.GetText("remove_members"),
                    TaskType = WfTaskType.group_modify.ToString(),
                    RequestAction = RequestAction.modify.ToString(),
                    ManagementId = mgt.Id,
                    OnManagement = mgt,
                    Elements = deletedGroupMembers,
                    AdditionalInfo = JsonSerializer.Serialize(addInfo)
                });
            }
        }

        private void FillGroupMembers(string idString, Management mgt)
        {
            newGroupMembers = [];
            newCreatedGroupMembers = [];
            deletedGroupMembers = [];
            unchangedGroupMembers = [];
            unchangedGroupMembersDuringCreate = [];
            foreach (var appServer in newAppServers.Select(a => a.Content))
            {
                (long? networkId, bool alreadyRequested, string requestedName) = ResolveAppServerId(appServer, mgt);
                newGroupMembers.Add(new()
                {
                    RequestAction = alreadyRequested ? RequestAction.addAfterCreation.ToString() : RequestAction.create.ToString(),
                    Field = ElemFieldType.source.ToString(),
                    Name = requestedName,
                    IpString = appServer.Ip,
                    IpEnd = appServer.IpEnd,
                    GroupName = idString,
                    NetworkId = networkId
                });
                newCreatedGroupMembers.Add(new()
                {
                    RequestAction = RequestAction.unchanged.ToString(),
                    Field = ElemFieldType.source.ToString(),
                    Name = requestedName,
                    IpString = appServer.Ip,
                    IpEnd = appServer.IpEnd,
                    GroupName = idString,
                    NetworkId = networkId
                });
            }
            foreach (var appServer in unchangedAppServers.Select(a => a.Content))
            {
                unchangedGroupMembers.Add(new()
                {
                    RequestAction = RequestAction.unchanged.ToString(),
                    Field = ElemFieldType.source.ToString(),
                    Name = appServer.Name,
                    IpString = appServer.Ip,
                    IpEnd = appServer.IpEnd,
                    GroupName = idString
                });
            }
            foreach (var appServer in deletedAppServers.Select(a => a.Content))
            {
                unchangedGroupMembersDuringCreate.Add(new()
                {
                    RequestAction = RequestAction.unchanged.ToString(),
                    Field = ElemFieldType.source.ToString(),
                    Name = appServer.Name,
                    IpString = appServer.Ip,
                    IpEnd = appServer.IpEnd,
                    GroupName = idString
                });
                deletedGroupMembers.Add(new()
                {
                    RequestAction = RequestAction.delete.ToString(),
                    Field = ElemFieldType.source.ToString(),
                    Name = appServer.Name,
                    IpString = appServer.Ip,
                    IpEnd = appServer.IpEnd,
                    GroupName = idString
                });
            }
        }

        private void AnalyseAppServersForRequest(ModellingConnection conn, bool modelled = false)
        {
            foreach (var srcAppServer in conn.SourceAppServers.Select(a => a.Content))
            {
                ReqElements.Add(new()
                {
                    RequestAction = RequestAction.create.ToString(),
                    Field = modelled ? ElemFieldType.modelled_source.ToString() : ElemFieldType.source.ToString(),
                    Name = srcAppServer.Name,
                    IpString = srcAppServer.Ip,
                    IpEnd = srcAppServer.IpEnd
                });
            }
            foreach (var dstAppServer in conn.DestinationAppServers.Select(a => a.Content))
            {
                ReqElements.Add(new()
                {
                    RequestAction = RequestAction.create.ToString(),
                    Field = modelled ? ElemFieldType.modelled_destination.ToString() : ElemFieldType.destination.ToString(),
                    Name = dstAppServer.Name,
                    IpString = dstAppServer.Ip,
                    IpEnd = dstAppServer.IpEnd
                });
            }
        }

        private void AnalyseServiceGroupsForRequest(ModellingConnection conn, Management mgt)
        {
            foreach (ModellingServiceGroup svcGrp in ModellingServiceGroupWrapper.Resolve(conn.ServiceGroups))
            {
                if (ResolvesServiceGroups(mgt))
                {
                    AddResolvedServiceGroup(svcGrp);
                    continue;
                }

                if ((!userConfig.ModRequestOnlyOwnObjects || svcGrp.AppId == owner.Id) && !IsExcluded(mgt, ModellingTypes.ModObjectType.ServiceGroup) &&
                    TaskList.FirstOrDefault(x => x.Title == userConfig.GetText("new_svc_grp") + svcGrp.Name && x.OnManagement?.Id == mgt.Id) == null)
                {
                    RequestNewServiceGroup(svcGrp, mgt);
                }

                ReqElements.Add(new()
                {
                    RequestAction = RequestAction.create.ToString(),
                    Field = ElemFieldType.service.ToString(),
                    GroupName = svcGrp.Name
                });
            }
        }

        private void AddResolvedServiceGroup(ModellingServiceGroup svcGrp)
        {
            foreach (ModellingService svc in ModellingServiceWrapper.Resolve(svcGrp.Services))
            {
                ReqElements.Add(new()
                {
                    RequestAction = RequestAction.create.ToString(),
                    Field = ElemFieldType.service.ToString(),
                    Name = svc.Name,
                    Port = svc.Port,
                    PortEnd = svc.PortEnd,
                    ProtoId = svc.ProtoId
                });
            }
        }

        private void RequestNewServiceGroup(ModellingServiceGroup svcGrp, Management mgt)
        {
            List<WfReqElement> groupMembers = [];
            foreach (ModellingService svc in ModellingServiceWrapper.Resolve(svcGrp.Services))
            {
                groupMembers.Add(new()
                {
                    RequestAction = RequestAction.create.ToString(),
                    Field = ElemFieldType.service.ToString(),
                    Name = svc.Name,
                    Port = svc.Port,
                    PortEnd = svc.PortEnd,
                    ProtoId = svc.ProtoId,
                    GroupName = svcGrp.Name
                });
            }
            Dictionary<string, string>? addInfo = new()
            {
                { AdditionalInfoKeys.GrpName, svcGrp.Name },
                { AdditionalInfoKeys.GrpType, nameof(ModellingTypes.ModObjectType.ServiceGroup) },
                { AdditionalInfoKeys.SvcGrpId, svcGrp.Id.ToString() }
            };
            TaskList.Add(new()
            {
                Title = userConfig.GetText("new_svc_grp") + svcGrp.Name,
                TaskType = WfTaskType.group_create.ToString(),
                ManagementId = mgt.Id,
                OnManagement = mgt,
                Elements = groupMembers,
                AdditionalInfo = JsonSerializer.Serialize(addInfo)
            });
        }

        private void AnalyseServicesForRequest(ModellingConnection conn)
        {
            foreach (ModellingService svc in ModellingServiceWrapper.Resolve(conn.Services))
            {
                ReqElements.Add(new()
                {
                    RequestAction = RequestAction.create.ToString(),
                    Field = ElemFieldType.service.ToString(),
                    Name = svc.Name,
                    Port = svc.Port,
                    PortEnd = svc.PortEnd,
                    ProtoId = svc.ProtoId
                });
            }
        }
    }
}
