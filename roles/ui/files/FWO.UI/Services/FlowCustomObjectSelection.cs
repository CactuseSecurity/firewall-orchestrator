using FWO.Data;
using FWO.Data.Flow;

namespace FWO.Ui.Services
{
    /// <summary>
    /// Selection of one management in the dialog that creates a custom flow object: the objects of the management that
    /// can be mapped to it, the selected one, and whether it was suggested or is the object the dialog was opened for.
    /// </summary>
    /// <typeparam name="T">Type of the management's objects (network object, service or time object).</typeparam>
    public class FlowCustomObjectSelection<T> where T : class
    {
        private readonly Func<T, long> getId;
        private readonly Func<T, string>? buildSearchText;

        /// <summary>
        /// Creates the selection of a management without a selected object.
        /// </summary>
        /// <param name="management">The management the candidates belong to.</param>
        /// <param name="candidates">The objects of the management that can be mapped.</param>
        /// <param name="getId">Returns the id of an object.</param>
        /// <param name="buildSearchText">Returns the lower-case text an object is searched in, or null without search.</param>
        public FlowCustomObjectSelection(Management management, List<T> candidates, Func<T, long> getId, Func<T, string>? buildSearchText = null)
        {
            Management = management;
            Candidates = candidates;
            this.getId = getId;
            this.buildSearchText = buildSearchText;
        }

        /// <summary>
        /// The management the candidates belong to.
        /// </summary>
        public Management Management { get; }

        /// <summary>
        /// The objects of the management that can be mapped, the selected one first after <see cref="SelectForSkipCause"/>.
        /// </summary>
        public List<T> Candidates { get; private set; }

        /// <summary>
        /// The selected object, or null.
        /// </summary>
        public T? Selected { get; private set; }

        /// <summary>
        /// True if the selected object was suggested by its name and not chosen by the user.
        /// </summary>
        public bool IsSuggested { get; private set; }

        /// <summary>
        /// True for the management of the object the dialog was opened for: that object stays selected.
        /// </summary>
        public bool IsSource { get; private set; }

        /// <summary>
        /// Text the candidates are filtered with.
        /// </summary>
        public string SearchText { get; set; } = "";

        /// <summary>
        /// Keeps only the candidates matching the given condition.
        /// </summary>
        /// <param name="keep">Condition a candidate has to meet.</param>
        public void RestrictCandidates(Func<T, bool> keep)
        {
            Candidates = [.. Candidates.Where(keep)];
        }

        /// <summary>
        /// Selects the object the dialog was opened for if it belongs to this management, and keeps it selected.
        /// Otherwise selects the suggested object, if there is one. The selected object is moved to the top of the
        /// candidates, so that a paged table shows it on its first page.
        /// </summary>
        /// <param name="sourceObjectId">Id of the object the dialog was opened for.</param>
        /// <param name="findSuggestion">Returns the suggested object among the candidates, or null.</param>
        public void SelectForSkipCause(long sourceObjectId, Func<List<T>, T?> findSuggestion)
        {
            T? sourceObject = Candidates.FirstOrDefault(candidate => getId(candidate) == sourceObjectId);
            IsSource = sourceObject != null;
            Selected = sourceObject ?? findSuggestion(Candidates);
            IsSuggested = !IsSource && Selected != null;
            Candidates = FlowSyncSkipCauseDisplay.WithSelectedFirst(Candidates, Selected);
        }

        /// <summary>
        /// Selects the object, or clears the selection if it is already selected. The object the dialog was opened
        /// for cannot be changed.
        /// </summary>
        /// <param name="candidate">The clicked object.</param>
        public void Toggle(T candidate)
        {
            if (IsSource)
            {
                return;
            }
            Selected = IsSelected(candidate) ? null : candidate;
            IsSuggested = false;
        }

        /// <summary>
        /// Returns true if the object is the selected one.
        /// </summary>
        /// <param name="candidate">The object to check.</param>
        public bool IsSelected(T candidate) => Selected != null && getId(Selected) == getId(candidate);

        /// <summary>
        /// Returns the candidates matching the search text, or all of them without a search text.
        /// </summary>
        public List<T> GetFilteredCandidates()
        {
            string searchText = SearchText.Trim().ToLowerInvariant();
            if (buildSearchText == null || searchText.Length == 0)
            {
                return Candidates;
            }
            return [.. Candidates.Where(candidate => buildSearchText(candidate).Contains(searchText, StringComparison.OrdinalIgnoreCase))];
        }
    }
}
