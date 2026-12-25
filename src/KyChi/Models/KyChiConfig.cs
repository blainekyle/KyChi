using System.Text.Json.Serialization;

namespace KyChi.Models;

public sealed class KyChiConfig
{
    public int SchemaVersion { get; set; } = 2;

    /// <summary>
    /// Optional user-specified override path to chiaki.exe / chiaki-ng.exe.
    /// </summary>
    public string? ChiakiExecutablePath { get; set; }

    public LauncherPreferences Preferences { get; set; } = new();

    public List<ConsoleProfile> Profiles { get; set; } = [];

    /// <summary>
    /// Optional manually pinned game titles for OCR auto-launch even without PSN sync.
    /// </summary>
    public List<PinnedGameEntry> ManualGames { get; set; } = [];
}

public sealed class LauncherPreferences
{
    /// <summary>
    /// Pass --fullscreen when launching chiaki-ng unless overridden on the profile.
    /// </summary>
    public bool Fullscreen { get; set; } = true;

    /// <summary>
    /// Pass --exit-app-on-stream-exit and automatically close chiaki-ng's menu when a stream session ends.
    /// </summary>
    public bool ExitChiakiOnStreamEnd { get; set; } = true;

    /// <summary>
    /// Action after chiaki-ng exits: "reopen" (restore KyChi UI) or "exit" (terminate KyChi completely).
    /// </summary>
    public string OnStreamExit { get; set; } = StreamExitActions.Reopen;

    /// <summary>
    /// Multi-monitor placement target: "kychi" (same monitor as KyChi window), "primary",
    /// or a specific Windows display DeviceName (e.g. "\\.\DISPLAY2").
    /// </summary>
    public string TargetMonitor { get; set; } = TargetMonitorModes.FollowKyChi;

    /// <summary>
    /// When launching a specific game card, run procedural WinRT OCR navigation in PS5 Switcher/Home.
    /// </summary>
    public bool EnableOcrGameAutoLaunch { get; set; } = true;
}

public static class TargetMonitorModes
{
    public const string FollowKyChi = "kychi";
    public const string Primary = "primary";

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return FollowKyChi;
        }
        var trimmed = value.Trim();
        if (string.Equals(trimmed, FollowKyChi, StringComparison.OrdinalIgnoreCase))
        {
            return FollowKyChi;
        }
        if (string.Equals(trimmed, Primary, StringComparison.OrdinalIgnoreCase))
        {
            return Primary;
        }
        return trimmed;
    }
}

public static class StreamExitActions
{
    public const string Reopen = "reopen";
    public const string Exit = "exit";

    public static string Normalize(string? value) =>
        string.Equals(value, Exit, StringComparison.OrdinalIgnoreCase) ? Exit : Reopen;
}

public sealed class ConsoleProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>
    /// Friendly display name in KyChi (e.g., "Living Room PS5").
    /// </summary>
    public string Nickname { get; set; } = "PlayStation 5";

    /// <summary>
    /// Target chiaki-ng profile name passed via --profile &lt;name&gt;.
    /// Empty string targets chiaki-ng's default "Chiaki" profile without --profile.
    /// </summary>
    public string ChiakiProfileName { get; set; } = string.Empty;

    /// <summary>
    /// Console badge/style: "PS5", "PS5 Pro", "PS4", or "PS4 Pro".
    /// </summary>
    public string ConsoleModel { get; set; } = "PS5";

    /// <summary>
    /// Stored filename inside %APPDATA%\KyChi\covers\ when custom cover art is assigned.
    /// </summary>
    public string? CoverFileName { get; set; }

    /// <summary>
    /// Visual theme key used for procedural placeholder cover art &amp; ambient glow.
    /// </summary>
    public string AccentTheme { get; set; } = "cobalt";

    /// <summary>
    /// Optional per-profile override for --fullscreen (null = inherit global preference).
    /// </summary>
    public bool? FullscreenOverride { get; set; }

    /// <summary>
    /// Optional per-profile target monitor override (null/empty = inherit global TargetMonitor).
    /// </summary>
    public string? TargetMonitorOverride { get; set; }

    /// <summary>
    /// Optional short subtitle or tag (e.g., "Gigabit LAN • HDR").
    /// </summary>
    public string? Notes { get; set; }

    public DateTimeOffset? LastPlayedAt { get; set; }

    public int PlayCount { get; set; }
}

public sealed class PinnedGameEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string Platform { get; set; } = "PS5";
    public string? ImageUrl { get; set; }
    public DateTimeOffset? LastLaunchedAt { get; set; }
}

public sealed class PsnGameItem
{
    public string TitleId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Platform { get; set; } = "PS5";
    public string? IconUrl { get; set; }
    public string? BannerUrl { get; set; }
    public string? CachedThumbFileName { get; set; }
    public DateTimeOffset? LastPlayedAt { get; set; }
    public string? PlayDurationFormatted { get; set; }
    public int PlayCount { get; set; }
    public bool IsManual { get; set; }
}

public sealed class MonitorDisplayInfo
{
    public string DeviceName { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public bool IsPrimary { get; init; }
    public int X { get; init; }
    public int Y { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
}

public sealed class ChiakiDetectionResult
{
    public bool IsInstalled { get; init; }
    public string? ExecutablePath { get; init; }
    public string? Version { get; init; }
    public string? DetectionSource { get; init; }
    public bool IsOverrideInvalid { get; init; }
    public string? ConfiguredOverridePath { get; init; }
    public bool IsWingetAvailable { get; init; }
    public string? WingetPath { get; init; }
    public IReadOnlyList<string> CheckedLocations { get; init; } = [];
}

public sealed class DiscoveredChiakiProfile
{
    /// <summary>
    /// Empty string represents chiaki-ng's built-in Default profile; non-empty is passed to --profile.
    /// </summary>
    public string ChiakiProfileName { get; init; } = string.Empty;
    public string DisplayLabel { get; init; } = string.Empty;
    public string? ConsoleNickname { get; init; }
    public string ConsoleModel { get; init; } = "PS5";
    public bool HasRegisteredConsole { get; init; }
    public bool HasAutoConnect { get; init; }
    public string? WindowType { get; init; }
    [JsonIgnore]
    public string RegistrySubKey { get; init; } = string.Empty;
}
