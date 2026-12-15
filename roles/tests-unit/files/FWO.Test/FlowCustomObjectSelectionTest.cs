using FWO.Data;
using FWO.Ui.Services;
using NUnit.Framework;

namespace FWO.Test
{
    [TestFixture]
    [Parallelizable]
    internal class FlowCustomObjectSelectionTest
    {
        private static FlowCustomObjectSelection<NetworkObject> CreateSelection(params NetworkObject[] candidates)
        {
            return new(new Management { Id = 1, Name = "mgm" }, [.. candidates], nwObject => nwObject.Id,
                nwObject => $"{nwObject.Id} {nwObject.Name}".ToLowerInvariant());
        }

        private static NetworkObject CreateObject(long id, string name) => new() { Id = id, Name = name };

        private static NetworkObject? FindByName(List<NetworkObject> candidates, string name) =>
            candidates.FirstOrDefault(candidate => candidate.Name == name);

        [Test]
        public void SelectForSkipCause_SelectsSourceObjectFirstAndLocksIt()
        {
            NetworkObject other = CreateObject(1, "other");
            NetworkObject source = CreateObject(2, "source");
            FlowCustomObjectSelection<NetworkObject> selection = CreateSelection(other, source);

            selection.SelectForSkipCause(2, candidates => FindByName(candidates, "other"));
            selection.Toggle(other);

            Assert.That(selection.Selected, Is.SameAs(source));
            Assert.That(selection.IsSource, Is.True);
            Assert.That(selection.IsSuggested, Is.False);
            Assert.That(selection.Candidates, Is.EqualTo(new[] { source, other }));
        }

        [Test]
        public void SelectForSkipCause_SuggestsObjectOfOtherManagement()
        {
            NetworkObject first = CreateObject(1, "first");
            NetworkObject suggestion = CreateObject(3, "same-name");
            FlowCustomObjectSelection<NetworkObject> selection = CreateSelection(first, suggestion);

            selection.SelectForSkipCause(2, candidates => FindByName(candidates, "same-name"));

            Assert.That(selection.Selected, Is.SameAs(suggestion));
            Assert.That(selection.IsSource, Is.False);
            Assert.That(selection.IsSuggested, Is.True);
            Assert.That(selection.Candidates[0], Is.SameAs(suggestion));
        }

        [Test]
        public void SelectForSkipCause_WithoutSourceOrSuggestionSelectsNothing()
        {
            NetworkObject first = CreateObject(1, "first");
            FlowCustomObjectSelection<NetworkObject> selection = CreateSelection(first);

            selection.SelectForSkipCause(2, _ => null);

            Assert.That(selection.Selected, Is.Null);
            Assert.That(selection.IsSource, Is.False);
            Assert.That(selection.IsSuggested, Is.False);
            Assert.That(selection.Candidates, Is.EqualTo(new[] { first }));
        }

        [Test]
        public void Toggle_SelectsClearsAndDropsSuggestion()
        {
            NetworkObject first = CreateObject(1, "first");
            NetworkObject second = CreateObject(2, "second");
            FlowCustomObjectSelection<NetworkObject> selection = CreateSelection(first, second);
            selection.SelectForSkipCause(9, candidates => FindByName(candidates, "first"));

            selection.Toggle(second);
            Assert.That(selection.Selected, Is.SameAs(second));
            Assert.That(selection.IsSuggested, Is.False);
            Assert.That(selection.IsSelected(CreateObject(2, "copy")), Is.True);
            Assert.That(selection.IsSelected(first), Is.False);

            selection.Toggle(second);
            Assert.That(selection.Selected, Is.Null);
        }

        [Test]
        public void RestrictCandidatesAndSearch_FilterCandidates()
        {
            NetworkObject web = CreateObject(1, "Web-Server");
            NetworkObject db = CreateObject(2, "db-server");
            NetworkObject old = CreateObject(3, "web-old");
            FlowCustomObjectSelection<NetworkObject> selection = CreateSelection(web, db, old);

            selection.RestrictCandidates(nwObject => nwObject.Id != 3);
            Assert.That(selection.GetFilteredCandidates(), Is.EqualTo(new[] { web, db }));

            selection.SearchText = "  WEB ";
            Assert.That(selection.GetFilteredCandidates(), Is.EqualTo(new[] { web }));
        }

        [Test]
        public void GetFilteredCandidates_WithoutSearchFunctionIgnoresSearchText()
        {
            NetworkObject first = CreateObject(1, "first");
            FlowCustomObjectSelection<NetworkObject> selection = new(new Management(), [first], nwObject => nwObject.Id)
            {
                SearchText = "nothing matches"
            };

            Assert.That(selection.GetFilteredCandidates(), Is.EqualTo(new[] { first }));
            Assert.That(selection.Management.Id, Is.EqualTo(0));
        }
    }
}
