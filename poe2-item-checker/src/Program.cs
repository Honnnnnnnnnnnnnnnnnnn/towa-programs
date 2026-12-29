using System.Runtime.InteropServices;

namespace PoE2ItemChecker;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // program_ui_design 硬規則：PerMonitorV2，喺建立任何控件之前。
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}

/// <summary>
/// 語意色 token（v2.5）。對比逐對計過（WCAG AA）：
/// 正文/次文字對背景同卡片面全部 ≥ 8:1；白字對按鈕底 7.28:1、
/// hover 底 5.57:1；評級/稀有度/Tier 色對卡片面最低 6.46:1；
/// 邊框對背景 3.74:1、對卡片面 3.43:1（非文字 ≥ 3:1）。
/// </summary>
internal static class Theme
{
    public static readonly Color Bg = Color.FromArgb(20, 18, 16);
    public static readonly Color Card = Color.FromArgb(30, 27, 23);
    public static readonly Color InputBg = Color.FromArgb(43, 39, 33);
    public static readonly Color TextPrimary = Color.FromArgb(242, 237, 227);
    public static readonly Color TextSecondary = Color.FromArgb(207, 200, 184);
    public static readonly Color TextMutedOnCard = Color.FromArgb(184, 178, 164);
    public static readonly Color Accent = Color.FromArgb(227, 185, 62);
    public static readonly Color Border = Color.FromArgb(122, 110, 88);
    public static readonly Color ButtonBg = Color.FromArgb(107, 83, 32);
    public static readonly Color ButtonHover = Color.FromArgb(128, 100, 40);
    public static readonly Color ButtonDown = Color.FromArgb(90, 69, 26);

    public static Font Body(float size = 10.5F, bool bold = false) =>
        new("Microsoft JhengHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular);
}

internal sealed class MainForm : Form
{
    private readonly RichTextBox _output = new();
    private readonly Label _status = new();
    private readonly CheckBox _topMost = new();
    private string _lastClipboard = "";
    private readonly ComboBox _preset = new();
    private readonly TextBox _keywords = new();
    private readonly TextBox _league = new();
    private ItemInfo? _currentItem;
    private Button? _updateBtn;
    private UpdateManifest? _pendingUpdate;
    private string? _stagedBat;
    private string _lastItemText = "";
    private readonly System.Windows.Forms.Timer _poll = new() { Interval = 400 };

    [DllImport("user32.dll")] private static extern bool AddClipboardFormatListener(IntPtr hwnd);
    protected override void WndProc(ref Message m)
    {
        const int WM_CLIPBOARDUPDATE = 0x031D;
        const int WM_HOTKEY = 0x0312;
        if (m.Msg == WM_CLIPBOARDUPDATE) CheckClipboard();
        if (m.Msg == WM_HOTKEY) TriggerGameCopy();
        base.WndProc(ref m);
    }

