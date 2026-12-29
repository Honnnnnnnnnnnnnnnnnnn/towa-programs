using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PoE2CraftAdvisor;

/// <summary>
/// GitHub 自動更新（公開 repo，唔使登入）：查 raw manifest → 版本比較 →
/// 用戶撳掣先下載 → 核對 SHA256 → 解壓 staging → bat 替換（備份舊版，失敗還原）。
/// 離線/查唔到靜默，唔騷擾用戶。純邏輯部分有 self-test 覆蓋。
/// </summary>
internal sealed record UpdateManifest(string Name, string Version, string DownloadUrl, string Sha256, string Notes, string Date);

internal static class UpdateLogic
{
    public const string CurrentVersion = "1.11.2";
    public const string ManifestUrl = "https://raw.githubusercontent.com/Honnnnnnnnnnnnnnnnnnn/towa-programs/main/poe2-craft-advisor/version.json";

    public static UpdateManifest? ParseManifest(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            string Get(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            var m = new UpdateManifest(Get("name"), Get("version"), Get("downloadUrl"), Get("sha256"), Get("notes"), Get("date"));
            if (m.Version.Length == 0 || !m.DownloadUrl.StartsWith("https://github.com/", StringComparison.Ordinal)) return null;
            return m;
        }
        catch { return null; }
    }

    public static int CompareVersions(string a, string b)
    {
        static int[] Parts(string s) => s.Trim().TrimStart('v', 'V').Split('.')
            .Select(p => int.TryParse(new string(p.TakeWhile(char.IsDigit).ToArray()), out var n) ? n : 0).ToArray();
        var pa = Parts(a); var pb = Parts(b);
        for (int i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            int x = i < pa.Length ? pa[i] : 0, y = i < pb.Length ? pb[i] : 0;
            if (x != y) return x.CompareTo(y);
        }
        return 0;
    }

    public static bool IsNewer(string remote, string current) => CompareVersions(remote, current) > 0;

    public static string Sha256Hex(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    public static bool VerifySha256(byte[] data, string expected) =>
        expected.Length == 64 && string.Equals(Sha256Hex(data), expected.Trim(), StringComparison.OrdinalIgnoreCase);
}

#if !UPDATE_LOGIC_ONLY
internal static class UpdateService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    /// <summary>背景檢查；有新版回傳 manifest，否則/失敗回傳 null（靜默）。</summary>
    public static async Task<UpdateManifest?> CheckAsync()
    {
        try
        {
            var json = await Http.GetStringAsync(UpdateLogic.ManifestUrl + "?t=" + DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            var m = UpdateLogic.ParseManifest(json);
            return m != null && UpdateLogic.IsNewer(m.Version, UpdateLogic.CurrentVersion) ? m : null;
        }
        catch { return null; }
    }

    /// <summary>下載 + 核對 SHA256 + 解壓 staging + 寫替換 bat。成功回傳 bat 路徑，失敗回傳 null（舊版原封不動）。</summary>
    public static async Task<string?> DownloadAndStageAsync(UpdateManifest m, Action<string> progress)
    {
        try
        {
            progress($"下載緊 v{m.Version}…");
            var bytes = await Http.GetByteArrayAsync(m.DownloadUrl);
            progress("核對檔案完整性（SHA256）…");
            if (!UpdateLogic.VerifySha256(bytes, m.Sha256)) { progress("下載檔案核對失敗，已取消更新，舊版照用。"); return null; }

            var appDir = AppContext.BaseDirectory;
            var staging = Path.Combine(appDir, ".update-staging");
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
            Directory.CreateDirectory(staging);
            using (var ms = new MemoryStream(bytes))
            using (var zip = new ZipArchive(ms))
                zip.ExtractToDirectory(staging);

            var exeName = Path.GetFileName(Environment.ProcessPath ?? "PoE2CraftAdvisor.exe");
            if (!File.Exists(Path.Combine(staging, exeName))) { progress("更新包入面搵唔到主程式，已取消，舊版照用。"); return null; }

            var bat = Path.Combine(appDir, ".update-apply.bat");
            var script = string.Join("\r\n",
                "@echo off",
                "timeout /t 2 /nobreak >nul",
                $"copy /y \"{exeName}\" \"{exeName}.bak\" >nul",
                $"copy /y \".update-staging\\{exeName}\" \"{exeName}\" >nul",
                "if errorlevel 1 ( copy /y \"" + exeName + ".bak\" \"" + exeName + "\" >nul & start \"\" \"" + exeName + "\" & exit /b 1 )",
                "copy /y \".update-staging\\*.dll\" \".\" >nul 2>nul",
                "copy /y \".update-staging\\*.md\" \".\" >nul 2>nul",
                "rmdir /s /q \".update-staging\"",
                $"start \"\" \"{exeName}\"",
                "del \"%~f0\"");
            File.WriteAllText(bat, script, Encoding.Default);
            progress($"v{m.Version} 已下載並核對完成。");
            return bat;
        }
        catch { progress("更新下載失敗（可能離線），舊版照用，遲啲再試。"); return null; }
    }

    public static void ApplyAndRestart(string batPath)
    {
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{batPath}\"")
        {
            WorkingDirectory = AppContext.BaseDirectory,
            CreateNoWindow = true,
            UseShellExecute = false,
        });
        Application.Exit();
    }
}
#endif
