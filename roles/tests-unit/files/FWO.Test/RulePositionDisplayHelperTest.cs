using System.Text.RegularExpressions;
using FWO.Basics;
using FWO.Config.Api;
using FWO.Config.Api.Data;
using FWO.Data.RulePositioning;
using FWO.Data.DeviceSpecificSettings;
using FWO.Data.RulePositioning.CheckPoint;
using FWO.Data.Workflow;
using FWO.Ui.Services;
using NUnit.Framework;

namespace FWO.Test;

[TestFixture]
public class RulePositionDisplayHelperTest
{
    [Test]
    public void FormatForTask_ShowsTheStoredPosition()
    {
        WfImplTask task = new()
        {
            RulePosition = new CheckPointRulePosition("layer-1", CheckPointPositionAnchorKind.Bottom, null,
                ProvisioningPositioningAlgorithm.DefaultEndOfRulebase),
            RulePositioningStatus = RulePositioningTaskStatus.kStored
        };

        Assert.That(RulePositionDisplayHelper.FormatForTask(task, new StatusUserConfig()), Is.EqualTo("At end of layer layer-1"));
    }

    [TestCase(null, null, 0, "")]
    [TestCase(RulePositioningTaskStatus.kStored, null, 1, "")]
    [TestCase(RulePositioningTaskStatus.kPending, null, 1, "Being calculated")]
    [TestCase(RulePositioningTaskStatus.kFailed, "ConfigurationInvalid", 1, "Could not be calculated: invalid configuration")]
    [TestCase(RulePositioningTaskStatus.kFailed, "NoSuccessfulImport", 1, "Could not be calculated: NoSuccessfulImport")]
    [TestCase(RulePositioningTaskStatus.kFailed, null, 1, "Could not be calculated: unknown")]
    [TestCase(RulePositioningTaskStatus.kFailed, " ", 1, "Could not be calculated: unknown")]
    [TestCase(RulePositioningTaskStatus.kTimedOut, null, 0, "Not calculated in time, retried automatically")]
    [TestCase(RulePositioningTaskStatus.kTimedOut, null, 2, "Not calculated in time (2 attempt(s)), retried automatically")]
    [TestCase(RulePositioningTaskStatus.kTimedOut, null, RulePositioningTaskStatus.kMaxAttempts,
        "Not calculated after 5 attempts, not retried any more")]
    public void FormatForTask_ShowsTheStatusWithoutPosition(string? status, string? failure, int attempts, string expected)
    {
        WfImplTask task = new() { RulePositioningStatus = status, RulePositioningFailure = failure, RulePositioningAttempts = attempts };

        Assert.That(RulePositionDisplayHelper.FormatForTask(task, new StatusUserConfig()), Is.EqualTo(expected));
    }

    [Test]
    public void FormatForTask_ReturnsMarkupInTheFailureAsPlainTextForRazorEncoding()
    {
        const string payload = "<img src=x onerror=\"alert('x')\">";
        WfImplTask task = new() { RulePositioningStatus = RulePositioningTaskStatus.kFailed, RulePositioningFailure = payload };

        Assert.That(RulePositionDisplayHelper.FormatForTask(task, new StatusUserConfig()),
            Is.EqualTo($"Could not be calculated: {payload}"));
    }

    [Test]
    public void FormatForTask_HasATextForEveryFailureCategory()
    {
        HashSet<string> textKeys = LoadTextKeys();

        foreach (RulePositioningFailureCategory category in Enum.GetValues<RulePositioningFailureCategory>())
        {
            Assert.That(textKeys, Does.Contain(RulePositionDisplayHelper.kFailureTextKeyPrefix + category), category.ToString());
        }
    }

    [TestCase(0, ConfigData.kDefaultRulePositioningTimeout)]
    [TestCase(-5, ConfigData.kDefaultRulePositioningTimeout)]
    [TestCase(90, 90)]
    [TestCase(ConfigData.kMaximumRulePositioningTimeout + 1, ConfigData.kMaximumRulePositioningTimeout)]
    public void GetRulePositioningTimeLimit_UsesDefaultAndMaximum(int configured, int expectedSeconds)
    {
        ConfigData configData = new() { RulePositioningTimeout = configured };

        Assert.That(configData.GetRulePositioningTimeLimit(), Is.EqualTo(TimeSpan.FromSeconds(expectedSeconds)));
    }

    /// <summary>Reads the keys of the English texts from the text definition of the database.</summary>
    private static HashSet<string> LoadTextKeys()
    {
        string textFile = LocateRepositoryFile("roles", "database", "files", "sql", "idempotent", "fworch-texts.sql");
        Regex englishText = new(@"^INSERT INTO txt VALUES \('([^']+)',\s*'English'", RegexOptions.Multiline, TimeSpan.FromSeconds(5));
        return [.. englishText.Matches(File.ReadAllText(textFile)).Select(match => match.Groups[1].Value)];
    }

    /// <summary>Finds a file of the repository above the test output directory.</summary>
    private static string LocateRepositoryFile(params string[] parts)
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory != null)
        {
            FileInfo candidate = new(Path.Combine(directory.FullName, Path.Combine(parts)));
            if (candidate.Exists)
            {
                return candidate.FullName;
            }
            directory = directory.Parent;
        }
        Assert.Ignore("The repository sources are not reachable in this environment.");
        return string.Empty;
    }

    private sealed class StatusUserConfig : UserConfig
    {
        public override string GetText(string key)
        {
            return key switch
            {
                "rule_position_at_end_of_layer" => "At end of layer {0}",
                "rule_positioning_pending" => "Being calculated",
                "rule_positioning_failed" => "Could not be calculated: {0}",
                "rule_positioning_timed_out" => "Not calculated in time ({0} attempt(s)), retried automatically",
                "rule_positioning_given_up" => "Not calculated after {0} attempts, not retried any more",
                "rule_positioning_timed_out_not_started" => "Not calculated in time, retried automatically",
                "rule_positioning_failure_ConfigurationInvalid" => "invalid configuration",
                "unknown" => "unknown",
                _ => GlobalConst.kUndefinedText
            };
        }
    }
}
