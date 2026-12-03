using System.Collections.Immutable;
using FWO.Api.Client.Queries;
using FWO.Basics;
using FWO.Data;
using FWO.Data.Labelling;
using FWO.Data.Modelling;

namespace FWO.Services.Modelling
{
    /// <summary>
    /// Labels as source and destination of a connection: the labels of an AND-group are ANDed, the groups of a side and
    /// the objects of the side are ORed.
    /// </summary>
    public partial class ModellingConnectionHandler
    {
        private static readonly ImmutableArray<string> kGroupLabelKeys = [DynamicIpLabel.kAppRoleKey, DynamicIpLabel.kAppZoneKey];
        private List<ConnectionLabel> storedSrcLabels = [];
        private List<ConnectionLabel> storedDstLabels = [];

        /// <summary>
        /// The AND-groups of the source labels as edited.
        /// </summary>
        public List<List<ConnectionLabel>> SrcLabelGroups { get; private set; } = [];

        /// <summary>
        /// The AND-groups of the destination labels as edited.
        /// </summary>
        public List<List<ConnectionLabel>> DstLabelGroups { get; private set; } = [];

        /// <summary>
        /// The labels the user may assign: all labels except those of AppRole and AppZone, App labels only of own apps
        /// (for admins of all apps), never one without owner.
        /// </summary>
        public List<LabelValue> SelectableLabels { get; private set; } = [];

        /// <summary>
        /// True if labels may be edited: label-based modelling is switched on and the connection is not read-only.
        /// Otherwise assigned labels are only shown.
        /// </summary>
        public bool LabelEditingEnabled => userConfig.LabelBasedModelling && !ReadOnly;

        /// <summary>
        /// Takes over the labels of the connection as stored and as edited.
        /// </summary>
        public void LoadStoredLabels()
        {
            storedSrcLabels = [.. ActConn.SourceLabels];
            storedDstLabels = [.. ActConn.DestinationLabels];
            RefreshLabelGroups();
        }

        /// <summary>
        /// Shows the labels of the connection (e.g. of a used interface) as edited, without changing the stored state.
        /// </summary>
        public void RefreshLabelGroups()
        {
            SrcLabelGroups = ConnectionLabelFormatter.GroupLabels(ActConn.SourceLabels);
            DstLabelGroups = ConnectionLabelFormatter.GroupLabels(ActConn.DestinationLabels);
        }

        /// <summary>
        /// Returns the edited AND-groups of a side.
        /// </summary>
        public List<List<ConnectionLabel>> LabelGroups(bool isSource)
        {
            return isSource ? SrcLabelGroups : DstLabelGroups;
        }

        /// <summary>
        /// Loads the labels the user may assign.
        /// </summary>
        public async Task LoadSelectableLabels()
        {
            try
            {
                List<LabelValue> labels = await apiConnection.SendQueryAsync<List<LabelValue>>(LabellingQueries.getModellingLabels,
                    new { excludedKeys = kGroupLabelKeys });
                SelectableLabels = [.. labels.Where(IsSelectable)];
            }
            catch (Exception exception)
            {
                DisplayMessageInUi(exception, userConfig.GetText("fetch_data"), "", true);
            }
        }

        /// <summary>
        /// True if the user may assign the label: not of a key that stays a group, and an App label only of an own app,
        /// i.e. a value FWO wrote for an owner the user may edit, as the API checks it. Admins may assign the App label
        /// of any app, but none without owner: such a value is left over from a deleted app or was never written by FWO.
        /// </summary>
        public bool IsSelectable(LabelValue label)
        {
            if (kGroupLabelKeys.Contains(label.Key.Name, StringComparer.OrdinalIgnoreCase))
            {
                return false;
            }
            bool isAppLabel = string.Equals(label.Key.Name, userConfig.AppLabelKey.Trim(), StringComparison.OrdinalIgnoreCase);
            if (!isAppLabel)
            {
                return true;
            }
            if (label.OwnerId is not int ownerId)
            {
                return false;
            }
            return userConfig.User.Roles.Contains(Roles.Admin) || userConfig.User.Ownerships.Contains(ownerId);
        }

