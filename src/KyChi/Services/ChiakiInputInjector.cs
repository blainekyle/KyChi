using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace KyChi.Services;

public enum PsButtonAction
{
    Ps,
    Cross,
    Circle,
    Triangle,
    L1,
    R1,
    R2,
    DpadUp,
    DpadDown,
    DpadLeft,
    DpadRight
}

/// <summary>
/// User-mode low-level keyboard &amp; mouse click shield (WH_KEYBOARD_LL + WH_MOUSE_LL).
/// Blocks accidental physical keyboard presses and mouse clicks while autolauncher runs (passing
/// SendInput's LLKHF_INJECTED events straight through to chiaki-ng), allows physical Esc to
/// immediately cancel autolauncher, and includes a hard 18-second watchdog timer so hooks can NEVER get stuck.
/// </summary>
public sealed class UserInputShield : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WhMouseLl = 14;
    private const int WmKeyDown = 0x0100;
    private const int WmSysKeyDown = 0x0104;
    private const int WmLButtonDown = 0x0201;
    private const int WmRButtonDown = 0x0204;
    private const int WmMButtonDown = 0x0207;
    private const uint LlkhfInjected = 0x00000010;
    private const uint LlkhfAltdown = 0x00000020;
    private const uint LlmhfInjected = 0x00000001;
    private const int VkTab = 0x09;
    private const int VkEscape = 0x1B;
    private const int VkLWin = 0x5B;
    private const int VkRWin = 0x5C;

    private delegate IntPtr LowLevelProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KbdLlHookStruct
    {
        public uint VkCode;
        public uint ScanCode;
        public uint Flags;
        public uint Time;
        public IntPtr DwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MsLlHookStruct
    {
        public Point Pt;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr DwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    private readonly LowLevelProc _kbdDelegate;
    private readonly LowLevelProc _mouseDelegate;
    private readonly System.Windows.Forms.Timer _watchdogTimer;
    private IntPtr _kbdHook = IntPtr.Zero;
    private IntPtr _mouseHook = IntPtr.Zero;
    private bool _disposed;

    public volatile bool EscapePressed;

    public UserInputShield(int maxLifetimeMs = 35000)
    {
        _kbdDelegate = KeyboardHookCallback;
        _mouseDelegate = MouseHookCallback;

        var hMod = GetModuleHandle(null);
        _kbdHook = SetWindowsHookEx(WhKeyboardLl, _kbdDelegate, hMod, 0);
        _mouseHook = SetWindowsHookEx(WhMouseLl, _mouseDelegate, hMod, 0);

        // Hard fail-safe watchdog guarantees hooks always unhook even if caller stalled
        _watchdogTimer = new System.Windows.Forms.Timer { Interval = Math.Max(3000, maxLifetimeMs) };
        _watchdogTimer.Tick += (_, _) => ReleaseHooks();
        _watchdogTimer.Start();
    }

    private IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var info = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
            // Always pass KyChi's own SendInput events (LLKHF_INJECTED) and all physical KEYUP transitions
            // so no physical key can ever remain logically stuck down across hook boundaries.
            var msg = (int)wParam;
            if ((info.Flags & LlkhfInjected) == 0 && (msg == WmKeyDown || msg == WmSysKeyDown))
            {
                if (info.VkCode == VkEscape)
                {
                    EscapePressed = true;
                    ReleaseHooks();
                    // Swallow this Esc press so cancelling autolauncher doesn't also hit the PS button in chiaki-ng
                    return (IntPtr)1;
                }

                // Never trap OS window-switching shortcuts (Alt+Tab or Windows key): abort autolauncher & pass through
                if (info.VkCode is VkLWin or VkRWin ||
                    (info.VkCode == VkTab && (info.Flags & LlkhfAltdown) != 0))
                {
                    EscapePressed = true;
                    ReleaseHooks();
                    return CallNextHookEx(_kbdHook, nCode, wParam, lParam);
                }

                // Swallow stray physical keyboard presses while autolauncher is driving
                return (IntPtr)1;
            }
        }
        return CallNextHookEx(_kbdHook, nCode, wParam, lParam);
    }

    private IntPtr MouseHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var msg = (int)wParam;
            if (msg is WmLButtonDown or WmRButtonDown or WmMButtonDown)
            {
                var info = Marshal.PtrToStructure<MsLlHookStruct>(lParam);
                if ((info.Flags & LlmhfInjected) == 0)
                {
                    // Swallow stray physical mouse clicks so chiaki-ng stays focused & fullscreen
                    return (IntPtr)1;
                }
            }
        }
        return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    public void ReleaseHooks()
    {
        if (_kbdHook != IntPtr.Zero)
        {
            _ = UnhookWindowsHookEx(_kbdHook);
            _kbdHook = IntPtr.Zero;
        }
        if (_mouseHook != IntPtr.Zero)
        {
            _ = UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
        }
        _watchdogTimer.Stop();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        ReleaseHooks();
        _watchdogTimer.Dispose();
    }
}

