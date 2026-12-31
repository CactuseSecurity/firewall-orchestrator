using FWO.Api.Client;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Data;
using FWO.Data.Modelling;

namespace FWO.Services.Modelling
{
    /// <summary>
    /// Manages the time objects of the network modelling: the library of an app, which holds the time objects it created
    /// or took over until they are removed from its list, and those its connections use; the dialog to create or change
    /// one, its deletion and its removal from the list. Time objects belong to no app. One with the same period is taken
    /// over instead of being created twice; a name is generated from the end date (see <see cref="ModellingTimeObjectNaming"/>)
    /// and gets a counter if another time object in FWO or a foreign object on a firewall has it. A time object can only
    /// be changed while connections of other apps do not use it, and only be deleted while no connection uses it; deleting
    /// only marks it removed, and taking over its period again reactivates it.
    /// </summary>
    public class ModellingTimeObjectHandler(ApiConnection apiConnection, UserConfig userConfig, FwoOwner application,
        Action<Exception?, string, string, bool> displayMessageInUi)
    {
        private const string kLikeWildcard = "%";

        /// <summary>
        /// Whether time objects are offered for connections: only while switched on in the fully integrated mode, the only
        /// mode that requests them. A connection that has one from before can only drop it.
        /// </summary>
        public static bool Offered(UserConfig userConfig) => userConfig.ModTimeObjects && userConfig.ModIntegrationMode == ModIntegrationMode.FullyIntegrated;

        /// <summary>The time objects the app uses or created.</summary>
        public List<ModellingTimeObject> TimeObjects { get; private set; } = [];

        /// <summary>The time object of the dialog.</summary>
        public ModellingTimeObject ActTimeObject { get; private set; } = new();

        /// <summary>Entered first day of validity, used without <see cref="StartImmediately"/>; a day not in the future means "immediately" as well.</summary>
        public DateOnly? StartDate { get; set; }

        /// <summary>Whether the time object is valid immediately, without start date; setting it clears the entered start date.</summary>
        public bool StartImmediately
        {
            get => startImmediately;
            set
            {
                startImmediately = value;
                if (value)
                {
                    StartDate = null;
                }
            }
        }

        private bool startImmediately = true;

        /// <summary>Entered last day of validity (mandatory).</summary>
        public DateOnly? EndDate { get; set; }

        public bool AddMode { get; private set; }
        public bool EditMode { get; set; }
        public bool DeleteMode { get; set; }
        public bool RemoveMode { get; set; }

        /// <summary>Whether the last save took over an existing time object instead of creating or changing one.</summary>
        public bool LastSaveTookOver { get; private set; }

        /// <summary>The existing time object with the entered period, which saving a new time object takes over.</summary>
        public ModellingTimeObject? TakeOverCandidate { get; private set; }

        /// <summary>The connections using the time object of the dialog.</summary>
        public List<ModellingConnection> Usage { get; private set; } = [];

        /// <summary>Existing time objects with the entered end date, offered to be taken over; removed ones are not offered.</summary>
        public List<ModellingTimeObject> SameEndDate { get; private set; } = [];

        /// <summary>All time objects with the entered end date, also removed ones, which are reactivated when taken over.</summary>
        private List<ModellingTimeObject> sameEndDate = [];

        /// <summary>
        /// The name the time object of the dialog would get with the entered end date; empty if it keeps its name or no end
        /// date is entered, null if no name fits. The final name is chosen when saving, as others may take this one before.
        /// </summary>
        public string? PreviewName { get; private set; } = "";

        /// <summary>Whether connections of apps the user may not change use the time object of the dialog.</summary>
        public bool UsedByOtherApps => Usage.Any(connection => !IsEditableApp(connection.AppId));

        /// <summary>
        /// Whether the entered end date lies before today, for a new time object or a changed end date: such a time object
        /// would never apply. An expired time object whose end date is kept stays editable.
        /// </summary>
        public bool EndDateInPast => EndDate is DateOnly endDate && (AddMode || ActTimeObject.EndDate != endDate)
            && ModellingTimeObject.HasEnded(endDate, userConfig.Today());

        /// <summary>Whether a connection belongs to an app the user may not change.</summary>
        public bool IsOtherApp(ModellingConnection connection) => !IsEditableApp(connection.AppId);

        /// <summary>Whether the app created the time object; only then it may delete it, others are only removed from its list.</summary>
        public bool IsOwn(ModellingTimeObject timeObject) => timeObject.AppId == application.Id;

        /// <summary>Loads the library of the app: the time objects in its list and those its connections use.</summary>
        public async Task Load()
        {
            try
            {
                TimeObjects = await apiConnection.SendQueryAsync<List<ModellingTimeObject>>(ModellingQueries.getTimeObjectsForApp, new { appId = application.Id });
            }
            catch (Exception exception)
            {
                displayMessageInUi(exception, userConfig.GetText("fetch_data"), "", true);
            }
        }

        /// <summary>Opens the dialog for a new time object.</summary>
        public void Create()
        {
            AddMode = true;
            ActTimeObject = new() { AppId = application.Id };
            StartImmediately = true;
            EndDate = null;
            Usage = [];
            SetSameEndDate([]);
            PreviewName = "";
            TakeOverCandidate = null;
            LastSaveTookOver = false;
            EditMode = true;
        }

        /// <summary>Opens the dialog for an existing time object, with the connections using it.</summary>
        public async Task Edit(ModellingTimeObject timeObject)
        {
            AddMode = false;
            ActTimeObject = new(timeObject);
            StartImmediately = timeObject.StartDate == null;
            StartDate = timeObject.StartDate;
            EndDate = timeObject.EndDate;
            SetSameEndDate([]);
            PreviewName = "";
            TakeOverCandidate = null;
            LastSaveTookOver = false;
            Usage = await LoadUsage(timeObject.Id);
            EditMode = true;
        }

        /// <summary>
        /// Refreshes the dialog after the end date was entered: the name the time object would get, and for a new time object
        /// the existing ones with this end date, to offer them instead.
        /// </summary>
        public async Task RefreshSuggestions()
        {
            SetSameEndDate([]);
            PreviewName = "";
            if (EndDate == null)
            {
                return;
            }
            try
            {
                if (AddMode || ActTimeObject.EndDate != EndDate)
                {
                    PreviewName = await GenerateName(EndDate.Value);
                }
                if (AddMode)
                {
                    SetSameEndDate(await apiConnection.SendQueryAsync<List<ModellingTimeObject>>(ModellingQueries.getTimeObjectsByEndDate,
                        new { endDate = ModellingTimeObject.DbDate(EndDate) }));
                }
                RefreshTakeOver();
            }
            catch (Exception exception)
            {
                displayMessageInUi(exception, userConfig.GetText("fetch_data"), "", true);
            }
        }

        /// <summary>
        /// Finds the existing time object with the entered period, which saving a new time object takes over (a removed one
        /// is reactivated); to be called when the start changes, the end refreshes it with the suggestions.
        /// </summary>
        public void RefreshTakeOver()
        {
            TakeOverCandidate = AddMode && EndDate != null ? SamePeriod(sameEndDate, EnteredStart(), EndDate.Value) : null;
        }

        /// <summary>Keeps the time objects with the entered end date, and those of them offered to be taken over.</summary>
        private void SetSameEndDate(List<ModellingTimeObject> timeObjects)
        {
            sameEndDate = timeObjects;
            SameEndDate = [.. timeObjects.Where(timeObject => !timeObject.Removed)];
        }

        /// <summary>
        /// The time object with the given period among those with its end date, other than the one of the dialog: active
        /// ones first; a removed one only for a new time object, which reactivates it.
        /// </summary>
        private ModellingTimeObject? SamePeriod(List<ModellingTimeObject> sameEnd, DateOnly? startDate, DateOnly endDate) =>
            sameEnd.Where(other => other.Id != ActTimeObject.Id && other.HasPeriod(startDate, endDate) && (AddMode || !other.Removed))
                .OrderBy(other => other.Removed)
                .FirstOrDefault();

        /// <summary>
        /// Saves the dialog: takes over an existing time object with the same period when creating one, else creates or
        /// changes the time object. Returns the saved or taken over time object, null if nothing was saved.
        /// </summary>
        public async Task<ModellingTimeObject?> Save()
        {
            try
            {
                DateOnly? startDate = EnteredStart();
                if (!CheckInput(startDate))
                {
                    return null;
                }
                DateOnly endDate = EndDate!.Value;
                List<ModellingTimeObject> sameEnd = await apiConnection.SendQueryAsync<List<ModellingTimeObject>>(ModellingQueries.getTimeObjectsByEndDate,
                    new { endDate = ModellingTimeObject.DbDate(endDate) });
                ModellingTimeObject? samePeriod = SamePeriod(sameEnd, startDate, endDate);
                if (samePeriod != null)
                {
                    return await TakeOver(samePeriod);
                }
                return await Write(startDate, endDate);
            }
            catch (Exception exception)
            {
                displayMessageInUi(exception, userConfig.GetText(AddMode ? "add_time_object" : "edit_time_object"), "", true);
                return null;
            }
        }

        /// <summary>
        /// Asks to delete a time object the app created: one no connection uses is deleted; one only other apps use is
        /// kept for them and only removed from the list of this app; one connections of this app use stays.
        /// </summary>
        public async Task RequestDelete(ModellingTimeObject timeObject)
        {
            ActTimeObject = new(timeObject);
            Usage = await LoadUsage(timeObject.Id);
            if (Usage.Count == 0)
            {
                DeleteMode = true;
            }
            else if (Usage.Any(connection => connection.AppId == application.Id))
            {
                displayMessageInUi(null, userConfig.GetText("delete_time_object"), userConfig.GetText("E9050"), true);
            }
            else
            {
                // only other apps use it: it is kept for them and only leaves the list of this app
                RemoveMode = true;
            }
        }

        /// <summary>
        /// Asks to remove a time object of another app from the library of the app; it stays there while connections of
        /// the app use it.
        /// </summary>
        public async Task RequestRemove(ModellingTimeObject timeObject)
        {
            ActTimeObject = new(timeObject);
            Usage = await LoadUsage(timeObject.Id);
            if (Usage.Any(connection => connection.AppId == application.Id))
            {
                displayMessageInUi(null, userConfig.GetText("remove_time_object_from_list"), userConfig.GetText("E9052"), true);
                return;
            }
            RemoveMode = true;
        }

        /// <summary>Removes the time object asked for from the library of the app; the time object itself stays.</summary>
        public async Task Remove()
        {
            try
            {
                await apiConnection.SendQueryAsync<object>(ModellingQueries.removeSelectedTimeObject, new { appId = application.Id, timeObjectId = ActTimeObject.Id });
                TimeObjects.RemoveAll(timeObject => timeObject.Id == ActTimeObject.Id);
                RemoveMode = false;
            }
            catch (Exception exception)
            {
                displayMessageInUi(exception, userConfig.GetText("remove_time_object_from_list"), "", true);
            }
        }

        /// <summary>
        /// Deletes the time object asked for: it is only marked removed, so that removed connections keep referring to it
        /// and its name stays taken. The API refuses it while an active connection uses the time object. It also leaves the
        /// library of the app, so that it does not come back there when another app reactivates it.
        /// </summary>
        public async Task Delete()
        {
            try
            {
                if (!await SetRemoved(ActTimeObject.Id, true))
                {
                    displayMessageInUi(null, userConfig.GetText("delete_time_object"), userConfig.GetText("E9050"), true);
                    return;
                }
                await apiConnection.SendQueryAsync<object>(ModellingQueries.removeSelectedTimeObject, new { appId = application.Id, timeObjectId = ActTimeObject.Id });
                TimeObjects.RemoveAll(timeObject => timeObject.Id == ActTimeObject.Id);
                DeleteMode = false;
            }
            catch (Exception exception)
            {
                displayMessageInUi(exception, userConfig.GetText("delete_time_object"), "", true);
            }
        }

        /// <summary>
        /// The first free name for a time object ending on the given day: names of other time objects in FWO are taken,
        /// as are names of objects on a firewall that FWO did not create, whatever their values. Null if no name fits.
        /// </summary>
        public async Task<string?> GenerateName(DateOnly endDate)
        {
            ModellingNamingConvention convention = ModellingNamingConvention.FromJson(userConfig.ModNamingConvention);
            string pattern = kLikeWildcard + endDate.ToString(convention.TimeObjectDateFormat, System.Globalization.CultureInfo.InvariantCulture) + kLikeWildcard;
            List<ModellingTimeObject> fwoObjects = await apiConnection.SendQueryAsync<List<ModellingTimeObject>>(ModellingQueries.getTimeObjectsByName, new { pattern });
            List<FirewallTimeObjectName> firewallObjects = await apiConnection.SendQueryAsync<List<FirewallTimeObjectName>>(ModellingQueries.getFirewallTimeObjectNames, new { pattern });
            HashSet<string> fwoNames = new(fwoObjects.Select(timeObject => timeObject.Name), StringComparer.OrdinalIgnoreCase);
            HashSet<string> otherFwoNames = new(fwoObjects.Where(timeObject => timeObject.Id != ActTimeObject.Id).Select(timeObject => timeObject.Name),
                StringComparer.OrdinalIgnoreCase);
            HashSet<string> foreignNames = new(firewallObjects.Select(timeObject => timeObject.Name).Where(name => !fwoNames.Contains(name)),
                StringComparer.OrdinalIgnoreCase);
            return ModellingTimeObjectNaming.FreeName(endDate, convention,
                name => otherFwoNames.Contains(name) || foreignNames.Contains(name));
        }

        private bool CheckInput(DateOnly? startDate)
        {
            string title = userConfig.GetText(AddMode ? "add_time_object" : "edit_time_object");
            if (EndDate == null || (!StartImmediately && StartDate == null))
            {
                displayMessageInUi(null, title, userConfig.GetText("E5102"), true);
                return false;
            }
            if (EndDateInPast)
            {
                displayMessageInUi(null, title, userConfig.GetText("E9053"), true);
                return false;
            }
            if (startDate > EndDate)
            {
                displayMessageInUi(null, title, userConfig.GetText("E9051"), true);
                return false;
            }
            if (!AddMode && UsedByOtherApps)
            {
                displayMessageInUi(null, title, userConfig.GetText("time_object_not_editable"), true);
                return false;
            }
            return true;
        }

        /// <summary>
        /// Takes over the existing time object with the same period: a new one is not created, and one not in the library
        /// yet is put there, where it stays also while none of the connections of the app uses it. A removed one is
        /// reactivated, so that it keeps its name and stays the same object on the firewall. A changed one would duplicate
        /// it, so the change is refused with the name of the existing one.
        /// </summary>
        private async Task<ModellingTimeObject?> TakeOver(ModellingTimeObject samePeriod)
        {
            if (!AddMode)
            {
                displayMessageInUi(null, userConfig.GetText("edit_time_object"), $"{userConfig.GetText("E9048")} {samePeriod.Name}", true);
                return null;
            }
            if (TimeObjects.All(timeObject => timeObject.Id != samePeriod.Id))
            {
                // selected first, as the API lets an app change only time objects in its library or used by its connections;
                // a removed time object is not listed, but the app may still hold it from before it was removed
                if (!await IsSelectedForApp(samePeriod.Id))
                {
                    await SelectForApp(samePeriod.Id);
                }
                if (samePeriod.Removed && !await Reactivate(samePeriod))
                {
                    return null;
                }
                TimeObjects.Add(samePeriod);
            }
            LastSaveTookOver = true;
            EditMode = false;
            return samePeriod;
        }

        /// <summary>Makes a removed time object usable again; false with a message if the API refused it.</summary>
        private async Task<bool> Reactivate(ModellingTimeObject timeObject)
        {
            if (!await SetRemoved(timeObject.Id, false))
            {
                displayMessageInUi(null, userConfig.GetText("add_time_object"), userConfig.GetText("time_object_not_editable"), true);
                return false;
            }
            timeObject.Removed = false;
            timeObject.RemovalDate = null;
            return true;
        }

        /// <summary>Marks the time object removed or active again; false if the API changed nothing, e.g. as connections use it.</summary>
        private async Task<bool> SetRemoved(int timeObjectId, bool removed)
        {
            // a filter of the API that matches no row gives no result instead of an error
            ReturnId? result = await apiConnection.SendQueryAsync<ReturnId?>(ModellingQueries.updateTimeObjectRemoved,
                new { id = timeObjectId, removed, removalDate = removed ? DateTime.UtcNow : (DateTime?)null });
            return result?.UpdatedId == timeObjectId;
        }

        /// <summary>Puts the time object into the library of the app, where it stays until it is removed from the list.</summary>
        private async Task SelectForApp(int timeObjectId)
        {
            await apiConnection.SendQueryAsync<object>(ModellingQueries.addSelectedTimeObject, new { appId = application.Id, timeObjectId });
        }

        /// <summary>Whether the library of the app holds the time object; an entry may only exist once.</summary>
        private async Task<bool> IsSelectedForApp(int timeObjectId)
        {
            List<TimeObjectSelection> selections = await apiConnection.SendQueryAsync<List<TimeObjectSelection>>(ModellingQueries.getSelectedTimeObject,
                new { appId = application.Id, timeObjectId });
            return selections.Count > 0;
        }

        /// <summary>The entered start: none for "immediately", and none for a day not in the future either.</summary>
        private DateOnly? EnteredStart() => StartImmediately ? null : ModellingTimeObject.NormalizedStart(StartDate, userConfig.Today());

        /// <summary>
        /// Creates or changes the time object. The name is generated for a new time object and when the end date changes;
        /// a changed start keeps the name.
        /// </summary>
        private async Task<ModellingTimeObject?> Write(DateOnly? startDate, DateOnly endDate)
        {
            string? name = AddMode || ActTimeObject.EndDate != endDate ? await GenerateName(endDate) : ActTimeObject.Name;
            if (name == null)
            {
                displayMessageInUi(null, userConfig.GetText(AddMode ? "add_time_object" : "edit_time_object"), userConfig.GetText("E9049"), true);
                return null;
            }
            ActTimeObject.Name = name;
            ActTimeObject.StartDate = startDate;
            ActTimeObject.EndDate = endDate;
            LastSaveTookOver = false;
            if (AddMode)
            {
                ReturnId[]? returnIds = (await apiConnection.SendQueryAsync<ReturnIdWrapper>(ModellingQueries.newTimeObject, new
                {
                    name,
                    startDate = ModellingTimeObject.DbDate(startDate),
                    endDate = ModellingTimeObject.DbDate(endDate),
                    appId = application.Id,
                    creator = userConfig.User.Name
                })).ReturnIds;
                ActTimeObject.Id = returnIds?.FirstOrDefault()?.NewId ?? 0;
                ActTimeObject.Creator = userConfig.User.Name;
                await SelectForApp(ActTimeObject.Id);
                TimeObjects.Add(ActTimeObject);
            }
            else if (!await Update(name, startDate, endDate))
            {
                displayMessageInUi(null, userConfig.GetText("edit_time_object"), userConfig.GetText("time_object_not_editable"), true);
                return null;
            }
            EditMode = false;
            return ActTimeObject;
        }

        /// <summary>
        /// Writes the changed time object of the dialog; false if the API changed nothing, as connections of other apps
        /// use it meanwhile.
        /// </summary>
        private async Task<bool> Update(string name, DateOnly? startDate, DateOnly endDate)
        {
            ReturnId? result = await apiConnection.SendQueryAsync<ReturnId?>(ModellingQueries.updateTimeObject, new
            {
                id = ActTimeObject.Id,
                name,
                startDate = ModellingTimeObject.DbDate(startDate),
                endDate = ModellingTimeObject.DbDate(endDate)
            });
            if (result?.UpdatedId != ActTimeObject.Id)
            {
                return false;
            }
            TimeObjects = [.. TimeObjects.Select(timeObject => timeObject.Id == ActTimeObject.Id ? ActTimeObject : timeObject)];
            return true;
        }

        private async Task<List<ModellingConnection>> LoadUsage(int timeObjectId)
        {
            try
            {
                return await apiConnection.SendQueryAsync<List<ModellingConnection>>(ModellingQueries.getTimeObjectUsage, new { timeObjectId });
            }
            catch (Exception exception)
            {
                displayMessageInUi(exception, userConfig.GetText("fetch_data"), "", true);
                return [];
            }
        }

        private bool IsEditableApp(int? appId) =>
            userConfig.User.Roles.Contains(Roles.Admin) || (appId != null && (appId == application.Id || userConfig.User.Ownerships.Contains(appId.Value)));
    }

    /// <summary>Name of a time object imported from a firewall.</summary>
    public class FirewallTimeObjectName
    {
        [Newtonsoft.Json.JsonProperty("time_obj_name"), System.Text.Json.Serialization.JsonPropertyName("time_obj_name")]
        public string Name { get; set; } = "";
    }

    /// <summary>Entry of a time object in the library of an app.</summary>
    public class TimeObjectSelection
    {
        [Newtonsoft.Json.JsonProperty("app_id"), System.Text.Json.Serialization.JsonPropertyName("app_id")]
        public int AppId { get; set; }

        [Newtonsoft.Json.JsonProperty("time_object_id"), System.Text.Json.Serialization.JsonPropertyName("time_object_id")]
        public int TimeObjectId { get; set; }
    }
}