    public MainForm()
    {
        Text = "PoE2 裝備質素檢測 v2.6";
        ClientSize = new Size(800, 880);
        MinimumSize = new Size(720, 720); // 防縮到重疊（program_ui_design）
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Theme.Bg;
        Font = Theme.Body();
        TopMost = true;

        // 容器佈局：TableLayoutPanel 分行，唔用死座標；間距全用 4px 尺度。
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 6,
            Padding = new Padding(16),
            BackColor = Theme.Bg,
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));       // 標題
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 56F));  // 狀態（兩行）
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));       // 常用動作
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));       // 設定
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));       // 次要動作
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));  // 結果
        Controls.Add(root);

        var title = new Label
        {
            Text = "PoE2 實時裝備質素檢測 v2.6",
            Font = Theme.Body(16F, bold: true),
            ForeColor = Theme.Accent,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 8),
        };
        root.Controls.Add(title, 0, 0);

        _status.Text = "喺遊戲指住裝備撳 F8 或 Ctrl+Alt+D，本程式會幫你觸發遊戲複製再即時評分；或自己撳 Ctrl+Alt+C 都得。";
        _status.ForeColor = Theme.TextSecondary;
        _status.Font = Theme.Body();
        _status.Dock = DockStyle.Fill;
        _status.TextAlign = ContentAlignment.TopLeft;
        _status.Margin = new Padding(0, 0, 0, 12);
        root.Controls.Add(_status, 0, 1);

        // 常用動作列（FlowLayout 自動換行，唔會疊）
        var mainActions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = true,
            Margin = new Padding(0, 0, 0, 12),
            BackColor = Theme.Bg,
        };
        _topMost.Text = "置頂顯示";
        _topMost.Checked = true;
        _topMost.ForeColor = Theme.TextPrimary;
        _topMost.Font = Theme.Body();
        _topMost.AutoSize = true;
        _topMost.MinimumSize = new Size(0, 36);
        _topMost.Margin = new Padding(0, 0, 16, 8);
        _topMost.CheckedChanged += (_, _) => TopMost = _topMost.Checked;
        mainActions.Controls.Add(_topMost);

        var pasteBtn = MakeButton("貼上檢測");
        pasteBtn.Click += (_, _) => { _lastClipboard = ""; CheckClipboard(force: true); };
        mainActions.Controls.Add(pasteBtn);

        _updateBtn = MakeButton("檢查更新");
        _updateBtn.Click += OnUpdateClick;
        mainActions.Controls.Add(_updateBtn);

        var sampleBtn = MakeButton("範例（剔骨手套）");
        sampleBtn.Click += (_, _) => ShowItem(SampleItem);
        mainActions.Controls.Add(sampleBtn);
        root.Controls.Add(mainActions, 0, 2);

        // 設定區：標籤欄 + 輸入欄對齊成欄
        var settings = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 4,
            RowCount = 2,
            Margin = new Padding(0, 0, 0, 12),
            BackColor = Theme.Bg,
        };
        settings.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        settings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58F));
        settings.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        settings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42F));
        settings.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));
        settings.RowStyles.Add(new RowStyle(SizeType.Absolute, 44F));

        settings.Controls.Add(MakeLabel("Build 預設"), 0, 0);
        _preset.DropDownStyle = ComboBoxStyle.DropDownList;
        _preset.Items.AddRange(new object[] { "萬兵之主·剔骨 (Master at Arms)", "通用", "物理攻擊", "元素法術", "召喚", "坦克生存" });
        _preset.SelectedIndex = 0;
        StyleInput(_preset);
        _preset.Dock = DockStyle.Fill;
        _preset.Margin = new Padding(8, 4, 0, 4);
        _preset.SelectedIndexChanged += (_, _) => { if (_currentItem is not null) ShowItem(_lastItemText); };
        settings.SetColumnSpan(_preset, 3);
        settings.Controls.Add(_preset, 1, 0);

        settings.Controls.Add(MakeLabel("自訂關鍵詞"), 0, 1);
        _keywords.PlaceholderText = "逗號分隔，命中 x1.5";
        StyleInput(_keywords);
        _keywords.Dock = DockStyle.Fill;
        _keywords.Margin = new Padding(8, 4, 16, 4);
        settings.Controls.Add(_keywords, 1, 1);

        settings.Controls.Add(MakeLabel("聯盟"), 2, 1);
        _league.Text = "Conquerors of Wraeclast";
        StyleInput(_league);
        _league.Dock = DockStyle.Fill;
        _league.Margin = new Padding(8, 4, 0, 4);
        settings.Controls.Add(_league, 3, 1);
        root.Controls.Add(settings, 0, 3);

        // 次要動作列
        var subActions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            WrapContents = true,
            Margin = new Padding(0, 0, 0, 12),
            BackColor = Theme.Bg,
        };
        var priceBtn = MakeButton("查市價");
        priceBtn.Click += async (_, _) =>
        {
            if (_currentItem is null) { _status.Text = "未檢測裝備，唔查得市價。先撳 F8 檢測一件。"; return; }
            priceBtn.Enabled = false;
            priceBtn.Text = "查緊市價…";
            _status.Text = "查緊官方交易市價…";
            try
            {
                string result = await PriceChecker.CheckAsync(_currentItem, _league.Text.Trim());
                _output.AppendText("\n" + result + "\n");
                _status.Text = "市價查詢完成。";
            }
            catch (Exception ex) { _status.Text = "市價查詢失敗：" + ex.Message; }
            finally { priceBtn.Enabled = true; priceBtn.Text = "查市價"; }
        };
        subActions.Controls.Add(priceBtn);

        var diagBtn = MakeButton("診斷剪貼簿");
        diagBtn.Click += (_, _) => { _lastClipboard = ""; CheckClipboard(force: true); };
        subActions.Controls.Add(diagBtn);

        var hint = new Label
        {
            Text = "熱鍵 F8 / Ctrl+Alt+D · 只讀剪貼簿，唔讀遊戲記憶體",
            ForeColor = Theme.TextSecondary,
            Font = Theme.Body(9F),
            AutoSize = true,
            Margin = new Padding(8, 12, 0, 8),
        };
        subActions.Controls.Add(hint);
        root.Controls.Add(subActions, 0, 4);

        _output.Dock = DockStyle.Fill;
        _output.Margin = new Padding(0);
        _output.BackColor = Theme.Card;
        _output.ForeColor = Theme.TextPrimary;
        _output.Font = Theme.Body(11F);
        _output.ReadOnly = true;
        _output.BorderStyle = BorderStyle.FixedSingle;
        root.Controls.Add(_output, 0, 5);

        Shown += (_, _) =>
        {
            AddClipboardFormatListener(Handle);
            bool hk1 = RegisterHotKey(Handle, 1, 0x0002 | 0x0001, 0x44); // Ctrl+Alt+D
            bool hk2 = RegisterHotKey(Handle, 2, 0, 0x77); // F8
            bool admin = new System.Security.Principal.WindowsPrincipal(
                System.Security.Principal.WindowsIdentity.GetCurrent())
                .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            // 狀態唔只靠顏色：文字講明 OK / 被佔用同替代做法。
            _status.Text = $"熱鍵 Ctrl+Alt+D：{(hk1 ? "OK" : "被佔用")}　F8：{(hk2 ? "OK" : "被佔用")}　管理員：{(admin ? "是" : "否")}。"
                + ((hk1 && hk2) ? "遊戲指住裝備撳 F8 或 Ctrl+Alt+D。"
                                : "熱鍵被其他程式佔用，可改用 Ctrl+Alt+C 自己複製，程式照樣即時評分。");
            _poll.Tick += (_, _) => CheckClipboard();
            _poll.Start();
            _output.Text = "未有裝備資料。\n\n用法：\n1. 開 PoE2，指住裝備\n2. 撳 F8 或 Ctrl+Alt+D（程式觸發遊戲進階複製），或自己撳 Ctrl+Alt+C\n3. 呢度即時顯示評級、每條詞綴 Tier 同 roll 幾多 %\n\n想先睇效果，撳上面「範例（剔骨手套）」。\n程式只讀剪貼簿，唔讀遊戲記憶體。";
        };
    }

    private static Label MakeLabel(string text) => new()
    {
        Text = text,
        ForeColor = Theme.TextPrimary,
        Font = Theme.Body(),
        AutoSize = true,
        Anchor = AnchorStyles.Left,
        Margin = new Padding(0, 12, 0, 0),
    };

    private static void StyleInput(Control c)
    {
        c.BackColor = Theme.InputBg;
        c.ForeColor = Color.White;
        c.Font = Theme.Body(11F);
        c.MinimumSize = new Size(0, 36);
    }

    private static Button MakeButton(string text) => new()
    {
        Text = text,
        AutoSize = true,
        MinimumSize = new Size(112, 36),
        Padding = new Padding(16, 0, 16, 0),
        Margin = new Padding(0, 0, 8, 8),
        BackColor = Theme.ButtonBg,
        ForeColor = Color.White,
        FlatStyle = FlatStyle.Flat,
        Font = Theme.Body(11F, bold: true),
        FlatAppearance =
        {
            BorderColor = Theme.Border,
            BorderSize = 1,
            MouseOverBackColor = Theme.ButtonHover,
            MouseDownBackColor = Theme.ButtonDown,
        },
    };

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll")] private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    private async void TriggerGameCopy()
    {
        _status.Text = $"收到熱鍵 {DateTime.Now:HH:mm:ss}，觸發遊戲複製中…";
        System.Media.SystemSounds.Beep.Play();
        // One user hotkey press = ask the game for its own advanced copy, then read clipboard.
        const byte VK_CONTROL = 0x11, VK_MENU = 0x12, VK_C = 0x43;
        const uint KEYUP = 0x0002;
        keybd_event(VK_CONTROL, 0, 0, UIntPtr.Zero);
        keybd_event(VK_MENU, 0, 0, UIntPtr.Zero);
        keybd_event(VK_C, 0, 0, UIntPtr.Zero);
        await Task.Delay(60);
        keybd_event(VK_C, 0, KEYUP, UIntPtr.Zero);
        keybd_event(VK_MENU, 0, KEYUP, UIntPtr.Zero);
        keybd_event(VK_CONTROL, 0, KEYUP, UIntPtr.Zero);
        await Task.Delay(350);
        _lastClipboard = "";
        CheckClipboard(force: true);
    }

    private void CheckClipboard(bool force = false)
    {
        try
        {
            if (!Clipboard.ContainsText()) return;
            string text = Clipboard.GetText();
            if (!force && text == _lastClipboard) return;
            _lastClipboard = text;
            if (ItemParser.LooksLikeItem(text)) ShowItem(text);
            else if (force)
            {
                string preview = text.Length == 0 ? "(空)" : text.Replace("\r", " ").Replace("\n", " / ");
                if (preview.Length > 90) preview = preview[..90] + "…";
                _status.Text = "剪貼簿唔係裝備資料，內容係：" + preview;
            }
        }
        catch { /* clipboard busy */ }
    }

    private void ShowItem(string text)
    {
        _lastItemText = text;
        var item = ItemParser.Parse(TcNormalizer.Normalize(text));
        _currentItem = item;
        ItemParser.RecomputeDps(item);
        var (score, grade, advice) = Scorer.Score(item, _preset.SelectedItem?.ToString() ?? "通用", _keywords.Text);

        _output.Clear();
        void Line(string s, Color? color = null, bool bold = false, float size = 11F)
        {
            _output.SelectionColor = color ?? Theme.TextPrimary;
            _output.SelectionFont = Theme.Body(size, bold);
            _output.AppendText(s + "\n");
        }

        Color rarityColor = item.Rarity switch
        {
            "Unique" => Color.FromArgb(224, 138, 76),
            "Rare" => Color.FromArgb(255, 255, 119),
            "Magic" => Color.FromArgb(157, 157, 255),
            _ => Color.White
        };
        Line(item.Name, rarityColor, true, 15F);
        if (item.Base != item.Name) Line(item.Base, rarityColor, false, 12F);
        Line($"{item.ItemClass} · {item.Rarity} · 物等 {item.ItemLevel?.ToString() ?? "?"}"
             + (item.Quality is not null ? $" · 品質 {item.Quality}%" : ""),
             Theme.TextMutedOnCard);
        Line("");
        Color gradeColor = grade switch
        {
            "S" => Color.FromArgb(255, 200, 40),
            "A" => Color.FromArgb(94, 220, 130),
            "B" => Color.FromArgb(106, 184, 255),
            "C" => Color.FromArgb(216, 216, 216),
            _ => Color.FromArgb(255, 138, 122)
        };
        // 評級唔只靠顏色：加文字描述。
        string gradeWord = grade switch
        {
            "S" => "極品", "A" => "好裝", "B" => "中上", "C" => "普通", _ => "偏弱"
        };
        Line($"質素評級 {grade}（{gradeWord}）　{score:0} / 100", gradeColor, true, 18F);
        Line(advice, Color.FromArgb(220, 214, 200));
        Line("");

        if (item.TotalDps is not null)
        {
            Line($"武器 DPS：總 {item.TotalDps:0}"
                 + (item.PhysDps is not null ? $"（物理 {item.PhysDps:0}" : "")
                 + (item.EleDps is not null ? $" 元素 {item.EleDps:0}" : "")
                 + (item.PhysDps is not null ? "）" : "")
                 + (item.CritChance is not null ? $" · 暴擊 {item.CritChance:0.00}%" : "")
                 + (item.Aps is not null ? $" · 攻速 {item.Aps:0.00}" : ""),
                 Color.FromArgb(255, 190, 90), true, 12F);
            Line("");
        }

        foreach (var p in item.Properties)
            Line(p, Color.FromArgb(185, 203, 232));
        if (item.Properties.Count > 0) Line("");

        foreach (var m in item.Mods)
        {
            string tag = m.Kind switch
            {
                "Prefix" => "前綴", "Suffix" => "後綴", "Implicit" => "固有",
                "Rune" => "符文", "Enchant" => "附魔", "Desecrated" => "褻瀆", _ => "詞綴"
            };
            string tier = m.Tier is not null ? $" T{m.Tier}" : "";
            string roll = m.RollPct is not null ? $" · roll {m.RollPct:0}%" : "";
            Color c = m.Tier switch
            {
                1 => Color.FromArgb(255, 200, 40),
                2 => Color.FromArgb(94, 220, 130),
                3 => Color.FromArgb(140, 200, 255),
                _ => Theme.TextPrimary
            };
            Line($"[{tag}{tier}{roll}] {m.Text}", c);
        }

        int prefixes = item.Mods.Count(m => m.Kind == "Prefix");
        int suffixes = item.Mods.Count(m => m.Kind == "Suffix");
        if (item.Rarity == "Rare")
        {
            Line("");
            Line($"空位：前綴 {Math.Max(0, 3 - prefixes)} · 後綴 {Math.Max(0, 3 - suffixes)}",
                 Theme.TextMutedOnCard);
        }
        _status.Text = $"已檢測：{item.Name}（{DateTime.Now:HH:mm:ss}）· 繼續 Ctrl+Alt+C 下一件即時更新。";
    }

    // 範例跟 Lam 現用剔骨手套方向：+2 近戰、攻速、護甲、火抗/混沌抗；
    // 固有電抗已滿 75，唔計入評分（固有唔入 explicit 評分）。
    private const string SampleItem = """
        Item Class: Gloves
        Rarity: Rare
        Doom Grip
        Expert Leatherscale Gloves
        --------
        Armour: 214 (augmented)
        --------
        Item Level: 82
        --------
        { Implicit Modifier — Elemental, Lightning, Resistance }
        +18(15-20)% to Lightning Resistance
        { Prefix Modifier "of the Boxer" (Tier: 1) — Attack, Melee }
        +2 to Level of all Melee Skills
        { Prefix Modifier "Stalwart" (Tier: 2) — Armour }
        43(40-49)% increased Armour
        { Prefix Modifier "Healthy" (Tier: 2) — Life }
        +78(70-84) to maximum Life
        { Suffix Modifier "of the Storm" (Tier: 2) — Attack, Speed }
        15(14-16)% increased Attack Speed
        { Suffix Modifier "of the Fox" (Tier: 2) — Elemental, Fire, Resistance }
        +32(31-35)% to Fire Resistance
        { Suffix Modifier "of Bameth" (Tier: 2) — Chaos, Resistance }
        +27(24-28)% to Chaos Resistance
        """;

    private async void OnUpdateClick(object? sender, EventArgs e)
    {
        if (_stagedBat != null) { UpdateService.ApplyAndRestart(_stagedBat); return; }
        if (_updateBtn != null) _updateBtn.Enabled = false;
        try
        {
            _pendingUpdate ??= await UpdateService.CheckAsync();
            if (_pendingUpdate == null) { _status.Text = $"已係最新版本 v{UpdateLogic.CurrentVersion}（或者暫時連唔到 GitHub）。"; return; }
            _stagedBat = await UpdateService.DownloadAndStageAsync(_pendingUpdate, msg => _status.Text = msg);
            if (_stagedBat != null && _updateBtn != null) _updateBtn.Text = "下載完成，撳此重啟更新";
        }
        finally { if (_updateBtn != null) _updateBtn.Enabled = true; }
    }
}

