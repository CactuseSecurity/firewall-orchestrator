using System.Text.Json.Serialization;
using Newtonsoft.Json;


namespace FWO.Data.Workflow
{
    public class WfState
    {
        [JsonProperty("id"), JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonProperty("name"), JsonPropertyName("name")]
        public string Name { get; set; } = "";

        [JsonProperty("automatic_only"), JsonPropertyName("automatic_only")]
        public bool AutomaticOnly { get; set; } = false;

        /// <summary>Name of the <see cref="WfStateIconType"/> chosen for the state.</summary>
        [JsonProperty("icon_type"), JsonPropertyName("icon_type")]
        public string IconType { get; set; } = nameof(WfStateIconType.Automatic);

        [JsonProperty("actions"), JsonPropertyName("actions")]
        public List<WfStateActionDataHelper> Actions { get; set; } = [];


        public WfState() { }

        public WfState(WfState state)
        {
            Id = state.Id;
            Name = state.Name;
            AutomaticOnly = state.AutomaticOnly;
            IconType = state.IconType;
            Actions = state.Actions;
        }

        /// <summary>
        /// Converts a stored icon type; a missing or unknown value counts as <see cref="WfStateIconType.Automatic"/>.
        /// </summary>
        /// <param name="iconType">Name of the icon type.</param>
        public static WfStateIconType ParseIconType(string? iconType)
        {
            return Enum.TryParse(iconType, out WfStateIconType parsedType) && Enum.IsDefined(parsedType)
                ? parsedType
                : WfStateIconType.Automatic;
        }

        public string ActionList()
        {
            List<string> actionNames = [];
            foreach (var action in Actions)
            {
                actionNames.Add(action.Action.Name);
            }
            return string.Join(", ", actionNames);
        }

        /// <summary>
        /// Returns whether "Create external requests" runs before "Create implementation tasks" when the state is set: both
        /// with event OnSet and the same scope, in the order the actions are executed (sort order, then action id). The
        /// provisioning then finds no implementation tasks yet and writes nothing, and nothing starts it again later.
        /// </summary>
        public bool CreatesExtRequestsBeforeImplTasks()
        {
            List<WfStateAction> onSetActions = [.. Actions
                .OrderBy(stateAction => stateAction.SortOrder)
                .ThenBy(stateAction => stateAction.Action.Id)
                .Select(stateAction => stateAction.Action)
                .Where(action => action.Event == nameof(StateActionEvents.OnSet))];
            foreach (IGrouping<string, WfStateAction> scopeActions in onSetActions.GroupBy(action => action.Scope))
            {
                List<string> actionTypes = [.. scopeActions.Select(action => action.ActionType)];
                int firstExtRequests = actionTypes.IndexOf(nameof(StateActionTypes.CreateExtRequests));
                int lastImplTasks = actionTypes.LastIndexOf(nameof(StateActionTypes.CreateImplTasks));
                if (firstExtRequests >= 0 && firstExtRequests < lastImplTasks)
                {
                    return true;
                }
            }
            return false;
        }
    }
}
