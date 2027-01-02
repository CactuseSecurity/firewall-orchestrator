using FWO.Data.Middleware;
using FWO.Data.Workflow;
using FWO.Logging;
using FWO.Services.Workflow;
using NetTools;

namespace FWO.Services.PathAnalysis
{
    /// <summary>
    /// The source and destination address ranges of a request task the path analysis runs on. Elements without an
    /// address of their own are resolved by <see cref="RequestElementRanges"/>: a referenced object task gives the
    /// requested object, a group ordered in the ticket gives its members, and any other group (e.g. an app role or a
    /// network area that already exists on the firewall) gives the members of the Flow catalog group of that id or name.
    /// </summary>
    public sealed class PathAnalysisRanges
    {
        private const string kLogTitle = "Path Analysis";

        /// <summary>Source elements with the address ranges each stands for, in the order of the elements.</summary>
        public List<PathAnalysisElement> SourceElements { get; init; } = [];

        /// <summary>Destination elements with the address ranges each stands for, in the order of the elements.</summary>
        public List<PathAnalysisElement> DestinationElements { get; init; } = [];

        /// <summary>Source address ranges, in the order of the elements.</summary>
        public List<IPAddressRange> Sources { get; init; } = [];

        /// <summary>Destination address ranges, in the order of the elements.</summary>
        public List<IPAddressRange> Destinations { get; init; } = [];

        /// <summary>
        /// Whether the members of every Flow catalog group behind a source or destination element are known. False if
        /// their lookup failed, no catalog is available, or the catalog does not know a group: the ranges then lack the
        /// members of that group, so a path analysis on them is not complete. A group known to have no members does not
        /// make the ranges incomplete.
        /// </summary>
        public bool Complete { get; init; } = true;

        /// <summary>
        /// Resolves the source and destination ranges of a request task.
        /// </summary>
        /// <param name="reqTask">The access task.</param>
        /// <param name="ticketTasks">The tasks of the ticket of the request task, which may order the objects and groups
        /// the request task refers to. The request task itself replaces its stored copy among them.</param>
        /// <param name="resolveCatalogGroups">Resolves one request of Flow catalog groups; null if no catalog is
        /// available, then catalog groups give no range. A failing resolution is logged and gives no range either. In
        /// both cases the ranges are not <see cref="Complete"/>.</param>
        public static async Task<PathAnalysisRanges> Resolve(WfReqTask reqTask, IEnumerable<WfReqTask> ticketTasks,
            Func<FlowGroupResolutionParameters, Task<FlowGroupResolutionResult?>>? resolveCatalogGroups)
        {
            List<WfReqTask> tasks = WithRequestTask(reqTask, ticketTasks);
            Dictionary<string, List<IPAddressRange>> catalogGroupRanges = await ResolveCatalogGroups(reqTask, tasks, resolveCatalogGroups);
            bool complete = true;
            List<PathAnalysisElement> sourceElements = SideElements(reqTask, ElemFieldType.source, tasks, catalogGroupRanges, ref complete);
            List<PathAnalysisElement> destinationElements = SideElements(reqTask, ElemFieldType.destination, tasks, catalogGroupRanges, ref complete);
            return new PathAnalysisRanges
            {
                SourceElements = sourceElements,
                DestinationElements = destinationElements,
                Sources = [.. sourceElements.SelectMany(element => element.Ranges)],
                Destinations = [.. destinationElements.SelectMany(element => element.Ranges)],
                Complete = complete
            };
        }

        /// <summary>
        /// Returns the elements of one side with their ranges; clears <paramref name="complete"/> if the members of a
        /// catalog group behind one of them are not known.
        /// </summary>
        private static List<PathAnalysisElement> SideElements(WfReqTask reqTask, ElemFieldType field, List<WfReqTask> tasks,
            Dictionary<string, List<IPAddressRange>> catalogGroupRanges, ref bool complete)
        {
            List<PathAnalysisElement> elements = [];
            foreach (WfReqElement element in reqTask.Elements.Where(element => element.Field == field.ToString()))
            {
                List<IPAddressRange> ranges = RequestElementRanges.ElementRanges(element, tasks, catalogGroupRanges, out bool elementComplete);
                complete &= elementComplete;
                elements.Add(new PathAnalysisElement { Name = ElementName(element, tasks), Ranges = ranges });
            }
            return elements;
        }

