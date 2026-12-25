using System.Reflection;
using System.Runtime.InteropServices;

namespace KyChi.Services;

/// <summary>
/// Creates or refreshes Windows Desktop and Start Menu (.lnk) shortcuts pointing to KyChi.exe
/// with its embedded multi-resolution icon, and notifies the Windows Shell to refresh its icon cache.
/// </summary>
public static class ShortcutCreator
{
    private const int ShcneAssocChanged = 0x08000000;
    private const uint ShcnfIdList = 0x0000;

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

    public static IReadOnlyList<string> CreateDesktopAndStartMenuShortcuts(string? executablePathOverride = null)
    {
        var exePath = !string.IsNullOrWhiteSpace(executablePathOverride)
            ? Path.GetFullPath(executablePathOverride)
            : Environment.ProcessPath;

        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            throw new FileNotFoundException("Could not locate KyChi.exe to create shortcuts.", exePath);
        }

        var workingDir = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory;
        var createdPaths = new List<string>(2);

        var desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        if (!string.IsNullOrWhiteSpace(desktopDir) && Directory.Exists(desktopDir))
        {
            var desktopLink = Path.Combine(desktopDir, "KyChi.lnk");
            WriteWindowsShortcut(desktopLink, exePath, workingDir);
            createdPaths.Add(desktopLink);
        }

        var programsDir = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        if (!string.IsNullOrWhiteSpace(programsDir))
        {
            Directory.CreateDirectory(programsDir);
            var startMenuLink = Path.Combine(programsDir, "KyChi.lnk");
            WriteWindowsShortcut(startMenuLink, exePath, workingDir);
            createdPaths.Add(startMenuLink);
        }

        try
        {
            SHChangeNotify(ShcneAssocChanged, ShcnfIdList, IntPtr.Zero, IntPtr.Zero);
        }
        catch
        {
            // Non-critical shell icon refresh hint.
        }

        return createdPaths;
    }

    public static void WriteWindowsShortcut(string shortcutPath, string targetExePath, string workingDirectory, string? iconPathOverride = null)
    {
        var shellType = Type.GetTypeFromProgID("WScript.Shell")
            ?? throw new PlatformNotSupportedException("Windows Script Host Shell COM object is unavailable.");

        object? shell = null;
        object? shortcut = null;
        try
        {
            shell = Activator.CreateInstance(shellType)
                ?? throw new InvalidOperationException("Failed to instantiate WScript.Shell.");

            shortcut = shellType.InvokeMember(
                "CreateShortcut",
                BindingFlags.InvokeMethod,
                binder: null,
                target: shell,
                args: [shortcutPath])
                ?? throw new InvalidOperationException("Failed to create shortcut object.");

            var scType = shortcut.GetType();
            var iconLocation = string.IsNullOrWhiteSpace(iconPathOverride)
                ? $"{targetExePath},0"
                : iconPathOverride;

            scType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, [targetExePath]);
            scType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut, [workingDirectory]);
            scType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, shortcut, [iconLocation]);
            scType.InvokeMember(
                "Description",
                BindingFlags.SetProperty,
                null,
                shortcut,
                ["KyChi — Lightweight Frontend & Launcher for chiaki-ng"]);
            scType.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
        }
        finally
        {
            if (shortcut is not null && Marshal.IsComObject(shortcut))
            {
                _ = Marshal.FinalReleaseComObject(shortcut);
            }
            if (shell is not null && Marshal.IsComObject(shell))
            {
                _ = Marshal.FinalReleaseComObject(shell);
            }
        }
    }
}
