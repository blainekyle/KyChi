using System.Diagnostics;
using System.Text;

namespace KyChi.Services;

public sealed record WingetInstallProgress(string Stage, string Message, bool IsCompleted = false, bool IsSuccess = false);

public sealed class WingetInstallerService
{
    private readonly SemaphoreSlim _installGate = new(1, 1);

    public async Task<(bool Success, int ExitCode, string Summary)> InstallChiakiAsync(
        Action<WingetInstallProgress> onProgress,
        CancellationToken cancellationToken = default)
    {
        if (!await _installGate.WaitAsync(0, cancellationToken))
        {
            return (false, -1, "A winget installation is already running.");
        }

        try
        {
            var wingetExe = ChiakiDetector.FindWingetExecutable();
            if (string.IsNullOrWhiteSpace(wingetExe))
            {
                onProgress(new WingetInstallProgress("error", "winget was not found on this system.", IsCompleted: true, IsSuccess: false));
                return (false, -1, "winget is not available on this system.");
            }

            onProgress(new WingetInstallProgress("starting", $"Starting: winget install --id={ChiakiDetector.WingetPackageId} -e"));

            var psi = new ProcessStartInfo
            {
                FileName = wingetExe,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            psi.ArgumentList.Add("install");
            psi.ArgumentList.Add($"--id={ChiakiDetector.WingetPackageId}");
            psi.ArgumentList.Add("-e");
            psi.ArgumentList.Add("--accept-package-agreements");
            psi.ArgumentList.Add("--accept-source-agreements");
            psi.ArgumentList.Add("--disable-interactivity");

            using var process = new Process { StartInfo = psi };
            if (!process.Start())
            {
                onProgress(new WingetInstallProgress("error", "Failed to start winget process.", IsCompleted: true, IsSuccess: false));
                return (false, -1, "Failed to start winget process.");
            }

            var tailLines = new Queue<string>();
            var sync = new object();

            void HandleLine(string? raw)
            {
                var cleaned = CleanConsoleLine(raw);
                if (string.IsNullOrWhiteSpace(cleaned))
                {
                    return;
                }

                lock (sync)
                {
                    tailLines.Enqueue(cleaned);
                    while (tailLines.Count > 8)
                    {
                        tailLines.Dequeue();
                    }
                }

                onProgress(new WingetInstallProgress("running", cleaned));
            }

            var stdoutTask = PumpLinesAsync(process.StandardOutput, HandleLine, cancellationToken);
            var stderrTask = PumpLinesAsync(process.StandardError, HandleLine, cancellationToken);

            try
            {
                await process.WaitForExitAsync(cancellationToken);
                await Task.WhenAll(stdoutTask, stderrTask);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }
                catch
                {
                    // Best-effort cancellation cleanup.
                }
                throw;
            }

            var exitCode = process.ExitCode;
            // Note: winget exit code 0 = installed, -1978335189 (0x8A15002B) = already installed / no applicable upgrade
            var alreadyInstalledCode = unchecked((int)0x8A15002B);
            var success = exitCode == 0 || exitCode == alreadyInstalledCode;

            string summary;
            lock (sync)
            {
                summary = tailLines.Count > 0
                    ? string.Join(" | ", tailLines.TakeLast(2))
                    : (success ? "chiaki-ng installation finished." : $"winget exited with code {exitCode}.");
            }

            onProgress(new WingetInstallProgress(
                success ? "completed" : "failed",
                success ? "Installation complete! Re-checking chiaki-ng..." : $"winget finished with exit code {exitCode}.",
                IsCompleted: true,
                IsSuccess: success));

            return (success, exitCode, summary);
        }
        finally
        {
            _installGate.Release();
        }
    }

    private static async Task PumpLinesAsync(StreamReader reader, Action<string?> onLine, CancellationToken ct)
    {
        var buffer = new char[256];
        var sb = new StringBuilder();

        while (!ct.IsCancellationRequested)
        {
            var read = await reader.ReadAsync(buffer.AsMemory(), ct);
            if (read <= 0)
            {
                break;
            }

            for (var i = 0; i < read; i++)
            {
                var ch = buffer[i];
                if (ch == '\r' || ch == '\n')
                {
                    if (sb.Length > 0)
                    {
                        onLine(sb.ToString());
                        sb.Clear();
                    }
                }
                else
                {
                    sb.Append(ch);
                }
            }
        }

        if (sb.Length > 0)
        {
            onLine(sb.ToString());
        }
    }

    private static string CleanConsoleLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return string.Empty;
        }

        var trimmed = line.Trim();
        // Filter winget spinner-only frames (-, \, |, /) and raw progress bars full of block characters
        if (trimmed.Length <= 2 && (trimmed is "-" or "\\" or "|" or "/"))
        {
            return string.Empty;
        }

        return trimmed;
    }
}