        /// <summary>
        /// Returns the name of an element: its group name, the group or object name of the referenced task, or its own name.
        /// </summary>
        private static string ElementName(WfReqElement element, List<WfReqTask> tasks)
        {
            if (!string.IsNullOrWhiteSpace(element.GroupName))
            {
                return element.GroupName.Trim();
            }
            WfReqTask? referencedTask = element.ObjectTaskId is > 0 ? tasks.FirstOrDefault(task => task.Id == element.ObjectTaskId) : null;
            if (referencedTask != null)
            {
                string referencedName = IsGroupTask(referencedTask)
                    ? referencedTask.GetAddInfoValue(AdditionalInfoKeys.GrpName)
                    : WfObjectTaskHelper.ResolveReferencedElement(element, tasks).Name ?? "";
                if (!string.IsNullOrWhiteSpace(referencedName))
                {
                    return referencedName.Trim();
                }
            }
            return element.Name?.Trim() ?? "";
        }

        private static List<WfReqTask> WithRequestTask(WfReqTask reqTask, IEnumerable<WfReqTask> ticketTasks)
        {
            List<WfReqTask> tasks = [.. ticketTasks.Where(task => !ReferenceEquals(task, reqTask) && (reqTask.Id <= 0 || task.Id != reqTask.Id))];
            tasks.Add(reqTask);
            return tasks;
        }

        /// <summary>
        /// Resolves the members of the catalog groups the request task refers to, directly or as member of a group
        /// ordered in the ticket.
        /// </summary>
        private static async Task<Dictionary<string, List<IPAddressRange>>> ResolveCatalogGroups(WfReqTask reqTask, List<WfReqTask> tasks,
            Func<FlowGroupResolutionParameters, Task<FlowGroupResolutionResult?>>? resolveCatalogGroups)
        {
            List<WfReqElement> groupElements = [.. tasks
                .Where(task => ReferenceEquals(task, reqTask) || IsGroupTask(task))
                .SelectMany(task => task.Elements)
                .Where(element => RequestElementRanges.IsCatalogGroupReference(element, tasks))
                .DistinctBy(RequestElementRanges.CatalogGroupKey)];
            if (groupElements.Count == 0)
            {
                return [];
            }
            if (resolveCatalogGroups == null)
            {
                Log.WriteWarning(kLogTitle, $"The members of {groupElements.Count} catalog groups of request task {reqTask.Id} cannot be resolved: no group resolver is available.");
                return [];
            }
            try
            {
                return await RequestElementRanges.ResolveCatalogGroupsAsync(groupElements, resolveCatalogGroups);
            }
            catch (Exception exception)
            {
                Log.WriteWarning(kLogTitle, $"The members of {groupElements.Count} catalog groups of request task {reqTask.Id} could not be resolved: {exception.Message}");
                return [];
            }
        }

        private static bool IsGroupTask(WfReqTask task)
        {
            return task.TaskType == WfTaskType.group_create.ToString() || task.TaskType == WfTaskType.group_modify.ToString();
        }
    }

    /// <summary>A source or destination element of the path analysis with the address ranges it stands for.</summary>
    public sealed class PathAnalysisElement
    {
        /// <summary>Name of the group or object; empty for an element given by its address only.</summary>
        public string Name { get; init; } = "";

        /// <summary>
        /// The element's own address, or the addresses of the object or the group members it stands for; empty if
        /// none could be resolved.
        /// </summary>
        public List<IPAddressRange> Ranges { get; init; } = [];
    }
}
