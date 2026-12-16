using FWO.Ui.Pages.Settings;
using NUnit.Framework;

namespace FWO.Test;

/// <summary>
/// Covers filtering the device specific settings tree by node name: the path to every match is shown and opened,
/// a matching level keeps everything below it, and an empty term leaves the tree unchanged.
/// </summary>
[TestFixture]
internal sealed class DeviceSpecificTreeFilterTest
{
    private static readonly string[] kPathToGatewayA = ["Global", "Check Point R8x", "cp-mgr", "cp-gw-a"];
    private static readonly string[] kFortinetBranch = ["Global", "FortiADOM 5ff", "forti-adom", "fgt-1"];
    private static readonly string[] kCheckPointBranch = ["Global", "Check Point R8x", "cp-mgr", "cp-gw-a", "cp-gw-b"];

    private DeviceSpecificNode root = null!;

    [SetUp]
    public void SetUp()
    {
        root = DeviceSpecificSettingsData.BuildHierarchy(DeviceSpecificSettingsDataTest.SampleManagements(), []);
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public void Apply_WithoutTerm_LeavesTheTreeUnchanged(string? term)
    {
        DeviceSpecificTreeFilterResult filter = DeviceSpecificTreeFilter.Apply(root, term, NodeName);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(filter.IsActive, Is.False);
            Assert.That(filter.HasMatches, Is.True);
            Assert.That(root.SelfAndDescendants().All(filter.IsVisible), Is.True);
            Assert.That(root.SelfAndDescendants().Any(filter.OpensNode), Is.False);
        }
    }

    [Test]
    public void Apply_GatewayMatch_ShowsAndOpensThePathToIt()
    {
        DeviceSpecificTreeFilterResult filter = DeviceSpecificTreeFilter.Apply(root, "gw-a", NodeName);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(filter.HasMatches, Is.True);
            Assert.That(VisibleNames(filter), Is.EquivalentTo(kPathToGatewayA));
            Assert.That(root.SelfAndDescendants().Where(filter.OpensNode).Select(NodeName),
                Is.EquivalentTo(kPathToGatewayA));
        }
    }

    [Test]
    public void Apply_MatchingLevel_KeepsEverythingBelowIt()
    {
        DeviceSpecificTreeFilterResult filter = DeviceSpecificTreeFilter.Apply(root, "FortiADOM", NodeName);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(VisibleNames(filter), Is.EquivalentTo(kFortinetBranch));
            Assert.That(filter.OpensNode(Node("forti-adom")), Is.False, "levels below a match keep their own expand state");
        }
    }

    [Test]
    public void Apply_SeveralMatches_ShowsAllOfThem()
    {
        DeviceSpecificTreeFilterResult filter = DeviceSpecificTreeFilter.Apply(root, "-1", NodeName);
        DeviceSpecificTreeFilterResult both = DeviceSpecificTreeFilter.Apply(root, "gw-", NodeName);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(VisibleNames(filter), Is.EquivalentTo(kFortinetBranch));
            Assert.That(VisibleNames(both), Is.EquivalentTo(kCheckPointBranch));
        }
    }

    [TestCase("ZURICH")]
    [TestCase("zürich")]
    [TestCase("  zurich  ")]
    public void Apply_MatchesCaseAndDiacriticInsensitively(string term)
    {
        string Renamed(DeviceSpecificNode node) => node.Name == "fgt-1" ? "Zürich-FW" : NodeName(node);

        DeviceSpecificTreeFilterResult filter = DeviceSpecificTreeFilter.Apply(root, term, Renamed);

        Assert.That(filter.IsVisible(Node("fgt-1")), Is.True);
        Assert.That(filter.IsVisible(Node("cp-mgr")), Is.False);
    }

    [Test]
    public void Apply_MatchesTheDisplayedName()
    {
        string Localized(DeviceSpecificNode node) => node.Parent == null ? "Weltweit" : node.Name;

        DeviceSpecificTreeFilterResult filter = DeviceSpecificTreeFilter.Apply(root, "welt", Localized);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(root.SelfAndDescendants().All(filter.IsVisible), Is.True);
            Assert.That(root.SelfAndDescendants().Single(filter.OpensNode), Is.SameAs(root));
        }
    }

    [Test]
    public void Apply_WithoutMatch_ShowsNothing()
    {
        DeviceSpecificTreeFilterResult filter = DeviceSpecificTreeFilter.Apply(root, "no-such-device", NodeName);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(filter.IsActive, Is.True);
            Assert.That(filter.HasMatches, Is.False);
            Assert.That(root.SelfAndDescendants().Any(filter.IsVisible), Is.False);
            Assert.That(root.SelfAndDescendants().Any(filter.OpensNode), Is.False);
        }
    }

    private static string NodeName(DeviceSpecificNode node) => node.Parent == null ? "Global" : node.Name;

    private List<string> VisibleNames(DeviceSpecificTreeFilterResult filter) =>
        [.. root.SelfAndDescendants().Where(filter.IsVisible).Select(NodeName)];

    private DeviceSpecificNode Node(string name) => root.SelfAndDescendants().Single(node => node.Name == name);
}
