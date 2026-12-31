using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Modelling;
using FWO.Api.Client;
using FWO.Api.Client.Queries;


namespace FWO.Services.Modelling
{
    public class ModellingServiceGroupHandler : ModellingHandlerBase
    {
        public List<ModellingServiceGroup> ServiceGroups { get; set; } = [];
        public ModellingServiceGroup ActServiceGroup { get; set; } = new();
        public ModellingServiceHandler? ServiceHandler;
        public List<ModellingService> SvcToDelete { get; set; } = [];
        public bool AddServiceMode = false;
        public bool EditServiceMode = false;
        public bool DeleteServiceMode = false;
        public Func<Task> RefreshParent = DefaultInit.DoNothing;

        /// <summary>Naming convention of service group id strings: pattern, app part and free part.</summary>
        public ModellingNamingConvention NamingConvention { get; }

        private const char kLikeEscape = '\\';
        private readonly string origIdString;


        public ModellingServiceGroupHandler(ApiConnection apiConnection, UserConfig userConfig, FwoOwner application,
            List<ModellingServiceGroup> serviceGroups, ModellingServiceGroup serviceGroup, List<ModellingService> availableServices,
            List<KeyValuePair<int, int>> availableSvcElems, bool addMode, Action<Exception?, string, string, bool> displayMessageInUi,
            Func<Task> refreshParent, bool isOwner = true, bool readOnly = false)
            : base(apiConnection, userConfig, application, addMode, displayMessageInUi, readOnly, isOwner)
        {
            ServiceGroups = serviceGroups;
            ActServiceGroup = serviceGroup;
            ActServiceGroup.AppId = application.Id;
            NamingConvention = ModellingNamingConvention.FromJson(userConfig.ModNamingConvention).ForServiceGroups();
            ActServiceGroup.ManagedIdString.NamingConvention = NamingConvention;
            origIdString = ActServiceGroup.IdString;
            AvailableServices = availableServices;
            AvailableSvcElems = availableSvcElems;
            RefreshParent = refreshParent;
        }

        /// <summary>
        /// Proposes the id string of a service group that has none yet: the pattern, the app part of the application
        /// (not for global groups) and the next free number as free part.
        /// </summary>
        public async Task InitIdString()
        {
            if (ReadOnly || !string.IsNullOrWhiteSpace(ActServiceGroup.IdString))
            {
                return;
            }
            try
            {
                ModellingManagedIdString idString = new() { NamingConvention = NamingConvention };
                idString.FixedPart = NamingConvention.ServiceGroupPattern;
                if (NamingConvention.UseAppPart && !ActServiceGroup.IsGlobal && !string.IsNullOrWhiteSpace(Application.ExtAppId))
                {
                    idString.SetAppPartFromExtId(Application.ExtAppId);
                }
                idString.FreePart = await ProposeFreeNumber(idString);
                ActServiceGroup.ManagedIdString = idString;
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("fetch_data"), "", true);
            }
        }

        /// <summary>
        /// The lowest number not used as free part behind the fixed part of the id string, formatted to the free part
        /// length. Among n used ids one of the numbers 1 to n+1 is always free.
        /// </summary>
        private async Task<string> ProposeFreeNumber(ModellingManagedIdString idString)
        {
            string prefix = idString.CombinedFixPart + idString.Separator;
            List<ModellingServiceGroup> existing = await apiConnection.SendQueryAsync<List<ModellingServiceGroup>>(
                ModellingQueries.getServiceGroupsByIdString, new { pattern = EscapeLike(prefix) + "%" });
            HashSet<string> used = new(existing.Select(group => group.IdString), StringComparer.OrdinalIgnoreCase);
            for (int number = 1; number <= existing.Count + 1; number++)
            {
                string freePart = number.ToString($"D{NamingConvention.FreePartLength}", System.Globalization.CultureInfo.InvariantCulture);
                if (!used.Contains(prefix + freePart))
                {
                    return freePart;
                }
            }
            return "";
        }

