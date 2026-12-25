using System.Diagnostics;
using System.Windows.Forms;
using KyChi.Host;
using Xunit;

namespace KyChi.Tests;

public sealed class WebViewLifecycleTests
{
    [Fact]
    public async Task WebViewForm_LoadsFrontendRpcAndTerminatesAllBrowserProcessesOnTeardown()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"KyChiWv2Test_{Guid.NewGuid():N}");
        var coversDir = Path.Combine(tempRoot, "covers");
        var wv2DataDir = Path.Combine(tempRoot, "wv2data");
        Directory.CreateDirectory(coversDir);
        Directory.CreateDirectory(wv2DataDir);

        var wwwroot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "wwwroot"));
        Assert.True(Directory.Exists(wwwroot), $"Expected wwwroot at {wwwroot}");

        var bootstrapRpcCalledTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var navCompletedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var browserPidTcs = new TaskCompletionSource<uint>(TaskCreationOptions.RunContinuationsAsynchronously);
        var browserExitedAfterTeardownTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var staThread = new Thread(() =>
        {
            try
            {
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
                var uiSync = SynchronizationContext.Current!;

                using var form = new WebViewForm(
                    wwwrootPath: wwwroot,
                    coversPath: coversDir,
                    customWebViewDataFolder: wv2DataDir,
                    rpcHandler: req =>
                    {
                        if (req.Method == "getBootstrapState")
                        {
                            bootstrapRpcCalledTcs.TrySetResult(true);
                        }

                        return Task.FromResult<object?>(new
                        {
                            appVersion = "0.1.0",
                            configFilePath = @"C:\test\config.json",
                            config = new
                            {
                                schemaVersion = 1,
                                chiakiExecutablePath = (string?)null,
                                preferences = new { fullscreen = true, exitChiakiOnStreamEnd = true, onStreamExit = "reopen" },
                                profiles = Array.Empty<object>()
                            },
                            detection = new { isInstalled = true, executablePath = @"C:\Program Files\chiaki-ng\chiaki.exe", version = "1.10.1", isWingetAvailable = true },
                            discoveredProfiles = Array.Empty<object>()
                        });
                    });

                form.Opacity = 0; // Keep invisible during automated verification
                form.ShowInTaskbar = false;

                form.PageNavigationCompleted += (_, success) =>
                {
                    navCompletedTcs.TrySetResult(success);
                    if (form.BrowserProcessId is uint pid)
                    {
                        browserPidTcs.TrySetResult(pid);
                    }
                };

                // Once frontend JS calls getBootstrapState over WebView2 RPC, tear down WebView2 (simulating stream launch)
                _ = Task.Run(async () =>
                {
                    await Task.WhenAll(navCompletedTcs.Task, bootstrapRpcCalledTcs.Task).WaitAsync(TimeSpan.FromSeconds(15));
                    var browserPid = await browserPidTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

                    form.Invoke(() =>
                    {
                        form.TearDownWebViewAndClose();
                    });

                    // Wait up to 8 seconds (under parallel CPU-heavy OCR test runs) for msedgewebview2.exe browser process to terminate cleanly
                    var sw = Stopwatch.StartNew();
                    var exited = false;
                    while (sw.Elapsed < TimeSpan.FromSeconds(8))
                    {
                        try
                        {
                            using var proc = Process.GetProcessById((int)browserPid);
                            if (proc.HasExited)
                            {
                                exited = true;
                                break;
                            }
                        }
                        catch (ArgumentException)
                        {
                            // Process ID no longer exists in OS table -> completely terminated!
                            exited = true;
                            break;
                        }
                        await Task.Delay(100);
                    }

                    browserExitedAfterTeardownTcs.TrySetResult(exited);
                    uiSync.Post(_ => Application.ExitThread(), null);
                });

                form.Show();
                Application.Run();
            }
            catch (Exception ex)
            {
                navCompletedTcs.TrySetException(ex);
                browserExitedAfterTeardownTcs.TrySetException(ex);
            }
        });

        staThread.SetApartmentState(ApartmentState.STA);
        staThread.IsBackground = true;
        staThread.Start();

        try
        {
            var navSuccess = await navCompletedTcs.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.True(navSuccess, "WebView2 virtual host https://kychi.local/index.html failed to load.");

            var rpcSuccess = await bootstrapRpcCalledTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(rpcSuccess, "Frontend ES module app.js did not invoke getBootstrapState RPC.");

            var browserExited = await browserExitedAfterTeardownTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(browserExited, "msedgewebview2.exe browser process should exit completely after TearDownWebViewAndClose().");
        }
        finally
        {
            staThread.Join(TimeSpan.FromSeconds(3));
            try
            {
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, recursive: true);
                }
            }
            catch
            {
                // Best-effort temp cleanup.
            }
        }
    }
}
