using System.Globalization;
using System.Text.RegularExpressions;

namespace FWO.Ui.Services.Theme
{
    /// <summary>
    /// Colour arithmetic for the UI themes on #rrggbb values: validation, WCAG 2.x relative luminance and
    /// contrast ratio, the readable text colour on a background, mixing and Bootstrap's RGB triplets.
    /// </summary>
    public static partial class UiThemeColor
    {
        /// <summary>White text, preferred when it reads as well as the dark candidate.</summary>
        public const string kWhite = "#ffffff";

        private const int kRegexTimeoutMilliseconds = 1000;
        private const double kMaxChannel = 255.0;
        private const double kLinearThreshold = 0.04045;
        private const double kLinearDivisor = 12.92;
        private const double kGammaOffset = 0.055;
        private const double kGammaDivisor = 1.055;
        private const double kGamma = 2.4;
        private const double kRedWeight = 0.2126;
        private const double kGreenWeight = 0.7152;
        private const double kBlueWeight = 0.0722;
        private const double kFlare = 0.05;
        private const int kHexBase = 16;

        /// <summary>
        /// True for exactly "#" followed by six hex digits; anything else may never reach a style block.
        /// </summary>
        public static bool IsValidHex(string? value)
        {
            return value is not null && HexRegex().IsMatch(value);
        }

        /// <summary>
        /// Relative luminance of a colour according to WCAG 2.x, between 0 (black) and 1 (white).
        /// </summary>
        public static double RelativeLuminance(string hex)
        {
            (int red, int green, int blue) = Parse(hex);
            return kRedWeight * Linearize(red) + kGreenWeight * Linearize(green) + kBlueWeight * Linearize(blue);
        }

        /// <summary>
        /// WCAG 2.x contrast ratio of two colours, between 1 and 21; the order of the arguments does not matter.
        /// </summary>
        public static double ContrastRatio(string colorA, string colorB)
        {
            double luminanceA = RelativeLuminance(colorA);
            double luminanceB = RelativeLuminance(colorB);
            return (Math.Max(luminanceA, luminanceB) + kFlare) / (Math.Min(luminanceA, luminanceB) + kFlare);
        }

        /// <summary>
        /// Returns white or the dark candidate, whichever contrasts more with the background; white on a tie.
        /// </summary>
        public static string ReadableOn(string background, string darkCandidate)
        {
            return ContrastRatio(kWhite, background) >= ContrastRatio(darkCandidate, background) ? kWhite : darkCandidate;
        }

        /// <summary>
        /// Mixes two colours channel by channel in sRGB; shareOfA is the weight of the first colour (0 to 1).
        /// </summary>
        public static string Mix(string colorA, string colorB, double shareOfA)
        {
            (int redA, int greenA, int blueA) = Parse(colorA);
            (int redB, int greenB, int blueB) = Parse(colorB);
            return $"#{MixChannel(redA, redB, shareOfA):x2}{MixChannel(greenA, greenB, shareOfA):x2}{MixChannel(blueA, blueB, shareOfA):x2}";
        }

        /// <summary>
        /// Writes the colour as the decimal triplet Bootstrap's *-rgb variables expect, e.g. "5, 75, 140".
        /// </summary>
        public static string ToRgbTriplet(string hex)
        {
            (int red, int green, int blue) = Parse(hex);
            return string.Create(CultureInfo.InvariantCulture, $"{red}, {green}, {blue}");
        }

        private static (int Red, int Green, int Blue) Parse(string hex)
        {
            if (!IsValidHex(hex))
            {
                throw new ArgumentException($"Not a #rrggbb colour: {hex}", nameof(hex));
            }
            return (Convert.ToInt32(hex.Substring(1, 2), kHexBase),
                Convert.ToInt32(hex.Substring(3, 2), kHexBase),
                Convert.ToInt32(hex.Substring(5, 2), kHexBase));
        }

        private static double Linearize(int channel)
        {
            double value = channel / kMaxChannel;
            return value <= kLinearThreshold ? value / kLinearDivisor : Math.Pow((value + kGammaOffset) / kGammaDivisor, kGamma);
        }

        private static int MixChannel(int channelA, int channelB, double shareOfA)
        {
            return (int)Math.Round(channelA * shareOfA + channelB * (1 - shareOfA), MidpointRounding.AwayFromZero);
        }

        [GeneratedRegex(@"\A#[0-9a-fA-F]{6}\z", RegexOptions.None, kRegexTimeoutMilliseconds)]
        private static partial Regex HexRegex();
    }
}