        /// <summary>
        /// The App label of the app the connection is modelled in among the labels the user may assign; null if the app has
        /// none (yet) or App labels are not used.
        /// </summary>
        public LabelValue? CurrentAppLabelValue => SelectableLabels.Find(label => CurrentAppLabel.IsAppLabel(label.Key.Name, label.Value));

        /// <summary>
        /// Adds a label to an AND-group of a side, or as a new AND-group if no group is given. In the standard label modelling
        /// mode a new AND-group starts with the App label of the app, which each label group needs there.
        /// </summary>
        /// <param name="isSource">True for the source, false for the destination.</param>
        /// <param name="groupIndex">Index of the AND-group, -1 for a new group.</param>
        /// <param name="label">The label to add.</param>
        public void AddLabel(bool isSource, int groupIndex, LabelValue label)
        {
            List<List<ConnectionLabel>> groups = LabelGroups(isSource);
            if (groupIndex < 0 || groupIndex >= groups.Count)
            {
                int andGroup = NextAndGroup(isSource);
                List<ConnectionLabel> newGroup = [];
                if (StartsGroupWithAppLabel() && CurrentAppLabelValue is LabelValue appLabel && appLabel.Id != label.Id)
                {
                    newGroup.Add(new() { LabelId = appLabel.Id, AndGroup = andGroup, Label = appLabel });
                }
                newGroup.Add(new() { LabelId = label.Id, AndGroup = andGroup, Label = label });
                groups.Add(newGroup);
            }
            else if (!groups[groupIndex].Exists(assigned => assigned.LabelId == label.Id))
            {
                groups[groupIndex].Add(new() { LabelId = label.Id, AndGroup = groups[groupIndex][0].AndGroup, Label = label });
            }
        }

        /// <summary>
        /// True if the label may be removed from its AND-group: in the standard label modelling mode the App label of the app
        /// stays while the group holds other labels, as each label group needs it there.
        /// </summary>
        /// <param name="isSource">True for the source, false for the destination.</param>
        /// <param name="groupIndex">Index of the AND-group.</param>
        /// <param name="label">The assigned label.</param>
        public bool IsRemovable(bool isSource, int groupIndex, ConnectionLabel label)
        {
            List<List<ConnectionLabel>> groups = LabelGroups(isSource);
            if (!StartsGroupWithAppLabel() || groupIndex < 0 || groupIndex >= groups.Count)
            {
                return true;
            }
            bool isAppLabel = CurrentAppLabel.IsAppLabel(label.Label.Key.Name, label.Label.Value);
            return !isAppLabel || groups[groupIndex].TrueForAll(assigned => assigned.LabelId == label.LabelId);
        }

        /// <summary>
        /// Removes a label from an AND-group of a side; an emptied group is dropped. The App label of the app is kept while
        /// it may not be removed, see <see cref="IsRemovable"/>.
        /// </summary>
        public void RemoveLabel(bool isSource, int groupIndex, ConnectionLabel label)
        {
            List<List<ConnectionLabel>> groups = LabelGroups(isSource);
            if (groupIndex < 0 || groupIndex >= groups.Count || !IsRemovable(isSource, groupIndex, label))
            {
                return;
            }
            groups[groupIndex].RemoveAll(assigned => assigned.LabelId == label.LabelId);
            if (groups[groupIndex].Count == 0)
            {
                groups.RemoveAt(groupIndex);
            }
        }

        /// <summary>True if label groups have to contain the App label of the app (standard label modelling mode); not for common services.</summary>
        private bool StartsGroupWithAppLabel() => userConfig.LabelModellingMode == LabelModellingMode.Standard && !ActConn.IsCommonService;

        /// <summary>
        /// Formats AND-groups, e.g. "(Stage: Prod AND OS: Linux) OR (Stage: Test)", not encoded.
        /// </summary>
        public static string DisplayLabelGroups(List<List<ConnectionLabel>> groups)
        {
            return ConnectionLabelFormatter.FormatGroups(groups);
        }

