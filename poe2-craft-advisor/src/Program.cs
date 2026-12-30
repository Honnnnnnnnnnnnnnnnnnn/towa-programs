namespace PoE2CraftAdvisor;

/// <summary>v1.11.1 啟動防護：任何未處理例外都寫 log + 彈訊息，唔再 silent 死（Lam 報開程式冇反應）。</summary>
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
            CrashLog.Write("啟動", null);
            // program_ui_design 硬規則：PerMonitorV2 必須喺建立任何控件/字體之前設定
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
/// 語意顏色 token（PoE2 暗黑金屬風：深色底 + 金色/銅色邊框 + 稀有度色）。
/// 所有文字/背景配對已逐對計 WCAG 對比（背景 #0D0B09 / 卡片 #171310 / 浮層 #221C16）：
/// 主文字 #F5EFE3 = 17.2 / 16.1 / 14.7 : 1；次文字 #D8CBB2 = 12.3 / 11.5 / 10.5 : 1（≥4.5 ✓）
/// 金 #C8A24A = 8.2 / 7.7 / 7.0；亮金 #E8C15A = 11.4 / 10.7 / 9.8
/// 魔法藍 #8FB7FF = 9.7 / 9.1 / 8.3；稀有黃 #FFE873 = 15.9 / 15.0 / 13.7；獨特橙 #FF9E57 = 9.6 / 9.0 / 8.3
/// 主掣字 #1A1206 對金 #C8A24A = 7.7、對亮金 = 10.8；成功 #8FD694 對成功底 = 8.3；錯誤 #FFB4A8 對錯誤底 = 9.6
/// 銅邊框 #A8842F 對三層底 = 5.6 / 5.3 / 4.8（非文字 ≥3 ✓）
/// </summary>
internal static class Theme
{
    public static readonly Color Bg = Color.FromArgb(0x0D, 0x0B, 0x09);
    public static readonly Color Card = Color.FromArgb(0x17, 0x13, 0x10);
    public static readonly Color Raised = Color.FromArgb(0x22, 0x1C, 0x16);
    public static readonly Color Text = Color.FromArgb(0xF5, 0xEF, 0xE3);
    public static readonly Color TextSecondary = Color.FromArgb(0xD8, 0xCB, 0xB2);
    public static readonly Color Border = Color.FromArgb(0xA8, 0x84, 0x2F); // 銅金邊框
    public static readonly Color Accent = Color.FromArgb(0xC8, 0xA2, 0x4A); // 金
    public static readonly Color AccentHover = Color.FromArgb(0xE8, 0xC1, 0x5A); // 亮金
    public static readonly Color OnAccent = Color.FromArgb(0x1A, 0x12, 0x06);
    public static readonly Color MagicBlue = Color.FromArgb(0x8F, 0xB7, 0xFF);
    public static readonly Color RareYellow = Color.FromArgb(0xFF, 0xE8, 0x73);
    public static readonly Color UniqueOrange = Color.FromArgb(0xFF, 0x9E, 0x57);
    public static readonly Color Success = Color.FromArgb(0x8F, 0xD6, 0x94);
    public static readonly Color Warning = Color.FromArgb(0xFF, 0xD1, 0x66);
    public static readonly Color Error = Color.FromArgb(0xFF, 0xB4, 0xA8);
    public static readonly Color ErrorBg = Color.FromArgb(0x33, 0x18, 0x1C);
    public static readonly Color SuccessBg = Color.FromArgb(0x17, 0x30, 0x1F);

    // 字體尺度（pt，約等於 12/14/16/20px @96dpi）：Caption 9.5 / Body 11 / Subtitle 12.5 / Title 16
    // v1.13 (0009 U1): static readonly 快取字體，唔再每次取用都 new Font 漏 GDI handle
    public const string FontName = "Microsoft JhengHei UI"; // 繁中 fallback（Segoe UI 無繁中字形）
    public static readonly Font Title = new(FontName, 16f, FontStyle.Bold);
    public static readonly Font Subtitle = new(FontName, 12.5f, FontStyle.Bold);
    public static readonly Font Body = new(FontName, 11f);
    public static readonly Font BodyBold = new(FontName, 11f, FontStyle.Bold);
    public static readonly Font Caption = new(FontName, 9.5f);
    public static readonly Font ArrowFont = new(FontName, 14f, FontStyle.Bold);
    public static readonly Font BranchArrowFont = new(FontName, 11f, FontStyle.Bold);
    public static readonly Font GlyphFont = new(FontName, 16f, FontStyle.Bold);
    public static readonly Font HeroPctFont = new(FontName, 22f, FontStyle.Bold);
}

/// <summary>金邊卡片：銅金邊框 + 頂部金線，PoE 物品框感覺。邊框寬按 DPI 縮放。</summary>
internal sealed class GoldPanel : Panel
{
    public Color BorderColor { get; set; } = Theme.Border;
    public bool TopAccent { get; set; }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        float scale = DeviceDpi / 96f;
        using var pen = new Pen(BorderColor, Math.Max(1f, scale));
        var r = ClientRectangle;
        e.Graphics.DrawRectangle(pen, r.X, r.Y, r.Width - 1, r.Height - 1);
        if (TopAccent)
        {
            using var gold = new SolidBrush(Theme.Accent);
            e.Graphics.FillRectangle(gold, r.X, r.Y, r.Width, Math.Max(2f, 2 * scale));
        }
    }
}

internal sealed class MainForm : Form
{
    private readonly TextBox _paste = new() { Multiline = true, ScrollBars = ScrollBars.Vertical };
    private readonly ComboBox _rarity = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly NumericUpDown _openP = Num(0, 3), _openS = Num(0, 3), _totalMods = Num(0, 6);
    private readonly TextBox _baseType = new();
    private readonly TextBox _league = new() { Text = "Conquerors of Wraeclast" };
    private readonly DataGridView _targets = new();
    private readonly Dictionary<string, TextBox> _prices = new();
    private readonly RichTextBox _output = new() { ReadOnly = true };
    private readonly Label _status = new() { Text = "就緒：貼上裝備文字，或者由剪貼簿貼上解析。" };
    private readonly Panel _banner = new() { Visible = false };
    private readonly Label _bannerText = new() { AutoSize = false, Dock = DockStyle.Fill };
    private ItemInfo? _item;
    private readonly FlowLayoutPanel _planFlow = new()
    {
        Dock = DockStyle.Fill, AutoScroll = true, WrapContents = true,
        BackColor = Theme.Card, Padding = new Padding(12), Visible = false,
    };
    private readonly Label _priceSource = new()
    {
        Text = "材料價：未自動查（可手動填，或撳「自動查材料價」）",
        AutoSize = true, Font = Theme.Caption, ForeColor = Theme.TextSecondary,
        Margin = new Padding(0, 4, 0, 8),
    };
    private readonly Button _updateBtn = new();
    private readonly ToolTip _tip = new();
    // v1.9 互動逐步實作：左右共用同一個 session，永遠同步
    private CraftSession? _session;
    private bool _syncing;
    private bool _ready;
    private readonly Label _progressStatus = new() { AutoSize = true, Font = Theme.Caption, ForeColor = Theme.Text, MaximumSize = new Size(540, 0), Margin = new Padding(0, 0, 0, 8) };
    private readonly Label _currentStep = new() { AutoSize = true, Font = Theme.BodyBold, ForeColor = Theme.Warning, MaximumSize = new Size(540, 0), Margin = new Padding(0, 0, 0, 8) };
    private readonly ComboBox _actualAffix = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox _actualSide = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly NumericUpDown _actualTier = Num(0, 10);
    private readonly TextBox _actualValue = new();
    private readonly TextBox _pasteUpdated = new() { Multiline = true, ScrollBars = ScrollBars.Vertical };
    private readonly Label _progressLog = new() { AutoSize = true, Font = Theme.Caption, ForeColor = Theme.TextSecondary, MaximumSize = new Size(540, 0), Margin = new Padding(0, 4, 0, 0) };
    private Button? _undoBtn;
    private sealed record ActualOption(string Side, string Text, string Family, string Display)
    { public override string ToString() => Display; }
    private UpdateManifest? _pendingUpdate;
    // v1.11/v1.12 路線模式 + 最近查到嘅成品最平價（太貴判斷 + 每步停手檢查用，貼新裝必清）
    private readonly RadioButton _modeMax = new() { Text = "最大機率優先", Checked = true, AutoSize = true, ForeColor = Theme.Text, Font = Theme.BodyBold };
    private readonly RadioButton _modeCost = new() { Text = "成本優先（最抵）", AutoSize = true, ForeColor = Theme.Text, Font = Theme.BodyBold };
    private double? _cheapestFinished;
    private DateTimeOffset? _cheapestFinishedAt;
    private Dictionary<string, double> _autoPrices = new();
    private RouteMode CurrentMode => _modeCost.Checked ? RouteMode.CostFirst : RouteMode.MaxChance;
    private string? _stagedBat;

