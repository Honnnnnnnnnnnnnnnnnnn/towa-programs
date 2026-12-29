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
    private UpdateManifest? _pendingUpdate;
    private string? _stagedBat;

    private static NumericUpDown Num(int min, int max) => new() { Minimum = min, Maximum = max };

    public MainForm()
    {
        Text = "PoE2 做裝顧問 v1.3";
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
            Text = "v1.3｜詞綴按類型/ilvl 篩選 · 圖示流程計劃 · 材料自動查價比成品",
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
        var (card3, body3) = Card("③ 揀目標詞綴", "解析裝備後，只顯示該類型 + ilvl 可以 roll 嘅詞綴同最高可達 T 階（數據：poe2db.tw）。機率按 poe2db 權重計（冇權重數據嘅會標估計），可以改。件裝已有嘅詞會標「已有」。");
        StyleTargetsGrid();
        body3.Controls.Add(_targets);
        stack.Controls.Add(card3);

        // ④ 貨幣價格
        var (card4, body4) = Card("④ 材料價格（自動查，chaos 等值）", "撳「自動查材料價」即刻查貨幣/Omen/Essence 價填入，唔使自己輸入；查完想改就直接改格仔（手動覆寫）。");
        var prow = Row();
        PriceBox("exalted", "崇高石", prow); PriceBox("omenSin", "Sinistral Omen", prow);
        PriceBox("omenDex", "Dextral Omen", prow); PriceBox("annul", "無效石", prow);
        PriceBox("whittling", "Whittling Omen", prow); PriceBox("regal", "富豪石", prow);
        PriceBox("trans", "蛻變石", prow); PriceBox("aug", "增幅石", prow);
        PriceBox("divine", "神聖石", prow); PriceBox("essence", "Essence", prow);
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
        _targets.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "要", Width = 44 });
        _targets.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "詞綴（最高可達階數值）", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, ReadOnly = true });
        _targets.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "T階", Width = 96, ReadOnly = true });
        _targets.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "邊", Width = 56, ReadOnly = true });
        _targets.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "機率 %", Width = 88 });
        FillLegacyTargets();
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
        wrap.RowStyles.Add(new RowStyle(SizeType.Absolute, 330));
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
            "3. 撳「一鍵：自動查價＋計劃＋成品對比」（材料價自動查，唔使輸入）\n\n" +
            "計劃會一步一步講：下一步用咩、估計機率、預期成本、出唔到點救。\n" +
            "「查成品價並對比」會查官方交易 instant buyout 成品，預期成本貴過成品會出紅色警告叫你直接買。\n\n" +
            "限制（老實講）：\n" +
            "• 機率係估計值，唔係官方權重（官方冇公開完整權重），可以自己改。\n" +
            "• 詞綴數據來自 poe2db.tw（2026-12-29）：手套/頭/身/鞋/腰帶/戒指/項鍊/雙手劍/珠寶，按類型+ilvl 篩選。\n" +
            "• 材料價自動查（poe.ninja Currency Exchange 數據）；成品用官方交易 instant buyout。查唔到會講明，可手動填。\n" +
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
        sb.AppendLine("\n" + RefreshTargets(_item));
        sb.AppendLine("下一步：揀目標詞綴，撳「一鍵：自動查價＋計劃＋成品對比」。");
        _output.Text = sb.ToString();
        if (_item.Corrupted) ShowBanner("⚠ 件裝已汙染，唔可以再改詞綴。", isError: true);
        else HideBanner();
        SetStatus($"已解析 {_item.Name}：前綴空 {Math.Max(0, maxP - _item.PrefixCount)}、後綴空 {Math.Max(0, maxS - _item.SuffixCount)}。");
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
            _targets.Rows[i].Tag = new CraftTarget(
                o.DisplayText, o.Family.Side, "",
                o.ProbPct is null ? "poe2db 冇呢類權重數據，機率係估計值可改" : $"poe2db 權重機率；可達 {o.ReachableTiers} 階，最高 {o.TierLabel}");
            if (o.AlreadyOnItem)
                _targets.Rows[i].DefaultCellStyle.ForeColor = Theme.TextSecondary;
        }
        var cls = AffixDb.Classes[key];
        return $"目標清單已按 {cls.NameTw}（{key}）ilvl {item.ItemLevel} 篩選：{options.Count} 條可 roll 詞綴（數據 poe2db.tw）。";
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
        RenderPlanFlow(plan);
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

    private async Task FetchMaterialPricesAsync(Button btn)
    {
        btn.Enabled = false;
        var old = btn.Text;
        btn.Text = "處理緊…查緊材料價";
        SetStatus("自動查緊材料價（貨幣/Omen/Essence）…");
        try
        {
            var r = await MaterialPrices.FetchAsync(_league.Text.Trim());
            if (r.Error.Length > 0) { SetStatus(r.Error, warn: true); _priceSource.Text = "材料價：" + r.Error; return; }
            void Set(string key, string materialId)
            {
                if (_prices.TryGetValue(key, out var tb) && r.ChaosByMaterial.TryGetValue(materialId, out var v))
                    tb.Text = v.ToString("0.###");
            }
            Set("trans", "transmutation"); Set("aug", "augmentation"); Set("regal", "regal");
            Set("exalted", "exalted"); Set("annul", "annulment"); Set("divine", "divine");
            Set("omenSin", "omen-sinistral"); Set("omenDex", "omen-dextral");
            Set("whittling", "omen-whittling"); Set("essence", "essence");
            if (_prices.TryGetValue("divineInChaos", out var d)) d.Text = r.DivineInChaos.ToString("0.##");
            if (_prices.TryGetValue("exaltedInChaos", out var e)) e.Text = r.ExaltedInChaos.ToString("0.####");
            _priceSource.Text = $"材料價：自動查於 {r.FetchedAt:HH:mm}（poe.ninja Currency Exchange 數據，chaos 等值；格仔可手動覆寫）";
            SetStatus($"材料價已自動填入（{r.ChaosByMaterial.Count} 種，{r.FetchedAt:HH:mm} 查）。");
        }
        finally { btn.Enabled = true; btn.Text = old; }
    }

    // ---------- 計劃流程圖：材料圖示卡 + 箭嘴 ----------
    private static readonly Dictionary<string, (Color color, string glyph, string label)> MaterialIcons = new()
    {
        ["transmutation"] = (Color.FromArgb(0x7B, 0xD8, 0x8F), "蛻", "蛻變石"),
        ["augmentation"] = (Color.FromArgb(0x8F, 0xC8, 0xFF), "增", "增幅石"),
        ["regal"] = (Color.FromArgb(0xFF, 0xD1, 0x66), "富", "富豪石"),
        ["exalted"] = (Color.FromArgb(0xFF, 0xC1, 0x07), "崇", "崇高石"),
        ["chaos"] = (Color.FromArgb(0xC9, 0x8F, 0xFF), "混", "混沌石"),
        ["annulment"] = (Color.FromArgb(0xFF, 0x8F, 0x8F), "無", "無效石"),
        ["divine"] = (Color.FromArgb(0xFF, 0xE8, 0x8F), "神", "神聖石"),
        ["omen-sinistral"] = (Color.FromArgb(0xFF, 0x9E, 0x57), "左", "Sinistral Omen"),
        ["omen-dextral"] = (Color.FromArgb(0x57, 0xC8, 0xFF), "右", "Dextral Omen"),
        ["omen-whittling"] = (Color.FromArgb(0xB8, 0xFF, 0x8F), "削", "Whittling Omen"),
        ["essence"] = (Color.FromArgb(0x8F, 0xFF, 0xE0), "精", "Essence"),
        ["desecrated"] = (Color.FromArgb(0x9E, 0x8F, 0xFF), "褻", "褻瀆 Bone"),
        ["fracturing"] = (Color.FromArgb(0xFF, 0x8F, 0xD1), "裂", "破裂石"),
    };

    /// <summary>自繪材料圖示（色珠 + 字），唔用遊戲美術資產。按 DPI 縮放。</summary>
    private Bitmap DrawMaterialIcon(string materialId, int size)
    {
        var (color, glyph, _) = MaterialIcons.TryGetValue(materialId, out var m)
            ? m : (Theme.Border, "?", materialId);
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var brush = new System.Drawing.Drawing2D.LinearGradientBrush(
            new Rectangle(0, 0, size, size), ControlPaint.Light(color), ControlPaint.Dark(color), 45f);
        g.FillEllipse(brush, 2, 2, size - 4, size - 4);
        using var pen = new Pen(Theme.Border, 2);
        g.DrawEllipse(pen, 2, 2, size - 4, size - 4);
        using var font = new Font(Theme.FontName, size * 0.42f, FontStyle.Bold, GraphicsUnit.Pixel);
        var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(glyph, font, Brushes.Black, new RectangleF(0, 0, size, size), sf);
        return bmp;
    }

    private void RenderPlanFlow(PlanResult plan)
    {
        _planFlow.SuspendLayout();
        _planFlow.Controls.Clear();
        float scale = DeviceDpi / 96f;
        int iconSize = (int)(52 * scale);
        int n = 1;
        foreach (var step in plan.Steps)
        {
            if (n > 1)
                _planFlow.Controls.Add(new Label
                {
                    Text = "➜", Font = new Font(Theme.FontName, 20f, FontStyle.Bold),
                    ForeColor = Theme.Accent, AutoSize = true,
                    Margin = new Padding(2, 28, 2, 0),
                });
            var card = new Panel
            {
                Width = (int)(230 * scale), Height = (int)(150 * scale),
                BackColor = Theme.Raised, Margin = new Padding(4),
                Padding = new Padding(10),
            };
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, BackColor = Theme.Raised };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, iconSize + 4));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var pic = new PictureBox
            {
                Image = DrawMaterialIcon(step.MaterialId, iconSize),
                SizeMode = PictureBoxSizeMode.Zoom, Dock = DockStyle.Fill,
            };
            layout.Controls.Add(pic, 0, 0);
            layout.Controls.Add(new Label
            {
                Text = $"{n}. {(step.Optional ? "（可選）" : "")}{step.Title}",
                Font = Theme.Caption, ForeColor = Theme.Text, Dock = DockStyle.Fill,
            }, 0, 1);
            string meta = (step.ProbPct is null ? "" : $"機率 {step.ProbPct:0.#}%｜") +
                (step.ExpectedAttempts > 1.05 ? $"平均 {step.ExpectedAttempts:0.#} 次｜" : "") +
                (step.ExpectedCostChaos > 0 ? $"約 {step.ExpectedCostChaos:0.#} chaos" : "");
            layout.Controls.Add(new Label
            {
                Text = meta, Font = Theme.Caption, ForeColor = Theme.Warning, Dock = DockStyle.Fill,
            }, 0, 2);
            layout.Controls.Add(new Label
            {
                Text = "↳ 出唔到：" + step.FailBranch,
                Font = Theme.Caption, ForeColor = Theme.TextSecondary, Dock = DockStyle.Fill,
                AutoEllipsis = true,
            }, 0, 3);
            card.Controls.Add(layout);
            _planFlow.Controls.Add(card);
            n++;
        }
        _planFlow.Visible = plan.Steps.Count > 0;
        _planFlow.ResumeLayout();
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
