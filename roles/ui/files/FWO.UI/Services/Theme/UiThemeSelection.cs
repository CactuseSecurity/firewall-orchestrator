using FWO.Config.Api.Data;

namespace FWO.Ui.Services.Theme
{
    /// <summary>
    /// The active theme: a preset, the five colours an admin can change and whether the status colours are shown in the
    /// eye-friendly (tinted) mode, as stored in the global configuration.
    /// </summary>
    public sealed record UiThemeSelection(string PresetKey, string Brand, string Nav, string Heading, string PageBg, string TableHead,
        bool SoftColors = false)
    {
        /// <summary>
        /// Returns the selection with the unchanged colours of the given preset (the default for an unknown key) and
        /// filled status colours.
        /// </summary>
        public static UiThemeSelection FromPreset(string? presetKey)
        {
            UiThemePreset preset = UiThemePreset.Get(presetKey);
            return new UiThemeSelection(preset.Key,
                PresetValue(preset, UiThemeColorSlot.Brand),
                PresetValue(preset, UiThemeColorSlot.Nav),
                PresetValue(preset, UiThemeColorSlot.Heading),
                PresetValue(preset, UiThemeColorSlot.PageBg),
                PresetValue(preset, UiThemeColorSlot.TableHead));
        }

        /// <summary>
        /// Reads the selection from the configuration, with unknown or invalid stored values replaced.
        /// </summary>
        public static UiThemeSelection FromConfig(ConfigData config)
        {
            return new UiThemeSelection(config.UiTheme, config.UiThemeBrand, config.UiThemeNav, config.UiThemeHeading,
                config.UiThemePageBg, config.UiThemeTableHead, config.UiThemeSoftColors).Sanitized();
        }

        /// <summary>
        /// Returns a copy in which an unknown preset key becomes the default theme and every colour that is not
        /// #rrggbb becomes the preset's value, so that no free text can reach a style block.
        /// </summary>
        public UiThemeSelection Sanitized()
        {
            UiThemePreset preset = UiThemePreset.Get(PresetKey);
            return new UiThemeSelection(preset.Key,
                ValidOrPreset(preset, UiThemeColorSlot.Brand),
                ValidOrPreset(preset, UiThemeColorSlot.Nav),
                ValidOrPreset(preset, UiThemeColorSlot.Heading),
                ValidOrPreset(preset, UiThemeColorSlot.PageBg),
                ValidOrPreset(preset, UiThemeColorSlot.TableHead),
                SoftColors);
        }

        /// <summary>
        /// Returns the colour of a slot.
        /// </summary>
        public string Get(UiThemeColorSlot slot)
        {
            return slot switch
            {
                UiThemeColorSlot.Brand => Brand,
                UiThemeColorSlot.Nav => Nav,
                UiThemeColorSlot.Heading => Heading,
                UiThemeColorSlot.PageBg => PageBg,
                UiThemeColorSlot.TableHead => TableHead,
                _ => throw new ArgumentOutOfRangeException(nameof(slot))
            };
        }

        /// <summary>
        /// Returns a copy with the colour of one slot replaced.
        /// </summary>
        public UiThemeSelection With(UiThemeColorSlot slot, string value)
        {
            return slot switch
            {
                UiThemeColorSlot.Brand => this with { Brand = value },
                UiThemeColorSlot.Nav => this with { Nav = value },
                UiThemeColorSlot.Heading => this with { Heading = value },
                UiThemeColorSlot.PageBg => this with { PageBg = value },
                UiThemeColorSlot.TableHead => this with { TableHead = value },
                _ => throw new ArgumentOutOfRangeException(nameof(slot))
            };
        }

        /// <summary>
        /// True when any colour differs from the preset's value, ignoring case.
        /// </summary>
        public bool DiffersFromPreset()
        {
            UiThemePreset preset = UiThemePreset.Get(PresetKey);
            return Enum.GetValues<UiThemeColorSlot>()
                .Any(slot => !string.Equals(Get(slot), PresetValue(preset, slot), StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Writes the preset key, all five colours and the eye-friendly mode into the configuration.
        /// </summary>
        public void WriteTo(ConfigData config)
        {
            config.UiTheme = PresetKey;
            config.UiThemeBrand = Brand;
            config.UiThemeNav = Nav;
            config.UiThemeHeading = Heading;
            config.UiThemePageBg = PageBg;
            config.UiThemeTableHead = TableHead;
            config.UiThemeSoftColors = SoftColors;
        }

        private string ValidOrPreset(UiThemePreset preset, UiThemeColorSlot slot)
        {
            string value = Get(slot);
            return UiThemeColor.IsValidHex(value) ? value : PresetValue(preset, slot);
        }

        private static string PresetValue(UiThemePreset preset, UiThemeColorSlot slot)
        {
            return preset.BaseValues[UiThemePreset.CssVariable(slot)];
        }
    }
}
