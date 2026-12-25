using System.Diagnostics;
using KyChi.Models;
using Microsoft.Win32;

namespace KyChi.Services;

public sealed class ChiakiDetector
{
    private static readonly string[] ExecutableNames = ["chiaki.exe", "chiaki-ng.exe"];

    public const string OfficialReleasesUrl = "https://github.com/chiaki-ng/chiaki-ng/releases";
    public const string WingetPackageId = "StreetPea.chiaki-ng";

    public ChiakiDetectionResult Detect(string? configuredOverridePath = null)
    {
        var checkedLocations = new List<string>();
        var wingetPath = FindWingetExecutable();
        var isOverrideInvalid = false;

        // 1. User-configured override path in config.json
        if (!string.IsNullOrWhiteSpace(configuredOverridePath))
        {
            var trimmed = configuredOverridePath.Trim().Trim('"');
            checkedLocations.Add($"Config override: {trimmed}");

            if (File.Exists(trimmed))
            {
                return BuildFoundResult(
                    trimmed,
                    source: "Custom path override",
                    wingetPath: wingetPath,
                    checkedLocations: checkedLocations,
                    configuredOverridePath: trimmed);
            }

            // Also check if user selected the directory containing chiaki.exe
            if (Directory.Exists(trimmed))
            {
                foreach (var exeName in ExecutableNames)
                {
                    var candidate = Path.Combine(trimmed, exeName);
                    if (File.Exists(candidate))
                    {
                        return BuildFoundResult(
                            candidate,
                            source: "Custom directory override",
                            wingetPath: wingetPath,
                            checkedLocations: checkedLocations,
                            configuredOverridePath: trimmed);
                    }
                }
            }

            isOverrideInvalid = true;
        }

        // 2. PATH environment variable
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            foreach (var exeName in ExecutableNames)
            {
                try
                {
                    var candidate = Path.Combine(dir, exeName);
                    if (File.Exists(candidate))
                    {
                        checkedLocations.Add($"PATH: {candidate}");
                        return BuildFoundResult(
                            candidate,
                            source: "System PATH",
                            wingetPath: wingetPath,
                            checkedLocations: checkedLocations,
                            configuredOverridePath: configuredOverridePath,
                            isOverrideInvalid: isOverrideInvalid);
                    }
                }
                catch
                {
                    // Ignore malformed PATH entries.
                }
            }
        }
        checkedLocations.Add("System PATH (chiaki.exe / chiaki-ng.exe)");

        // 3. Common Windows installation folders & WinGet package directories
        foreach (var (candidatePath, label) in EnumerateStandardCandidatePaths())
        {
            checkedLocations.Add(candidatePath);
            if (File.Exists(candidatePath))
            {
                return BuildFoundResult(
                    candidatePath,
                    source: label,
                    wingetPath: wingetPath,
                    checkedLocations: checkedLocations,
                    configuredOverridePath: configuredOverridePath,
                    isOverrideInvalid: isOverrideInvalid);
            }
        }

        // 4. Windows Uninstall Registry (Inno Setup / WinGet / MSI)
        var regMatch = FindInUninstallRegistry(checkedLocations);
        if (regMatch is not null)
        {
            return BuildFoundResult(
                regMatch.Value.ExePath,
                source: "Windows Registry (Installed Apps)",
                wingetPath: wingetPath,
                checkedLocations: checkedLocations,
                configuredOverridePath: configuredOverridePath,
                isOverrideInvalid: isOverrideInvalid,
                registryVersion: regMatch.Value.Version);
        }

