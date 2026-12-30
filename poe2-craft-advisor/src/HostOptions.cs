namespace PoE2CraftAdvisor;

/// <summary>
/// 純 net8.0 嘅 WebView2 Host 設定與復原限流輔助邏輯（不依賴 WinForms／WebView2，供離線單元測試覆蓋）。
/// </summary>
internal static class WebViewHostOptions
{
    public const string SoftwareRenderArgs = "--disable-gpu --disable-gpu-compositing";
    public const string UseGpuEnvVar = "POE2_ADVISOR_USE_GPU";

    public static bool UseGpuRendering(string[]? args, Func<string, string?>? getEnv = null)
    {
        if (args is not null)
        {
            foreach (var arg in args)
            {
                if (string.Equals(arg?.Trim(), "--gpu", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        string? env = (getEnv ?? Environment.GetEnvironmentVariable)(UseGpuEnvVar)?.Trim();
        return string.Equals(env, "1", StringComparison.OrdinalIgnoreCase)
            || string.Equals(env, "true", StringComparison.OrdinalIgnoreCase);
    }

    public static string? BuildBrowserArguments(string[]? args, Func<string, string?>? getEnv = null) =>
        UseGpuRendering(args, getEnv) ? null : SoftwareRenderArgs;

    public static string UserDataSubfolder(string[]? args, Func<string, string?>? getEnv = null) =>
        UseGpuRendering(args, getEnv) ? "WebView2-gpu" : "WebView2";

    public static (int Width, int Height) ComputeInitialWindowSize(int workWidth, int workHeight, int dpi)
    {
        if (workWidth <= 0 || workHeight <= 0) return (1600, 960);

        double scale = dpi > 0 ? Math.Clamp(dpi / 96.0, 1.0, 2.5) : 1.0;
        int targetW = (int)Math.Round(1360 * scale);
        int targetH = (int)Math.Round(840 * scale);

        int maxW = Math.Max(320, workWidth - 40);
        int maxH = Math.Max(240, workHeight - 40);

        int w = Math.Clamp(targetW, Math.Min(1024, maxW), maxW);
        int h = Math.Clamp(targetH, Math.Min(680, maxH), maxH);
        return (w, h);
    }

    public static bool ShouldSyncWebViewBounds(bool isMinimized, int clientWidth, int clientHeight) =>
        !isMinimized && clientWidth > 0 && clientHeight > 0;
}

internal sealed class WebViewRecoveryLimiter
{
    private readonly int _maxAttempts;
    private readonly TimeSpan _window;
    private readonly Func<DateTime> _utcNow;
    private readonly Queue<DateTime> _timestamps = new();

    public WebViewRecoveryLimiter(int maxAttempts = 3, TimeSpan? window = null, Func<DateTime>? utcNow = null)
    {
        _maxAttempts = Math.Max(1, maxAttempts);
        _window = window ?? TimeSpan.FromSeconds(60);
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    public int RecentCount
    {
        get
        {
            Prune(_utcNow());
            return _timestamps.Count;
        }
    }

    public bool TryAcquire()
    {
        DateTime now = _utcNow();
        Prune(now);
        if (_timestamps.Count >= _maxAttempts) return false;
        _timestamps.Enqueue(now);
        return true;
    }

    private void Prune(DateTime now)
    {
        DateTime cutoff = now - _window;
        while (_timestamps.Count > 0 && _timestamps.Peek() < cutoff)
            _timestamps.Dequeue();
    }
}
