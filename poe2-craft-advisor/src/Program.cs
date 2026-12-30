using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace PoE2CraftAdvisor;

/// <summary>啟動防護：任何未處理例外都寫 log + 彈訊息，唔再 silent 死。</summary>
internal static class CrashLog
{
    public static string LogPath
    {
        get
        {
            try
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PoE2CraftAdvisor");
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "crash.log");
            }
            catch { return Path.Combine(Path.GetTempPath(), "PoE2CraftAdvisor-crash.log"); }
        }
    }

    public static void Write(string stage, Exception? ex)
    {
        try { File.AppendAllText(LogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {stage}: {ex}\r\n"); } catch { }
    }

    public static void WriteInfo(string stage, string message)
    {
        try { File.AppendAllText(LogPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {stage}: {message}\r\n"); } catch { }
    }

    public static void Show(string stage, Exception ex)
    {
        Write(stage, ex);
        try
        {
            MessageBox.Show(
                $"做裝顧問出錯（{stage}）：\n{ex.Message}\n\n詳細已寫入：\n{LogPath}\n\n請將呢個 log 檔俾 Nene 睇。",
                "PoE2 做裝顧問", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch { }
    }
}

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        Application.ThreadException += (_, e) => CrashLog.Show("介面執行緒", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) CrashLog.Show("未處理例外", ex);
        };
        TaskScheduler.UnobservedTaskException += (_, e) => { CrashLog.Write("背景工作", e.Exception); e.SetObserved(); };
        try
        {
            ApplicationConfiguration.Initialize();
            CrashLog.WriteInfo(
                $"啟動 v{UpdateLogic.CurrentVersion}",
                $"HighDpiMode={Application.HighDpiMode} BrowserArgs={WebViewHostOptions.BuildBrowserArguments(args) ?? "(default-gpu)"}");
            Application.Run(new MainForm(args));
        }
        catch (Exception ex)
        {
            CrashLog.Show("啟動失敗", ex);
        }
    }
}

/// <summary>
/// PoE2 做裝顧問 v2.0.1：薄 WinForms + WebView2 Host。
/// 所有邏輯由純 net8.0 CraftAppBridge 處理；所有 UI 與 56 個 PNG 圖示經記憶體資源路由供應（零磁碟解壓、零外部 CDN）。
/// 預設啟用純 2D 軟體合成（--disable-gpu --disable-gpu-compositing）避免與 PoE2 DX12/Vulkan 或 G-Sync/MPO 衝突導致拖拉縮放全黑；可用 --gpu 切換回硬體加速。
/// </summary>
internal sealed class MainForm : Form
{
    private const string VirtualOrigin = "https://poe2craft.local";
    private const string WebView2DownloadUrl = "https://developer.microsoft.com/en-us/microsoft-edge/webview2/";
    private const int WM_DISPLAYCHANGE = 0x007E;
    private static readonly Regex IconIdRegex = new(@"^[a-z0-9-]+$", RegexOptions.Compiled);
    private static readonly Color DarkBg = Color.FromArgb(0x0A, 0x09, 0x08);

    private readonly string[] _args;
    private readonly CraftAppBridge _bridge;
    private readonly WebViewRecoveryLimiter _recoveryLimiter = new(maxAttempts: 3, window: TimeSpan.FromSeconds(60));
    private readonly System.Windows.Forms.Timer _refreshTimer;
    private WebView2 _webView;
    private bool _pendingBoundsNudge;
    private bool _isRecreatingWebView;
    private FormWindowState _lastWindowState;
    private bool _disposed;

    public MainForm(string[]? args = null)
    {
        _args = args ?? Array.Empty<string>();
        Text = $"PoE2 做裝顧問 v{UpdateLogic.CurrentVersion}";
        BackColor = DarkBg;
        ForeColor = Color.FromArgb(0xF5, 0xEF, 0xE3);
        AutoScaleMode = AutoScaleMode.None;
        MinimumSize = new Size(1024, 680);

        var wa = Screen.PrimaryScreen?.WorkingArea ?? Rectangle.Empty;
        var (initW, initH) = WebViewHostOptions.ComputeInitialWindowSize(wa.Width, wa.Height, DeviceDpi);
        Size = new Size(initW, initH);
        StartPosition = FormStartPosition.CenterScreen;
        _lastWindowState = WindowState;

        _refreshTimer = new System.Windows.Forms.Timer { Interval = 60 };
        _refreshTimer.Tick += (_, _) => PerformViewportRefresh();

        _bridge = new CraftAppBridge(new BridgeServices
        {
            ReadClipboard = SafeReadClipboard,
            WriteClipboard = SafeWriteClipboard,
            OpenExternalUrl = OpenSafeExternalUrl,
            FetchPricesAsync = MaterialPrices.FetchAsync,
            SearchFinishedAsync = TradeChecker.SearchFinishedAsync,
            CheckUpdateAsync = UpdateService.CheckAsync,
            DownloadUpdateAsync = UpdateService.DownloadAndStageAsync,
            ApplyUpdate = UpdateService.ApplyAndRestart,
        });

        _webView = new WebView2
        {
            Dock = DockStyle.Fill,
            DefaultBackgroundColor = DarkBg,
        };
        Controls.Add(_webView);

        Load += async (_, _) => await InitWebViewAsync();
        Activated += (_, _) => CheckClipboardOnActivate();
        ResizeEnd += (_, _) => ScheduleViewportRefresh(nudgeBounds: true);
        DpiChanged += (_, e) =>
        {
            CrashLog.WriteInfo("DpiChanged", $"{e.DeviceDpiOld} -> {e.DeviceDpiNew} Client={ClientSize.Width}x{ClientSize.Height}");
            ScheduleViewportRefresh(nudgeBounds: true);
        };
        SizeChanged += (_, _) => OnFormSizeChanged();
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == WM_DISPLAYCHANGE && !_disposed && IsHandleCreated)
        {
            ScheduleViewportRefresh(nudgeBounds: true);
        }
    }

    private void OnFormSizeChanged()
    {
        var current = WindowState;
        bool stateChanged = current != _lastWindowState;
        bool restoredFromMin = _lastWindowState == FormWindowState.Minimized && current != FormWindowState.Minimized;
        _lastWindowState = current;
        if (restoredFromMin || (stateChanged && current != FormWindowState.Minimized))
        {
            ScheduleViewportRefresh(nudgeBounds: true);
        }
    }

    private void ScheduleViewportRefresh(bool nudgeBounds)
    {
        if (_disposed || IsDisposed || !IsHandleCreated) return;
        _pendingBoundsNudge |= nudgeBounds;
        _refreshTimer.Stop();
        _refreshTimer.Start();
    }

    private void PerformViewportRefresh()
    {
        _refreshTimer.Stop();
        bool nudge = _pendingBoundsNudge;
        _pendingBoundsNudge = false;

        if (_disposed || IsDisposed || !IsHandleCreated) return;
        if (!WebViewHostOptions.ShouldSyncWebViewBounds(WindowState == FormWindowState.Minimized, ClientSize.Width, ClientSize.Height))
            return;

        try
        {
            if (nudge && ClientSize.Width > 1)
            {
                _webView.Dock = DockStyle.None;
                _webView.Bounds = new Rectangle(0, 0, ClientSize.Width - 1, ClientSize.Height);
                _webView.Bounds = ClientRectangle;
                _webView.Dock = DockStyle.Fill;
            }
            else if (_webView.Bounds != ClientRectangle)
            {
                _webView.Bounds = ClientRectangle;
            }

            _webView.PerformLayout();
            _webView.Invalidate(true);
            _webView.Update();
            PostJsonOnUiThread("{\"type\":\"hostRepaint\"}");
        }
        catch (Exception ex)
        {
            CrashLog.Write("PerformViewportRefresh", ex);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _disposed = true;
            _refreshTimer.Stop();
            _refreshTimer.Dispose();
            _webView.Dispose();
        }
        base.Dispose(disposing);
    }

    private async Task InitWebViewAsync()
    {
        try
        {
            // 先檢查本機有冇安裝 Evergreen WebView2 Runtime
            string? runtimeVer = null;
            try
            {
                runtimeVer = CoreWebView2Environment.GetAvailableBrowserVersionString();
            }
            catch (WebView2RuntimeNotFoundException)
            {
                PromptMissingWebView2Runtime();
                return;
            }
            if (string.IsNullOrWhiteSpace(runtimeVer))
            {
                PromptMissingWebView2Runtime();
                return;
            }

            string userDataFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PoE2CraftAdvisor", WebViewHostOptions.UserDataSubfolder(_args));
            Directory.CreateDirectory(userDataFolder);

            string? browserArgs = WebViewHostOptions.BuildBrowserArguments(_args);
            CoreWebView2EnvironmentOptions? options = browserArgs is null
                ? null
                : new CoreWebView2EnvironmentOptions(browserArgs);

            var env = await CoreWebView2Environment.CreateAsync(null, userDataFolder, options);
            await _webView.EnsureCoreWebView2Async(env);
            if (_disposed || _webView.CoreWebView2 is null) return;

            CrashLog.WriteInfo(
                "WebView2 就緒",
                $"Runtime={runtimeVer} DPI={DeviceDpi} Client={ClientSize.Width}x{ClientSize.Height} Mode={(browserArgs is null ? "gpu" : "software")}");

            var core = _webView.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.Settings.IsStatusBarEnabled = false;

            core.ProcessFailed += OnWebViewProcessFailed;
            core.NavigationCompleted += (_, e) =>
            {
                if (!e.IsSuccess)
                    CrashLog.WriteInfo("NavigationCompleted", $"IsSuccess=false Status={e.WebErrorStatus} NavId={e.NavigationId}");
            };

            // 記憶體資源攔截（唔用 SetVirtualHostNameToFolderMapping）
            core.AddWebResourceRequestedFilter($"{VirtualOrigin}/*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) => HandleWebResourceRequested(env, e);

            // 嚴格攔截導航與新視窗
            core.NavigationStarting += (_, e) =>
            {
                if (!e.Uri.StartsWith(VirtualOrigin + "/", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(e.Uri, VirtualOrigin, StringComparison.OrdinalIgnoreCase))
                {
                    e.Cancel = true;
                }
            };
            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                OpenSafeExternalUrl(e.Uri);
            };

            // 雙向 JSON 訊息橋接
            core.WebMessageReceived += async (_, e) =>
            {
                try
                {
                    string reqJson = e.WebMessageAsJson;
                    var replies = await _bridge.ProcessMessageAsync(reqJson);
                    foreach (var msg in replies) PostJsonOnUiThread(msg);
                }
                catch (Exception ex)
                {
                    CrashLog.Write("WebMessageReceived", ex);
                }
            };

            core.Navigate($"{VirtualOrigin}/index.html");
        }
        catch (WebView2RuntimeNotFoundException)
        {
            PromptMissingWebView2Runtime();
        }
        catch (Exception ex)
        {
            CrashLog.Show("WebView2 初始化失敗", ex);
        }
    }

    private void OnWebViewProcessFailed(object? sender, CoreWebView2ProcessFailedEventArgs e)
    {
        CrashLog.WriteInfo(
            "WebView2 ProcessFailed",
            $"Kind={e.ProcessFailedKind} Reason={e.Reason} ExitCode={e.ExitCode} Desc={e.ProcessDescription ?? ""} Module={e.FailureSourceModulePath ?? ""} DPI={DeviceDpi} State={WindowState} Client={ClientSize.Width}x{ClientSize.Height}");

        if (_disposed || IsDisposed) return;
        if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessUnresponsive) return;

        if (!_recoveryLimiter.TryAcquire())
        {
            try
            {
                BeginInvoke(() => MessageBox.Show(
                    $"WebView2 畫面程序多次異常退出，已暫停自動復原以免反覆閃爍。\n\n詳細記錄已寫入：\n{CrashLog.LogPath}\n\n請將呢個 log 檔交俾 Nene／AG 分析。",
                    $"PoE2 做裝顧問 v{UpdateLogic.CurrentVersion}",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning));
            }
            catch { }
            return;
        }

        if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
        {
            try { BeginInvoke(async () => await RecreateWebViewAsync()); } catch { }
            return;
        }

        if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited
            or CoreWebView2ProcessFailedKind.FrameRenderProcessExited)
        {
            try { BeginInvoke(SafeReloadWebView); } catch { }
            return;
        }

        try { BeginInvoke(() => ScheduleViewportRefresh(nudgeBounds: true)); } catch { }
    }

    private void SafeReloadWebView()
    {
        if (_disposed || IsDisposed || _webView.CoreWebView2 is null) return;
        try
        {
            _webView.Reload();
        }
        catch (Exception ex)
        {
            CrashLog.Write("SafeReloadWebView", ex);
            try { _webView.CoreWebView2?.Navigate($"{VirtualOrigin}/index.html"); } catch { }
        }
    }

    private async Task RecreateWebViewAsync()
    {
        if (_disposed || IsDisposed || _isRecreatingWebView) return;
        _isRecreatingWebView = true;
        try
        {
            CrashLog.WriteInfo("WebView2 重建", "嘗試重建 WebView2 控制項（保留做裝進度）");
            var old = _webView;
            Controls.Remove(old);
            old.Dispose();

            _webView = new WebView2
            {
                Dock = DockStyle.Fill,
                DefaultBackgroundColor = DarkBg,
            };
            Controls.Add(_webView);
            await InitWebViewAsync();
        }
        catch (Exception ex)
        {
            CrashLog.Write("RecreateWebViewAsync", ex);
        }
        finally
        {
            _isRecreatingWebView = false;
        }
    }

    private static void HandleWebResourceRequested(CoreWebView2Environment env, CoreWebView2WebResourceRequestedEventArgs e)
    {
        try
        {
            if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri))
            {
                e.Response = CreateTextResponse(env, 400, "Bad Request", "Invalid URI");
                return;
            }
            if (!string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(uri.Host, "poe2craft.local", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            string path = uri.AbsolutePath;
            if (path is "/" or "/index.html")
            {
                ServeEmbeddedResource(env, e, "ui/index.html", "text/html; charset=utf-8", "no-store");
                return;
            }
            if (path == "/app.css")
            {
                ServeEmbeddedResource(env, e, "ui/app.css", "text/css; charset=utf-8", "no-store");
                return;
            }
            if (path == "/app.js")
            {
                ServeEmbeddedResource(env, e, "ui/app.js", "application/javascript; charset=utf-8", "no-store");
                return;
            }
            if (path.StartsWith("/icons/", StringComparison.Ordinal) && path.EndsWith(".png", StringComparison.Ordinal))
            {
                string id = path["/icons/".Length..^".png".Length];
                if (!IconIdRegex.IsMatch(id))
                {
                    e.Response = CreateTextResponse(env, 400, "Bad Request", "Invalid icon id");
                    return;
                }
                var bytes = MaterialCatalog.IconBytes(id);
                if (bytes is null || bytes.Length == 0)
                {
                    e.Response = CreateTextResponse(env, 404, "Not Found", "Icon not found");
                    return;
                }
                // 注意：切勿 using var ms 提早 dispose 傳入 CreateWebResourceResponse 嘅 MemoryStream！
                var ms = new MemoryStream(bytes, writable: false);
                e.Response = env.CreateWebResourceResponse(
                    ms, 200, "OK",
                    "Content-Type: image/png\r\nCache-Control: public, max-age=86400\r\nX-Content-Type-Options: nosniff");
                return;
            }

            e.Response = CreateTextResponse(env, 404, "Not Found", "Not Found");
        }
        catch (Exception ex)
        {
            CrashLog.Write("WebResourceRequested", ex);
            e.Response = CreateTextResponse(env, 500, "Internal Server Error", ex.Message);
        }
    }

    private static void ServeEmbeddedResource(
        CoreWebView2Environment env,
        CoreWebView2WebResourceRequestedEventArgs e,
        string resourceName,
        string contentType,
        string cacheControl)
    {
        var asm = Assembly.GetExecutingAssembly();
        var stream = asm.GetManifestResourceStream(resourceName);
        if (stream is null)
        {
            e.Response = CreateTextResponse(env, 404, "Not Found", $"Missing embedded resource: {resourceName}");
            return;
        }
        // 複製去獨立 MemoryStream 並即刻關閉 manifest stream；MemoryStream 交由 WebView2 讀完處理
        var ms = new MemoryStream();
        using (stream) { stream.CopyTo(ms); }
        ms.Position = 0;
        e.Response = env.CreateWebResourceResponse(
            ms, 200, "OK",
            $"Content-Type: {contentType}\r\nCache-Control: {cacheControl}\r\nX-Content-Type-Options: nosniff");
    }

    private static CoreWebView2WebResourceResponse CreateTextResponse(
        CoreWebView2Environment env, int status, string reason, string body)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var ms = new MemoryStream(bytes, writable: false);
        return env.CreateWebResourceResponse(
            ms, status, reason,
            "Content-Type: text/plain; charset=utf-8\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff");
    }

    private void PostJsonOnUiThread(string json)
    {
        if (_disposed || IsDisposed) return;
        if (InvokeRequired)
        {
            try { BeginInvoke(() => PostJsonSafe(json)); } catch { }
            return;
        }
        PostJsonSafe(json);
    }

    private void PostJsonSafe(string json)
    {
        if (_disposed || IsDisposed || _webView.CoreWebView2 is null) return;
        try { _webView.CoreWebView2.PostWebMessageAsJson(json); }
        catch (Exception ex) { CrashLog.Write("PostWebMessageAsJson", ex); }
    }

    private void CheckClipboardOnActivate()
    {
        try
        {
            var msg = _bridge.TryDetectClipboardItem(SafeReadClipboard());
            if (msg is not null) PostJsonOnUiThread(msg);
        }
        catch (Exception ex)
        {
            CrashLog.Write("CheckClipboardOnActivate", ex);
        }
    }

    private static string? SafeReadClipboard()
    {
        try { return Clipboard.ContainsText() ? Clipboard.GetText() : null; }
        catch { return null; }
    }

    private static void SafeWriteClipboard(string text)
    {
        if (!string.IsNullOrEmpty(text)) Clipboard.SetText(text);
    }

    private static void OpenSafeExternalUrl(string? url)
    {
        if (!CraftAppBridge.IsAllowedUrl(url)) return;
        try
        {
            Process.Start(new ProcessStartInfo(url!.Trim()) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            CrashLog.Write("OpenSafeExternalUrl", ex);
        }
    }

    private static void PromptMissingWebView2Runtime()
    {
        var choice = MessageBox.Show(
            "搵唔到 Microsoft Edge WebView2 Runtime。\n\n" +
            $"PoE2 做裝顧問 v{UpdateLogic.CurrentVersion} 需要 Evergreen WebView2 Runtime 先可以顯示介面（Windows 11 內建，部分 Windows 10 需手動安裝）。\n\n" +
            "要唔要即刻打開 Microsoft 官方下載頁？",
            $"PoE2 做裝顧問 v{UpdateLogic.CurrentVersion} — 缺少 WebView2 Runtime",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning);
        if (choice == DialogResult.Yes)
            OpenSafeExternalUrl(WebView2DownloadUrl);
    }
}
