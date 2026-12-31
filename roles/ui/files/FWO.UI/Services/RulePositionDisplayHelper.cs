using FWO.Basics;
using FWO.Config.Api;
using FWO.Data.RulePositioning;
using FWO.Data.RulePositioning.CheckPoint;
using FWO.Data.Workflow;

namespace FWO.Ui.Services;

/// <summary>Formats persisted rule positions for human-readable workflow displays.</summary>
public static class RulePositionDisplayHelper
{
    /// <summary>Prefix of the text keys of the failure categories, followed by the stored category name.</summary>
    internal const string kFailureTextKeyPrefix = "rule_positioning_failure_";

    /// <summary>
    /// Returns the localized rule position of an implementation task, or, while it has none, the state of its
    /// calculation: running, failed with its reason, or timed out and retried.
    /// </summary>
    public static string FormatForTask(WfImplTask implementationTask, UserConfig userConfig)
    {
        if (implementationTask.RulePosition != null)
        {
            return Format(implementationTask.RulePosition, userConfig);
        }
        return implementationTask.RulePositioningStatus switch
        {
            RulePositioningTaskStatus.kPending => userConfig.GetText("rule_positioning_pending"),
            RulePositioningTaskStatus.kFailed => string.Format(
                userConfig.GetText("rule_positioning_failed"),
                FormatFailure(implementationTask.RulePositioningFailure, userConfig)),
            RulePositioningTaskStatus.kTimedOut => FormatTimeout(implementationTask.RulePositioningAttempts, userConfig),
            _ => ""
        };
    }

    /// <summary>
    /// Returns the localized reason of a failed calculation. A stored reason without a text of its own is shown as it is.
    /// </summary>
    private static string FormatFailure(string? failure, UserConfig userConfig)
    {
        if (string.IsNullOrWhiteSpace(failure))
        {
            return userConfig.GetText("unknown");
        }
        string localizedFailure = userConfig.GetText(kFailureTextKeyPrefix + failure);
        return localizedFailure == GlobalConst.kUndefinedText ? failure : localizedFailure;
    }

    /// <summary>
    /// Describes a timed out calculation: retried, given up after the last attempt, or not yet started, because the time
    /// limit was used up by other implementation tasks of the same operation.
    /// </summary>
    private static string FormatTimeout(int attempts, UserConfig userConfig)
    {
        if (attempts <= 0)
        {
            return userConfig.GetText("rule_positioning_timed_out_not_started");
        }
        return string.Format(
            userConfig.GetText(attempts >= RulePositioningTaskStatus.kMaxAttempts
                ? "rule_positioning_given_up"
                : "rule_positioning_timed_out"),
            attempts);
    }

    /// <summary>Returns a localized description of a rule position or its JSON fallback.</summary>
    public static string Format(RulePosition? rulePosition, UserConfig userConfig)
    {
        if (rulePosition is not CheckPointRulePosition checkPointPosition)
        {
            return rulePosition == null
                ? ""
                : System.Text.Json.JsonSerializer.Serialize(rulePosition);
        }

        string layer = string.IsNullOrWhiteSpace(checkPointPosition.LayerUid)
            ? userConfig.GetText("unknown")
            : checkPointPosition.LayerUid;
        if (checkPointPosition.SectionUid != null)
        {
            return FormatSectionPosition(checkPointPosition, layer, userConfig);
        }
        return checkPointPosition.AnchorKind switch
        {
            CheckPointPositionAnchorKind.Above => string.Format(
                userConfig.GetText("rule_position_before_rule"),
                checkPointPosition.AnchorRuleUid ?? userConfig.GetText("unknown")),
            CheckPointPositionAnchorKind.Below => string.Format(
                userConfig.GetText("rule_position_behind_rule"),
                checkPointPosition.AnchorRuleUid ?? userConfig.GetText("unknown")),
            CheckPointPositionAnchorKind.Top => string.Format(
                userConfig.GetText("rule_position_at_start_of_layer"),
                layer),
            CheckPointPositionAnchorKind.Bottom => string.Format(
                userConfig.GetText("rule_position_at_end_of_layer"),
                layer),
            _ => System.Text.Json.JsonSerializer.Serialize(checkPointPosition)
        };
    }

    /// <summary>
    /// Describes a section-relative position by section name, falling back to the section UID
    /// when the name is blank.
    /// </summary>
    private static string FormatSectionPosition(CheckPointRulePosition checkPointPosition, string layer, UserConfig userConfig)
    {
        string section = string.IsNullOrWhiteSpace(checkPointPosition.SectionName)
            ? checkPointPosition.SectionUid ?? userConfig.GetText("unknown")
            : checkPointPosition.SectionName;
        return checkPointPosition.AnchorKind switch
        {
            CheckPointPositionAnchorKind.Top => string.Format(
                userConfig.GetText("rule_position_at_start_of_section"),
                section,
                layer),
            CheckPointPositionAnchorKind.Bottom => string.Format(
                userConfig.GetText("rule_position_at_end_of_section"),
                section,
                layer),
            _ => System.Text.Json.JsonSerializer.Serialize(checkPointPosition)
        };
    }
}
