using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using KyChi.Models;
using KyChi.Services;
using Microsoft.Win32;

namespace KyChi.Host;

public sealed class LauncherApplicationContext : ApplicationContext
{
    [DllImport("psapi.dll")]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    private readonly SynchronizationContext _uiSyncContext;
    private readonly ConfigManager _configManager;
    private readonly ChiakiDetector _detector;
    private readonly ChiakiProcessLauncher _launcher;
    private readonly ChiakiSessionWatcher _sessionWatcher;
    private readonly ChiakiMonitorService _monitorService;
    private readonly PsnLibraryService _psnService;
    private readonly Ps5OcrGameLauncher _ocrGameLauncher;
    private readonly WingetInstallerService _wingetInstaller;
    private readonly string _wwwrootPath;
    private readonly EventWaitHandle? _wakeupHandle;

    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly NotifyIcon _trayIcon;
    private readonly Icon _idleTrayIcon;
    private readonly Icon _activeTrayIcon;
    private readonly ToolStripMenuItem _trayStatusItem;

    private WebViewForm? _mainForm;
    private LaunchedChiakiSession? _activeSession;
    private CancellationTokenSource? _activeSessionCts;
    private Task? _activeAutopilotTask;
    private DateTimeOffset _lastStreamEndedAtUtc = DateTimeOffset.MinValue;
    private string? _lastCompletedStreamBanner;
    private bool _isShuttingDown;

    public LauncherApplicationContext(EventWaitHandle? wakeupHandle = null)
    {
        _uiSyncContext = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(_uiSyncContext);

        _wakeupHandle = wakeupHandle;
        _configManager = new ConfigManager();
        _detector = new ChiakiDetector();
        _launcher = new ChiakiProcessLauncher();
        _sessionWatcher = new ChiakiSessionWatcher();
        _monitorService = new ChiakiMonitorService();
        _psnService = new PsnLibraryService(_configManager.AppDataDirectory);
        _ocrGameLauncher = new Ps5OcrGameLauncher();
        _wingetInstaller = new WingetInstallerService();
        _wwwrootPath = ResolveWwwrootPath();

        _idleTrayIcon = TrayIconGenerator.CreateBrandIcon(streamingActive: false);
        _activeTrayIcon = TrayIconGenerator.CreateBrandIcon(streamingActive: true);

        _trayStatusItem = new ToolStripMenuItem("KyChi Listener Idle") { Enabled = false };
        var returnToKyChiItem = new ToolStripMenuItem("Close chiaki-ng & Return to KyChi", null, (_, _) => _ = ReturnToKyChiClosingChiakiAsync());
        var openDashboardItem = new ToolStripMenuItem("Open KyChi Dashboard", null, (_, _) => ShowMainWindow());
        var exitKyChiItem = new ToolStripMenuItem("Exit KyChi", null, (_, _) => ShutdownCleanly());

        var trayMenu = new ContextMenuStrip();
        trayMenu.Items.Add(_trayStatusItem);
        trayMenu.Items.Add(new ToolStripSeparator());
        trayMenu.Items.Add(returnToKyChiItem);
        trayMenu.Items.Add(openDashboardItem);
        trayMenu.Items.Add(exitKyChiItem);

        _trayIcon = new NotifyIcon
        {
            Icon = _activeTrayIcon,
            Text = "KyChi — Remote Play Listener",
            ContextMenuStrip = trayMenu,
            Visible = false
        };
        _trayIcon.DoubleClick += (_, _) => ShowMainWindow();

        SystemEvents.SessionEnding += OnSystemSessionEnding;
        Application.ApplicationExit += OnApplicationExit;

        if (_wakeupHandle is not null)
        {
            _ = ListenForSecondInstanceWakeupAsync(_wakeupHandle, _shutdownCts.Token);
        }

        // Warm local disk thumbnail cache for any previously synced PSN games in background
        _ = WarmThumbnailCacheAndNotifyAsync();

        ShowMainWindow();
    }

    private async Task WarmThumbnailCacheAndNotifyAsync()
    {
        try
        {
            var updated = await _psnService.WarmDiskThumbnailCacheAsync(_shutdownCts.Token).ConfigureAwait(false);
            if (updated && !_isShuttingDown)
            {
                _uiSyncContext.Post(_ =>
                {
                    _mainForm?.SendEvent("stateUpdated", BuildFullUiState(consumeBanner: false));
                }, null);
            }
        }
        catch
        {
            // Non-fatal background cache warm error.
        }
    }