        return new ChiakiDetectionResult
        {
            IsInstalled = false,
            ExecutablePath = null,
            Version = null,
            DetectionSource = null,
            ConfiguredOverridePath = configuredOverridePath,
            IsOverrideInvalid = isOverrideInvalid,
            IsWingetAvailable = wingetPath is not null,
            WingetPath = wingetPath,
            CheckedLocations = checkedLocations
        };
    }

    /// <summary>
    /// Reads HKCU\Software\Chiaki in read-only mode to discover existing chiaki-ng profiles.
    /// Strictly ignores credentials, PSN tokens, registration keys, and PINs.
    /// </summary>
    public IReadOnlyList<DiscoveredChiakiProfile> DiscoverChiakiProfiles()
    {
        var results = new List<DiscoveredChiakiProfile>();
        try
        {
            using var chiakiOrgKey = Registry.CurrentUser.OpenSubKey(@"Software\Chiaki", writable: false);
            if (chiakiOrgKey is null)
            {
                return results;
            }

            // Collect known named profiles from HKCU\Software\Chiaki\Chiaki\profiles as well as Chiaki-* subkeys
            var profileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            using (var defaultKey = chiakiOrgKey.OpenSubKey("Chiaki", writable: false))
            {
                if (defaultKey is not null)
                {
                    var defaultInfo = InspectProfileSubKey(defaultKey, chiakiProfileName: string.Empty, subKeyName: "Chiaki");
                    if (defaultInfo is not null)
                    {
                        results.Add(defaultInfo);
                    }

                    using var profilesArrayKey = defaultKey.OpenSubKey("profiles", writable: false);
                    if (profilesArrayKey is not null)
                    {
                        foreach (var indexName in profilesArrayKey.GetSubKeyNames())
                        {
                            using var itemSettings = profilesArrayKey.OpenSubKey($@"{indexName}\settings", writable: false);
                            var pName = itemSettings?.GetValue("profile_name")?.ToString()?.Trim();
                            if (!string.IsNullOrWhiteSpace(pName))
                            {
                                profileNames.Add(pName);
                            }
                        }
                    }
                }
            }

            foreach (var subKeyName in chiakiOrgKey.GetSubKeyNames())
            {
                if (subKeyName.StartsWith("Chiaki-", StringComparison.OrdinalIgnoreCase) && subKeyName.Length > "Chiaki-".Length)
                {
                    profileNames.Add(subKeyName["Chiaki-".Length..]);
                }
            }

            foreach (var profileName in profileNames.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            {
                var subKeyName = $"Chiaki-{profileName}";
                using var profileKey = chiakiOrgKey.OpenSubKey(subKeyName, writable: false);
                if (profileKey is null)
                {
                    results.Add(new DiscoveredChiakiProfile
                    {
                        ChiakiProfileName = profileName,
                        DisplayLabel = profileName,
                        ConsoleModel = "PS5",
                        HasRegisteredConsole = false,
                        HasAutoConnect = false,
                        RegistrySubKey = subKeyName
                    });
                    continue;
                }

                var info = InspectProfileSubKey(profileKey, profileName, subKeyName);
                if (info is not null)
                {
                    results.Add(info);
                }
            }
        }
        catch
        {
            // Registry layout may not exist yet if chiaki-ng has never run; return empty gracefully.
        }

        return results;
    }

    public static string? FindWingetExecutable()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            var winAppsWinget = Path.Combine(localAppData, "Microsoft", "WindowsApps", "winget.exe");
            if (File.Exists(winAppsWinget))
            {
                return winAppsWinget;
            }
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                var candidate = Path.Combine(dir, "winget.exe");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch
            {
                // Ignore invalid directory strings.
            }
        }

        return null;
    }

    private static DiscoveredChiakiProfile? InspectProfileSubKey(RegistryKey profileKey, string chiakiProfileName, string subKeyName)
    {
        string? firstConsoleNickname = null;
        var consoleModel = "PS5";
        var hasRegisteredConsole = false;

        using (var hostsKey = profileKey.OpenSubKey("registered_hosts", writable: false))
        {
            if (hostsKey is not null)
            {
                foreach (var indexKeyName in hostsKey.GetSubKeyNames().OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
                {
                    if (!int.TryParse(indexKeyName, out _))
                    {
                        continue;
                    }

                    using var hostEntry = hostsKey.OpenSubKey(indexKeyName, writable: false);
                    if (hostEntry is null)
                    {
                        continue;
                    }

                    var nickname = hostEntry.GetValue("server_nickname")?.ToString()?.Trim();
                    var targetObj = hostEntry.GetValue("target");
                    if (!string.IsNullOrWhiteSpace(nickname) || targetObj is not null)
                    {
                        hasRegisteredConsole = true;
                        firstConsoleNickname ??= nickname;
                        if (targetObj is not null && int.TryParse(targetObj.ToString(), out var targetVal))
                        {
                            // In libchiaki ChiakiTarget enum, PS5 targets are >= 1000000 (CHIAKI_TARGET_PS5_UNKNOWN = 1000000, PS5_1 = 1000100)
                            consoleModel = targetVal >= 1000 ? "PS5" : "PS4";
                        }
                        break;
                    }
                }
            }
        }

        var hasAutoConnect = false;
        string? windowType = null;
        using (var settingsKey = profileKey.OpenSubKey("settings", writable: false))
        {
            if (settingsKey is not null)
            {
                var autoMac = settingsKey.GetValue("auto_connect_mac");
                hasAutoConnect = autoMac switch
                {
                    byte[] bytes => bytes.Length > 0 && bytes.Any(b => b != 0),
                    string str => !string.IsNullOrWhiteSpace(str),
                    _ => false
                };
                windowType = settingsKey.GetValue("window_type")?.ToString();
            }
        }

        // Only emit the Default ("Chiaki") profile if chiaki-ng has actually initialized it with settings or a host
        if (string.IsNullOrEmpty(chiakiProfileName) && !hasRegisteredConsole && profileKey.GetValue("version") is null)
        {
            return null;
        }

        var label = string.IsNullOrEmpty(chiakiProfileName)
            ? (string.IsNullOrWhiteSpace(firstConsoleNickname) ? "Default Profile" : $"{firstConsoleNickname} (Default)")
            : (string.IsNullOrWhiteSpace(firstConsoleNickname) ? chiakiProfileName : $"{firstConsoleNickname} ({chiakiProfileName})");

        return new DiscoveredChiakiProfile
        {
            ChiakiProfileName = chiakiProfileName,
            DisplayLabel = label,
            ConsoleNickname = firstConsoleNickname,
            ConsoleModel = consoleModel,
            HasRegisteredConsole = hasRegisteredConsole,
            HasAutoConnect = hasAutoConnect,
            WindowType = windowType,
            RegistrySubKey = subKeyName
        };
    }

    private static IEnumerable<(string Path, string Label)> EnumerateStandardCandidatePaths()
    {
        var roots = new List<(string? Dir, string Label)>
        {
            (Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Program Files"),
            (Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Program Files (x86)"),
            (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"), "Local Programs"),
            (Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Local AppData")
        };

        string[] folderNames = ["chiaki-ng", "Chiaki-ng", "Chiaki"];

        foreach (var (root, label) in roots)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            foreach (var folder in folderNames)
            {
                foreach (var exe in ExecutableNames)
                {
                    yield return (Path.Combine(root, folder, exe), label);
                }
            }
        }

        // WinGet portable/links folders
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            var wingetLinks = Path.Combine(localAppData, "Microsoft", "WinGet", "Links");
            foreach (var exe in ExecutableNames)
            {
                yield return (Path.Combine(wingetLinks, exe), "WinGet Links");
            }

            var wingetPackages = Path.Combine(localAppData, "Microsoft", "WinGet", "Packages");
            if (Directory.Exists(wingetPackages))
            {
                string[] packageDirs = [];
                try
                {
                    packageDirs = Directory.GetDirectories(wingetPackages, "StreetPea.chiaki-ng*");
                }
                catch
                {
                    // Ignore inaccessible directories.
                }

                foreach (var pkgDir in packageDirs)
                {
                    foreach (var exe in ExecutableNames)
                    {
                        string[] matches = [];
                        try
                        {
                            matches = Directory.GetFiles(pkgDir, exe, SearchOption.AllDirectories);
                        }
                        catch
                        {
                            // Ignore search errors.
                        }

                        foreach (var match in matches)
                        {
                            yield return (match, "WinGet Package Cache");
                        }
                    }
                }
            }
        }
    }

    private static (string ExePath, string? Version)? FindInUninstallRegistry(List<string> checkedLocations)
    {
        (RegistryKey Hive, string SubKey)[] uninstallRoots =
        [
            (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
            (Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall")
        ];

        checkedLocations.Add("Windows Uninstall Registry (HKLM/HKCU)");

        foreach (var (hive, subKeyPath) in uninstallRoots)
        {
            try
            {
                using var root = hive.OpenSubKey(subKeyPath, writable: false);
                if (root is null)
                {
                    continue;
                }

                foreach (var subName in root.GetSubKeyNames())
                {
                    using var entry = root.OpenSubKey(subName, writable: false);
                    var displayName = entry?.GetValue("DisplayName")?.ToString();
                    if (string.IsNullOrWhiteSpace(displayName) ||
                        !displayName.Contains("chiaki", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var version = entry?.GetValue("DisplayVersion")?.ToString()?.Trim();
                    var installLocation = entry?.GetValue("InstallLocation")?.ToString()?.Trim().Trim('"');
                    if (!string.IsNullOrWhiteSpace(installLocation) && Directory.Exists(installLocation))
                    {
                        foreach (var exe in ExecutableNames)
                        {
                            var candidate = Path.Combine(installLocation, exe);
                            if (File.Exists(candidate))
                            {
                                return (candidate, version);
                            }
                        }
                    }

                    var displayIcon = entry?.GetValue("DisplayIcon")?.ToString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(displayIcon))
                    {
                        var iconPath = displayIcon.Split(',')[0].Trim().Trim('"');
                        if (iconPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(iconPath))
                        {
                            return (iconPath, version);
                        }
                    }
                }
            }
            catch
            {
                // Continue scanning remaining registry hives.
            }
        }

        return null;
    }

    private static ChiakiDetectionResult BuildFoundResult(
        string exePath,
        string source,
        string? wingetPath,
        List<string> checkedLocations,
        string? configuredOverridePath = null,
        bool isOverrideInvalid = false,
        string? registryVersion = null)
    {
        var fullPath = Path.GetFullPath(exePath);
        var version = registryVersion ?? TryResolveVersion(fullPath);

        return new ChiakiDetectionResult
        {
            IsInstalled = true,
            ExecutablePath = fullPath,
            Version = version,
            DetectionSource = source,
            ConfiguredOverridePath = configuredOverridePath,
            IsOverrideInvalid = isOverrideInvalid,
            IsWingetAvailable = wingetPath is not null,
            WingetPath = wingetPath,
            CheckedLocations = checkedLocations
        };
    }

    private static string? TryResolveVersion(string exePath)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(exePath);
            if (!string.IsNullOrWhiteSpace(info.ProductVersion))
            {
                return info.ProductVersion.Split('+')[0].Trim();
            }
            if (!string.IsNullOrWhiteSpace(info.FileVersion))
            {
                return info.FileVersion.Trim();
            }
        }
        catch
        {
            // Ignore PE version lookup errors.
        }

        // Fallback: check Uninstall registry for matching InstallLocation
        try
        {
            var dir = Path.GetDirectoryName(exePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                var dummy = new List<string>();
                var reg = FindInUninstallRegistry(dummy);
                if (reg is not null && !string.IsNullOrWhiteSpace(reg.Value.Version))
                {
                    return reg.Value.Version;
                }
            }
        }
        catch
        {
            // Ignore fallback error.
        }

        return null;
    }
}