internal static class PriceChecker
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(20)
    };

    static PriceChecker()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("PoE2ItemChecker/2.6 (personal price check)");
        Http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    }

    public static async Task<string> CheckAsync(ItemInfo item, string league)
    {
        // Unique: search by name. Others: search by base type (English client names).
        bool isUnique = item.Rarity == "Unique";
        string query = isUnique
            ? "{\"query\":{\"status\":{\"option\":\"online\"},\"name\":\"" + Escape(item.Name) + "\",\"stats\":[{\"type\":\"and\",\"filters\":[]}]},\"sort\":{\"price\":\"asc\"}}"
            : "{\"query\":{\"status\":{\"option\":\"online\"},\"type\":\"" + Escape(item.Base) + "\",\"stats\":[{\"type\":\"and\",\"filters\":[]}]},\"sort\":{\"price\":\"asc\"}}";

        string searchUrl = $"https://www.pathofexile.com/api/trade2/search/poe2/{Uri.EscapeDataString(league)}";
        using var content = new StringContent(query, System.Text.Encoding.UTF8, "application/json");
        using var resp = await Http.PostAsync(searchUrl, content);
        if ((int)resp.StatusCode == 429)
            return "市價：被官方限流（429），等一陣再查。";
        if (!resp.IsSuccessStatusCode)
            return $"市價：查詢失敗 HTTP {(int)resp.StatusCode}。底材名可能係繁中，官方交易 API 只認英文名；傳奇裝用英文名查到嘅機會較高。";

        using var doc = System.Text.Json.JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        string id = root.GetProperty("id").GetString() ?? "";
        var ids = root.GetProperty("result").EnumerateArray().Take(10)
                      .Select(e => e.GetString()).Where(s => s is not null).ToList();
        int total = root.TryGetProperty("total", out var t) ? t.GetInt32() : ids.Count;
        if (ids.Count == 0) return "市價：官方交易冇同類上架。";

        string fetchUrl = $"https://www.pathofexile.com/api/trade2/fetch/{string.Join(",", ids)}?query={id}&realm=poe2";
        using var fetchResp = await Http.GetAsync(fetchUrl);
        if (!fetchResp.IsSuccessStatusCode)
            return $"市價：搵到 {total} 件上架，但讀取價格失敗 HTTP {(int)fetchResp.StatusCode}。";

        using var fetchDoc = System.Text.Json.JsonDocument.Parse(await fetchResp.Content.ReadAsStringAsync());
        var prices = new List<string>();
        foreach (var entry in fetchDoc.RootElement.GetProperty("result").EnumerateArray())
        {
            if (entry.ValueKind == System.Text.Json.JsonValueKind.Null) continue;
            if (!entry.TryGetProperty("listing", out var listing)) continue;
            if (!listing.TryGetProperty("price", out var price) || price.ValueKind == System.Text.Json.JsonValueKind.Null) continue;
            double amount = price.TryGetProperty("amount", out var a) ? a.GetDouble() : 0;
            string currency = price.TryGetProperty("currency", out var c) ? c.GetString() ?? "" : "";
            prices.Add($"{amount:0.##} {currency}");
        }
        if (prices.Count == 0) return $"市價：搵到 {total} 件上架，但冇標價。";
        string kind = isUnique ? "同名傳奇" : "同底材（未按詞綴篩選，僅供參考）";
        return $"市價（{league}，{kind}，共 {total} 件）：最低 {string.Join(" / ", prices.Take(5))}";
    }

    private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");

}
