using NUnit.Framework;
using System.Text.RegularExpressions;

namespace FWO.Test
{
    /// <summary>
    /// Checks that the UI takes its colours from the central theme stylesheet: the theme is loaded right after
    /// Bootstrap, every button variant in use is mapped onto theme values, and no stylesheet or Razor file sets
    /// colours, gradients or static inline styles of its own.
    /// </summary>
    [TestFixture]
    public partial class UiThemeConformanceTest
    {
        private const string kThemeFile = "wwwroot/css/fwo-theme.css";
        private const string kSiteFile = "wwwroot/css/site.css";
        private const string kBeoLogoFile = "Shared/BeoLogo.razor.css";
        private const string kBeoColourPrefix = "--fwo-beo-";
        private const string kThemeFileName = "fwo-theme.css";
        private const string kBootstrapFileName = "bootstrap.min.css";
        private const string kUiOutOfReach = "The UI sources are not deployed next to the tests.";
        private const string kThemeValueReference = "var(--fwo-";
        private const int kRegexTimeoutMilliseconds = 1000;

        private static readonly Lazy<DirectoryInfo?> kUiRoot = new(() => LocateSourceDirectory("ui", "FWO.UI"));
        private static readonly Lazy<DirectoryInfo?> kLibRoot = new(() => LocateSourceDirectory("lib", null));

        private static readonly List<string> kExcludedDirectories =
        [
            "wwwroot/css/bootstrap/",
            "wwwroot/css/bootstrap-icons/",
            "bin/",
            "obj/"
        ];

        private static readonly List<string> kColorProperties =
        [
            "color",
            "background",
            "background-color",
            "border",
            "border-color",
            "border-top",
            "border-bottom",
            "border-left",
            "border-right",
            "outline",
            "fill",
            "stroke"
        ];

        /// <summary>
        /// Stylesheets that draw a pattern (not a colour fill) with a gradient; the resize grip of the dialogs
        /// is drawn as diagonal stripes.
        /// </summary>
        private static readonly List<string> kGradientPatternFiles =
        [
            "Shared/PopUp.razor.css"
        ];

        /// <summary>
        /// The theme must be the stylesheet loaded directly after Bootstrap, so it overrides Bootstrap and
        /// everything after it can use the theme values.
        /// </summary>
        [TestCase("Pages/_Host.cshtml")]
        [TestCase("Pages/Help/HelpLayout.cshtml")]
        public void ThemeStylesheetFollowsBootstrap(string layoutPath)
        {
            DirectoryInfo uiRoot = RequireUiRoot();
            List<string> stylesheets = ReadStylesheetLinks(File.ReadAllText(Path.Combine(uiRoot.FullName, layoutPath)));

            int bootstrapIndex = stylesheets.FindIndex(href => href.EndsWith(kBootstrapFileName, StringComparison.OrdinalIgnoreCase));

            Assert.That(bootstrapIndex, Is.GreaterThanOrEqualTo(0), $"{layoutPath} does not load Bootstrap.");
            Assert.That(stylesheets.ElementAtOrDefault(bootstrapIndex + 1), Does.EndWith(kThemeFileName),
                $"{layoutPath} must load {kThemeFileName} directly after {kBootstrapFileName}.");
        }

        /// <summary>
        /// Bootstrap bakes its colours into each button variant, so every variant the UI uses needs its own
        /// mapping onto the theme values.
        /// </summary>
        [Test]
        public void EveryButtonVariantIsRemappedInTheme()
        {
            DirectoryInfo uiRoot = RequireUiRoot();
            string theme = ReadTheme(uiRoot);
            SortedSet<string> variants = CollectButtonVariants(uiRoot);

            List<string> unmapped = variants.Where(variant => !IsRemapped(theme, variant)).ToList();

            Assert.That(unmapped, Is.Empty, $"Button variants without a theme mapping in {kThemeFile}.");
        }

        /// <summary>
        /// Colours belong to the theme: no stylesheet and no Razor style may set a colour literal.
        /// </summary>
        [Test]
        public void NoColorLiteralsOutsideTheme()
        {
            List<string> offenders = FindFiles(RequireUiRoot(), HasColorLiteral);

            Assert.That(offenders, Is.Empty, "Files setting colour literals outside the theme.");
        }

