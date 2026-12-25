using System.Diagnostics;
using System.Runtime.InteropServices;
using KyChi.Models;
using Microsoft.Win32;

namespace KyChi.Services;

/// <summary>
/// Solves chiaki-ng's primary-monitor lock without elevated privileges:
/// 1) Pre-seeds HKCU\Software\Chiaki\&lt;profile&gt;\settings\geometry = "@Rect(x y w h)" before spawning
///    chiaki.exe so QmlMainWindow::show() creates its QWindow directly on the target monitor from frame 0.
/// 2) Verifies and repositions chiaki-ng's top-level HWND onto the target monitor via user-mode SetWindowPos
///    after startup / fullscreen activation if Qt ever drifts.
/// </summary>
public sealed class ChiakiMonitorService
{
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out Win32Rect lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags);

    [StructLayout(LayoutKind.Sequential)]
    public struct Win32Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public Rectangle ToRectangle() => Rectangle.FromLTRB(Left, Top, Right, Bottom);
    }

    public IReadOnlyList<MonitorDisplayInfo> GetAvailableMonitors()
    {
        var screens = Screen.AllScreens;
        var list = new List<MonitorDisplayInfo>(screens.Length);

        for (var i = 0; i < screens.Length; i++)
        {
            var s = screens[i];
            var b = s.Bounds;
            var primarySuffix = s.Primary ? " (Primary)" : "";
            list.Add(new MonitorDisplayInfo
            {
                DeviceName = s.DeviceName,
                Label = $"Display {i + 1} — {b.Width}×{b.Height}{primarySuffix}",
                IsPrimary = s.Primary,
                X = b.X,
                Y = b.Y,
                Width = b.Width,
                Height = b.Height
            });
        }

        return list;
    }

    public Screen ResolveTargetScreen(
        ConsoleProfile profile,
        LauncherPreferences preferences,
        Screen? kyChiWindowScreen)
    {
        var requested = !string.IsNullOrWhiteSpace(profile.TargetMonitorOverride)
            ? TargetMonitorModes.Normalize(profile.TargetMonitorOverride)
            : TargetMonitorModes.Normalize(preferences.TargetMonitor);

        if (string.Equals(requested, TargetMonitorModes.FollowKyChi, StringComparison.OrdinalIgnoreCase))
        {
            return kyChiWindowScreen ?? Screen.PrimaryScreen ?? Screen.AllScreens.First();
        }

        if (string.Equals(requested, TargetMonitorModes.Primary, StringComparison.OrdinalIgnoreCase))
        {
            return Screen.PrimaryScreen ?? Screen.AllScreens.First();
        }

        var matched = Screen.AllScreens.FirstOrDefault(s =>
            string.Equals(s.DeviceName, requested, StringComparison.OrdinalIgnoreCase));

        return matched ?? kyChiWindowScreen ?? Screen.PrimaryScreen ?? Screen.AllScreens.First();
    }

    /// <summary>
    /// Formats a rectangle into Qt QSettings Win32 string representation: "@Rect(x y width height)".
    /// </summary>
    public static string FormatQtRectString(Rectangle rect) =>
        $"@Rect({rect.X} {rect.Y} {rect.Width} {rect.Height})";

    /// <summary>
    /// Pre-writes settings\geometry in HKCU\Software\Chiaki\Chiaki (or Chiaki-&lt;profile&gt;)
    /// so QmlMainWindow::show() spawns directly on targetScreen before entering fullscreen.
    /// </summary>
    public void PreSeedChiakiProfileMonitorGeometry(string? chiakiProfileName, Screen targetScreen)
    {
        try
        {
            var profileKeyName = string.IsNullOrWhiteSpace(chiakiProfileName)
                ? "Chiaki"
                : $"Chiaki-{chiakiProfileName.Trim()}";

            var workingArea = targetScreen.WorkingArea;
            // Inset slightly inside WorkingArea so Qt unambiguously associates QWindow::screen() with targetScreen
            var insetWidth = Math.Max(640, workingArea.Width - 40);
            var insetHeight = Math.Max(480, workingArea.Height - 60);
            var seededRect = new Rectangle(
                workingArea.X + 20,
                workingArea.Y + 20,
                insetWidth,
                insetHeight);

            using var settingsKey = Registry.CurrentUser.CreateSubKey($@"Software\Chiaki\{profileKeyName}\settings", writable: true);
            settingsKey?.SetValue("geometry", FormatQtRectString(seededRect), RegistryValueKind.String);
        }
        catch
        {
            // Non-fatal; Layer 2 SetWindowPos enforcement will still reposition the HWND if needed.
        }
    }

    /// <summary>
    /// Finds the largest visible top-level window belonging to the given chiaki-ng process ID.
    /// </summary>
    public static IntPtr FindMainChiakiWindow(int processId, out Rectangle windowBounds)
    {
        var bestHwnd = IntPtr.Zero;
        var bestArea = 0L;
        var bestRect = Rectangle.Empty;
        var targetPid = (uint)processId;

        try
        {
            EnumWindows((hWnd, _) =>
            {
                if (!IsWindowVisible(hWnd))
                {
                    return true;
                }

                GetWindowThreadProcessId(hWnd, out var winPid);
                if (winPid != targetPid)
                {
                    return true;
                }

                if (GetWindowRect(hWnd, out var rect))
                {
                    var r = rect.ToRectangle();
                    var area = (long)Math.Max(0, r.Width) * Math.Max(0, r.Height);
                    // Exclude tiny 1x1 / stats tooltip helper windows
                    if (r.Width >= 320 && r.Height >= 240 && area > bestArea)
                    {
                        bestArea = area;
                        bestHwnd = hWnd;
                        bestRect = r;
                    }
                }

                return true;
            }, IntPtr.Zero);
        }
        catch
        {
            // Ignore transient enumeration failure.
        }

        windowBounds = bestRect;
        return bestHwnd;
    }

    /// <summary>
    /// Monitors chiaki-ng during its startup and fullscreen transition (~6 seconds) and ensures
    /// the window stays on targetScreen using standard user-mode SetWindowPos.
    /// </summary>
    public async Task EnforceMonitorPlacementAsync(
        Process process,
        Screen targetScreen,
        bool expectFullscreen,
        CancellationToken ct = default)
    {
        var targetBounds = targetScreen.Bounds;
        var targetWork = targetScreen.WorkingArea;
        var sw = Stopwatch.StartNew();

        while (sw.Elapsed < TimeSpan.FromSeconds(8) && !ct.IsCancellationRequested)
        {
            try
            {
                if (process.HasExited)
                {
                    return;
                }
            }
            catch
            {
                return;
            }

            var hwnd = FindMainChiakiWindow(process.Id, out var winRect);
            if (hwnd != IntPtr.Zero)
            {
                var currentScreen = Screen.FromRectangle(winRect);
                var onWrongMonitor = !string.Equals(
                    currentScreen.DeviceName,
                    targetScreen.DeviceName,
                    StringComparison.OrdinalIgnoreCase);

                if (onWrongMonitor)
                {
                    // Detect whether window is already borderless-fullscreen sized (matches currentScreen.Bounds)
                    var isCurrentlyFullscreenSized =
                        Math.Abs(winRect.Width - currentScreen.Bounds.Width) <= 4 &&
                        Math.Abs(winRect.Height - currentScreen.Bounds.Height) <= 4;

                    var dest = (expectFullscreen || isCurrentlyFullscreenSized)
                        ? targetBounds
                        : new Rectangle(
                            targetWork.X + 20,
                            targetWork.Y + 20,
                            Math.Min(winRect.Width, targetWork.Width - 40),
                            Math.Min(winRect.Height, targetWork.Height - 40));

                    SetWindowPos(
                        hwnd,
                        IntPtr.Zero,
                        dest.X,
                        dest.Y,
                        dest.Width,
                        dest.Height,
                        SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
                }
            }

            try
            {
                await Task.Delay(350, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
