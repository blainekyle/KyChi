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

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private readonly Func<WebViewRpcRequest, Task<object?>> _rpcHandler;
    private readonly string _wwwrootPath;
    private readonly string _coversPath;
    private readonly string _gameArtCachePath;
    private readonly string? _customWebViewDataFolder;
    private readonly Icon _windowIcon;
    private WebView2? _webView;
    private bool _isTearingDown;

    public bool SuppressExitOnClose { get; set; }
    public uint? BrowserProcessId { get; private set; }
    public event EventHandler<bool>? PageNavigationCompleted;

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
        Width = 1220;
        Height = 780;
        MinimumSize = new Size(920, 600);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(8, 11, 18);
        ForeColor = Color.FromArgb(241, 245, 249);

        _windowIcon = TrayIconGenerator.CreateWindowIcon();
        Icon = _windowIcon;

        _webView = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = Color.FromArgb(8, 11, 18)
        };
        Controls.Add(_webView);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        TryEnableDarkTitleBar(Handle);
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

            // Reduce background browser feature overhead while keeping smooth rendering & Gamepad API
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

            // Block unexpected external navigations inside the app WebView; external URLs open in OS browser via RPC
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

    private static void TryEnableDarkTitleBar(IntPtr handle)
    {
        try
        {
            var enabled = 1;
            _ = DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkMode, ref enabled, sizeof(int));
        }
        catch
        {
            // Older Windows builds without attribute 20 ignore gracefully.
        }
    }
}
