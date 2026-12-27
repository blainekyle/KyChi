using System.Diagnostics;
using System.Text;
using KyChi.Host;

namespace KyChi.Services;

public enum OcrLaunchResultStatus
{
    LaunchedFromSwitcher,
    LaunchedFromHome,
    LaunchedFromLibrarySearch,
    CancelledByUserEscape,
    BlockedByConsoleLoginPrompt,
    GameNotFoundOnConsole,
    StreamDidNotConnect,
    OcrUnavailable
}

public sealed record OcrGameLaunchResult(OcrLaunchResultStatus Status, string Message);

/// <summary>
/// Closed-loop, step-verifying PS5 autolauncher navigator with preprogrammed course corrections:
/// - Tier 1: Control Center -> Switcher (verifies Control Center opened before Left/Right; confirms
///   Resume/Play flyout closed Switcher into gameplay so it never falls through after a successful launch).
/// - Tier 2: Home Screen Games Carousel (verifies Top-Left "Games | Media" + Top-Right Clock; auto-recovers
///   with L1 if on Media tab, or Circle if scrolled down into a card's Trophies/Activities sub-page).
/// - Tier 3: Game Library -> Left Sidebar Search -> Types FIRST LETTER ONLY on PS5 OSK + R2 Done ->
///   walks the filtered installed shortlist.
/// </summary>
public sealed class Ps5OcrGameLauncher
{
    private readonly string _chiakiLogDirectory;
    private readonly string _autolauncherTraceLogPath;

