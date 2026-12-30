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
    private static void Main()
    {
        Application.ThreadException += (_, e) => CrashLog.Show("介面執行緒", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) CrashLog.Show("未處理例外", ex);
        };
        TaskScheduler.UnobservedTaskException += (_, e) => { CrashLog.Write("背景工作", e.Exception); e.SetObserved(); };
        try
        {
            CrashLog.Write("啟動 v2.0.0", null);
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            ApplicationConfiguration.Initialize();
            Application.Run(new MainForm());
        }
        catch (Exception ex)
        {
            CrashLog.Show("啟動失敗", ex);
        }
    }
}

/// <summary>
/// PoE2 做裝顧問 v2.0.0：薄 WinForms + WebView2 Host。
/// 所有邏輯由純 net8.0 CraftAppBridge 處理；所有 UI 與 56 個 PNG 圖示經記憶體資源路由供應（零磁碟解壓、零外部 CDN）。
/// </summary>
internal sealed class MainForm : Form
{
    private const string VirtualOrigin = "https://poe2craft.local";
    private const string WebView2DownloadUrl = "https://developer.microsoft.com/en-us/microsoft-edge/webview2/";
    private static readonly Regex IconIdRegex = new(@"^[a-z0-9-]+$", RegexOptions.Compiled);
    private static readonly Color DarkBg = Color.FromArgb(0x0A, 0x09, 0x08);

    private readonly WebView2 _webView;
    private readonly CraftAppBridge _bridge;
    private bool _disposed;

    public MainForm()
    {
        Text = $"PoE2 做裝顧問 v{UpdateLogic.CurrentVersion}";
        BackColor = DarkBg;
        ForeColor = Color.FromArgb(0xF5, 0xEF, 0xE3);
        MinimumSize = new Size(1024, 680);
        Size = new Size(1600, 960);
        StartPosition = FormStartPosition.CenterScreen;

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
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _disposed = true;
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
                "PoE2CraftAdvisor", "WebView2");
            Directory.CreateDirectory(userDataFolder);

            var env = await CoreWebView2Environment.CreateAsync(null, userDataFolder);
            await _webView.EnsureCoreWebView2Async(env);
            if (_disposed || _webView.CoreWebView2 is null) return;

            var core = _webView.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = true;
            core.Settings.IsStatusBarEnabled = false;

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
            "PoE2 做裝顧問 v2.0.0 需要 Evergreen WebView2 Runtime 先可以顯示介面（Windows 11 內建，部分 Windows 10 需手動安裝）。\n\n" +
            "要唔要即刻打開 Microsoft 官方下載頁？",
            "PoE2 做裝顧問 v2.0.0 — 缺少 WebView2 Runtime",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning);
        if (choice == DialogResult.Yes)
            OpenSafeExternalUrl(WebView2DownloadUrl);
    }
}
