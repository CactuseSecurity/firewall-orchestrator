using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Modelling;
using FWO.Data.Workflow;
using System.Text.Json;

namespace FWO.Services.Modelling
{
    /// <summary>
    /// Part of the variance analysis requesting services and service groups as firewall objects. With services requested
    /// as objects (<c>modRequestServicesAsObjects</c>, fully integrated mode only) every service is named by its values
    /// (<see cref="ServiceNaming"/>), in object tasks, rules and service groups alike, and a service missing on a
    /// management is requested in an object task before the rule tasks; an app requests only its own and global services. Managements that write labels or hand tasks to an external ticket system keep the
    /// modelled names, as their rules hold the services or the ticket system references some services (e.g. ICMP) by name.
    /// Foreign objects are never reused, and a rule change keeps the names of the services the rule already has with the
    /// same values. Service groups that are not resolved are named by their id string on the firewall and requested like
    /// app roles: created if missing, changed if their members differ.
    /// </summary>
    public partial class ModellingVarianceAnalysis
    {
        private readonly Dictionary<int, Dictionary<string, NetworkService>> prodServicesByName = [];

        /// <summary>
        /// Whether the services of the management are named by their values and requested as objects of their own: only if
        /// switched on and in the fully integrated mode, not on managements that write labels, whose rules hold their
        /// services, and not where rule or object tasks go to an external ticket system, which references some services
        /// (e.g. ICMP) by their name.
        /// </summary>
        private bool RequestsServiceObjectsOn(Management mgt) =>
            userConfig.ModRequestServicesAsObjects && userConfig.ModIntegrationMode == ModIntegrationMode.FullyIntegrated && !WritesLabels(mgt)
            && !SettingsOf(mgt).UsesExternalTicketSystem(false) && !SettingsOf(mgt).UsesExternalTicketSystem(true);

        /// <summary>The name a modelled service is requested by on the management: generated from its values where services are requested as objects, else its modelled name.</summary>
        private string ServiceRequestName(ModellingService service, Management mgt) => RequestsServiceObjectsOn(mgt) ? ServiceNaming.GeneratedName(service) : service.Name;

        /// <summary>
        /// Whether the rule comparison accepts the generated names of modelled services besides their modelled names: only
        /// if it regards the names of services and the services of the management are named by their values.
        /// </summary>
        private bool ComparesGeneratedServiceNames(Management mgt) => ruleRecognitionOption.SvcRegardName && RequestsServiceObjectsOn(mgt);

        /// <summary>
        /// Names the modelled services, and the members of modelled service groups, by their values as on the firewall,
        /// unless the rules use their modelled names: rules written before keep matching, new rules carry generated names.
        /// The services are copies made for the comparison.
        /// </summary>
        /// <param name="services">Modelled services and service groups converted for the comparison.</param>
        /// <param name="ruleServiceNames">Names of the services of the rules, also of the members of their service groups.</param>
        private static void UseGeneratedServiceNames(List<NetworkService> services, HashSet<string> ruleServiceNames)
        {
            foreach (NetworkService service in services)
            {
                List<NetworkService?> members = service.Type.Name == ServiceType.Group
                    ? [.. service.ServiceGroupFlats.Select(flat => flat.Object), .. service.ServiceGroups.Select(member => member.Object)]
                    : [service];
                foreach (NetworkService member in members.OfType<NetworkService>().Where(member => member.Type.Name != ServiceType.Group && !ruleServiceNames.Contains(member.Name)))
                {
                    member.Name = ServiceNaming.GeneratedName(member.ProtoId, member.DestinationPort, member.DestinationPortEnd);
                }
            }
        }

        /// <summary>The names of the services of rules, also of the members of their service groups.</summary>
        private static HashSet<string> RuleServiceNames(List<Rule> rules)
        {
            List<NetworkService> services = [.. rules.SelectMany(rule => rule.Services.Select(wrapper => wrapper.Content))];
            IEnumerable<NetworkService?> members = services.SelectMany(service => service.ServiceGroupFlats.Select(flat => flat.Object));
            return [.. services.Select(service => service.Name), .. members.OfType<NetworkService>().Select(member => member.Name)];
        }

