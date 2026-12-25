using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using KyChi.Host;
using KyChi.Services;
using Xunit;

namespace KyChi.Tests;

public sealed class MultiMonitorAndOcrTests
{
    private static readonly string UploadedDir =
        Environment.GetEnvironmentVariable("KYCHI_OCR_FIXTURES_DIR")
        ?? Path.Combine(AppContext.BaseDirectory, "TestFixtures");
    private static readonly string UploadedPs5ScreenshotPath =
        Path.Combine(UploadedDir, "media_1798181653540_1b7e515f.jpg");

    [Fact]
    public void FormatQtRectString_MatchesChiakiRegistryFormat()
    {
        var rect = new Rectangle(2560, 20, 1880, 1020);
        Assert.Equal("@Rect(2560 20 1880 1020)", ChiakiMonitorService.FormatQtRectString(rect));

        var negativeMonitor = new Rectangle(-1900, 20, 1880, 1020);
        Assert.Equal("@Rect(-1900 20 1880 1020)", ChiakiMonitorService.FormatQtRectString(negativeMonitor));
    }

    [Fact]
    public void Compute16By9Viewport_HandlesUltrawideAnd16By10Correctly()
    {
        // 21:9 ultrawide (3440x1440) -> centered 2560x1440
        var uw = Ps5ScreenAnalyzer.Compute16By9Viewport(new Rectangle(0, 0, 3440, 1440));
        Assert.Equal(new Rectangle(440, 0, 2560, 1440), uw);

        // 16:10 (1920x1200) -> centered 1920x1080
        var sixteenTen = Ps5ScreenAnalyzer.Compute16By9Viewport(new Rectangle(100, 50, 1920, 1200));
        Assert.Equal(new Rectangle(100, 110, 1920, 1080), sixteenTen);
    }

    [Fact]
    public void PsnLibraryService_ParsesNpssoJsonAndPlayedGamesPayload()
    {
        const string sampleToken = "a1b2c3d4e5f6g7h8a1b2c3d4e5f6g7h8a1b2c3d4e5f6g7h8a1b2c3d4e5f6g7h8";
        Assert.Equal(sampleToken, PsnLibraryService.ParseNpssoInput($"{{\"npsso\":\"{sampleToken}\"}}"));
        Assert.Equal(sampleToken, PsnLibraryService.ParseNpssoInput($"  {sampleToken}  "));

        Assert.Equal("228h", PsnLibraryService.FormatIsoDuration("PT228H56M33S"));
        Assert.Equal("3h 15m", PsnLibraryService.FormatIsoDuration("PT3H15M10S"));
        Assert.Equal("42m", PsnLibraryService.FormatIsoDuration("PT42M05S"));

        const string sampleGamesJson = """
        {
          "titles": [
            {
              "titleId": "PPSA01234_00",
              "name": "Grand Theft Auto VI™",
              "localizedName": "Grand Theft Auto VI™",
              "imageUrl": "https://image.api.playstation.com/icon.png",
              "category": "ps5_native_game",
              "playCount": 14,
              "lastPlayedDateTime": "2026-12-24T22:00:00Z",
              "playDuration": "PT18H20M00S",
              "concept": {
                "media": {
                  "images": [
                    { "url": "https://image.api.playstation.com/banner16x9.jpg", "type": "SIXTEEN_BY_NINE_BANNER" }
                  ]
                }
              }
            }
          ]
        }
        """;

        var parsed = PsnLibraryService.ParsePlayedGamesResponse(sampleGamesJson);
        var game = Assert.Single(parsed);
        Assert.Equal("PPSA01234_00", game.TitleId);
        Assert.Equal("PS5", game.Platform);
        Assert.Equal("18h", game.PlayDurationFormatted);
        Assert.Equal("https://image.api.playstation.com/banner16x9.jpg", game.BannerUrl);
    }

