using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Text.RegularExpressions;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace KyChi.Services;

public enum Ps5HomeTab
{
    Unknown,
    Games,
    Media
}

public sealed record OcrDetectedLine(
    string Text,
    Rectangle BoundsInRoi,
    double NormalizedCenterY,
    byte RawPeakLuminance,
    int FocusBorderScore = 0);

public sealed record SwitcherPanelAnalysis(
    bool IsSwitcherOpen,
    IReadOnlyList<OcrDetectedLine> GameAndAppRows,
    int HighlightedRowIndex);

public sealed record SwitcherFlyoutAnalysis(
    bool IsFlyoutVisible,
    bool HasSafeLaunchOrResumeOption,
    bool IsSafeLaunchHighlighted,
    string? HighlightedOptionText,
    IReadOnlyList<OcrDetectedLine> Options);

public sealed record Ps5ChromeState(
    bool HasGamesMediaTabs,
    Ps5HomeTab ActiveHomeTab,
    bool HasTopRightClock,
    bool IsHomeTopRow,
    bool IsHomeCardScrolledDown,
    string? ScrolledDownCardTitle,
    bool IsControlCenterOpen,
    string ControlCenterDockLabel);

public sealed record Ps5GameLibraryState(
    bool IsLibraryOpen,
    bool IsInstalledTabVisible,
    bool IsSidebarSearchSelected,
    bool IsSidebarSortSelected,
    bool IsSearchBarCollapsedWithQuery,
    IReadOnlyList<OcrDetectedLine> VisibleLines);

public sealed record Ps5LibraryTitlePageState(
    bool IsTitlePageOpen,
    string? TitleText,
    bool HasPlayGameButton,
    bool IsPlayGameActivelySelected);

public sealed record Ps5OskKeyCoord(int Row, int Col, char KeyChar);

public sealed record Ps5OskState(
    bool IsOskOpen,
    Ps5OskKeyCoord? HighlightedKey);

/// <summary>
/// Captures chiaki-ng's 16:9 viewport, normalizes dynamic range so both SDR and HDR captures
/// remain crisp for Windows.Media.Ocr, classifies exact PS5 UI chrome states (Home Games vs Media tab,
/// Home Top-Right Search/Gear/Profile/Clock vs Scrolled-Down Card view, Control Center, Switcher,
/// Game Library, and On-Screen Keyboard), and measures raw luminance + PS5 focus-border scanlines.
/// </summary>
public sealed partial class Ps5ScreenAnalyzer
{
    private static readonly string[] SwitcherSectionHeaders =
    [
        "switcher",
        "active",
        "recent games",
        "recent media apps",
        "recent",
        "games",
        "media"
    ];

    private static readonly string[] ControlCenterDockKeywords =
    [
        "home",
        "switcher",
        "notifications",
        "game base",
        "music",
        "sound",
        "mic",
        "accessories",
        "profile",
        "power",
        "captures",
        "broadcast",
        "accessibility",
        "network"
    ];

    private static readonly string[] QwertyRows =
    [
        "1234567890@",
        "qwertyuiop#",
        "asdfghjkl\"/",
        "zxcvbnm-_?!"
    ];