        /// <summary>The modelled names of the services of a connection, also of the members of its service groups.</summary>
        private static HashSet<string> ModelledServiceNames(ModellingConnection conn)
        {
            IEnumerable<ModellingService> groupMembers = ModellingServiceGroupWrapper.Resolve(conn.ServiceGroups).SelectMany(group => ModellingServiceWrapper.Resolve(group.Services));
            return [.. ModellingServiceWrapper.Resolve(conn.Services).Concat(groupMembers).Select(service => service.Name)];
        }

        /// <summary>
        /// Loads the services and service groups of the management that the connections would request, by their names, to
        /// tell which are missing; only where services are requested as objects or service groups are not resolved.
        /// </summary>
        private async Task LoadProdServices(Management mgt, List<ModellingConnection> connections)
        {
            prodServicesByName[mgt.Id] = new(StringComparer.OrdinalIgnoreCase);
            if (!RequestsServiceObjectsOn(mgt) && ResolvesServiceGroups(mgt))
            {
                return;
            }
            HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
            foreach (ModellingConnection conn in connections)
            {
                ModellingServiceWrapper.Resolve(conn.Services).ToList().ForEach(service => names.Add(ServiceRequestName(service, mgt)));
                foreach (ModellingServiceGroup group in ModellingServiceGroupWrapper.Resolve(conn.ServiceGroups))
                {
                    names.Add(group.FirewallName());
                    ModellingServiceWrapper.Resolve(group.Services).ToList().ForEach(member => names.Add(ServiceRequestName(member, mgt)));
                }
            }
            names.RemoveWhere(string.IsNullOrWhiteSpace);
            if (names.Count == 0)
            {
                return;
            }
            List<NetworkService> services = await apiConnection.SendQueryAsync<List<NetworkService>>(ModellingQueries.getManagementServicesByName,
                new { mgmId = mgt.Id, names = names.ToList() });
            foreach (NetworkService service in services)
            {
                prodServicesByName[mgt.Id].TryAdd(service.Name, service);
            }
        }

        private NetworkService? ProdService(Management mgt, string name) => prodServicesByName.GetValueOrDefault(mgt.Id)?.GetValueOrDefault(name);

        /// <summary>
        /// Requests the services a rule task references that are missing on the management as objects of their own, before
        /// the rule tasks; an app requests only its own and global services. Members of resolved service groups are services
        /// of the rule; members of service groups written as groups are requested with their group, see
        /// <see cref="NewServiceGroupMember"/>.
        /// </summary>
        /// <param name="conn">The connection of the rule task.</param>
        /// <param name="mgt">The management.</param>
        /// <param name="taskElements">The elements of the rule task.</param>
        private void RequestMissingServiceObjects(ModellingConnection conn, Management mgt, List<WfReqElement> taskElements)
        {
            if (!RequestsServiceObjectsOn(mgt) || conn.IsInterface)
            {
                return;
            }
            Dictionary<string, ModellingService> ownServices = new(StringComparer.OrdinalIgnoreCase);
            IEnumerable<ModellingService> ruleServices = ResolvesServiceGroups(mgt)
                ? ModellingServiceWrapper.Resolve(conn.Services).Concat(ModellingServiceGroupWrapper.Resolve(conn.ServiceGroups).SelectMany(group => ModellingServiceWrapper.Resolve(group.Services)))
                : ModellingServiceWrapper.Resolve(conn.Services);
            foreach (ModellingService service in ruleServices.Where(IsOwnOrGlobal))
            {
                ownServices.TryAdd(ServiceNaming.GeneratedName(service), service);
            }
            foreach (WfReqElement element in taskElements.Where(element => element.Field == ElemFieldType.service.ToString() && element.GroupName == null))
            {
                if (ownServices.TryGetValue(element.Name ?? "", out ModellingService? service))
                {
                    RequestServiceObject(service, mgt);
                }
            }
        }

        private bool IsOwnOrGlobal(ModellingService service) => service.IsGlobal || service.AppId == owner.Id;