    [Fact]
    public void FuzzyTitleScore_MatchesPsnStorefrontTitlesToSwitcherRows()
    {
        Assert.True(Ps5ScreenAnalyzer.FuzzyTitleScore("Grand Theft Auto VI™ - Standard Edition", "Grand Theft Auto VI") >= 0.95);
        Assert.True(Ps5ScreenAnalyzer.FuzzyTitleScore("The Elder Scrolls V: Skyrim Special Edition", "Skyrim") >= 0.80);
        Assert.True(Ps5ScreenAnalyzer.FuzzyTitleScore("Slay the Spire", "Slay the Spire") >= 0.99);
        Assert.True(Ps5ScreenAnalyzer.FuzzyTitleScore("Grand Theft Auto VI", "Slay the Spire") < 0.35);
    }

    [Fact]
    public async Task WinRtOcr_SyntheticAndHdrCompressedSwitcherFrame_RecognizesBrightAndDimmedRows()
    {
        var analyzer = new Ps5ScreenAnalyzer();
        if (!analyzer.IsAvailable)
        {
            return;
        }

        using var frame = new Bitmap(1920, 1080, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(frame))
        {
            g.Clear(Color.FromArgb(130, 145, 165));

            // PS5 Switcher dark slate panel
            using var panelBrush = new SolidBrush(Color.FromArgb(23, 27, 36));
            g.FillRectangle(panelBrush, 350, 135, 655, 765);

            using var headerFont = new Font("Segoe UI", 18f, FontStyle.Regular);
            using var rowFont = new Font("Segoe UI", 22f, FontStyle.Regular);
            using var mutedBrush = new SolidBrush(Color.FromArgb(80, 88, 102));
            using var brightBrush = new SolidBrush(Color.FromArgb(240, 244, 250));
            // Simulate HDR-compressed / very dim unfocused rows (luminance ~72 against 25 background)
            using var dimHdrBrush = new SolidBrush(Color.FromArgb(72, 77, 86));

            g.DrawString("Switcher", headerFont, mutedBrush, 375, 155);
            g.DrawString("Active", headerFont, mutedBrush, 375, 215);
            g.DrawString("Grand Theft Auto VI", rowFont, brightBrush, 445, 285);
            g.DrawString("Recent games", headerFont, mutedBrush, 375, 385);
            g.DrawString("Slay the Spire", rowFont, dimHdrBrush, 445, 455);
            g.DrawString("Skyrim", rowFont, dimHdrBrush, 445, 555);

            // Right-side flyout
            g.FillRectangle(panelBrush, 1015, 245, 290, 200);
            g.DrawString("Resume Game", rowFont, brightBrush, 1040, 265);
            g.DrawString("Go to Game Hub", rowFont, dimHdrBrush, 1040, 325);
            g.DrawString("Close Game", rowFont, dimHdrBrush, 1040, 385);
        }

        var switcher = await analyzer.AnalyzeSwitcherPanelAsync(frame);
        Assert.True(switcher.IsSwitcherOpen);
        Assert.Contains(switcher.GameAndAppRows, r => Ps5ScreenAnalyzer.FuzzyTitleScore("Grand Theft Auto VI", r.Text) >= 0.85);
        Assert.Contains(switcher.GameAndAppRows, r => Ps5ScreenAnalyzer.FuzzyTitleScore("Slay the Spire", r.Text) >= 0.85);
        Assert.Contains(switcher.GameAndAppRows, r => Ps5ScreenAnalyzer.FuzzyTitleScore("Skyrim", r.Text) >= 0.85);
        Assert.Equal(0, switcher.HighlightedRowIndex);

        var flyout = await analyzer.AnalyzeSwitcherFlyoutAsync(frame);
        Assert.True(flyout.IsFlyoutVisible);
        Assert.True(flyout.IsSafeLaunchHighlighted);
        Assert.Contains("Resume", flyout.HighlightedOptionText ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task WinRtOcr_RealUploadedPs5SwitcherScreenshot_RecognizesAllGamesAndResumeFlyout()
    {
        if (!File.Exists(UploadedPs5ScreenshotPath))
        {
            // Skip cleanly on external CI runners where local conversation screenshot isn't present
            return;
        }

        var analyzer = new Ps5ScreenAnalyzer();
        Assert.True(analyzer.IsAvailable, "Expected English Windows.Media.Ocr to be available.");

        using var rawLoaded = new Bitmap(UploadedPs5ScreenshotPath);
        using var frame = new Bitmap(rawLoaded.Width, rawLoaded.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(frame))
        {
            g.DrawImage(rawLoaded, 0, 0, rawLoaded.Width, rawLoaded.Height);
        }

        var switcher = await analyzer.AnalyzeSwitcherPanelAsync(frame);
        Assert.True(switcher.IsSwitcherOpen, "Expected Switcher panel to be detected as open on real PS5 screenshot.");

        var rowTexts = string.Join(" | ", switcher.GameAndAppRows.Select(r => $"{r.Text}(L={r.RawPeakLuminance})"));
        Assert.Contains(switcher.GameAndAppRows, r => Ps5ScreenAnalyzer.FuzzyTitleScore("Grand Theft Auto VI", r.Text) >= 0.85);
        Assert.Contains(switcher.GameAndAppRows, r => Ps5ScreenAnalyzer.FuzzyTitleScore("Slay the Spire", r.Text) >= 0.80);
        Assert.Contains(switcher.GameAndAppRows, r => Ps5ScreenAnalyzer.FuzzyTitleScore("Skyrim", r.Text) >= 0.80);

        // Verify Grand Theft Auto VI is recognized as the highlighted active row
        Assert.True(switcher.HighlightedRowIndex >= 0, $"No highlighted row found in: {rowTexts}");
        Assert.True(
            Ps5ScreenAnalyzer.FuzzyTitleScore("Grand Theft Auto VI", switcher.GameAndAppRows[switcher.HighlightedRowIndex].Text) >= 0.85,
            $"Expected Grand Theft Auto VI to be brightest highlighted row, got: {rowTexts}");

        // Verify right-side flyout recognizes "Resume Game" as highlighted and safe (ignoring "Close Game")
        var flyout = await analyzer.AnalyzeSwitcherFlyoutAsync(frame);
        Assert.True(flyout.IsFlyoutVisible, "Expected right-side flyout menu to be detected.");
        Assert.True(flyout.IsSafeLaunchHighlighted, $"Expected 'Resume Game' to be highlighted safe option, got '{flyout.HighlightedOptionText}'");

        // Also test an HDR-distorted (halved midtone contrast) version of the real screenshot!
        using var hdrCompressed = SimulateHdrToneCompression(frame);
        var hdrSwitcher = await analyzer.AnalyzeSwitcherPanelAsync(hdrCompressed);
        Assert.True(hdrSwitcher.IsSwitcherOpen);
        Assert.Contains(hdrSwitcher.GameAndAppRows, r => Ps5ScreenAnalyzer.FuzzyTitleScore("Slay the Spire", r.Text) >= 0.80);
        Assert.Contains(hdrSwitcher.GameAndAppRows, r => Ps5ScreenAnalyzer.FuzzyTitleScore("Skyrim", r.Text) >= 0.80);
    }

    [Fact]
    public async Task WinRtOcr_HomeChromeAndScrolledDownCardScreenshots_ClassifyStatesForCourseCorrection()
    {
        var homeMediaPath = Path.Combine(UploadedDir, "media_1798183424909_3f7ec083.jpg");
        var scrolledCardPath = Path.Combine(UploadedDir, "media_1798183649443_6ac07df1.jpg");
        if (!File.Exists(homeMediaPath) || !File.Exists(scrolledCardPath))
        {
            return;
        }

        var analyzer = new Ps5ScreenAnalyzer();
        Assert.True(analyzer.IsAvailable);

        // 1. Home Top Row on Media tab (1:23 AM clock visible, Media brighter than Games)
        using (var homeBmp = Load32Bpp(homeMediaPath))
        {
            var chrome = await analyzer.InspectHomeAndChromeStateAsync(homeBmp);
            Assert.True(chrome.HasGamesMediaTabs, "Expected 'Games | Media' top-left tabs to be detected.");
            Assert.Equal(Ps5HomeTab.Media, chrome.ActiveHomeTab);
            Assert.True(chrome.HasTopRightClock, "Expected top-right clock (1:23 AM) to be detected.");
            Assert.True(chrome.IsHomeTopRow);
            Assert.False(chrome.IsHomeCardScrolledDown);
        }

        // 2. Scrolled-down card sub-view ("Slay the Spire" top-left, Trophies/Activities visible, top-right clock hidden)
        using (var subBmp = Load32Bpp(scrolledCardPath))
        {
            var chrome = await analyzer.InspectHomeAndChromeStateAsync(subBmp);
            Assert.False(chrome.HasGamesMediaTabs);
            Assert.False(chrome.HasTopRightClock);
            Assert.True(chrome.IsHomeCardScrolledDown, "Expected scrolled-down card sub-view to be detected.");
            Assert.True(
                Ps5ScreenAnalyzer.FuzzyTitleScore("Slay the Spire", chrome.ScrolledDownCardTitle ?? "") >= 0.80,
                $"Expected scrolled-down card title 'Slay the Spire', got '{chrome.ScrolledDownCardTitle}'");
        }
    }

    [Fact]
    public async Task WinRtOcr_AllSixGameLibrarySearchFlowScreenshots_VerifyEveryStep()
    {
        var img1Initial = Path.Combine(UploadedDir, "media_1798184330988_46cfe693.jpg");
        var img2Sidebar = Path.Combine(UploadedDir, "media_1798184339722_6dcdf3c9.jpg");
        var img3OskOpen = Path.Combine(UploadedDir, "media_1798184346019_66106743.jpg");
        var img4OskTypedG = Path.Combine(UploadedDir, "media_1798184446045_baaa19c5.jpg");
        var img5OskCollapsed = Path.Combine(UploadedDir, "media_1798184473715_07c69433.jpg");
        var img6TitlePage = Path.Combine(UploadedDir, "media_1798184535167_7a86a1e0.jpg");

        if (!File.Exists(img1Initial) || !File.Exists(img6TitlePage))
        {
            return;
        }

        var analyzer = new Ps5ScreenAnalyzer();
        Assert.True(analyzer.IsAvailable);

        // Image 1: Initial Game Library ("Installed" tab open, sidebar not selected)
        using (var b1 = Load32Bpp(img1Initial))
        {
            var s1 = await analyzer.InspectGameLibraryStateAsync(b1);
            Assert.True(s1.IsLibraryOpen);
            Assert.True(s1.IsInstalledTabVisible);
            Assert.False(s1.IsSidebarSearchSelected);
        }

        // Image 2: Pressed LEFT ONCE -> Sidebar "Search" icon selected
        using (var b2 = Load32Bpp(img2Sidebar))
        {
            var s2 = await analyzer.InspectGameLibraryStateAsync(b2);
            Assert.True(s2.IsLibraryOpen);
            Assert.True(s2.IsSidebarSearchSelected, "Expected sidebar Search icon selection to be detected.");
        }

        // Image 3: Pressed CROSS ONCE -> OSK opened with 'g' (Row 2, Col 4) highlighted!
        using (var b3 = Load32Bpp(img3OskOpen))
        {
            var osk3 = await analyzer.InspectOnScreenKeyboardAsync(b3);
            Assert.True(osk3.IsOskOpen, "Expected OSK to be detected as open.");
            Assert.NotNull(osk3.HighlightedKey);
            Assert.Equal('g', osk3.HighlightedKey!.KeyChar);
            Assert.Equal(2, osk3.HighlightedKey.Row);
            Assert.Equal(4, osk3.HighlightedKey.Col);
        }

        // Image 4: Typed 'G' -> OSK still open on 'g'
        using (var b4 = Load32Bpp(img4OskTypedG))
        {
            var osk4 = await analyzer.InspectOnScreenKeyboardAsync(b4);
            Assert.True(osk4.IsOskOpen);
            Assert.Equal('g', osk4.HighlightedKey?.KeyChar);
        }

        // Image 5: Pressed CIRCLE ONCE -> OSK collapsed, shortlist visible below Search bar
        using (var b5 = Load32Bpp(img5OskCollapsed))
        {
            var osk5 = await analyzer.InspectOnScreenKeyboardAsync(b5);
            Assert.False(osk5.IsOskOpen, "Expected OSK to be detected as collapsed after pressing Circle.");
            var lib5 = await analyzer.InspectGameLibraryStateAsync(b5);
            Assert.True(lib5.IsLibraryOpen);
            Assert.True(lib5.IsSearchBarCollapsedWithQuery);
        }

        // Image 6: Opened Title Page -> "Grand Theft Auto VI" verified + solid-white "Play Game" pill actively selected!
        using (var b6 = Load32Bpp(img6TitlePage))
        {
            var tp = await analyzer.InspectLibraryTitlePageAsync(b6);
            Assert.True(tp.IsTitlePageOpen, "Expected Game Library Title Page to be detected.");
            Assert.True(
                Ps5ScreenAnalyzer.FuzzyTitleScore("Grand Theft Auto VI", tp.TitleText ?? "") >= 0.85,
                $"Expected TitleText 'Grand Theft Auto VI', got '{tp.TitleText}'");
            Assert.True(tp.HasPlayGameButton, "Expected 'Play Game' button text to be recognized.");
            Assert.True(tp.IsPlayGameActivelySelected, "Expected 'Play Game' white pill to be detected as actively selected.");
        }
    }

    [Fact]
    public void ControlCenterDockClassifier_DistinguishesDockIconsFromActivityCards()
    {
        Assert.True(Ps5ScreenAnalyzer.IsKnownControlCenterDockLabel("Switcher"));
        Assert.True(Ps5ScreenAnalyzer.IsKnownControlCenterDockLabel("Home"));
        Assert.True(Ps5ScreenAnalyzer.IsKnownControlCenterDockLabel("Game Base"));
        Assert.True(Ps5ScreenAnalyzer.IsKnownControlCenterDockLabel("Notifications"));
        Assert.False(Ps5ScreenAnalyzer.IsKnownControlCenterDockLabel(""));
        Assert.False(Ps5ScreenAnalyzer.IsKnownControlCenterDockLabel("Continue where you left off"));
    }

    [Fact]
    public void OverlayAndInputShield_NeverStealFocus_AndCleanUpHooksDeterministically()
    {
        const int GwlExStyle = -20;
        const int WsExTransparent = 0x00000020;
        const int WsExLayered = 0x00080000;
        const int WsExNoActivate = 0x08000000;

        Exception? threadEx = null;
        var exStyle = 0;

        var sta = new Thread(() =>
        {
            try
            {
                using var overlay = new StreamBorderOverlayForm();
                overlay.UpdateOverlay(new Rectangle(40, 40, 640, 360), OverlayBorderStyle.NavigatingBlue, "Testing HUD");
                exStyle = GetWindowLong(overlay.Handle, GwlExStyle);
                overlay.Close();

                using var shield = new UserInputShield(maxLifetimeMs: 4000);
                Assert.False(shield.EscapePressed);
                shield.ReleaseHooks();
            }
            catch (Exception ex)
            {
                threadEx = ex;
            }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        Assert.True(sta.Join(TimeSpan.FromSeconds(10)));

        Assert.Null(threadEx);
        Assert.NotEqual(0, exStyle & WsExLayered);
        Assert.NotEqual(0, exStyle & WsExTransparent);
        Assert.NotEqual(0, exStyle & WsExNoActivate);
    }

    [Fact]
    public void EvaluateRisingEdgeGamepadTakeover_IgnoresHeldOrReleasedLaunchButton_AndDetectsNewPress()
    {
        const ushort XinputA = 0x1000;
        const ushort XinputB = 0x2000;

        // 'A' already held from clicking Launch in KyChi while analog stick ADC noise updates packet -> NOT takeover
        Assert.False(ChiakiInputInjector.EvaluateRisingEdgeGamepadTakeover(
            previousButtons: XinputA,
            previousLeftTrigger: 0,
            previousRightTrigger: 0,
            previousStickActive: false,
            currentButtons: XinputA,
            currentLeftTrigger: 0,
            currentRightTrigger: 0,
            currentStickActive: false));

        // Releasing 'A' after clicking Launch in KyChi -> NOT takeover
        Assert.False(ChiakiInputInjector.EvaluateRisingEdgeGamepadTakeover(
            previousButtons: XinputA,
            previousLeftTrigger: 0,
            previousRightTrigger: 0,
            previousStickActive: false,
            currentButtons: 0,
            currentLeftTrigger: 0,
            currentRightTrigger: 0,
            currentStickActive: false));

        // New rising-edge press of 'B' (or 'A' again from 0 -> XinputA) -> IS takeover!
        Assert.True(ChiakiInputInjector.EvaluateRisingEdgeGamepadTakeover(
            previousButtons: XinputA,
            previousLeftTrigger: 0,
            previousRightTrigger: 0,
            previousStickActive: false,
            currentButtons: (ushort)(XinputA | XinputB),
            currentLeftTrigger: 0,
            currentRightTrigger: 0,
            currentStickActive: false));

        Assert.True(ChiakiInputInjector.EvaluateRisingEdgeGamepadTakeover(
            previousButtons: 0,
            previousLeftTrigger: 10,
            previousRightTrigger: 0,
            previousStickActive: false,
            currentButtons: 0,
            currentLeftTrigger: 200,
            currentRightTrigger: 0,
            currentStickActive: false));
    }

    [Fact]
    public void EmbeddedBrandIcons_AndShortcutWriter_ProduceValidIconsAndLnkFile()
    {
        using var winIcon = TrayIconGenerator.CreateWindowIcon();
        using var idleTray = TrayIconGenerator.CreateBrandIcon(streamingActive: false);
        using var activeTray = TrayIconGenerator.CreateBrandIcon(streamingActive: true);

        Assert.True(winIcon.Width > 0 && winIcon.Height > 0);
        Assert.Equal(32, idleTray.Width);
        Assert.Equal(32, activeTray.Width);

        var tempDir = Path.Combine(Path.GetTempPath(), $"KyChiShortcutTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var lnkPath = Path.Combine(tempDir, "KyChiTest.lnk");
            var dummyTarget = Environment.ProcessPath!;
            ShortcutCreator.WriteWindowsShortcut(lnkPath, dummyTarget, tempDir);
            Assert.True(File.Exists(lnkPath));
            Assert.True(new FileInfo(lnkPath).Length > 64);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    private static Bitmap Load32Bpp(string path)
    {
        using var raw = new Bitmap(path);
        var copy = new Bitmap(raw.Width, raw.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(copy);
        g.DrawImage(raw, 0, 0, raw.Width, raw.Height);
        return copy;
    }

    private static Bitmap SimulateHdrToneCompression(Bitmap source)
    {
        var copy = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppArgb);
        for (var y = 0; y < source.Height; y++)
        {
            for (var x = 0; x < source.Width; x++)
            {
                var c = source.GetPixel(x, y);
                // Compress UI shadow/midtone range by 55% to simulate DWM HDR->SDR capture dimness
                copy.SetPixel(x, y, Color.FromArgb(255, c.R * 45 / 100, c.G * 45 / 100, c.B * 45 / 100));
            }
        }
        return copy;
    }
}
