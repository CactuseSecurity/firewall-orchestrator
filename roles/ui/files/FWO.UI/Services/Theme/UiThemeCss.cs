using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Text;

namespace FWO.Ui.Services.Theme
{
    /// <summary>
    /// Writes the style block of a theme selection: one :root rule overriding the base values of fwo-theme.css.
    /// Every value comes from a preset or has passed the #rrggbb check, so no configuration text reaches the CSS.
    /// </summary>
    public static class UiThemeCss
    {
        private const string kBlack = "#000000";
        private const double kLinkHoverShare = 0.75;
        private const double kBrandOnNavStep = 0.05;
        private const int kBrandOnNavSteps = 20;
        private const string kSoftColorsOn = "1";
        private const string kSoftColorsOff = "0";
        private const string kDarkScheme = "dark";
        private const string kLightScheme = "light";

        // Bootstrap's switch knob and select arrow are images with a baked-in colour; these are its dark-mode ones
        private const string kDarkSwitchKnob = "url(\"data:image/svg+xml,%3csvg xmlns='http://www.w3.org/2000/svg' viewBox='-4 -4 8 8'%3e%3ccircle r='3' fill='rgba%28255, 255, 255, 0.25%29'/%3e%3c/svg%3e\")";
        private const string kDarkSelectArrow = "url(\"data:image/svg+xml,%3csvg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 16 16'%3e%3cpath fill='none' stroke='%23dee2e6' stroke-linecap='round' stroke-linejoin='round' stroke-width='2' d='m2 5 6 6 6-6'/%3e%3c/svg%3e\")";

        /// <summary>State colours filled behind their own text; warning picks its dark text separately.</summary>
        internal static readonly ImmutableArray<string> kFilledStates = ["fwo-success", "fwo-danger", "fwo-info", "fwo-dark"];

        private static readonly FrozenDictionary<string, string> kStateTriplets = new Dictionary<string, string>
        {
            ["bs-light-rgb"] = "fwo-light",
            ["bs-success-rgb"] = "fwo-success",
            ["bs-warning-rgb"] = "fwo-warning",
            ["bs-danger-rgb"] = "fwo-danger",
            ["bs-info-rgb"] = "fwo-info",
            ["bs-dark-rgb"] = "fwo-dark",
            ["fwo-table-head-rgb"] = "fwo-table-head-bg",
            ["fwo-surface-rgb"] = "fwo-surface",
            ["bs-body-color-rgb"] = "fwo-text",
            ["bs-emphasis-color-rgb"] = "fwo-text"
        }.ToFrozenDictionary();

        /// <summary>
        /// Returns ":root{...}" with the base values, the readable text colours and the RGB triplets of the
        /// sanitized selection, the switch of the eye-friendly status colours (always written, so a preview can turn
        /// a saved mode off again), plus color-scheme: dark for a dark theme.
        /// </summary>
        public static string Build(UiThemeSelection selection)
        {
            UiThemeSelection valid = selection.Sanitized();
            UiThemePreset preset = UiThemePreset.Get(valid.PresetKey);
            Dictionary<string, string> values = new(preset.BaseValues);
            foreach (UiThemeColorSlot slot in Enum.GetValues<UiThemeColorSlot>())
            {
                values[UiThemePreset.CssVariable(slot)] = valid.Get(slot);
            }

            StringBuilder css = new(":root{");
            foreach ((string name, string value) in values)
            {
                Append(css, name, value);
            }
            AppendTextColors(css, values, preset);
            AppendTriplets(css, values);
            Append(css, "fwo-soft-colors", valid.SoftColors ? kSoftColorsOn : kSoftColorsOff);
            if (preset.IsDark)
            {
                Append(css, "fwo-form-switch-bg", kDarkSwitchKnob);
                Append(css, "fwo-form-select-bg-img", kDarkSelectArrow);
                css.Append("color-scheme:dark;");
            }
            return css.Append('}').ToString();
        }

        private static void AppendTextColors(StringBuilder css, Dictionary<string, string> values, UiThemePreset preset)
        {
            Append(css, "fwo-brand-fg", UiThemeColor.ReadableOn(values["fwo-brand"], preset.DarkTextCandidate));
            string navText = UiThemeColor.ReadableOn(values["fwo-nav"], preset.DarkTextCandidate);
            Append(css, "fwo-nav-fg", navText);
            // native scrollbars on the navigation colour (help sidebars) match its tone, not the page's
            Append(css, "fwo-nav-scheme", navText == UiThemeColor.kWhite ? kDarkScheme : kLightScheme);
            string brandOnNav = BrandOnNav(values["fwo-brand"], values["fwo-nav"], navText, preset.DarkTextCandidate);
            Append(css, "fwo-brand-on-nav", brandOnNav);
            Append(css, "fwo-brand-on-nav-fg", UiThemeColor.ReadableOn(brandOnNav, preset.DarkTextCandidate));
            Append(css, "fwo-table-head-fg", UiThemeColor.ReadableOn(values["fwo-table-head-bg"], preset.TableHeadDarkCandidate));
            foreach (string state in kFilledStates)
            {
                Append(css, $"{state}-fg", UiThemeColor.ReadableOn(values[state], preset.DarkTextCandidate));
            }
            Append(css, "fwo-warning-fg", UiThemeColor.ReadableOn(values["fwo-warning"], UiThemePreset.kLightText));
        }

        /// <summary>
        /// Returns the fill of primary buttons and checked boxes on the navigation colour: the brand colour, mixed
        /// step by step towards the navigation text colour until it stands out from the navigation (3:1) and its
        /// own text is readable (4.5:1).
        /// </summary>
        private static string BrandOnNav(string brand, string nav, string navText, string darkTextCandidate)
        {
            for (int step = 0; step <= kBrandOnNavSteps; step++)
            {
                string fill = UiThemeColor.Mix(brand, navText, 1 - step * kBrandOnNavStep);
                if (UiThemeColor.ContrastRatio(fill, nav) >= UiThemeContrastCheck.kLargeTextMinimum
                    && UiThemeColor.ContrastRatio(fill, UiThemeColor.ReadableOn(fill, darkTextCandidate)) >= UiThemeContrastCheck.kTextMinimum)
                {
                    return fill;
                }
            }
            return navText;
        }

        private static void AppendTriplets(StringBuilder css, Dictionary<string, string> values)
        {
            string brand = values["fwo-brand"];
            Append(css, "bs-primary-rgb", UiThemeColor.ToRgbTriplet(brand));
            Append(css, "bs-link-color-rgb", UiThemeColor.ToRgbTriplet(brand));
            Append(css, "bs-link-hover-color-rgb", UiThemeColor.ToRgbTriplet(UiThemeColor.Mix(brand, kBlack, kLinkHoverShare)));
            foreach ((string triplet, string baseValue) in kStateTriplets)
            {
                Append(css, triplet, UiThemeColor.ToRgbTriplet(values[baseValue]));
            }
        }

        private static void Append(StringBuilder css, string name, string value)
        {
            css.Append("--").Append(name).Append(':').Append(value).Append(';');
        }
    }
}
