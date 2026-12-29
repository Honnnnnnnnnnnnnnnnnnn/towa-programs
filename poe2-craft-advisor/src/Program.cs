namespace PoE2CraftAdvisor;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // program_ui_design 硬規則：PerMonitorV2 必須喺建立任何控件/字體之前設定
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}

/// <summary>
/// 語意顏色 token（深色主題）。所有文字/背景配對已逐對計 WCAG 對比：
/// 主文字 #F2F3F7 對背景/卡片/浮層 = 16.3 / 14.5 / 12.9 : 1（≥4.5 ✓）
/// 次文字 #C3C9D6 對背景/卡片/浮層 = 10.9 / 9.7 / 8.6 : 1（≥4.5 ✓）
/// 主掣字 #1A1405 對 accent #FFC107 = 11.2 : 1；accent 對卡片 = 9.9 : 1
/// 警告 #FFD166 對卡片 = 11.1 : 1；錯誤字 #FFB4A8 對錯誤底 #3A1F24 = 8.8 : 1
/// 成功 #7BD88F 對卡片 = 9.2 : 1；邊框 #6B7488 對背景/卡片 = 3.9 / 3.4 : 1（非文字 ≥3 ✓）
/// </summary>
internal static class Theme
{
    public static readonly Color Bg = Color.FromArgb(0x14, 0x16, 0x1D);
    public static readonly Color Card = Color.FromArgb(0x1E, 0x21, 0x2B);
    public static readonly Color Raised = Color.FromArgb(0x26, 0x2A, 0x36);
    public static readonly Color Text = Color.FromArgb(0xF2, 0xF3, 0xF7);
    public static readonly Color TextSecondary = Color.FromArgb(0xC3, 0xC9, 0xD6);
    public static readonly Color Border = Color.FromArgb(0x6B, 0x74, 0x88);
    public static readonly Color Accent = Color.FromArgb(0xFF, 0xC1, 0x07);
    public static readonly Color AccentHover = Color.FromArgb(0xFF, 0xD5, 0x4F);
    public static readonly Color OnAccent = Color.FromArgb(0x1A, 0x14, 0x05);
    public static readonly Color Success = Color.FromArgb(0x7B, 0xD8, 0x8F);
    public static readonly Color Warning = Color.FromArgb(0xFF, 0xD1, 0x66);
    public static readonly Color Error = Color.FromArgb(0xFF, 0xB4, 0xA8);
    public static readonly Color ErrorBg = Color.FromArgb(0x3A, 0x1F, 0x24);
    public static readonly Color SuccessBg = Color.FromArgb(0x1D, 0x33, 0x26);

    // 字體尺度（pt，約等於 12/14/16/20px @96dpi）：Caption 9.5 / Body 11 / Subtitle 12.5 / Title 16
    public const string FontName = "Microsoft JhengHei UI"; // 繁中 fallback（Segoe UI 無繁中字形）
    public static Font Title => new(FontName, 16f, FontStyle.Bold);
    public static Font Subtitle => new(FontName, 12.5f, FontStyle.Bold);
    public static Font Body => new(FontName, 11f);
    public static Font BodyBold => new(FontName, 11f, FontStyle.Bold);
    public static Font Caption => new(FontName, 9.5f);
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
    private readonly Button _updateBtn = new();
    private UpdateManifest? _pendingUpdate;
    private string? _stagedBat;

    private static NumericUpDown Num(int min, int max) => new() { Minimum = min, Maximum = max };

    public MainForm()
    {
        Text = "PoE2 做裝顧問 v1.2";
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

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill, SplitterDistance = 620, SplitterWidth = 8,
            BackColor = Theme.Bg, Panel1MinSize = 480, Panel2MinSize = 420,
        };
        root.Controls.Add(split, 0, 1);
        BuildLeft(split.Panel1);
        BuildRight(split.Panel2);

        _status.Dock = DockStyle.Fill;
        _status.BackColor = Theme.Card;
        _status.ForeColor = Theme.TextSecondary;
        _status.Font = Theme.Caption;
        _status.TextAlign = ContentAlignment.MiddleLeft;
        _status.Padding = new Padding(16, 0, 16, 0);
        root.Controls.Add(_status, 0, 2);

        ShowWelcome();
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

