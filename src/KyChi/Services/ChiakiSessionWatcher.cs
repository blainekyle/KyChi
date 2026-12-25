using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace KyChi.Services;

public enum ChiakiStreamEndReason
{
    ProcessExitedDirectly,
    StreamQuitNormally,
    StreamFailedToStart,
    ClosedByUserFromTray
}

public sealed record ChiakiWatchOutcome(
    ChiakiStreamEndReason Reason,
    TimeSpan Duration,
    bool WasClosedByKyChi);

/// <summary>
/// Monitors a spawned chiaki-ng process AND its %APPDATA%\Chiaki\Chiaki\log\chiaki_session_*.log lifecycle.
///
/// Upstream chiaki-ng v1.10.1 has two quirks when used with GUI Auto-Connect:
/// 1) QmlBackend::teardownSession() calls session->disconnect() before QmlMainWindow's second
///    SessionQuit slot (QGuiApplication::quit) fires, breaking --exit-app-on-stream-exit and
///    dropping back to the chiaki-ng console menu.
/// 2) When session->Start() fails/times out (e.g., holepunch timeout), startSession() catches the
///    exception, tears down the session, and stays on the chiaki-ng menu.
///
/// Because StreamSession owns SessionLog (an open QFile handle on chiaki_session_*.log), the log
/// file handle remains locked while connecting/streaming and is closed the instant teardownSession()
/// destroys StreamSession. Detecting that release (or terminal log lines) lets KyChi send WM_CLOSE
/// (with a 2.5s kill fallback if hung) so chiaki-ng closes cleanly before KyChi restores.
/// </summary>
public sealed class ChiakiSessionWatcher
{
    private const uint WmClose = 0x0010;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private readonly string _chiakiLogDirectory;

    public ChiakiSessionWatcher(string? customChiakiLogDirectory = null)
    {
        _chiakiLogDirectory = string.IsNullOrWhiteSpace(customChiakiLogDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Chiaki",
                "Chiaki",
                "log")
            : Path.GetFullPath(customChiakiLogDirectory);
    }