        /// <summary>
        /// Requests a service that is missing on the management under its generated name in an object task of its own,
        /// once per management; only own and global services, as an app requests no services of other apps.
        /// </summary>
        /// <returns>Whether the service is present on the management or requested as object of its own.</returns>
        private bool RequestServiceObject(ModellingService service, Management mgt)
        {
            string name = ServiceNaming.GeneratedName(service);
            if (ProdService(mgt, name) != null)
            {
                return true;
            }
            if (!IsOwnOrGlobal(service))
            {
                return false;
            }
            string title = userConfig.GetText("new_service") + name;
            if (!IsRequested(TaskList, title, mgt))
            {
                TaskList.Add(new()
                {
                    Title = title,
                    TaskType = WfTaskType.object_create.ToString(),
                    RequestAction = RequestAction.create.ToString(),
                    ManagementId = mgt.Id,
                    OnManagement = mgt,
                    Elements = [ServiceElement(service, RequestAction.create, null, mgt)]
                });
            }
            return true;
        }

        /// <summary>
        /// The new members of a service group written as a group, each with its values only once. Object tasks for missing
        /// members are added before the group task, which the caller adds afterwards.
        /// </summary>
        private List<WfReqElement> NewServiceGroupMembers(IEnumerable<ModellingService> members, string groupName, Management mgt)
        {
            List<WfReqElement> elements = [];
            foreach (ModellingService member in members)
            {
                elements.Add(NewServiceGroupMember(member, groupName, mgt));
            }
            return [.. elements.DistinctBy(ServiceKey)];
        }

        /// <summary>
        /// A new member of a service group written as a group. Where services are requested as objects, a member that is
        /// present on the management or requested in an object task of its own is only added to the group
        /// (addAfterCreation). Else the group task brings the member with its values along and creates it, also a missing
        /// service of another app.
        /// </summary>
        private WfReqElement NewServiceGroupMember(ModellingService member, string groupName, Management mgt)
        {
            bool createdSeparately = RequestsServiceObjectsOn(mgt) && RequestServiceObject(member, mgt);
            return ServiceElement(member, createdSeparately ? RequestAction.addAfterCreation : RequestAction.create, groupName, mgt);
        }

        /// <summary>
        /// The elements with each service of a rule only once: services with the same values get the same generated name
        /// and are one object on the firewall. Services with different names or values stay, also with the same values.
        /// </summary>
        private static List<WfReqElement> DistinctServiceElements(List<WfReqElement> elements)
        {
            HashSet<(string, int?, int?, int?)> services = [];
            return [.. elements.Where(element => element.Field != ElemFieldType.service.ToString() || element.GroupName != null || services.Add(ServiceKey(element)))];
        }

        /// <summary>Name and values of a service element; two elements with the same key are the same object on the firewall.</summary>
        private static (string, int?, int?, int?) ServiceKey(WfReqElement element) =>
            ((element.Name ?? "").ToLowerInvariant(), element.ProtoId, element.Port, element.PortEnd ?? element.Port);

        /// <summary>A service element with its request name on the management and its values, as member of the group if a group name is given.</summary>
        private WfReqElement ServiceElement(ModellingService service, RequestAction action, string? groupName, Management mgt) => new()
        {
            RequestAction = action.ToString(),
            Field = ElemFieldType.service.ToString(),
            Name = ServiceRequestName(service, mgt),
            Port = service.Port,
            PortEnd = service.PortEnd,
            ProtoId = service.ProtoId,
            GroupName = groupName
        };