    private Control BuildHeader()
    {
        var header = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Card, Padding = new Padding(24, 8, 24, 8) };
        var title = new Label
        {
            Text = "PoE2 做裝顧問", Font = Theme.Title, ForeColor = Theme.Text,
            AutoSize = true, Dock = DockStyle.Left,
        };
        var sub = new Label
        {
            Text = "v1.2｜一步一步計劃 · 失敗分支 · 成品比價（instant buyout）",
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
        b.MouseEnter += (_, _) => { if (b.Enabled) b.BackColor = primary ? Theme.AccentHover : Color.FromArgb(0x30, 0x35, 0x45); };
        b.MouseLeave += (_, _) => b.BackColor = primary ? Theme.Accent : Theme.Raised;
        b.GotFocus += (_, _) => b.FlatAppearance.BorderColor = Theme.Accent;
        b.LostFocus += (_, _) => b.FlatAppearance.BorderColor = primary ? Theme.Accent : Theme.Border;
        return b;
    }

    /// <summary>一張分區卡：標題 + 說明 + 內容（TableLayout 單欄）。</summary>
    private static (Panel card, TableLayoutPanel body) Card(string title, string? hint = null)
    {
        var card = new Panel
        {
            Dock = DockStyle.Top, AutoSize = true, BackColor = Theme.Card,
            Padding = new Padding(16), Margin = new Padding(0, 0, 0, 16),
        };
        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, AutoSize = true, BackColor = Theme.Card,
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.Controls.Add(new Label
        {
            Text = title, Font = Theme.Subtitle, ForeColor = Theme.Text,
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

        // ③ 目標詞綴
        var (card3, body3) = Card("③ 揀目標詞綴", "機率 % 係估計值，可以改；官方冇公開真實權重，唔好當準確概率。件裝已有嘅目標會自動跳過。");
        StyleTargetsGrid();
        body3.Controls.Add(_targets);
        stack.Controls.Add(card3);

        // ④ 貨幣價格
        var (card4, body4) = Card("④ 貨幣價格（chaos 等值）", "自己查完市價填；唔填就計唔到成本，程式唔會亂作匯率。");
        var prow = Row();
        PriceBox("exalted", "崇高石", prow); PriceBox("omenSin", "Sinistral Omen", prow);
        PriceBox("omenDex", "Dextral Omen", prow); PriceBox("annul", "無效石", prow);
        PriceBox("whittling", "Whittling Omen", prow); PriceBox("regal", "富豪石", prow);
        PriceBox("trans", "蛻變石", prow); PriceBox("aug", "增幅石", prow);
        PriceBox("divine", "神聖石", prow); PriceBox("essence", "Essence", prow);
        PriceBox("divineInChaos", "1 Divine = ? chaos", prow);
        PriceBox("exaltedInChaos", "1 Exalted = ? chaos", prow);
        body4.Controls.Add(prow);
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
        row3.Controls.Add(planBtn);
        row3.Controls.Add(simBtn);
        row3.Controls.Add(tradeBtn);
        body5.Controls.Add(row3);
        body5.Controls.Add(Lbl("成品只查 instant buyout；預期成本貴過成品會出紅色警告叫你直接買。", secondary: true));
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
            BackColor = Theme.Raised, ForeColor = Theme.Text, Font = Theme.BodyBold,
            Alignment = DataGridViewContentAlignment.MiddleLeft,
        };
        _targets.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Theme.Card, ForeColor = Theme.Text,
            SelectionBackColor = Color.FromArgb(0x3A, 0x3F, 0x52),
            SelectionForeColor = Theme.Text,
        };
        _targets.AlternatingRowsDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Theme.Raised, ForeColor = Theme.Text,
            SelectionBackColor = Color.FromArgb(0x3A, 0x3F, 0x52),
            SelectionForeColor = Theme.Text,
        };
        _targets.GridColor = Theme.Border;
        _targets.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "要", Width = 48 });
        _targets.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "詞綴", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, ReadOnly = true });
        _targets.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "邊", Width = 72, ReadOnly = true });
        _targets.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "估計機率 %", Width = 112 });
        foreach (var t in Catalog.Targets)
            _targets.Rows.Add(false, t.Name, t.Side == "Prefix" ? "前綴" : "後綴", t.DefaultProbPct.ToString("0.#"));
    }

    private void PriceBox(string key, string label, FlowLayoutPanel parent)
    {
        var cell = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, AutoSize = true,
            Margin = new Padding(0, 0, 16, 8), WrapContents = false,
        };
        var l = Lbl(label, secondary: true);
        l.Margin = new Padding(0, 0, 0, 4);
        var tb = new TextBox { Width = 112, Height = 36 };
        StyleInput(tb);
        tb.Margin = new Padding(0);
        _prices[key] = tb;
        cell.Controls.Add(l);
        cell.Controls.Add(tb);
        parent.Controls.Add(cell);
    }

    private void BuildRight(Panel panel)
    {
        var wrap = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3,
            BackColor = Theme.Bg, Padding = new Padding(8, 16, 16, 16),
        };
        wrap.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        wrap.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        wrap.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.Controls.Add(wrap);

        wrap.Controls.Add(new Label
        {
            Text = "解析結果／計劃／比價", Font = Theme.Subtitle, ForeColor = Theme.Text,
            AutoSize = true, Margin = new Padding(0, 0, 0, 8),
        }, 0, 0);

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
        wrap.Controls.Add(_output, 0, 2);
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
            "3. 填貨幣價格（chaos 等值）\n" +
            "4. 撳「產生一步一步計劃」\n\n" +
            "計劃會一步一步講：下一步用咩、估計機率、預期成本、出唔到點救。\n" +
            "「查成品價並對比」會查官方交易 instant buyout 成品，預期成本貴過成品會出紅色警告叫你直接買。\n\n" +
            "限制（老實講）：\n" +
            "• 機率係估計值，唔係官方權重（官方冇公開完整權重），可以自己改。\n" +
            "• 詞綴池覆蓋常見目標詞，唔係全底材全詞綴數據庫。\n" +
            "• 貨幣價格要自己填 chaos 等值，程式唔作匯率。\n" +
            "• 成品搜尋用底材名 + 已知詞綴 ID 篩選，部分詞綴未有 ID 會漏篩，結果僅供參考。";
    }

    private void ParseItem()
    {
        if (_paste.Text.Trim().Length == 0)
        {
            SetStatus("未貼裝備文字：貼入①再撳解析，或者用剪貼簿貼上。", warn: true);
            return;
        }
        _item = ItemParser.Parse(_paste.Text);
        var (maxP, maxS) = _item.SlotCaps();
        if (_rarity.Items.Contains(_item.Rarity)) _rarity.SelectedItem = _item.Rarity;
        if (_item.HasSideInfo)
        {
            _openP.Value = Math.Clamp(maxP - _item.PrefixCount, 0, 3);
            _openS.Value = Math.Clamp(maxS - _item.SuffixCount, 0, 3);
        }
        _totalMods.Value = Math.Clamp(_item.Mods.Count(m => m.Kind is "Prefix" or "Suffix" or "Explicit" or "Desecrated"), 0, 6);
        if (_item.Base.Length > 0) _baseType.Text = _item.Base;

        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"解析結果：{_item.Name}（{_item.Base}）");
        sb.AppendLine($"稀有度 {_item.Rarity}｜ilvl {_item.ItemLevel?.ToString() ?? "?"}｜類別 {_item.ItemClass}");
        if (_item.HasSideInfo)
            sb.AppendLine($"前綴 {_item.PrefixCount}/{maxP}（空 {maxP - _item.PrefixCount}）｜後綴 {_item.SuffixCount}/{maxS}（空 {maxS - _item.SuffixCount}）");
        else
            sb.AppendLine("⚠ 文字入面冇前綴/後綴標記（要用 Ctrl+Alt+C 進階複製先有）。請喺左邊手動填空前綴/空後綴。");
        if (_item.Corrupted) sb.AppendLine("⚠ 已汙染，唔可以再改詞綴。");
        sb.AppendLine();
        foreach (var m in _item.Mods)
            sb.AppendLine($"[{m.Kind}{(m.Tier is null ? "" : $" T{m.Tier}")}] {m.Text}");
        sb.AppendLine("\n下一步：揀目標詞綴，填貨幣價格，撳「產生一步一步計劃」。");
        _output.Text = sb.ToString();
        if (_item.Corrupted) ShowBanner("⚠ 件裝已汙染，唔可以再改詞綴。", isError: true);
        else HideBanner();
        SetStatus($"已解析 {_item.Name}：前綴空 {Math.Max(0, maxP - _item.PrefixCount)}、後綴空 {Math.Max(0, maxS - _item.SuffixCount)}。");
    }

    private List<(TargetMod, double)> SelectedTargets()
    {
        var list = new List<(TargetMod, double)>();
        for (int i = 0; i < _targets.Rows.Count; i++)
        {
            var row = _targets.Rows[i];
            if (row.Cells[0].Value is true)
            {
                double prob = double.TryParse(row.Cells[3].Value?.ToString(), out var v) ? v : Catalog.Targets[i].DefaultProbPct;
                var mod = Catalog.Targets[i];
                if (_item is not null && Catalog.ItemHas(_item, mod)) continue; // already has it
                list.Add((mod, prob));
            }
        }
        return list;
    }

    private CurrencyPrices Prices()
    {
        double Get(string k) => _prices.TryGetValue(k, out var tb) && double.TryParse(tb.Text, out var v) ? v : 0;
        return new CurrencyPrices
        {
            Transmutation = Get("trans"), Augmentation = Get("aug"), Regal = Get("regal"),
            Exalted = Get("exalted"), Annulment = Get("annul"), Divine = Get("divine"),
            OmenSinistral = Get("omenSin"), OmenDextral = Get("omenDex"),
            OmenWhittling = Get("whittling"), Essence = Get("essence"),
            DivineInChaos = Get("divineInChaos"), ExaltedInChaos = Get("exaltedInChaos"),
        };
    }

    private CraftState State() => new()
    {
        Rarity = _rarity.SelectedItem?.ToString() ?? "Rare",
        OpenPrefix = (int)_openP.Value,
        OpenSuffix = (int)_openS.Value,
        TotalMods = (int)_totalMods.Value,
        Corrupted = _item?.Corrupted ?? false,
    };

    private PlanResult CurrentPlan() => Planner.Build(State(), SelectedTargets(), Prices());

    private void ShowPlan()
    {
        HideBanner();
        var plan = CurrentPlan();
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("=== 一步一步做裝計劃 ===\n");
        foreach (var w in plan.Warnings) sb.AppendLine("⚠ " + w + "\n");
        int n = 1;
        foreach (var step in plan.Steps)
        {
            sb.AppendLine($"{n++}. {step.Title}");
            sb.AppendLine("   " + step.Detail);
            if (step.ExpectedCostChaos > 0) sb.AppendLine($"   預期成本：約 {step.ExpectedCostChaos:0.#} chaos 等值");
            sb.AppendLine("   出唔到點救：" + step.FailBranch + "\n");
        }
        sb.AppendLine($"總預期成本：約 {plan.TotalExpectedChaos:0.#} chaos 等值（期望值，運氣差可以貴好多）");
        sb.AppendLine("撳「查成品價並對比」對比市場成品，貴過成品就唔好做。");
        _output.Text = sb.ToString();
        SetStatus($"計劃已產生：{plan.Steps.Count} 步，總預期成本約 {plan.TotalExpectedChaos:0.#} chaos 等值。");
    }

    private void ShowSimulation()
    {
        HideBanner();
        var targets = SelectedTargets();
        if (targets.Count == 0)
        {
            SetStatus("未揀目標詞綴（或者件裝已經有齊）：喺③勾選目標先。", warn: true);
            return;
        }
        var (median, p90, mean) = Planner.SimulateCost(targets, Prices());
        _output.Text =
            "=== 成本模擬（20,000 次，按你填嘅估計機率同貨幣價）===\n\n" +
            $"中位數成本：約 {median:0.#} chaos\n" +
            $"平均成本：約 {mean:0.#} chaos\n" +
            $"90% 情況唔超過：約 {p90:0.#} chaos（即係 10% 機會貴過呢個數）\n\n" +
            "提醒：機率係估計值，模擬結果只供參考；貨幣價未填會顯示 0。";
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
            var statIds = targets.Select(t => t.Item1.TradeStatId).Where(s => s.Length > 0).ToList();
            if (_item is not null)
                foreach (var t in Catalog.Targets)
                    if (t.TradeStatId.Length > 0 && Catalog.ItemHas(_item, t) && !statIds.Contains(t.TradeStatId))
                        statIds.Add(t.TradeStatId);

            var result = await TradeChecker.SearchFinishedAsync(_league.Text.Trim(), _baseType.Text.Trim(), statIds);
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("=== 成品比價（instant buyout only）===\n");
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
            sb.AppendLine($"你嘅預期做裝成本：約 {plan.TotalExpectedChaos:0.#} chaos 等值");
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
                ShowBanner("✓ 做裝預期成本低過成品最平價，可以考慮自己做。", isError: false);
            }
            SetStatus(result.Error.Length > 0 ? "查價未完成，詳情睇右邊結果。" : $"查價完成：共 {result.Total} 件成品。", warn: result.Error.Length > 0);
        }
        finally
        {
            tradeBtn.Enabled = true;
            tradeBtn.Text = oldText;
        }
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