    private static NumericUpDown Num(int min, int max) => new() { Minimum = min, Maximum = max };

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ClearPlanFlowControls();
            _tip.Dispose();
            foreach (var img in _iconCache.Values) img?.Dispose();
            _iconCache.Clear();
        }
        base.Dispose(disposing);
    }

    public MainForm()
    {
        Text = "PoE2 做裝顧問 v1.13.1";
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(1500, 950);
        MinimumSize = new Size(1100, 720);
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.Body;

        // 版面：標題列 → 主內容 → 狀態列（容器佈局，唔用死座標）
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = Theme.Bg };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        Controls.Add(root);

        root.Controls.Add(BuildHeader(), 0, 0);

        // v1.11.2 修啟動 crash（Lam crash.log 2026-12-29 22:04）：
        // 唔可以喺 constructor 未 layout/DPI 縮放前設 Panel1MinSize/Panel2MinSize/SplitterDistance——
        // 當時 SplitContainer 闊度仲係預設細尺寸，MinSize 總和超過闊度即拋
        // InvalidOperationException: SplitterDistance must be between Panel1MinSize and Width - Panel2MinSize。
        // 改為 Shown 後按實際闊度 clamp 先設（ConfigureSplit），resize 時再 clamp MinSize。
        var split = new SplitContainer
        {
            Dock = DockStyle.Fill, SplitterWidth = 8,
            BackColor = Theme.Bg,
        };
        root.Controls.Add(split, 0, 1);
        BuildLeft(split.Panel1);
        BuildRight(split.Panel2);
        bool splitConfigured = false;
        split.SizeChanged += (_, _) =>
        {
            try
            {
                ConfigureSplit(split, setDistance: !splitConfigured);
                // 未 layout 到足夠闊度前唔算完成，下次 resize 再試設目標距離
                float scale = Math.Max(1f, split.DeviceDpi / 96f);
                if (split.Width >= (480 + 420) * scale + split.SplitterWidth)
                    splitConfigured = true;
            }
            catch (Exception ex) { CrashLog.Write("ConfigureSplit", ex); }
        };

        _status.Dock = DockStyle.Fill;
        _status.BackColor = Theme.Card;
        _status.ForeColor = Theme.TextSecondary;
        _status.Font = Theme.Caption;
        _status.TextAlign = ContentAlignment.MiddleLeft;
        _status.Padding = new Padding(16, 0, 16, 0);
        root.Controls.Add(_status, 0, 2);

        _ready = true;
        try { EnsureSession(); } catch (Exception ex) { CrashLog.Write("EnsureSession", ex); }
        try { RefreshProgressUI(); } catch (Exception ex) { CrashLog.Write("RefreshProgressUI", ex); }
        try { ShowWelcome(); } catch (Exception ex) { CrashLog.Write("ShowWelcome", ex); }
        Shown += async (_, _) =>
        {
            _pendingUpdate = await UpdateService.CheckAsync();
            if (_pendingUpdate != null)
            {
                _updateBtn.Text = $"有新版 v{_pendingUpdate.Version}，撳此更新";
                _status.Text = $"有新版本 v{_pendingUpdate.Version}：{_pendingUpdate.Notes}（撳右上角掣先會下載，唔會自動換）";
            }
        };
    }

    /// <summary>
    /// 按 SplitContainer 實際闊度安全設定 MinSize 同 SplitterDistance（v1.11.2，v1.11.3 按 AG 覆核修 clamp 上限漏減 SplitterWidth）。
    /// 次序關鍵：先將 MinSize 降到 0，先至郁 SplitterDistance，最後先升返 MinSize——
    /// 任何一步都唔會違反 Panel1MinSize ≤ SplitterDistance ≤ Width - SplitterWidth - Panel2MinSize。
    /// 目標值按 DPI 縮放（Lam 4K 高 DPI）；闊度唔夠時 MinSize 按比例縮，永遠唔拋例外。
    /// setDistance=false（resize）只 clamp MinSize，唔郁用戶拖好嘅分隔位置。
    /// </summary>
    private static void ConfigureSplit(SplitContainer split, bool setDistance)
    {
        int width = split.Width;
        if (width <= 0) return;
        float scale = Math.Max(1f, split.DeviceDpi / 96f);
        int wantP1 = (int)Math.Round(480 * scale);
        int wantP2 = (int)Math.Round(420 * scale);
        int avail = width - split.SplitterWidth;
        if (avail <= 0) return;
        int p1 = wantP1, p2 = wantP2;
        if (p1 + p2 > avail)
        {
            // 闊度唔夠：按比例縮細兩個 MinSize，保證總和 ≤ 可用闊度
            double ratio = (double)avail / (p1 + p2);
            p1 = Math.Max(0, (int)Math.Floor(p1 * ratio));
            p2 = Math.Max(0, avail - p1);
        }
        int desired = setDistance
            ? (int)Math.Round(620 * scale)
            : split.SplitterDistance;
        int distance = Math.Clamp(desired, p1, Math.Max(p1, avail - p2));
        // 先降 MinSize 到 0（降細永遠安全），再設距離，最後升返 MinSize
        if (split.Panel1MinSize != 0) split.Panel1MinSize = 0;
        if (split.Panel2MinSize != 0) split.Panel2MinSize = 0;
        if (split.SplitterDistance != distance) split.SplitterDistance = distance;
        if (split.Panel1MinSize != p1) split.Panel1MinSize = p1;
        if (split.Panel2MinSize != p2) split.Panel2MinSize = p2;
    }

    private Control BuildHeader()
    {
        var header = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Card, Padding = new Padding(24, 8, 24, 8) };
        var title = new Label
        {
            Text = "PoE2 做裝顧問", Font = Theme.Title, ForeColor = Theme.AccentHover,
            AutoSize = true, Dock = DockStyle.Left,
        };
        var sub = new Label
        {
            Text = "v1.13.1｜珠寶 Raw Bloodstone 重鑄 · 路線比較 · 每步快取停手檢查 · ilvl≤64 警告 · 詞綴池成功率 · 互動逐步",
            Font = Theme.Caption, ForeColor = Theme.TextSecondary,
            AutoSize = true, Dock = DockStyle.Left, Padding = new Padding(16, 12, 0, 0),
        };
        _updateBtn.Text = "檢查更新";
        _updateBtn.AutoSize = true; _updateBtn.Height = 36; _updateBtn.Dock = DockStyle.Right;
        _updateBtn.FlatStyle = FlatStyle.Flat; _updateBtn.Font = Theme.BodyBold; _updateBtn.Cursor = Cursors.Hand;
        _updateBtn.BackColor = Theme.Raised; _updateBtn.ForeColor = Theme.Text;
        _updateBtn.FlatAppearance.BorderColor = Theme.Border;
        _updateBtn.Click += OnUpdateClick;
        header.Controls.Add(_updateBtn);
        header.Controls.Add(sub);
        header.Controls.Add(title);
        return header;
    }

    // ---------- 共用控件工廠（4px 間距尺度、控件高 36、圓角視覺靠邊框色階） ----------
    private static Label Lbl(string text, bool secondary = false) => new()
    {
        Text = text, AutoSize = true,
        ForeColor = secondary ? Theme.TextSecondary : Theme.Text,
        Font = secondary ? Theme.Caption : Theme.Body,
        Margin = new Padding(0, 8, 0, 4),
    };

    private static void StyleInput(Control c)
    {
        c.BackColor = Theme.Raised;
        c.ForeColor = Theme.Text;
        c.Font = Theme.Body;
        if (c is TextBox tb) tb.BorderStyle = BorderStyle.FixedSingle;
        if (c is ComboBox cb) cb.FlatStyle = FlatStyle.Flat;
        c.Margin = new Padding(0, 0, 8, 8);
    }

    private Button Btn(string text, bool primary = false)
    {
        var b = new Button
        {
            Text = text, Height = 36, AutoSize = true, MinimumSize = new Size(120, 36),
            Padding = new Padding(16, 0, 16, 0), Margin = new Padding(0, 0, 8, 8),
            FlatStyle = FlatStyle.Flat, Font = Theme.BodyBold, Cursor = Cursors.Hand,
            BackColor = primary ? Theme.Accent : Theme.Raised,
            ForeColor = primary ? Theme.OnAccent : Theme.Text,
        };
        b.FlatAppearance.BorderColor = primary ? Theme.Accent : Theme.Border;
        b.FlatAppearance.BorderSize = 1;
        // 五態：hover 疊亮、pressed 再深、focus 外框、disabled 自動降對比
        b.MouseEnter += (_, _) => { if (b.Enabled) b.BackColor = primary ? Theme.AccentHover : Color.FromArgb(0x33, 0x2A, 0x1E); };
        b.MouseLeave += (_, _) => b.BackColor = primary ? Theme.Accent : Theme.Raised;
        b.GotFocus += (_, _) => b.FlatAppearance.BorderColor = Theme.Accent;
        b.LostFocus += (_, _) => b.FlatAppearance.BorderColor = primary ? Theme.Accent : Theme.Border;
        return b;
    }

    /// <summary>一張分區卡：標題 + 說明 + 內容（TableLayout 單欄）。</summary>
    private static (Panel card, TableLayoutPanel body) Card(string title, string? hint = null)
    {
        var card = new GoldPanel
        {
            Dock = DockStyle.Top, AutoSize = true, BackColor = Theme.Card, TopAccent = true,
            Padding = new Padding(16), Margin = new Padding(0, 0, 0, 16),
        };
        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, AutoSize = true, BackColor = Theme.Card,
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.Controls.Add(new Label
        {
            Text = title, Font = Theme.Subtitle, ForeColor = Theme.AccentHover,
            AutoSize = true, Margin = new Padding(0, 0, 0, 4),
        });
        if (hint is not null)
            body.Controls.Add(new Label
            {
                Text = hint, Font = Theme.Caption, ForeColor = Theme.TextSecondary,
                AutoSize = true, MaximumSize = new Size(540, 0), Margin = new Padding(0, 0, 0, 8),
            });
        card.Controls.Add(body);
        return (card, body);
    }

    private static FlowLayoutPanel Row() => new()
    {
        AutoSize = true, Dock = DockStyle.Fill, WrapContents = true,
        Margin = new Padding(0), Padding = new Padding(0),
    };

    private void BuildLeft(Panel panel)
    {
        var scroll = new Panel
        {
            Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Bg,
            Padding = new Padding(16, 16, 8, 16),
        };
        panel.Controls.Add(scroll);
        var stack = new TableLayoutPanel
        {
            Dock = DockStyle.Top, ColumnCount = 1, AutoSize = true, BackColor = Theme.Bg,
        };
        stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        scroll.Controls.Add(stack);

        // ① 貼裝備
        var (card1, body1) = Card("① 貼上裝備", "遊戲內對住件裝撳 Ctrl+Alt+C（進階複製，英文／繁中都得），貼入嚟解析前綴／後綴空位。");
        StyleInput(_paste);
        _paste.Height = 112;
        _paste.Dock = DockStyle.Fill;
        body1.Controls.Add(_paste);
        var row1 = Row();
        var clipBtn = Btn("由剪貼簿貼上並解析", primary: true);
        clipBtn.Click += (_, _) =>
        {
            if (Clipboard.ContainsText()) { _paste.Text = Clipboard.GetText(); ParseItem(); }
            else SetStatus("剪貼簿冇文字：先喺遊戲 Ctrl+Alt+C 複製件裝。", warn: true);
        };
        var parseBtn = Btn("解析裝備");
        parseBtn.Click += (_, _) => ParseItem();
        row1.Controls.Add(clipBtn);
        row1.Controls.Add(parseBtn);
        body1.Controls.Add(row1);
        stack.Controls.Add(card1);

        // ② 手動設定
        var (card2, body2) = Card("② 手動設定（解析唔到先用）", "冇進階複製標記時，自己填稀有度同空位。");
        var row2 = Row();
        _rarity.Items.AddRange(new object[] { "Normal", "Magic", "Rare" });
        _rarity.SelectedItem = "Rare";
        _rarity.Width = 120; _rarity.Height = 36;
        StyleInput(_rarity);
        row2.Controls.Add(_rarity);
        foreach (var (label, num) in new[] { ("空前綴", _openP), ("空後綴", _openS), ("總詞數", _totalMods) })
        {
            var l = Lbl(label); l.Margin = new Padding(8, 8, 4, 8);
            num.Width = 64; num.Height = 36;
            StyleInput(num);
            row2.Controls.Add(l);
            row2.Controls.Add(num);
        }
        body2.Controls.Add(row2);
        body2.Controls.Add(Lbl("底材英文名（查成品用，例如 Titan Mitts）", secondary: true));
        StyleInput(_baseType); _baseType.Dock = DockStyle.Fill; _baseType.Height = 36;
        body2.Controls.Add(_baseType);
        body2.Controls.Add(Lbl("聯盟 League", secondary: true));
        StyleInput(_league); _league.Dock = DockStyle.Fill; _league.Height = 36;
        body2.Controls.Add(_league);
        stack.Controls.Add(card2);
        // 手動設定改動（未開始實作時）即時同步 session + 右邊流程
        _rarity.SelectedIndexChanged += (_, _) => OnManualStateChanged();
        _openP.ValueChanged += (_, _) => OnManualStateChanged();
        _openS.ValueChanged += (_, _) => OnManualStateChanged();
        _totalMods.ValueChanged += (_, _) => OnManualStateChanged();

        // ③ 目標詞綴
        var (card3, body3) = Card("③ 揀目標詞綴", "解析裝備後，只顯示該類型 + ilvl 可以 roll 嘅詞綴同最高可達 T 階（數據：poe2db.tw）。機率按該類型前綴/後綴池計：已有詞綴同 group 唔會重覆出，會由池排除再重新歸一化；poe2db 有權重用權重，冇權重（雙手劍/珠寶）假設每個 family 等機率（估計）。表入面係鎖邊池機率，每步實際機率跟當時狀態喺右邊流程重算。件裝已有嘅詞會標「已有」。");
        StyleTargetsGrid();
        body3.Controls.Add(_targets);
        stack.Controls.Add(card3);

        // ③b 實作進度（v1.9）：完成一步填實際詞綴，右邊流程即時同步重算
        var (cardP, bodyP) = Card("實作進度（跟住做，左右同步）",
            "跟右邊流程落材料之後，喺度填實際出嘅詞綴撳「確認呢步結果」：左邊狀態同右邊流程（下一步材料／成功率／失敗率／累計聯合／預期剩餘成本／失敗分支）會即時一齊更新。改③目標勾選／機率都即時重算。");
        bodyP.Controls.Add(_progressStatus);
        bodyP.Controls.Add(_currentStep);
        bodyP.Controls.Add(Lbl("實際出嘅詞綴（下拉：該類型/ilvl 可 roll 嘅詞；或下面打實際數值文字）", secondary: true));
        StyleInput(_actualAffix); _actualAffix.Dock = DockStyle.Fill; _actualAffix.Height = 36;
        _actualAffix.SelectedIndexChanged += (_, _) =>
        {
            if (_actualAffix.SelectedItem is ActualOption o)
                _actualSide.SelectedItem = o.Side == "Prefix" ? "前綴" : "後綴";
        };
        bodyP.Controls.Add(_actualAffix);
        var prow2 = Row();
        _actualSide.Items.AddRange(new object[] { "前綴", "後綴" });
        _actualSide.SelectedItem = "前綴";
        _actualSide.Width = 96; _actualSide.Height = 36; StyleInput(_actualSide);
        prow2.Controls.Add(_actualSide);
        var tierLbl = Lbl("Tier（0=唔填）"); tierLbl.Margin = new Padding(8, 8, 4, 8);
        prow2.Controls.Add(tierLbl);
        _actualTier.Width = 64; _actualTier.Height = 36; StyleInput(_actualTier);
        prow2.Controls.Add(_actualTier);
        bodyP.Controls.Add(prow2);
        bodyP.Controls.Add(Lbl("實際數值文字（可選，填咗以呢個為準，例如：物理傷害提高 160%）", secondary: true));
        StyleInput(_actualValue); _actualValue.Dock = DockStyle.Fill; _actualValue.Height = 36;
        bodyP.Controls.Add(_actualValue);
        var brow = Row();
        var confirmBtn = Btn("確認呢步結果", primary: true);
        confirmBtn.Click += (_, _) => ConfirmStepResult();
        _undoBtn = Btn("復原一步");
        _undoBtn.Click += (_, _) => UndoStep();
        var resetBtn = Btn("重置進度");
        resetBtn.Click += (_, _) => ResetProgress();
        brow.Controls.Add(confirmBtn);
        brow.Controls.Add(_undoBtn);
        brow.Controls.Add(resetBtn);
        bodyP.Controls.Add(brow);
        bodyP.Controls.Add(Lbl("或者：貼上更新後裝備文字（Ctrl+Alt+C）成個狀態同步", secondary: true));
        StyleInput(_pasteUpdated); _pasteUpdated.Height = 72; _pasteUpdated.Dock = DockStyle.Fill;
        bodyP.Controls.Add(_pasteUpdated);
        var syncBtn = Btn("貼上更新後裝備並同步");
        syncBtn.Click += (_, _) => SyncFromPastedItem();
        bodyP.Controls.Add(syncBtn);
        bodyP.Controls.Add(_progressLog);
        stack.Controls.Add(cardP);

        // ④ 貨幣價格
        var (card4, body4) = Card("④ 材料價格（自動查，chaos 等值）", "撳「自動查材料價」即刻查貨幣/Omen/Essence/Bone 價填入，唔使自己輸入；查完想改就直接改格仔（手動覆寫）。" + MaterialPrices.PriceSourceNote);
        var prow = Row();
        PriceBox("exalted", "崇高石", prow, "exalted"); PriceBox("omenSin", "Sinistral Omen", prow, "omen-sinistral");
        PriceBox("omenDex", "Dextral Omen", prow, "omen-dextral"); PriceBox("annul", "無效石", prow, "annulment");
        PriceBox("chaos", "混沌石", prow, "chaos"); PriceBox("whittling", "Whittling Omen", prow, "omen-whittling"); PriceBox("regal", "富豪石", prow, "regal");
        PriceBox("trans", "蛻變石", prow, "transmutation"); PriceBox("aug", "增幅石", prow, "augmentation");
        PriceBox("divine", "神聖石", prow, "divine"); PriceBox("essence", "Essence(Greater Body 代表)", prow, "essence");
        PriceBox("boneRib", "Bone 肋骨(Preserved)", prow, "desecrated"); PriceBox("boneJawbone", "Bone 顎骨(Preserved)", prow, "bone-jawbone");
        PriceBox("boneCollarbone", "Bone 鎖骨(Preserved)", prow, "bone-collarbone");
        PriceBox("greaterExalted", "Greater 崇高石", prow, "exalted-greater"); PriceBox("perfectExalted", "Perfect 崇高石", prow, "exalted-perfect");
        PriceBox("omenHomo", "Homogenising Omen", prow); PriceBox("omenNecro", "Necromancy Omen", prow);
        PriceBox("omenEchoes", "Abyssal Echoes Omen", prow); PriceBox("omenLight", "Light Omen", prow, "omen-light");
        PriceBox("omenErasure", "Erasure Omen", prow, "omen-sinistral-erasure");
        PriceBox("perfectEssence", "Perfect Essence", prow, "essence-perfect"); PriceBox("fracturing", "Fracturing Orb", prow, "fracturing");
        PriceBox("forgemarkGreater", "Greater Forgemark材料", prow); PriceBox("forgemarkPerfect", "Perfect Forgemark材料", prow);
        PriceBox("baseItem", "同底材一件價(三合一)", prow); PriceBox("boneAncient", "Ancient Bone", prow, "desecrated");
        PriceBox("divineInChaos", "1 Divine = ? chaos", prow);
        PriceBox("exaltedInChaos", "1 Exalted = ? chaos", prow);
        body4.Controls.Add(prow);
        var autoPriceBtn = Btn("自動查材料價", primary: true);
        autoPriceBtn.Click += async (_, _) => await FetchMaterialPricesAsync(autoPriceBtn);
        body4.Controls.Add(autoPriceBtn);
        body4.Controls.Add(_priceSource);
        stack.Controls.Add(card4);

        // 動作列：一個 primary（產生計劃），其餘 secondary
        var (card5, body5) = Card("⑤ 出計劃／比價");
        var row3 = Row();
        var planBtn = Btn("產生一步一步計劃", primary: true);
        planBtn.Click += (_, _) => ShowPlan();
        var simBtn = Btn("模擬成本分佈");
        simBtn.Click += (_, _) => ShowSimulation();
        var tradeBtn = Btn("查成品價並對比");
        tradeBtn.Click += async (_, _) => await CheckFinishedAsync(tradeBtn);
        var autoBtn = Btn("一鍵：自動查價＋計劃＋成品對比", primary: true);
        autoBtn.Click += async (_, _) =>
        {
            await FetchMaterialPricesAsync(autoBtn);
            ShowPlan();
            await CheckFinishedAsync(autoBtn);
        };
        row3.Controls.Add(autoBtn);
        row3.Controls.Add(planBtn);
        row3.Controls.Add(simBtn);
        row3.Controls.Add(tradeBtn);
        body5.Controls.Add(row3);
        body5.Controls.Add(Lbl("一鍵會自動查材料價、計總成本、查成品（instant buyout）對比；貴過成品出紅色警告列成品俾你。", secondary: true));
        stack.Controls.Add(card5);
    }

    private void StyleTargetsGrid()
    {
        _targets.Dock = DockStyle.Fill;
        _targets.Height = 320;
        _targets.BackgroundColor = Theme.Card;
        _targets.BorderStyle = BorderStyle.None;
        _targets.EnableHeadersVisualStyles = false;
        _targets.AllowUserToAddRows = false;
        _targets.RowHeadersVisible = false;
        _targets.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        _targets.RowTemplate.Height = 32;
        _targets.ColumnHeadersHeight = 36;
        _targets.Font = Theme.Body;
        _targets.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Theme.Raised, ForeColor = Theme.AccentHover, Font = Theme.BodyBold,
            Alignment = DataGridViewContentAlignment.MiddleLeft,
        };
        _targets.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Theme.Card, ForeColor = Theme.Text,
            SelectionBackColor = Color.FromArgb(0x4A, 0x3A, 0x1A),
            SelectionForeColor = Theme.Text,
        };
        _targets.AlternatingRowsDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Theme.Raised, ForeColor = Theme.Text,
            SelectionBackColor = Color.FromArgb(0x4A, 0x3A, 0x1A),
            SelectionForeColor = Theme.Text,
        };
        _targets.GridColor = Theme.Border;
        _targets.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "要", Width = 44 });
        _targets.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "詞綴（最高可達階數值）", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, ReadOnly = true });
        _targets.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "T階", Width = 96, ReadOnly = true });
        _targets.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "邊", Width = 56, ReadOnly = true });
        _targets.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "池機率 %", Width = 88 });
        FillLegacyTargets();
        // 勾選即時提交 + 改目標/機率即時重算（左右同步）
        _targets.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (_targets.IsCurrentCellDirty) _targets.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        _targets.CellValueChanged += (_, _) => OnTargetsChanged();
    }

    private void PriceBox(string key, string label, FlowLayoutPanel parent, string? iconId = null)
    {
        var cell = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, AutoSize = true,
            Margin = new Padding(0, 0, 16, 8), WrapContents = false,
        };
        var head = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 4) };
        if (iconId is not null && LoadIcon(iconId) is { } img)
            head.Controls.Add(new PictureBox
            {
                Image = img, SizeMode = PictureBoxSizeMode.Zoom,
                Width = 24, Height = 24, Margin = new Padding(0, 0, 4, 0),
            });
        var l = Lbl(label, secondary: true);
        l.Margin = new Padding(0, 2, 0, 0);
        head.Controls.Add(l);
        cell.Controls.Add(head);
        var tb = new TextBox { Width = 112, Height = 36 };
        StyleInput(tb);
        tb.Margin = new Padding(0);
        _prices[key] = tb;
        cell.Controls.Add(tb);
        parent.Controls.Add(cell);
    }

    private void BuildRight(Panel panel)
    {
        var wrap = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4,
            BackColor = Theme.Bg, Padding = new Padding(8, 16, 16, 16),
        };
        wrap.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        wrap.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        // v1.8 失敗分支卡要高度：流程圖同文字結果各佔一半，流程圖內部可捲動
        wrap.RowStyles.Add(new RowStyle(SizeType.Percent, 58));
        wrap.RowStyles.Add(new RowStyle(SizeType.Percent, 42));
        panel.Controls.Add(wrap);

        var titleRow = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, 8) };
        titleRow.Controls.Add(new Label
        {
            Text = "解析結果／計劃／比價　路線模式：", Font = Theme.Subtitle, ForeColor = Theme.Text,
            AutoSize = true, Margin = new Padding(0, 0, 8, 0),
        });
        _modeMax.CheckedChanged += (_, _) => { if (_ready && _modeMax.Checked) ShowPlan(); };
        _modeCost.CheckedChanged += (_, _) => { if (_ready && _modeCost.Checked) ShowPlan(); };
        titleRow.Controls.Add(_modeMax);
        titleRow.Controls.Add(_modeCost);
        wrap.Controls.Add(titleRow, 0, 0);

        // 警告/成功橫額：顏色 + 圖示文字，唔只靠顏色傳達
        _banner.Dock = DockStyle.Fill;
        _banner.Margin = new Padding(0, 0, 0, 8);
        _banner.Padding = new Padding(16, 8, 16, 8);
        _bannerText.Font = Theme.BodyBold;
        _bannerText.TextAlign = ContentAlignment.MiddleLeft;
        _banner.Controls.Add(_bannerText);
        wrap.Controls.Add(_banner, 0, 1);

        _output.Dock = DockStyle.Fill;
        _output.BackColor = Theme.Card;
        _output.ForeColor = Theme.Text;
        _output.Font = Theme.Body;
        _output.BorderStyle = BorderStyle.None;
        wrap.Controls.Add(_planFlow, 0, 2);
        wrap.Controls.Add(_output, 0, 3);
    }

    private void SetStatus(string text, bool warn = false)
    {
        _status.Text = text;
        _status.ForeColor = warn ? Theme.Warning : Theme.TextSecondary;
    }

    private void ShowBanner(string text, bool isError)
    {
        _banner.Visible = true;
        _banner.BackColor = isError ? Theme.ErrorBg : Theme.SuccessBg;
        _bannerText.ForeColor = isError ? Theme.Error : Theme.Success;
        _bannerText.Text = text;
        _banner.Height = 48;
    }

    private void HideBanner() => _banner.Visible = false;

    private void ShowWelcome()
    {
        HideBanner();
        _output.Text =
            "點用\n\n" +
            "1. 貼上裝備文字解析（或由剪貼簿貼上）\n" +
            "2. 揀目標詞綴\n" +
            "3. 撳「一鍵：自動查價＋計劃＋成品對比」（材料價自動查，唔使輸入）\n" +
            "4. 跟住做：每完成一步，喺左邊「實作進度」填實際出嘅詞綴確認（或貼上更新後裝備），右邊流程同成功/失敗率即時同步更新；填錯可復原一步。\n\n" +
            "計劃會一步一步講：下一步用咩、估計機率、預期成本、出唔到點救。\n" +
            "「查成品價並對比」會查官方交易 instant buyout 成品，預期成本貴過成品會出紅色警告叫你直接買。\n\n" +
            "限制（老實講）：\n" +
            "• 成功率按詞綴池計：該類型前綴/後綴池、ilvl 可 roll Tier、已有詞綴同 group 排除（唔會重覆出）、Omen 鎖邊（冇 Omen 兩邊開就合併池）。poe2db 有權重用權重；冇權重（雙手劍/珠寶）假設每個 family 等機率，係估計，唔係官方權重。冇池數據先用手填估計。\n" +
            "• 詞綴數據來自 poe2db.tw（2026-12-29）：手套/頭/身/鞋/腰帶/戒指/項鍊/雙手劍/珠寶，按類型+ilvl 篩選。\n" +
            "• 材料價自動查：" + MaterialPrices.PriceSourceNote + "成品用官方交易 instant buyout。查唔到會講明未計，可手動填。\n" +
            "• 預期成本／模擬 p90 係" + Planner.CostDisclaimer + "\n" +
            "• 成品搜尋用底材名 + 已知詞綴 ID 篩選，部分詞綴未有 ID 會漏篩，結果僅供參考。\n" +
            "• 材料圖示係 PoE2 遊戲圖示（版權屬 GGG，經 poe2db.tw 取得），非官方工具。";
    }

    private void ParseItem()
    {
        if (_paste.Text.Trim().Length == 0)
        {
            SetStatus("未貼裝備文字：貼入①再撳解析，或者用剪貼簿貼上。", warn: true);
            return;
        }
        _item = ItemParser.Parse(_paste.Text);
        // v1.12 (F5): 貼新裝必須清舊成品價快取，避免上一件裝嘅成品價殘留誤判
        _cheapestFinished = null;
        _cheapestFinishedAt = null;
        _syncing = true;
        var (maxP, maxS) = _item.SlotCaps();
        string normRarity = ItemParser.NormalizeRarity(_item.Rarity);
        if (_rarity.Items.Contains(normRarity)) _rarity.SelectedItem = normRarity;
        int openP = Math.Max(0, maxP - _item.PrefixCount - _item.DesecratedPrefixCount);
        int openS = Math.Max(0, maxS - _item.SuffixCount - _item.DesecratedSuffixCount);
        if (_item.HasSideInfo)
        {
            _openP.Value = Math.Clamp(openP, 0, 3);
            _openS.Value = Math.Clamp(openS, 0, 3);
        }
        _totalMods.Value = Math.Clamp(_item.Mods.Count(m => m.Kind is "Prefix" or "Suffix" or "Explicit" or "Desecrated"), 0, 6);
        if (_item.Base.Length > 0) _baseType.Text = _item.Base;

        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"解析結果：{_item.Name}（{_item.Base}）");
        sb.AppendLine($"稀有度 {_item.Rarity}｜ilvl {_item.ItemLevel?.ToString() ?? "?"}｜類別 {_item.ItemClass}");
        if (_item.HasSideInfo)
            sb.AppendLine($"前綴 {_item.PrefixCount + _item.DesecratedPrefixCount}/{maxP}（空 {openP}）｜後綴 {_item.SuffixCount + _item.DesecratedSuffixCount}/{maxS}（空 {openS}）");
        else
            sb.AppendLine("⚠ 文字入面冇前綴/後綴標記（要用 Ctrl+Alt+C 進階複製先有）。請喺左邊手動填空前綴/空後綴。");
        if (_item.Corrupted) sb.AppendLine("⚠ 已汙染，唔可以再改詞綴。");
        sb.AppendLine();
        foreach (var m in _item.Mods)
            sb.AppendLine($"[{m.Kind}{(m.Tier is null ? "" : $" T{m.Tier}")}] {m.Text}");
        sb.AppendLine("\n" + RefreshTargets(_item));
        _syncing = false;
        // v1.9：解析即建立實作 session，左邊進度同右邊流程同步
        _session = CraftSession.FromItem(_item, SelectedTargets());
        RefreshProgressUI();
        // v1.12 (P1-B): 解析完即顯示 ilvl≤64 策略／高 Tier 損失提示
        if (AffixDb.Ilvl64StrategyWarning(_session.ClassKey, _item.ItemLevel, Prices()) is { } ilvlNote)
            sb.AppendLine("\n" + ilvlNote);
        sb.AppendLine("\n下一步：揀目標詞綴，撳「一鍵：自動查價＋計劃＋成品對比」；跟住做嗰陣喺「實作進度」填實際出嘅詞，右邊即時更新。");
        _output.Text = sb.ToString();
        RenderPlanFlow(CurrentPlan());
        if (_item.Corrupted) ShowBanner("⚠ 件裝已汙染，唔可以再改詞綴。", isError: true);
        else HideBanner();
        SetStatus($"已解析 {_item.Name}：前綴空 {openP}、後綴空 {openS}。");
    }

    private List<(CraftTarget, double)> SelectedTargets()
    {
        var list = new List<(CraftTarget, double)>();
        foreach (DataGridViewRow row in _targets.Rows)
        {
            if (row.Cells[0].Value is true && row.Tag is CraftTarget mod)
            {
                double prob = double.TryParse(row.Cells[4].Value?.ToString(), out var v) ? v : 5;
                list.Add((mod, prob));
            }
        }
        return list;
    }

    private void FillLegacyTargets()
    {
        _targets.Rows.Clear();
        foreach (var t in Catalog.Targets)
        {
            int i = _targets.Rows.Add(false, t.Name, "—", t.Side == "Prefix" ? "前綴" : "後綴", t.DefaultProbPct.ToString("0.#"));
            _targets.Rows[i].Tag = CraftTarget.From(t);
        }
    }

    /// <summary>解析後：目標清單只留該裝備類型 + ilvl 可 roll 嘅詞綴，顯示最高可達 T 階。</summary>
    private string RefreshTargets(ItemInfo item)
    {
        string? key = AffixDb.ClassKeyFor(item);
        if (key is null || item.ItemLevel is null)
        {
            FillLegacyTargets();
            return key is null
                ? "（呢種類型未有詞綴數據覆蓋，目標清單用通用表；覆蓋：手套/頭/身/鞋/腰帶/戒指/項鍊/雙手劍/珠寶）"
                : "（冇 ilvl，目標清單用通用表；用 Ctrl+Alt+C 進階複製會有 ilvl）";
        }
        var options = AffixDb.OptionsFor(key, item.ItemLevel.Value, item);
        if (options.Count == 0) { FillLegacyTargets(); return "（詞綴數據載入失敗，目標清單用通用表）"; }
        _targets.Rows.Clear();
        foreach (var o in options)
        {
            string name = o.DisplayText + (o.AlreadyOnItem ? "（已有）" : "");
            string prob = o.ProbPct is null ? "5" : o.ProbPct.Value.ToString("0.##");
            int i = _targets.Rows.Add(false, name, o.TierLabel, o.Family.Side == "Prefix" ? "前綴" : "後綴", prob);
            // v1.12 (F4): 接入已核實嘅官方 TradeStatId，唔再寫死空字串
            string statId = Catalog.TradeStatIdForFamily(o.Family.Family, o.DisplayText);
            _targets.Rows[i].Tag = new CraftTarget(
                o.DisplayText, o.Family.Side, statId, Family: o.Family.Family, Note:
                AffixDb.Classes[key].WeightsAvailable
                    ? $"poe2db 權重池機率；可達 {o.ReachableTiers} 階，最高 {o.TierLabel}"
                    : $"poe2db 冇呢類權重，池內 family 等機率估計；可達 {o.ReachableTiers} 階，最高 {o.TierLabel}");
            if (o.AlreadyOnItem)
                _targets.Rows[i].DefaultCellStyle.ForeColor = Theme.TextSecondary;
        }
        var cls = AffixDb.Classes[key];
        return $"目標清單已按 {cls.NameTw}（{key}）ilvl {item.ItemLevel} 篩選：{options.Count} 條可 roll 詞綴（數據 poe2db.tw）。";
    }


    // ---------- v1.9 互動逐步實作（左右同步） ----------
    private CraftSession EnsureSession()
    {
        if (_session is not null) return _session;
        _session = _item is not null
            ? CraftSession.FromItem(_item, SelectedTargets())
            : SessionFromManual();
        return _session;
    }

    private CraftSession SessionFromManual()
    {
        string rarity = _rarity.SelectedItem?.ToString() ?? "Rare";
        string classKey = _item is not null ? (AffixDb.ClassKeyFor(_item) ?? "") : "";
        int cap = rarity switch
        {
            "Magic" => 1,
            "Rare" => classKey.StartsWith("jewel") ? 2 : 3,
            _ => 0,
        };
        int presentP = Math.Clamp(cap - (int)_openP.Value, 0, cap);
        int presentS = Math.Clamp(cap - (int)_openS.Value, 0, cap);
        var mods = new List<SessionMod>();
        for (int i = 0; i < presentP; i++) mods.Add(new SessionMod("Prefix", "（已有前綴，未填內容）"));
        for (int i = 0; i < presentS; i++) mods.Add(new SessionMod("Suffix", "（已有後綴，未填內容）"));
        return new CraftSession(rarity, (int)_openP.Value, (int)_openS.Value, mods,
            SelectedTargets(), _item?.Corrupted ?? false, classKey, _item?.ItemLevel);
    }

    private void OnManualStateChanged()
    {
        if (!_ready || _syncing) return;
        if (_session is not null && _session.Log.Count > 0) return; // 實作中以 session 為準
        _session = SessionFromManual();
        RefreshProgressUI();
        ShowPlan();
    }

    private void OnTargetsChanged()
    {
        if (!_ready || _syncing) return;
        EnsureSession().SyncTargets(SelectedTargets());
        RefreshProgressUI();
        ShowPlan();
    }

    private void SyncManualFromSession()
    {
        if (_session is null) return;
        _syncing = true;
        try
        {
            if (_rarity.Items.Contains(_session.Rarity)) _rarity.SelectedItem = _session.Rarity;
            _openP.Value = Math.Clamp(_session.OpenPrefix, 0, 3);
            _openS.Value = Math.Clamp(_session.OpenSuffix, 0, 3);
            _totalMods.Value = Math.Clamp(_session.TotalMods, 0, 6);
        }
        finally { _syncing = false; }
    }

    private void RefreshProgressUI()
    {
        var session = EnsureSession();
        _progressStatus.Text = session.StatusSummary();
        var plan = session.CurrentPlan(Prices());
        var step = plan.Steps.FirstOrDefault(st => !st.Optional);
        _currentStep.Text = session.AllTargetsDone
            ? "✓ 目標全部達成，唔使再落材料。"
            : step is null
                ? "▶ 而家做呢步：未揀目標詞綴（喺③勾選），或者先解析裝備。"
                : $"▶ 而家做呢步：{step.Title}" +
                  (step.ProbPct is { } pp ? $"｜單次成功 {Planner.FormatPct(pp)}" : "") +
                  (step.FailProbPct is { } fp ? $"｜失敗 {Planner.FormatPct(fp)}" : "") +
                  (plan.OverallSuccessPct is { } ov ? $"｜剩餘計劃一次過成功 {Planner.FormatPct(ov)}" : "") +
                  $"｜預期剩餘成本約 {plan.TotalExpectedChaos:0.#} chaos（下限）";
        _progressLog.Text = session.Log.Count == 0
            ? "實作記錄：（未開始）"
            : "實作記錄：\n" + string.Join("\n", session.Log.Select(l =>
                $"  {(l.HitTarget ? "✓" : "✗")} 第{l.StepNo}步 {l.Action} → {l.ResultText}（{l.Note}）"));
        if (_undoBtn is not null) _undoBtn.Enabled = session.CanUndo;
        // 目標表已達成行轉綠，左右一眼對得上
        foreach (DataGridViewRow row in _targets.Rows)
        {
            if (row.Tag is CraftTarget mod)
            {
                bool done = session.Targets.Any(t => t.Done &&
                    ((t.Mod.Family.Length > 0 && t.Mod.Family == mod.Family) || t.Mod.Name == mod.Name));
                row.DefaultCellStyle.ForeColor = done ? Theme.Success : Theme.Text;
            }
        }
        FillActualAffixOptions(session);
    }

    private void FillActualAffixOptions(CraftSession session)
    {
        var selected = _actualAffix.SelectedItem as ActualOption;
        _actualAffix.Items.Clear();
        var options = new List<ActualOption>();
        string key = session.ClassKey;
        if (key.Length > 0 && session.ItemLevel is { } ilvl)
        {
            var presentFamilies = session.PresentFamilies().ToHashSet();
            foreach (var o in AffixDb.OptionsFor(key, ilvl, null))
            {
                if (presentFamilies.Contains(o.Family.Family)) continue;
                string sideTw = o.Family.Side == "Prefix" ? "前綴" : "後綴";
                options.Add(new ActualOption(o.Family.Side, o.DisplayText, o.Family.Family,
                    $"[{sideTw} {o.TierLabel}] {o.DisplayText}"));
            }
        }
        else
        {
            foreach (var t in Catalog.Targets)
                options.Add(new ActualOption(t.Side, t.Name, "",
                    $"[{(t.Side == "Prefix" ? "前綴" : "後綴")}] {t.Name}"));
        }
        foreach (var o in options) _actualAffix.Items.Add(o);
        if (selected is not null)
        {
            int idx = options.FindIndex(o => o.Display == selected.Display);
            if (idx >= 0) _actualAffix.SelectedIndex = idx;
        }
    }

    private void ConfirmStepResult()
    {
        var session = EnsureSession();
        var option = _actualAffix.SelectedItem as ActualOption;
        string selectedSide = _actualSide.SelectedItem?.ToString() == "後綴" ? "Suffix" : "Prefix";
        var (side, text, family) = CraftSession.ResolveActualInput(
            session, selectedSide, option?.Side, option?.Text, option?.Family, _actualValue.Text);
        int? tier = _actualTier.Value > 0 ? (int)_actualTier.Value : null;
        var step = session.CurrentStep(Prices());
        string action = step is not null ? MaterialCatalog.Label(step.MaterialId) : "落材料";
        string? error = session.ApplyResult(side, text, tier, family, action);
        if (error is not null)
        {
            SetStatus(error, warn: true);
            ShowBanner("⚠ " + error, isError: true);
            return;
        }
        _actualValue.Text = "";
        _actualTier.Value = 0;
        SyncManualFromSession();
        RefreshProgressUI();
        ShowPlan();
        var last = session.Log[^1];
        SetStatus(last.HitTarget
            ? $"✓ 第{last.StepNo}步中目標！右邊流程已更新下一步。"
            : $"✗ 第{last.StepNo}步唔係目標詞，右邊流程已按新狀態更新（救援/止蝕睇失敗分支）。",
            warn: !last.HitTarget);
    }

    private void UndoStep()
    {
        var session = EnsureSession();
        if (!session.Undo()) { SetStatus("冇得復原：未有實作記錄。", warn: true); return; }
        SyncManualFromSession();
        RefreshProgressUI();
        ShowPlan();
        SetStatus("已復原一步，左右狀態已同步返上一步。");
    }

    private void ResetProgress()
    {
        var session = EnsureSession();
        session.Reset();
        session.SyncTargets(SelectedTargets());
        SyncManualFromSession();
        RefreshProgressUI();
        ShowPlan();
        SetStatus("實作進度已重置，右邊流程返去第一步。");
    }

    private void SyncFromPastedItem()
    {
        string text = _pasteUpdated.Text.Trim();
        if (text.Length == 0 && Clipboard.ContainsText()) text = Clipboard.GetText();
        if (text.Length == 0)
        {
            SetStatus("未貼更新後裝備文字：遊戲 Ctrl+Alt+C 後貼入嚟，或者直接撳同步用剪貼簿。", warn: true);
            return;
        }
        var parsed = ItemParser.Parse(text);
        var session = EnsureSession();
        string? error = session.ApplyParsedItem(parsed);
        if (error is not null) { SetStatus(error, warn: true); ShowBanner("⚠ " + error, isError: true); return; }
        if (_item is not null && (_item.Base != parsed.Base || _item.ItemClass != parsed.ItemClass))
        {
            _cheapestFinished = null;
            _cheapestFinishedAt = null;
        }
        _item = parsed;
        SyncManualFromSession();
        RefreshProgressUI();
        ShowPlan();
        SetStatus("✓ 已用貼上裝備同步狀態，右邊流程已更新。");
    }

    private CurrencyPrices Prices()
    {
        double Get(string k) => _prices.TryGetValue(k, out var tb) && double.TryParse(tb.Text, out var v) ? v : 0;
        double Auto(string materialId) => _autoPrices.TryGetValue(materialId, out var v) ? v : 0;
        return new CurrencyPrices
        {
            Transmutation = Get("trans"), Augmentation = Get("aug"), Regal = Get("regal"),
            Exalted = Get("exalted"), Chaos = Get("chaos"), Annulment = Get("annul"), Divine = Get("divine"),
            OmenSinistral = Get("omenSin"), OmenDextral = Get("omenDex"),
            OmenWhittling = Get("whittling"), Essence = Get("essence"),
            BoneRib = Get("boneRib"), BoneJawbone = Get("boneJawbone"), BoneCollarbone = Get("boneCollarbone"),
            BoneCranium = Auto("bone-cranium"),
            BoneGnawedRib = Auto("bone-gnawed-rib"), BoneGnawedJawbone = Auto("bone-gnawed-jawbone"),
            BoneGnawedCollarbone = Auto("bone-gnawed-collarbone"),
            BoneAncientRib = Auto("bone-ancient-rib"), BoneAncientJawbone = Auto("bone-ancient-jawbone"),
            BoneAncientCollarbone = Auto("bone-ancient-collarbone"),
            GreaterExalted = Get("greaterExalted"), PerfectExalted = Get("perfectExalted"),
            OmenHomogenising = Get("omenHomo"), OmenNecromancy = Get("omenNecro"),
            OmenNecromancyDextral = Auto("omen-necromancy-dextral"),
            OmenEchoes = Get("omenEchoes"), OmenLight = Get("omenLight"), OmenErasure = Get("omenErasure"),
            OmenErasureDextral = Auto("omen-erasure-dextral"),
            PerfectEssence = Get("perfectEssence"), Fracturing = Get("fracturing"),
            ForgemarkGreater = Get("forgemarkGreater"), ForgemarkPerfect = Get("forgemarkPerfect"),
            ForgemarkCrimsonIron = Auto("forgemark-crimson-iron"),
            ForgemarkScarletHide = Auto("forgemark-scarlet-hide"),
            ForgemarkVermilionGold = Auto("forgemark-vermilion-gold"),
            ForgemarkSanguineIron = Auto("forgemark-sanguine-iron"),
            ForgemarkIncurableHide = Auto("forgemark-incurable-hide"),
            ForgemarkAuricGold = Auto("forgemark-auric-gold"),
            ForgemarkSovereignIron = Auto("forgemark-sovereign-iron"),
            ForgemarkUndyingHide = Auto("forgemark-undying-hide"),
            ForgemarkEternalGold = Auto("forgemark-eternal-gold"),
            ForgemarkRawBloodstone = Auto("forgemark-raw-bloodstone"),
            BaseItem = Get("baseItem"), BoneAncient = Get("boneAncient"),
            DivineInChaos = Get("divineInChaos"), ExaltedInChaos = Get("exaltedInChaos"),
        };
    }

    private CraftState State() => EnsureSession().ToCraftState();

    private PlanResult CurrentPlan() => EnsureSession().CurrentPlan(Prices());

    /// <summary>v1.11: 下一個未達成目標嘅候選路線（填一步結果後自動重算）。</summary>
    private RouteComparison? CurrentRoutes()
    {
        var session = EnsureSession();
        var next = session.RemainingTargets.FirstOrDefault();
        if (next is null) return null;
        return RoutePlanner.Compare(session.ToCraftState(), next.Mod, next.ProbPct,
            Prices(), CurrentMode, _cheapestFinished);
    }

    private void ShowPlan()
    {
        HideBanner();
        var prices = Prices();
        var plan = CurrentPlan();
        var sb = new System.Text.StringBuilder();
        var session = EnsureSession();
        sb.AppendLine("=== 一步一步做裝計劃（左右同步）===\n");
        sb.AppendLine(session.StatusSummary());
        if (session.Log.Count > 0)
        {
            sb.AppendLine("已完成步驟：");
            foreach (var l in session.Log)
                sb.AppendLine($"  {(l.HitTarget ? "✓" : "✗")} 第{l.StepNo}步 {l.Action} → {l.ResultText}（{l.Note}）");
        }
        if (session.AllTargetsDone) sb.AppendLine("✓ 目標全部達成，唔使再落材料。");
        sb.AppendLine();
        // v1.12 (P1-B): ilvl>64 策略警告 + 鎖 ilvl≤64 失去嘅高 Tier（65–82）
        var focusFamilies = session.RemainingTargets.Select(t => t.Mod.Family).Where(f => f.Length > 0).ToList();
        if (AffixDb.Ilvl64StrategyWarning(session.ClassKey, session.ItemLevel, prices, focusFamilies) is { } ilvlWarn)
            sb.AppendLine(ilvlWarn + "\n");
        foreach (var w in plan.Warnings) sb.AppendLine("⚠ " + w + "\n");
        var routeCmp = CurrentRoutes();
        if (routeCmp is not null)
        {
            sb.AppendLine("=== 下一步候選路線比較（成功率/預期成本/成本備注）===");
            sb.AppendLine(routeCmp.Summary);
            foreach (var r in routeCmp.Routes)
            {
                string tag = (ReferenceEquals(r, routeCmp.Recommended) ? "★首選 " : "")
                    + (r.IsMaxChance ? "[最高成功率] " : "") + (r.IsBestValue ? "[最抵] " : "")
                    + (r.TooExpensive ? "[太貴，唔建議用] " : "");
                sb.AppendLine($"{tag}{r.Name}｜成功率 {(r.SuccessPct is { } rp ? Planner.FormatPct(rp) : "—")}" +
                    $"｜一次成本 {(r.AttemptCostChaos is { } ac ? ac.ToString("0.###") + " chaos" : "未計")}" +
                    $"｜預期成本 {(r.ExpectedCostChaos is { } ec ? ec.ToString("0.#") + " chaos" : "未計")}");
                sb.AppendLine("   風險：" + r.Risk);
                sb.AppendLine("   " + r.Detail);
                sb.AppendLine("   " + r.CostNote);
            }
            sb.AppendLine();
        }
        int n = 1;
        double remainingFromHere = plan.TotalExpectedChaos;
        foreach (var step in plan.Steps)
        {
            sb.AppendLine($"{n++}. {step.Title}");
            if (!step.Optional)
            {
                var cp = Planner.EvaluateStepCheckpoint(step.ExpectedCostChaos, remainingFromHere, _cheapestFinished, _cheapestFinishedAt);
                sb.AppendLine("   停手檢查：" + cp.Summary);
                remainingFromHere = Math.Max(0, remainingFromHere - step.ExpectedCostChaos);
            }
            sb.AppendLine("   " + step.Detail);
            if (step.ProbPct is { } sp)
                sb.AppendLine($"   單次成功率 {Planner.FormatPct(sp)}" +
                    (step.ExpectedAttempts > 1.05 ? $"，平均試 {step.ExpectedAttempts:0.#} 次" : "") +
                    (step.FailProbPct is { } fp2 ? $"，失敗率 {Planner.FormatPct(fp2)}" : "") +
                    (step.CumulativeSuccessPct is { } cum2 ? $"，累計到呢步聯合成功率 {Planner.FormatPct(cum2)}" : ""));
            if (step.ProbDetail.Length > 0) sb.AppendLine("   " + step.ProbDetail);
            if (step.ExpectedCostChaos > 0)
                sb.AppendLine(step.Optional
                    ? $"   可選步驟成本：約 {step.ExpectedCostChaos:0.#} chaos 等值（未計入總預期成本）"
                    : $"   預期成本：約 {step.ExpectedCostChaos:0.#} chaos 等值");
            sb.AppendLine("   出唔到點救：" + step.FailBranch);
            foreach (var fo in step.FailOptions)
                sb.AppendLine($"   ✗ 失敗分支 [{fo.Symbol} {fo.KindLabel}] {fo.Title}" +
                    (fo.MaterialIds.Length > 0 ? "（" + string.Join("＋", fo.MaterialIds.Select(MaterialCatalog.Label)) + "）" : "") +
                    (fo.CostChaos is { } fc ? $" 約 {fc:0.###} chaos／次" : ""));
            sb.AppendLine();
        }
        sb.AppendLine($"預期剩餘成本：約 {plan.TotalExpectedChaos:0.#} chaos 等值（期望值，運氣差可以貴好多）");
        if (plan.OverallSuccessPct is { } overallPct)
            sb.AppendLine($"成個計劃一次過成功率：{Planner.FormatPct(overallPct)}。{plan.OverallSuccessNote}");
        sb.AppendLine(Planner.CostDisclaimer);
        sb.AppendLine("撳「查成品價並對比」對比市場成品，貴過成品就唔好做。");
        _output.Text = sb.ToString();
        RenderPlanFlow(plan);
        SetStatus($"計劃已更新：剩 {plan.Steps.Count(st => !st.Optional)} 步，預期剩餘成本約 {plan.TotalExpectedChaos:0.#} chaos 等值。");
    }

    private void ShowSimulation()
    {
        HideBanner();
        var targets = EnsureSession().RemainingTargets.Select(t => (t.Mod, t.ProbPct)).ToList();
        if (targets.Count == 0)
        {
            SetStatus("未揀目標詞綴（或者目標已經達成）：喺③勾選目標先。", warn: true);
            return;
        }
        var (median, p90, mean) = Planner.SimulateCost(State(), targets, Prices());
        _output.Text =
            "=== 成本模擬（20,000 次，按詞綴池機率同貨幣價；下限估計）===\n\n" +
            $"中位數成本：約 {median:0.#} chaos（下限）\n" +
            $"平均成本：約 {mean:0.#} chaos（下限）\n" +
            $"90% 情況唔超過：約 {p90:0.#} chaos（下限 p90；即係模型入面 10% 機會貴過呢個數，實際因救援成本只會更高）\n\n" +
            Planner.CostDisclaimer + "\n" +
            "提醒：模擬假設失敗可以原地重試，冇模擬滿位救援分支，所以 p90 偏低；冇權重嘅類型機率係等 family 估計，結果只供參考；貨幣價未填會顯示 0。";
        SetStatus("成本模擬完成。");
    }

    private async Task CheckFinishedAsync(Button tradeBtn)
    {
        var targets = SelectedTargets();
        var prices = Prices();
        var plan = CurrentPlan();
        HideBanner();
        tradeBtn.Enabled = false;
        var oldText = tradeBtn.Text;
        tradeBtn.Text = "處理緊…查緊成品價";
        SetStatus("查緊官方交易 instant buyout 成品…（只限 securable）");
        _output.Text = "查緊官方交易 instant buyout 成品…（只限 securable）";
        try
        {
            // v1.12 (F4): 明列實際送出篩選詞同漏篩詞（唔再靜默漏篩）
            var filter = Catalog.BuildTradeFilters(_item, targets.Select(t => t.Item1));
            var result = await TradeChecker.SearchFinishedAsync(_league.Text.Trim(), _baseType.Text.Trim(), filter.StatIds);
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("=== 成品比價（instant buyout only）===\n");
            sb.AppendLine(filter.IncludedNames.Count > 0
                ? $"實際送出篩選詞（{filter.IncludedNames.Count}）：{string.Join("、", filter.IncludedNames)}"
                : "實際送出篩選詞：0 條（只按底材搜尋，未篩詞綴）");
            if (filter.HasMissing)
                sb.AppendLine($"⚠ 部分未篩選（{filter.MissingNames.Count} 條無已核實官方 stat ID，成品最平價可能偏低）：{string.Join("、", filter.MissingNames)}");
            sb.AppendLine();
            if (result.Error.Length > 0) sb.AppendLine(result.Error);
            if (result.SearchUrl.Length > 0) sb.AppendLine("搜尋連結：" + result.SearchUrl + "\n");
            double? cheapestChaos = null;
            foreach (var l in result.Listings)
            {
                var chaos = TradeChecker.ToChaos(l, prices);
                if (chaos is not null && (cheapestChaos is null || chaos < cheapestChaos)) cheapestChaos = chaos;
                sb.AppendLine($"• {l.Name} — {l.Amount:0.##} {l.Currency}" +
                    (chaos is null ? "（未填匯率，換唔到 chaos）" : $"（約 {chaos:0.#} chaos）") +
                    $"｜賣家 {l.Account}（{l.CharName}）");
                if (l.Whisper.Length > 0) sb.AppendLine("  Whisper：" + l.Whisper);
            }
            sb.AppendLine($"\n共 {result.Total} 件符合上架（顯示頭 {result.Listings.Count} 件）。");
            sb.AppendLine($"你嘅預期做裝成本：約 {plan.TotalExpectedChaos:0.#} chaos 等值（下限估計）");
            sb.AppendLine(Planner.CostDisclaimer);
            // v1.12 (F5): 更新成品價快取＋時間戳，並即時重繪右邊路線卡同每步停手檢查
            _cheapestFinished = cheapestChaos;
            _cheapestFinishedAt = cheapestChaos is not null ? DateTimeOffset.Now : null;
            RenderPlanFlow(plan);
            string verdict = Planner.CompareVerdict(plan.TotalExpectedChaos, cheapestChaos);
            sb.AppendLine(verdict);
            _output.Text = sb.ToString();
            if (verdict.Contains("唔好做"))
            {
                ShowBanner("⚠ 唔好做，直接買成品！預期做裝成本貴過市場成品。", isError: true);
                int idx = _output.Text.IndexOf("⚠ 唔好做", StringComparison.Ordinal);
                if (idx >= 0)
                {
                    _output.Select(idx, verdict.Length);
                    _output.SelectionColor = Theme.Error;
                    _output.SelectionFont = Theme.BodyBold;
                    _output.Select(0, 0);
                }
            }
            else if (cheapestChaos is not null)
            {
                ShowBanner(filter.HasMissing
                    ? "✓ 預期成本低過成品最平價（⚠ 部分詞未篩選，買前自行確認成品詞綴）。"
                    : "✓ 做裝預期成本低過成品最平價，可以考慮自己做。", isError: false);
            }
            SetStatus(result.Error.Length > 0 ? "查價未完成，詳情睇右邊結果。" : $"查價完成：共 {result.Total} 件成品（已更新每步停手檢查）。", warn: result.Error.Length > 0);
        }
        finally
        {
            tradeBtn.Enabled = true;
            tradeBtn.Text = oldText;
        }
    }

    private async Task FetchMaterialPricesAsync(Button btn)
    {
        btn.Enabled = false;
        var old = btn.Text;
        btn.Text = "處理緊…查緊材料價";
        SetStatus("自動查緊材料價（貨幣/Omen/Essence/Bone/Forgemarks）…");
        try
        {
            var r = await MaterialPrices.FetchAsync(_league.Text.Trim());
            if (r.Error.Length > 0) { SetStatus(r.Error, warn: true); _priceSource.Text = "材料價：" + r.Error; return; }
            _autoPrices = new Dictionary<string, double>(r.ChaosByMaterial);
            void Set(string key, string materialId)
            {
                if (_prices.TryGetValue(key, out var tb) && r.ChaosByMaterial.TryGetValue(materialId, out var v))
                    tb.Text = v.ToString("0.###");
            }
            Set("trans", "transmutation"); Set("aug", "augmentation"); Set("regal", "regal");
            Set("exalted", "exalted"); Set("chaos", "chaos"); Set("annul", "annulment"); Set("divine", "divine");
            Set("omenSin", "omen-sinistral"); Set("omenDex", "omen-dextral");
            Set("whittling", "omen-whittling"); Set("essence", "essence");
            Set("boneRib", "bone-rib"); Set("boneJawbone", "bone-jawbone"); Set("boneCollarbone", "bone-collarbone");
            Set("greaterExalted", "greater-exalted"); Set("perfectExalted", "perfect-exalted");
            Set("omenHomo", "omen-homogenising"); Set("omenNecro", "omen-necromancy");
            Set("omenEchoes", "omen-echoes"); Set("omenLight", "omen-light"); Set("omenErasure", "omen-erasure");
            Set("perfectEssence", "perfect-essence"); Set("fracturing", "fracturing");
            // v1.12 (F1): 填入代表格（依當前裝備部位或預設防具/武器），各部位實際價同時由 _autoPrices 供應
            string ck = _session?.ClassKey ?? "";
            string fmGreaterId = ck == "two_hand_swords" ? "forgemark-sanguine-iron"
                : ck is "rings" or "amulets" ? "forgemark-auric-gold" : "forgemark-incurable-hide";
            string fmPerfectId = ck == "two_hand_swords" ? "forgemark-sovereign-iron"
                : ck is "rings" or "amulets" ? "forgemark-eternal-gold" : "forgemark-undying-hide";
            string boneAncId = ck == "two_hand_swords" ? "bone-ancient-jawbone"
                : ck is "belts" or "rings" or "amulets" ? "bone-ancient-collarbone" : "bone-ancient-rib";
            Set("forgemarkGreater", fmGreaterId);
            Set("forgemarkPerfect", fmPerfectId);
            Set("boneAncient", boneAncId);
            if (_prices.TryGetValue("divineInChaos", out var d)) d.Text = r.DivineInChaos.ToString("0.##");
            if (_prices.TryGetValue("exaltedInChaos", out var e)) e.Text = r.ExaltedInChaos.ToString("0.####");
            _priceSource.Text = $"材料價：自動查於 {r.FetchedAt:HH:mm}，chaos 等值。{MaterialPrices.PriceSourceNote}";
            if (_ready) { RefreshProgressUI(); ShowPlan(); }
            SetStatus($"材料價已自動填入（{r.ChaosByMaterial.Count} 種，含 Forgemarks/Bone 各階，{r.FetchedAt:HH:mm} 查）。");
        }
        finally { btn.Enabled = true; btn.Text = old; }
    }

    // ---------- 計劃流程圖：遊戲圖示卡 + 箭嘴 ----------
    private readonly Dictionary<string, Image?> _iconCache = new();

    /// <summary>v1.13 (0009 U1): 釋放舊流程圖控件（先解除共享圖示引用避免誤 dispose 快取圖）。</summary>
    private void ClearPlanFlowControls()
    {
        static void DetachImages(Control root)
        {
            if (root is PictureBox pb) pb.Image = null;
            foreach (Control child in root.Controls) DetachImages(child);
        }
        var old = _planFlow.Controls.Cast<Control>().ToList();
        _planFlow.Controls.Clear();
        foreach (var c in old)
        {
            DetachImages(c);
            c.Dispose();
        }
    }

    /// <summary>載入嵌入嘅遊戲圖示（離線）；冇就 null，UI 用文字後備。</summary>
    private Image? LoadIcon(string materialId)
    {
        if (_iconCache.TryGetValue(materialId, out var cached)) return cached;
        Image? img = null;
        var bytes = MaterialCatalog.IconBytes(materialId);
        if (bytes is not null)
        {
            using var ms = new MemoryStream(bytes);
            img = Image.FromStream(ms);
        }
        _iconCache[materialId] = img;
        return img;
    }

    // 失敗分支顏色（配符號+文字標籤，唔只靠顏色）：對比對卡片底 #171310/浮層 #221C16
    // Danger #FFB4A8≈10.5/9.6、Warning #FFD166≈12.9/11.8、MagicBlue≈9.1/8.3、
    // UniqueOrange≈9.0/8.3、Success≈10.4/9.5、次文字≈11.5/10.5，全部 ≥4.5 ✓
    private static Color FailColor(FailKind k) => k switch
    {
        FailKind.Danger => Theme.Error,
        FailKind.Rescue => Theme.Warning,
        FailKind.Restart => Theme.MagicBlue,
        FailKind.StopLoss => Theme.UniqueOrange,
        FailKind.Accept => Theme.Success,
        _ => Theme.TextSecondary, // Retry
    };

    private void RenderPlanFlow(PlanResult plan)
    {
        _planFlow.SuspendLayout();
        ClearPlanFlowControls();
        float scale = DeviceDpi / 96f;
        int iconSize = (int)(56 * scale);
        int smallIcon = (int)(30 * scale);
        int failIcon = (int)(36 * scale);
        int cardW = (int)(252 * scale);
        // v1.9 已完成步打勾卡（同左欄記錄一致）
        if (_session is not null)
            foreach (var log in _session.Log)
            {
                var doneCard = new GoldPanel
                {
                    Width = cardW, AutoSize = true, BackColor = Theme.SuccessBg,
                    BorderColor = log.HitTarget ? Theme.Success : Theme.Warning, TopAccent = true,
                    Margin = new Padding(4), Padding = new Padding(12),
                };
                var dl = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, AutoSize = true, BackColor = Theme.SuccessBg };
                dl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                dl.Controls.Add(new Label
                {
                    Text = $"{(log.HitTarget ? "✓" : "✗")} 已完成第{log.StepNo}步：{log.Action}",
                    Font = Theme.BodyBold, ForeColor = log.HitTarget ? Theme.Success : Theme.Warning,
                    AutoSize = true, MaximumSize = new Size(cardW - (int)(24 * scale), 0), Margin = new Padding(0, 0, 0, 4),
                });
                dl.Controls.Add(new Label
                {
                    Text = log.ResultText + "\n" + log.Note, Font = Theme.Caption, ForeColor = Theme.Text,
                    AutoSize = true, MaximumSize = new Size(cardW - (int)(24 * scale), 0), Margin = new Padding(0),
                });
                doneCard.Controls.Add(dl);
                _planFlow.Controls.Add(doneCard);
                _planFlow.Controls.Add(new Label
                {
                    Text = "→", Font = Theme.ArrowFont,
                    ForeColor = Theme.Success, AutoSize = true, Margin = new Padding(2, 40, 2, 0),
                });
            }
        // v1.11 路線比較卡（下一步）：成功率/預期成本/太貴備注，首選綠框
        if (CurrentRoutes() is { } routeCmp)
        {
            foreach (var r in routeCmp.Routes.Where(r => r.SuccessPct is not null))
            {
                var rc = new GoldPanel
                {
                    Width = cardW, AutoSize = true, BackColor = Theme.Raised, TopAccent = true,
                    BorderColor = r.TooExpensive ? Theme.Error
                        : ReferenceEquals(r, routeCmp.Recommended) ? Theme.Success : Theme.Border,
                    Margin = new Padding(4), Padding = new Padding(10),
                };
                var rl = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, AutoSize = true, BackColor = Theme.Raised };
                rl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                var head = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 4) };
                foreach (var iconId in r.IconIds.Take(2))
                    if (LoadIcon(iconId) is { } rimg)
                        head.Controls.Add(new PictureBox { Image = rimg, SizeMode = PictureBoxSizeMode.Zoom,
                            Width = failIcon, Height = failIcon, Margin = new Padding(0, 0, 4, 0) });
                head.Controls.Add(new Label
                {
                    Text = (ReferenceEquals(r, routeCmp.Recommended) ? "★首選 " : "")
                        + (r.IsMaxChance ? "[最高成功率] " : "") + (r.IsBestValue ? "[最抵] " : "")
                        + (r.TooExpensive ? "[太貴，唔建議用] " : "") + r.Name,
                    Font = Theme.BodyBold, ForeColor = r.TooExpensive ? Theme.Error : Theme.Text,
                    AutoSize = true, MaximumSize = new Size(cardW - (int)(70 * scale), 0),
                });
                rl.Controls.Add(head);
                rl.Controls.Add(new Label
                {
                    Text = $"✓ 成功率 {Planner.FormatPct(r.SuccessPct!.Value)}｜預期成本 " +
                        (r.ExpectedCostChaos is { } ec ? $"約 {ec:0.#} chaos" : "未計（價未知）"),
                    Font = Theme.Caption, ForeColor = Theme.Warning, AutoSize = true,
                    MaximumSize = new Size(cardW - (int)(20 * scale), 0), Margin = new Padding(0, 0, 0, 4),
                });
                rl.Controls.Add(new Label
                {
                    Text = r.CostNote, Font = Theme.Caption,
                    ForeColor = r.TooExpensive ? Theme.Error : Theme.TextSecondary, AutoSize = true,
                    MaximumSize = new Size(cardW - (int)(20 * scale), 0), Margin = new Padding(0),
                });
                rc.Controls.Add(rl);
                _planFlow.Controls.Add(rc);
            }
        }
        // v1.12 (P1-B): ilvl>64 策略警告卡（重鑄／骨檔次跳升＋鎖 64 失去嘅高 Tier）
        if (_session is not null)
        {
            var focusFams = _session.RemainingTargets.Select(t => t.Mod.Family).Where(f => f.Length > 0).ToList();
            if (AffixDb.Ilvl64StrategyWarning(_session.ClassKey, _session.ItemLevel, Prices(), focusFams) is { } ilvlCardText)
            {
                bool isWarn = _session.ItemLevel is > 64;
                var warnCard = new GoldPanel
                {
                    Width = cardW, AutoSize = true,
                    BackColor = isWarn ? Theme.ErrorBg : Theme.SuccessBg,
                    BorderColor = isWarn ? Theme.Warning : Theme.Success, TopAccent = true,
                    Margin = new Padding(4), Padding = new Padding(10),
                };
                warnCard.Controls.Add(new Label
                {
                    Text = ilvlCardText, Font = Theme.Caption,
                    ForeColor = isWarn ? Theme.Warning : Theme.Success,
                    AutoSize = true, MaximumSize = new Size(cardW - (int)(20 * scale), 0),
                });
                _planFlow.Controls.Add(warnCard);
            }
        }
        var currentStep = plan.Steps.FirstOrDefault(st => !st.Optional);
        int n = 1;
        double remainingFromHere = plan.TotalExpectedChaos;
        foreach (var step in plan.Steps)
        {
            // 成功箭嘴：✓ + 箭嘴 + 文字，唔只靠顏色
            if (n > 1)
                _planFlow.Controls.Add(new Label
                {
                    Text = "✓\n→\n成功", Font = Theme.BranchArrowFont,
                    ForeColor = Theme.Success, AutoSize = true, TextAlign = ContentAlignment.MiddleCenter,
                    Margin = new Padding(2, 56, 2, 0),
                });

            // 每步一欄：停手檢查（v1.12 P1-E）→ 主卡 → 向下分叉（✗ 失敗）→ 失敗分支卡（圖像化，v1.8）
            var unit = new TableLayoutPanel
            {
                ColumnCount = 1, AutoSize = true, Margin = new Padding(4),
                BackColor = Theme.Card,
            };
            unit.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, cardW));

            StepCheckpoint? cp = null;
            if (!step.Optional)
            {
                cp = Planner.EvaluateStepCheckpoint(step.ExpectedCostChaos, remainingFromHere, _cheapestFinished, _cheapestFinishedAt);
                remainingFromHere = Math.Max(0, remainingFromHere - step.ExpectedCostChaos);
                var cpBar = new GoldPanel
                {
                    Width = cardW, AutoSize = true,
                    BackColor = cp.ShouldStop ? Theme.ErrorBg : (cp.HasFinishedPrice ? Theme.SuccessBg : Theme.Raised),
                    BorderColor = cp.ShouldStop ? Theme.Error : (cp.HasFinishedPrice ? Theme.Success : Theme.Border),
                    Margin = new Padding(0, 0, 0, 4), Padding = new Padding(8, 6, 8, 6),
                };
                cpBar.Controls.Add(new Label
                {
                    Text = cp.Summary, Font = Theme.Caption,
                    ForeColor = cp.ShouldStop ? Theme.Error : (cp.HasFinishedPrice ? Theme.Success : Theme.TextSecondary),
                    AutoSize = true, MaximumSize = new Size(cardW - (int)(16 * scale), 0),
                });
                unit.Controls.Add(cpBar);
            }

            var card = new GoldPanel
            {
                Width = cardW, Height = (int)(228 * scale),
                BackColor = Theme.Raised, Margin = new Padding(0),
                Padding = new Padding(10), TopAccent = !step.Optional,
                BorderColor = cp is { ShouldStop: true } ? Theme.Error
                    : ReferenceEquals(step, currentStep) ? Theme.Success
                    : step.Optional ? Theme.Border : Theme.Accent,
            };
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, BackColor = Theme.Raised };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, iconSize + 4));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, smallIcon + 18));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            // 主材料：真遊戲圖示 + 名稱；圖示缺失就文字後備
            var headRow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0) };
            if (LoadIcon(step.MaterialId) is { } mainImg)
                headRow.Controls.Add(new PictureBox
                {
                    Image = mainImg, SizeMode = PictureBoxSizeMode.Zoom,
                    Width = iconSize, Height = iconSize, Margin = new Padding(0, 0, 8, 0),
                });
            headRow.Controls.Add(new Label
            {
                Text = $"{n}. {(step.Optional ? "（可選）" : "")}{MaterialCatalog.Label(step.MaterialId)}",
                Font = Theme.BodyBold, ForeColor = Theme.RareYellow, AutoSize = true,
                Margin = new Padding(0, 14, 0, 0), MaximumSize = new Size((int)(160 * scale), 0),
            });
            layout.Controls.Add(headRow, 0, 0);

            // 相關材料小圖示列（各階/配搭 Omen/Bone），hover 睇名
            var relRow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = true, Margin = new Padding(0, 2, 0, 2) };
            var info = MaterialCatalog.Find(step.MaterialId);
            if (info is not null && info.Related.Length > 0)
            {
                relRow.Controls.Add(new Label
                {
                    Text = "相關：", Font = Theme.Caption, ForeColor = Theme.TextSecondary,
                    AutoSize = true, Margin = new Padding(0, 6, 2, 0),
                });
                foreach (var rel in info.Related.Take(6))
                {
                    if (LoadIcon(rel) is { } relImg)
                    {
                        var pb = new PictureBox
                        {
                            Image = relImg, SizeMode = PictureBoxSizeMode.Zoom,
                            Width = smallIcon, Height = smallIcon, Margin = new Padding(1),
                        };
                        _tip.SetToolTip(pb, MaterialCatalog.Label(rel));
                        relRow.Controls.Add(pb);
                    }
                    else
                        relRow.Controls.Add(new Label
                        {
                            Text = MaterialCatalog.Label(rel), Font = Theme.Caption,
                            ForeColor = Theme.TextSecondary, AutoSize = true,
                        });
                }
            }
            layout.Controls.Add(relRow, 0, 1);

            layout.Controls.Add(new Label
            {
                Text = (ReferenceEquals(step, currentStep) ? "▶ 而家做呢步：" : "") + step.Title,
                Font = Theme.Caption, ForeColor = ReferenceEquals(step, currentStep) ? Theme.Success : Theme.Text,
                Dock = DockStyle.Fill,
                AutoEllipsis = true,
            }, 0, 2);
            string meta = (step.ProbPct is null ? "" : $"✓ 單次成功 {Planner.FormatPct(step.ProbPct.Value)}｜") +
                (step.ExpectedAttempts > 1.05 ? $"平均 {step.ExpectedAttempts:0.#} 次｜" : "") +
                (step.CumulativeSuccessPct is { } cum ? $"累計聯合 {Planner.FormatPct(cum)}｜" : "") +
                (step.ExpectedCostChaos > 0 ? $"約 {step.ExpectedCostChaos:0.#} chaos" : "");
            layout.Controls.Add(new Label
            {
                Text = meta, Font = Theme.Caption, ForeColor = Theme.Warning, Dock = DockStyle.Fill,
            }, 0, 3);
            layout.Controls.Add(new Label
            {
                Text = step.ProbShort, Font = Theme.Caption, ForeColor = Theme.TextSecondary,
                Dock = DockStyle.Fill, AutoEllipsis = true,
            }, 0, 4);
            layout.Controls.Add(new Label
            {
                Text = step.FailOptions.Count > 0 ? "✗ 出唔到點做：睇下面失敗分支卡 ↓" : "→ 出唔到：" + step.FailBranch,
                Font = Theme.Caption, ForeColor = Theme.Error, Dock = DockStyle.Fill,
                AutoEllipsis = true,
            }, 0, 5);
            card.Controls.Add(layout);
            unit.Controls.Add(card);

            if (step.FailOptions.Count > 0)
            {
                // 分叉箭嘴：✗ + 失敗機率 + 向下箭嘴
                unit.Controls.Add(new Label
                {
                    Text = step.FailProbPct is { } fp ? $"✗ 失敗 {Planner.FormatPct(fp)}\n↓" : "✗ 出唔到想要\n↓",
                    Font = Theme.BranchArrowFont,
                    ForeColor = Theme.Error, AutoSize = true,
                    TextAlign = ContentAlignment.MiddleCenter,
                    Margin = new Padding(0, 4, 0, 4), Dock = DockStyle.Fill,
                });
                foreach (var fo in step.FailOptions)
                    unit.Controls.Add(FailCard(fo, cardW, failIcon, scale));
            }
            _planFlow.Controls.Add(unit);
            n++;
        }
        if (plan.OverallSuccessPct is { } overall)
        {
            _planFlow.Controls.Add(new Label
            {
                Text = "✓\n→\n完成", Font = Theme.BranchArrowFont,
                ForeColor = Theme.Success, AutoSize = true, TextAlign = ContentAlignment.MiddleCenter,
                Margin = new Padding(2, 56, 2, 0),
            });
            var endCard = new GoldPanel
            {
                Width = cardW, AutoSize = true, BackColor = Theme.SuccessBg,
                BorderColor = Theme.Success, TopAccent = true,
                Margin = new Padding(4), Padding = new Padding(12),
            };
            var endLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, AutoSize = true, BackColor = Theme.SuccessBg };
            endLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            endLayout.Controls.Add(new Label
            {
                Text = "✓ 成個計劃一次過成功率", Font = Theme.BodyBold, ForeColor = Theme.Success,
                AutoSize = true, Margin = new Padding(0, 0, 0, 4),
            });
            endLayout.Controls.Add(new Label
            {
                Text = Planner.FormatPct(overall), Font = Theme.HeroPctFont,
                ForeColor = Theme.Text, AutoSize = true, Margin = new Padding(0, 0, 0, 4),
            });
            endLayout.Controls.Add(new Label
            {
                Text = plan.OverallSuccessNote, Font = Theme.Caption, ForeColor = Theme.TextSecondary,
                AutoSize = true, MaximumSize = new Size(cardW - (int)(24 * scale), 0), Margin = new Padding(0),
            });
            endCard.Controls.Add(endLayout);
            _planFlow.Controls.Add(endCard);
        }
        _planFlow.Visible = plan.Steps.Count > 0;
        _planFlow.ResumeLayout();
    }

    /// <summary>一張失敗分支卡：符號+種類標籤+材料圖示（或字牌）+做法+成本。危險分支紅框 ✗。</summary>
    private Control FailCard(FailOption fo, int cardW, int failIcon, float scale)
    {
        var color = FailColor(fo.Kind);
        var card = new GoldPanel
        {
            Width = cardW, AutoSize = true,
            BackColor = fo.Kind == FailKind.Danger ? Theme.ErrorBg : Theme.Card,
            BorderColor = color, Margin = new Padding(0, 0, 0, 8),
            Padding = new Padding(10),
        };
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, AutoSize = true,
            BackColor = card.BackColor,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        // 圖示列：材料真圖示（hover 睇名）；冇材料就字牌（賣/停）
        var iconRow = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, 4) };
        foreach (var mid in fo.MaterialIds)
        {
            if (LoadIcon(mid) is { } img)
            {
                var pb = new PictureBox
                {
                    Image = img, SizeMode = PictureBoxSizeMode.Zoom,
                    Width = failIcon, Height = failIcon, Margin = new Padding(0, 0, 4, 0),
                };
                _tip.SetToolTip(pb, MaterialCatalog.Label(mid));
                iconRow.Controls.Add(pb);
            }
            else
                iconRow.Controls.Add(new Label
                {
                    Text = MaterialCatalog.Label(mid), Font = Theme.Caption,
                    ForeColor = Theme.TextSecondary, AutoSize = true,
                });
        }
        if (fo.MaterialIds.Length == 0 && fo.Glyph.Length > 0)
            iconRow.Controls.Add(new Label
            {
                Text = fo.Glyph, Font = Theme.GlyphFont,
                ForeColor = color, AutoSize = true,
                BorderStyle = BorderStyle.FixedSingle, Padding = new Padding(8, 2, 8, 2),
                Margin = new Padding(0, 0, 4, 0),
            });
        layout.Controls.Add(iconRow);

        layout.Controls.Add(new Label
        {
            Text = $"{fo.Symbol} {fo.KindLabel}：{fo.Title}",
            Font = Theme.BodyBold, ForeColor = color, AutoSize = true,
            MaximumSize = new Size(cardW - (int)(24 * scale), 0),
            Margin = new Padding(0, 0, 0, 4),
        });
        layout.Controls.Add(new Label
        {
            Text = fo.Detail, Font = Theme.Caption, ForeColor = Theme.TextSecondary,
            AutoSize = true, MaximumSize = new Size(cardW - (int)(24 * scale), 0),
            Margin = new Padding(0, 0, 0, 4),
        });
        layout.Controls.Add(new Label
        {
            Text = fo.CostChaos is { } c ? $"成本：約 {c:0.###} chaos／次" : "成本：未計（查唔到價／唔適用）",
            Font = Theme.Caption, ForeColor = Theme.Warning, AutoSize = true,
            Margin = new Padding(0),
        });
        card.Controls.Add(layout);
        return card;
    }

    private async void OnUpdateClick(object? sender, EventArgs e)
    {
        if (_stagedBat != null) { UpdateService.ApplyAndRestart(_stagedBat); return; }
        _updateBtn.Enabled = false;
        try
        {
            _pendingUpdate ??= await UpdateService.CheckAsync();
            if (_pendingUpdate == null) { _status.Text = $"已係最新版本 v{UpdateLogic.CurrentVersion}（或者暫時連唔到 GitHub）。"; return; }
            _stagedBat = await UpdateService.DownloadAndStageAsync(_pendingUpdate, msg => _status.Text = msg);
            if (_stagedBat != null) _updateBtn.Text = "下載完成，撳此重啟更新";
        }
        finally { _updateBtn.Enabled = true; }
    }
}
