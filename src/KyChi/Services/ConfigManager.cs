using System.Security.Cryptography;
using System.Text.Json;
using KyChi.Models;

namespace KyChi.Services;

public sealed class ConfigManager
{
    private static readonly HashSet<string> AllowedCoverExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp", ".svg"
    };

    private static readonly HashSet<string> AllowedThemes = new(StringComparer.OrdinalIgnoreCase)
    {
        "cobalt", "violet", "emerald", "amber", "crimson", "slate"
    };

    private static readonly HashSet<string> AllowedModels = new(StringComparer.OrdinalIgnoreCase)
    {
        "PS5", "PS5 Pro", "PS4", "PS4 Pro"
    };

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private readonly object _sync = new();
    private KyChiConfig _current;

    public string AppDataDirectory { get; }
    public string ConfigFilePath { get; }
    public string CoversDirectory { get; }

    public ConfigManager(string? customAppDataDirectory = null)
    {
        AppDataDirectory = string.IsNullOrWhiteSpace(customAppDataDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KyChi")
            : Path.GetFullPath(customAppDataDirectory);

        ConfigFilePath = Path.Combine(AppDataDirectory, "config.json");
        CoversDirectory = Path.Combine(AppDataDirectory, "covers");

        Directory.CreateDirectory(AppDataDirectory);
        Directory.CreateDirectory(CoversDirectory);

        _current = LoadFromDisk();
    }

    public KyChiConfig GetSnapshot()
    {
        lock (_sync)
        {
            var json = JsonSerializer.Serialize(_current, JsonOptions);
            return JsonSerializer.Deserialize<KyChiConfig>(json, JsonOptions) ?? new KyChiConfig();
        }
    }

    public KyChiConfig UpdatePreferences(LauncherPreferences updated, string? executablePathOverride)
    {
        lock (_sync)
        {
            _current.Preferences.Fullscreen = updated.Fullscreen;
            _current.Preferences.ExitChiakiOnStreamEnd = updated.ExitChiakiOnStreamEnd;
            _current.Preferences.OnStreamExit = StreamExitActions.Normalize(updated.OnStreamExit);
            _current.Preferences.TargetMonitor = TargetMonitorModes.Normalize(updated.TargetMonitor);
            _current.Preferences.EnableOcrGameAutoLaunch = updated.EnableOcrGameAutoLaunch;
            _current.ChiakiExecutablePath = string.IsNullOrWhiteSpace(executablePathOverride)
                ? null
                : executablePathOverride.Trim();

            SaveToDiskLocked();
            return CloneLocked();
        }
    }

    public KyChiConfig SetExecutableOverride(string? executablePath)
    {
        lock (_sync)
        {
            _current.ChiakiExecutablePath = string.IsNullOrWhiteSpace(executablePath)
                ? null
                : executablePath.Trim();
            SaveToDiskLocked();
            return CloneLocked();
        }
    }

    public ConsoleProfile UpsertProfile(ConsoleProfile input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var nickname = string.IsNullOrWhiteSpace(input.Nickname)
            ? "PlayStation Console"
            : input.Nickname.Trim();

        var chiakiProfile = (input.ChiakiProfileName ?? string.Empty).Trim();
        var model = AllowedModels.TryGetValue(input.ConsoleModel?.Trim() ?? "PS5", out var canonicalModel)
            ? canonicalModel
            : "PS5";
        var theme = AllowedThemes.Contains(input.AccentTheme?.Trim() ?? "")
            ? input.AccentTheme!.Trim().ToLowerInvariant()
            : "cobalt";
        var notes = string.IsNullOrWhiteSpace(input.Notes) ? null : input.Notes.Trim();
        var monitorOverride = string.IsNullOrWhiteSpace(input.TargetMonitorOverride)
            ? null
            : TargetMonitorModes.Normalize(input.TargetMonitorOverride);

        lock (_sync)
        {
            var existing = !string.IsNullOrWhiteSpace(input.Id)
                ? _current.Profiles.FirstOrDefault(p => string.Equals(p.Id, input.Id, StringComparison.Ordinal))
                : null;

            if (existing is null)
            {
                var created = new ConsoleProfile
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Nickname = nickname,
                    ChiakiProfileName = chiakiProfile,
                    ConsoleModel = model,
                    AccentTheme = theme,
                    CoverFileName = SanitizeCoverFileName(input.CoverFileName),
                    FullscreenOverride = input.FullscreenOverride,
                    TargetMonitorOverride = monitorOverride,
                    Notes = notes,
                    LastPlayedAt = input.LastPlayedAt,
                    PlayCount = Math.Max(0, input.PlayCount)
                };
                _current.Profiles.Add(created);
                SaveToDiskLocked();
                return CloneProfile(created);
            }
            else
            {
                existing.Nickname = nickname;
                existing.ChiakiProfileName = chiakiProfile;
                existing.ConsoleModel = model;
                existing.AccentTheme = theme;
                existing.FullscreenOverride = input.FullscreenOverride;
                existing.TargetMonitorOverride = monitorOverride;
                existing.Notes = notes;
                if (input.CoverFileName is not null)
                {
                    existing.CoverFileName = SanitizeCoverFileName(input.CoverFileName);
                }

                SaveToDiskLocked();
                return CloneProfile(existing);
            }
        }
    }

    public bool DeleteProfile(string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId))
        {
            return false;
        }

        lock (_sync)
        {
            var target = _current.Profiles.FirstOrDefault(p => string.Equals(p.Id, profileId, StringComparison.Ordinal));
            if (target is null)
            {
                return false;
            }

            RemoveCoverFileIfUnusedLocked(target.CoverFileName, target.Id);
            _current.Profiles.Remove(target);
            SaveToDiskLocked();
            return true;
        }
    }

    public string ImportCoverImage(string sourceImagePath, string? profileId = null)
    {
        if (string.IsNullOrWhiteSpace(sourceImagePath) || !File.Exists(sourceImagePath))
        {
            throw new FileNotFoundException("Selected cover image does not exist.", sourceImagePath);
        }

        var ext = Path.GetExtension(sourceImagePath);
        if (!AllowedCoverExtensions.Contains(ext))
        {
            throw new InvalidOperationException($"Unsupported image format '{ext}'. Please choose PNG, JPG, WEBP, GIF, BMP, or SVG.");
        }

        var bytes = File.ReadAllBytes(sourceImagePath);
        if (bytes.Length > 20 * 1024 * 1024)
        {
            throw new InvalidOperationException("Cover image must be 20 MB or smaller.");
        }

        var shortHash = Convert.ToHexString(SHA256.HashData(bytes))[..12].ToLowerInvariant();
        var prefix = string.IsNullOrWhiteSpace(profileId) ? "cover" : SanitizeToken(profileId);
        var targetFileName = $"{prefix}-{shortHash}{ext.ToLowerInvariant()}";
        var destPath = Path.Combine(CoversDirectory, targetFileName);

        File.WriteAllBytes(destPath, bytes);

        if (!string.IsNullOrWhiteSpace(profileId))
        {
            lock (_sync)
            {
                var profile = _current.Profiles.FirstOrDefault(p => string.Equals(p.Id, profileId, StringComparison.Ordinal));
                if (profile is not null)
                {
                    var oldCover = profile.CoverFileName;
                    profile.CoverFileName = targetFileName;
                    if (!string.Equals(oldCover, targetFileName, StringComparison.OrdinalIgnoreCase))
                    {
                        RemoveCoverFileIfUnusedLocked(oldCover, profile.Id);
                    }
                    SaveToDiskLocked();
                }
            }
        }

        return targetFileName;
    }

    public void ClearProfileCover(string profileId)
    {
        lock (_sync)
        {
            var profile = _current.Profiles.FirstOrDefault(p => string.Equals(p.Id, profileId, StringComparison.Ordinal));
            if (profile is null)
            {
                return;
            }

            var oldCover = profile.CoverFileName;
            profile.CoverFileName = null;
            RemoveCoverFileIfUnusedLocked(oldCover, profile.Id);
            SaveToDiskLocked();
        }
    }

    public ConsoleProfile? RecordProfileLaunched(string profileId, DateTimeOffset? timestamp = null)
    {
        lock (_sync)
        {
            var profile = _current.Profiles.FirstOrDefault(p => string.Equals(p.Id, profileId, StringComparison.Ordinal));
            if (profile is null)
            {
                return null;
            }

            profile.LastPlayedAt = timestamp ?? DateTimeOffset.UtcNow;
            profile.PlayCount = Math.Max(0, profile.PlayCount) + 1;
            SaveToDiskLocked();
            return CloneProfile(profile);
        }
    }

    private KyChiConfig LoadFromDisk()
    {
        if (!File.Exists(ConfigFilePath))
        {
            var fresh = new KyChiConfig();
            _current = fresh;
            SaveToDiskLocked();
            return fresh;
        }

        try
        {
            var raw = File.ReadAllText(ConfigFilePath);
            var parsed = JsonSerializer.Deserialize<KyChiConfig>(raw, JsonOptions) ?? new KyChiConfig();
            NormalizeConfig(parsed);
            return parsed;
        }
        catch
        {
            try
            {
                var backupPath = $"{ConfigFilePath}.corrupt-{DateTime.UtcNow:yyyyMMddHHmmss}.bak";
                File.Copy(ConfigFilePath, backupPath, overwrite: true);
            }
            catch
            {
                // Ignore backup errors and proceed with clean config.
            }

            var fallback = new KyChiConfig();
            _current = fallback;
            SaveToDiskLocked();
            return fallback;
        }
    }

    public PinnedGameEntry AddManualGame(string gameName, string platform = "PS5")
    {
        if (string.IsNullOrWhiteSpace(gameName))
        {
            throw new ArgumentException("Game title is required.", nameof(gameName));
        }

        var normalizedName = gameName.Trim();
        var normalizedPlatform = string.Equals(platform?.Trim(), "PS4", StringComparison.OrdinalIgnoreCase) ? "PS4" : "PS5";

        lock (_sync)
        {
            var existing = _current.ManualGames.FirstOrDefault(g =>
                string.Equals(g.Name, normalizedName, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                existing.Platform = normalizedPlatform;
                SaveToDiskLocked();
                return existing;
            }

            var entry = new PinnedGameEntry
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = normalizedName,
                Platform = normalizedPlatform
            };
            _current.ManualGames.Insert(0, entry);
            SaveToDiskLocked();
            return entry;
        }
    }

    public bool RemoveManualGame(string id)
    {
        lock (_sync)
        {
            var found = _current.ManualGames.FirstOrDefault(g => string.Equals(g.Id, id, StringComparison.Ordinal));
            if (found is null)
            {
                return false;
            }
            _current.ManualGames.Remove(found);
            SaveToDiskLocked();
            return true;
        }
    }

    private static void NormalizeConfig(KyChiConfig config)
    {
        config.Preferences ??= new LauncherPreferences();
        config.Preferences.OnStreamExit = StreamExitActions.Normalize(config.Preferences.OnStreamExit);
        config.Preferences.TargetMonitor = TargetMonitorModes.Normalize(config.Preferences.TargetMonitor);
        config.Profiles ??= [];
        config.ManualGames ??= [];

        foreach (var profile in config.Profiles)
        {
            if (string.IsNullOrWhiteSpace(profile.Id))
            {
                profile.Id = Guid.NewGuid().ToString("N");
            }
            profile.Nickname = string.IsNullOrWhiteSpace(profile.Nickname) ? "PlayStation Console" : profile.Nickname.Trim();
            profile.ChiakiProfileName = (profile.ChiakiProfileName ?? string.Empty).Trim();
            profile.CoverFileName = SanitizeCoverFileName(profile.CoverFileName);
            if (!AllowedThemes.Contains(profile.AccentTheme ?? ""))
            {
                profile.AccentTheme = "cobalt";
            }
        }
    }

    private void SaveToDiskLocked()
    {
        Directory.CreateDirectory(AppDataDirectory);
        var tempFile = $"{ConfigFilePath}.tmp";
        var json = JsonSerializer.Serialize(_current, JsonOptions);
        File.WriteAllText(tempFile, json);
        File.Move(tempFile, ConfigFilePath, overwrite: true);
    }

    private KyChiConfig CloneLocked()
    {
        var json = JsonSerializer.Serialize(_current, JsonOptions);
        return JsonSerializer.Deserialize<KyChiConfig>(json, JsonOptions) ?? new KyChiConfig();
    }

    private static ConsoleProfile CloneProfile(ConsoleProfile profile)
    {
        var json = JsonSerializer.Serialize(profile, JsonOptions);
        return JsonSerializer.Deserialize<ConsoleProfile>(json, JsonOptions) ?? new ConsoleProfile();
    }

    private void RemoveCoverFileIfUnusedLocked(string? fileName, string excludingProfileId)
    {
        var safeName = SanitizeCoverFileName(fileName);
        if (string.IsNullOrWhiteSpace(safeName))
        {
            return;
        }

        var stillReferenced = _current.Profiles.Any(p =>
            !string.Equals(p.Id, excludingProfileId, StringComparison.Ordinal) &&
            string.Equals(p.CoverFileName, safeName, StringComparison.OrdinalIgnoreCase));

        if (stillReferenced)
        {
            return;
        }

        var fullPath = Path.Combine(CoversDirectory, safeName);
        try
        {
            if (File.Exists(fullPath))
            {
                File.Delete(fullPath);
            }
        }
        catch
        {
            // Non-fatal cleanup failure.
        }
    }

    private static string? SanitizeCoverFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        var justName = Path.GetFileName(fileName.Trim());
        return string.IsNullOrWhiteSpace(justName) ? null : justName;
    }

    private static string SanitizeToken(string value)
    {
        var chars = value.Where(char.IsLetterOrDigit).Take(16).ToArray();
        return chars.Length == 0 ? "cover" : new string(chars).ToLowerInvariant();
    }
}
