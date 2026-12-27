using System.Runtime.InteropServices;
using System.Text.Json;
using KyChi.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace KyChi.Host;

public sealed class WebViewRpcRequest
{
    public string Id { get; set; } = string.Empty;
    public string Method { get; set; } = string.Empty;
    public JsonElement Params { get; set; }
}

public sealed class WebViewForm : Form
{
    public const string AppVirtualHost = "kychi.local";
    public const string CoversVirtualHost = "covers.kychi.local";
    public const string GameArtVirtualHost = "gameart.kychi.local";

    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwcpRound = 2;

    private const int WsMinimizeBox = 0x00020000;
    private const int WsMaximizeBox = 0x00010000;
    private const int WsSysMenu = 0x00080000;

    private const int WmGetMinMaxInfo = 0x0024;
    private const uint MonitorDefaultToNearest = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    private struct Win32Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public Win32Point PtReserved;
        public Win32Point PtMaxSize;
        public Win32Point PtMaxPosition;
        public Win32Point PtMinTrackSize;
        public Win32Point PtMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int CbSize;
        public ChiakiMonitorService.Win32Rect RcMonitor;
        public ChiakiMonitorService.Win32Rect RcWork;
        public uint DwFlags;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Win32Point lpPoint);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);

    private const int VkLButton = 0x01;

    private readonly Func<WebViewRpcRequest, Task<object?>> _rpcHandler;
    private readonly string _wwwrootPath;
    private readonly string _coversPath;
    private readonly string _gameArtCachePath;
    private readonly string? _customWebViewDataFolder;
    private readonly Icon _windowIcon;
    private WebView2? _webView;
    private bool _isTearingDown;
    private bool _isInteractiveDragOrResizeActive;
    private FormWindowState _lastReportedWindowState = FormWindowState.Normal;

    public bool SuppressExitOnClose { get; set; }
    public uint? BrowserProcessId { get; private set; }
    public event EventHandler<bool>? PageNavigationCompleted;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            // Preserve taskbar click-to-minimize/restore animations on our custom frameless window
            cp.Style |= WsMinimizeBox | WsMaximizeBox | WsSysMenu;
            return cp;
        }
    }

    public WebViewForm(
        string wwwrootPath,
        string coversPath,
        Func<WebViewRpcRequest, Task<object?>> rpcHandler,
        string? customWebViewDataFolder = null,
        string? gameArtCachePath = null)
    {
        _wwwrootPath = wwwrootPath;
        _coversPath = coversPath;
        _gameArtCachePath = string.IsNullOrWhiteSpace(gameArtCachePath)
            ? Path.Combine(Path.GetDirectoryName(coversPath) ?? coversPath, "game_art_cache")
            : gameArtCachePath;
        _rpcHandler = rpcHandler;
        _customWebViewDataFolder = customWebViewDataFolder;

        Text = "KyChi — PlayStation Remote Play Launcher";
        FormBorderStyle = FormBorderStyle.None;
        Width = 1240;
        Height = 800;
        MinimumSize = new Size(940, 600);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(7, 10, 18);
        ForeColor = Color.FromArgb(241, 245, 249);

        _windowIcon = TrayIconGenerator.CreateWindowIcon();
        Icon = _windowIcon;

        _webView = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = Color.FromArgb(7, 10, 18)
        };
        Controls.Add(_webView);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyNativeDwmChromeStyling(Handle);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (WindowState != _lastReportedWindowState)
        {
            _lastReportedWindowState = WindowState;
            SendEvent("windowStateChanged", new { isMaximized = WindowState == FormWindowState.Maximized });
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmGetMinMaxInfo)
        {
            ApplyMultiMonitorWorkAreaMaximizeBounds(m.LParam);
            m.Result = IntPtr.Zero;
            return;
        }

        base.WndProc(ref m);
    }

    private void ApplyMultiMonitorWorkAreaMaximizeBounds(IntPtr lParam)
    {
        var mmi = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        var monitor = MonitorFromWindow(Handle, MonitorDefaultToNearest);
        if (monitor != IntPtr.Zero)
        {
            var info = new MonitorInfo { CbSize = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(monitor, ref info))
            {
                var work = info.RcWork;
                var mon = info.RcMonitor;
                mmi.PtMaxPosition.X = Math.Abs(work.Left - mon.Left);
                mmi.PtMaxPosition.Y = Math.Abs(work.Top - mon.Top);
                mmi.PtMaxSize.X = work.Right - work.Left;
                mmi.PtMaxSize.Y = work.Bottom - work.Top;
            }
        }

        var virtualDesktop = SystemInformation.VirtualScreen;
        mmi.PtMaxTrackSize.X = Math.Max(mmi.PtMaxTrackSize.X, virtualDesktop.Width);
        mmi.PtMaxTrackSize.Y = Math.Max(mmi.PtMaxTrackSize.Y, virtualDesktop.Height);

        if (MinimumSize.Width > 0 && MinimumSize.Height > 0)
        {
            mmi.PtMinTrackSize.X = MinimumSize.Width;
            mmi.PtMinTrackSize.Y = MinimumSize.Height;
        }

        Marshal.StructureToPtr(mmi, lParam, fDeleteOld: false);
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        await InitializeWebViewAsync();
    }

    public void SendEvent(string eventName, object? payload)
    {
        if (_isTearingDown || IsDisposed)
        {
            return;
        }

        if (InvokeRequired)
        {
            BeginInvoke(() => SendEvent(eventName, payload));
            return;
        }

        if (_webView?.CoreWebView2 is null)
        {
            return;
        }

        try
        {
            var envelope = JsonSerializer.Serialize(new
            {
                type = "event",
                @event = eventName,
                payload
            }, ConfigManager.JsonOptions);

            _webView.CoreWebView2.PostWebMessageAsJson(envelope);
        }
        catch
        {
            // Ignore transient post errors during teardown.
        }
    }

    /// <summary>
    /// Explicitly stops and disposes the WebView2 control so all msedgewebview2.exe
    /// child processes terminate and GPU/RAM overhead drops to near zero.
    /// </summary>
    public void TearDownWebViewAndClose()
    {
        if (_isTearingDown)
        {
            return;
        }

        _isTearingDown = true;
        SuppressExitOnClose = true;

        DestroyWebViewControl();
        Close();
        Dispose();

        // Release COM Runtime Callable Wrappers (CoreWebView2 / Environment) promptly so msedgewebview2.exe exits immediately
        GC.Collect();
        GC.WaitForPendingFinalizers();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _isTearingDown = true;
            DestroyWebViewControl();
            _windowIcon.Dispose();
        }
        base.Dispose(disposing);
    }

    private void DestroyWebViewControl()
    {
        var wv = _webView;
        _webView = null;

        if (wv is null)
        {
            return;
        }

        try
        {
            if (wv.CoreWebView2 is not null)
            {
                wv.CoreWebView2.WebMessageReceived -= OnWebMessageReceived;
                wv.CoreWebView2.Stop();
            }
        }
        catch
        {
            // Best-effort CoreWebView2 stop.
        }

        try
        {
            Controls.Remove(wv);
            wv.Dispose();
        }
        catch
        {
            // Best-effort control disposal.
        }
    }

    private async Task InitializeWebViewAsync()
    {
        if (_isTearingDown || _webView is null)
        {
            return;
        }

        try
        {
            var userDataFolder = string.IsNullOrWhiteSpace(_customWebViewDataFolder)
                ? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "KyChi",
                    "WebView2")
                : _customWebViewDataFolder;

            Directory.CreateDirectory(userDataFolder);

            var options = new CoreWebView2EnvironmentOptions
            {
                AdditionalBrowserArguments = "--disable-features=msSmartScreenProtection,TranslateUI --disable-background-networking"
            };

            var env = await CoreWebView2Environment.CreateAsync(
                browserExecutableFolder: null,
                userDataFolder: userDataFolder,
                options: options);

            if (_isTearingDown || _webView is null || IsDisposed)
            {
                return;
            }

            await _webView.EnsureCoreWebView2Async(env);

            if (_isTearingDown || _webView?.CoreWebView2 is null)
            {
                return;
            }

            var core = _webView.CoreWebView2;
            BrowserProcessId = core.BrowserProcessId;
            core.NavigationCompleted += (_, navArgs) =>
            {
                PageNavigationCompleted?.Invoke(this, navArgs.IsSuccess);
            };
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsPinchZoomEnabled = false;
#if DEBUG
            core.Settings.AreDevToolsEnabled = true;
            core.Settings.AreBrowserAcceleratorKeysEnabled = true;
#else
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
#endif

            core.NavigationStarting += (_, args) =>
            {
                if (!args.Uri.StartsWith($"https://{AppVirtualHost}/", StringComparison.OrdinalIgnoreCase) &&
                    !args.Uri.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
                {
                    args.Cancel = true;
                }
            };

            core.NewWindowRequested += (_, args) =>
            {
                args.Handled = true;
            };

            core.SetVirtualHostNameToFolderMapping(
                AppVirtualHost,
                _wwwrootPath,
                CoreWebView2HostResourceAccessKind.Allow);

            Directory.CreateDirectory(_coversPath);
            core.SetVirtualHostNameToFolderMapping(
                CoversVirtualHost,
                _coversPath,
                CoreWebView2HostResourceAccessKind.Allow);

            Directory.CreateDirectory(_gameArtCachePath);
            core.SetVirtualHostNameToFolderMapping(
                GameArtVirtualHost,
                _gameArtCachePath,
                CoreWebView2HostResourceAccessKind.Allow);

            core.WebMessageReceived += OnWebMessageReceived;
            core.Navigate($"https://{AppVirtualHost}/index.html");
        }
        catch (WebView2RuntimeNotFoundException)
        {
            MessageBox.Show(
                this,
                "Microsoft Edge WebView2 Runtime is required to display KyChi.\n\n" +
                "Please install the official Evergreen WebView2 Runtime from Microsoft and relaunch KyChi.",
                "KyChi — WebView2 Runtime Missing",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            Close();
        }
        catch (Exception ex)
        {
            if (!_isTearingDown)
            {
                MessageBox.Show(
                    this,
                    $"Failed to initialize KyChi UI:\n{ex.Message}",
                    "KyChi — Initialization Error",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                Close();
            }
        }
    }

    private bool TryHandleBuiltInWindowRpc(WebViewRpcRequest req, out object? result)
    {
        switch (req.Method)
        {
            case "windowDrag":
                _ = StartInteractiveMoveAsync();
                result = new { ok = true };
                return true;

            case "windowResize":
                if (WindowState == FormWindowState.Normal &&
                    req.Params.ValueKind == JsonValueKind.Object &&
                    req.Params.TryGetProperty("hitTest", out var htEl) &&
                    htEl.TryGetInt32(out var hitTest) &&
                    hitTest is >= 10 and <= 17)
                {
                    _ = StartInteractiveResizeAsync(hitTest);
                }
                result = new { ok = true };
                return true;

            case "windowMinimize":
                WindowState = FormWindowState.Minimized;
                result = new { isMinimized = true };
                return true;

            case "windowToggleMaximize":
                WindowState = WindowState == FormWindowState.Maximized
                    ? FormWindowState.Normal
                    : FormWindowState.Maximized;
                result = new { isMaximized = WindowState == FormWindowState.Maximized };
                return true;

            case "windowGetState":
                result = new { isMaximized = WindowState == FormWindowState.Maximized };
                return true;

            case "windowClose":
                result = new { closing = true };
                BeginInvoke(Close);
                return true;

            default:
                result = null;
                return false;
        }
    }

    private async Task StartInteractiveMoveAsync()
    {
        if (_isInteractiveDragOrResizeActive || _isTearingDown || IsDisposed)
        {
            return;
        }

        if (!GetCursorPos(out var startCursor))
        {
            return;
        }

        _isInteractiveDragOrResizeActive = true;
        try
        {
            var wasMaximized = WindowState == FormWindowState.Maximized;
            var startBounds = Bounds;
            var restoredFromMax = false;

            while (!_isTearingDown && !IsDisposed && (GetAsyncKeyState(VkLButton) & 0x8000) != 0)
            {
                if (GetCursorPos(out var cur))
                {
                    var dx = cur.X - startCursor.X;
                    var dy = cur.Y - startCursor.Y;

                    if (wasMaximized && !restoredFromMax)
                    {
                        if (Math.Abs(dx) >= 6 || Math.Abs(dy) >= 6)
                        {
                            var ratioX = Math.Clamp((double)(startCursor.X - startBounds.Left) / Math.Max(1, startBounds.Width), 0.1, 0.9);
                            var restoreSize = RestoreBounds.Width >= MinimumSize.Width && RestoreBounds.Height >= MinimumSize.Height
                                ? RestoreBounds.Size
                                : new Size(1240, 800);

                            WindowState = FormWindowState.Normal;
                            Size = restoreSize;
                            var newX = cur.X - (int)Math.Round(restoreSize.Width * ratioX);
                            var newY = Math.Max(Screen.FromPoint(new Point(cur.X, cur.Y)).WorkingArea.Top, cur.Y - 24);
                            Location = new Point(newX, newY);

                            startCursor = cur;
                            startBounds = Bounds;
                            restoredFromMax = true;
                        }
                    }
                    else
                    {
                        var targetPos = new Point(startBounds.X + dx, startBounds.Y + dy);
                        if (Location != targetPos)
                        {
                            Location = targetPos;
                        }
                    }
                }

                await Task.Delay(8);
            }

            // Snap-to-maximize when released at the top edge of a monitor's working area
            if (!_isTearingDown && !IsDisposed && WindowState == FormWindowState.Normal && GetCursorPos(out var endCur))
            {
                var targetScreen = Screen.FromPoint(new Point(endCur.X, endCur.Y));
                if (endCur.Y <= targetScreen.WorkingArea.Top + 4)
                {
                    WindowState = FormWindowState.Maximized;
                }
            }
        }
        finally
        {
            _isInteractiveDragOrResizeActive = false;
        }
    }

    private async Task StartInteractiveResizeAsync(int hitTest)
    {
        if (_isInteractiveDragOrResizeActive || _isTearingDown || IsDisposed || WindowState != FormWindowState.Normal)
        {
            return;
        }

        if (!GetCursorPos(out var startCursor))
        {
            return;
        }

        _isInteractiveDragOrResizeActive = true;
        try
        {
            var startBounds = Bounds;
            var minW = Math.Max(400, MinimumSize.Width);
            var minH = Math.Max(300, MinimumSize.Height);
            var desktop = SystemInformation.VirtualScreen;
            var maxW = Math.Max(minW, desktop.Width);
            var maxH = Math.Max(minH, desktop.Height);

            var resizeLeft = hitTest is 10 or 13 or 16;
            var resizeRight = hitTest is 11 or 14 or 17;
            var resizeTop = hitTest is 12 or 13 or 14;
            var resizeBottom = hitTest is 15 or 16 or 17;

            while (!_isTearingDown && !IsDisposed && (GetAsyncKeyState(VkLButton) & 0x8000) != 0)
            {
                if (GetCursorPos(out var cur))
                {
                    var dx = cur.X - startCursor.X;
                    var dy = cur.Y - startCursor.Y;

                    var newLeft = startBounds.Left;
                    var newTop = startBounds.Top;
                    var newWidth = startBounds.Width;
                    var newHeight = startBounds.Height;

                    if (resizeRight)
                    {
                        var maxAllowedRight = desktop.Right;
                        newWidth = Math.Clamp(startBounds.Width + dx, minW, Math.Min(maxW, maxAllowedRight - startBounds.Left));
                    }
                    else if (resizeLeft)
                    {
                        var maxAllowedWidth = Math.Min(maxW, startBounds.Right - desktop.Left);
                        newWidth = Math.Clamp(startBounds.Width - dx, minW, maxAllowedWidth);
                        newLeft = startBounds.Right - newWidth;
                    }

                    if (resizeBottom)
                    {
                        var maxAllowedBottom = desktop.Bottom;
                        newHeight = Math.Clamp(startBounds.Height + dy, minH, Math.Min(maxH, maxAllowedBottom - startBounds.Top));
                    }
                    else if (resizeTop)
                    {
                        var maxAllowedHeight = Math.Min(maxH, startBounds.Bottom - desktop.Top);
                        newHeight = Math.Clamp(startBounds.Height - dy, minH, maxAllowedHeight);
                        newTop = startBounds.Bottom - newHeight;
                    }

                    var targetBounds = new Rectangle(newLeft, newTop, newWidth, newHeight);
                    if (Bounds != targetBounds)
                    {
                        Bounds = targetBounds;
                    }
                }

                await Task.Delay(8);
            }
        }
        finally
        {
            _isInteractiveDragOrResizeActive = false;
        }
    }

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (_isTearingDown)
        {
            return;
        }

        WebViewRpcRequest? req;
        try
        {
            req = JsonSerializer.Deserialize<WebViewRpcRequest>(e.WebMessageAsJson, ConfigManager.JsonOptions);
        }
        catch
        {
            return;
        }

        if (req is null || string.IsNullOrWhiteSpace(req.Method))
        {
            return;
        }

        try
        {
            if (TryHandleBuiltInWindowRpc(req, out var winRes))
            {
                ReplyRpc(req.Id, ok: true, result: winRes, error: null);
                return;
            }

            var result = await _rpcHandler(req);
            ReplyRpc(req.Id, ok: true, result: result, error: null);
        }
        catch (Exception ex)
        {
            ReplyRpc(req.Id, ok: false, result: null, error: ex.Message);
        }
    }

    private void ReplyRpc(string id, bool ok, object? result, string? error)
    {
        if (_isTearingDown || IsDisposed || _webView?.CoreWebView2 is null || string.IsNullOrWhiteSpace(id))
        {
            return;
        }

        try
        {
            var json = JsonSerializer.Serialize(new
            {
                type = "response",
                id,
                ok,
                result,
                error
            }, ConfigManager.JsonOptions);

            _webView.CoreWebView2.PostWebMessageAsJson(json);
        }
        catch
        {
            // Window may have been torn down right after launchStream responded.
        }
    }

    private static void ApplyNativeDwmChromeStyling(IntPtr handle)
    {
        try
        {
            var dark = 1;
            _ = DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));

            var round = DwmwcpRound;
            _ = DwmSetWindowAttribute(handle, DwmwaWindowCornerPreference, ref round, sizeof(int));

            // Subtle dark slate border COLORREF (0x00BBGGRR = RGB(30, 41, 59))
            var borderColorRef = 0x003B291E;
            _ = DwmSetWindowAttribute(handle, DwmwaBorderColor, ref borderColorRef, sizeof(int));
        }
        catch
        {
            // Older Windows 10 builds without Win11 DWM attributes ignore gracefully.
        }
    }
}
