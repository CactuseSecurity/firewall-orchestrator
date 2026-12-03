namespace FWO.Ui.Services.Theme
{
    /// <summary>
    /// A colour pair of the theme below its minimum contrast.
    /// </summary>
    /// <param name="Slot">The colour the admin changed and has to adjust.</param>
    /// <param name="PairTextKey">Text key naming what is hard to read.</param>
    /// <param name="Ratio">The WCAG 2.x contrast ratio of the pair.</param>
    /// <param name="Minimum">The minimum ratio of the pair.</param>
    /// <param name="IsSevere">True below 3:1, and for headings below their minimum.</param>
    /// <param name="NeedsDarker">True when a darker colour raises the contrast, false when a lighter one does.</param>
    public sealed record UiThemeContrastFinding(UiThemeColorSlot Slot, string PairTextKey, double Ratio, double Minimum, bool IsSevere, bool NeedsDarker);

    /// <summary>
    /// Checks the readability of a theme selection with the WCAG 2.x contrast ratio. It reports, it never blocks.
    /// </summary>
    public static class UiThemeContrastCheck
    {
        /// <summary>Minimum contrast of normal text.</summary>
        public const double kTextMinimum = 4.5;

        /// <summary>Minimum contrast of large or bold text, and the limit below which a finding is severe.</summary>
        public const double kLargeTextMinimum = 3.0;

        private const string kWarningTextCandidate = "#1f2933";

        /// <summary>
        /// One checked pair: the colour the admin chose and the colour it is read against.
        /// </summary>
        private sealed record ContrastPair(UiThemeColorSlot Slot, string TextKey, double Minimum,
            Func<UiThemeSelection, UiThemePreset, (string Chosen, string Counter)> Colors);

        private static readonly List<ContrastPair> kPairs =
        [
            new(UiThemeColorSlot.Brand, "ui_theme_pair_buttons", kTextMinimum,
                (selection, preset) => (selection.Brand, UiThemeColor.ReadableOn(selection.Brand, preset.DarkTextCandidate))),
            new(UiThemeColorSlot.Brand, "ui_theme_pair_links", kTextMinimum,
                (selection, preset) => (selection.Brand, preset.BaseValues["fwo-surface"])),
            new(UiThemeColorSlot.Nav, "ui_theme_pair_nav", kTextMinimum,
                (selection, preset) => (selection.Nav, UiThemeColor.ReadableOn(selection.Nav, preset.DarkTextCandidate))),
            new(UiThemeColorSlot.Heading, "ui_theme_pair_heading", kLargeTextMinimum,
                (selection, preset) => (selection.Heading, selection.PageBg)),
            new(UiThemeColorSlot.PageBg, "ui_theme_pair_text", kTextMinimum,
                (selection, preset) => (selection.PageBg, preset.BaseValues["fwo-text"])),
            new(UiThemeColorSlot.TableHead, "ui_theme_pair_table_head", kTextMinimum,
                (selection, preset) => (selection.TableHead, UiThemeColor.ReadableOn(selection.TableHead, preset.TableHeadDarkCandidate)))
        ];

        private static readonly List<string> kFilledStates = ["fwo-success", "fwo-danger", "fwo-info", "fwo-dark"];

        /// <summary>
        /// Returns the pairs of the (sanitized) selection below their minimum contrast; empty when all are readable.
        /// </summary>
        public static List<UiThemeContrastFinding> Check(UiThemeSelection selection)
        {
            UiThemeSelection valid = selection.Sanitized();
            UiThemePreset preset = UiThemePreset.Get(valid.PresetKey);
            List<UiThemeContrastFinding> findings = [];
            foreach (ContrastPair pair in kPairs)
            {
                (string chosen, string counter) = pair.Colors(valid, preset);
                double ratio = UiThemeColor.ContrastRatio(chosen, counter);
                if (ratio < pair.Minimum)
                {
                    bool needsDarker = UiThemeColor.RelativeLuminance(chosen) < UiThemeColor.RelativeLuminance(counter);
                    findings.Add(new UiThemeContrastFinding(pair.Slot, pair.TextKey, ratio, pair.Minimum,
                        ratio < kLargeTextMinimum || pair.Minimum == kLargeTextMinimum, needsDarker));
                }
            }
            return findings;
        }

        /// <summary>
        /// Checks the fixed state colours of a preset: the text on each filled state button, the warning text and
        /// the dark tone against the page. Returns a description of every failing pair; used to test the presets.
        /// </summary>
        public static List<string> CheckStatusColors(UiThemePreset preset)
        {
            List<string> failures = [];
            foreach (string state in kFilledStates)
            {
                string color = preset.BaseValues[state];
                AddIfBelow(failures, state, color, UiThemeColor.ReadableOn(color, preset.DarkTextCandidate), kTextMinimum);
            }
            string warning = preset.BaseValues["fwo-warning"];
            AddIfBelow(failures, "fwo-warning", warning, UiThemeColor.ReadableOn(warning, kWarningTextCandidate), kTextMinimum);
            AddIfBelow(failures, "fwo-dark/fwo-page-bg", preset.BaseValues["fwo-dark"], preset.BaseValues["fwo-page-bg"], kLargeTextMinimum);
            return failures;
        }

        private static void AddIfBelow(List<string> failures, string name, string colorA, string colorB, double minimum)
        {
            double ratio = UiThemeColor.ContrastRatio(colorA, colorB);
            if (ratio < minimum)
            {
                failures.Add($"{name}: {ratio:0.00}");
            }
        }
    }
}
