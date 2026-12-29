using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Storage.Streams;
using Windows.Devices.Enumeration;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Networking.Sockets;

namespace AirPodsPro3Windows;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Contains("--self-test", StringComparer.OrdinalIgnoreCase))
        {
            Environment.ExitCode = SelfTest.Run() ? 0 : 1;
            return;
        }

        using var mutex = new Mutex(true, "AirPodsPro3Windows.SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            MessageBox.Show("Airplus Pro3 Helper 已經運行緊，請睇 Windows 右下角系統匣。", "Airplus Pro3 Helper",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}

internal sealed record AirPodsStatus(
    ushort ModelId,
    int? LeftBattery,
    int? RightBattery,
    int? CaseBattery,
    bool LeftCharging,
    bool RightCharging,
    bool CaseCharging,
    bool LeftInEar,
    bool RightInEar,
    bool BothInCase,
    bool OneInCase,
    bool? LidOpen,
    byte StatusByte,
    byte[] RawMessage)
{
    public string ModelName => ModelId switch
    {
        0x2027 => "AirPods Pro 3",
        0x2024 => "AirPods Pro 2 (USB-C)",
        0x2014 => "AirPods Pro 2",
        0x200E => "AirPods Pro",
        0x2019 => "AirPods 4",
        0x201B => "AirPods 4 (ANC)",
        0x2013 => "AirPods 3",
        0x200F => "AirPods 2",
        0x2002 => "AirPods 1",
        _ => $"Apple audio device 0x{ModelId:X4}"
    };

    public int? LowestPodBattery => (LeftBattery, RightBattery) switch
    {
        (int l, int r) => Math.Min(l, r),
        (int l, null) => l,
        (null, int r) => r,
        _ => null
    };
}

internal static class ProximityPairingParser
{
    public const ushort AppleCompanyId = 0x004C;
    public const ushort AirPodsPro3ModelId = 0x2027;

    public static bool TryParse(byte[] manufacturerData, out AirPodsStatus? status)
    {
        status = null;
        if (manufacturerData.Length < 2) return false;

        // Apple Continuity payload is a chain of [type][length][value] records.
        for (int offset = 0; offset + 1 < manufacturerData.Length;)
        {
            byte type = manufacturerData[offset];
            int length = manufacturerData[offset + 1];
            int valueOffset = offset + 2;
            if (valueOffset + length > manufacturerData.Length) return false;

            if (type == 0x07 && length == 0x19)
            {
                // Offsets below are relative to the type byte.
                byte[] m = manufacturerData.AsSpan(offset, 27).ToArray();
                if (m[2] != 0x01) return false;

                ushort modelId = (ushort)(m[3] | (m[4] << 8));
                byte flags = m[5];
                byte podsBattery = m[6];
                byte chargingAndCase = m[7];
                byte lid = m[8];

                bool primaryIsLeft = (flags & 0x20) != 0;
                bool thisPodInCase = (flags & 0x40) != 0;

                int? primaryBattery = DecodeBattery(podsBattery & 0x0F);
                int? secondaryBattery = DecodeBattery((podsBattery >> 4) & 0x0F);
                int? leftBattery = primaryIsLeft ? primaryBattery : secondaryBattery;
                int? rightBattery = primaryIsLeft ? secondaryBattery : primaryBattery;

                bool primaryCharging = (chargingAndCase & 0x10) != 0;
                bool secondaryCharging = (chargingAndCase & 0x20) != 0;
                bool leftCharging = primaryIsLeft ? primaryCharging : secondaryCharging;
                bool rightCharging = primaryIsLeft ? secondaryCharging : primaryCharging;

                bool primaryInEar = (flags & 0x02) != 0;
                bool secondaryInEar = (flags & 0x08) != 0;
                bool xorFactor = primaryIsLeft ^ thisPodInCase;
                bool leftInEar = xorFactor ? secondaryInEar : primaryInEar;
                bool rightInEar = xorFactor ? primaryInEar : secondaryInEar;

                bool bothInCase = (flags & 0x04) != 0;
                bool oneInCase = (flags & 0x10) != 0;
                bool? lidOpen = (thisPodInCase || bothInCase) ? (lid & 0x08) == 0 : null;

                status = new AirPodsStatus(
                    modelId,
                    leftBattery,
                    rightBattery,
                    DecodeBattery(chargingAndCase & 0x0F),
                    leftCharging,
                    rightCharging,
                    (chargingAndCase & 0x40) != 0,
                    leftInEar && !leftCharging,
                    rightInEar && !rightCharging,
                    bothInCase,
                    oneInCase,
                    lidOpen,
                    flags,
                    m);
                return true;
            }

            offset = valueOffset + length;
        }

        return false;
    }

    private static int? DecodeBattery(int nibble) => nibble switch
    {
        >= 0 and <= 9 => nibble * 10,
        10 => 100,
        _ => null
    };
}

internal static class SelfTest
{
    public static bool Run()
    {
        // Synthetic complete proximity-pairing record:
        // Pro 3, primary is left, left 80%, right 70%, case 60%,
        // case charging, both pods in ear.
        byte[] sample =
        {
            0x07, 0x19, 0x01, 0x27, 0x20, 0x2A, 0x78, 0x46, 0x00, 0x00, 0x00,
            0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0
        };

        bool ok = ProximityPairingParser.TryParse(sample, out var s)
                  && s is not null
                  && s.ModelId == 0x2027
                  && s.LeftBattery == 80
                  && s.RightBattery == 70
                  && s.CaseBattery == 60
                  && s.CaseCharging
                  && s.LeftInEar
                  && s.RightInEar;

        string result = ok ? "PASS" : "FAIL";
        string path = Path.Combine(AppContext.BaseDirectory, "self-test-result.txt");
        File.WriteAllText(path, result + Environment.NewLine);
        return ok;
    }
}

internal sealed class MainForm : Form
{
    private readonly BluetoothLEAdvertisementWatcher _watcher = new();
    private readonly NotifyIcon _tray = new();
    private readonly System.Windows.Forms.Timer _uiTimer = new() { Interval = 1000 };
    private readonly Label _title = new();
    private readonly Label _connection = new();
    private readonly BatteryCard _leftCard = new("左耳");
    private readonly BatteryCard _rightCard = new("右耳");
    private readonly BatteryCard _caseCard = new("充電盒");
    private readonly Label _details = new();
    private readonly CheckBox _earMedia = new();
    private readonly CheckBox _onlyPro3 = new();
    private readonly CheckBox _autoStart = new();
    private readonly Button _copyDiagnostics = new();
    private readonly Button _hideButton = new();
    private readonly DeviceAnimationPanel _animation = new();
    private readonly ComboBox _theme = new();
    private readonly ComboBox _lowBatteryThreshold = new();
    private readonly CheckBox _lowLatency = new();
    private readonly CheckBox _autoPopup = new();
    private readonly CheckBox _autoConnect = new();
    private readonly CheckBox _showTrayBattery = new();
    private readonly CheckBox _miniWidget = new();
    private readonly Button _connectButton = new();
    private readonly Button _scanChannelsButton = new();
    private readonly Button _listenSppButton = new();
    private readonly Dictionary<ulong, string> _advertisementSummaries = new();
    private ulong _jieliAddress;
    private short _jieliRssi = short.MinValue;
    private readonly Button _disconnectButton = new();
    private readonly Label _actionStatus = new();
    private readonly System.Windows.Forms.Timer _animationTimer = new() { Interval = 33 };
    private readonly System.Windows.Forms.Timer _autoHideTimer = new() { Interval = 6500 };
    private readonly LowLatencyKeepAlive _keepAlive = new();
    private readonly MiniBatteryForm _miniForm = new();
    private ToolStripMenuItem? _trayBatteryItem;
    private ToolStripMenuItem? _trayLowLatencyItem;
    private ToolStripMenuItem? _trayEarItem;

    private AirPodsStatus? _latest;
    private DateTimeOffset? _lastSeen;
    private short _lastRssi;
    private ulong _lastAddress;
    private bool _allowExit;
    private bool? _wasAnyInEar;
    private bool? _wasLidOpen;
    private bool _firstStatus = true;
    private int? _lastLowBatteryNotified;
    private DateTime _lastAutoConnectAttempt = DateTime.MinValue;
    private int _slideStep;
    private DateTime _lastMediaAction = DateTime.MinValue;
    private string _watcherError = "";

    public MainForm()
    {
        Text = "Airplus Pro3 Helper";
        StartPosition = FormStartPosition.Manual;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        TopMost = true;
        ClientSize = new Size(560, 840);
        MinimumSize = new Size(560, 840);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);
        BackColor = Color.FromArgb(248, 248, 250);
        Font = new Font("Microsoft JhengHei UI", 10F);
        Icon = SystemIcons.Application;

        BuildUi();
        BuildTray();
        PositionBottomRight();

        _watcher.ScanningMode = BluetoothLEScanningMode.Passive;
        _watcher.Received += WatcherOnReceived;
        _watcher.Stopped += WatcherOnStopped;

        _uiTimer.Tick += (_, _) => RefreshUi();
        _uiTimer.Start();
        _animationTimer.Tick += (_, _) =>
        {
            _animation.Advance();
            if (_slideStep > 0)
            {
                _slideStep--;
                Top += 3;
                Opacity = Math.Min(1, Opacity + 0.07);
            }
        };
        _animationTimer.Start();
        _autoHideTimer.Tick += (_, _) => { if (_latest?.LidOpen == true) { _autoHideTimer.Start(); return; } _autoHideTimer.Stop(); Hide(); };
        ApplyTheme();

        Shown += (_, _) =>
        {
            StartWatcher();
            if (_lowLatency.Checked) UpdateKeepAlive();
            RefreshUi();
        };
        FormClosing += (_, e) =>
        {
            if (!_allowExit)
            {
                e.Cancel = true;
                Hide();
            }
        };
    }

    private void BuildUi()
    {
        _title.Text = "Airplus Pro3";
        _title.Font = new Font("Microsoft JhengHei UI", 20F, FontStyle.Bold);
        _title.AutoSize = true;
        _title.Location = new Point(170, 18);
        Controls.Add(_title);

        _connection.Text = "搜尋緊附近嘅 AirPods Pro 3…";
        _connection.ForeColor = Color.FromArgb(95, 99, 104);
        _connection.AutoSize = true;
        _connection.Location = new Point(170, 58);
        Controls.Add(_connection);

        _animation.Location = new Point(24, 92);
        Controls.Add(_animation);
        _leftCard.Location = new Point(24, 300);
        _rightCard.Location = new Point(200, 300);
        _caseCard.Location = new Point(376, 300);
        _leftCard.Visible=false; _rightCard.Visible=false; _caseCard.Visible=false;

        _details.Location = new Point(26, 404); _details.Visible=false;
        _details.Size = new Size(378, 58);
        _details.ForeColor = Color.FromArgb(60, 64, 67);
        _details.Text = "請先喺 Windows 藍芽設定配對耳機，再打開充電盒或者戴上耳機。";
        Controls.Add(_details);

        _earMedia.Text = "入耳偵測：除低耳機暫停，戴返播放";
        _earMedia.Location = new Point(24, 472);
        _earMedia.AutoSize = false;
        _earMedia.Size = new Size(510, 28);
        _earMedia.Checked = Settings.GetBool("EarMedia", false);
        _earMedia.CheckedChanged += (_, _) =>
        {
            Settings.SetBool("EarMedia", _earMedia.Checked);
            if (_trayEarItem is not null) _trayEarItem.Checked = _earMedia.Checked;
            _wasAnyInEar = null;
        };
        Controls.Add(_earMedia);

        _onlyPro3.Text = "只顯示 AirPods Pro 3";
        _onlyPro3.Location = new Point(24, 504);
        _onlyPro3.AutoSize = false;
        _onlyPro3.Size = new Size(260, 28);
        _onlyPro3.Checked = Settings.GetBool("OnlyPro3", true);
        _onlyPro3.CheckedChanged += (_, _) => Settings.SetBool("OnlyPro3", _onlyPro3.Checked);
        Controls.Add(_onlyPro3);

        _autoStart.Text = "開機自動啟動";
        _autoStart.Location = new Point(300, 504);
        _autoStart.AutoSize = false;
        _autoStart.Size = new Size(230, 28);
        _autoStart.Checked = AutoStart.IsEnabled();
        _autoStart.CheckedChanged += (_, _) =>
        {
            try { AutoStart.Set(_autoStart.Checked); }
            catch (Exception ex) { MessageBox.Show(ex.Message, "無法修改開機啟動", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        };
        Controls.Add(_autoStart);

        _copyDiagnostics.Text = "複製診斷資料";
        _copyDiagnostics.Location = new Point(24, 768);
        _copyDiagnostics.Size = new Size(180, 42);
        _copyDiagnostics.Click += (_, _) => CopyDiagnostics();
        Controls.Add(_copyDiagnostics);

        _hideButton.Text = "收起";
        _hideButton.Location = new Point(396, 768);
        _hideButton.Size = new Size(140, 42);
        _hideButton.Click += (_, _) => Hide();
        Controls.Add(_hideButton);

        _connectButton.Text = "快速連接";
        _connectButton.Location = new Point(24, 542);
        _connectButton.Size = new Size(150, 42);
        _connectButton.Click += async (_, _) => await SetAudioConnectionAsync(true);
        Controls.Add(_connectButton);

        _disconnectButton.Text = "中斷連接";
        _disconnectButton.Location = new Point(188, 542);
        _disconnectButton.Size = new Size(150, 42);
        _disconnectButton.Click += async (_, _) => await SetAudioConnectionAsync(false);
        Controls.Add(_disconnectButton);

        _scanChannelsButton.Text = "掃描控制通道";
        _scanChannelsButton.Location = new Point(352, 542);
        _scanChannelsButton.Size = new Size(110, 42);
        _scanChannelsButton.Click += async (_, _) => await ScanControlChannelsAsync();
        _scanChannelsButton.Visible = false;

        _listenSppButton.Text = "探測 GATT";
        _listenSppButton.Location = new Point(470, 542);
        _listenSppButton.Size = new Size(66, 42);
        _listenSppButton.Click += async (_, _) => await GattProbeAsync();
        _listenSppButton.Visible = false;

        _actionStatus.Location = new Point(24, 590);
        _actionStatus.Size = new Size(512, 24);
        _actionStatus.Text = "";
        Controls.Add(_actionStatus);

        _lowLatency.Text = "低延遲模式";
        _lowLatency.Location = new Point(24, 620);
        _lowLatency.AutoSize = false;
        _lowLatency.Size = new Size(220, 28);
        _lowLatency.Checked = Settings.GetBool("LowLatency", false);
        _lowLatency.CheckedChanged += (_, _) =>
        {
            Settings.SetBool("LowLatency", _lowLatency.Checked);
            if (_trayLowLatencyItem is not null) _trayLowLatencyItem.Checked = _lowLatency.Checked;
            UpdateKeepAlive();
        };
        Controls.Add(_lowLatency);

        _autoPopup.Text = "開盒／戴上時自動彈窗";
        _autoPopup.Location = new Point(24, 652);
        _autoPopup.AutoSize = false;
        _autoPopup.Size = new Size(260, 28);
        _autoPopup.Checked = Settings.GetBool("AutoPopup", true);
        _autoPopup.CheckedChanged += (_, _) => Settings.SetBool("AutoPopup", _autoPopup.Checked);
        Controls.Add(_autoPopup);

        _autoConnect.Text = "偵測到時自動連接";
        _autoConnect.Location = new Point(300, 652);
        _autoConnect.AutoSize = false;
        _autoConnect.Size = new Size(230, 28);
        _autoConnect.Checked = Settings.GetBool("AutoConnect", false);
        _autoConnect.CheckedChanged += (_, _) => Settings.SetBool("AutoConnect", _autoConnect.Checked);
        Controls.Add(_autoConnect);

        _showTrayBattery.Text = "系統匣顯示電量";
        _showTrayBattery.Location = new Point(24, 684);
        _showTrayBattery.AutoSize = false;
        _showTrayBattery.Size = new Size(190, 28);
        _showTrayBattery.Checked = Settings.GetBool("ShowTrayBattery", true);
        _showTrayBattery.CheckedChanged += (_, _) => { Settings.SetBool("ShowTrayBattery", _showTrayBattery.Checked); RefreshUi(); };
        Controls.Add(_showTrayBattery);

        _miniWidget.Text = "浮動電量小工具";
        _miniWidget.Location = new Point(220, 684);
        _miniWidget.AutoSize = false;
        _miniWidget.Size = new Size(170, 28);
        _miniWidget.Checked = Settings.GetBool("MiniWidget", false);
        _miniWidget.CheckedChanged += (_, _) =>
        {
            Settings.SetBool("MiniWidget", _miniWidget.Checked);
            if (_miniWidget.Checked) _miniForm.Show(); else _miniForm.Hide();
        };
        Controls.Add(_miniWidget);
        if (_miniWidget.Checked) _miniForm.Show();

        var themeLabel = new Label { Text = "主題", Location = new Point(400, 620), AutoSize = true };
        Controls.Add(themeLabel);
        _theme.DropDownStyle = ComboBoxStyle.DropDownList;
        _theme.Items.AddRange(new object[] { "跟隨系統", "淺色", "深色" });
        _theme.SelectedIndex = Math.Clamp(Settings.GetInt("Theme", 0), 0, 2);
        _theme.Location = new Point(400, 646);
        _theme.Size = new Size(136, 34);
        _theme.SelectedIndexChanged += (_, _) => { Settings.SetInt("Theme", _theme.SelectedIndex); ApplyTheme(); };
        Controls.Add(_theme);

        var lowLabel = new Label { Text = "低電量提示", Location = new Point(400, 688), AutoSize = true };
        Controls.Add(lowLabel);
        _lowBatteryThreshold.DropDownStyle = ComboBoxStyle.DropDownList;
        _lowBatteryThreshold.Items.AddRange(new object[] { "關閉", "10%", "20%", "30%" });
        _lowBatteryThreshold.SelectedIndex = Math.Clamp(Settings.GetInt("LowBatteryThreshold", 2), 0, 3);
        _lowBatteryThreshold.Location = new Point(400, 714);
        _lowBatteryThreshold.Size = new Size(136, 34);
        _lowBatteryThreshold.SelectedIndexChanged += (_, _) => Settings.SetInt("LowBatteryThreshold", _lowBatteryThreshold.SelectedIndex);
        Controls.Add(_lowBatteryThreshold);
    }

    private void BuildTray()
    {
        var menu = new ContextMenuStrip();
        _trayBatteryItem = new ToolStripMenuItem("電量：搜尋緊") { Enabled = false };
        menu.Items.Add(_trayBatteryItem);
        menu.Items.Add("顯示電量", null, (_, _) => ShowPopup());
        menu.Items.Add("快速連接", null, async (_, _) => await SetAudioConnectionAsync(true));
        menu.Items.Add("中斷連接", null, async (_, _) => await SetAudioConnectionAsync(false));
        _trayLowLatencyItem = new ToolStripMenuItem("低延遲模式") { CheckOnClick = true, Checked = _lowLatency.Checked };
        _trayLowLatencyItem.CheckedChanged += (_, _) => _lowLatency.Checked = _trayLowLatencyItem.Checked;
        menu.Items.Add(_trayLowLatencyItem);
        _trayEarItem = new ToolStripMenuItem("入耳偵測媒體控制") { CheckOnClick = true, Checked = _earMedia.Checked };
        _trayEarItem.CheckedChanged += (_, _) => _earMedia.Checked = _trayEarItem.Checked;
        menu.Items.Add(_trayEarItem);
        menu.Items.Add("重新搜尋", null, (_, _) => RestartWatcher());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("結束", null, (_, _) =>
        {
            _allowExit = true;
            _watcher.Stop();
            _tray.Visible = false;
            Close();
        });

        _tray.Text = "AirPods Pro 3：搜尋緊";
        _tray.Icon = TrayIconFactory.Create(null);
        _tray.ContextMenuStrip = menu;
        _tray.Visible = true;
        _tray.DoubleClick += (_, _) => ShowPopup();
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) ShowPopup();
        };
    }

    private void PositionBottomRight()
    {
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
        Location = new Point(area.Right - Width - 18, area.Bottom - Height - 18);
    }

    private void ShowPopup(bool auto = false)
    {
        PositionBottomRight();
        Top -= 45;
        Opacity = 0.0;
        _slideStep = 15;
        Show();
        _autoHideTimer.Stop();
        if (auto) _autoHideTimer.Start();
        WindowState = FormWindowState.Normal;
        Activate();
        RefreshUi();
    }

    private void StartWatcher()
    {
        try
        {
            if (_watcher.Status != BluetoothLEAdvertisementWatcherStatus.Started)
                _watcher.Start();
            _watcherError = "";
        }
        catch (Exception ex)
        {
            _watcherError = ex.Message;
        }
    }

    private void RestartWatcher()
    {
        try { _watcher.Stop(); } catch { }
        _latest = null;
        _lastSeen = null;
        _wasAnyInEar = null;
        StartWatcher();
        RefreshUi();
    }

    private void WatcherOnStopped(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementWatcherStoppedEventArgs args)
    {
        if (args.Error != Windows.Devices.Bluetooth.BluetoothError.Success)
            _watcherError = $"藍芽掃描停止：{args.Error}";
    }

    private void WatcherOnReceived(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
    {
        RecordAdvertisement(args);
        foreach (var section in args.Advertisement.ManufacturerData)
        {
            if (section.CompanyId != ProximityPairingParser.AppleCompanyId) continue;

            byte[] data = ReadBuffer(section.Data);
            if (!ProximityPairingParser.TryParse(data, out var status) || status is null) continue;
            if (_onlyPro3.Checked && status.ModelId != ProximityPairingParser.AirPodsPro3ModelId) continue;

            // Very weak advertisements are more likely to belong to somebody else nearby.
            if (args.RawSignalStrengthInDBm < -92) continue;

            BeginInvoke(new Action(() =>
            {
                bool modelChanged = _latest?.ModelId != status.ModelId;
                _latest = status;
                _lastSeen = args.Timestamp;
                _lastRssi = args.RawSignalStrengthInDBm;
                _lastAddress = args.BluetoothAddress;
                _watcherError = "";
                HandleEarMedia(status);
                HandleAutoPopup(status);
                HandleLowBattery(status);
                MaybeAutoConnect(status);
                RefreshUi();

                if (modelChanged)
                {
                    _tray.BalloonTipTitle = status.ModelName;
                    _tray.BalloonTipText = BatterySummary(status);
                    _tray.ShowBalloonTip(2500);
                }
            }));
        }
    }

    private static byte[] ReadBuffer(IBuffer buffer)
    {
        var bytes = new byte[buffer.Length];
        using var reader = DataReader.FromBuffer(buffer);
        reader.ReadBytes(bytes);
        return bytes;
    }

    private void HandleEarMedia(AirPodsStatus status)
    {
        if (!_earMedia.Checked) return;
        if (status.BothInCase) return;

        bool anyInEar = status.LeftInEar || status.RightInEar;
        if (_wasAnyInEar is null)
        {
            _wasAnyInEar = anyInEar;
            return;
        }

        if (_wasAnyInEar.Value != anyInEar && DateTime.Now - _lastMediaAction > TimeSpan.FromSeconds(2))
        {
            MediaKey.SendPlayPause();
            _lastMediaAction = DateTime.Now;
        }
        _wasAnyInEar = anyInEar;
    }

    private void RefreshUi()
    {
        if (!string.IsNullOrWhiteSpace(_watcherError))
        {
            _connection.Text = "藍芽掃描有問題";
            _details.Text = _watcherError + "\n請確認 Windows 藍芽已開啟，耳機已配對。";
            return;
        }

        if (_latest is null || _lastSeen is null)
        {
            _title.Text = "Airplus Pro3";
            _connection.Text = "搜尋緊附近嘅 AirPods Pro 3…";
            _leftCard.Set(null, false, false);
            _rightCard.Set(null, false, false);
            _caseCard.Set(null, false, false);
            _details.Text = "請先喺 Windows 藍芽設定配對耳機，再打開充電盒或者戴上耳機。電量以 10% 為單位。";
            _tray.Text = "AirPods Pro 3：搜尋緊";
            return;
        }

        var age = DateTimeOffset.Now - _lastSeen.Value;
        bool stale = age > TimeSpan.FromSeconds(45);
        _title.Text = _latest.ModelName;
        _connection.Text = stale
            ? $"最後訊號 {FormatAge(age)}前，可能已離開範圍"
            : $"已偵測到 · 訊號 {_lastRssi} dBm · {FormatAge(age)}前更新";

        _leftCard.Set(_latest.LeftBattery, _latest.LeftCharging, _latest.LeftInEar);
        _rightCard.Set(_latest.RightBattery, _latest.RightCharging, _latest.RightInEar);
        _caseCard.Set(_latest.CaseBattery, _latest.CaseCharging, false);

        string lid = _latest.LidOpen switch
        {
            true => "盒蓋打開",
            false => "盒蓋關閉",
            null => "盒蓋狀態未確認"
        };
        string ears = (_latest.LeftInEar, _latest.RightInEar) switch
        {
            (true, true) => "雙耳已戴上",
            (true, false) => "左耳已戴上",
            (false, true) => "右耳已戴上",
            _ => _latest.BothInCase ? "雙耳喺充電盒" : "未偵測到入耳"
        };
        _details.Text = $"{ears} · {lid}\n電量由藍芽廣播讀取，以 10% 為單位；「--」代表耳機今次冇提供該項電量。";

        _animation.SetStatus(_latest);
        _miniForm.SetStatus(_latest);
        if (_trayBatteryItem is not null) _trayBatteryItem.Text = $"電量：{BatterySummary(_latest)}";
        string trayText = $"{_latest.ModelName}：{BatterySummary(_latest)}";
        _tray.Text = trayText.Length <= 63 ? trayText : trayText[..63];
        var oldIcon = _tray.Icon;
        _tray.Icon = TrayIconFactory.Create(_showTrayBattery.Checked ? _latest.LowestPodBattery : null);
        oldIcon?.Dispose();
    }

    private static string BatterySummary(AirPodsStatus s) =>
        $"左 {FormatBattery(s.LeftBattery)} · 右 {FormatBattery(s.RightBattery)} · 盒 {FormatBattery(s.CaseBattery)}";

    private static string FormatBattery(int? value) => value is null ? "--" : $"{value}%";

    private static string FormatAge(TimeSpan age)
    {
        if (age.TotalSeconds < 2) return "啱啱";
        if (age.TotalMinutes < 1) return $"{Math.Max(1, (int)age.TotalSeconds)} 秒";
        if (age.TotalHours < 1) return $"{(int)age.TotalMinutes} 分鐘";
        return $"{(int)age.TotalHours} 小時";
    }


    private void HandleAutoPopup(AirPodsStatus status)
    {
        bool lidOpened = status.LidOpen == true && _wasLidOpen != true;
        bool becameInEar = (status.LeftInEar || status.RightInEar) && _wasAnyInEar == false;
        if (_autoPopup.Checked && (_firstStatus || lidOpened || becameInEar) && !Visible)
            ShowPopup(auto: true);
        _wasLidOpen = status.LidOpen;
        _firstStatus = false;
    }

    private void HandleLowBattery(AirPodsStatus status)
    {
        int threshold = _lowBatteryThreshold.SelectedIndex switch { 1 => 10, 2 => 20, 3 => 30, _ => 0 };
        int? lowest = status.LowestPodBattery;
        if (threshold == 0 || lowest is null) return;
        if (lowest > threshold) { _lastLowBatteryNotified = null; return; }
        if (_lastLowBatteryNotified == lowest) return;
        _lastLowBatteryNotified = lowest;
        _tray.BalloonTipTitle = "AirPods Pro 3 低電量";
        _tray.BalloonTipText = $"最低一邊耳機得返 {lowest}%。";
        _tray.ShowBalloonTip(4000);
    }

    private void MaybeAutoConnect(AirPodsStatus status)
    {
        if (!_autoConnect.Checked || status.BothInCase) return;
        if (DateTime.Now - _lastAutoConnectAttempt < TimeSpan.FromSeconds(60)) return;
        _lastAutoConnectAttempt = DateTime.Now;
        _ = SetAudioConnectionAsync(true, quiet: true);
    }

    private async Task SetAudioConnectionAsync(bool connect, bool quiet = false)
    {
        _connectButton.Enabled = false;
        _disconnectButton.Enabled = false;
        _actionStatus.Text = connect ? "連接緊…" : "中斷緊…";
        try
        {
            var result = await Task.Run(() => ClassicBluetoothAudio.SetConnection(connect));
            _actionStatus.Text = result;
            if (!quiet)
            {
                _tray.BalloonTipTitle = "AirPods Pro 3";
                _tray.BalloonTipText = result;
                _tray.ShowBalloonTip(2500);
            }
        }
        catch (Exception ex)
        {
            _actionStatus.Text = "操作失敗";
            if (!quiet) MessageBox.Show(ex.Message, "藍芽連接操作失敗", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _connectButton.Enabled = true;
            _disconnectButton.Enabled = true;
        }
    }

    private void UpdateKeepAlive()
    {
        if (_lowLatency.Checked)
        {
            string? error = _keepAlive.Start();
            _actionStatus.Text = error is null ? "低延遲已開" : "低延遲失敗";
            if (error is not null)
                MessageBox.Show(error, "低延遲模式", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        else
        {
            _keepAlive.Stop();
            _actionStatus.Text = "低延遲已關";
        }
    }

    private void ApplyTheme()
    {
        bool dark = _theme.SelectedIndex == 2 || (_theme.SelectedIndex == 0 && IsSystemDark());
        Color bg = dark ? Color.FromArgb(32, 33, 36) : Color.FromArgb(248, 248, 250);
        Color surface = dark ? Color.FromArgb(48, 49, 52) : Color.White;
        Color text = dark ? Color.FromArgb(232, 234, 237) : Color.FromArgb(32, 33, 36);
        Color muted = dark ? Color.FromArgb(189, 193, 198) : Color.FromArgb(95, 99, 104);
        BackColor = bg;
        foreach (Control c in Controls) ApplyThemeToControl(c, bg, surface, text, muted);
        _connection.ForeColor = muted;
        _details.ForeColor = muted;
        _animation.Dark = dark;
        _miniForm.Dark = dark;
        Invalidate(true);
    }

    private static void ApplyThemeToControl(Control c, Color bg, Color surface, Color text, Color muted)
    {
        c.ForeColor = text;
        c.BackColor = c is Button or ComboBox or BatteryCard ? surface : Color.Transparent;
        foreach (Control child in c.Controls) ApplyThemeToControl(child, bg, surface, text, muted);
    }

    private static bool IsSystemDark()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
    }


    private void RecordAdvertisement(BluetoothLEAdvertisementReceivedEventArgs args)
    {
        try
        {
            var adv = args.Advertisement;
            string name = string.IsNullOrWhiteSpace(adv.LocalName) ? "(no name)" : adv.LocalName;
            string services = string.Join(",", adv.ServiceUuids.Select(u => u.ToString()));
            string manufacturers = string.Join(",", adv.ManufacturerData.Select(m =>
            {
                var reader = DataReader.FromBuffer(m.Data);
                byte[] bytes = new byte[m.Data.Length];
                reader.ReadBytes(bytes);
                return $"0x{m.CompanyId:X4}:{m.Data.Length}B:{Convert.ToHexString(bytes)}";
            }));
            string summary = $"{args.BluetoothAddress:X12} RSSI={args.RawSignalStrengthInDBm} Name={name} Services=[{services}] Manufacturers=[{manufacturers}]";
            if (adv.ManufacturerData.Any(m => m.CompanyId == 0x05D6) && args.RawSignalStrengthInDBm > _jieliRssi)
            {
                _jieliRssi = args.RawSignalStrengthInDBm;
                _jieliAddress = args.BluetoothAddress;
            }
            lock (_advertisementSummaries)
            {
                if (_advertisementSummaries.Count < 80 || _advertisementSummaries.ContainsKey(args.BluetoothAddress))
                    _advertisementSummaries[args.BluetoothAddress] = summary;
            }
        }
        catch { }
    }

    private async Task ScanControlChannelsAsync()
    {
        _scanChannelsButton.Enabled = false;
        _actionStatus.Text = "掃描緊控制通道…";
        try
        {
            var lines = new List<string>
            {
                "Airplus Pro3 / 智慧聲聯 VoxNex control-channel diagnostic",
                $"Time: {DateTime.Now:yyyy-MM-dd HH:mm:ss}",
                "",
                "[Classic Bluetooth paired devices and installed services]"
            };
            lines.AddRange(await Task.Run(ClassicBluetoothAudio.DescribeDevices));
            lines.Add("");
            lines.Add("[BLE advertisements observed]");
            lock (_advertisementSummaries) lines.AddRange(_advertisementSummaries.Values.OrderBy(x => x));
            lines.Add("");
            lines.Add("[BLE GATT probe]");
            if ((_lastAddress != 0 ? _lastAddress : _jieliAddress) is ulong address && address != 0)
            {
                lines.Add($"Address: {address:X12}");
                try
                {
                    using var device = await BluetoothLEDevice.FromBluetoothAddressAsync(address);
                    if (device is null)
                    {
                        lines.Add("BluetoothLEDevice: null (classic-only or not connectable over BLE)");
                    }
                    else
                    {
                        lines.Add($"Name: {device.Name}; ConnectionStatus: {device.ConnectionStatus}");
                        var services = await device.GetGattServicesAsync(BluetoothCacheMode.Uncached);
                        lines.Add($"GATT status: {services.Status}; services: {services.Services.Count}");
                        foreach (var service in services.Services)
                        {
                            lines.Add($"Service {service.Uuid}");
                            try
                            {
                                var chars = await service.GetCharacteristicsAsync(BluetoothCacheMode.Uncached);
                                lines.Add($"  Characteristics status: {chars.Status}; count: {chars.Characteristics.Count}");
                                foreach (var ch in chars.Characteristics)
                                    lines.Add($"  Characteristic {ch.Uuid} Properties={ch.CharacteristicProperties}");
                            }
                            catch (Exception ex) { lines.Add("  Characteristic error: " + ex.Message); }
                            service.Dispose();
                        }
                    }
                }
                catch (Exception ex) { lines.Add("GATT probe error: " + ex.Message); }
            }
            else lines.Add("No Airplus advertisement address yet.");

            string report = string.Join(Environment.NewLine, lines);
            Clipboard.SetText(report);
            _actionStatus.Text = "掃描完成，報告已複製";
            MessageBox.Show("掃描完成，報告已複製到剪貼簿。請貼返俾 Towa，我會按入面嘅服務 UUID 判斷可唔可以加入降噪控制。",
                "控制通道掃描", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            _actionStatus.Text = "掃描失敗";
            MessageBox.Show(ex.Message, "控制通道掃描失敗", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { _scanChannelsButton.Enabled = true; }
    }


    private async Task GattProbeAsync()
    {
        _listenSppButton.Enabled = false;
        _actionStatus.Text = "連接 BLE GATT AE00…";
        var lines = new List<string>
        {
            "Airplus Pro3 GATT RCSP probe diagnostic",
            $"Start: {DateTime.Now:yyyy-MM-dd HH:mm:ss}",
            "Instruction: read-only RCSP probe over AE01/AE02; no settings are changed."
        };
        try
        {
            ulong address = _jieliAddress != 0 ? _jieliAddress : 0xA1050A5F601BUL;
            lines.Add($"Address: {address:X12}");
            using var device = await BluetoothLEDevice.FromBluetoothAddressAsync(address);
            if (device is null) { lines.Add("BluetoothLEDevice: null"); throw new InvalidOperationException("BLE device null"); }
            lines.Add($"Name: {device.Name}; ConnectionStatus: {device.ConnectionStatus}");
            var services = await device.GetGattServicesForUuidAsync(new Guid("0000ae00-0000-1000-8000-00805f9b34fb"), BluetoothCacheMode.Uncached);
            lines.Add($"AE00 status: {services.Status}; count: {services.Services.Count}");
            using var service = services.Services.FirstOrDefault() ?? throw new InvalidOperationException("AE00 service not found");
            var chars = await service.GetCharacteristicsAsync(BluetoothCacheMode.Uncached);
            lines.Add($"Characteristics status: {chars.Status}; count: {chars.Characteristics.Count}");
            var write = chars.Characteristics.FirstOrDefault(c => c.Uuid == new Guid("0000ae01-0000-1000-8000-00805f9b34fb")) ?? throw new InvalidOperationException("AE01 not found");
            var notify = chars.Characteristics.FirstOrDefault(c => c.Uuid == new Guid("0000ae02-0000-1000-8000-00805f9b34fb")) ?? throw new InvalidOperationException("AE02 not found");
            var rxLock = new object();
            void OnValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
            {
                var reader = DataReader.FromBuffer(args.CharacteristicValue);
                byte[] bytes = new byte[reader.UnconsumedBufferLength];
                reader.ReadBytes(bytes);
                lock (rxLock) lines.Add($"{DateTime.Now:HH:mm:ss.fff} RX notify {bytes.Length}B {Convert.ToHexString(bytes)}");
            }
            notify.ValueChanged += OnValueChanged;
            var cccd = await notify.WriteClientCharacteristicConfigurationDescriptorAsync(GattClientCharacteristicConfigurationDescriptorValue.Notify);
            lines.Add($"Notify subscribe: {cccd}");
            await Task.Delay(1000);
            (string Name, byte[] Frame)[] probes =
            {
                ("GET_ADV head C1 40 lenLE0500 SN00 maskFF", new byte[]{0xFE,0xDC,0xBA,0xC1,0x40,0x05,0x00,0x00,0xFF,0xFF,0xFF,0xFF,0xEF}),
                ("GET_ADV head C1 40 lenBE0005 SN00 maskFF", new byte[]{0xFE,0xDC,0xBA,0xC1,0x40,0x00,0x05,0x00,0xFF,0xFF,0xFF,0xFF,0xEF}),
                ("GET_ADV head C1 00 lenLE0500 SN00 maskFF", new byte[]{0xFE,0xDC,0xBA,0xC1,0x00,0x05,0x00,0x00,0xFF,0xFF,0xFF,0xFF,0xEF}),
                ("GET_ADV head C1 40 lenLE0400 maskFF noSN", new byte[]{0xFE,0xDC,0xBA,0xC1,0x40,0x04,0x00,0xFF,0xFF,0xFF,0xFF,0xEF}),
                ("GET_SYS head 07 40 lenLE0600 SN00 FF00000010", new byte[]{0xFE,0xDC,0xBA,0x07,0x40,0x06,0x00,0x00,0xFF,0x00,0x00,0x00,0x10,0xEF}),
                ("GET_TARGET head 03 40 lenLE0500 SN00 maskFF", new byte[]{0xFE,0xDC,0xBA,0x03,0x40,0x05,0x00,0x00,0xFF,0xFF,0xFF,0xFF,0xEF}),
                ("GET_FEATUREMAP head 02 40 lenLE0100 SN00", new byte[]{0xFE,0xDC,0xBA,0x02,0x40,0x01,0x00,0x00,0xEF}),
            };
            foreach (var (name, frame) in probes)
            {
                lock (rxLock) lines.Add($"{DateTime.Now:HH:mm:ss.fff} TX AE01 {name} {Convert.ToHexString(frame)}");
                var writer = new DataWriter();
                writer.WriteBytes(frame);
                var status = await write.WriteValueAsync(writer.DetachBuffer(), GattWriteOption.WriteWithoutResponse);
                lock (rxLock) lines.Add($"  write status: {status}");
                await Task.Delay(2500);
            }
            notify.ValueChanged -= OnValueChanged;
            lines.Add("Probe finished.");
        }
        catch (Exception ex) { lines.Add("GATT probe error: " + ex); }
        string report;
        lock (lines) report = string.Join(Environment.NewLine, lines);
        Clipboard.SetText(report);
        _actionStatus.Text = "GATT 探測完成，報告已複製";
        MessageBox.Show("GATT 探測完成，報告已複製到剪貼簿。請貼返俾 Towa。", "GATT 探測", MessageBoxButtons.OK, MessageBoxIcon.Information);
        _listenSppButton.Enabled = true;
    }


    private async Task ListenSppAsync()
    {
        _listenSppButton.Enabled = false;
        _actionStatus.Text = "連接 SPP…請準備切換降噪模式";
        var lines = new List<string>
        {
            "Airplus Pro3 SPP listen diagnostic",
            $"Start: {DateTime.Now:yyyy-MM-dd HH:mm:ss}",
            "Instruction: read-only RCSP probe; no settings are changed."
        };
        try
        {
            string selector = RfcommDeviceService.GetDeviceSelector(RfcommServiceId.SerialPort);
            var devices = await DeviceInformation.FindAllAsync(selector);
            lines.Add($"SPP services found: {devices.Count}");
            foreach (var d in devices) lines.Add($"SPP candidate: {d.Name} Id={d.Id}");
            var target = devices.FirstOrDefault(d => d.Name.Contains("AirPlus", StringComparison.OrdinalIgnoreCase)
                                                  || d.Name.Contains("AirPods", StringComparison.OrdinalIgnoreCase)
                                                  || d.Name.Equals("JL_SPP", StringComparison.OrdinalIgnoreCase)
                                                  || d.Id.Contains("a1:05:0a:00:b2:67", StringComparison.OrdinalIgnoreCase));
            if (target is null)
            {
                lines.Add("No AirPlus SPP service found.");
            }
            else
            {
                using var service = await RfcommDeviceService.FromIdAsync(target.Id);
                if (service is null)
                {
                    lines.Add("RfcommDeviceService.FromIdAsync returned null.");
                }
                else
                {
                    lines.Add($"Connected service: {service.Device.Name} {service.Device.HostName}");
                    using var socket = new StreamSocket();
                    await socket.ConnectAsync(service.ConnectionHostName, service.ConnectionServiceName);
                    lines.Add("SPP socket connected. Sending read-only RCSP probes (GET_ADV/GET_SYS_INFO)...");
                    _actionStatus.Text = "SPP 監聽中 25 秒：請切換降噪／通透／關閉";
                    using var input = socket.InputStream.AsStreamForRead();
                    var output = socket.OutputStream.AsStreamForWrite();
                    using var cts = new CancellationTokenSource();
                    var rxLock = new object();
                    var reader = Task.Run(async () =>
                    {
                        byte[] buffer = new byte[1024];
                        try
                        {
                            while (!cts.IsCancellationRequested)
                            {
                                int count = await input.ReadAsync(buffer, 0, buffer.Length, cts.Token);
                                if (count == 0) { lock (rxLock) lines.Add($"{DateTime.Now:HH:mm:ss.fff} SPP closed / 0 bytes"); break; }
                                byte[] bytes = buffer.Take(count).ToArray();
                                lock (rxLock) lines.Add($"{DateTime.Now:HH:mm:ss.fff} RX {count}B {Convert.ToHexString(bytes)} ASCII={new string(bytes.Select(b => b is >= 32 and < 127 ? (char)b : '.').ToArray())}");
                            }
                        }
                        catch (OperationCanceledException) { }
                        catch (Exception ex) { lock (rxLock) lines.Add($"RX error: {ex.Message}"); }
                    });
                    await Task.Delay(800);
                    (string Name, byte[] Frame)[] probes =
                    {
                        ("GET_ADV type00 len0005 seq00 maskFF", new byte[]{0xFE,0xDC,0xBA,0x00,0xC1,0x00,0x05,0x00,0xFF,0xFF,0xFF,0xFF,0xEF}),
                        ("GET_ADV type00 len0004 seq00 maskFF", new byte[]{0xFE,0xDC,0xBA,0x00,0xC1,0x00,0x04,0x00,0xFF,0xFF,0xFF,0xFF,0xEF}),
                        ("GET_ADV type01 len0005 seq00 maskFF", new byte[]{0xFE,0xDC,0xBA,0x01,0xC1,0x00,0x05,0x00,0xFF,0xFF,0xFF,0xFF,0xEF}),
                        ("GET_ADV type80 len0005 seq00 maskFF", new byte[]{0xFE,0xDC,0xBA,0x80,0xC1,0x00,0x05,0x00,0xFF,0xFF,0xFF,0xFF,0xEF}),
                        ("GET_ADV type00 len05 seq00 maskFF", new byte[]{0xFE,0xDC,0xBA,0x00,0xC1,0x05,0x00,0xFF,0xFF,0xFF,0xFF,0xEF}),
                        ("GET_SYS type00 len0006 seq00 FF00000010", new byte[]{0xFE,0xDC,0xBA,0x00,0x07,0x00,0x06,0x00,0xFF,0x00,0x00,0x00,0x10,0xEF}),
                        ("GET_TARGET type00 op03 len0001 seq00", new byte[]{0xFE,0xDC,0xBA,0x00,0x03,0x00,0x01,0x00,0xEF}),
                        ("GET_TARGET type00 op03 len0005 seq00 maskFF", new byte[]{0xFE,0xDC,0xBA,0x00,0x03,0x00,0x05,0x00,0xFF,0xFF,0xFF,0xFF,0xEF}),
                    };
                    foreach (var (name, frame) in probes)
                    {
                        lock (rxLock) lines.Add($"{DateTime.Now:HH:mm:ss.fff} TX {name} {Convert.ToHexString(frame)}");
                        await output.WriteAsync(frame, 0, frame.Length);
                        await output.FlushAsync();
                        await Task.Delay(2500);
                    }
                    cts.Cancel();
                    try { await reader; } catch { }
                    lines.Add("Listen window finished.");
                }
            }
        }
        catch (Exception ex)
        {
            lines.Add("SPP error: " + ex);
        }
        finally
        {
            string report = string.Join(Environment.NewLine, lines);
            Clipboard.SetText(report);
            _actionStatus.Text = "SPP 監聽完成，報告已複製";
            _listenSppButton.Enabled = true;
            MessageBox.Show("SPP 監聽完成，報告已複製到剪貼簿。請貼返俾 Towa。",
                "SPP 監聽", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    private void CopyDiagnostics()
    {
        string text = _latest is null
            ? $"Airplus Pro3 Helper diagnostics{Environment.NewLine}Status: not detected{Environment.NewLine}Watcher: {_watcher.Status}{Environment.NewLine}Error: {_watcherError}"
            : string.Join(Environment.NewLine,
                "Airplus Pro3 Helper diagnostics",
                $"Model: {_latest.ModelName} (0x{_latest.ModelId:X4})",
                $"Battery: L={FormatBattery(_latest.LeftBattery)} R={FormatBattery(_latest.RightBattery)} Case={FormatBattery(_latest.CaseBattery)}",
                $"Charging: L={_latest.LeftCharging} R={_latest.RightCharging} Case={_latest.CaseCharging}",
                $"In ear: L={_latest.LeftInEar} R={_latest.RightInEar}",
                $"RSSI: {_lastRssi} dBm",
                $"Bluetooth address: {_lastAddress:X12}",
                $"Raw proximity message: {Convert.ToHexString(_latest.RawMessage)}");
        Clipboard.SetText(text);
        MessageBox.Show("診斷資料已複製。", "Airplus Pro3 Helper", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }
}

internal sealed class BatteryCard : System.Windows.Forms.Panel
{
    private readonly Label _name = new();
    private readonly Label _value = new();
    private readonly Label _state = new();
    private int? _battery;

    public BatteryCard(string name)
    {
        Size = new Size(160, 132);
        BackColor = Color.White;
        BorderStyle = BorderStyle.FixedSingle;

        _name.Text = name;
        _name.Font = new Font("Microsoft JhengHei UI", 11F, FontStyle.Bold);
        _name.Location = new Point(12, 10);
        _name.AutoSize = true;
        Controls.Add(_name);

        _value.Text = "--";
        _value.Font = new Font("Microsoft JhengHei UI", 24F, FontStyle.Bold);
        _value.Location = new Point(12, 34);
        _value.AutoSize = true;
        Controls.Add(_value);

        _state.Text = "未偵測";
        _state.ForeColor = Color.FromArgb(95, 99, 104);
        _state.Location = new Point(12, 82);
        _state.AutoSize = true;
        Controls.Add(_state);
    }

    public void Set(int? battery, bool charging, bool inEar)
    {
        _battery = battery;
        _value.Text = battery is null ? "--" : $"{battery}%";
        _state.Text = charging ? "充電中" : inEar ? "已戴上" : battery is null ? "未提供" : "已偵測";
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (_battery is null) return;
        var bar = new Rectangle(12, 74, Width - 24, 5);
        e.Graphics.FillRectangle(Brushes.LightGray, bar);
        int width = (int)Math.Round(bar.Width * (_battery.Value / 100d));
        Color color = _battery.Value <= 20 ? Color.FromArgb(217, 48, 37)
            : _battery.Value <= 40 ? Color.FromArgb(249, 171, 0)
            : Color.FromArgb(24, 128, 56);
        using var brush = new SolidBrush(color);
        e.Graphics.FillRectangle(brush, new Rectangle(bar.X, bar.Y, width, bar.Height));
    }
}

internal static class TrayIconFactory
{
    public static Icon Create(int? battery)
    {
        using var bitmap = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        Color color = battery switch
        {
            null => Color.Gray,
            <= 20 => Color.FromArgb(217, 48, 37),
            <= 40 => Color.FromArgb(249, 171, 0),
            _ => Color.FromArgb(24, 128, 56)
        };
        using var brush = new SolidBrush(color);
        g.FillEllipse(brush, 3, 3, 26, 26);
        string text = battery is null ? "?" : battery.Value >= 100 ? "100" : battery.Value.ToString();
        using var font = new Font("Segoe UI", text.Length >= 3 ? 8F : 11F, FontStyle.Bold, GraphicsUnit.Pixel);
        var size = g.MeasureString(text, font);
        g.DrawString(text, font, Brushes.White, (32 - size.Width) / 2, (32 - size.Height) / 2);

        IntPtr handle = bitmap.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(handle);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr handle);
}

internal static class MediaKey
{
    private const byte VkMediaPlayPause = 0xB3;
    private const uint KeyEventFKeyUp = 0x0002;

    public static void SendPlayPause()
    {
        keybd_event(VkMediaPlayPause, 0, 0, UIntPtr.Zero);
        keybd_event(VkMediaPlayPause, 0, KeyEventFKeyUp, UIntPtr.Zero);
    }

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte virtualKey, byte scanCode, uint flags, UIntPtr extraInfo);
}

internal static class Settings
{
    private const string KeyPath = @"Software\AirPodsPro3Windows";

    public static bool GetBool(string name, bool defaultValue)
    {
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
        return key?.GetValue(name) is int value ? value != 0 : defaultValue;
    }

    public static int GetInt(string name, int defaultValue)
    {
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath);
        return key?.GetValue(name) is int value ? value : defaultValue;
    }

    public static void SetInt(string name, int value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(KeyPath);
        key.SetValue(name, value, RegistryValueKind.DWord);
    }

    public static void SetBool(string name, bool value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(KeyPath);
        key.SetValue(name, value ? 1 : 0, RegistryValueKind.DWord);
    }
}

internal static class AutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "AirPodsPro3Windows";

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) is string;
    }

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled)
        {
            string exe = Process.GetCurrentProcess().MainModule?.FileName
                         ?? throw new InvalidOperationException("搵唔到程式路徑。");
            key.SetValue(ValueName, $"\"{exe}\"", RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }
}


internal sealed class DeviceAnimationPanel : System.Windows.Forms.Panel
{
    private AirPodsStatus? _status;
    private float _phase;
    public bool Dark { get; set; }

    public DeviceAnimationPanel()
    {
        Size = new Size(512, 300);
        DoubleBuffered = true;
    }

    public void SetStatus(AirPodsStatus? status)
    {
        _status = status;
        Invalidate();
    }

    public void Advance()
    {
        _phase += 0.045f;
        if (_phase > MathF.PI * 2) _phase -= MathF.PI * 2;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Color surface = Dark ? Color.FromArgb(28, 28, 30) : Color.FromArgb(242, 242, 247);
        using var bg = new SolidBrush(surface);
        using var rounded = RoundedRect(new Rectangle(0, 0, Width - 1, Height - 1), 24);
        g.FillPath(bg, rounded);

        bool bothInCase = _status?.BothInCase == true;
        float turn = MathF.Cos(_phase * 0.55f);          // turntable
        float bob = MathF.Sin(_phase) * 3f;
        float cx = Width / 2f;
        if (bothInCase || _status is null)
        {
            DrawCase(g, cx, 118 + bob * 0.4f, MathF.Abs(turn) * 0.55f + 0.45f, _status?.LidOpen == true);
            DrawRing(g, cx, Height - 26, _status?.LeftBattery, "L", _status?.LeftCharging == true);
            DrawRing(g, cx - 86, Height - 26, _status?.CaseBattery, "盒", _status?.CaseCharging == true);
            DrawRing(g, cx + 86, Height - 26, _status?.RightBattery, "R", _status?.RightCharging == true);
        }
        else
        {
            DrawBud(g, Width * 0.22f, 112 + bob, true, 1.35f);
            DrawCase(g, Width * 0.50f, 122, 1.05f, _status?.LidOpen == true);
            DrawBud(g, Width * 0.78f, 112 - bob, false, 1.35f);
            DrawRing(g, Width * 0.22f, Height - 26, _status?.LeftBattery, "L", _status?.LeftCharging == true);
            DrawRing(g, Width * 0.50f, Height - 26, _status?.CaseBattery, "盒", _status?.CaseCharging == true);
            DrawRing(g, Width * 0.78f, Height - 26, _status?.RightBattery, "R", _status?.RightCharging == true);
        }
    }

    private void DrawBud(Graphics g, float cx, float cy, bool left, float scaleX)
    {
        float dir = left ? 1 : -1;
        using var shadow = new SolidBrush(Color.FromArgb(28, 0, 0, 0));
        g.FillEllipse(shadow, cx - 30, cy + 52, 60, 12);
        using var body = new LinearGradientBrush(new RectangleF(cx - 30, cy - 44, 60, 110),
            Color.White, Color.FromArgb(214, 216, 222), 90f);
        using var edge = new Pen(Color.FromArgb(178, 182, 190), 1.6f);
        // stem
        using var stem = RoundedRect(new RectangleF(cx + dir * 6 - 8, cy - 2, 16, 58), 8);
        g.FillPath(body, stem); g.DrawPath(edge, stem);
        // head
        g.FillEllipse(body, cx - 27 * scaleX, cy - 44, 54 * scaleX, 54);
        g.DrawEllipse(edge, cx - 27 * scaleX, cy - 44, 54 * scaleX, 54);
        // silicone tip
        using var tip = new SolidBrush(Color.FromArgb(232, 233, 238));
        g.FillEllipse(tip, cx - dir * 30 * scaleX - 10, cy - 30, 20, 26);
        g.DrawEllipse(edge, cx - dir * 30 * scaleX - 10, cy - 30, 20, 26);
        // mesh dot
        using var mesh = new SolidBrush(Color.FromArgb(70, 72, 78));
        g.FillEllipse(mesh, cx - dir * 16 - 3, cy - 20, 6, 6);
    }

    private void DrawCase(Graphics g, float cx, float cy, float scaleX, bool lidOpen)
    {
        float w = 150 * scaleX, h = 124;
        using var shadow = new SolidBrush(Color.FromArgb(28, 0, 0, 0));
        g.FillEllipse(shadow, cx - w / 2, cy + h / 2 - 4, w, 14);
        using var body = new LinearGradientBrush(new RectangleF(cx - w / 2, cy - h / 2, w, h),
            Color.White, Color.FromArgb(210, 213, 220), 90f);
        using var edge = new Pen(Color.FromArgb(172, 176, 185), 1.6f);
        if (lidOpen)
        {
            using var lid = RoundedRect(new RectangleF(cx - w / 2, cy - h / 2 - 34, w, 40), 18);
            g.FillPath(body, lid); g.DrawPath(edge, lid);
            using var well = new SolidBrush(Color.FromArgb(226, 228, 233));
            g.FillEllipse(well, cx - w * 0.32f, cy - h / 2 - 8, w * 0.26f, 16);
            g.FillEllipse(well, cx + w * 0.06f, cy - h / 2 - 8, w * 0.26f, 16);
        }
        using var box = RoundedRect(new RectangleF(cx - w / 2, cy - h / 2, w, h), 26);
        g.FillPath(body, box); g.DrawPath(edge, box);
        using var seam = new Pen(Color.FromArgb(196, 199, 206), 1.4f);
        g.DrawLine(seam, cx - w / 2 + 8, cy - h / 2 + 26, cx + w / 2 - 8, cy - h / 2 + 26);
        using var led = new SolidBrush(Color.FromArgb(52, 199, 89));
        g.FillEllipse(led, cx - 4, cy + 8, 8, 8);
    }

    private void DrawRing(Graphics g, float cx, float cy, int? battery, string badge, bool charging)
    {
        var rect = new RectangleF(cx - 19, cy - 19, 38, 38);
        using var track = new Pen(Dark ? Color.FromArgb(72, 72, 76) : Color.FromArgb(209, 209, 214), 4.5f);
        g.DrawEllipse(track, rect);
        if (battery is not null)
        {
            Color color = battery <= 20 ? Color.FromArgb(255, 59, 48)
                : battery <= 40 ? Color.FromArgb(255, 149, 0)
                : Color.FromArgb(52, 199, 89);
            using var pen = new Pen(color, 4.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(pen, rect, -90, battery.Value * 3.6f);
        }
        string text = charging ? "⚡" : badge;
        using var font = new Font("Microsoft JhengHei UI", 9F, FontStyle.Bold);
        using var brush = new SolidBrush(Dark ? Color.White : Color.FromArgb(28, 28, 30));
        var size = g.MeasureString(text, font);
        g.DrawString(text, font, brush, cx - size.Width / 2, cy - size.Height / 2);
        string pct = battery is null ? "--" : battery.Value + "%";
        using var pctFont = new Font("Microsoft JhengHei UI", 9.5F);
        var ps = g.MeasureString(pct, pctFont);
        g.DrawString(pct, pctFont, brush, cx - ps.Width / 2, cy + 21);
    }

    private static GraphicsPath RoundedRect(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        float d = radius * 2;
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

internal sealed class MiniBatteryForm : Form
{
    private readonly Label _label = new();
    private bool _dark;
    public bool Dark
    {
        get => _dark;
        set { _dark = value; BackColor = value ? Color.FromArgb(32,33,36) : Color.White; _label.ForeColor = value ? Color.White : Color.Black; }
    }

    public MiniBatteryForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        ClientSize = new Size(260, 54);
        AutoScaleMode = AutoScaleMode.Dpi;
        Opacity = 0.94;
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0,0,1280,720);
        Location = new Point(area.Right - 284, area.Bottom - 74);
        _label.Dock = DockStyle.Fill;
        _label.TextAlign = ContentAlignment.MiddleCenter;
        _label.Font = new Font("Microsoft JhengHei UI", 11F, FontStyle.Bold);
        _label.Text = "AirPods 搜尋緊";
        Controls.Add(_label);
        _label.MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                ReleaseCapture();
                SendMessage(Handle, 0xA1, 0x2, 0);
            }
        };
    }

    public void SetStatus(AirPodsStatus? s)
    {
        _label.Text = s is null ? "AirPods 搜尋緊"
            : $"L {Fmt(s.LeftBattery)}  R {Fmt(s.RightBattery)}  盒 {Fmt(s.CaseBattery)}";
    }

    private static string Fmt(int? v) => v is null ? "--" : $"{v}%";

    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);
}

internal sealed class LowLatencyKeepAlive : IDisposable
{
    private WasapiOut? _output;
    private MMDevice? _device;

    public string? Start()
    {
        Stop();
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).ToList();
            _device = devices.FirstOrDefault(d => d.FriendlyName.Contains("AirPods", StringComparison.OrdinalIgnoreCase) || d.FriendlyName.Contains("Airplus", StringComparison.OrdinalIgnoreCase))
                      ?? enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            _output = new WasapiOut(_device, AudioClientShareMode.Shared, true, 50);
            var format = WaveFormat.CreateIeeeFloatWaveFormat(_device.AudioClient.MixFormat.SampleRate, _device.AudioClient.MixFormat.Channels);
            _output.Init(new SilenceProvider(format));
            _output.Play();
            return null;
        }
        catch (Exception ex)
        {
            Stop();
            return "無法啟動低延遲保持喚醒：" + ex.Message;
        }
    }

    public void Stop()
    {
        try { _output?.Stop(); } catch { }
        _output?.Dispose();
        _output = null;
        _device?.Dispose();
        _device = null;
    }

    public void Dispose() => Stop();
}

internal static class ClassicBluetoothAudio
{
    private static readonly Guid AudioSink = new("0000110b-0000-1000-8000-00805f9b34fb");
    private static readonly Guid HandsFree = new("0000111e-0000-1000-8000-00805f9b34fb");

    public static string SetConnection(bool connect)
    {
        var devices = EnumerateRememberedDevices()
            .Where(d => d.Name.Contains("AirPods", StringComparison.OrdinalIgnoreCase) || d.Name.Contains("Airplus", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (devices.Count == 0)
            return "搵唔到已配對 AirPods";

        var device = devices.OrderByDescending(d => d.Connected).First();
        if (connect && device.Connected) return "AirPods 已連接";
        if (!connect && !device.Connected) return "AirPods 已中斷";

        uint flags = connect ? 1u : 0u;
        var info = device.Info;
        Guid sink = AudioSink;
        Guid handsFree = HandsFree;
        int sinkResult = BluetoothSetServiceState(IntPtr.Zero, ref info, ref sink, flags);
        int handsFreeResult = BluetoothSetServiceState(IntPtr.Zero, ref info, ref handsFree, flags);

        if (sinkResult == 0 || handsFreeResult == 0)
            return connect ? "已送出快速連接要求" : "已送出中斷連接要求";
        return $"Windows 拒絕操作（A2DP {sinkResult}，HFP {handsFreeResult}）";
    }

    public static List<string> DescribeDevices()
    {
        var lines = new List<string>();
        foreach (var device in EnumerateRememberedDevices())
        {
            lines.Add($"{device.Name} Connected={device.Connected} Address={device.Info.Address:X12} Class=0x{device.Info.ulClassofDevice:X6}");
            var info = device.Info;
            uint count = 0;
            int result = BluetoothEnumerateInstalledServices(IntPtr.Zero, ref info, ref count, null);
            lines.Add($"  Installed services count query: result={result}, count={count}");
            if (count > 0 && count <= 64)
            {
                var services = new Guid[count];
                uint actual = count;
                result = BluetoothEnumerateInstalledServices(IntPtr.Zero, ref info, ref actual, services);
                lines.Add($"  Installed services result={result}, actual={actual}");
                foreach (var service in services.Take((int)Math.Min(actual, count)))
                    lines.Add($"  Service {service}");
            }
        }
        if (lines.Count == 0) lines.Add("No remembered classic Bluetooth devices found.");
        return lines;
    }

    private sealed record FoundDevice(string Name, bool Connected, BLUETOOTH_DEVICE_INFO Info);

    private static List<FoundDevice> EnumerateRememberedDevices()
    {
        var result = new List<FoundDevice>();
        var search = new BLUETOOTH_DEVICE_SEARCH_PARAMS
        {
            dwSize = (uint)Marshal.SizeOf<BLUETOOTH_DEVICE_SEARCH_PARAMS>(),
            fReturnAuthenticated = true,
            fReturnRemembered = true,
            fReturnUnknown = false,
            fReturnConnected = true,
            fIssueInquiry = false,
            cTimeoutMultiplier = 0,
            hRadio = IntPtr.Zero
        };
        var info = NewDeviceInfo();
        IntPtr handle = BluetoothFindFirstDevice(ref search, ref info);
        if (handle == IntPtr.Zero) return result;
        try
        {
            do
            {
                result.Add(new FoundDevice(info.szName ?? "", info.fConnected, info));
                info = NewDeviceInfo();
            } while (BluetoothFindNextDevice(handle, ref info));
        }
        finally
        {
            BluetoothFindDeviceClose(handle);
        }
        return result;
    }

    private static BLUETOOTH_DEVICE_INFO NewDeviceInfo() => new()
    {
        dwSize = (uint)Marshal.SizeOf<BLUETOOTH_DEVICE_INFO>(),
        szName = ""
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct BLUETOOTH_DEVICE_SEARCH_PARAMS
    {
        public uint dwSize;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnAuthenticated;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnRemembered;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnUnknown;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnConnected;
        [MarshalAs(UnmanagedType.Bool)] public bool fIssueInquiry;
        public byte cTimeoutMultiplier;
        public IntPtr hRadio;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct BLUETOOTH_DEVICE_INFO
    {
        public uint dwSize;
        public ulong Address;
        public uint ulClassofDevice;
        [MarshalAs(UnmanagedType.Bool)] public bool fConnected;
        [MarshalAs(UnmanagedType.Bool)] public bool fRemembered;
        [MarshalAs(UnmanagedType.Bool)] public bool fAuthenticated;
        public SYSTEMTIME stLastSeen;
        public SYSTEMTIME stLastUsed;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)] public string szName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEMTIME
    {
        public ushort wYear, wMonth, wDayOfWeek, wDay, wHour, wMinute, wSecond, wMilliseconds;
    }

    [DllImport("bthprops.cpl", SetLastError = true)]
    private static extern IntPtr BluetoothFindFirstDevice(ref BLUETOOTH_DEVICE_SEARCH_PARAMS search, ref BLUETOOTH_DEVICE_INFO info);

    [DllImport("bthprops.cpl", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BluetoothFindNextDevice(IntPtr handle, ref BLUETOOTH_DEVICE_INFO info);

    [DllImport("bthprops.cpl", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BluetoothFindDeviceClose(IntPtr handle);

    [DllImport("bthprops.cpl", SetLastError = true)]
    private static extern int BluetoothEnumerateInstalledServices(IntPtr radio, ref BLUETOOTH_DEVICE_INFO device, ref uint serviceCount, [Out] Guid[]? services);

    [DllImport("bthprops.cpl", SetLastError = true)]
    private static extern int BluetoothSetServiceState(IntPtr radio, ref BLUETOOTH_DEVICE_INFO device, ref Guid service, uint flags);
}