        /// <summary>
        /// Static inline styles bypass the theme; styles that only carry runtime values stay allowed.
        /// </summary>
        [Test]
        public void NoStaticInlineStyles()
        {
            List<string> offenders = FindFiles(RequireUiRoot(), HasStaticInlineStyle);

            Assert.That(offenders, Is.Empty, "Razor files with static inline styles.");
        }

        /// <summary>
        /// A literal style added through the render tree builder counts as static; an interpolated one carries a
        /// runtime value and stays allowed.
        /// </summary>
        [TestCase("builder.AddAttribute(7, \"style\", \"min-width: 7rem;\");", true)]
        [TestCase("builder.AddAttribute( 7 ,\"style\",\"min-width: 7rem;\");", true)]
        [TestCase("builder.AddAttribute(7, \"style\", $\"width: {width}px;\");", false)]
        [TestCase("builder.AddAttribute(7, \"class\", \"task-member-badge\");", false)]
        public void StaticStyleBuilderAttributeIsDetected(string code, bool expected)
        {
            Assert.That(StaticStyleBuilderAttributeRegex().IsMatch(code), Is.EqualTo(expected));
        }

        /// <summary>
        /// The refreshed look is flat; gradients are gone from every stylesheet.
        /// </summary>
        [Test]
        public void NoGradientsInUiStylesheets()
        {
            List<string> offenders = FindFiles(RequireUiRoot(), HasGradient)
                .Where(file => !kGradientPatternFiles.Contains(file)).ToList();

            Assert.That(offenders, Is.Empty, "Stylesheets still using gradients.");
        }

        /// <summary>
        /// Red means delete or another destructive step; saving and adding keep their own colours.
        /// </summary>
        [Test]
        public void SaveAndAddButtonsAreNotRed()
        {
            List<string> offenders = FindFiles(RequireUiRoot(), HasRedSaveOrAddButton);

            Assert.That(offenders, Is.Empty, "Razor files with a red save or add button.");
        }

        /// <summary>
        /// Bootstrap paints .bg-secondary from --bs-secondary-rgb with !important; the panels using it follow the
        /// table head tone of the active theme.
        /// </summary>
        [Test]
        public void SecondaryBackgroundUtilityFollowsTheTableHead()
        {
            Assert.That(ThemeSets(RequireUiRoot(), ".bg-secondary", "--bs-secondary-rgb", "var(--fwo-table-head-rgb)"), Is.True,
                ".bg-secondary must remap --bs-secondary-rgb to the table head tone.");
        }

        /// <summary>
        /// The navigation takes its colour from the theme (--fwo-nav), no longer from an inline colour scheme.
        /// </summary>
        [Test]
        public void NavigationMenuHasNoInlineColour()
        {
            string navigation = File.ReadAllText(Path.Combine(RequireUiRoot().FullName, "Shared/NavigationMenu.razor"));

            Assert.That(navigation, Does.Not.Contain("--bg-color"));
        }

        /// <summary>
        /// Sidebar link lists nest navbar-dark inside the navigation colour; Bootstrap's fixed white link colours would
        /// be unreadable on a light navigation colour, so they follow its readable text colour.
        /// </summary>
        [TestCase(".bg-blue .navbar-dark", "--bs-navbar-color")]
        [TestCase(".bg-blue .navbar-dark", "--bs-navbar-hover-color")]
        [TestCase(".bg-blue .navbar-dark", "--bs-navbar-active-color")]
        [TestCase(".sidebar-help .navbar-dark", "--bs-navbar-color")]
        [TestCase(".sidebar-help .navbar-dark", "--bs-navbar-hover-color")]
        [TestCase(".sidebar-help .navbar-dark", "--bs-navbar-active-color")]
        public void SidebarLinksFollowTheNavigationText(string selector, string property)
        {
            Assert.That(ThemeSets(RequireUiRoot(), selector, property, "var(--fwo-nav-fg)", kSiteFile), Is.True,
                $"{selector} must set {property} from --fwo-nav-fg.");
        }