        /// <summary>Whether another service group already has the id string, compared regardless of case.</summary>
        private async Task<bool> IdStringAlreadyUsed(string idString)
        {
            List<ModellingServiceGroup> existing = await apiConnection.SendQueryAsync<List<ModellingServiceGroup>>(
                ModellingQueries.getServiceGroupsByIdString, new { pattern = EscapeLike(idString) });
            return existing.Any(group => group.Id != ActServiceGroup.Id && group.IdString.Equals(idString, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Escapes the wildcards of a LIKE pattern, so that the text is matched literally.</summary>
        private static string EscapeLike(string text)
        {
            System.Text.StringBuilder escaped = new();
            foreach (char character in text)
            {
                if (character is '%' or '_' or kLikeEscape)
                {
                    escaped.Append(kLikeEscape);
                }
                escaped.Append(character);
            }
            return escaped.ToString();
        }

        public void ServicesToSvcGroup(List<ModellingService> services)
        {
            foreach (var svc in services)
            {
                if (ActServiceGroup.Services.FirstOrDefault(w => w.Content.Id == svc.Id) == null && !SvcToAdd.Contains(svc))
                {
                    SvcToAdd.Add(svc);
                }
            }
        }

        public async Task RefreshActServiceGroup()
        {
            try
            {
                if (ActServiceGroup.Id > 0)
                {
                    ActServiceGroup = await apiConnection.SendQueryAsync<ModellingServiceGroup>(ModellingQueries.getServiceGroupById, new { id = ActServiceGroup.Id });
                }
                await RefreshParent();
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("fetch_data"), "", true);
            }
        }

        public void CreateService()
        {
            AddServiceMode = true;
            HandleService(new ModellingService() { });
        }

        public void EditService(ModellingService service)
        {
            AddServiceMode = false;
            HandleService(service);
        }

        private void HandleService(ModellingService service)
        {
            try
            {
                service.IsGlobal = ActServiceGroup.IsGlobal;
                ServiceHandler = new ModellingServiceHandler(apiConnection, userConfig, Application, service,
                    AvailableServices, AvailableSvcElems, AddServiceMode, DisplayMessageInUi, IsOwner);
                EditServiceMode = true;
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("edit_service"), "", true);
            }
        }

        public async Task RequestDeleteService(ModellingService service)
        {
            await RequestDeleteServiceBase(service);
            DeleteServiceMode = true;
        }

        public async Task DeleteService()
        {
            try
            {
                DeleteServiceMode = await DeleteService(AvailableServices);
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("delete_service"), "", true);
            }
        }