    public Ps5OcrGameLauncher(string? customChiakiLogDirectory = null)
    {
        _chiakiLogDirectory = string.IsNullOrWhiteSpace(customChiakiLogDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Chiaki",
                "Chiaki",
                "log")
            : Path.GetFullPath(customChiakiLogDirectory);

        var kyChiAppData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "KyChi");
        _autolauncherTraceLogPath = Path.Combine(kyChiAppData, "autolauncher.log");
    }

    public async Task<OcrGameLaunchResult> NavigateAndLaunchGameAsync(
        Process chiakiProcess,
        string? chiakiProfileName,
        string targetGameName,
        DateTimeOffset launchStartedAtUtc,
        SynchronizationContext uiSyncContext,
        HashSet<string>? preExistingLogs = null,
        CancellationToken ct = default)
    {
        var pid = SafeGetProcessId(chiakiProcess);
        LogAutolaunch($"=== Autolaunch start: PID={pid}, Target=\"{targetGameName}\", PreLogs={preExistingLogs?.Count ?? 0} ===", resetIfLarge: true);

        var analyzer = new Ps5ScreenAnalyzer();
        if (!analyzer.IsAvailable)
        {
            LogAutolaunch("Abort: WinRT English OCR engine unavailable.");
            return new OcrGameLaunchResult(
                OcrLaunchResultStatus.OcrUnavailable,
                "Windows English OCR pack is not available on this PC.");
        }

        var injector = new ChiakiInputInjector(chiakiProfileName, uiSyncContext);
        if (!injector.IsKeyboardEnabledInChiaki(chiakiProfileName))
        {
            LogAutolaunch("Abort: keyboard_enabled=false in chiaki-ng settings.");
            return new OcrGameLaunchResult(
                OcrLaunchResultStatus.OcrUnavailable,
                "Keyboard controller input is disabled in chiaki-ng settings.");
        }

        StreamBorderOverlayForm? overlay = null;
        UserInputShield? inputShield = null;
        var inputShieldArmed = false;
        var userTookOver = false;
        var lastKnownHwnd = IntPtr.Zero;

        void PostToUi(Action action)
        {
            if (SynchronizationContext.Current == uiSyncContext)
            {
                action();
            }
            else
            {
                uiSyncContext.Post(_ => action(), null);
            }
        }

        void ShowOverlay(Rectangle bounds, OverlayBorderStyle style, string msg, bool visible = true)
        {
            PostToUi(() =>
            {
                if (overlay is null || overlay.IsDisposed)
                {
                    overlay = new StreamBorderOverlayForm();
                }
                overlay.UpdateOverlay(bounds, style, msg, visible);
            });
        }

        void EngageInputShield()
        {
            inputShieldArmed = true;
            PostToUi(() =>
            {
                if (inputShield is null && !userTookOver)
                {
                    inputShield = new UserInputShield(maxLifetimeMs: 35000);
                }
            });
        }

        void ReleaseInputShield()
        {
            inputShieldArmed = false;
            PostToUi(() =>
            {
                try
                {
                    inputShield?.Dispose();
                    inputShield = null;
                }
                catch
                {
                    // Ignore hook teardown race.
                }
            });
        }

        void DestroyOverlayAndEnsureChiakiFocus(IntPtr chiakiHwnd)
        {
            inputShieldArmed = false;
            PostToUi(() =>
            {
                try
                {
                    inputShield?.Dispose();
                    inputShield = null;
                }
                catch
                {
                    // Ignore hook teardown race.
                }

                try
                {
                    overlay?.Close();
                    overlay?.Dispose();
                    overlay = null;
                }
                catch
                {
                    // Ignore overlay teardown race.
                }

                ChiakiInputInjector.EnsureChiakiHasFocus(chiakiHwnd);
            });
        }

        bool CheckTakeoverFlag()
        {
            if (userTookOver)
            {
                return true;
            }

            // Only monitor XInput controller takeover AFTER video arrived and autolauncher armed the shield,
            // so holding/releasing 'A' from clicking Launch inside KyChi never aborts autolauncher during connect!
            if (inputShield?.EscapePressed == true || (inputShieldArmed && injector.HasUserGamepadTakeoverOccurred()))
            {
                LogAutolaunch($"User takeover detected (Esc={inputShield?.EscapePressed == true}).");
                userTookOver = true;
                ReleaseInputShield();
                return true;
            }

            return false;
        }

        bool IsAborted(out OcrGameLaunchResult? abortResult)
        {
            if (CheckTakeoverFlag())
            {
                abortResult = new OcrGameLaunchResult(
                    OcrLaunchResultStatus.CancelledByUserEscape,
                    "Manual takeover — Controller is yours!");
                return true;
            }

            if (ct.IsCancellationRequested || SafeHasExited(chiakiProcess))
            {
                abortResult = new OcrGameLaunchResult(OcrLaunchResultStatus.StreamDidNotConnect, "Stream closed.");
                return true;
            }

            abortResult = null;
            return false;
        }

        async Task<OcrGameLaunchResult> HandleAbortWithVisualConfirmationAsync(
            OcrGameLaunchResult abortRes,
            IntPtr hwnd,
            Rectangle fallbackViewport)
        {
            ReleaseInputShield();
            if (abortRes.Status == OcrLaunchResultStatus.CancelledByUserEscape &&
                !ct.IsCancellationRequested &&
                !SafeHasExited(chiakiProcess))
            {
                Ps5ScreenAnalyzer.CaptureChiakiViewport(hwnd, out var vp)?.Dispose();
                var flashRect = vp.Width > 0 ? vp : fallbackViewport;
                await FlashBorderAndFinishAsync(
                    flashRect,
                    OverlayBorderStyle.HandoffAmber,
                    "Manual takeover — Controller is yours!",
                    ShowOverlay,
                    ct).ConfigureAwait(false);
            }

            return abortRes;
        }

        try
        {
            // 1. Wait for stream connection + decoded non-black video frames (do NOT lock PC input while console wakes!)
            var (readyHwnd, readyViewport) = await WaitForLiveStreamVideoAsync(
                chiakiProcess,
                pid,
                launchStartedAtUtc,
                preExistingLogs,
                ShowOverlay,
                ct).ConfigureAwait(false);

            lastKnownHwnd = readyHwnd;
            if (readyHwnd == IntPtr.Zero)
            {
                LogAutolaunch("WaitForLiveStreamVideoAsync ended without video.");
                return new OcrGameLaunchResult(
                    OcrLaunchResultStatus.StreamDidNotConnect,
                    "Stream ended or was aborted before video arrived.");
            }

            PostToUi(() => ChiakiInputInjector.EnsureChiakiHasFocus(readyHwnd));
            LogAutolaunch($"Live video confirmed: HWND=0x{readyHwnd:X}, Viewport={readyViewport}, FgPid={ChiakiInputInjector.GetCurrentForegroundProcessId()}");

            ShowOverlay(
                readyViewport,
                OverlayBorderStyle.NavigatingBlue,
                $"Connecting controller & syncing PS5 state for \"{targetGameName}\"...");

            // Give PS5 1.1s after first decoded frames to finish binding the virtual Remote Play controller
            await Task.Delay(1100, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested || SafeHasExited(chiakiProcess))
            {
                return new OcrGameLaunchResult(OcrLaunchResultStatus.StreamDidNotConnect, "Stream closed.");
            }

            // Refresh main HWND in case Qt recreated or resized its window entering fullscreen, ensure focus, and arm shield!
            var refreshedHwnd = ChiakiMonitorService.FindMainChiakiWindow(pid, out _);
            if (refreshedHwnd != IntPtr.Zero)
            {
                readyHwnd = refreshedHwnd;
                lastKnownHwnd = readyHwnd;
            }

            PostToUi(() => ChiakiInputInjector.EnsureChiakiHasFocus(readyHwnd));
            injector.ResetGamepadBaseline();
            EngageInputShield();
            LogAutolaunch($"Shield armed & baseline reset: HWND=0x{readyHwnd:X}, FgPid={ChiakiInputInjector.GetCurrentForegroundProcessId()}");

            // 2. Check for PS5 Passcode / Profile Picker blocker
            using (var initialFrame = Ps5ScreenAnalyzer.CaptureChiakiViewport(readyHwnd, out readyViewport))
            {
                if (initialFrame is not null && await analyzer.DetectLoginOrPasscodeBlockerAsync(initialFrame).ConfigureAwait(false))
                {
                    ReleaseInputShield();
                    await FlashBorderAndFinishAsync(
                        readyViewport,
                        OverlayBorderStyle.HandoffAmber,
                        "PS5 is waiting on login/passcode — Controller is yours",
                        ShowOverlay,
                        ct).ConfigureAwait(false);
                    return new OcrGameLaunchResult(
                        OcrLaunchResultStatus.BlockedByConsoleLoginPrompt,
                        "Console is waiting on user profile or passcode selection.");
                }
            }

            // 3. TIER 1: Verified Control Center -> Switcher Launch
            var switcherOpened = await OpenPs5SwitcherVerifiedAsync(
                chiakiProcess,
                readyHwnd,
                analyzer,
                injector,
                ShowOverlay,
                () => IsAborted(out _),
                targetGameName,
                LogAutolaunch,
                ct).ConfigureAwait(false);

            if (IsAborted(out var abortRes))
            {
                return await HandleAbortWithVisualConfirmationAsync(abortRes!, readyHwnd, readyViewport).ConfigureAwait(false);
            }

            if (switcherOpened)
            {
                LogAutolaunch("Tier 1: Switcher opened — scanning Switcher rows.");
                var switcherOutcome = await TryLaunchFromOpenSwitcherVerifiedAsync(
                    chiakiProcess,
                    readyHwnd,
                    analyzer,
                    injector,
                    targetGameName,
                    ShowOverlay,
                    () => IsAborted(out _),
                    ct).ConfigureAwait(false);

                if (switcherOutcome == SwitcherAttemptOutcome.LaunchedVerified)
                {
                    LogAutolaunch("Tier 1 SUCCESS: Launched from Switcher.");
                    ReleaseInputShield();
                    Ps5ScreenAnalyzer.CaptureChiakiViewport(readyHwnd, out readyViewport)?.Dispose();
                    await FlashBorderAndFinishAsync(
                        readyViewport,
                        OverlayBorderStyle.SuccessEmerald,
                        $"Launched \"{targetGameName}\" — Controller is yours!",
                        ShowOverlay,
                        ct).ConfigureAwait(false);

                    return new OcrGameLaunchResult(
                        OcrLaunchResultStatus.LaunchedFromSwitcher,
                        $"Launched {targetGameName} via PS5 Switcher.");
                }
            }

            if (IsAborted(out abortRes))
            {
                return await HandleAbortWithVisualConfirmationAsync(abortRes!, readyHwnd, readyViewport).ConfigureAwait(false);
            }

            // 4. TIER 2: Jump to PS5 Home Screen (Games tab verified + course-corrected!) & walk Home tiles
            LogAutolaunch("Tier 2: Entering WalkHomeCarouselOrEnterLibraryAsync.");
            var homeOutcome = await WalkHomeCarouselOrEnterLibraryAsync(
                chiakiProcess,
                readyHwnd,
                analyzer,
                injector,
                targetGameName,
                ShowOverlay,
                () => IsAborted(out _),
                LogAutolaunch,
                ct).ConfigureAwait(false);

            if (IsAborted(out abortRes))
            {
                return await HandleAbortWithVisualConfirmationAsync(abortRes!, readyHwnd, readyViewport).ConfigureAwait(false);
            }

            if (homeOutcome == HomeWalkOutcome.LaunchedTargetGame)
            {
                LogAutolaunch("Tier 2 SUCCESS: Launched from Home Screen.");
                ReleaseInputShield();
                Ps5ScreenAnalyzer.CaptureChiakiViewport(readyHwnd, out readyViewport)?.Dispose();
                await FlashBorderAndFinishAsync(
                    readyViewport,
                    OverlayBorderStyle.SuccessEmerald,
                    $"Launched \"{targetGameName}\" — Controller is yours!",
                    ShowOverlay,
                    ct).ConfigureAwait(false);

                return new OcrGameLaunchResult(
                    OcrLaunchResultStatus.LaunchedFromHome,
                    $"Launched {targetGameName} from PS5 Home Screen.");
            }

            // 5. TIER 3: Game Library -> Left Sidebar Search -> First Letter Only -> Shortlist Walk
            if (homeOutcome == HomeWalkOutcome.OpenedGameLibrary)
            {
                LogAutolaunch("Tier 3: Game Library opened — searching by first letter.");
                var launchedFromLib = await SearchLibraryByFirstLetterAndLaunchAsync(
                    chiakiProcess,
                    readyHwnd,
                    analyzer,
                    injector,
                    targetGameName,
                    ShowOverlay,
                    () => IsAborted(out _),
                    ct).ConfigureAwait(false);

                if (IsAborted(out abortRes))
                {
                    return await HandleAbortWithVisualConfirmationAsync(abortRes!, readyHwnd, readyViewport).ConfigureAwait(false);
                }

                ReleaseInputShield();
                Ps5ScreenAnalyzer.CaptureChiakiViewport(readyHwnd, out readyViewport)?.Dispose();

                if (launchedFromLib)
                {
                    LogAutolaunch("Tier 3 SUCCESS: Launched from Game Library Search.");
                    await FlashBorderAndFinishAsync(
                        readyViewport,
                        OverlayBorderStyle.SuccessEmerald,
                        $"Launched \"{targetGameName}\" — Controller is yours!",
                        ShowOverlay,
                        ct).ConfigureAwait(false);

                    return new OcrGameLaunchResult(
                        OcrLaunchResultStatus.LaunchedFromLibrarySearch,
                        $"Launched {targetGameName} from PS5 Game Library search.");
                }
            }

            LogAutolaunch($"Autolaunch fallback: homeOutcome={homeOutcome}");
            ReleaseInputShield();
            Ps5ScreenAnalyzer.CaptureChiakiViewport(readyHwnd, out readyViewport)?.Dispose();
            var finalFallbackMsg = homeOutcome == HomeWalkOutcome.FailedToReachHome
                ? "Could not navigate PS5 menu — Controller is yours"
                : $"\"{targetGameName}\" not found in Installed Library — Controller is yours";

            await FlashBorderAndFinishAsync(
                readyViewport,
                OverlayBorderStyle.HandoffAmber,
                finalFallbackMsg,
                ShowOverlay,
                ct).ConfigureAwait(false);

            return new OcrGameLaunchResult(
                OcrLaunchResultStatus.GameNotFoundOnConsole,
                $"{targetGameName} was not found on this console.");
        }
        catch (OperationCanceledException)
        {
            LogAutolaunch("Autolaunch cancelled by session CancellationToken.");
            return new OcrGameLaunchResult(OcrLaunchResultStatus.StreamDidNotConnect, "Session cancelled.");
        }
        catch (Exception ex)
        {
            LogAutolaunch($"Autolaunch exception: {ex.GetType().Name}: {ex.Message}");
            return new OcrGameLaunchResult(OcrLaunchResultStatus.StreamDidNotConnect, ex.Message);
        }
        finally
        {
            DestroyOverlayAndEnsureChiakiFocus(lastKnownHwnd);
        }
    }

    private enum SwitcherAttemptOutcome
    {
        NotPresentInSwitcher,
        LaunchedVerified
    }

    private enum HomeWalkOutcome
    {
        LaunchedTargetGame,
        OpenedGameLibrary,
        FailedToReachHome
    }

    private async Task<(IntPtr Hwnd, Rectangle Viewport)> WaitForLiveStreamVideoAsync(
        Process chiakiProcess,
        int targetPid,
        DateTimeOffset launchStartedAtUtc,
        HashSet<string>? preExistingLogs,
        Action<Rectangle, OverlayBorderStyle, string, bool> showOverlay,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var consecutiveVideoFrames = 0;

        while (sw.Elapsed < TimeSpan.FromSeconds(28) && !ct.IsCancellationRequested)
        {
            if (SafeHasExited(chiakiProcess))
            {
                return (IntPtr.Zero, Rectangle.Empty);
            }

            var hwnd = targetPid > 0
                ? ChiakiMonitorService.FindMainChiakiWindow(targetPid, out _)
                : IntPtr.Zero;
            if (hwnd != IntPtr.Zero && HasSessionConnectedInLog(launchStartedAtUtc, preExistingLogs))
            {
                using var frame = Ps5ScreenAnalyzer.CaptureChiakiViewport(hwnd, out var viewport);
                if (frame is not null)
                {
                    showOverlay(
                        viewport,
                        OverlayBorderStyle.NavigatingBlue,
                        "Stream connected — waiting for PS5 video frame...",
                        true);

                    if (Ps5ScreenAnalyzer.HasNonBlackVideoContent(frame))
                    {
                        consecutiveVideoFrames++;
                        if (consecutiveVideoFrames >= 2)
                        {
                            return (hwnd, viewport);
                        }
                    }
                    else
                    {
                        consecutiveVideoFrames = 0;
                    }
                }
            }

            await Task.Delay(320, ct).ConfigureAwait(false);
        }

        return (IntPtr.Zero, Rectangle.Empty);
    }

    /// <summary>
    /// Opens Control Center AND confirms via OCR that Control Center actually opened before pressing
    /// any directional buttons (preventing accidental Left/Right scrolling on Home or inside gameplay!).
    /// If Control Center opened over an active game with focus on the upper Activity Cards row, drops
    /// Down onto the bottom Control Center dock bar before walking to Switcher.
    /// </summary>
    private static async Task<bool> OpenPs5SwitcherVerifiedAsync(
        Process chiakiProcess,
        IntPtr hwnd,
        Ps5ScreenAnalyzer analyzer,
        ChiakiInputInjector injector,
        Action<Rectangle, OverlayBorderStyle, string, bool> showOverlay,
        Func<bool> isAborted,
        string targetGameName,
        Action<string> log,
        CancellationToken ct)
    {
        // Step A: Ensure Control Center (or Switcher itself) is actually open — up to 2 verified PS-tap attempts
        var controlCenterConfirmed = false;
        for (var psAttempt = 0; psAttempt < 2; psAttempt++)
        {
            if (SafeHasExited(chiakiProcess) || isAborted())
            {
                return false;
            }

            using (var beforeFrame = Ps5ScreenAnalyzer.CaptureChiakiViewport(hwnd, out var vp))
            {
                if (beforeFrame is not null)
                {
                    showOverlay(vp, OverlayBorderStyle.NavigatingBlue, $"Opening Control Center for \"{targetGameName}\"...", true);

                    var swCheck = await analyzer.AnalyzeSwitcherPanelAsync(beforeFrame).ConfigureAwait(false);
                    if (swCheck.IsSwitcherOpen)
                    {
                        return true;
                    }

                    var chrome = await analyzer.InspectHomeAndChromeStateAsync(beforeFrame).ConfigureAwait(false);
                    if (chrome.IsControlCenterOpen)
                    {
                        controlCenterConfirmed = true;
                        break;
                    }

                    // Course Correction: if scrolled down inside a Home card sub-view, tap Circle once first
                    if (chrome.IsHomeCardScrolledDown)
                    {
                        await injector.TapButtonAsync(hwnd, PsButtonAction.Circle, ct).ConfigureAwait(false);
                        await Task.Delay(450, ct).ConfigureAwait(false);
                    }
                }
            }

            // Single tap PS button (125ms hold) to summon Control Center
            var sentPs = await injector.TapButtonAsync(hwnd, PsButtonAction.Ps, ct).ConfigureAwait(false);
            log($"Tier 1 PS tap #{psAttempt + 1}: sent={sentPs}, fgPid={ChiakiInputInjector.GetCurrentForegroundProcessId()}");
            await Task.Delay(680, ct).ConfigureAwait(false);

            using (var afterFrame = Ps5ScreenAnalyzer.CaptureChiakiViewport(hwnd, out _))
            {
                if (afterFrame is not null)
                {
                    var swCheck = await analyzer.AnalyzeSwitcherPanelAsync(afterFrame).ConfigureAwait(false);
                    if (swCheck.IsSwitcherOpen)
                    {
                        return true;
                    }

                    var chrome = await analyzer.InspectHomeAndChromeStateAsync(afterFrame).ConfigureAwait(false);
                    if (chrome.IsControlCenterOpen)
                    {
                        controlCenterConfirmed = true;
                        break;
                    }
                }
            }
        }

        if (!controlCenterConfirmed)
        {
            return false;
        }

        // Step A.2: When Control Center opens over a running game, PS5 places initial focus on the upper
        // Activity Cards row rather than the bottom dock icons (so no dock tooltip keyword is visible yet).
        // Press Down (up to 2x) until a Control Center dock icon label ("Home", "Switcher", "Music", etc.) appears!
        for (var dropAttempt = 0; dropAttempt < 2; dropAttempt++)
        {
            if (SafeHasExited(chiakiProcess) || isAborted())
            {
                return false;
            }

            using var dockCheckFrame = Ps5ScreenAnalyzer.CaptureChiakiViewport(hwnd, out _);
            if (dockCheckFrame is null)
            {
                break;
            }

            var dockLabel = await analyzer.ReadControlCenterFocusedLabelAsync(dockCheckFrame).ConfigureAwait(false);
            if (Ps5ScreenAnalyzer.IsKnownControlCenterDockLabel(dockLabel))
            {
                break;
            }

            await injector.TapButtonAsync(hwnd, PsButtonAction.DpadDown, ct).ConfigureAwait(false);
            await Task.Delay(320, ct).ConfigureAwait(false);
        }

        // Step B: Walk Control Center dock icons ONLY while verifying Control Center stays open
        PsButtonAction[] dockSearchSteps =
        [
            PsButtonAction.DpadRight,
            PsButtonAction.DpadRight,
            PsButtonAction.DpadRight,
            PsButtonAction.DpadLeft,
            PsButtonAction.DpadLeft,
            PsButtonAction.DpadLeft,
            PsButtonAction.DpadLeft,
            PsButtonAction.DpadLeft
        ];

        for (var idx = 0; idx <= dockSearchSteps.Length; idx++)
        {
            if (SafeHasExited(chiakiProcess) || isAborted())
            {
                return false;
            }

            using (var frame = Ps5ScreenAnalyzer.CaptureChiakiViewport(hwnd, out var vp))
            {
                if (frame is not null)
                {
                    var swCheck = await analyzer.AnalyzeSwitcherPanelAsync(frame).ConfigureAwait(false);
                    if (swCheck.IsSwitcherOpen)
                    {
                        return true;
                    }

                    var chrome = await analyzer.InspectHomeAndChromeStateAsync(frame).ConfigureAwait(false);
                    if (chrome.IsHomeTopRow)
                    {
                        // Course Correction: Control Center dismissed back to Home -> abort dock stepping cleanly
                        return false;
                    }

                    showOverlay(
                        vp,
                        OverlayBorderStyle.NavigatingBlue,
                        $"Locating Switcher icon ({(string.IsNullOrWhiteSpace(chrome.ControlCenterDockLabel) ? "..." : chrome.ControlCenterDockLabel)})...",
                        true);

                    if (Ps5ScreenAnalyzer.FuzzyTitleScore("Switcher", chrome.ControlCenterDockLabel) >= 0.75 ||
                        chrome.ControlCenterDockLabel.Contains("Switcher", StringComparison.OrdinalIgnoreCase))
                    {
                        await injector.TapButtonAsync(hwnd, PsButtonAction.Cross, ct).ConfigureAwait(false);
                        await Task.Delay(520, ct).ConfigureAwait(false);

                        using var verifyFrame = Ps5ScreenAnalyzer.CaptureChiakiViewport(hwnd, out _);
                        if (verifyFrame is not null)
                        {
                            var verifySw = await analyzer.AnalyzeSwitcherPanelAsync(verifyFrame).ConfigureAwait(false);
                            if (verifySw.IsSwitcherOpen)
                            {
                                return true;
                            }

                            // Course Correction: wrong Control Center card opened -> tap Circle to return to dock!
                            await injector.TapButtonAsync(hwnd, PsButtonAction.Circle, ct).ConfigureAwait(false);
                            await Task.Delay(380, ct).ConfigureAwait(false);
                        }
                    }
                }
            }

            if (idx < dockSearchSteps.Length)
            {
                await injector.TapButtonAsync(hwnd, dockSearchSteps[idx], ct).ConfigureAwait(false);
                await Task.Delay(280, ct).ConfigureAwait(false);
            }
        }

        return false;
    }

    private static async Task<SwitcherAttemptOutcome> TryLaunchFromOpenSwitcherVerifiedAsync(
        Process chiakiProcess,
        IntPtr hwnd,
        Ps5ScreenAnalyzer analyzer,
        ChiakiInputInjector injector,
        string targetGameName,
        Action<Rectangle, OverlayBorderStyle, string, bool> showOverlay,
        Func<bool> isAborted,
        CancellationToken ct)
    {
        for (var step = 0; step < 9; step++)
        {
            if (SafeHasExited(chiakiProcess) || isAborted())
            {
                return SwitcherAttemptOutcome.NotPresentInSwitcher;
            }

            using var frame = Ps5ScreenAnalyzer.CaptureChiakiViewport(hwnd, out var vp);
            if (frame is null)
            {
                return SwitcherAttemptOutcome.NotPresentInSwitcher;
            }

            // Course Correction: if an unintended flyout was open before reaching our row, close flyout with Circle
            var strayFlyout = await analyzer.AnalyzeSwitcherFlyoutAsync(frame).ConfigureAwait(false);
            var panel = await analyzer.AnalyzeSwitcherPanelAsync(frame).ConfigureAwait(false);
            if (!panel.IsSwitcherOpen || panel.GameAndAppRows.Count == 0)
            {
                return SwitcherAttemptOutcome.NotPresentInSwitcher;
            }

            var bestRowIdx = -1;
            var bestScore = 0.0;
            for (var i = 0; i < panel.GameAndAppRows.Count; i++)
            {
                var score = Ps5ScreenAnalyzer.FuzzyTitleScore(targetGameName, panel.GameAndAppRows[i].Text);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestRowIdx = i;
                }
            }

            if (bestRowIdx < 0 || bestScore < 0.72)
            {
                // Game genuinely not in Switcher -> proceed to Tier 2
                return SwitcherAttemptOutcome.NotPresentInSwitcher;
            }

            var currentFocusIdx = panel.HighlightedRowIndex >= 0 ? panel.HighlightedRowIndex : 0;

            if (strayFlyout.IsFlyoutVisible && currentFocusIdx != bestRowIdx)
            {
                await injector.TapButtonAsync(hwnd, PsButtonAction.Circle, ct).ConfigureAwait(false);
                await Task.Delay(320, ct).ConfigureAwait(false);
                continue;
            }

            if (currentFocusIdx == bestRowIdx)
            {
                showOverlay(
                    vp,
                    OverlayBorderStyle.NavigatingBlue,
                    $"Matched \"{panel.GameAndAppRows[bestRowIdx].Text}\" in Switcher — Launching...",
                    true);

                if (!strayFlyout.IsFlyoutVisible)
                {
                    await injector.TapButtonAsync(hwnd, PsButtonAction.Cross, ct).ConfigureAwait(false);
                    await Task.Delay(500, ct).ConfigureAwait(false);
                }

                var confirmed = await ConfirmFlyoutAndVerifyGameEnteredAsync(
                    chiakiProcess,
                    hwnd,
                    analyzer,
                    injector,
                    isAborted,
                    ct).ConfigureAwait(false);

                if (confirmed)
                {
                    return SwitcherAttemptOutcome.LaunchedVerified;
                }
            }

            var moveDir = currentFocusIdx < bestRowIdx ? PsButtonAction.DpadDown : PsButtonAction.DpadUp;
            await injector.TapButtonAsync(hwnd, moveDir, ct).ConfigureAwait(false);
            await Task.Delay(290, ct).ConfigureAwait(false);
        }

        return SwitcherAttemptOutcome.NotPresentInSwitcher;
    }

    private static async Task<bool> ConfirmFlyoutAndVerifyGameEnteredAsync(
        Process chiakiProcess,
        IntPtr hwnd,
        Ps5ScreenAnalyzer analyzer,
        ChiakiInputInjector injector,
        Func<bool> isAborted,
        CancellationToken ct)
    {
        if (SafeHasExited(chiakiProcess) || isAborted())
        {
            return false;
        }

        using (var postClickFrame = Ps5ScreenAnalyzer.CaptureChiakiViewport(hwnd, out _))
        {
            if (postClickFrame is not null)
            {
                var flyout = await analyzer.AnalyzeSwitcherFlyoutAsync(postClickFrame).ConfigureAwait(false);
                if (flyout.IsFlyoutVisible)
                {
                    for (var fixAttempt = 0; fixAttempt < 3 && !flyout.IsSafeLaunchHighlighted; fixAttempt++)
                    {
                        if (!flyout.HasSafeLaunchOrResumeOption)
                        {
                            return false;
                        }

                        await injector.TapButtonAsync(hwnd, PsButtonAction.DpadUp, ct).ConfigureAwait(false);
                        await Task.Delay(260, ct).ConfigureAwait(false);

                        using var recheck = Ps5ScreenAnalyzer.CaptureChiakiViewport(hwnd, out _);
                        if (recheck is null)
                        {
                            return false;
                        }
                        flyout = await analyzer.AnalyzeSwitcherFlyoutAsync(recheck).ConfigureAwait(false);
                    }

                    if (!flyout.IsSafeLaunchHighlighted)
                    {
                        return false;
                    }

                    await injector.TapButtonAsync(hwnd, PsButtonAction.Cross, ct).ConfigureAwait(false);
                    await Task.Delay(620, ct).ConfigureAwait(false);
                }
            }
        }

        // Handle "Close current game or app... [OK]" confirmation dialog when switching from another active game
        using (var dialogFrame = Ps5ScreenAnalyzer.CaptureChiakiViewport(hwnd, out _))
        {
            if (dialogFrame is not null)
            {
                var (isClosePrompt, isOkPresent) = await analyzer.AnalyzeCloseCurrentGameDialogAsync(dialogFrame).ConfigureAwait(false);
                if (isClosePrompt && isOkPresent && !isAborted())
                {
                    await injector.TapButtonAsync(hwnd, PsButtonAction.Cross, ct).ConfigureAwait(false);
                    await Task.Delay(650, ct).ConfigureAwait(false);
                }
            }
        }

        // Confirm Switcher actually closed into gameplay/launch screen!
        using var finalVerify = Ps5ScreenAnalyzer.CaptureChiakiViewport(hwnd, out _);
        if (finalVerify is null)
        {
            return true;
        }

        var stillOpen = await analyzer.AnalyzeSwitcherPanelAsync(finalVerify).ConfigureAwait(false);
        return !stillOpen.IsSwitcherOpen;
    }

    /// <summary>
    /// Tier 2: Jumps deterministically to PS5 Home Screen Games tab (verifying Top-Left "Games | Media" +
    /// Top-Right Clock, auto-fixing Media tab via L1 and Scrolled-Down Card view via Circle) and walks
    /// rightward across Home tiles until either launching targetGameName or opening Game Library at the end!
    /// </summary>
    private static async Task<HomeWalkOutcome> WalkHomeCarouselOrEnterLibraryAsync(
        Process chiakiProcess,
        IntPtr hwnd,
        Ps5ScreenAnalyzer analyzer,
        ChiakiInputInjector injector,
        string targetGameName,
        Action<Rectangle, OverlayBorderStyle, string, bool> showOverlay,
        Func<bool> isAborted,
        Action<string> log,
        CancellationToken ct)
    {
        // Step A: Reach verified Home Top Row on the "Games" tab (2 fast verified attempts)
        var onVerifiedGamesHome = false;
        for (var homeAttempt = 0; homeAttempt < 2; homeAttempt++)
        {
            if (SafeHasExited(chiakiProcess) || isAborted())
            {
                return HomeWalkOutcome.FailedToReachHome;
            }

            // Hold PS button 1250ms to jump straight to Home Screen
            var sentHoldPs = await injector.HoldButtonAsync(hwnd, PsButtonAction.Ps, holdDurationMs: 1250, ct).ConfigureAwait(false);
            log($"Tier 2 Hold-PS #{homeAttempt + 1}: sent={sentHoldPs}, fgPid={ChiakiInputInjector.GetCurrentForegroundProcessId()}");
            await Task.Delay(850, ct).ConfigureAwait(false);

            using var frame = Ps5ScreenAnalyzer.CaptureChiakiViewport(hwnd, out var vp);
            if (frame is null)
            {
                continue;
            }

            var chrome = await analyzer.InspectHomeAndChromeStateAsync(frame).ConfigureAwait(false);

            // Course Correction 1: If Switcher/Control Center stayed open, tap Circle once then re-check
            if (chrome.IsControlCenterOpen)
            {
                await injector.TapButtonAsync(hwnd, PsButtonAction.Circle, ct).ConfigureAwait(false);
                await Task.Delay(450, ct).ConfigureAwait(false);
                using var retryFrame = Ps5ScreenAnalyzer.CaptureChiakiViewport(hwnd, out _);
                if (retryFrame is not null)
                {
                    chrome = await analyzer.InspectHomeAndChromeStateAsync(retryFrame).ConfigureAwait(false);
                }
            }

            // Course Correction 2: If scrolled down inside a card sub-view (Trophies/Activities), tap Circle to pop up to Home row
            if (chrome.IsHomeCardScrolledDown)
            {
                showOverlay(vp, OverlayBorderStyle.NavigatingBlue, "Course-correcting back up to Home row...", true);
                await injector.TapButtonAsync(hwnd, PsButtonAction.Circle, ct).ConfigureAwait(false);
                await Task.Delay(480, ct).ConfigureAwait(false);
                using var retryFrame = Ps5ScreenAnalyzer.CaptureChiakiViewport(hwnd, out _);
                if (retryFrame is not null)
                {
                    chrome = await analyzer.InspectHomeAndChromeStateAsync(retryFrame).ConfigureAwait(false);
                }
            }

            // Course Correction 3: If Home opened on the "Media" tab instead of "Games", tap L1 to switch to "Games"!
            if (chrome.HasGamesMediaTabs && chrome.ActiveHomeTab == Ps5HomeTab.Media)
            {
                showOverlay(vp, OverlayBorderStyle.NavigatingBlue, "Switching from Media tab to Games tab...", true);
                await injector.TapButtonAsync(hwnd, PsButtonAction.L1, ct).ConfigureAwait(false);
                await Task.Delay(480, ct).ConfigureAwait(false);
                using var retryFrame = Ps5ScreenAnalyzer.CaptureChiakiViewport(hwnd, out _);
                if (retryFrame is not null)
                {
                    chrome = await analyzer.InspectHomeAndChromeStateAsync(retryFrame).ConfigureAwait(false);
                }
            }

            if (chrome.IsHomeTopRow || chrome.HasGamesMediaTabs)
            {
                onVerifiedGamesHome = true;
                break;
            }
        }

        if (!onVerifiedGamesHome)
        {
            return HomeWalkOutcome.FailedToReachHome;
        }

        // Step B: Walk rightward across Home tiles (up to 13 tiles to reach "Game Library" at far right)
        for (var tile = 0; tile < 14; tile++)
        {
            if (SafeHasExited(chiakiProcess) || isAborted())
            {
                return HomeWalkOutcome.FailedToReachHome;
            }

            using (var frame = Ps5ScreenAnalyzer.CaptureChiakiViewport(hwnd, out var vp))
            {
                if (frame is not null)
                {
                    var chrome = await analyzer.InspectHomeAndChromeStateAsync(frame).ConfigureAwait(false);

                    // Course Correction during walk: if accidentally scrolled down into a card's sub-page!
                    if (chrome.IsHomeCardScrolledDown)
                    {
                        if (!string.IsNullOrWhiteSpace(chrome.ScrolledDownCardTitle) &&
                            Ps5ScreenAnalyzer.FuzzyTitleScore(targetGameName, chrome.ScrolledDownCardTitle) >= 0.78)
                        {
                            // We're actually on the target game's card! Pop up with Circle and press Cross!
                            await injector.TapButtonAsync(hwnd, PsButtonAction.Circle, ct).ConfigureAwait(false);
                            await Task.Delay(420, ct).ConfigureAwait(false);
                            await injector.TapButtonAsync(hwnd, PsButtonAction.Cross, ct).ConfigureAwait(false);
                            await Task.Delay(550, ct).ConfigureAwait(false);
                            await HandleOptionalCloseCurrentGamePromptAsync(hwnd, analyzer, injector, isAborted, ct).ConfigureAwait(false);
                            return HomeWalkOutcome.LaunchedTargetGame;
                        }

                        await injector.TapButtonAsync(hwnd, PsButtonAction.Circle, ct).ConfigureAwait(false);
                        await Task.Delay(420, ct).ConfigureAwait(false);
                        continue;
                    }

                    // Course Correction during walk: if drifted onto Media tab, tap L1
                    if (chrome.HasGamesMediaTabs && chrome.ActiveHomeTab == Ps5HomeTab.Media)
                    {
                        await injector.TapButtonAsync(hwnd, PsButtonAction.L1, ct).ConfigureAwait(false);
                        await Task.Delay(420, ct).ConfigureAwait(false);
                        continue;
                    }

                    showOverlay(
                        vp,
                        OverlayBorderStyle.NavigatingBlue,
                        $"Scanning Home Row ({tile + 1}) for \"{targetGameName}\"...",
                        true);

                    var heroLines = await analyzer.ReadHomeHoveredTitleLinesAsync(frame).ConfigureAwait(false);

                    // Check if hovered tile matches our target game
                    if (heroLines.Any(l => Ps5ScreenAnalyzer.FuzzyTitleScore(targetGameName, l.Text) >= 0.78))
                    {
                        showOverlay(vp, OverlayBorderStyle.NavigatingBlue, $"Matched \"{targetGameName}\" on Home — Launching...", true);
                        await injector.TapButtonAsync(hwnd, PsButtonAction.Cross, ct).ConfigureAwait(false);
                        await Task.Delay(620, ct).ConfigureAwait(false);
                        await HandleOptionalCloseCurrentGamePromptAsync(hwnd, analyzer, injector, isAborted, ct).ConfigureAwait(false);

                        // Verify we actually left Home Top Row (or clicked Play Game if a sub-hub opened)
                        using var checkLaunch = Ps5ScreenAnalyzer.CaptureChiakiViewport(hwnd, out _);
                        if (checkLaunch is not null)
                        {
                            var postChrome = await analyzer.InspectHomeAndChromeStateAsync(checkLaunch).ConfigureAwait(false);
                            if (postChrome.IsHomeCardScrolledDown)
                            {
                                // Game Hub opened with "Play Game" / "Resume" highlighted by default -> press Cross once more!
                                await injector.TapButtonAsync(hwnd, PsButtonAction.Cross, ct).ConfigureAwait(false);
                                await Task.Delay(550, ct).ConfigureAwait(false);
                                await HandleOptionalCloseCurrentGamePromptAsync(hwnd, analyzer, injector, isAborted, ct).ConfigureAwait(false);
                            }
                        }

                        return HomeWalkOutcome.LaunchedTargetGame;
                    }

                    // Check if we reached "Game Library" at the far right of the PS5 Home row!
                    if (tile >= 2 && heroLines.Any(l => Ps5ScreenAnalyzer.FuzzyTitleScore("Game Library", l.Text) >= 0.80))
                    {
                        showOverlay(vp, OverlayBorderStyle.NavigatingBlue, $"Opening Game Library for \"{targetGameName}\"...", true);
                        await injector.TapButtonAsync(hwnd, PsButtonAction.Cross, ct).ConfigureAwait(false);
                        await Task.Delay(750, ct).ConfigureAwait(false);

                        using var libCheckFrame = Ps5ScreenAnalyzer.CaptureChiakiViewport(hwnd, out _);
                        if (libCheckFrame is not null)
                        {
                            var libState = await analyzer.InspectGameLibraryStateAsync(libCheckFrame).ConfigureAwait(false);
                            if (libState.IsLibraryOpen)
                            {
                                return HomeWalkOutcome.OpenedGameLibrary;
                            }
                        }
                    }
                }
            }

            await injector.TapButtonAsync(hwnd, PsButtonAction.DpadRight, ct).ConfigureAwait(false);
            await Task.Delay(320, ct).ConfigureAwait(false);
        }

        return HomeWalkOutcome.FailedToReachHome;
    }

    /// <summary>
    /// Tier 3 (exact 6-screenshot verified PS5 flow):
    /// 1) Initial Game Library ("Installed" tab) -> Press LEFT ONCE to enter sidebar.
    /// 2) Verify "Search" vs "Sort" (sidebar remembers last selected); navigate UP/DOWN if needed until Search is active.
    /// 3) Press CROSS ONCE to open OSK search.
    /// 4) Walk D-Pad closed-loop to FIRST LETTER of game (verified via 44-cell OSK focus border detector) &amp; press CROSS ONCE to type.
    /// 5) Press CIRCLE ONCE to collapse OSK (focus remains on Search input bar).
    /// 6) Press DOWN ONCE into filtered shortlist -> open candidate tile with CROSS -> verify Title Page matches game
    ///    AND "Play Game" solid-white pill is actively selected -> press CROSS ONCE to play! (Course-corrects with CIRCLE -> RIGHT/DOWN if tile didn't match.)
    /// </summary>
    private static async Task<bool> SearchLibraryByFirstLetterAndLaunchAsync(
        Process chiakiProcess,
        IntPtr hwnd,
        Ps5ScreenAnalyzer analyzer,
        ChiakiInputInjector injector,
        string targetGameName,
        Action<Rectangle, OverlayBorderStyle, string, bool> showOverlay,
        Func<bool> isAborted,
        CancellationToken ct)
    {
        var firstChar = Ps5ScreenAnalyzer.GetFirstSearchCharacter(targetGameName);
        var targetKeyCoord = firstChar is not null ? Ps5ScreenAnalyzer.LookupQwertyCoord(firstChar.Value) : null;
        if (targetKeyCoord is null || firstChar is null)
        {
            return false;
        }

        // 1. Press LEFT ONCE from Tile (0,0) to select left sidebar
        await injector.TapButtonAsync(hwnd, PsButtonAction.DpadLeft, ct).ConfigureAwait(false);
        await Task.Delay(420, ct).ConfigureAwait(false);

        // 2. Verify "Search" icon is selected in sidebar (remembers last selected between Search & Sort!)
        for (var sideStep = 0; sideStep < 3; sideStep++)
        {
            if (SafeHasExited(chiakiProcess) || isAborted())
            {
                return false;
            }

            using var sideFrame = Ps5ScreenAnalyzer.CaptureChiakiViewport(hwnd, out var vp);
            if (sideFrame is not null)
            {
                showOverlay(vp, OverlayBorderStyle.NavigatingBlue, "Selecting Game Library Search...", true);
                var libState = await analyzer.InspectGameLibraryStateAsync(sideFrame).ConfigureAwait(false);
                if (libState.IsSidebarSearchSelected)
                {
                    break;
                }

                // Move Up toward top Search magnifying glass icon
                await injector.TapButtonAsync(hwnd, PsButtonAction.DpadUp, ct).ConfigureAwait(false);
                await Task.Delay(340, ct).ConfigureAwait(false);
            }
        }

        // 3. Press CROSS ONCE to open OSK search & verify OSK opened
        var oskOpened = false;
        for (var openTry = 0; openTry < 2 && !oskOpened; openTry++)
        {
            await injector.TapButtonAsync(hwnd, PsButtonAction.Cross, ct).ConfigureAwait(false);
            await Task.Delay(620, ct).ConfigureAwait(false);

            using var oskProbe = Ps5ScreenAnalyzer.CaptureChiakiViewport(hwnd, out _);
            if (oskProbe is not null)
            {
                var oskState = await analyzer.InspectOnScreenKeyboardAsync(oskProbe).ConfigureAwait(false);
                oskOpened = oskState.IsOskOpen;
                if (!oskOpened && openTry == 0)
                {
                    // Course Correction: if Sort menu opened instead of Search OSK, close with Circle and press Up once
                    await injector.TapButtonAsync(hwnd, PsButtonAction.Circle, ct).ConfigureAwait(false);
                    await Task.Delay(380, ct).ConfigureAwait(false);
                    await injector.TapButtonAsync(hwnd, PsButtonAction.DpadUp, ct).ConfigureAwait(false);
                    await Task.Delay(320, ct).ConfigureAwait(false);
                }
            }
        }

        if (!oskOpened)
        {
            return false;
        }

        // 4. Navigate OSK to FIRST LETTER ONLY (closed-loop 44-cell perimeter tracker) and press CROSS ONCE to type
        var curRow = 2; // Default PS5 OSK start is 'G' (Row 2, Col 4)
        var curCol = 4;
        var typedLetter = false;

        for (var keyStep = 0; keyStep < 16; keyStep++)
        {
            if (SafeHasExited(chiakiProcess) || isAborted())
            {
                return false;
            }

            using var oskFrame = Ps5ScreenAnalyzer.CaptureChiakiViewport(hwnd, out var vp);
            if (oskFrame is not null)
            {
                showOverlay(
                    vp,
                    OverlayBorderStyle.NavigatingBlue,
                    $"Typing '{char.ToUpperInvariant(firstChar.Value)}' in Library Search...",
                    true);

                var oskState = await analyzer.InspectOnScreenKeyboardAsync(oskFrame).ConfigureAwait(false);
                if (oskState.HighlightedKey is not null)
                {
                    curRow = oskState.HighlightedKey.Row;
                    curCol = oskState.HighlightedKey.Col;
                }
            }

            if (curRow == targetKeyCoord.Row && curCol == targetKeyCoord.Col)
            {
                await injector.TapButtonAsync(hwnd, PsButtonAction.Cross, ct).ConfigureAwait(false);
                await Task.Delay(400, ct).ConfigureAwait(false);
                typedLetter = true;
                break;
            }

            if (curRow != targetKeyCoord.Row)
            {
                var vDir = curRow < targetKeyCoord.Row ? PsButtonAction.DpadDown : PsButtonAction.DpadUp;
                await injector.TapButtonAsync(hwnd, vDir, ct).ConfigureAwait(false);
                curRow += curRow < targetKeyCoord.Row ? 1 : -1;
            }
            else
            {
                var hDir = curCol < targetKeyCoord.Col ? PsButtonAction.DpadRight : PsButtonAction.DpadLeft;
                await injector.TapButtonAsync(hwnd, hDir, ct).ConfigureAwait(false);
                curCol += curCol < targetKeyCoord.Col ? 1 : -1;
            }

            await Task.Delay(230, ct).ConfigureAwait(false);
        }

        if (!typedLetter)
        {
            return false;
        }

        // 5. Press CIRCLE ONCE to collapse OSK (focus stays on the Search input bar!)
        await injector.TapButtonAsync(hwnd, PsButtonAction.Circle, ct).ConfigureAwait(false);
        await Task.Delay(520, ct).ConfigureAwait(false);

        using (var collapseCheck = Ps5ScreenAnalyzer.CaptureChiakiViewport(hwnd, out _))
        {
            if (collapseCheck is not null)
            {
                var stillOsk = await analyzer.InspectOnScreenKeyboardAsync(collapseCheck).ConfigureAwait(false);
                if (stillOsk.IsOskOpen)
                {
                    await injector.TapButtonAsync(hwnd, PsButtonAction.Circle, ct).ConfigureAwait(false);
                    await Task.Delay(450, ct).ConfigureAwait(false);
                }
            }
        }

        // 6. Press DOWN ONCE from Search input bar onto Shortlist Tile #0
        await injector.TapButtonAsync(hwnd, PsButtonAction.DpadDown, ct).ConfigureAwait(false);
        await Task.Delay(420, ct).ConfigureAwait(false);

        // Walk up to 10 shortlist tiles (5 columns per row, plus USB extended storage row below if present)
        string? previousSeenTitle = null;
        var colInRow = 0;

        for (var attempt = 0; attempt < 10; attempt++)
        {
            if (SafeHasExited(chiakiProcess) || isAborted())
            {
                return false;
            }

            using (var gridFrame = Ps5ScreenAnalyzer.CaptureChiakiViewport(hwnd, out var vp))
            {
                if (gridFrame is not null)
                {
                    showOverlay(
                        vp,
                        OverlayBorderStyle.NavigatingBlue,
                        $"Checking filtered library item {attempt + 1} for \"{targetGameName}\"...",
                        true);
                }
            }

            // Open Game Library Title Page (safe in-UI detail view — Image 6!)
            await injector.TapButtonAsync(hwnd, PsButtonAction.Cross, ct).ConfigureAwait(false);
            await Task.Delay(680, ct).ConfigureAwait(false);

            using var pageFrame = Ps5ScreenAnalyzer.CaptureChiakiViewport(hwnd, out var vp2);
            if (pageFrame is null)
            {
                return false;
            }

            var titlePage = await analyzer.InspectLibraryTitlePageAsync(pageFrame).ConfigureAwait(false);
            if (titlePage.IsTitlePageOpen && !string.IsNullOrWhiteSpace(titlePage.TitleText))
            {
                // Verify title match AND presence + active white-pill selection of "Play Game"
                if (Ps5ScreenAnalyzer.FuzzyTitleScore(targetGameName, titlePage.TitleText) >= 0.76)
                {
                    if (!titlePage.HasPlayGameButton || !titlePage.IsPlayGameActivelySelected)
                    {
                        // Not playable / not installed (e.g. Download or Stream selected instead of Play Game)
                        return false;
                    }

                    showOverlay(
                        vp2,
                        OverlayBorderStyle.NavigatingBlue,
                        $"Verified \"{titlePage.TitleText}\" & Play Game active — Launching!",
                        true);

                    // Press CROSS ONCE on active "Play Game" pill to launch!
                    await injector.TapButtonAsync(hwnd, PsButtonAction.Cross, ct).ConfigureAwait(false);
                    await Task.Delay(650, ct).ConfigureAwait(false);
                    await HandleOptionalCloseCurrentGamePromptAsync(hwnd, analyzer, injector, isAborted, ct).ConfigureAwait(false);
                    return true;
                }

                var hitEndOfShortRow = previousSeenTitle is not null &&
                    string.Equals(previousSeenTitle, titlePage.TitleText, StringComparison.OrdinalIgnoreCase);

                previousSeenTitle = titlePage.TitleText;

                // Course Correction: wrong shortlist title page -> press CIRCLE ONCE to return to shortlist tile
                await injector.TapButtonAsync(hwnd, PsButtonAction.Circle, ct).ConfigureAwait(false);
                await Task.Delay(520, ct).ConfigureAwait(false);

                if (hitEndOfShortRow || colInRow >= 4)
                {
                    // Reached right edge of Console storage row -> drop Down into next row / USB extended storage row and reset Left to col 0
                    for (var back = 0; back < colInRow; back++)
                    {
                        await injector.TapButtonAsync(hwnd, PsButtonAction.DpadLeft, ct).ConfigureAwait(false);
                        await Task.Delay(170, ct).ConfigureAwait(false);
                    }
                    await injector.TapButtonAsync(hwnd, PsButtonAction.DpadDown, ct).ConfigureAwait(false);
                    await Task.Delay(320, ct).ConfigureAwait(false);
                    colInRow = 0;
                    previousSeenTitle = null;
                }
                else
                {
                    await injector.TapButtonAsync(hwnd, PsButtonAction.DpadRight, ct).ConfigureAwait(false);
                    await Task.Delay(300, ct).ConfigureAwait(false);
                    colInRow++;
                }
            }
            else
            {
                // System tile (e.g. Media Gallery / Remote Play) opened instead of a Game Title Page -> back out with Circle and step Right
                await injector.TapButtonAsync(hwnd, PsButtonAction.Circle, ct).ConfigureAwait(false);
                await Task.Delay(480, ct).ConfigureAwait(false);
                await injector.TapButtonAsync(hwnd, PsButtonAction.DpadRight, ct).ConfigureAwait(false);
                await Task.Delay(300, ct).ConfigureAwait(false);
                colInRow++;
            }
        }

        return false;
    }

    private static async Task HandleOptionalCloseCurrentGamePromptAsync(
        IntPtr hwnd,
        Ps5ScreenAnalyzer analyzer,
        ChiakiInputInjector injector,
        Func<bool> isAborted,
        CancellationToken ct)
    {
        using var dialogFrame = Ps5ScreenAnalyzer.CaptureChiakiViewport(hwnd, out _);
        if (dialogFrame is not null)
        {
            var (isClosePrompt, isOkPresent) = await analyzer.AnalyzeCloseCurrentGameDialogAsync(dialogFrame).ConfigureAwait(false);
            if (isClosePrompt && isOkPresent && !isAborted())
            {
                await injector.TapButtonAsync(hwnd, PsButtonAction.Cross, ct).ConfigureAwait(false);
                await Task.Delay(500, ct).ConfigureAwait(false);
            }
        }
    }

    private static async Task FlashBorderAndFinishAsync(
        Rectangle viewport,
        OverlayBorderStyle style,
        string message,
        Action<Rectangle, OverlayBorderStyle, string, bool> showOverlay,
        CancellationToken ct)
    {
        if (viewport.Width <= 0 || viewport.Height <= 0)
        {
            return;
        }

        showOverlay(viewport, style, message, true);
        await Task.Delay(260, ct).ConfigureAwait(false);
        showOverlay(viewport, style, message, false);
        await Task.Delay(130, ct).ConfigureAwait(false);
        showOverlay(viewport, style, message, true);
        await Task.Delay(650, ct).ConfigureAwait(false);
    }

    private static bool SafeHasExited(Process proc)
    {
        try
        {
            return proc.HasExited;
        }
        catch
        {
            return true;
        }
    }

    private static int SafeGetProcessId(Process proc)
    {
        try
        {
            return proc.Id;
        }
        catch
        {
            return 0;
        }
    }

    private void LogAutolaunch(string message) => LogAutolaunch(message, resetIfLarge: false);

    private void LogAutolaunch(string message, bool resetIfLarge)
    {
        try
        {
            var dir = Path.GetDirectoryName(_autolauncherTraceLogPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            if (resetIfLarge && File.Exists(_autolauncherTraceLogPath))
            {
                var info = new FileInfo(_autolauncherTraceLogPath);
                if (info.Length > 131072)
                {
                    File.WriteAllText(_autolauncherTraceLogPath, string.Empty);
                }
            }

            var line = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}{Environment.NewLine}";
            File.AppendAllText(_autolauncherTraceLogPath, line);
        }
        catch
        {
            // Never fail autolauncher due to trace log I/O.
        }
    }

    private bool HasSessionConnectedInLog(DateTimeOffset startedAtUtc, HashSet<string>? preExistingLogs)
    {
        try
        {
            if (!Directory.Exists(_chiakiLogDirectory))
            {
                return false;
            }

            var threshold = startedAtUtc.UtcDateTime.AddSeconds(-2);
            var latest = Directory.EnumerateFiles(_chiakiLogDirectory, "chiaki_session_*.log")
                .Select(Path.GetFullPath)
                .Where(fullPath => preExistingLogs is null || !preExistingLogs.Contains(fullPath))
                .Select(fullPath => new FileInfo(fullPath))
                .Where(fi => fi.Exists && fi.CreationTimeUtc >= threshold)
                .OrderByDescending(fi => fi.CreationTimeUtc)
                .FirstOrDefault();

            if (latest is null || latest.Length == 0)
            {
                return false;
            }

            using var fs = new FileStream(latest.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var readLen = (int)Math.Min(262144, fs.Length);
            if (fs.Length > readLen)
            {
                fs.Seek(-readLen, SeekOrigin.End);
            }
            var buf = new byte[readLen];
            var total = fs.Read(buf, 0, readLen);
            var content = Encoding.UTF8.GetString(buf, 0, total);

            var lastBangIdx = content.LastIndexOf("StreamConnection successfully received bang", StringComparison.OrdinalIgnoreCase);
            var lastStreamInfoIdx = content.LastIndexOf("StreamConnection successfully received streaminfo", StringComparison.OrdinalIgnoreCase);
            var lastConnectMarker = Math.Max(lastBangIdx, lastStreamInfoIdx);
            if (lastConnectMarker < 0)
            {
                return false;
            }

            var lastDisconnectIdx = content.LastIndexOf("StreamConnection is disconnecting", StringComparison.OrdinalIgnoreCase);
            return lastConnectMarker > lastDisconnectIdx;
        }
        catch
        {
            return false;
        }
    }
}