    public HashSet<string> SnapshotExistingSessionLogs()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (Directory.Exists(_chiakiLogDirectory))
            {
                foreach (var file in Directory.EnumerateFiles(_chiakiLogDirectory, "chiaki_session_*.log"))
                {
                    set.Add(Path.GetFullPath(file));
                }
            }
        }
        catch
        {
            // Directory may not exist before chiaki-ng's first stream.
        }
        return set;
    }

    public static HashSet<int> SnapshotExistingChiakiPids()
    {
        var pids = new HashSet<int>();
        foreach (var name in new[] { "chiaki", "chiaki-ng" })
        {
            try
            {
                foreach (var p in Process.GetProcessesByName(name))
                {
                    using (p)
                    {
                        pids.Add(p.Id);
                    }
                }
            }
            catch
            {
                // Ignore transient process enumeration failures.
            }
        }
        return pids;
    }

    /// <summary>
    /// Gracefully closes any idle pre-existing chiaki-ng menu instances before starting a fresh profile launch.
    /// </summary>
    public static async Task CloseExistingChiakiInstancesAsync(CancellationToken ct = default)
    {
        var existing = new List<Process>();
        foreach (var name in new[] { "chiaki", "chiaki-ng" })
        {
            try
            {
                existing.AddRange(Process.GetProcessesByName(name));
            }
            catch
            {
                // Ignore enumeration errors.
            }
        }

        try
        {
            foreach (var proc in existing)
            {
                await ShutdownProcessGracefullyOrKillAsync(proc, gracefulTimeoutMs: 1500, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            foreach (var proc in existing)
            {
                proc.Dispose();
            }
        }
    }

    public async Task<ChiakiWatchOutcome> WatchSessionAsync(
        Process initialProcess,
        DateTimeOffset startedAtUtc,
        HashSet<string> preExistingLogs,
        HashSet<int> preExistingPids,
        bool closeChiakiWhenStreamEnds,
        CancellationToken ct = default,
        Action? onBeforeCloseChiaki = null)
    {
        var currentProcess = initialProcess;
        var ownsCurrentProcess = false; // initialProcess is disposed by caller or swapped below
        string? activeSessionLogPath = null;
        var endReason = ChiakiStreamEndReason.ProcessExitedDirectly;
        var closedByKyChi = false;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (currentProcess.HasExited)
                {
                    // Check if chiaki-ng performed a detached relaunch (e.g. Vulkan-to-OpenGL fallback)
                    var replacement = TryFindRelaunchedChiakiProcess(preExistingPids, currentProcess.Id, startedAtUtc);
                    if (replacement is not null)
                    {
                        if (ownsCurrentProcess)
                        {
                            currentProcess.Dispose();
                        }
                        currentProcess = replacement;
                        ownsCurrentProcess = true;
                        preExistingPids.Add(replacement.Id);
                        continue;
                    }

                    break;
                }

                if (closeChiakiWhenStreamEnds)
                {
                    activeSessionLogPath ??= TryFindNewSessionLog(preExistingLogs, startedAtUtc);

                    if (activeSessionLogPath is not null &&
                        !IsTransientRemoteInUseRetryActive(activeSessionLogPath, startedAtUtc) &&
                        HasStreamSessionEnded(activeSessionLogPath, out var detectedReason))
                    {
                        endReason = detectedReason;

                        // Brief 450ms grace window so chiaki-ng finishes render-thread drain or exits on its own
                        try
                        {
                            await Task.Delay(450, ct).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            break;
                        }

                        if (!currentProcess.HasExited)
                        {
                            // Re-check whether chiaki-ng resumed retrying inside the same log or opened a new retry log
                            if (IsTransientRemoteInUseRetryActive(activeSessionLogPath, startedAtUtc))
                            {
                                continue;
                            }

                            var newerRetryLog = TryFindNewerActiveSessionLog(activeSessionLogPath, preExistingLogs, startedAtUtc);
                            if (newerRetryLog is not null)
                            {
                                preExistingLogs.Add(activeSessionLogPath);
                                activeSessionLogPath = newerRetryLog;
                                continue;
                            }

                            onBeforeCloseChiaki?.Invoke();
                            await Task.Delay(60, ct).ConfigureAwait(false);

                            closedByKyChi = await ShutdownProcessGracefullyOrKillAsync(
                                currentProcess,
                                gracefulTimeoutMs: 2500,
                                ct).ConfigureAwait(false);
                        }

                        break;
                    }
                }

                // Wait up to 350ms or until the process exits (whichever happens first)
                using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var exitTask = currentProcess.WaitForExitAsync(delayCts.Token);
                var pollDelayTask = Task.Delay(350, delayCts.Token);

                var completed = await Task.WhenAny(exitTask, pollDelayTask).ConfigureAwait(false);
                if (completed == exitTask)
                {
                    // Loop around to verify whether a detached fallback relaunch occurred
                    continue;
                }
            }

            // If the process exited directly without triggering our shutdown, still inspect the log for accurate status reporting
            if (endReason == ChiakiStreamEndReason.ProcessExitedDirectly)
            {
                activeSessionLogPath ??= TryFindNewSessionLog(preExistingLogs, startedAtUtc);
                if (activeSessionLogPath is not null)
                {
                    var tailOutcome = InspectLogTailReason(activeSessionLogPath);
                    if (tailOutcome is not null)
                    {
                        endReason = tailOutcome.Value;
                    }
                }
            }
        }
        finally
        {
            if (ownsCurrentProcess)
            {
                currentProcess.Dispose();
            }
        }

        return new ChiakiWatchOutcome(
            Reason: endReason,
            Duration: DateTimeOffset.UtcNow - startedAtUtc,
            WasClosedByKyChi: closedByKyChi);
    }

    /// <summary>
    /// Determines if a chiaki_session_*.log file created for an active StreamSession has ended.
    /// Verified via either terminal log markers ("Session has quit" / "Failed to start session")
    /// OR release of chiaki-ng's open QFile handle when ~SessionLog() runs during teardownSession().
    /// </summary>
    public static bool HasStreamSessionEnded(string sessionLogPath, out ChiakiStreamEndReason reason)
    {
        reason = ChiakiStreamEndReason.StreamQuitNormally;

        if (!File.Exists(sessionLogPath))
        {
            return false;
        }

        var tailReason = InspectLogTailReason(sessionLogPath);
        if (tailReason is not null)
        {
            reason = tailReason.Value;
            return true;
        }

        // If QFile handle has been closed by ~SessionLog(), exclusive open with FileShare.None succeeds.
        // Require non-zero length so we don't race the initial open/write in SessionLog constructor.
        try
        {
            var info = new FileInfo(sessionLogPath);
            if (info.Length > 0)
            {
                using var exclusiveProbe = new FileStream(
                    sessionLogPath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.None);

                reason = InspectLogTailReasonFromStream(exclusiveProbe) ?? ChiakiStreamEndReason.StreamQuitNormally;
                return true;
            }
        }
        catch (IOException)
        {
            // Sharing violation -> chiaki-ng's SessionLog still holds QFile open -> stream is still active!
            return false;
        }
        catch
        {
            return false;
        }

        return false;
    }

    public static ChiakiStreamEndReason? InspectLogTailReason(string sessionLogPath)
    {
        try
        {
            using var fs = new FileStream(
                sessionLogPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            return InspectLogTailReasonFromStream(fs);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Detects when chiaki-ng's Auto-Connect is actively retrying PS5's transient
    /// 0x80108b10 ("Remote is already in use") error right after a previous stream closed,
    /// so KyChi doesn't prematurely kill chiaki-ng mid-retry.
    /// </summary>
    public static bool IsTransientRemoteInUseRetryActive(
        string sessionLogPath,
        DateTimeOffset startedAtUtc,
        DateTimeOffset? nowUtcOverride = null)
    {
        var nowUtc = nowUtcOverride ?? DateTimeOffset.UtcNow;
        if (nowUtc - startedAtUtc > TimeSpan.FromSeconds(14) || !File.Exists(sessionLogPath))
        {
            return false;
        }

        try
        {
            var lastWriteUtc = File.GetLastWriteTimeUtc(sessionLogPath);
            if (nowUtc.UtcDateTime - lastWriteUtc > TimeSpan.FromSeconds(2.2))
            {
                return false;
            }

            using var fs = new FileStream(
                sessionLogPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);

            if (fs.Length == 0)
            {
                return false;
            }

            var readBytes = (int)Math.Min(4096, fs.Length);
            fs.Seek(-readBytes, SeekOrigin.End);
            var buf = new byte[readBytes];
            var n = fs.Read(buf, 0, readBytes);
            var tail = Encoding.UTF8.GetString(buf, 0, n);

            return (tail.Contains("0x80108b10", StringComparison.OrdinalIgnoreCase) ||
                    tail.Contains("Remote is already in use", StringComparison.OrdinalIgnoreCase)) &&
                   !tail.Contains("StreamConnection is disconnecting", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static ChiakiStreamEndReason? InspectLogTailReasonFromStream(FileStream fs)
    {
        if (fs.Length == 0)
        {
            return null;
        }

        var readBytes = (int)Math.Min(2048, fs.Length);
        fs.Seek(-readBytes, SeekOrigin.End);
        var buffer = new byte[readBytes];
        var totalRead = fs.Read(buffer, 0, readBytes);
        var tail = Encoding.UTF8.GetString(buffer, 0, totalRead);

        if (tail.Contains("Failed to start session", StringComparison.OrdinalIgnoreCase))
        {
            return ChiakiStreamEndReason.StreamFailedToStart;
        }

        if ((tail.Contains("0x80108b10", StringComparison.OrdinalIgnoreCase) ||
             tail.Contains("Remote is already in use", StringComparison.OrdinalIgnoreCase)) &&
            tail.Contains("Session has quit", StringComparison.OrdinalIgnoreCase) &&
            !tail.Contains("StreamConnection is disconnecting", StringComparison.OrdinalIgnoreCase))
        {
            return ChiakiStreamEndReason.StreamFailedToStart;
        }

        if (tail.Contains("Session has quit", StringComparison.OrdinalIgnoreCase))
        {
            return ChiakiStreamEndReason.StreamQuitNormally;
        }

        return null;
    }

    /// <summary>
    /// Posts WM_CLOSE to all top-level windows of the target process (which QmlMainWindow accepts
    /// immediately once session == nullptr), waiting up to gracefulTimeoutMs before force-killing.
    /// </summary>
    public static async Task<bool> ShutdownProcessGracefullyOrKillAsync(
        Process process,
        int gracefulTimeoutMs = 2500,
        CancellationToken ct = default)
    {
        try
        {
            if (process.HasExited)
            {
                return false;
            }
        }
        catch
        {
            return false;
        }

        int targetPid;
        try
        {
            targetPid = process.Id;
        }
        catch
        {
            return false;
        }

        // 1. Send WM_CLOSE to every top-level window belonging to targetPid + CloseMainWindow()
        try
        {
            process.Refresh();
            _ = process.CloseMainWindow();
        }
        catch
        {
            // Ignore CloseMainWindow errors and rely on EnumWindows WM_CLOSE below.
        }

        PostCloseToProcessWindows(targetPid);

        // 2. Wait gracefully for Qt to destroy its Vulkan/OpenGL swapchain and exit
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(gracefulTimeoutMs);
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Timed out waiting for graceful WM_CLOSE -> chiaki-ng may be frozen/deadlocked; terminate tree.
        }
        catch
        {
            // Fall through to HasExited check / Kill fallback.
        }

        // 3. Hard kill fallback if hung or crashed
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                using var killWaitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                killWaitCts.CancelAfter(1500);
                await process.WaitForExitAsync(killWaitCts.Token).ConfigureAwait(false);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void PostCloseToProcessWindows(int targetPid)
    {
        try
        {
            var target = (uint)targetPid;
            EnumWindows((hWnd, _) =>
            {
                GetWindowThreadProcessId(hWnd, out var windowPid);
                if (windowPid == target)
                {
                    PostMessage(hWnd, WmClose, IntPtr.Zero, IntPtr.Zero);
                }
                return true;
            }, IntPtr.Zero);
        }
        catch
        {
            // Ignore Win32 window enumeration failure.
        }
    }

    private string? TryFindNewSessionLog(HashSet<string> preExistingLogs, DateTimeOffset startedAtUtc)
    {
        try
        {
            if (!Directory.Exists(_chiakiLogDirectory))
            {
                return null;
            }

            var threshold = startedAtUtc.UtcDateTime.AddSeconds(-2);
            return Directory.EnumerateFiles(_chiakiLogDirectory, "chiaki_session_*.log")
                .Select(Path.GetFullPath)
                .Where(fullPath => !preExistingLogs.Contains(fullPath))
                .Select(fullPath => new FileInfo(fullPath))
                .Where(fi => fi.Exists && fi.CreationTimeUtc >= threshold)
                .OrderByDescending(fi => fi.CreationTimeUtc)
                .FirstOrDefault()
                ?.FullName;
        }
        catch
        {
            return null;
        }
    }

    private string? TryFindNewerActiveSessionLog(
        string endedLogPath,
        HashSet<string> preExistingLogs,
        DateTimeOffset startedAtUtc)
    {
        try
        {
            if (!Directory.Exists(_chiakiLogDirectory))
            {
                return null;
            }

            var endedFull = Path.GetFullPath(endedLogPath);
            var endedCreated = File.GetCreationTimeUtc(endedFull);

            foreach (var file in Directory.EnumerateFiles(_chiakiLogDirectory, "chiaki_session_*.log"))
            {
                var full = Path.GetFullPath(file);
                if (string.Equals(full, endedFull, StringComparison.OrdinalIgnoreCase) ||
                    preExistingLogs.Contains(full))
                {
                    continue;
                }

                if (File.GetCreationTimeUtc(full) >= endedCreated &&
                    File.GetCreationTimeUtc(full) >= startedAtUtc.UtcDateTime.AddSeconds(-1) &&
                    !HasStreamSessionEnded(full, out _))
                {
                    return full;
                }
            }
        }
        catch
        {
            // Ignore directory race.
        }

        return null;
    }

    private static Process? TryFindRelaunchedChiakiProcess(
        HashSet<int> knownPids,
        int exitedPid,
        DateTimeOffset startedAtUtc)
    {
        foreach (var name in new[] { "chiaki", "chiaki-ng" })
        {
            Process[] candidates;
            try
            {
                candidates = Process.GetProcessesByName(name);
            }
            catch
            {
                continue;
            }

            Process? adopted = null;
            foreach (var candidate in candidates)
            {
                var keep = false;
                try
                {
                    if (adopted is null &&
                        candidate.Id != exitedPid &&
                        !knownPids.Contains(candidate.Id) &&
                        !candidate.HasExited &&
                        candidate.StartTime.ToUniversalTime() >= startedAtUtc.UtcDateTime.AddSeconds(-2))
                    {
                        adopted = candidate;
                        keep = true;
                    }
                }
                catch
                {
                    // Process may have exited or denied StartTime query.
                }
                finally
                {
                    if (!keep)
                    {
                        candidate.Dispose();
                    }
                }
            }

            if (adopted is not null)
            {
                return adopted;
            }
        }

        return null;
    }
}
