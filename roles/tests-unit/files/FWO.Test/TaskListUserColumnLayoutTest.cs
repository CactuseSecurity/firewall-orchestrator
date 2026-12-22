using FWO.Data.Workflow;
using FWO.Ui.Services;
using NUnit.Framework;
using SoPro.FancyTable.Components;

namespace FWO.Test;

[TestFixture]
internal sealed class TaskListUserColumnLayoutTest
{
    private static readonly List<FancyColumnLayout> kFullLayout =
    [
        new("id"),
        new("zone", 120) { Hidden = true },
        new("reason", 200),
        new("device")
    ];

    // the view of the implementation tasks shows no zone and reason
    private static readonly List<FancyColumnLayout> kImplementationLayout =
    [
        new("id"),
        new("device", 90),
        new("action")
    ];

    private static readonly List<string> kMergedKeys = ["id", "zone", "reason", "device", "action"];
    private static readonly List<string> kFullKeys = ["id", "zone", "reason", "device"];
    private static readonly List<string> kIdOnly = ["id"];

    private static List<string> Keys(IEnumerable<FancyColumnLayout> layout) => [.. layout.Select(entry => entry.Key)];

    [TestCase("")]
    [TestCase("no json")]
    [TestCase("{\"approval\":null}")]
    public void Get_ReturnsNothingWithoutStoredLayout(string configValue)
    {
        Assert.That(TaskListUserColumnLayout.Get(configValue, WorkflowPhases.approval, TaskListTable.Access), Is.Empty);
    }

    [Test]
    public void Update_StoresOrderWidthsAndHiddenColumns()
    {
        string configValue = TaskListUserColumnLayout.Update("", WorkflowPhases.approval, TaskListTable.Access, kFullLayout);

        Assert.That(TaskListUserColumnLayout.Get(configValue, WorkflowPhases.approval, TaskListTable.Access), Is.EqualTo(kFullLayout));
    }

    [Test]
    public void Update_KeepsColumnsNotShownAfterTheirPredecessor()
    {
        string configValue = TaskListUserColumnLayout.Update("", WorkflowPhases.planning, TaskListTable.Access, kFullLayout);

        configValue = TaskListUserColumnLayout.Update(configValue, WorkflowPhases.planning, TaskListTable.Access, kImplementationLayout);

        IReadOnlyList<FancyColumnLayout> layout = TaskListUserColumnLayout.Get(configValue, WorkflowPhases.planning, TaskListTable.Access);
        Assert.Multiple(() =>
        {
            Assert.That(Keys(layout), Is.EqualTo(kMergedKeys));
            Assert.That(layout.Single(entry => entry.Key == "zone").Hidden, Is.True);
            Assert.That(layout.Single(entry => entry.Key == "device").Width, Is.EqualTo(90));
        });
    }

    [Test]
    public void Update_LeavesOtherPhasesAndTablesUnchanged()
    {
        string configValue = TaskListUserColumnLayout.Update("", WorkflowPhases.approval, TaskListTable.Access, kFullLayout);

        configValue = TaskListUserColumnLayout.Update(configValue, WorkflowPhases.review, TaskListTable.Access, kImplementationLayout);
        configValue = TaskListUserColumnLayout.Update(configValue, WorkflowPhases.approval, TaskListTable.Service, kImplementationLayout);

        Assert.Multiple(() =>
        {
            Assert.That(Keys(TaskListUserColumnLayout.Get(configValue, WorkflowPhases.approval, TaskListTable.Access)), Is.EqualTo(kFullKeys));
            Assert.That(TaskListUserColumnLayout.Get(configValue, WorkflowPhases.review, TaskListTable.Access), Is.EqualTo(kImplementationLayout));
            Assert.That(TaskListUserColumnLayout.Get(configValue, WorkflowPhases.approval, TaskListTable.Service), Is.EqualTo(kImplementationLayout));
            Assert.That(TaskListUserColumnLayout.Get(configValue, WorkflowPhases.planning, TaskListTable.Access), Is.Empty);
        });
    }

    [Test]
    public void Get_DropsEntriesWithoutKey()
    {
        const string kConfigValue = "{\"approval\":{\"Access\":[null,{\"Key\":null},{\"Key\":\"id\"}],\"Service\":null}}";

        Assert.Multiple(() =>
        {
            Assert.That(Keys(TaskListUserColumnLayout.Get(kConfigValue, WorkflowPhases.approval, TaskListTable.Access)), Is.EqualTo(kIdOnly));
            Assert.That(TaskListUserColumnLayout.Get(kConfigValue, WorkflowPhases.approval, TaskListTable.Service), Is.Empty);
        });
    }
}
