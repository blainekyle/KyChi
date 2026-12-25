using System.Diagnostics;
using KyChi.Models;

namespace KyChi.Services;

public sealed record LaunchedChiakiSession(
    Process Process,
    int ProcessId,
    ConsoleProfile Profile,
    string ExecutablePath,
    IReadOnlyList<string> Arguments,
    DateTimeOffset StartedAt,
    HashSet<string> PreExistingLogs,
    HashSet<int> PreExistingPids);

public sealed class ChiakiProcessLauncher
{
    public static IReadOnlyList<string> BuildArguments(
        ConsoleProfile profile,
        LauncherPreferences preferences,
        bool configureOnly = false)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(preferences);

        var args = new List<string>();

        var targetProfile = profile.ChiakiProfileName?.Trim();
        if (!string.IsNullOrEmpty(targetProfile))
        {
            args.Add("--profile");
            args.Add(targetProfile);
        }

        if (!configureOnly)
        {
            var effectiveFullscreen = profile.FullscreenOverride ?? preferences.Fullscreen;
            if (effectiveFullscreen)
            {
                args.Add("--fullscreen");
            }

            if (preferences.ExitChiakiOnStreamEnd)
            {
                args.Add("--exit-app-on-stream-exit");
            }
        }

        return args;
    }

    public static string FormatCommandPreview(string? executablePath, IReadOnlyList<string> arguments)
    {
        var exeDisplay = string.IsNullOrWhiteSpace(executablePath)
            ? "chiaki.exe"
            : Path.GetFileName(executablePath);

        if (arguments.Count == 0)
        {
            return exeDisplay;
        }

        var formattedArgs = arguments.Select(arg =>
            arg.Any(char.IsWhiteSpace) || arg.Contains('"')
                ? $"\"{arg.Replace("\"", "\\\"")}\""
                : arg);

        return $"{exeDisplay} {string.Join(' ', formattedArgs)}";
    }

    public LaunchedChiakiSession LaunchStream(
        string executablePath,
        ConsoleProfile profile,
        LauncherPreferences preferences,
        HashSet<string>? preExistingLogs = null,
        HashSet<int>? preExistingPids = null)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
        {
            throw new FileNotFoundException("chiaki-ng executable was not found.", executablePath);
        }

        var logsSnapshot = preExistingLogs ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pidsSnapshot = preExistingPids ?? [];
        var startedAt = DateTimeOffset.UtcNow;

        var args = BuildArguments(profile, preferences, configureOnly: false);
        var process = SpawnProcess(executablePath, args);
        pidsSnapshot.Add(process.Id);

        return new LaunchedChiakiSession(
            Process: process,
            ProcessId: process.Id,
            Profile: profile,
            ExecutablePath: executablePath,
            Arguments: args,
            StartedAt: startedAt,
            PreExistingLogs: logsSnapshot,
            PreExistingPids: pidsSnapshot);
    }

    public Process LaunchForConfiguration(string executablePath, string? chiakiProfileName = null)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
        {
            throw new FileNotFoundException("chiaki-ng executable was not found.", executablePath);
        }

        var args = new List<string>();
        if (!string.IsNullOrWhiteSpace(chiakiProfileName))
        {
            args.Add("--profile");
            args.Add(chiakiProfileName.Trim());
        }

        return SpawnProcess(executablePath, args);
    }

    private static Process SpawnProcess(string executablePath, IReadOnlyList<string> arguments)
    {
        var fullExePath = Path.GetFullPath(executablePath);
        var workingDir = Path.GetDirectoryName(fullExePath) ?? AppContext.BaseDirectory;

        var psi = new ProcessStartInfo
        {
            FileName = fullExePath,
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            CreateNoWindow = false
        };

        foreach (var arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Windows failed to start the chiaki-ng process.");

        return process;
    }
}