        public async Task<bool> Save()
        {
            try
            {
                if (ActServiceGroup.Sanitize())
                {
                    DisplayMessageInUi(null, userConfig.GetText("save_service_group"), userConfig.GetText("U0001"), true);
                }
                if (await CheckServiceGroup())
                {
                    foreach (var svc in SvcToDelete)
                    {
                        ActServiceGroup.Services.Remove(ActServiceGroup.Services.FirstOrDefault(x => x.Content.Id == svc.Id) ?? throw new KeyNotFoundException("Did not find app service."));
                    }
                    foreach (var svc in SvcToAdd)
                    {
                        ActServiceGroup.Services.Add(new ModellingServiceWrapper() { Content = svc });
                    }
                    if (AddMode)
                    {
                        await AddServiceGroupToDb();
                    }
                    else
                    {
                        await UpdateServiceGroupInDb();
                        await RefreshParent();
                    }
                    Close();
                    return true;
                }
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("edit_service_group"), "", true);
            }
            return false;
        }

        /// <summary>
        /// Checks the mandatory name and id string, whose free part must not be empty, and that no other service group
        /// has the id string, which names the group on the firewall.
        /// </summary>
        private async Task<bool> CheckServiceGroup()
        {
            if (string.IsNullOrEmpty(ActServiceGroup.Name) || ActServiceGroup.IdString.Length <= NamingConvention.FixedPartLength)
            {
                DisplayMessageInUi(null, userConfig.GetText("edit_service_group"), userConfig.GetText("E5102"), true);
                return false;
            }
            bool idChanged = AddMode || !ActServiceGroup.IdString.Equals(origIdString, StringComparison.OrdinalIgnoreCase);
            if (idChanged && await IdStringAlreadyUsed(ActServiceGroup.IdString))
            {
                DisplayMessageInUi(null, userConfig.GetText("edit_service_group"), ActServiceGroup.IdString + ": " + userConfig.GetText("E9003"), true);
                return false;
            }
            return true;
        }

        private async Task AddServiceGroupToDb()
        {
            try
            {
                int? applicationId = ActServiceGroup.IsGlobal ? null : Application.Id;
                var svcGrpParams = new
                {
                    name = ActServiceGroup.Name,
                    appId = applicationId,
                    comment = ActServiceGroup.Comment,
                    isGlobal = ActServiceGroup.IsGlobal,
                    creator = userConfig.User.Name,
                    idString = ActServiceGroup.IdString
                };
                ReturnId[]? returnIds = (await apiConnection.SendQueryAsync<ReturnIdWrapper>(ModellingQueries.newServiceGroup, svcGrpParams)).ReturnIds;
                if (returnIds != null)
                {
                    ActServiceGroup.Id = returnIds[0].NewId;
                    await LogChange(ModellingTypes.ChangeType.Insert, ModellingTypes.ModObjectType.ServiceGroup, ActServiceGroup.Id,
                        $"New Service Group: {ActServiceGroup.Display()}", Application.Id);
                    foreach (var service in ActServiceGroup.Services)
                    {
                        var svcParams = new
                        {
                            serviceId = service.Content.Id,
                            serviceGroupId = ActServiceGroup.Id
                        };
                        await apiConnection.SendQueryAsync<ReturnId>(ModellingQueries.addServiceToServiceGroup, svcParams);
                        await LogChange(ModellingTypes.ChangeType.Assign, ModellingTypes.ModObjectType.ServiceGroup, ActServiceGroup.Id,
                            $"Added Service {service.Content.Display()} to Service Group: {ActServiceGroup.Display()}", Application.Id);
                    }
                    ActServiceGroup.Creator = userConfig.User.Name;
                    ActServiceGroup.CreationDate = DateTime.UtcNow;
                    ServiceGroups.Add(ActServiceGroup);
                    AvailableSvcElems.Add(new KeyValuePair<int, int>((int)ModellingTypes.ModObjectType.ServiceGroup, ActServiceGroup.Id));
                }
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("add_service_group"), "", true);
            }
        }

        private async Task UpdateServiceGroupInDb()
        {
            try
            {
                var svcGrpParams = new
                {
                    id = ActServiceGroup.Id,
                    name = ActServiceGroup.Name,
                    comment = ActServiceGroup.Comment,
                    idString = ActServiceGroup.IdString
                };
                await apiConnection.SendQueryAsync<ReturnId>(ModellingQueries.updateServiceGroup, svcGrpParams);
                await LogChange(ModellingTypes.ChangeType.Update, ModellingTypes.ModObjectType.ServiceGroup, ActServiceGroup.Id,
                    $"Updated Service Group: {ActServiceGroup.Display()}", Application.Id);
                foreach (var service in SvcToDelete)
                {
                    var svcParams = new
                    {
                        serviceId = service.Id,
                        serviceGroupId = ActServiceGroup.Id
                    };
                    await apiConnection.SendQueryAsync<ReturnId>(ModellingQueries.removeServiceFromServiceGroup, svcParams);
                    await LogChange(ModellingTypes.ChangeType.Unassign, ModellingTypes.ModObjectType.ServiceGroup, ActServiceGroup.Id,
                        $"Removed Service {service.Display()} from Service Group: {ActServiceGroup.Display()}", Application.Id);
                }
                foreach (var service in SvcToAdd)
                {
                    var svcParams = new
                    {
                        serviceId = service.Id,
                        serviceGroupId = ActServiceGroup.Id
                    };
                    await apiConnection.SendQueryAsync<ReturnId>(ModellingQueries.addServiceToServiceGroup, svcParams);
                    await LogChange(ModellingTypes.ChangeType.Assign, ModellingTypes.ModObjectType.ServiceGroup, ActServiceGroup.Id,
                        $"Added Service {service.Display()} to Service Group: {ActServiceGroup.Display()}", Application.Id);
                }
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("edit_service_group"), "", true);
            }
        }

        public void Close()
        {
            DeleteServiceMode = false;
            SvcToAdd = [];
            SvcToDelete = [];
        }
    }
}