        /// <summary>
        /// The help sidebar's scrollbars follow the tone of the navigation colour instead of a fixed dark scheme.
        /// </summary>
        [Test]
        public void HelpSidebarScrollbarsFollowTheNavigation()
        {
            Assert.That(ThemeSets(RequireUiRoot(), ".sidebar-help", "color-scheme", "var(--fwo-nav-scheme)", kSiteFile), Is.True);
        }

        /// <summary>
        /// Filled buttons take their text colour from the readable colour computed for their fill, never from the
        /// surface, which is dark in a dark theme.
        /// </summary>
        [TestCase(".btn-primary", "var(--fwo-brand-fg)")]
        [TestCase(".btn-success", "var(--fwo-success-fg)")]
        [TestCase(".btn-danger", "var(--fwo-danger-fg)")]
        [TestCase(".btn-info", "var(--fwo-info-fg)")]
        [TestCase(".btn-dark", "var(--fwo-dark-fg)")]
        public void FilledButtonsUseTheirReadableText(string selector, string expected)
        {
            Assert.That(ThemeSets(RequireUiRoot(), selector, "--fwo-btn-fg", expected), Is.True);
        }

        /// <summary>
        /// Inputs, cards, dropdowns and popovers fill with --bs-body-bg; only the page itself is tinted.
        /// </summary>
        [Test]
        public void InputsAndCardsKeepTheSurfaceColour()
        {
            DirectoryInfo uiRoot = RequireUiRoot();

            Assert.That(ThemeSets(uiRoot, ":root", "--bs-body-bg", "var(--fwo-surface)"), Is.True);
            Assert.That(ThemeSets(uiRoot, "body", "background-color", "var(--fwo-page-bg)"), Is.True);
        }

        /// <summary>
        /// Stripes and hover are painted over the cell background; opaque tones would hide highlighted cells.
        /// </summary>
        [TestCase("--bs-table-striped-bg")]
        [TestCase("--bs-table-hover-bg")]
        public void TableStateTonesAreTranslucent(string property)
        {
            Assert.That(ThemeSets(RequireUiRoot(), ".table", property, "transparent"), Is.True,
                $"{property} must mix in transparent.");
        }

        /// <summary>
        /// Bootstrap bakes its own blue into these states; they have to follow the brand colour.
        /// </summary>
        [TestCase(".form-check-input:checked")]
        [TestCase(".form-control:focus")]
        [TestCase(".form-select:focus")]
        [TestCase(".dropdown-menu")]
        [TestCase(".pagination")]
        [TestCase(".nav-pills")]
        [TestCase(".list-group")]
        [TestCase(".progress")]
        public void BrandStatesUseTheTheme(string selector)
        {
            Assert.That(ThemeSets(RequireUiRoot(), selector, null, kThemeValueReference), Is.True,
                $"{selector} needs a theme rule using {kThemeValueReference}.");
        }

        /// <summary>
        /// Collapse headers use btn-secondary as a panel bar, not as a cancel button, and keep a tinted bar.
        /// </summary>
        [Test]
        public void CollapseHeadersKeepTheirPanelColour()
        {
            DirectoryInfo uiRoot = RequireUiRoot();

            Assert.That(File.ReadAllText(Path.Combine(uiRoot.FullName, "Shared/Collapse.razor")), Does.Contain("fwo-collapse"));
            Assert.That(ThemeSets(uiRoot, ".fwo-collapse .btn-secondary", "--bs-btn-bg", "var(--fwo-table-head-bg)"), Is.True);
        }

        /// <summary>
        /// Primary buttons on the brand-blue sidebars would vanish in their own colour; they use a lighter tone there.
        /// </summary>
        [TestCase(".bg-blue .btn-primary", "--fwo-btn-base", "var(--fwo-brand-on-nav)")]
        [TestCase(".bg-blue .btn-primary", "--fwo-btn-fg", "var(--fwo-brand-on-nav-fg)")]
        [TestCase(".bg-blue .form-check-input:checked", "background-color", "var(--fwo-brand-on-nav)")]
        public void BrandControlsStandOutOnTheSidebars(string selector, string property, string expected)
        {
            Assert.That(ThemeSets(RequireUiRoot(), selector, property, expected), Is.True);
        }