        /// <summary>
        /// Writes the changed labels of both sides: new assignments are added, removed ones closed, recorded with one label
        /// change event of the connection. A side taken over from a used interface carries no labels of its own.
        /// </summary>
        /// <param name="connectionId">Id of the saved connection.</param>
        public async Task SaveLabels(int connectionId)
        {
            long? changeEventId = null;
            async Task<long> GetChangeEventId()
            {
                changeEventId ??= (await apiConnection.SendQueryAsync<ReturnId>(LabellingQueries.addConnectionLabelChangeEvent,
                    new { connectionId, actor = userConfig.User.Dn })).Id ?? throw new InvalidOperationException("No label change event id returned.");
                return changeEventId.Value;
            }
            storedSrcLabels = await SaveSide(connectionId, storedSrcLabels, ActConn.SrcFromInterface ? [] : SrcLabelGroups, ModellingTypes.ConnectionField.Source, GetChangeEventId);
            storedDstLabels = await SaveSide(connectionId, storedDstLabels, ActConn.DstFromInterface ? [] : DstLabelGroups, ModellingTypes.ConnectionField.Destination, GetChangeEventId);
            if (!ActConn.SrcFromInterface)
            {
                ActConn.SourceLabels = [.. storedSrcLabels];
            }
            if (!ActConn.DstFromInterface)
            {
                ActConn.DestinationLabels = [.. storedDstLabels];
            }
        }

        private async Task<List<ConnectionLabel>> SaveSide(int connectionId, List<ConnectionLabel> stored, List<List<ConnectionLabel>> groups,
            ModellingTypes.ConnectionField field, Func<Task<long>> getChangeEventId)
        {
            List<ConnectionLabel> wanted = [.. groups.SelectMany(group => group)];
            List<ConnectionLabel> toClose = [.. stored.Where(label => !wanted.Exists(other => SameAssignment(label, other)))];
            List<ConnectionLabel> toAdd = [.. wanted.Where(label => !stored.Exists(other => SameAssignment(label, other)))];
            bool isSource = field == ModellingTypes.ConnectionField.Source;
            if (toClose.Count > 0)
            {
                long removedEventId = await getChangeEventId();
                var assignments = toClose.Select(label => new { label_id = new { _eq = label.LabelId }, and_group = new { _eq = label.AndGroup } }).ToList();
                await apiConnection.SendQueryAsync<ReturnId>(isSource ? LabellingQueries.removeConnectionSourceLabels : LabellingQueries.removeConnectionDestinationLabels,
                    new { connectionId, assignments, removedEventId });
                await LogLabelChanges(toClose, field, ModellingTypes.ChangeType.Unassign, "Removed", "from");
            }
            if (toAdd.Count > 0)
            {
                long createdEventId = await getChangeEventId();
                var labels = toAdd.Select(label => new { connection_id = connectionId, label_id = label.LabelId, and_group = label.AndGroup, created_event_id = createdEventId }).ToList();
                await apiConnection.SendQueryAsync<ReturnId>(isSource ? LabellingQueries.addConnectionSourceLabels : LabellingQueries.addConnectionDestinationLabels,
                    new { labels });
                await LogLabelChanges(toAdd, field, ModellingTypes.ChangeType.Assign, "Added", "to");
            }
            return wanted;
        }

        private async Task LogLabelChanges(List<ConnectionLabel> labels, ModellingTypes.ConnectionField field, ModellingTypes.ChangeType changeType, string verb, string preposition)
        {
            foreach (ConnectionLabel label in labels)
            {
                await LogChange(changeType, ModellingTypes.ModObjectType.Connection, ActConn.Id,
                    $"{verb} Label {label.Display()} (group {label.AndGroup}) {preposition} {GetTypeAndName()}: {field}", Application.Id);
            }
        }

        private static bool SameAssignment(ConnectionLabel label, ConnectionLabel other)
        {
            return label.LabelId == other.LabelId && label.AndGroup == other.AndGroup;
        }

        private int NextAndGroup(bool isSource)
        {
            List<ConnectionLabel> stored = isSource ? storedSrcLabels : storedDstLabels;
            IEnumerable<int> used = stored.Select(label => label.AndGroup).Concat(LabelGroups(isSource).SelectMany(group => group).Select(label => label.AndGroup));
            return used.Any() ? used.Max() + 1 : 0;
        }
    }
}