    private static readonly string[] TrailingEditionNoise =
    [
        "ps4 & ps5",
        "ps4 and ps5",
        "ps5 & ps4",
        "standard edition",
        "digital deluxe edition",
        "deluxe edition",
        "ultimate edition",
        "gold edition",
        "complete edition",
        "game of the year edition",
        "cross-gen bundle"
    ];

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hWnd, out ChiakiMonitorService.Win32Rect lpRect);

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hWnd, ref Point lpPoint);

    private readonly OcrEngine? _ocrEngine;

    public bool IsAvailable => _ocrEngine is not null;

    public Ps5ScreenAnalyzer()
    {
        _ocrEngine = OcrEngine.TryCreateFromLanguage(new Language("en-US"))
            ?? OcrEngine.TryCreateFromLanguage(new Language("en"))
            ?? OcrEngine.TryCreateFromUserProfileLanguages();
    }

    public static Rectangle Compute16By9Viewport(Rectangle clientScreenBounds)
    {
        if (clientScreenBounds.Width <= 0 || clientScreenBounds.Height <= 0)
        {
            return clientScreenBounds;
        }

        const double targetAspect = 16.0 / 9.0;
        var currentAspect = (double)clientScreenBounds.Width / clientScreenBounds.Height;

        if (Math.Abs(currentAspect - targetAspect) < 0.015)
        {
            return clientScreenBounds;
        }

        if (currentAspect > targetAspect)
        {
            var activeWidth = (int)Math.Round(clientScreenBounds.Height * targetAspect);
            var offsetX = (clientScreenBounds.Width - activeWidth) / 2;
            return new Rectangle(clientScreenBounds.X + offsetX, clientScreenBounds.Y, activeWidth, clientScreenBounds.Height);
        }
        else
        {
            var activeHeight = (int)Math.Round(clientScreenBounds.Width / targetAspect);
            var offsetY = (clientScreenBounds.Height - activeHeight) / 2;
            return new Rectangle(clientScreenBounds.X, clientScreenBounds.Y + offsetY, clientScreenBounds.Width, activeHeight);
        }
    }

    public static Bitmap? CaptureChiakiViewport(IntPtr hwnd, out Rectangle screenViewport)
    {
        screenViewport = Rectangle.Empty;
        if (hwnd == IntPtr.Zero || !GetClientRect(hwnd, out var clientRect))
        {
            return null;
        }

        var width = clientRect.Right - clientRect.Left;
        var height = clientRect.Bottom - clientRect.Top;
        if (width < 320 || height < 200)
        {
            return null;
        }

        var topLeft = new Point(0, 0);
        if (!ClientToScreen(hwnd, ref topLeft))
        {
            return null;
        }

        var clientScreenRect = new Rectangle(topLeft.X, topLeft.Y, width, height);
        screenViewport = Compute16By9Viewport(clientScreenRect);

        try
        {
            var bmp = new Bitmap(screenViewport.Width, screenViewport.Height, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bmp);
            g.CopyFromScreen(screenViewport.Location, Point.Empty, screenViewport.Size, CopyPixelOperation.SourceCopy);
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    public static bool HasNonBlackVideoContent(Bitmap viewportFrame)
    {
        var rect = new Rectangle(0, 0, viewportFrame.Width, viewportFrame.Height);
        var data = viewportFrame.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var stride = data.Stride;
            var stepX = Math.Max(1, viewportFrame.Width / 24);
            var stepY = Math.Max(1, viewportFrame.Height / 16);
            var nonBlackSamples = 0;
            var totalSamples = 0;

            unsafe
            {
                var basePtr = (byte*)data.Scan0;
                for (var y = stepY; y < viewportFrame.Height - stepY; y += stepY)
                {
                    var row = basePtr + y * stride;
                    for (var x = stepX; x < viewportFrame.Width - stepX; x += stepX)
                    {
                        var px = row + x * 4;
                        var lum = (77 * px[2] + 150 * px[1] + 29 * px[0]) >> 8;
                        totalSamples++;
                        if (lum > 18)
                        {
                            nonBlackSamples++;
                        }
                    }
                }
            }

            return totalSamples > 0 && (double)nonBlackSamples / totalSamples >= 0.08;
        }
        finally
        {
            viewportFrame.UnlockBits(data);
        }
    }

    /// <summary>
    /// Classifies PS5 top-bar &amp; Control Center chrome state:
    /// - Home Top Row: Top-left "Games | Media" + Top-right Search/Gear/Profile/Clock ("1:23 AM").
    /// - Home Card Scrolled Down: Top-right clock/search hidden; top-left compact title + Trophies/Activities/Health-Ratings.
    /// - Control Center Open: Top-right clock visible without Home tabs, or Control Center dock label visible at bottom.
    /// </summary>
    public async Task<Ps5ChromeState> InspectHomeAndChromeStateAsync(Bitmap viewportFrame)
    {
        // 1. Tight Top-Left Tabs ROI ("Games   Media" sits strictly inside u:0.035..0.245, v:0.028..0.084).
        // On bright or PS1-themed backgrounds, the ACTIVE tab is 100% opaque white while the inactive tab is
        // ~50% translucent, so recognizing either tab (or comparing luminance when both are read) identifies the active tab!
        var topLeftTabsRoi = NormalizedToPixelRect(viewportFrame.Size, 0.035, 0.028, 0.245, 0.085);
        var tabWords = await RecognizeWordsWithLuminanceAsync(viewportFrame, topLeftTabsRoi).ConfigureAwait(false);

        var gamesWord = tabWords.FirstOrDefault(w => FuzzyTitleScore("Games", w.Text) >= 0.78);
        var mediaWord = tabWords.FirstOrDefault(w => FuzzyTitleScore("Media", w.Text) >= 0.78);
        var hasGamesMediaTabs = gamesWord is not null || mediaWord is not null;

        var activeTab = Ps5HomeTab.Unknown;
        if (gamesWord is not null && mediaWord is not null)
        {
            activeTab = gamesWord.RawPeakLuminance >= mediaWord.RawPeakLuminance
                ? Ps5HomeTab.Games
                : Ps5HomeTab.Media;
        }
        else if (gamesWord is not null)
        {
            activeTab = Ps5HomeTab.Games;
        }
        else if (mediaWord is not null)
        {
            activeTab = Ps5HomeTab.Media;
        }

        // 2. Top-Right Clock ROI ("1:23 AM" / "12:54 AM" / "23:45" sits strictly inside u:0.845..0.985, v:0.022..0.095,
        // isolated away from the Search, Settings Gear, and Profile Avatar icons at u:0.70..0.84).
        var topRightRoi = NormalizedToPixelRect(viewportFrame.Size, 0.845, 0.022, 0.985, 0.095);
        var topRightLines = await RecognizeRegionAsync(viewportFrame, topRightRoi).ConfigureAwait(false);
        var topRightText = string.Join(' ', topRightLines.Select(l => l.Text));
        var hasTopRightClock = ClockTimeRegex().IsMatch(topRightText);

        // 3. Control Center Dock Label ROI
        var dockLabel = await ReadControlCenterFocusedLabelAsync(viewportFrame).ConfigureAwait(false);
        var normDock = NormalizeGameTitle(dockLabel, stripEditions: false);
        var hasDockKeyword = !string.IsNullOrEmpty(normDock) &&
            ControlCenterDockKeywords.Any(kw => normDock.Contains(kw, StringComparison.Ordinal));

        var isControlCenterOpen = !hasGamesMediaTabs && (hasDockKeyword || hasTopRightClock);
        var isHomeTopRow = hasGamesMediaTabs && !hasDockKeyword;

        // 4. Scrolled-Down Card Sub-Page Check (when neither Home Top Row nor Control Center is visible)
        var isScrolledDown = false;
        string? scrolledTitle = null;

        if (!isHomeTopRow && !isControlCenterOpen)
        {
            var midSubPageRoi = NormalizedToPixelRect(viewportFrame.Size, 0.05, 0.18, 0.68, 0.48);
            var bottomTermsRoi = NormalizedToPixelRect(viewportFrame.Size, 0.68, 0.89, 0.99, 0.99);

            var midLines = await RecognizeRegionAsync(viewportFrame, midSubPageRoi).ConfigureAwait(false);
            var botLines = await RecognizeRegionAsync(viewportFrame, bottomTermsRoi).ConfigureAwait(false);
            var combined = string.Join(' ', midLines.Concat(botLines).Select(l => l.Text));

            if (combined.Contains("Trophies", StringComparison.OrdinalIgnoreCase) ||
                combined.Contains("Activities", StringComparison.OrdinalIgnoreCase) ||
                combined.Contains("Friends Who Play", StringComparison.OrdinalIgnoreCase) ||
                combined.Contains("Health", StringComparison.OrdinalIgnoreCase) ||
                combined.Contains("Ratings", StringComparison.OrdinalIgnoreCase) ||
                combined.Contains("Privacy", StringComparison.OrdinalIgnoreCase))
            {
                isScrolledDown = true;
                var scrolledTitleRoi = NormalizedToPixelRect(viewportFrame.Size, 0.06, 0.03, 0.52, 0.13);
                var scrolledWords = await RecognizeRegionAsync(viewportFrame, scrolledTitleRoi).ConfigureAwait(false);
                var rawTopLeft = string.Join(' ', scrolledWords.Select(w => w.Text)).Trim();
                rawTopLeft = LeadingPlatformBadgeRegex().Replace(rawTopLeft, "").Trim();
                if (!string.IsNullOrWhiteSpace(rawTopLeft))
                {
                    scrolledTitle = rawTopLeft;
                }
            }
        }

        return new Ps5ChromeState(
            HasGamesMediaTabs: hasGamesMediaTabs,
            ActiveHomeTab: activeTab,
            HasTopRightClock: hasTopRightClock,
            IsHomeTopRow: isHomeTopRow,
            IsHomeCardScrolledDown: isScrolledDown,
            ScrolledDownCardTitle: scrolledTitle,
            IsControlCenterOpen: isControlCenterOpen,
            ControlCenterDockLabel: dockLabel);
    }

    public async Task<SwitcherPanelAnalysis> AnalyzeSwitcherPanelAsync(Bitmap viewportFrame)
    {
        var roi = NormalizedToPixelRect(viewportFrame.Size, 0.165, 0.115, 0.530, 0.855);
        var lines = await RecognizeRegionAsync(viewportFrame, roi).ConfigureAwait(false);

        var hasSwitcherHeader = lines.Any(l =>
            l.NormalizedCenterY < 0.22 &&
            FuzzyTitleScore("Switcher", l.Text) >= 0.78);

        var hasSectionHeader = lines.Any(l =>
            FuzzyTitleScore("Recent games", l.Text) >= 0.78 ||
            FuzzyTitleScore("Recent media apps", l.Text) >= 0.75 ||
            (l.NormalizedCenterY < 0.28 && FuzzyTitleScore("Active", l.Text) >= 0.85));

        var isSwitcherOpen = hasSwitcherHeader || hasSectionHeader;

        var rows = lines
            .Where(l => !IsSwitcherStructuralHeader(l.Text))
            .OrderBy(l => l.NormalizedCenterY)
            .ToList();

        var highlightedIdx = DetermineHighlightedIndex(rows);

        return new SwitcherPanelAnalysis(
            IsSwitcherOpen: isSwitcherOpen,
            GameAndAppRows: rows,
            HighlightedRowIndex: highlightedIdx);
    }

    public async Task<SwitcherFlyoutAnalysis> AnalyzeSwitcherFlyoutAsync(Bitmap viewportFrame)
    {
        var roi = NormalizedToPixelRect(viewportFrame.Size, 0.515, 0.190, 0.720, 0.620);
        var lines = await RecognizeRegionAsync(viewportFrame, roi).ConfigureAwait(false);

        if (lines.Count == 0)
        {
            return new SwitcherFlyoutAnalysis(false, false, false, null, lines);
        }

        var ordered = lines.OrderBy(l => l.NormalizedCenterY).ToList();
        var isFlyout = ordered.Any(l =>
            ContainsActionKeyword(l.Text, "Resume") ||
            ContainsActionKeyword(l.Text, "Game Hub") ||
            ContainsActionKeyword(l.Text, "Close Game") ||
            ContainsActionKeyword(l.Text, "Play Game") ||
            ContainsActionKeyword(l.Text, "Launch"));

        if (!isFlyout)
        {
            return new SwitcherFlyoutAnalysis(false, false, false, null, ordered);
        }

        var highlightedIdx = DetermineHighlightedIndex(ordered);
        var highlightedText = highlightedIdx >= 0 && highlightedIdx < ordered.Count
            ? ordered[highlightedIdx].Text
            : ordered[0].Text;

        var hasSafeOption = ordered.Any(l => IsSafeLaunchFlyoutText(l.Text));
        var isSafeHighlighted = IsSafeLaunchFlyoutText(highlightedText) &&
                                !ContainsActionKeyword(highlightedText, "Close") &&
                                !ContainsActionKeyword(highlightedText, "Hub");

        return new SwitcherFlyoutAnalysis(
            IsFlyoutVisible: true,
            HasSafeLaunchOrResumeOption: hasSafeOption,
            IsSafeLaunchHighlighted: isSafeHighlighted,
            HighlightedOptionText: highlightedText,
            Options: ordered);
    }

    public async Task<Ps5GameLibraryState> InspectGameLibraryStateAsync(Bitmap viewportFrame)
    {
        var headerRoi = NormalizedToPixelRect(viewportFrame.Size, 0.04, 0.03, 0.62, 0.19);
        var headerLines = await RecognizeRegionAsync(viewportFrame, headerRoi).ConfigureAwait(false);
        var headerText = string.Join(' ', headerLines.Select(l => l.Text));

        var hasInstalled = headerText.Contains("Installed", StringComparison.OrdinalIgnoreCase);
        var hasCollection = headerText.Contains("Your Collection", StringComparison.OrdinalIgnoreCase);
        var isLibrary = hasInstalled || hasCollection || headerText.Contains("Game Library", StringComparison.OrdinalIgnoreCase);

        // Left sidebar buttons (Image 2): Search circle sits at (u≈0.044, v≈0.323), Sort circle sits at (u≈0.044, v≈0.415).
        // When selected, the circle turns solid bright white AND pops out a "Search" or "Sort" label pill at u:0.06..0.18.
        var sidebarRoi = NormalizedToPixelRect(viewportFrame.Size, 0.02, 0.27, 0.20, 0.47);
        var sidebarLines = isLibrary ? await RecognizeRegionAsync(viewportFrame, sidebarRoi).ConfigureAwait(false) : [];
        var sidebarText = string.Join(' ', sidebarLines.Select(l => l.Text));

        var searchCircleRect = NormalizedToPixelRect(viewportFrame.Size, 0.030, 0.292, 0.059, 0.354);
        var sortCircleRect = NormalizedToPixelRect(viewportFrame.Size, 0.030, 0.384, 0.059, 0.446);
        var searchCircleMean = MeasureMeanLuminance(viewportFrame, searchCircleRect);
        var sortCircleMean = MeasureMeanLuminance(viewportFrame, sortCircleRect);

        var isSearchSelected = isLibrary &&
            (sidebarText.Contains("Search", StringComparison.OrdinalIgnoreCase) ||
             (searchCircleMean >= 120 && searchCircleMean > sortCircleMean + 35));

        var isSortSelected = isLibrary && !isSearchSelected &&
            (sidebarText.Contains("Sort", StringComparison.OrdinalIgnoreCase) ||
             (sortCircleMean >= 120 && sortCircleMean > searchCircleMean + 35));

        // Search bar row when OSK is collapsed (Image 5): "Cancel" pill at u:0.75..0.92, v:0.23..0.31
        var searchBarRoi = NormalizedToPixelRect(viewportFrame.Size, 0.74, 0.225, 0.92, 0.315);
        var searchBarLines = isLibrary ? await RecognizeRegionAsync(viewportFrame, searchBarRoi).ConfigureAwait(false) : [];
        var hasCancelBtn = searchBarLines.Any(l => FuzzyTitleScore("Cancel", l.Text) >= 0.75);

        var contentRoi = NormalizedToPixelRect(viewportFrame.Size, 0.08, 0.22, 0.94, 0.94);
        var contentLines = isLibrary
            ? await RecognizeRegionAsync(viewportFrame, contentRoi).ConfigureAwait(false)
            : [];

        return new Ps5GameLibraryState(
            IsLibraryOpen: isLibrary,
            IsInstalledTabVisible: hasInstalled,
            IsSidebarSearchSelected: isSearchSelected,
            IsSidebarSortSelected: isSortSelected,
            IsSearchBarCollapsedWithQuery: hasCancelBtn,
            VisibleLines: contentLines);
    }

    /// <summary>
    /// Inspects the Game Library Title Page (Image 6: top-left "[PS5] Grand Theft Auto VI" plain title
    /// + solid bright white selected "Play Game" pill at u:0.089..0.285, v:0.639..0.705).
    /// </summary>
    public async Task<Ps5LibraryTitlePageState> InspectLibraryTitlePageAsync(Bitmap viewportFrame)
    {
        var topLeftRoi = NormalizedToPixelRect(viewportFrame.Size, 0.07, 0.035, 0.62, 0.125);
        var topLeftLines = await RecognizeRegionAsync(viewportFrame, topLeftRoi).ConfigureAwait(false);
        var rawTitle = string.Join(' ', topLeftLines.Select(l => l.Text)).Trim();
        rawTitle = LeadingPlatformBadgeRegex().Replace(rawTitle, "").Trim();

        // Check action buttons row ("Play Game", "Stream", "Download", etc.) at u:0.07..0.48, v:0.60..0.74
        var ctaRoi = NormalizedToPixelRect(viewportFrame.Size, 0.075, 0.605, 0.46, 0.735);
        var ctaLines = await RecognizeInvertAwareAsync(viewportFrame, ctaRoi).ConfigureAwait(false);
        var hasPlayGame = ctaLines.Any(l =>
            l.Text.Contains("Play Game", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(l.Text.Trim(), "Play", StringComparison.OrdinalIgnoreCase) ||
            l.Text.Contains("Resume", StringComparison.OrdinalIgnoreCase));

        // Measure the primary left pill's raw surface brightness (solid white L>=165 when actively selected!)
        var primaryPillCore = NormalizedToPixelRect(viewportFrame.Size, 0.095, 0.645, 0.275, 0.698);
        var pillMeanLum = MeasureMeanLuminance(viewportFrame, primaryPillCore);
        var isPlayActivelySelected = hasPlayGame && pillMeanLum >= 150;

        var isTitlePage = !string.IsNullOrWhiteSpace(rawTitle) &&
                          !rawTitle.Contains("Game Library", StringComparison.OrdinalIgnoreCase) &&
                          (hasPlayGame || ctaLines.Count > 0 || pillMeanLum >= 150);

        return new Ps5LibraryTitlePageState(
            IsTitlePageOpen: isTitlePage,
            TitleText: string.IsNullOrWhiteSpace(rawTitle) ? null : rawTitle,
            HasPlayGameButton: hasPlayGame,
            IsPlayGameActivelySelected: isPlayActivelySelected);
    }

    /// <summary>
    /// Detects PS5's Game Library On-Screen Keyboard (Images 3 &amp; 4: u:0.088..0.546, v:0.305..0.715)
    /// and locates the exact highlighted key (Row 0..3, Col 0..10) by scoring the bright white
    /// 4-sided key selection border across all 44 uniform cell positions (measured from real PS5 frames:
    /// Col 0 center u=0.1223, du=0.03885; Row 0 center v=0.3935, dv=0.0598).
    /// </summary>
    public async Task<Ps5OskState> InspectOnScreenKeyboardAsync(Bitmap viewportFrame)
    {
        // Confirm OSK footer ("Done", "ABC") or search prompt ("Search for games" / "Cancel") while OSK dark slab is present
        var oskFooterRoi = NormalizedToPixelRect(viewportFrame.Size, 0.088, 0.60, 0.55, 0.725);
        var footerLines = await RecognizeRegionAsync(viewportFrame, oskFooterRoi).ConfigureAwait(false);
        var footerText = string.Join(' ', footerLines.Select(l => l.Text));

        var hasDoneOrAbc =
            footerText.Contains("Done", StringComparison.OrdinalIgnoreCase) ||
            footerText.Contains("ABC", StringComparison.OrdinalIgnoreCase);

        if (!hasDoneOrAbc)
        {
            return new Ps5OskState(false, null);
        }

        // Sub-millisecond geometric detection of the white key-selection square across all 4x11 character cells
        const double u0 = 0.1223;
        const double du = 0.03885;
        const double v0 = 0.3935;
        const double dv = 0.0598;
        const double halfBoxU = 0.0165;
        const double halfBoxV = 0.0290;

        Ps5OskKeyCoord? bestCoord = null;
        var bestPerimeterLum = 0;

        for (var r = 0; r < QwertyRows.Length; r++)
        {
            var vc = v0 + r * dv;
            for (var c = 0; c < QwertyRows[r].Length; c++)
            {
                var uc = u0 + c * du;
                var cellBox = NormalizedToPixelRect(
                    viewportFrame.Size,
                    uc - halfBoxU,
                    vc - halfBoxV,
                    uc + halfBoxU,
                    vc + halfBoxV);

                var perimScore = MeasureBoxPerimeterBrightness(viewportFrame, cellBox);
                if (perimScore > bestPerimeterLum)
                {
                    bestPerimeterLum = perimScore;
                    bestCoord = new Ps5OskKeyCoord(r, c, QwertyRows[r][c]);
                }
            }
        }

        return new Ps5OskState(true, bestPerimeterLum >= 75 ? bestCoord : null);
    }

    public static Ps5OskKeyCoord? LookupQwertyCoord(char ch)
    {
        var lower = char.ToLowerInvariant(ch);
        for (var r = 0; r < QwertyRows.Length; r++)
        {
            var c = QwertyRows[r].IndexOf(lower);
            if (c >= 0)
            {
                return new Ps5OskKeyCoord(r, c, lower);
            }
        }
        return null;
    }

    public static char? GetFirstSearchCharacter(string? gameTitle)
    {
        if (string.IsNullOrWhiteSpace(gameTitle))
        {
            return null;
        }

        foreach (var ch in gameTitle.Trim())
        {
            if (char.IsAsciiLetterOrDigit(ch))
            {
                return char.ToLowerInvariant(ch);
            }
        }

        return null;
    }

    public static bool IsKnownControlCenterDockLabel(string? dockLabel)
    {
        if (string.IsNullOrWhiteSpace(dockLabel))
        {
            return false;
        }

        var normDock = NormalizeGameTitle(dockLabel, stripEditions: false);
        return !string.IsNullOrEmpty(normDock) &&
               ControlCenterDockKeywords.Any(kw => normDock.Contains(kw, StringComparison.Ordinal));
    }

    public async Task<string> ReadControlCenterFocusedLabelAsync(Bitmap viewportFrame)
    {
        var roi = NormalizedToPixelRect(viewportFrame.Size, 0.12, 0.75, 0.88, 0.91);
        var lines = await RecognizeRegionAsync(viewportFrame, roi).ConfigureAwait(false);
        return string.Join(' ', lines.Select(l => l.Text)).Trim();
    }

    public async Task<(bool IsCloseGamePrompt, bool IsOkPresent)> AnalyzeCloseCurrentGameDialogAsync(Bitmap viewportFrame)
    {
        var roi = NormalizedToPixelRect(viewportFrame.Size, 0.22, 0.25, 0.78, 0.78);
        var lines = await RecognizeRegionAsync(viewportFrame, roi).ConfigureAwait(false);
        var allText = string.Join(' ', lines.Select(l => l.Text));

        var isClosePrompt =
            allText.Contains("Close", StringComparison.OrdinalIgnoreCase) &&
            (allText.Contains("game or app", StringComparison.OrdinalIgnoreCase) ||
             allText.Contains("current game", StringComparison.OrdinalIgnoreCase) ||
             allText.Contains("saved", StringComparison.OrdinalIgnoreCase));

        var hasOk = lines.Any(l =>
            string.Equals(l.Text.Trim(), "OK", StringComparison.OrdinalIgnoreCase) ||
            l.Text.Contains("OK", StringComparison.OrdinalIgnoreCase));

        return (isClosePrompt, hasOk);
    }

    public async Task<bool> DetectLoginOrPasscodeBlockerAsync(Bitmap viewportFrame)
    {
        var roi = NormalizedToPixelRect(viewportFrame.Size, 0.18, 0.15, 0.82, 0.80);
        var lines = await RecognizeRegionAsync(viewportFrame, roi).ConfigureAwait(false);
        var allText = string.Join(' ', lines.Select(l => l.Text));

        return allText.Contains("Who's using this controller", StringComparison.OrdinalIgnoreCase) ||
               allText.Contains("Enter your passcode", StringComparison.OrdinalIgnoreCase) ||
               allText.Contains("passcode", StringComparison.OrdinalIgnoreCase);
    }

    public async Task<IReadOnlyList<OcrDetectedLine>> ReadHomeHoveredTitleLinesAsync(Bitmap viewportFrame)
    {
        var roi = NormalizedToPixelRect(viewportFrame.Size, 0.04, 0.16, 0.72, 0.86);
        return await RecognizeRegionAsync(viewportFrame, roi).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<OcrDetectedLine>> RecognizeWordsWithLuminanceAsync(Bitmap fullFrame, Rectangle roi)
    {
        if (_ocrEngine is null)
        {
            return [];
        }

        var clampedRoi = Rectangle.Intersect(roi, new Rectangle(0, 0, fullFrame.Width, fullFrame.Height));
        if (clampedRoi.Width < 16 || clampedRoi.Height < 16)
        {
            return [];
        }

        const int upscaleFactor = 2;
        using var preprocessed = CreateHdrNormalizedUpscaledCrop(fullFrame, clampedRoi, upscaleFactor);
        using var softwareBitmap = await ConvertToSoftwareBitmapAsync(preprocessed).ConfigureAwait(false);

        var ocrResult = await _ocrEngine.RecognizeAsync(softwareBitmap);
        if (ocrResult?.Lines is null || ocrResult.Lines.Count == 0)
        {
            return [];
        }

        var wordsOut = new List<OcrDetectedLine>();
        foreach (var line in ocrResult.Lines)
        {
            foreach (var w in line.Words)
            {
                var text = w.Text?.Trim();
                if (string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }

                var r = w.BoundingRect;
                var roiLocalRect = new Rectangle(
                    x: Math.Max(0, (int)Math.Floor(r.X / upscaleFactor)),
                    y: Math.Max(0, (int)Math.Floor(r.Y / upscaleFactor)),
                    width: Math.Max(1, (int)Math.Ceiling(r.Width / upscaleFactor)),
                    height: Math.Max(1, (int)Math.Ceiling(r.Height / upscaleFactor)));

                var frameRect = new Rectangle(
                    clampedRoi.X + roiLocalRect.X,
                    clampedRoi.Y + roiLocalRect.Y,
                    roiLocalRect.Width,
                    roiLocalRect.Height);

                var peakLum = MeasureRaw92ndPercentileLuminance(fullFrame, frameRect);
                var borderScore = MeasureSurroundingFocusBorderScore(fullFrame, clampedRoi, frameRect);
                var normCenterY = (roiLocalRect.Y + roiLocalRect.Height * 0.5) / clampedRoi.Height;

                wordsOut.Add(new OcrDetectedLine(text, roiLocalRect, normCenterY, peakLum, borderScore));
            }
        }

        return wordsOut;
    }

    public async Task<IReadOnlyList<OcrDetectedLine>> RecognizeRegionAsync(Bitmap fullFrame, Rectangle roi)
    {
        if (_ocrEngine is null)
        {
            return [];
        }

        var clampedRoi = Rectangle.Intersect(roi, new Rectangle(0, 0, fullFrame.Width, fullFrame.Height));
        if (clampedRoi.Width < 16 || clampedRoi.Height < 16)
        {
            return [];
        }

        const int upscaleFactor = 2;
        using var preprocessed = CreateHdrNormalizedUpscaledCrop(fullFrame, clampedRoi, upscaleFactor);
        using var softwareBitmap = await ConvertToSoftwareBitmapAsync(preprocessed).ConfigureAwait(false);

        var ocrResult = await _ocrEngine.RecognizeAsync(softwareBitmap);
        if (ocrResult?.Lines is null || ocrResult.Lines.Count == 0)
        {
            return [];
        }

        var detected = new List<OcrDetectedLine>(ocrResult.Lines.Count);
        foreach (var line in ocrResult.Lines)
        {
            var text = line.Text?.Trim();
            if (string.IsNullOrWhiteSpace(text) || line.Words.Count == 0)
            {
                continue;
            }

            var minX = double.MaxValue;
            var minY = double.MaxValue;
            var maxX = double.MinValue;
            var maxY = double.MinValue;

            foreach (var w in line.Words)
            {
                var r = w.BoundingRect;
                if (r.X < minX) minX = r.X;
                if (r.Y < minY) minY = r.Y;
                if (r.X + r.Width > maxX) maxX = r.X + r.Width;
                if (r.Y + r.Height > maxY) maxY = r.Y + r.Height;
            }

            var roiLocalRect = new Rectangle(
                x: Math.Max(0, (int)Math.Floor(minX / upscaleFactor)),
                y: Math.Max(0, (int)Math.Floor(minY / upscaleFactor)),
                width: Math.Max(1, (int)Math.Ceiling((maxX - minX) / upscaleFactor)),
                height: Math.Max(1, (int)Math.Ceiling((maxY - minY) / upscaleFactor)));

            var frameRect = new Rectangle(
                clampedRoi.X + roiLocalRect.X,
                clampedRoi.Y + roiLocalRect.Y,
                roiLocalRect.Width,
                roiLocalRect.Height);

            var peakLum = MeasureRaw92ndPercentileLuminance(fullFrame, frameRect);
            var borderScore = MeasureSurroundingFocusBorderScore(fullFrame, clampedRoi, frameRect);
            var normCenterY = (roiLocalRect.Y + roiLocalRect.Height * 0.5) / clampedRoi.Height;

            detected.Add(new OcrDetectedLine(
                Text: text,
                BoundsInRoi: roiLocalRect,
                NormalizedCenterY: normCenterY,
                RawPeakLuminance: peakLum,
                FocusBorderScore: borderScore));
        }

        return detected;
    }

    public static double FuzzyTitleScore(string targetTitle, string candidateText)
    {
        var normTarget = NormalizeGameTitle(targetTitle, stripEditions: true);
        var normCand = NormalizeGameTitle(candidateText, stripEditions: true);

        if (string.IsNullOrEmpty(normTarget) || string.IsNullOrEmpty(normCand))
        {
            return 0.0;
        }

        if (string.Equals(normTarget, normCand, StringComparison.Ordinal))
        {
            return 1.0;
        }

        var fullTarget = NormalizeGameTitle(targetTitle, stripEditions: false);
        var fullCand = NormalizeGameTitle(candidateText, stripEditions: false);
        if (string.Equals(fullTarget, fullCand, StringComparison.Ordinal))
        {
            return 1.0;
        }

        if (normTarget.Length >= 5 && normCand.Length >= 5)
        {
            if (normTarget.Contains(normCand, StringComparison.Ordinal) ||
                normCand.Contains(normTarget, StringComparison.Ordinal))
            {
                var shorter = Math.Min(normTarget.Length, normCand.Length);
                var longer = Math.Max(normTarget.Length, normCand.Length);
                var ratio = (double)shorter / longer;
                var targetWords = normTarget.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var candWords = normCand.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var allSmallerWordsMatched = candWords.Length <= targetWords.Length
                    ? candWords.All(cw => targetWords.Contains(cw))
                    : targetWords.All(tw => candWords.Contains(tw));

                if (allSmallerWordsMatched)
                {
                    return Math.Max(0.86, ratio);
                }

                return Math.Max(0.75, ratio);
            }
        }

        var dist = ComputeLevenshteinDistance(normTarget, normCand);
        var maxLen = Math.Max(normTarget.Length, normCand.Length);
        return Math.Max(0.0, 1.0 - (double)dist / maxLen);
    }

    public static string NormalizeGameTitle(string? raw, bool stripEditions = true)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var s = raw.ToLowerInvariant()
            .Replace("®", " ")
            .Replace("™", " ")
            .Replace("©", " ")
            .Replace("’", "'")
            .Replace("‘", "'");

        if (stripEditions)
        {
            foreach (var suffix in TrailingEditionNoise)
            {
                var idx = s.IndexOf(suffix, StringComparison.Ordinal);
                if (idx > 2)
                {
                    s = s[..idx];
                }
            }
        }

        var sb = new StringBuilder(s.Length);
        var prevSpace = true;
        foreach (var ch in s)
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(ch);
                prevSpace = false;
            }
            else if (ch == '\'')
            {
            }
            else if (!prevSpace)
            {
                sb.Append(' ');
                prevSpace = true;
            }
        }

        return sb.ToString().Trim();
    }

    private static Bitmap CreateHdrNormalizedUpscaledCrop(Bitmap fullFrame, Rectangle roi, int scale)
    {
        using var normalized1x = new Bitmap(roi.Width, roi.Height, PixelFormat.Format32bppArgb);

        var srcData = fullFrame.LockBits(roi, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var dstData = normalized1x.LockBits(
            new Rectangle(0, 0, roi.Width, roi.Height),
            ImageLockMode.WriteOnly,
            PixelFormat.Format32bppArgb);

        try
        {
            Span<int> hist = stackalloc int[256];
            var totalPixels = roi.Width * roi.Height;

            unsafe
            {
                var srcBase = (byte*)srcData.Scan0;
                for (var y = 0; y < roi.Height; y++)
                {
                    var row = srcBase + y * srcData.Stride;
                    for (var x = 0; x < roi.Width; x++)
                    {
                        var px = row + x * 4;
                        var lum = (77 * px[2] + 150 * px[1] + 29 * px[0]) >> 8;
                        hist[lum]++;
                    }
                }

                var lowTarget = (int)(totalPixels * 0.20);
                var highTarget = (int)(totalPixels * 0.992);
                int pLow = 0, pHigh = 255, cumulative = 0;

                for (var i = 0; i < 256; i++)
                {
                    cumulative += hist[i];
                    if (cumulative >= lowTarget)
                    {
                        pLow = i;
                        break;
                    }
                }

                cumulative = 0;
                for (var i = 0; i < 256; i++)
                {
                    cumulative += hist[i];
                    if (cumulative >= highTarget)
                    {
                        pHigh = i;
                        break;
                    }
                }

                var range = Math.Max(28, pHigh - pLow);
                Span<byte> lut = stackalloc byte[256];
                for (var i = 0; i < 256; i++)
                {
                    var norm = Math.Clamp((i - pLow) / (double)range, 0.0, 1.0);
                    var boosted = Math.Pow(norm, 0.78);
                    lut[i] = (byte)Math.Clamp((int)Math.Round(boosted * 255.0), 0, 255);
                }

                var dstBase = (byte*)dstData.Scan0;
                for (var y = 0; y < roi.Height; y++)
                {
                    var sRow = srcBase + y * srcData.Stride;
                    var dRow = dstBase + y * dstData.Stride;
                    for (var x = 0; x < roi.Width; x++)
                    {
                        var sp = sRow + x * 4;
                        var dp = dRow + x * 4;
                        var lum = (77 * sp[2] + 150 * sp[1] + 29 * sp[0]) >> 8;
                        var v = lut[lum];
                        dp[0] = v;
                        dp[1] = v;
                        dp[2] = v;
                        dp[3] = 255;
                    }
                }
            }
        }
        finally
        {
            fullFrame.UnlockBits(srcData);
            normalized1x.UnlockBits(dstData);
        }

        if (scale <= 1)
        {
            return (Bitmap)normalized1x.Clone();
        }

        var upscaled = new Bitmap(roi.Width * scale, roi.Height * scale, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(upscaled);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(normalized1x, new Rectangle(0, 0, upscaled.Width, upscaled.Height));
        return upscaled;
    }

    /// <summary>
    /// Runs OCR on regions that may contain inverted dark-text-on-white-pill buttons (such as PS5's
    /// selected solid-white "Play Game" button on the Library Title Page).
    /// </summary>
    private async Task<IReadOnlyList<OcrDetectedLine>> RecognizeInvertAwareAsync(Bitmap fullFrame, Rectangle roi)
    {
        var standard = await RecognizeRegionAsync(fullFrame, roi).ConfigureAwait(false);
        if (standard.Any(l => l.Text.Contains("Play", StringComparison.OrdinalIgnoreCase) ||
                              l.Text.Contains("Resume", StringComparison.OrdinalIgnoreCase)))
        {
            return standard;
        }

        if (_ocrEngine is null)
        {
            return standard;
        }

        var clamped = Rectangle.Intersect(roi, new Rectangle(0, 0, fullFrame.Width, fullFrame.Height));
        if (clamped.Width < 16 || clamped.Height < 16)
        {
            return standard;
        }

        // Also run an un-stretched raw 2x bicubic crop (ideal for crisp black text on white pills!)
        using var raw2x = new Bitmap(clamped.Width * 2, clamped.Height * 2, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(raw2x))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(fullFrame, new Rectangle(0, 0, raw2x.Width, raw2x.Height), clamped, GraphicsUnit.Pixel);
        }

        using var sb = await ConvertToSoftwareBitmapAsync(raw2x).ConfigureAwait(false);
        var res = await _ocrEngine.RecognizeAsync(sb);
        if (res?.Lines is null || res.Lines.Count == 0)
        {
            return standard;
        }

        var merged = standard.ToList();
        foreach (var line in res.Lines)
        {
            if (!string.IsNullOrWhiteSpace(line.Text))
            {
                merged.Add(new OcrDetectedLine(line.Text.Trim(), Rectangle.Empty, 0.5, 220, 0));
            }
        }
        return merged;
    }

    private static byte MeasureMeanLuminance(Bitmap fullFrame, Rectangle rect)
    {
        var clamped = Rectangle.Intersect(rect, new Rectangle(0, 0, fullFrame.Width, fullFrame.Height));
        if (clamped.Width <= 0 || clamped.Height <= 0)
        {
            return 0;
        }

        var data = fullFrame.LockBits(clamped, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            long sum = 0;
            long count = 0;
            unsafe
            {
                var basePtr = (byte*)data.Scan0;
                for (var y = 0; y < clamped.Height; y += 2)
                {
                    var row = basePtr + y * data.Stride;
                    for (var x = 0; x < clamped.Width; x += 2)
                    {
                        var px = row + x * 4;
                        sum += (77 * px[2] + 150 * px[1] + 29 * px[0]) >> 8;
                        count++;
                    }
                }
            }
            return count > 0 ? (byte)Math.Clamp(sum / count, 0, 255) : (byte)0;
        }
        finally
        {
            fullFrame.UnlockBits(data);
        }
    }

    /// <summary>
    /// Scores how strongly a candidate OSK key cell has PS5's white rectangular focus border around its 4 edges.
    /// </summary>
    private static int MeasureBoxPerimeterBrightness(Bitmap fullFrame, Rectangle box)
    {
        var clamped = Rectangle.Intersect(box, new Rectangle(0, 0, fullFrame.Width, fullFrame.Height));
        if (clamped.Width < 12 || clamped.Height < 12)
        {
            return 0;
        }

        var data = fullFrame.LockBits(clamped, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            unsafe
            {
                var basePtr = (byte*)data.Scan0;
                const int ringThickness = 4;

                int SampleStripMaxMean(int x0, int y0, int x1, int y1, bool horizontal)
                {
                    var bestLine = 0;
                    if (horizontal)
                    {
                        for (var y = y0; y <= y1; y++)
                        {
                            var row = basePtr + y * data.Stride;
                            var sum = 0;
                            var cnt = 0;
                            for (var x = x0; x <= x1; x++)
                            {
                                var px = row + x * 4;
                                sum += (77 * px[2] + 150 * px[1] + 29 * px[0]) >> 8;
                                cnt++;
                            }
                            var mean = cnt > 0 ? sum / cnt : 0;
                            if (mean > bestLine) bestLine = mean;
                        }
                    }
                    else
                    {
                        for (var x = x0; x <= x1; x++)
                        {
                            var sum = 0;
                            var cnt = 0;
                            for (var y = y0; y <= y1; y++)
                            {
                                var px = basePtr + y * data.Stride + x * 4;
                                sum += (77 * px[2] + 150 * px[1] + 29 * px[0]) >> 8;
                                cnt++;
                            }
                            var mean = cnt > 0 ? sum / cnt : 0;
                            if (mean > bestLine) bestLine = mean;
                        }
                    }
                    return bestLine;
                }

                var w = clamped.Width;
                var h = clamped.Height;
                var top = SampleStripMaxMean(2, 0, w - 3, Math.Min(h - 1, ringThickness), horizontal: true);
                var bot = SampleStripMaxMean(2, Math.Max(0, h - 1 - ringThickness), w - 3, h - 1, horizontal: true);
                var left = SampleStripMaxMean(0, 2, Math.Min(w - 1, ringThickness), h - 3, horizontal: false);
                var right = SampleStripMaxMean(Math.Max(0, w - 1 - ringThickness), 2, w - 1, h - 3, horizontal: false);

                return (top + bot + left + right) / 4;
            }
        }
        finally
        {
            fullFrame.UnlockBits(data);
        }
    }
    private static byte MeasureRaw92ndPercentileLuminance(Bitmap fullFrame, Rectangle box)
    {
        var clamped = Rectangle.Intersect(box, new Rectangle(0, 0, fullFrame.Width, fullFrame.Height));
        if (clamped.Width <= 0 || clamped.Height <= 0)
        {
            return 0;
        }

        var data = fullFrame.LockBits(clamped, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            Span<int> hist = stackalloc int[256];
            var total = clamped.Width * clamped.Height;

            unsafe
            {
                var basePtr = (byte*)data.Scan0;
                for (var y = 0; y < clamped.Height; y++)
                {
                    var row = basePtr + y * data.Stride;
                    for (var x = 0; x < clamped.Width; x++)
                    {
                        var px = row + x * 4;
                        var lum = (77 * px[2] + 150 * px[1] + 29 * px[0]) >> 8;
                        hist[lum]++;
                    }
                }
            }

            var target = (int)(total * 0.92);
            var cum = 0;
            for (var i = 0; i < 256; i++)
            {
                cum += hist[i];
                if (cum >= target)
                {
                    return (byte)i;
                }
            }
            return 255;
        }
        finally
        {
            fullFrame.UnlockBits(data);
        }
    }

    private static async Task<SoftwareBitmap> ConvertToSoftwareBitmapAsync(Bitmap bitmap)
    {
        using var ms = new MemoryStream();
        bitmap.Save(ms, ImageFormat.Bmp);
        ms.Position = 0;

        using var ras = new InMemoryRandomAccessStream();
        await ras.WriteAsync(ms.ToArray().AsBuffer());
        ras.Seek(0);

        var decoder = await BitmapDecoder.CreateAsync(ras);
        return await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
    }

    private static int MeasureSurroundingFocusBorderScore(Bitmap fullFrame, Rectangle roiInFrame, Rectangle textRectInFrame)
    {
        var padY = Math.Max(14, (int)Math.Round(textRectInFrame.Height * 1.45));
        var bandLeft = Math.Max(roiInFrame.Left, textRectInFrame.Left - 18);
        var bandRight = Math.Min(roiInFrame.Right, Math.Max(textRectInFrame.Right + 24, bandLeft + (int)(roiInFrame.Width * 0.65)));
        var bandWidth = bandRight - bandLeft;
        if (bandWidth < 16)
        {
            return 0;
        }

        var topBand = Rectangle.Intersect(
            new Rectangle(bandLeft, textRectInFrame.Top - padY, bandWidth, Math.Max(4, padY - 3)),
            new Rectangle(0, 0, fullFrame.Width, fullFrame.Height));

        var bottomBand = Rectangle.Intersect(
            new Rectangle(bandLeft, textRectInFrame.Bottom + 3, bandWidth, Math.Max(4, padY - 3)),
            new Rectangle(0, 0, fullFrame.Width, fullFrame.Height));

        var topMaxLine = MeasureStrongestHorizontalBorderScanline(fullFrame, topBand);
        var bottomMaxLine = MeasureStrongestHorizontalBorderScanline(fullFrame, bottomBand);

        return topMaxLine + bottomMaxLine;
    }

    private static int MeasureStrongestHorizontalBorderScanline(Bitmap fullFrame, Rectangle band)
    {
        if (band.Width < 12 || band.Height < 2)
        {
            return 0;
        }

        var data = fullFrame.LockBits(band, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var bestScanlineScore = 0;
            unsafe
            {
                var basePtr = (byte*)data.Scan0;
                var minRowMean = 255;
                for (var y = 0; y < band.Height; y++)
                {
                    var row = basePtr + y * data.Stride;
                    var sum = 0;
                    for (var x = 0; x < band.Width; x += 2)
                    {
                        var px = row + x * 4;
                        sum += (77 * px[2] + 150 * px[1] + 29 * px[0]) >> 8;
                    }
                    var mean = sum / ((band.Width + 1) / 2);
                    if (mean < minRowMean)
                    {
                        minRowMean = mean;
                    }
                }

                var threshold = Math.Min(235, minRowMean + 38);
                for (var y = 0; y < band.Height; y++)
                {
                    var row = basePtr + y * data.Stride;
                    var brightCount = 0;
                    var samples = 0;
                    for (var x = 0; x < band.Width; x += 2)
                    {
                        var px = row + x * 4;
                        var lum = (77 * px[2] + 150 * px[1] + 29 * px[0]) >> 8;
                        samples++;
                        if (lum >= threshold)
                        {
                            brightCount++;
                        }
                    }

                    var coveragePercent = samples > 0 ? (brightCount * 100) / samples : 0;
                    if (coveragePercent >= 45 && coveragePercent > bestScanlineScore)
                    {
                        bestScanlineScore = coveragePercent;
                    }
                }
            }
            return bestScanlineScore;
        }
        finally
        {
            fullFrame.UnlockBits(data);
        }
    }

    private static int DetermineHighlightedIndex(IReadOnlyList<OcrDetectedLine> rows)
    {
        if (rows.Count == 0)
        {
            return -1;
        }
        if (rows.Count == 1)
        {
            return 0;
        }

        byte maxLum = 0;
        byte minLum = 255;
        var bestLumIdx = 0;

        for (var i = 0; i < rows.Count; i++)
        {
            var lum = rows[i].RawPeakLuminance;
            if (lum > maxLum)
            {
                maxLum = lum;
                bestLumIdx = i;
            }
            if (lum < minLum)
            {
                minLum = lum;
            }
        }

        if (maxLum - minLum >= 32)
        {
            return bestLumIdx;
        }

        var bestBorderIdx = 0;
        var bestBorderScore = -1;
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i].FocusBorderScore > bestBorderScore)
            {
                bestBorderScore = rows[i].FocusBorderScore;
                bestBorderIdx = i;
            }
        }

        return bestBorderScore > 0 ? bestBorderIdx : 0;
    }

    private static bool IsSwitcherStructuralHeader(string text)
    {
        var norm = NormalizeGameTitle(text, stripEditions: false);
        if (norm.Length <= 1)
        {
            return true;
        }

        foreach (var header in SwitcherSectionHeaders)
        {
            if (string.Equals(norm, header, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSafeLaunchFlyoutText(string text) =>
        ContainsActionKeyword(text, "Resume") ||
        ContainsActionKeyword(text, "Play Game") ||
        ContainsActionKeyword(text, "Launch") ||
        string.Equals(text.Trim(), "Play", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(text.Trim(), "Start", StringComparison.OrdinalIgnoreCase);

    private static bool ContainsActionKeyword(string text, string keyword) =>
        text.Contains(keyword, StringComparison.OrdinalIgnoreCase);

    private static Rectangle NormalizedToPixelRect(Size size, double u0, double v0, double u1, double v1)
    {
        var x = (int)Math.Round(size.Width * u0);
        var y = (int)Math.Round(size.Height * v0);
        var w = (int)Math.Round(size.Width * (u1 - u0));
        var h = (int)Math.Round(size.Height * (v1 - v0));
        return new Rectangle(x, y, Math.Max(1, w), Math.Max(1, h));
    }

    private static int ComputeLevenshteinDistance(string a, string b)
    {
        var dp = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
        {
            dp[j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            var prevDiag = dp[0];
            dp[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var temp = dp[j];
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                dp[j] = Math.Min(Math.Min(dp[j] + 1, dp[j - 1] + 1), prevDiag + cost);
                prevDiag = temp;
            }
        }

        return dp[b.Length];
    }

    [GeneratedRegex(@"(?:\b\d{1,2}\s*[:.]?\s*\d{2}\b|\b(?:AM|PM)\b)", RegexOptions.IgnoreCase)]
    private static partial Regex ClockTimeRegex();

    [GeneratedRegex(@"^(?:PS5\s*Pro|PS4\s*Pro|PS5|PS4)\b\s*", RegexOptions.IgnoreCase)]
    private static partial Regex LeadingPlatformBadgeRegex();
}