        /// <summary>
        /// Bootstrap states and images that bake in light-mode colours are mapped onto theme values, so a dark
        /// theme and a light brand or navigation colour stay readable.
        /// </summary>
        [TestCase(".bg-secondary", "color", "var(--fwo-table-head-fg)")]
        [TestCase(".bg-white", "--bs-white-rgb", "var(--fwo-surface-rgb)")]
        [TestCase(":root", "--bs-dark-bg-subtle", "var(--fwo-")]
        [TestCase(":root", "--bs-secondary-bg-subtle", "var(--fwo-")]
        [TestCase(":root", "--bs-light-bg-subtle", "var(--fwo-")]
        [TestCase(":root", "--bs-body-color-rgb", "31, 41, 51")]
        [TestCase(".dropdown-menu", "--bs-dropdown-link-active-color", "var(--fwo-brand-fg)")]
        [TestCase(".pagination", "--bs-pagination-active-color", "var(--fwo-brand-fg)")]
        [TestCase(".list-group", "--bs-list-group-active-color", "var(--fwo-brand-fg)")]
        [TestCase(".nav-pills", "--bs-nav-pills-link-active-color", "var(--fwo-brand-fg)")]
        [TestCase(".form-switch .form-check-input", "--bs-form-switch-bg", "var(--fwo-form-switch-bg)")]
        [TestCase(".form-select", "--bs-form-select-bg-img", "var(--fwo-form-select-bg-img)")]
        [TestCase(".bg-blue.navbar-dark", "--bs-navbar-toggler-border-color", "var(--fwo-nav-fg)")]
        [TestCase(".bg-blue.navbar-dark .navbar-toggler-icon", "background-color", "var(--fwo-nav-fg)")]
        [TestCase(".table img[src*=BlazorTable]", "background-color", "var(--bs-primary)")]
        [TestCase(".table th img[src*=BlazorTable]:not(.popover img)", "background-color", "var(--fwo-table-head-fg)")]
        [TestCase(".table img[src*=BlazorTable]", "forced-color-adjust", "none")]
        [TestCase(".table img[src*=BlazorTable]", "background-color", "CanvasText")]
        [TestCase(".table th img[src*=BlazorTable]:not(.popover img)", "background-color", "CanvasText")]
        public void BakedInStatesFollowTheTheme(string selector, string property, string expected)
        {
            Assert.That(ThemeSets(RequireUiRoot(), selector, property, expected), Is.True,
                $"{selector} needs {property} from {expected}.");
        }

        /// <summary>
        /// Browsers print no background colours by default, so the painted table icons are limited to the screen and
        /// print keeps the original images.
        /// </summary>
        [Test]
        public void TableIconsArePaintedOnScreenOnly()
        {
            string theme = StripComments(ReadTheme(RequireUiRoot(), kThemeFile));

            Assert.That(theme, Does.Match(@"@media screen\s*\{\s*\.table img\[src\*=BlazorTable\]\s*\{[^}]*\bmask:"));
        }

        /// <summary>
        /// The logo of BeO, the AI assistant, keeps the colours of the bird in every preset: each of them is a base value
        /// of the theme. Its ring follows the text around it, on the navigation the navigation text, so the black bird
        /// stays visible on dark surfaces.
        /// </summary>
        [Test]
        public void BeoLogoColoursAreThemeValues()
        {
            DirectoryInfo uiRoot = RequireUiRoot();
            List<string> beoColours = [.. ThemeVariableRegex().Matches(ReadTheme(uiRoot, kBeoLogoFile))
                .Select(match => match.Groups[1].Value)
                .Where(variable => variable.StartsWith(kBeoColourPrefix, StringComparison.Ordinal))
                .Distinct()];
            List<string> unset = [.. beoColours.Where(variable => !ThemeSets(uiRoot, ":root", variable, "#"))];

            Assert.Multiple(() =>
            {
                Assert.That(beoColours, Is.Not.Empty);
                Assert.That(unset, Is.Empty, $"Colours of {kBeoLogoFile} that {kThemeFile} does not set.");
                Assert.That(ThemeSets(uiRoot, ".beo-outline", "stroke", "var(--fwo-text)", kBeoLogoFile), Is.True);
                Assert.That(ThemeSets(uiRoot, ".beo-logo-on-nav .beo-outline", "stroke", "var(--fwo-nav-fg)", kBeoLogoFile), Is.True);
            });
        }