        /// <summary>
        /// Requests a service group that is not resolved: created if the management does not have it under its firewall
        /// name, changed if its members differ.
        /// </summary>
        private void RequestServiceGroup(ModellingServiceGroup svcGrp, Management mgt)
        {
            string groupName = svcGrp.FirewallName();
            NetworkService? prodGroup = ProdService(mgt, groupName);
            if (prodGroup == null)
            {
                if (!IsRequested(TaskList, userConfig.GetText("new_svc_grp") + groupName, mgt))
                {
                    RequestNewServiceGroup(svcGrp, mgt);
                }
                return;
            }
            string updateTitle = userConfig.GetText("update_svc_grp") + groupName;
            List<ModellingService> members = [.. ModellingServiceWrapper.Resolve(svcGrp.Services)];
            List<NetworkService> prodMembers = [.. prodGroup.ServiceGroups.Select(member => member.Object).OfType<NetworkService>()
                .DistinctBy(member => member.Name, StringComparer.OrdinalIgnoreCase)];
            HashSet<string> prodMemberNames = new(prodMembers.Select(member => member.Name), StringComparer.OrdinalIgnoreCase);
            HashSet<string> modelledMembers = new(members.Select(member => ServiceRequestName(member, mgt)), StringComparer.OrdinalIgnoreCase);
            List<WfReqElement> changes =
            [
                .. NewServiceGroupMembers(members.Where(member => !prodMemberNames.Contains(ServiceRequestName(member, mgt))), groupName, mgt),
                .. prodMembers.Where(member => !modelledMembers.Contains(member.Name)).Select(member => RemovedServiceGroupMember(member, groupName))
            ];
            if (changes.Count > 0 && !IsRequested(TaskList, updateTitle, mgt))
            {
                TaskList.Add(new()
                {
                    Title = updateTitle,
                    TaskType = WfTaskType.group_modify.ToString(),
                    RequestAction = RequestAction.modify.ToString(),
                    ManagementId = mgt.Id,
                    OnManagement = mgt,
                    Elements = changes,
                    AdditionalInfo = JsonSerializer.Serialize(ServiceGroupAddInfo(svcGrp))
                });
            }
        }

        /// <summary>
        /// A member of the service group on the management that the modelled group no longer has. It is removed by its name;
        /// protocol and ports are only taken along for the display.
        /// </summary>
        private static WfReqElement RemovedServiceGroupMember(NetworkService member, string groupName) => new()
        {
            RequestAction = RequestAction.delete.ToString(),
            Field = ElemFieldType.service.ToString(),
            Name = member.Name,
            Port = member.DestinationPort,
            PortEnd = member.DestinationPortEnd,
            ProtoId = member.ProtoId,
            GroupName = groupName
        };

        private static Dictionary<string, string> ServiceGroupAddInfo(ModellingServiceGroup svcGrp) => new()
        {
            { AdditionalInfoKeys.GrpName, svcGrp.FirewallName() },
            { AdditionalInfoKeys.GrpType, nameof(ModellingTypes.ModObjectType.ServiceGroup) },
            { AdditionalInfoKeys.SvcGrpId, svcGrp.Id.ToString() }
        };

        /// <summary>
        /// The elements of a rule change, where services the rule already has with the same protocol and ports keep their
        /// names instead of the generated ones, so that a change of other fields does not exchange them. If the rule
        /// comparison regards service names, only modelled names are kept, as it accepts no other: a foreign name is
        /// replaced by the generated one, else the rule would never match.
        /// </summary>
        private List<WfReqElement> KeepRuleServiceNames(List<WfReqElement> elements, Rule rule, Management mgt, ModellingConnection conn)
        {
            if (!RequestsServiceObjectsOn(mgt))
            {
                return elements;
            }
            HashSet<string>? acceptedNames = ruleRecognitionOption.SvcRegardName ? ModelledServiceNames(conn) : null;
            return elements.ConvertAll(element => ExistingServiceName(element, rule) is string name && (acceptedNames == null || acceptedNames.Contains(name))
                ? new WfReqElement(element) { Name = name }
                : element);
        }

        private static string? ExistingServiceName(WfReqElement element, Rule rule)
        {
            if (element.Field != ElemFieldType.service.ToString() || element.GroupName != null || element.ProtoId == null)
            {
                return null;
            }
            return rule.Services.Select(wrapper => wrapper.Content)
                .FirstOrDefault(service => service.Type.Name != ServiceType.Group && service.ProtoId == element.ProtoId
                    && service.DestinationPort == element.Port && (service.DestinationPortEnd ?? service.DestinationPort) == (element.PortEnd ?? element.Port))?.Name;
        }
    }
}
