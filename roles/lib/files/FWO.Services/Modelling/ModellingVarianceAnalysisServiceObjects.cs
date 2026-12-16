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
    /// management is requested in an object task before the rule tasks; an app requests only its own and global services.
    /// Foreign objects are never reused, and a rule change keeps the names of the services the rule already has with the
    /// same values. Service groups that are not resolved are named by their id string on the firewall and requested like
    /// app roles: created if missing, changed if their members differ.
    /// </summary>
    public partial class ModellingVarianceAnalysis
    {
        private readonly Dictionary<int, Dictionary<string, NetworkService>> prodServicesByName = [];

        /// <summary>Whether services are requested as objects of their own.</summary>
        private bool RequestsServicesAsObjects => userConfig.ModRequestServicesAsObjects && userConfig.ModIntegrationMode == ModIntegrationMode.FullyIntegrated;

        /// <summary>The name a modelled service is requested by: generated from its values for services requested as objects, else its modelled name.</summary>
        private string ServiceRequestName(ModellingService service) => RequestsServicesAsObjects ? ServiceNaming.GeneratedName(service) : service.Name;

        /// <summary>
        /// Whether services are requested as objects on the management: not on managements that write labels, whose rules
        /// hold their services, and not where object tasks go to an external ticket system.
        /// </summary>
        private bool RequestsServiceObjectsOn(Management mgt) =>
            RequestsServicesAsObjects && !WritesLabels(mgt) && !SettingsOf(mgt).UsesExternalTicketSystem(false);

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
                ModellingServiceWrapper.Resolve(conn.Services).ToList().ForEach(service => names.Add(ServiceRequestName(service)));
                foreach (ModellingServiceGroup group in ModellingServiceGroupWrapper.Resolve(conn.ServiceGroups))
                {
                    names.Add(group.FirewallName());
                    ModellingServiceWrapper.Resolve(group.Services).ToList().ForEach(member => names.Add(ServiceRequestName(member)));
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
        /// of the rule; members of service groups written as groups are created by the group task itself.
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
            foreach (ModellingService service in ruleServices.Where(service => service.IsGlobal || service.AppId == owner.Id))
            {
                ownServices.TryAdd(ServiceNaming.GeneratedName(service), service);
            }
            foreach (WfReqElement element in taskElements.Where(element => element.Field == ElemFieldType.service.ToString() && element.GroupName == null))
            {
                string name = element.Name ?? "";
                string title = userConfig.GetText("new_service") + name;
                if (ownServices.TryGetValue(name, out ModellingService? service) && ProdService(mgt, name) == null && !IsRequested(TaskList, title, mgt))
                {
                    TaskList.Add(new()
                    {
                        Title = title,
                        TaskType = WfTaskType.object_create.ToString(),
                        RequestAction = RequestAction.create.ToString(),
                        ManagementId = mgt.Id,
                        OnManagement = mgt,
                        Elements = [ServiceElement(service, RequestAction.create, null)]
                    });
                }
            }
        }

        /// <summary>A service element with its request name and values, as member of the group if a group name is given.</summary>
        private WfReqElement ServiceElement(ModellingService service, RequestAction action, string? groupName) => new()
        {
            RequestAction = action.ToString(),
            Field = ElemFieldType.service.ToString(),
            Name = ServiceRequestName(service),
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
            HashSet<string> prodMembers = new(prodGroup.ServiceGroups.Select(member => member.Object?.Name).OfType<string>(), StringComparer.OrdinalIgnoreCase);
            HashSet<string> modelledMembers = new(members.Select(ServiceRequestName), StringComparer.OrdinalIgnoreCase);
            List<WfReqElement> changes =
            [
                .. members.Where(member => !prodMembers.Contains(ServiceRequestName(member))).Select(member => ServiceElement(member, RequestAction.create, groupName)),
                .. prodMembers.Where(name => !modelledMembers.Contains(name)).Select(name => new WfReqElement
                {
                    RequestAction = RequestAction.delete.ToString(),
                    Field = ElemFieldType.service.ToString(),
                    Name = name,
                    GroupName = groupName
                })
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

        private static Dictionary<string, string> ServiceGroupAddInfo(ModellingServiceGroup svcGrp) => new()
        {
            { AdditionalInfoKeys.GrpName, svcGrp.FirewallName() },
            { AdditionalInfoKeys.GrpType, nameof(ModellingTypes.ModObjectType.ServiceGroup) },
            { AdditionalInfoKeys.SvcGrpId, svcGrp.Id.ToString() }
        };

        /// <summary>
        /// The elements of a rule change, where services the rule already has with the same protocol and ports keep their
        /// names instead of the generated ones, so that a change of other fields does not exchange them.
        /// </summary>
        private List<WfReqElement> KeepRuleServiceNames(List<WfReqElement> elements, Rule rule)
        {
            if (!RequestsServicesAsObjects)
            {
                return elements;
            }
            return elements.ConvertAll(element => ExistingServiceName(element, rule) is string name ? new WfReqElement(element) { Name = name } : element);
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