        /// <summary>
        /// The eye-friendly mode tints the status variants of buttons, status backgrounds and marked rows; the shares
        /// follow the switch --fwo-soft-colors that the active theme writes.
        /// </summary>
        [TestCase(".btn-success", "--fwo-btn-fill", "var(--fwo-fill-share)")]
        [TestCase(".btn-warning", "--fwo-btn-text", "var(--fwo-strong-share)")]
        [TestCase(".btn-danger", "--fwo-btn-border", "var(--fwo-fill-border-share)")]
        [TestCase(".btn-info", "--fwo-btn-hover-fill", "var(--fwo-fill-hover-share)")]
        [TestCase(".btn-outline-danger", "--fwo-btn-hover-fill", "var(--fwo-fill-hover-share)")]
        [TestCase(".bg-success:not(.progress-bar)", "--bs-bg-opacity", "var(--fwo-fill-opacity)")]
        [TestCase(".bg-warning:not(.progress-bar)", "color", "var(--fwo-strong-share)")]
        [TestCase(".table-warning", "--bs-table-bg", "var(--fwo-row-bg)")]
        [TestCase(".table-danger", "--bs-table-color", "var(--fwo-row-fg)")]
        [TestCase(":root", "--fwo-fill-share", "var(--fwo-soft-colors)")]
        public void StatusColoursFollowTheEyeFriendlyMode(string selector, string property, string expected)
        {
            Assert.That(ThemeSets(RequireUiRoot(), selector, property, expected), Is.True,
                $"{selector} needs {property} from {expected}.");
        }

        /// <summary>
        /// Save (primary) and dark buttons keep their fill in the eye-friendly mode, so save stays the strongest button.
        /// </summary>
        [TestCase(".btn-primary")]
        [TestCase(".btn-dark")]
        public void PrimaryAndDarkButtonsStayFilled(string selector)
        {
            Assert.That(ThemeSets(RequireUiRoot(), selector, "--fwo-btn-fill", ""), Is.False);
        }

        /// <summary>
        /// text-bg-* sets a fixed text colour with !important; status badges use bg-*, whose text follows the theme.
        /// </summary>
        [Test]
        public void StatusBadgesDoNotUseFixedTextBackgroundUtilities()
        {
            List<string> offenders = EnumerateSources(RequireUiRoot(), "*.razor").Concat(EnumerateSources(RequireUiRoot(), "*.cs"))
                .Where(file => FixedStatusTextBackgroundRegex().IsMatch(File.ReadAllText(file.FullName)))
                .Select(file => ToRelativePath(RequireUiRoot(), file))
                .ToList();

            Assert.That(offenders, Is.Empty, "Files using text-bg-success, -warning, -danger, -info or a composed text-bg-*.");
        }

        /// <summary>
        /// text-white and text-dark are fixed colours; text on the navigation uses text-on-nav, other text the
        /// body colour, so a light navigation or a dark theme keeps it readable.
        /// </summary>
        [Test]
        public void NoFixedWhiteOrDarkTextUtility()
        {
            List<string> offenders = FindFiles(RequireUiRoot(), (root, path) => IsMarkup(path)
                && FixedTextUtilityRegex().IsMatch(File.ReadAllText(Path.Combine(root.FullName, path))));

            Assert.That(offenders, Is.Empty, "Razor files using text-white or text-dark.");
        }

        /// <summary>
        /// An exception for a file that no longer draws a gradient would hide a later regression in that file.
        /// </summary>
        [Test]
        public void GradientPatternListOnlyNamesFilesWithGradients()
        {
            DirectoryInfo uiRoot = RequireUiRoot();

            Assert.That(kGradientPatternFiles.Where(file => !HasGradient(uiRoot, file)), Is.Empty,
                "Files without a gradient still listed in kGradientPatternFiles.");
        }