    private void ShowMainWindow(string? completedStreamNotice = null)
    {
        if (_isShuttingDown)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(completedStreamNotice))
        {
            _lastCompletedStreamBanner = completedStreamNotice;
        }

        if (_mainForm is { IsDisposed: false })
        {
            if (_mainForm.WindowState == FormWindowState.Minimized)
            {
                _mainForm.WindowState = FormWindowState.Normal;
            }
            _mainForm.TopMost = true;
            _mainForm.Show();
            _mainForm.Activate();
            _mainForm.BringToFront();
            _mainForm.TopMost = false;

            if (!string.IsNullOrWhiteSpace(_lastCompletedStreamBanner))
            {
                _mainForm.SendEvent("stateUpdated", BuildFullUiState(consumeBanner: true));
            }
            return;
        }

        _mainForm = new WebViewForm(_wwwrootPath, _configManager.CoversDirectory, HandleWebViewRpcAsync);
        _mainForm.FormClosed += OnMainFormClosed;
        _mainForm.TopMost = true;
        _mainForm.Show();
        _mainForm.Activate();
        _mainForm.BringToFront();
        _mainForm.TopMost = false;
    }

    private void OnMainFormClosed(object? sender, FormClosedEventArgs e)
    {
        if (sender is WebViewForm closedForm)
        {
            closedForm.FormClosed -= OnMainFormClosed;
            var suppressed = closedForm.SuppressExitOnClose;

            if (ReferenceEquals(_mainForm, closedForm))
            {
                _mainForm = null;
            }

            // If user clicked the window X button while NOT streaming, exit KyChi cleanly.
            // If a stream IS currently active in background listener mode, keep the tray watcher alive.
            if (!suppressed && _activeSession is null && !_isShuttingDown)
            {
                ShutdownCleanly();
            }
        }
    }

    private async Task<object?> HandleWebViewRpcAsync(WebViewRpcRequest req)
    {
        switch (req.Method)
        {
            case "getBootstrapState":
                return BuildFullUiState(consumeBanner: true);

            case "recheckChiaki":
                return BuildFullUiState(consumeBanner: false);

            case "openOfficialReleases":
                OpenExternalHttpsUrl(ChiakiDetector.OfficialReleasesUrl);
                return new { opened = true, url = ChiakiDetector.OfficialReleasesUrl };

            case "installViaWinget":
                return await RunWingetInstallFlowAsync();

            case "browseChiakiExecutable":
                return BrowseForChiakiExecutable();

            case "savePreferences":
                return HandleSavePreferences(req.Params);

            case "saveProfile":
                return HandleSaveProfile(req.Params);

            case "deleteProfile":
                return HandleDeleteProfile(req.Params);

            case "pickCoverImage":
                return HandlePickCoverImage(req.Params);

            case "clearCoverImage":
                return HandleClearCoverImage(req.Params);

            case "importDiscoveredProfile":
                return HandleImportDiscoveredProfile(req.Params);

            case "openChiakiForSetup":
                return HandleOpenChiakiForSetup(req.Params);

            case "openConfigFolder":
                Process.Start(new ProcessStartInfo
                {
                    FileName = _configManager.AppDataDirectory,
                    UseShellExecute = true
                });
                return new { opened = true };

            case "createShortcuts":
                var createdLinks = ShortcutCreator.CreateDesktopAndStartMenuShortcuts();
                return new { created = true, paths = createdLinks };

            case "openPsnLoginPage":
                OpenExternalHttpsUrl(PsnLibraryService.PsnLoginUrl);
                return new { opened = true };

            case "openPsnSsoCookiePage":
                OpenExternalHttpsUrl(PsnLibraryService.PsnSsoCookieUrl);
                return new { opened = true };

            case "connectPsn":
                return await HandleConnectPsnAsync(req.Params);

            case "syncPsnGames":
                await _psnService.SyncPlayedGamesAsync(_shutdownCts.Token);
                return BuildFullUiState(consumeBanner: false);

            case "disconnectPsn":
                _psnService.Disconnect();
                return BuildFullUiState(consumeBanner: false);

            case "addManualGame":
                return HandleAddManualGame(req.Params);

            case "removeManualGame":
                return HandleRemoveManualGame(req.Params);

            case "launchStream":
                return await HandleLaunchStreamAsync(req.Params);

            default:
                throw new InvalidOperationException($"Unknown RPC method '{req.Method}'.");
        }
    }

    private object BuildFullUiState(bool consumeBanner)
    {
        var config = _configManager.GetSnapshot();
        var detection = _detector.Detect(config.ChiakiExecutablePath);
        var discovered = _detector.DiscoverChiakiProfiles();
        var monitors = _monitorService.GetAvailableMonitors();
        var psnStatus = _psnService.GetStatus();
        var psnGames = _psnService.GetCachedGames();

        var manualGameItems = config.ManualGames.Select(m => new PsnGameItem
        {
            TitleId = $"manual:{m.Id}",
            Name = m.Name,
            Platform = m.Platform,
            BannerUrl = m.ImageUrl,
            IconUrl = m.ImageUrl,
            LastPlayedAt = m.LastLaunchedAt,
            IsManual = true
        });

        var combinedGames = manualGameItems
            .Concat(psnGames)
            .Select(g =>
            {
                var localThumbUrl = !string.IsNullOrWhiteSpace(g.CachedThumbFileName) &&
                                    File.Exists(Path.Combine(_psnService.GameArtCacheDirectory, g.CachedThumbFileName))
                    ? $"https://{WebViewForm.GameArtVirtualHost}/{Uri.EscapeDataString(g.CachedThumbFileName)}"
                    : null;

                return new
                {
                    g.TitleId,
                    g.Name,
                    g.Platform,
                    ArtUrl = localThumbUrl ?? g.BannerUrl ?? g.IconUrl,
                    IsDiskCached = localThumbUrl is not null,
                    g.LastPlayedAt,
                    g.PlayDurationFormatted,
                    g.PlayCount,
                    g.IsManual
                };
            })
            .ToList();

        var notice = consumeBanner ? _lastCompletedStreamBanner : null;
        if (consumeBanner)
        {
            _lastCompletedStreamBanner = null;
        }

        var profilesPayload = config.Profiles.Select(p =>
        {
            var args = ChiakiProcessLauncher.BuildArguments(p, config.Preferences);
            var matchingDiscovered = discovered.FirstOrDefault(d =>
                string.Equals(d.ChiakiProfileName, p.ChiakiProfileName, StringComparison.OrdinalIgnoreCase));

            var isPs4Console = p.ConsoleModel.StartsWith("PS4", StringComparison.OrdinalIgnoreCase);
            var latestCompatibleGame = psnGames.FirstOrDefault(g =>
                !isPs4Console || string.Equals(g.Platform, "PS4", StringComparison.OrdinalIgnoreCase));

            var customCoverUrl = string.IsNullOrWhiteSpace(p.CoverFileName)
                ? null
                : $"https://{WebViewForm.CoversVirtualHost}/{Uri.EscapeDataString(p.CoverFileName)}";

            var latestGameThumbUrl = !string.IsNullOrWhiteSpace(latestCompatibleGame?.CachedThumbFileName) &&
                                     File.Exists(Path.Combine(_psnService.GameArtCacheDirectory, latestCompatibleGame.CachedThumbFileName))
                ? $"https://{WebViewForm.GameArtVirtualHost}/{Uri.EscapeDataString(latestCompatibleGame.CachedThumbFileName)}"
                : latestCompatibleGame?.BannerUrl;

            return new
            {
                p.Id,
                p.Nickname,
                p.ChiakiProfileName,
                p.ConsoleModel,
                p.CoverFileName,
                CoverUrl = customCoverUrl ?? latestGameThumbUrl,
                HasCustomCover = customCoverUrl is not null,
                DynamicHeroGameName = customCoverUrl is null ? latestCompatibleGame?.Name : null,
                p.AccentTheme,
                p.FullscreenOverride,
                p.TargetMonitorOverride,
                p.Notes,
                p.LastPlayedAt,
                p.PlayCount,
                CommandPreview = ChiakiProcessLauncher.FormatCommandPreview(detection.ExecutablePath, args),
                DiscoveredStatus = matchingDiscovered is null
                    ? null
                    : new
                    {
                        matchingDiscovered.HasRegisteredConsole,
                        matchingDiscovered.HasAutoConnect,
                        matchingDiscovered.ConsoleNickname
                    }
            };
        }).ToList();

        return new
        {
            appVersion = typeof(LauncherApplicationContext).Assembly.GetName().Version?.ToString(3) ?? "0.1.0",
            configFilePath = _configManager.ConfigFilePath,
            config = new
            {
                config.SchemaVersion,
                config.ChiakiExecutablePath,
                config.Preferences,
                Profiles = profilesPayload
            },
            detection,
            discoveredProfiles = discovered,
            monitors,
            psnStatus,
            recentGames = combinedGames,
            activeStream = _activeSession is null
                ? null
                : new
                {
                    _activeSession.ProcessId,
                    ProfileId = _activeSession.Profile.Id,
                    _activeSession.Profile.Nickname,
                    _activeSession.StartedAt
                },
            restoredBanner = notice
        };
    }

    private async Task<object> RunWingetInstallFlowAsync()
    {
        var (success, exitCode, summary) = await _wingetInstaller.InstallChiakiAsync(
            progress =>
            {
                _mainForm?.SendEvent("wingetProgress", progress);
            },
            _shutdownCts.Token);

        var freshState = BuildFullUiState(consumeBanner: false);
        return new
        {
            success,
            exitCode,
            summary,
            state = freshState
        };
    }

    private object BrowseForChiakiExecutable()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Select chiaki-ng Executable (chiaki.exe)",
            Filter = "chiaki-ng Executable (chiaki.exe;chiaki-ng.exe)|chiaki.exe;chiaki-ng.exe|Executables (*.exe)|*.exe",
            CheckFileExists = true,
            RestoreDirectory = true
        };

        var current = _configManager.GetSnapshot().ChiakiExecutablePath;
        if (!string.IsNullOrWhiteSpace(current))
        {
            var dir = Path.GetDirectoryName(current);
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
            {
                dialog.InitialDirectory = dir;
            }
        }

        if (dialog.ShowDialog(_mainForm) != DialogResult.OK)
        {
            return new { selected = false, state = BuildFullUiState(consumeBanner: false) };
        }

        _configManager.SetExecutableOverride(dialog.FileName);
        return new { selected = true, path = dialog.FileName, state = BuildFullUiState(consumeBanner: false) };
    }

    private object HandleSavePreferences(JsonElement payload)
    {
        var prefs = new LauncherPreferences
        {
            Fullscreen = ReadBool(payload, "fullscreen", defaultValue: true),
            ExitChiakiOnStreamEnd = ReadBool(payload, "exitChiakiOnStreamEnd", defaultValue: true),
            OnStreamExit = ReadString(payload, "onStreamExit") ?? StreamExitActions.Reopen,
            TargetMonitor = ReadString(payload, "targetMonitor") ?? TargetMonitorModes.FollowKyChi,
            EnableOcrGameAutoLaunch = ReadBool(payload, "enableOcrGameAutoLaunch", defaultValue: true)
        };

        var exeOverride = ReadString(payload, "chiakiExecutablePath");
        _configManager.UpdatePreferences(prefs, exeOverride);
        return BuildFullUiState(consumeBanner: false);
    }

    private object HandleSaveProfile(JsonElement payload)
    {
        bool? fullscreenOverride = null;
        if (payload.TryGetProperty("fullscreenOverride", out var fsProp) &&
            fsProp.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            fullscreenOverride = fsProp.GetBoolean();
        }

        var profile = new ConsoleProfile
        {
            Id = ReadString(payload, "id") ?? string.Empty,
            Nickname = ReadString(payload, "nickname") ?? "PlayStation 5",
            ChiakiProfileName = ReadString(payload, "chiakiProfileName") ?? string.Empty,
            ConsoleModel = ReadString(payload, "consoleModel") ?? "PS5",
            AccentTheme = ReadString(payload, "accentTheme") ?? "cobalt",
            CoverFileName = ReadString(payload, "coverFileName"),
            FullscreenOverride = fullscreenOverride,
            TargetMonitorOverride = ReadString(payload, "targetMonitorOverride"),
            Notes = ReadString(payload, "notes")
        };

        var saved = _configManager.UpsertProfile(profile);
        return new
        {
            savedProfileId = saved.Id,
            state = BuildFullUiState(consumeBanner: false)
        };
    }

    private async Task<object> HandleConnectPsnAsync(JsonElement payload)
    {
        var npssoInput = ReadString(payload, "npsso") ?? string.Empty;
        await _psnService.ConnectWithNpssoAndSyncAsync(npssoInput, _shutdownCts.Token);
        return BuildFullUiState(consumeBanner: false);
    }

    private object HandleAddManualGame(JsonElement payload)
    {
        var name = ReadString(payload, "name") ?? string.Empty;
        var platform = ReadString(payload, "platform") ?? "PS5";
        _configManager.AddManualGame(name, platform);
        return BuildFullUiState(consumeBanner: false);
    }

    private object HandleRemoveManualGame(JsonElement payload)
    {
        var rawId = ReadString(payload, "id") ?? string.Empty;
        var id = rawId.StartsWith("manual:", StringComparison.OrdinalIgnoreCase)
            ? rawId["manual:".Length..]
            : rawId;
        _configManager.RemoveManualGame(id);
        return BuildFullUiState(consumeBanner: false);
    }

    private object HandleDeleteProfile(JsonElement payload)
    {
        var id = ReadString(payload, "id") ?? string.Empty;
        var deleted = _configManager.DeleteProfile(id);
        return new
        {
            deleted,
            state = BuildFullUiState(consumeBanner: false)
        };
    }

    private object HandlePickCoverImage(JsonElement payload)
    {
        var profileId = ReadString(payload, "profileId");

        using var dialog = new OpenFileDialog
        {
            Title = "Choose Console Cover Art / Banner",
            Filter = "Image Files (*.png;*.jpg;*.jpeg;*.webp;*.svg;*.gif;*.bmp)|*.png;*.jpg;*.jpeg;*.webp;*.svg;*.gif;*.bmp",
            CheckFileExists = true,
            RestoreDirectory = true
        };

        if (dialog.ShowDialog(_mainForm) != DialogResult.OK)
        {
            return new { selected = false };
        }

        var fileName = _configManager.ImportCoverImage(dialog.FileName, profileId);
        return new
        {
            selected = true,
            fileName,
            coverUrl = $"https://{WebViewForm.CoversVirtualHost}/{Uri.EscapeDataString(fileName)}",
            state = string.IsNullOrWhiteSpace(profileId) ? null : BuildFullUiState(consumeBanner: false)
        };
    }

    private object HandleClearCoverImage(JsonElement payload)
    {
        var profileId = ReadString(payload, "profileId") ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(profileId))
        {
            _configManager.ClearProfileCover(profileId);
        }

        return BuildFullUiState(consumeBanner: false);
    }

    private object HandleImportDiscoveredProfile(JsonElement payload)
    {
        var chiakiProfileName = ReadString(payload, "chiakiProfileName") ?? string.Empty;
        var discovered = _detector.DiscoverChiakiProfiles()
            .FirstOrDefault(d => string.Equals(d.ChiakiProfileName, chiakiProfileName, StringComparison.OrdinalIgnoreCase));

        var snapshot = _configManager.GetSnapshot();
        var existing = snapshot.Profiles.FirstOrDefault(p =>
            string.Equals(p.ChiakiProfileName, chiakiProfileName, StringComparison.OrdinalIgnoreCase));

        if (existing is not null)
        {
            return new
            {
                imported = false,
                alreadyExists = true,
                profileId = existing.Id,
                state = BuildFullUiState(consumeBanner: false)
            };
        }

        var nickname = !string.IsNullOrWhiteSpace(discovered?.ConsoleNickname)
            ? discovered.ConsoleNickname!
            : (string.IsNullOrEmpty(chiakiProfileName) ? "Default PlayStation" : chiakiProfileName);

        var model = discovered?.ConsoleModel ?? "PS5";
        var theme = model.StartsWith("PS4", StringComparison.OrdinalIgnoreCase) ? "violet" : "cobalt";

        var created = _configManager.UpsertProfile(new ConsoleProfile
        {
            Nickname = nickname,
            ChiakiProfileName = chiakiProfileName,
            ConsoleModel = model,
            AccentTheme = theme,
            Notes = string.IsNullOrEmpty(chiakiProfileName)
                ? "Default chiaki-ng profile"
                : $"Profile: {chiakiProfileName}"
        });

        return new
        {
            imported = true,
            profileId = created.Id,
            state = BuildFullUiState(consumeBanner: false)
        };
    }

    private object HandleOpenChiakiForSetup(JsonElement payload)
    {
        var config = _configManager.GetSnapshot();
        var detection = _detector.Detect(config.ChiakiExecutablePath);
        if (!detection.IsInstalled || string.IsNullOrWhiteSpace(detection.ExecutablePath))
        {
            return new
            {
                opened = false,
                missingChiaki = true,
                state = BuildFullUiState(consumeBanner: false)
            };
        }

        var profileName = ReadString(payload, "chiakiProfileName");
        using var proc = _launcher.LaunchForConfiguration(detection.ExecutablePath, profileName);
        return new
        {
            opened = true,
            pid = proc.Id
        };
    }

    private static bool IsSessionStillRunning(LaunchedChiakiSession? session)
    {
        if (session is null)
        {
            return false;
        }

        try
        {
            return !session.Process.HasExited;
        }
        catch
        {
            return false;
        }
    }

    private async Task CancelPreviousSessionWorkAsync()
    {
        var prevCts = _activeSessionCts;
        _activeSessionCts = null;
        if (prevCts is not null)
        {
            try
            {
                await prevCts.CancelAsync();
            }
            catch
            {
                // Ignore duplicate cancel.
            }
        }

        var prevAutopilot = _activeAutopilotTask;
        _activeAutopilotTask = null;
        if (prevAutopilot is not null)
        {
            try
            {
                await Task.WhenAny(prevAutopilot, Task.Delay(450));
            }
            catch
            {
                // Ignore cancelled task completion errors.
            }
        }

        prevCts?.Dispose();
    }

    private async Task<object> HandleLaunchStreamAsync(JsonElement payload)
    {
        if (IsSessionStillRunning(_activeSession))
        {
            throw new InvalidOperationException(
                $"A chiaki-ng session is already active ({_activeSession!.Profile.Nickname}, PID {_activeSession.ProcessId}).");
        }

        await CancelPreviousSessionWorkAsync();

        var profileId = ReadString(payload, "profileId") ?? string.Empty;
        var targetGameName = ReadString(payload, "targetGameName")?.Trim();
        var config = _configManager.GetSnapshot();
        var profile = config.Profiles.FirstOrDefault(p => string.Equals(p.Id, profileId, StringComparison.Ordinal))
            ?? throw new InvalidOperationException("Selected console profile could not be found.");

        // Always re-verify chiaki-ng presence right before launching a stream (Requirement 3)
        var detection = _detector.Detect(config.ChiakiExecutablePath);
        if (!detection.IsInstalled || string.IsNullOrWhiteSpace(detection.ExecutablePath))
        {
            return new
            {
                launched = false,
                missingChiaki = true,
                state = BuildFullUiState(consumeBanner: false)
            };
        }

        // Capture KyChi's current monitor BEFORE tearing down the WebView window
        var kyChiScreen = _mainForm is { IsDisposed: false }
            ? Screen.FromControl(_mainForm)
            : Screen.PrimaryScreen;

        var targetScreen = _monitorService.ResolveTargetScreen(profile, config.Preferences, kyChiScreen);
        var effectiveFullscreen = profile.FullscreenOverride ?? config.Preferences.Fullscreen;

        // Ensure no lingering idle chiaki-ng menu window from a prior standalone/config run stays stacked behind
        await ChiakiSessionWatcher.CloseExistingChiakiInstancesAsync(_shutdownCts.Token);

        // Give the PS5 Remote Play daemon ~5.0s after a recent stream teardown to close the old Takion/Ctrl
        // socket so rapid relaunches neither trigger 0x80108b10 ("Remote is already in use") nor splice into a dying session.
        var sinceLastEnd = DateTimeOffset.UtcNow - _lastStreamEndedAtUtc;
        var requiredPs5Cooldown = TimeSpan.FromSeconds(5.0);
        if (sinceLastEnd < requiredPs5Cooldown)
        {
            var remainingCooldown = requiredPs5Cooldown - sinceLastEnd;
            await Task.Delay(remainingCooldown, _shutdownCts.Token);
        }

        // Layer 1 Multi-Monitor Targeting: Pre-seed HKCU\Software\Chiaki\<profile>\settings\geometry
        _monitorService.PreSeedChiakiProfileMonitorGeometry(profile.ChiakiProfileName, targetScreen);

        var useOcrAutopilot = !string.IsNullOrWhiteSpace(targetGameName) && config.Preferences.EnableOcrGameAutoLaunch;

        var preExistingLogs = _sessionWatcher.SnapshotExistingSessionLogs();
        var preExistingPids = ChiakiSessionWatcher.SnapshotExistingChiakiPids();

        var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(_shutdownCts.Token);
        _activeSessionCts = sessionCts;

        var session = _launcher.LaunchStream(
            detection.ExecutablePath,
            profile,
            config.Preferences,
            preExistingLogs,
            preExistingPids);

        // Explicitly grant foreground activation permission to chiaki.exe while KyChi still owns foreground focus
        _ = ChiakiInputInjector.AllowSetForegroundWindow(session.ProcessId);

        _configManager.RecordProfileLaunched(profile.Id, session.StartedAt);
        _activeSession = session;

        // Layer 2 Multi-Monitor Targeting: Verify & enforce window monitor placement during startup/fullscreen transition
        _ = _monitorService.EnforceMonitorPlacementAsync(
            session.Process,
            targetScreen,
            effectiveFullscreen,
            sessionCts.Token);

        // Closed-loop WinRT OCR PS5 game navigation when launching a specific game card
        if (useOcrAutopilot)
        {
            _activeAutopilotTask = _ocrGameLauncher.NavigateAndLaunchGameAsync(
                chiakiProcess: session.Process,
                chiakiProfileName: profile.ChiakiProfileName,
                targetGameName: targetGameName!,
                launchStartedAtUtc: session.StartedAt,
                uiSyncContext: _uiSyncContext,
                preExistingLogs: preExistingLogs,
                ct: sessionCts.Token);
        }

        // Hand off foreground focus to chiaki-ng's window once created, then tear down WebView2 cleanly
        _ = EnterLightweightListenerModeAsync(session, sessionCts.Token);

        return new
        {
            launched = true,
            pid = session.ProcessId
        };
    }

    private async Task EnterLightweightListenerModeAsync(LaunchedChiakiSession session, CancellationToken sessionCt)
    {
        if (_isShuttingDown)
        {
            return;
        }

        // 1. Update and reveal lightweight system tray watcher + begin session monitoring immediately
        _uiSyncContext.Post(_ =>
        {
            if (_isShuttingDown)
            {
                return;
            }
            _trayIcon.Icon = _activeTrayIcon;
            _trayStatusItem.Text = $"Streaming: {session.Profile.Nickname} (PID {session.ProcessId})";
            _trayIcon.Text = TruncateNotifyIconText($"KyChi — Streaming {session.Profile.Nickname} (PID {session.ProcessId})");
            _trayIcon.Visible = true;
        }, null);

        _ = WatchChiakiProcessAsync(session);

        // 2. Keep WebViewForm alive briefly (~350ms, max 2.5s) until chiaki.exe creates its visible HWND
        //    so Windows transfers foreground focus directly from KyChi -> chiaki.exe with zero windowless gap!
        var sw = Stopwatch.StartNew();
        var chiakiHwnd = IntPtr.Zero;
        while (sw.Elapsed < TimeSpan.FromMilliseconds(2500) && !sessionCt.IsCancellationRequested)
        {
            if (!IsSessionStillRunning(session))
            {
                break;
            }

            chiakiHwnd = ChiakiMonitorService.FindMainChiakiWindow(session.ProcessId, out _);
            if (chiakiHwnd != IntPtr.Zero)
            {
                break;
            }

            try
            {
                await Task.Delay(45, sessionCt).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        // 3. Hand foreground focus directly to chiakiHwnd on the STA UI thread, then destroy WebView2 so
        //    all msedgewebview2.exe child processes exit immediately (0% GPU / 0 MB WebView RAM while gaming).
        _uiSyncContext.Post(_ =>
        {
            if (_isShuttingDown)
            {
                return;
            }

            if (chiakiHwnd != IntPtr.Zero)
            {
                ChiakiInputInjector.EnsureChiakiHasFocus(chiakiHwnd);
            }

            if (ReferenceEquals(_activeSession, session))
            {
                var formToDestroy = _mainForm;
                _mainForm = null;
                formToDestroy?.TearDownWebViewAndClose();
                _ = TrimWorkingSetAfterTeardownAsync();
            }
        }, null);
    }

    private static async Task TrimWorkingSetAfterTeardownAsync()
    {
        await Task.Delay(600).ConfigureAwait(false);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        try
        {
            _ = EmptyWorkingSet(Process.GetCurrentProcess().Handle);
        }
        catch
        {
            // Non-critical OS hint.
        }
    }

    private async Task ReturnToKyChiClosingChiakiAsync()
    {
        await ChiakiSessionWatcher.CloseExistingChiakiInstancesAsync(_shutdownCts.Token);
        _lastStreamEndedAtUtc = DateTimeOffset.UtcNow;
        ShowMainWindow();
    }

    private async Task WatchChiakiProcessAsync(LaunchedChiakiSession session)
    {
        var snapshot = _configManager.GetSnapshot();
        var closeChiakiWhenStreamEnds = snapshot.Preferences.ExitChiakiOnStreamEnd;
        var shouldReopenOnExit = StreamExitActions.Normalize(snapshot.Preferences.OnStreamExit) == StreamExitActions.Reopen;
        ChiakiWatchOutcome outcome;

        try
        {
            outcome = await _sessionWatcher.WatchSessionAsync(
                initialProcess: session.Process,
                startedAtUtc: session.StartedAt,
                preExistingLogs: session.PreExistingLogs,
                preExistingPids: session.PreExistingPids,
                closeChiakiWhenStreamEnds: closeChiakiWhenStreamEnds,
                ct: _shutdownCts.Token,
                onBeforeCloseChiaki: shouldReopenOnExit
                    ? () => _uiSyncContext.Post(_ => ShowMainWindow(), null)
                    : null).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            _lastStreamEndedAtUtc = DateTimeOffset.UtcNow;
            await CancelPreviousSessionWorkAsync().ConfigureAwait(false);
            session.Process.Dispose();
        }

        _uiSyncContext.Post(_ => OnChiakiProcessExited(session, outcome), null);
    }

    private void OnChiakiProcessExited(LaunchedChiakiSession session, ChiakiWatchOutcome outcome)
    {
        if (_isShuttingDown)
        {
            return;
        }

        if (ReferenceEquals(_activeSession, session))
        {
            _activeSession = null;
        }

        _trayIcon.Icon = _idleTrayIcon;
        _trayStatusItem.Text = "KyChi Listener Idle";
        _trayIcon.Visible = false;

        var action = StreamExitActions.Normalize(_configManager.GetSnapshot().Preferences.OnStreamExit);

        if (action == StreamExitActions.Exit && _mainForm is null)
        {
            ShutdownCleanly();
            return;
        }

        var duration = outcome.Duration;
        var formattedDuration = duration.TotalMinutes >= 1
            ? $"{(int)duration.TotalMinutes}m {duration.Seconds}s"
            : $"{Math.Max(1, (int)duration.TotalSeconds)}s";

        var banner = outcome.Reason == ChiakiStreamEndReason.StreamFailedToStart
            ? $"Connection failed or timed out for {session.Profile.Nickname} — closed chiaki-ng and returned to KyChi."
            : $"Session ended for {session.Profile.Nickname} ({formattedDuration}).";

        ShowMainWindow(banner);
    }

    private async Task ListenForSecondInstanceWakeupAsync(EventWaitHandle wakeupHandle, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var signaled = await Task.Run(() =>
            {
                var index = WaitHandle.WaitAny([wakeupHandle, ct.WaitHandle]);
                return index == 0;
            }, CancellationToken.None).ConfigureAwait(false);

            if (!signaled || ct.IsCancellationRequested)
            {
                break;
            }

            _uiSyncContext.Post(_ => ShowMainWindow(), null);
        }
    }

    private void OnSystemSessionEnding(object sender, SessionEndingEventArgs e)
    {
        ShutdownCleanly();
    }

    private void OnApplicationExit(object? sender, EventArgs e)
    {
        CleanupResources();
    }

    public void RequestShutdownFromSignal()
    {
        _uiSyncContext.Post(_ => ShutdownCleanly(), null);
    }

    public void ShutdownCleanly()
    {
        if (_isShuttingDown)
        {
            return;
        }

        _isShuttingDown = true;
        CleanupResources();
        ExitThread();
    }

    private void CleanupResources()
    {
        SystemEvents.SessionEnding -= OnSystemSessionEnding;
        Application.ApplicationExit -= OnApplicationExit;

        try
        {
            _shutdownCts.Cancel();
        }
        catch
        {
            // Ignore duplicate cancel.
        }

        try
        {
            var form = _mainForm;
            _mainForm = null;
            form?.TearDownWebViewAndClose();
        }
        catch
        {
            // Ignore form teardown error during shutdown.
        }

        try
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _idleTrayIcon.Dispose();
            _activeTrayIcon.Dispose();
        }
        catch
        {
            // Ignore tray disposal error.
        }

        try
        {
            _activeSession?.Process.Dispose();
            _activeSession = null;
        }
        catch
        {
            // Note: Disposing Process wrapper releases OS handle without killing the user's active game stream.
        }
    }

    private static void OpenExternalHttpsUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed) ||
            !string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Only HTTPS URLs may be launched.");
        }

        Process.Start(new ProcessStartInfo
        {
            FileName = parsed.ToString(),
            UseShellExecute = true
        });
    }

    private static string ResolveWwwrootPath()
    {
        var candidate = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        if (Directory.Exists(candidate))
        {
            return candidate;
        }

        // Dev fallback when running from bin/Debug/...
        var devCandidate = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "wwwroot"));
        if (Directory.Exists(devCandidate))
        {
            return devCandidate;
        }

        Directory.CreateDirectory(candidate);
        return candidate;
    }

    private static string TruncateNotifyIconText(string text) =>
        text.Length <= 63 ? text : string.Concat(text.AsSpan(0, 60), "...");

    private static string? ReadString(JsonElement obj, string propName)
    {
        if (obj.ValueKind == JsonValueKind.Object &&
            obj.TryGetProperty(propName, out var val) &&
            val.ValueKind == JsonValueKind.String)
        {
            return val.GetString();
        }
        return null;
    }

    private static bool ReadBool(JsonElement obj, string propName, bool defaultValue)
    {
        if (obj.ValueKind == JsonValueKind.Object &&
            obj.TryGetProperty(propName, out var val) &&
            val.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return val.GetBoolean();
        }
        return defaultValue;
    }
}
