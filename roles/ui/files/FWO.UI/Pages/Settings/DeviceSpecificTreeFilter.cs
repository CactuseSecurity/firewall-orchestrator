using FWO.Ui.Services;

namespace FWO.Ui.Pages.Settings
{
    /// <summary>
    /// Outcome of filtering the device specific settings tree by a search term: which nodes are shown and which
    /// are opened so that every match can be seen. An inactive filter shows the tree as it is.
    /// </summary>
    public sealed class DeviceSpecificTreeFilterResult
    {
        /// <summary>Filter for an empty search term, which leaves the tree unchanged.</summary>
        public static readonly DeviceSpecificTreeFilterResult Inactive = new(false, [], []);

        private readonly HashSet<DeviceSpecificNode> visibleNodes;
        private readonly HashSet<DeviceSpecificNode> openedNodes;

        /// <summary>Creates a filter result.</summary>
        /// <param name="isActive">True when a search term was given.</param>
        /// <param name="visibleNodes">Nodes shown while the filter is active.</param>
        /// <param name="openedNodes">Nodes whose children are shown while the filter is active.</param>
        public DeviceSpecificTreeFilterResult(bool isActive, HashSet<DeviceSpecificNode> visibleNodes, HashSet<DeviceSpecificNode> openedNodes)
        {
            IsActive = isActive;
            this.visibleNodes = visibleNodes;
            this.openedNodes = openedNodes;
        }

        /// <summary>True when a search term was given.</summary>
        public bool IsActive { get; }

        /// <summary>False only when a search term was given and no node matches it.</summary>
        public bool HasMatches => !IsActive || visibleNodes.Count > 0;

        /// <summary>Whether the node is shown.</summary>
        /// <param name="node">Node of the tree.</param>
        public bool IsVisible(DeviceSpecificNode node) => !IsActive || visibleNodes.Contains(node);

        /// <summary>Whether the filter opens the node, so that the matches below it or its own children are shown.</summary>
        /// <param name="node">Node of the tree.</param>
        public bool OpensNode(DeviceSpecificNode node) => IsActive && openedNodes.Contains(node);
    }

    /// <summary>
    /// Filters the device specific settings tree by the names of its nodes, matching like the search of the
    /// settings navigation (case and diacritic insensitive).
    /// </summary>
    public static class DeviceSpecificTreeFilter
    {
        /// <summary>
        /// Filters the tree below the given root. A node is shown if its name matches, if a node below it matches
        /// (so that the path to every match stays visible), or if a node above it matches (so that a matching level
        /// keeps everything below it). The levels down to every match and the matching levels themselves are opened.
        /// </summary>
        /// <param name="root">Global node of the tree.</param>
        /// <param name="searchTerm">Term typed by the user; empty or whitespace only leaves the tree unchanged.</param>
        /// <param name="displayName">Name shown for a node, which is what the term is matched against.</param>
        /// <returns>The nodes to show and to open.</returns>
        public static DeviceSpecificTreeFilterResult Apply(DeviceSpecificNode root, string? searchTerm, Func<DeviceSpecificNode, string> displayName)
        {
            string normalizedTerm = SettingsNavigationService.NormalizeForSearch(searchTerm ?? string.Empty);
            if (normalizedTerm.Length == 0)
            {
                return DeviceSpecificTreeFilterResult.Inactive;
            }

            HashSet<DeviceSpecificNode> visibleNodes = [];
            HashSet<DeviceSpecificNode> openedNodes = [];
            IEnumerable<DeviceSpecificNode> matches = root.SelfAndDescendants()
                .Where(node => SettingsNavigationService.NormalizeForSearch(displayName(node)).Contains(normalizedTerm));
            foreach (DeviceSpecificNode match in matches)
            {
                openedNodes.UnionWith(match.SelfAndAncestors());
                visibleNodes.UnionWith(match.SelfAndAncestors());
                visibleNodes.UnionWith(match.SelfAndDescendants());
            }
            return new DeviceSpecificTreeFilterResult(true, visibleNodes, openedNodes);
        }
    }
}