        /// <summary>Returns the hrefs of all stylesheet links in document order.</summary>
        private static List<string> ReadStylesheetLinks(string layout)
        {
            return LinkTagRegex().Matches(layout)
                .Where(link => StylesheetRelRegex().IsMatch(link.Value))
                .Select(link => HrefRegex().Match(link.Value).Groups[1].Value)
                .ToList();
        }

        /// <summary>Collects the Bootstrap button variants used by the UI and the libraries rendering into it.</summary>
        private static SortedSet<string> CollectButtonVariants(DirectoryInfo uiRoot)
        {
            List<DirectoryInfo> roots = [uiRoot];
            if (kLibRoot.Value is not null)
            {
                roots.Add(kLibRoot.Value);
            }
            SortedSet<string> variants = [];
            foreach (DirectoryInfo root in roots)
            {
                foreach (FileInfo file in EnumerateSources(root, "*.razor").Concat(EnumerateSources(root, "*.cs")))
                {
                    foreach (Match match in ButtonVariantRegex().Matches(File.ReadAllText(file.FullName)))
                    {
                        variants.Add(match.Groups[1].Value);
                    }
                }
            }
            return variants;
        }

        /// <summary>True when a theme rule for the variant sets the button colour from a theme value.</summary>
        private static bool IsRemapped(string theme, string variant)
        {
            Regex selector = new($@"\.btn-{Regex.Escape(variant)}(?![\w-])", RegexOptions.None, TimeSpan.FromMilliseconds(kRegexTimeoutMilliseconds));
            return CssRuleRegex().Matches(StripComments(theme)).Any(rule =>
                selector.IsMatch(rule.Groups[1].Value)
                && DeclarationRegex().Matches(rule.Groups[2].Value).Any(declaration =>
                    declaration.Groups[1].Value is "--bs-btn-bg" or "--bs-btn-color"
                    && declaration.Groups[2].Value.Contains(kThemeValueReference)));
        }

        /// <summary>
        /// True when a theme rule whose selector list contains the selector sets the property (any property when
        /// null) to a value containing the expected text; reads the theme file unless another stylesheet is given.
        /// </summary>
        private static bool ThemeSets(DirectoryInfo uiRoot, string selector, string? property, string expectedValuePart,
            string stylesheet = kThemeFile)
        {
            return CssRuleRegex().Matches(StripComments(ReadTheme(uiRoot, stylesheet))).Any(rule =>
                rule.Groups[1].Value.Split(',').Any(part => part.Trim() == selector)
                && DeclarationRegex().Matches(rule.Groups[2].Value).Any(declaration =>
                    (property is null || declaration.Groups[1].Value == property)
                    && declaration.Groups[2].Value.Contains(expectedValuePart)));
        }

        /// <summary>True when the file sets a colour literal in a declaration.</summary>
        private static bool HasColorLiteral(DirectoryInfo uiRoot, string relativePath)
        {
            return ReadDeclarations(uiRoot, relativePath).Any(declaration =>
                HexColorRegex().IsMatch(declaration.Value)
                || ColorFunctionRegex().IsMatch(declaration.Value)
                || (kColorProperties.Contains(declaration.Property) && NamedColorRegex().IsMatch(declaration.Value)));
        }