/// <summary>
/// Keeps chiaki-ng as the true active foreground window at all times (never disabling SDL controller
/// input in chiaki-ng's Registry!), injects hardware-timestamped SendInput key events, and detects
/// intentional XInput controller takeover so autolauncher yields immediately if the user grabs the pad.
/// </summary>
public sealed class ChiakiInputInjector
{
    private const uint InputKeyboard = 1;
    private const uint KeyeventfKeyup = 0x0002;
    private const uint KeyeventfExtendedkey = 0x0001;
    private const uint MapvkVkToVsc = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct InputUnionWrap
    {
        public uint Type;
        public KeybdInputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct KeybdInputUnion
    {
        [FieldOffset(0)]
        public KeybdInput Ki;
        [FieldOffset(0)]
        public MouseInputPad Padding;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeybdInput
    {
        public ushort WVk;
        public ushort WScan;
        public uint DwFlags;
        public uint Time;
        public IntPtr DwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInputPad
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint DwFlags;
        public uint Time;
        public IntPtr DwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputState
    {
        public uint DwPacketNumber;
        public XInputGamepad Gamepad;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XInputGamepad
    {
        public ushort WButtons;
        public byte BLeftTrigger;
        public byte BRightTrigger;
        public short SThumbLX;
        public short SThumbLY;
        public short SThumbRX;
        public short SThumbRY;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, InputUnionWrap[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint uCode, uint uMapType);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    public static extern bool AllowSetForegroundWindow(int dwProcessId);

    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
    private static extern uint XInputGetState(uint dwUserIndex, out XInputState pState);

    private readonly Dictionary<PsButtonAction, ushort> _vkMap;
    private readonly SynchronizationContext? _uiSyncContext;
    private readonly uint[] _baselineXInputPackets = new uint[4];
    private readonly bool[] _baselineXInputConnected = new bool[4];
    private readonly ushort[] _previousButtons = new ushort[4];
    private readonly byte[] _previousLeftTrigger = new byte[4];
    private readonly byte[] _previousRightTrigger = new byte[4];
    private readonly bool[] _previousStickActive = new bool[4];

    public ChiakiInputInjector(string? chiakiProfileName = null, SynchronizationContext? uiSyncContext = null)
    {
        _vkMap = ResolveProfileKeyMap(chiakiProfileName);
        _uiSyncContext = uiSyncContext;
        ResetGamepadBaseline();
    }

    public bool IsKeyboardEnabledInChiaki(string? chiakiProfileName)
    {
        try
        {
            var subKey = string.IsNullOrWhiteSpace(chiakiProfileName)
                ? @"Software\Chiaki\Chiaki\settings"
                : $@"Software\Chiaki\Chiaki-{chiakiProfileName.Trim()}\settings";

            using var key = Registry.CurrentUser.OpenSubKey(subKey, writable: false);
            var val = key?.GetValue("keyboard_enabled")?.ToString();
            if (string.Equals(val, "false", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }
        catch
        {
            // Default in chiaki-ng is true.
        }
        return true;
    }

    public void ResetGamepadBaseline()
    {
        try
        {
            for (uint i = 0; i < 4; i++)
            {
                if (XInputGetState(i, out var state) == 0)
                {
                    _baselineXInputConnected[i] = true;
                    _baselineXInputPackets[i] = state.DwPacketNumber;
                    var gp = state.Gamepad;
                    _previousButtons[i] = gp.WButtons;
                    _previousLeftTrigger[i] = gp.BLeftTrigger;
                    _previousRightTrigger[i] = gp.BRightTrigger;
                    _previousStickActive[i] = IsStickBeyondDeadzone(gp, threshold: 24000);
                }
                else
                {
                    _baselineXInputConnected[i] = false;
                    _previousButtons[i] = 0;
                    _previousLeftTrigger[i] = 0;
                    _previousRightTrigger[i] = 0;
                    _previousStickActive[i] = false;
                }
            }
        }
        catch
        {
            // Ignore XInput probe failure.
        }
    }

    private static bool IsStickBeyondDeadzone(XInputGamepad gp, int threshold) =>
        Math.Abs((int)gp.SThumbLX) > threshold ||
        Math.Abs((int)gp.SThumbLY) > threshold ||
        Math.Abs((int)gp.SThumbRX) > threshold ||
        Math.Abs((int)gp.SThumbRY) > threshold;

    /// <summary>
    /// Pure rising-edge evaluator: returns true ONLY when a new button bit transitions 0 -> 1,
    /// a trigger crosses low -> high, or an analog stick crosses neutral -> far deflection.
    /// Holding or releasing a button that was already pressed (e.g. 'A' used to click Launch in KyChi)
    /// returns false so analog stick ADC jitter never triggers a false takeover!
    /// </summary>
    public static bool EvaluateRisingEdgeGamepadTakeover(
        ushort previousButtons,
        byte previousLeftTrigger,
        byte previousRightTrigger,
        bool previousStickActive,
        ushort currentButtons,
        byte currentLeftTrigger,
        byte currentRightTrigger,
        bool currentStickActive)
    {
        var newlyPressedButtons = (ushort)(currentButtons & ~previousButtons);
        var newLeftTriggerPull = previousLeftTrigger <= 110 && currentLeftTrigger > 165;
        var newRightTriggerPull = previousRightTrigger <= 110 && currentRightTrigger > 165;
        var newStickPush = !previousStickActive && currentStickActive;

        return newlyPressedButtons != 0 || newLeftTriggerPull || newRightTriggerPull || newStickPush;
    }

    /// <summary>
    /// Detects if the user intentionally initiated a new gamepad press/deflection while autolauncher is driving
    /// so autolauncher can immediately yield without pressing PS/menu buttons over active gameplay.
    /// </summary>
    public bool HasUserGamepadTakeoverOccurred()
    {
        try
        {
            for (uint i = 0; i < 4; i++)
            {
                if (XInputGetState(i, out var state) != 0)
                {
                    _baselineXInputConnected[i] = false;
                    continue;
                }

                var gp = state.Gamepad;
                var currStickActive = IsStickBeyondDeadzone(gp, threshold: 25500);

                if (!_baselineXInputConnected[i])
                {
                    _baselineXInputConnected[i] = true;
                    _baselineXInputPackets[i] = state.DwPacketNumber;
                    _previousButtons[i] = gp.WButtons;
                    _previousLeftTrigger[i] = gp.BLeftTrigger;
                    _previousRightTrigger[i] = gp.BRightTrigger;
                    _previousStickActive[i] = currStickActive;
                    continue;
                }

                if (state.DwPacketNumber != _baselineXInputPackets[i])
                {
                    var tookOver = EvaluateRisingEdgeGamepadTakeover(
                        previousButtons: _previousButtons[i],
                        previousLeftTrigger: _previousLeftTrigger[i],
                        previousRightTrigger: _previousRightTrigger[i],
                        previousStickActive: _previousStickActive[i],
                        currentButtons: gp.WButtons,
                        currentLeftTrigger: gp.BLeftTrigger,
                        currentRightTrigger: gp.BRightTrigger,
                        currentStickActive: currStickActive);

                    _baselineXInputPackets[i] = state.DwPacketNumber;
                    _previousButtons[i] = gp.WButtons;
                    _previousLeftTrigger[i] = gp.BLeftTrigger;
                    _previousRightTrigger[i] = gp.BRightTrigger;
                    _previousStickActive[i] = IsStickBeyondDeadzone(gp, threshold: 23000);

                    if (tookOver)
                    {
                        return true;
                    }
                }
            }
        }
        catch
        {
            // Ignore XInput probe failure.
        }

        return false;
    }

    public static uint GetCurrentForegroundProcessId()
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero)
        {
            return 0;
        }
        _ = GetWindowThreadProcessId(fg, out var pid);
        return pid;
    }

    private static bool IsSameProcessForeground(IntPtr chiakiHwnd)
    {
        if (chiakiHwnd == IntPtr.Zero)
        {
            return false;
        }

        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero)
        {
            return false;
        }

        if (fg == chiakiHwnd)
        {
            return true;
        }

        _ = GetWindowThreadProcessId(chiakiHwnd, out var targetPid);
        _ = GetWindowThreadProcessId(fg, out var fgPid);
        return targetPid != 0 && targetPid == fgPid;
    }

    public static void EnsureChiakiHasFocus(IntPtr chiakiHwnd)
    {
        if (chiakiHwnd != IntPtr.Zero && !IsSameProcessForeground(chiakiHwnd))
        {
            try
            {
                if (!IsIconic(chiakiHwnd))
                {
                    _ = BringWindowToTop(chiakiHwnd);
                }
                _ = SetForegroundWindow(chiakiHwnd);
            }
            catch
            {
                // Ignore transient foreground restriction.
            }
        }
    }

    private void RequestFocusOnUiAndWorkerThread(IntPtr chiakiHwnd)
    {
        EnsureChiakiHasFocus(chiakiHwnd);
        if (!IsSameProcessForeground(chiakiHwnd) && _uiSyncContext is not null)
        {
            if (SynchronizationContext.Current == _uiSyncContext)
            {
                EnsureChiakiHasFocus(chiakiHwnd);
            }
            else
            {
                _uiSyncContext.Post(_ => EnsureChiakiHasFocus(chiakiHwnd), null);
            }
        }
    }

    public Task<bool> TapButtonAsync(IntPtr chiakiHwnd, PsButtonAction button, CancellationToken ct = default) =>
        HoldButtonAsync(chiakiHwnd, button, holdDurationMs: 125, ct);

    public async Task<bool> HoldButtonAsync(
        IntPtr chiakiHwnd,
        PsButtonAction button,
        int holdDurationMs,
        CancellationToken ct = default)
    {
        if (chiakiHwnd == IntPtr.Zero || !_vkMap.TryGetValue(button, out var vk))
        {
            return false;
        }

        if (!IsSameProcessForeground(chiakiHwnd))
        {
            RequestFocusOnUiAndWorkerThread(chiakiHwnd);
            await Task.Delay(80, ct).ConfigureAwait(false);
            if (!IsSameProcessForeground(chiakiHwnd))
            {
                // Safety: never emit SendInput into an unrelated desktop window if user Alt-Tabbed away
                return false;
            }
        }

        var isExtended = vk is 0x25 or 0x26 or 0x27 or 0x28;
        SendKeyTransition(vk, keyUp: false, isExtended);
        try
        {
            await Task.Delay(holdDurationMs, ct).ConfigureAwait(false);
        }
        finally
        {
            SendKeyTransition(vk, keyUp: true, isExtended);
        }

        return true;
    }

    private static void SendKeyTransition(ushort vk, bool keyUp, bool isExtended)
    {
        var scan = (ushort)MapVirtualKey(vk, MapvkVkToVsc);
        var flags = keyUp ? KeyeventfKeyup : 0u;
        if (isExtended)
        {
            flags |= KeyeventfExtendedkey;
        }

        var inputs = new InputUnionWrap[1];
        inputs[0].Type = InputKeyboard;
        inputs[0].U.Ki = new KeybdInput
        {
            WVk = vk,
            WScan = scan,
            DwFlags = flags,
            Time = 0,
            DwExtraInfo = IntPtr.Zero
        };

        _ = SendInput(1, inputs, Marshal.SizeOf<InputUnionWrap>());
    }

    private static Dictionary<PsButtonAction, ushort> ResolveProfileKeyMap(string? chiakiProfileName)
    {
        var map = new Dictionary<PsButtonAction, ushort>
        {
            [PsButtonAction.Ps] = 0x1B,        // VK_ESCAPE
            [PsButtonAction.Cross] = 0x0D,     // VK_RETURN
            [PsButtonAction.Circle] = 0x08,    // VK_BACK
            [PsButtonAction.Triangle] = 0x43,  // 'C'
            [PsButtonAction.L1] = 0x32,        // '2'
            [PsButtonAction.R1] = 0x33,        // '3'
            [PsButtonAction.R2] = 0x34,        // '4'
            [PsButtonAction.DpadLeft] = 0x25,  // VK_LEFT
            [PsButtonAction.DpadUp] = 0x26,    // VK_UP
            [PsButtonAction.DpadRight] = 0x27, // VK_RIGHT
            [PsButtonAction.DpadDown] = 0x28   // VK_DOWN
        };

        try
        {
            var subKey = string.IsNullOrWhiteSpace(chiakiProfileName)
                ? @"Software\Chiaki\Chiaki\keymap"
                : $@"Software\Chiaki\Chiaki-{chiakiProfileName.Trim()}\keymap";

            using var key = Registry.CurrentUser.OpenSubKey(subKey, writable: false);
            if (key is not null)
            {
                TryOverrideQtKey(key, "ps", PsButtonAction.Ps, map);
                TryOverrideQtKey(key, "cross", PsButtonAction.Cross, map);
                TryOverrideQtKey(key, "moon", PsButtonAction.Circle, map);
                TryOverrideQtKey(key, "pyramid", PsButtonAction.Triangle, map);
                TryOverrideQtKey(key, "l1", PsButtonAction.L1, map);
                TryOverrideQtKey(key, "r1", PsButtonAction.R1, map);
                TryOverrideQtKey(key, "r2", PsButtonAction.R2, map);
                TryOverrideQtKey(key, "dpad_left", PsButtonAction.DpadLeft, map);
                TryOverrideQtKey(key, "dpad_right", PsButtonAction.DpadRight, map);
                TryOverrideQtKey(key, "dpad_up", PsButtonAction.DpadUp, map);
                TryOverrideQtKey(key, "dpad_down", PsButtonAction.DpadDown, map);
            }
        }
        catch
        {
            // Keep defaults.
        }

        return map;
    }

    private static void TryOverrideQtKey(
        RegistryKey keymapKey,
        string valueName,
        PsButtonAction action,
        Dictionary<PsButtonAction, ushort> map)
    {
        var raw = keymapKey.GetValue(valueName);
        if (raw is null || !int.TryParse(raw.ToString(), out var qtKey))
        {
            return;
        }

        var vk = ConvertQtKeyToWin32Vk(qtKey);
        if (vk is not null)
        {
            map[action] = vk.Value;
        }
    }

    private static ushort? ConvertQtKeyToWin32Vk(int qtKey)
    {
        if (qtKey is >= 'A' and <= 'Z' or >= '0' and <= '9')
        {
            return (ushort)qtKey;
        }

        return qtKey switch
        {
            0x01000000 => 0x1B,
            0x01000001 => 0x09,
            0x01000003 => 0x08,
            0x01000004 or 0x01000005 => 0x0D,
            0x01000012 => 0x25,
            0x01000013 => 0x26,
            0x01000014 => 0x27,
            0x01000015 => 0x28,
            0x20 => 0x20,
            _ => null
        };
    }
}
