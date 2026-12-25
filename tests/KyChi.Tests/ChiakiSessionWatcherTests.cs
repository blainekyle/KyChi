using System.Diagnostics;
using System.Text;
using KyChi.Services;
using Xunit;

namespace KyChi.Tests;

public sealed class ChiakiSessionWatcherTests : IDisposable
{
    private readonly string _tempLogDir;

    public ChiakiSessionWatcherTests()
    {
        _tempLogDir = Path.Combine(Path.GetTempPath(), $"KyChiSessionTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempLogDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempLogDir))
            {
                Directory.Delete(_tempLogDir, recursive: true);
            }
        }
        catch
        {
            // Ignore cleanup race.
        }
    }

    [Fact]
    public void HasStreamSessionEnded_WhileQFileHandleIsOpenWithoutQuitLine_ReturnsFalse()
    {
        var logPath = Path.Combine(_tempLogDir, "chiaki_session_2026-12-24_23-45-00-000000.log");

        // Simulates Qt QFile::open(QIODevice::ReadWrite) holding the log open during active streaming
        using var openQFileSimulation = new FileStream(
            logPath,
            FileMode.Create,
            FileAccess.ReadWrite,
            FileShare.ReadWrite);

        var activeLogBytes = Encoding.UTF8.GetBytes(
            "[2026-12-24 23:45:01:000000] [I] Chiaki Version 1.10.1\n" +
            "[2026-12-24 23:45:05:000000] [I] Ctrl received Heartbeat, sending reply\n");
        openQFileSimulation.Write(activeLogBytes);
        openQFileSimulation.Flush();

        var ended = ChiakiSessionWatcher.HasStreamSessionEnded(logPath, out _);

        Assert.False(ended);
    }

    [Fact]
    public void HasStreamSessionEnded_WhenSessionQuits_ReturnsTrueWithNormalQuitReason()
    {
        var logPath = Path.Combine(_tempLogDir, "chiaki_session_2026-12-24_23-46-00-000000.log");
        File.WriteAllText(
            logPath,
            "[2026-12-24 23:46:01:000000] [I] Chiaki Version 1.10.1\n" +
            "[2026-12-24 23:50:12:000000] [I] StreamConnection is disconnecting\n" +
            "[2026-12-24 23:50:12:001000] [I] Session has quit\n");

        var ended = ChiakiSessionWatcher.HasStreamSessionEnded(logPath, out var reason);

        Assert.True(ended);
        Assert.Equal(ChiakiStreamEndReason.StreamQuitNormally, reason);
    }

    [Fact]
    public void HasStreamSessionEnded_WhenHolepunchStartupFails_ReturnsStreamFailedToStart()
    {
        var logPath = Path.Combine(_tempLogDir, "chiaki_session_2026-12-24_23-47-00-000000.log");
        File.WriteAllText(
            logPath,
            "[2026-12-24 23:47:01:000000] [I] >> Created session\n" +
            "[2026-12-24 23:47:31:000000] [E] chiaki_holepunch_session_start: Timed out waiting for holepunch session start notifications.\n" +
            "[2026-12-24 23:47:31:000000] [E] !! Failed to start session\n");

        var ended = ChiakiSessionWatcher.HasStreamSessionEnded(logPath, out var reason);

        Assert.True(ended);
        Assert.Equal(ChiakiStreamEndReason.StreamFailedToStart, reason);
    }

    [Fact]
    public async Task WatchSessionAsync_WhenProcessStaysAtMenuAfterStreamEnds_AutomaticallyClosesProcess()
    {
        var watcher = new ChiakiSessionWatcher(_tempLogDir);
        var preExistingLogs = watcher.SnapshotExistingSessionLogs();
        var startedAt = DateTimeOffset.UtcNow;

        // Start a lingering dummy process that would otherwise stay alive for 30 seconds (simulating chiaki-ng menu)
        using var dummyMenuProcess = Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = "/c ping -n 30 127.0.0.1 > nul",
            UseShellExecute = false,
            CreateNoWindow = true
        })!;

        var preExistingPids = new HashSet<int> { dummyMenuProcess.Id };
        var logPath = Path.Combine(_tempLogDir, "chiaki_session_2026-12-24_23-48-00-000000.log");

        // Simulate active stream for 400ms, then stream exit while process stays alive at menu
        var streamLifecycleTask = Task.Run(async () =>
        {
            using (var activeLog = new FileStream(logPath, FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                activeLog.Write(Encoding.UTF8.GetBytes("[I] Chiaki Version 1.10.1\n"));
                activeLog.Flush();
                await Task.Delay(400);
                activeLog.Write(Encoding.UTF8.GetBytes("[I] Session has quit\n"));
                activeLog.Flush();
            }
        });

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var outcome = await watcher.WatchSessionAsync(
            initialProcess: dummyMenuProcess,
            startedAtUtc: startedAt,
            preExistingLogs: preExistingLogs,
            preExistingPids: preExistingPids,
            closeChiakiWhenStreamEnds: true,
            ct: cts.Token);

        await streamLifecycleTask;

        Assert.True(dummyMenuProcess.HasExited, "Watcher should have shut down the lingering process after stream ended.");
        Assert.True(outcome.WasClosedByKyChi);
        Assert.Equal(ChiakiStreamEndReason.StreamQuitNormally, outcome.Reason);
    }

    [Fact]
    public void IsTransientRemoteInUseRetryActive_ProtectsRapidRelaunchRetries_AndExpiresCleanly()
    {
        var logPath = Path.Combine(_tempLogDir, "chiaki_session_2026-12-25_02-32-02-668668.log");
        File.WriteAllText(
            logPath,
            "[2026-12-25 02:32:02:715715] [I] Starting session request for PS5\n" +
            "[2026-12-25 02:32:02:726726] [E] Reported Application Reason: 0x80108b10 (Remote is already in use)\n" +
            "[2026-12-25 02:32:02:726726] [I] Session has quit\n");

        var now = DateTimeOffset.UtcNow;
        File.SetLastWriteTimeUtc(logPath, now.UtcDateTime);

        // Within 14s startup window & fresh write -> active auto-retry (do NOT kill chiaki-ng!)
        Assert.True(ChiakiSessionWatcher.IsTransientRemoteInUseRetryActive(
            logPath,
            startedAtUtc: now.AddSeconds(-2),
            nowUtcOverride: now));

        // Once writes stop (>2.2s idle), retry loop has ended and reason is classified as StreamFailedToStart
        Assert.False(ChiakiSessionWatcher.IsTransientRemoteInUseRetryActive(
            logPath,
            startedAtUtc: now.AddSeconds(-6),
            nowUtcOverride: now.AddSeconds(3)));

        Assert.True(ChiakiSessionWatcher.HasStreamSessionEnded(logPath, out var reason));
        Assert.Equal(ChiakiStreamEndReason.StreamFailedToStart, reason);
    }
}