        /// <summary>True when the file uses a gradient in a declaration.</summary>
        private static bool HasGradient(DirectoryInfo uiRoot, string relativePath)
        {
            return ReadDeclarations(uiRoot, relativePath)
                .Any(declaration => declaration.Value.Contains("gradient(", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// True when a Razor file has a style attribute without any runtime value, written in markup or added as a
        /// literal through the render tree builder.
        /// </summary>
        private static bool HasStaticInlineStyle(DirectoryInfo uiRoot, string relativePath)
        {
            if (!IsMarkup(relativePath))
            {
                return false;
            }
            string content = File.ReadAllText(Path.Combine(uiRoot.FullName, relativePath));
            return StaticStyleAttributeRegex().IsMatch(content) || StaticStyleBuilderAttributeRegex().IsMatch(content);
        }

        /// <summary>True for Razor components and Razor pages (.razor, .cshtml).</summary>
        private static bool IsMarkup(string relativePath)
        {
            return relativePath.EndsWith(".razor", StringComparison.Ordinal) || relativePath.EndsWith(".cshtml", StringComparison.Ordinal);
        }

        /// <summary>True when a Razor file has a btn-danger button labelled save or add.</summary>
        private static bool HasRedSaveOrAddButton(DirectoryInfo uiRoot, string relativePath)
        {
            return IsMarkup(relativePath)
                && DangerButtonRegex().Matches(File.ReadAllText(Path.Combine(uiRoot.FullName, relativePath)))
                    .Any(button => SaveOrAddLabelRegex().IsMatch(button.Groups[1].Value));
        }

        /// <summary>
        /// Reads the CSS declarations of a file: whole stylesheets, and in Razor files only style attributes
        /// and style blocks, so ordinary text such as issue numbers is never mistaken for a colour.
        /// </summary>
        private static List<(string Property, string Value)> ReadDeclarations(DirectoryInfo uiRoot, string relativePath)
        {
            string content = File.ReadAllText(Path.Combine(uiRoot.FullName, relativePath));
            IEnumerable<string> cssParts = relativePath.EndsWith(".css", StringComparison.Ordinal)
                ? Enumerable.Repeat(content, 1)
                : StyleAttributeRegex().Matches(content).Select(match => match.Groups[1].Value)
                    .Concat(StyleBlockRegex().Matches(content).Select(match => match.Groups[1].Value));
            return cssParts
                .SelectMany(part => DeclarationRegex().Matches(StripComments(part)))
                .Select(match => (match.Groups[1].Value.ToLowerInvariant(), match.Groups[2].Value))
                .ToList();
        }

        /// <summary>Lists the UI's stylesheets and Razor files (theme and vendored files excluded) matching the check.</summary>
        private static List<string> FindFiles(DirectoryInfo uiRoot, Func<DirectoryInfo, string, bool> check)
        {
            return EnumerateSources(uiRoot, "*.css").Concat(EnumerateSources(uiRoot, "*.razor")).Concat(EnumerateSources(uiRoot, "*.cshtml"))
                .Select(file => ToRelativePath(uiRoot, file))
                .Where(path => path != kThemeFile && check(uiRoot, path))
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>Enumerates source files below the root, skipping build output and vendored stylesheets.</summary>
        private static IEnumerable<FileInfo> EnumerateSources(DirectoryInfo root, string pattern)
        {
            return root.EnumerateFiles(pattern, SearchOption.AllDirectories)
                .Where(file => !kExcludedDirectories.Any(excluded => ToRelativePath(root, file).StartsWith(excluded, StringComparison.Ordinal)));
        }

        private static string ToRelativePath(DirectoryInfo root, FileInfo file)
        {
            return Path.GetRelativePath(root.FullName, file.FullName).Replace(Path.DirectorySeparatorChar, '/');
        }

        private static string StripComments(string css)
        {
            return CssCommentRegex().Replace(css, "");
        }

        private static string ReadTheme(DirectoryInfo uiRoot, string stylesheet = kThemeFile)
        {
            FileInfo theme = new(Path.Combine(uiRoot.FullName, stylesheet));
            Assert.That(theme.Exists, Is.True, $"{stylesheet} is missing.");
            return File.ReadAllText(theme.FullName);
        }

        /// <summary>Returns the UI project directory or skips the test where the sources are not deployed.</summary>
        private static DirectoryInfo RequireUiRoot()
        {
            if (kUiRoot.Value is null)
            {
                Assert.Ignore(kUiOutOfReach);
            }
            return kUiRoot.Value!;
        }

        /// <summary>
        /// Walks from the test assembly up to the root and returns the first matching source directory under
        /// roles/&lt;role&gt;/files.
        /// </summary>
        private static DirectoryInfo? LocateSourceDirectory(string role, string? project)
        {
            DirectoryInfo? directory = new(AppContext.BaseDirectory);
            while (directory is not null)
            {
                string files = Path.Combine(directory.FullName, "roles", role, "files");
                DirectoryInfo candidate = new(project is null ? files : Path.Combine(files, project));
                if (candidate.Exists)
                {
                    return candidate;
                }
                directory = directory.Parent;
            }
            return null;
        }

        [GeneratedRegex(@"\btext-(white|dark)\b", RegexOptions.None, kRegexTimeoutMilliseconds)]
        private static partial Regex FixedTextUtilityRegex();

        // a class composed at runtime (text-bg-@(...), text-bg-{...}) can resolve to a status colour as well
        [GeneratedRegex(@"\btext-bg-((success|warning|danger|info)\b(?!-)|[@{])", RegexOptions.None, kRegexTimeoutMilliseconds)]
        private static partial Regex FixedStatusTextBackgroundRegex();

        [GeneratedRegex(@"<link\b[^>]*>", RegexOptions.IgnoreCase, kRegexTimeoutMilliseconds)]
        private static partial Regex LinkTagRegex();

        [GeneratedRegex(@"href\s*=\s*""([^""]+)""", RegexOptions.IgnoreCase, kRegexTimeoutMilliseconds)]
        private static partial Regex HrefRegex();

        [GeneratedRegex(@"rel\s*=\s*""stylesheet""", RegexOptions.IgnoreCase, kRegexTimeoutMilliseconds)]
        private static partial Regex StylesheetRelRegex();

        [GeneratedRegex(@"\bbtn-(primary|secondary|success|warning|danger|info|dark|light|outline-[a-z]+)\b", RegexOptions.None, kRegexTimeoutMilliseconds)]
        private static partial Regex ButtonVariantRegex();

        [GeneratedRegex(@"([^{}]+)\{([^{}]*)\}", RegexOptions.None, kRegexTimeoutMilliseconds)]
        private static partial Regex CssRuleRegex();

        [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline, kRegexTimeoutMilliseconds)]
        private static partial Regex CssCommentRegex();

        [GeneratedRegex(@"([a-zA-Z-]+)\s*:\s*([^;{}]+)(?=[;}]|$)", RegexOptions.None, kRegexTimeoutMilliseconds)]
        private static partial Regex DeclarationRegex();

        [GeneratedRegex(@"#[0-9a-fA-F]{3,8}\b", RegexOptions.None, kRegexTimeoutMilliseconds)]
        private static partial Regex HexColorRegex();

        [GeneratedRegex(@"\b(rgba?|hsla?)\((?!\s*var\()", RegexOptions.IgnoreCase, kRegexTimeoutMilliseconds)]
        private static partial Regex ColorFunctionRegex();

        [GeneratedRegex(@"\b(red|green|blue|yellow|orange|black|white|gray|grey)\b", RegexOptions.IgnoreCase, kRegexTimeoutMilliseconds)]
        private static partial Regex NamedColorRegex();

        [GeneratedRegex(@"var\((--fwo-[a-z0-9-]+)\)", RegexOptions.None, kRegexTimeoutMilliseconds)]
        private static partial Regex ThemeVariableRegex();

        [GeneratedRegex(@"\bstyle=""([^""]*)""", RegexOptions.None, kRegexTimeoutMilliseconds)]
        private static partial Regex StyleAttributeRegex();

        [GeneratedRegex(@"\bstyle=""[^""@]*""", RegexOptions.None, kRegexTimeoutMilliseconds)]
        private static partial Regex StaticStyleAttributeRegex();

        [GeneratedRegex(@"\bAddAttribute\(\s*\d+\s*,\s*""style""\s*,\s*""", RegexOptions.None, kRegexTimeoutMilliseconds)]
        private static partial Regex StaticStyleBuilderAttributeRegex();

        [GeneratedRegex(@"<style[^>]*>(.*?)</style>", RegexOptions.Singleline | RegexOptions.IgnoreCase, kRegexTimeoutMilliseconds)]
        private static partial Regex StyleBlockRegex();

        [GeneratedRegex(@"<button\b[^>]*\bbtn-danger\b[^>]*>(.*?)</button>", RegexOptions.Singleline, kRegexTimeoutMilliseconds)]
        private static partial Regex DangerButtonRegex();

        [GeneratedRegex(@"""(save|add)""", RegexOptions.None, kRegexTimeoutMilliseconds)]
        private static partial Regex SaveOrAddLabelRegex();
    }
}
