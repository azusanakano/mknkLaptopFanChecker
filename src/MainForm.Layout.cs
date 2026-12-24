using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace Mknk.LaptopFanChecker
{
    public sealed partial class MainForm
    {
        private Label _deviceLabel;
        private Label _sourceLabel;
        private Label _powerLabel;
        private CpuMetricCards _cpuMetricCards;
        private Label _monitorValue;
        private Label _monitorDetail;
        private Label _phaseLabel;
        private Label _countdownLabel;
        private Label _resultTitle;
        private Label _resultBasis;
        private Label _resultLimit;
        private Label _statusLabel;
        private Panel _resultPanel;
        private ProgressBar _progress;
        private TelemetryChart _chart;
        private Button _startButton;
        private Button _stopButton;
        private Button _reportButton;
        private Button _repairSensorButton;
        private ComboBox _presetCombo;
        private ComboBox _loadCombo;
        private NumericUpDown _safetyCutoff;
        private NumericUpDown _heatAlertThreshold;
        private CheckBox _airflowCheck;
        private CheckBox _noiseCheck;
        private CheckBox _startupCheck;
        private CheckBox _heatMonitorCheck;

        private static readonly Color WindowBackground = Color.FromArgb(14, 20, 31);
        private static readonly Color PanelBackground = Color.FromArgb(25, 34, 49);
        private static readonly Color CardBackground = Color.FromArgb(31, 43, 61);
        private static readonly Color TextPrimary = Color.FromArgb(238, 244, 252);
        private static readonly Color TextSecondary = Color.FromArgb(164, 181, 204);
        private static readonly Color Accent = Color.FromArgb(56, 189, 248);
        private static readonly Color Green = Color.FromArgb(36, 196, 129);
        private static readonly Color Amber = Color.FromArgb(244, 173, 53);
        private static readonly Color Red = Color.FromArgb(245, 85, 104);

        private void BuildInterface()
        {
            TableLayoutPanel root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 5,
                Padding = new Padding(18, 14, 18, 10),
                BackColor = WindowBackground
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 70));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 130));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            Controls.Add(root);

            root.Controls.Add(BuildHeader(), 0, 0);
            root.Controls.Add(BuildDeviceBar(), 0, 1);
            root.Controls.Add(BuildMetricCards(), 0, 2);

            SplitContainer split = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Vertical,
                Size = new Size(1100, 500),
                SplitterWidth = 8,
                BackColor = WindowBackground,
                Panel1MinSize = 600,
                Panel2MinSize = 320,
                FixedPanel = FixedPanel.Panel2
            };
            split.SplitterDistance = 790;
            split.Panel1.BackColor = WindowBackground;
            split.Panel2.BackColor = WindowBackground;
            split.Panel1.Controls.Add(BuildMainArea());
            split.Panel2.Controls.Add(BuildControlPanel());
            root.Controls.Add(split, 0, 3);

            _statusLabel = new Label
            {
                Dock = DockStyle.Fill,
                ForeColor = TextSecondary,
                TextAlign = ContentAlignment.MiddleLeft,
                Text = "センサーを初期化しています…"
            };
            root.Controls.Add(_statusLabel, 0, 4);
        }

        private Control BuildHeader()
        {
            Panel panel = new Panel { Dock = DockStyle.Fill, BackColor = WindowBackground };
            Label title = new Label
            {
                AutoSize = true,
                Text = AppInfo.ProductName,
                Font = new Font("Yu Gothic UI", 20F, FontStyle.Bold),
                ForeColor = TextPrimary,
                Location = new Point(2, 2)
            };
            Label subtitle = new Label
            {
                AutoSize = true,
                Text = "回転数・温度応答・冷却挙動を記録し、異常発熱も常時監視",
                Font = new Font("Yu Gothic UI", 9.5F),
                ForeColor = TextSecondary,
                Location = new Point(5, 43)
            };
            Label mode = new Label
            {
                AutoSize = true,
                Text = _demoMode ? "DEMO MODE" : "WINDOWS PC",
                Font = new Font("Segoe UI", 9F, FontStyle.Bold),
                ForeColor = _demoMode ? Amber : Accent,
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Location = new Point(920, 15)
            };
            Label version = new Label
            {
                Name = "appVersionLabel",
                AutoSize = true,
                Text = AppInfo.VersionLabel,
                AccessibleName = "アプリのバージョン " + AppInfo.Version,
                Font = new Font("Segoe UI", 10F, FontStyle.Bold),
                ForeColor = TextPrimary,
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Location = new Point(920, 40)
            };
            Button overlay = NewButton("最前面表示", 0, 20, 128, CardBackground, TextPrimary);
            overlay.Click += delegate { ShowMetricOverlay(); };
            panel.Resize += delegate
            {
                mode.Left = panel.Width - mode.Width - 8;
                version.Left = panel.Width - version.Width - 8;
                overlay.Left = Math.Min(mode.Left, version.Left) - overlay.Width - 16;
            };
            panel.Controls.Add(title);
            panel.Controls.Add(subtitle);
            panel.Controls.Add(mode);
            panel.Controls.Add(version);
            panel.Controls.Add(overlay);
            return panel;
        }

        private Control BuildDeviceBar()
        {
            Panel panel = new Panel { Dock = DockStyle.Fill, BackColor = PanelBackground, Padding = new Padding(12, 4, 12, 4) };
            Panel deviceRow = new Panel { Dock = DockStyle.Fill };
            _deviceLabel = new Label
            {
                Dock = DockStyle.Fill,
                ForeColor = TextPrimary,
                TextAlign = ContentAlignment.MiddleLeft,
                Text = _reader.Profile.DisplayName + "   |   " + _reader.Profile.CpuName + "   |   基本速度 " + _reader.Profile.CpuBaseSpeedText,
                AutoEllipsis = true
            };
            _sourceLabel = new Label
            {
                Dock = DockStyle.Right,
                Width = 260,
                ForeColor = Accent,
                TextAlign = ContentAlignment.MiddleRight,
                Text = "センサー確認中"
            };
            deviceRow.Controls.Add(_deviceLabel);
            deviceRow.Controls.Add(_sourceLabel);
            Panel powerRow = new Panel { Dock = DockStyle.Bottom, Height = 24 };
            Label topology = new Label
            {
                Name = "cpuTopologyLabel",
                Dock = DockStyle.Left,
                Width = 360,
                Text = _reader.Profile.CpuTopologyText,
                ForeColor = TextPrimary,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true
            };
            _powerLabel = new Label
            {
                Name = "cpuPowerLabel",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleRight,
                ForeColor = TextPrimary,
                AutoEllipsis = true
            };
            powerRow.Controls.Add(_powerLabel);
            powerRow.Controls.Add(topology);
            panel.Controls.Add(deviceRow);
            panel.Controls.Add(powerRow);
            return panel;
        }

        private Control BuildMetricCards()
        {
            TableLayoutPanel table = NewMetricCardTable(5);
            table.Padding = new Padding(0, 8, 0, 8);
            _cpuMetricCards = new CpuMetricCards(table);
            table.Controls.Add(BuildMetricCard("異常発熱監視", out _monitorValue, out _monitorDetail, Green), 4, 0);
            return table;
        }

        private static TableLayoutPanel NewMetricCardTable(int columnCount)
        {
            TableLayoutPanel table = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = columnCount
            };
            for (int i = 0; i < columnCount; i++)
                table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / columnCount));
            return table;
        }

        private static Panel BuildMetricCard(string caption, out Label value, out Label detail, Color color,
            Button headerButton = null)
        {
            Panel card = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = CardBackground,
                Margin = new Padding(4),
                Padding = new Padding(14, 10, 12, 8)
            };
            Label captionLabel = new Label
            {
                Dock = DockStyle.Top,
                Height = 20,
                Text = caption,
                ForeColor = TextSecondary,
                Font = new Font("Yu Gothic UI", 9F, FontStyle.Bold)
            };
            value = new Label
            {
                Dock = DockStyle.Top,
                Height = 43,
                Text = "—",
                ForeColor = color,
                Font = new Font("Segoe UI", 22F, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleLeft
            };
            detail = new Label
            {
                Dock = DockStyle.Fill,
                Text = "未検出",
                ForeColor = TextSecondary,
                AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleLeft
            };
            card.Controls.Add(detail);
            card.Controls.Add(value);
            if (headerButton == null)
                card.Controls.Add(captionLabel);
            else
            {
                // Borrow six pixels from the top padding to keep all four readings aligned.
                card.Padding = new Padding(14, 4, 12, 8);
                var header = new Panel { Dock = DockStyle.Top, Height = 26 };
                captionLabel.Dock = DockStyle.Fill;
                captionLabel.Padding = new Padding(0, 6, 0, 0);
                headerButton.Dock = DockStyle.Right;
                header.Controls.Add(captionLabel);
                header.Controls.Add(headerButton);
                card.Controls.Add(header);
            }
            return card;
        }

        private Control BuildMainArea()
        {
            TableLayoutPanel panel = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                RowCount = 2,
                ColumnCount = 1,
                Padding = new Padding(0, 0, 6, 0)
            };
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 58));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 42));
            _chart = new TelemetryChart { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 8) };
            panel.Controls.Add(_chart, 0, 0);

            _resultPanel = new Panel { Dock = DockStyle.Fill, BackColor = PanelBackground, Padding = new Padding(18, 14, 18, 12) };
            _resultTitle = new Label
            {
                Dock = DockStyle.Top,
                Height = 36,
                Font = new Font("Yu Gothic UI", 15F, FontStyle.Bold),
                ForeColor = TextPrimary
            };
            _resultBasis = new Label
            {
                Dock = DockStyle.Top,
                Height = 40,
                ForeColor = TextPrimary
            };
            _resultLimit = new Label
            {
                Dock = DockStyle.Fill,
                ForeColor = TextSecondary,
                AutoEllipsis = true
            };
            _resultPanel.Controls.Add(_resultLimit);
            _resultPanel.Controls.Add(_resultBasis);
            _resultPanel.Controls.Add(_resultTitle);
            ShowMonitoringStatus(null);
            panel.Controls.Add(_resultPanel, 0, 1);
            return panel;
        }

        private Control BuildControlPanel()
        {
            Panel scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = WindowBackground, Padding = new Padding(2, 0, 0, 0) };
            FlowLayoutPanel flow = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                BackColor = WindowBackground,
                Padding = new Padding(0)
            };
            scroll.Controls.Add(flow);

            flow.Controls.Add(BuildTestGroup());
            flow.Controls.Add(BuildObservationGroup());
            flow.Controls.Add(BuildMonitoringGroup());
            flow.Controls.Add(BuildSmartBoostGroup());
            flow.Controls.Add(BuildToolsGroup());
            return scroll;
        }

        private GroupBox BuildTestGroup()
        {
            GroupBox group = NewGroup("自動CPUファンテスト", 310, 250);
            Label presetLabel = SmallLabel("検査時間", 14, 30);
            _presetCombo = new ComboBox { Left = 112, Top = 26, Width = 178, DropDownStyle = ComboBoxStyle.DropDownList };
            _presetCombo.Items.AddRange(new object[] { "クイック（70秒）", "標準（140秒）", "精密（270秒）" });
            _presetCombo.SelectedIndex = _demoMode ? 0 : 1;

            Label loadLabel = SmallLabel("CPU負荷", 14, 66);
            _loadCombo = new ComboBox { Left = 112, Top = 62, Width = 178, DropDownStyle = ComboBoxStyle.DropDownList };
            _loadCombo.Items.AddRange(new object[] { "70%", "80%（推奨）", "90%" });
            _loadCombo.SelectedIndex = 1;

            Label cutoffLabel = SmallLabel("保護停止温度", 14, 102);
            _safetyCutoff = new NumericUpDown { Left = 210, Top = 98, Width = 80, Minimum = 80, Maximum = 100, Value = 92, DecimalPlaces = 0, TextAlign = HorizontalAlignment.Right };

            _phaseLabel = new Label { Left = 14, Top = 134, Width = 180, Height = 24, Text = "状態：待機", ForeColor = TextPrimary };
            _countdownLabel = new Label { Left = 205, Top = 134, Width = 85, Height = 24, Text = "—", ForeColor = Accent, TextAlign = ContentAlignment.MiddleRight };
            _progress = new ProgressBar { Left = 14, Top = 161, Width = 276, Height = 14, Minimum = 0, Maximum = 100 };

            _startButton = NewButton("自動テスト開始", 14, 190, 170, Accent, Color.FromArgb(5, 35, 50));
            _startButton.Click += StartTestClicked;
            _stopButton = NewButton("停止", 194, 190, 96, Color.FromArgb(78, 91, 110), TextPrimary);
            _stopButton.Enabled = false;
            _stopButton.Click += delegate { AbortTest(); };

            group.Controls.AddRange(new Control[] { presetLabel, _presetCombo, loadLabel, _loadCombo, cutoffLabel, _safetyCutoff, _phaseLabel, _countdownLabel, _progress, _startButton, _stopButton });
            return group;
        }

        private GroupBox BuildObservationGroup()
        {
            GroupBox group = NewGroup("人による確認（判定へ反映）", 310, 112);
            _airflowCheck = new CheckBox { Left = 14, Top = 29, Width = 276, Height = 25, Text = "負荷中に排気が強くなった", ForeColor = TextPrimary };
            _noiseCheck = new CheckBox { Left = 14, Top = 61, Width = 276, Height = 25, Text = "擦れ音・唸り・周期音がある", ForeColor = Red };
            _airflowCheck.CheckedChanged += ObservationChanged;
            _noiseCheck.CheckedChanged += ObservationChanged;
            group.Controls.Add(_airflowCheck);
            group.Controls.Add(_noiseCheck);
            return group;
        }

        private GroupBox BuildMonitoringGroup()
        {
            GroupBox group = NewGroup("異常発熱の自動監視", 310, 178);
            _heatMonitorCheck = new CheckBox { Left = 14, Top = 28, Width = 276, Height = 25, Text = "常時監視を有効にする", ForeColor = TextPrimary, Checked = _settings.HeatMonitoringEnabled };
            _heatMonitorCheck.CheckedChanged += delegate
            {
                _settings.HeatMonitoringEnabled = _heatMonitorCheck.Checked;
                _monitoring.ResetHeatHistory();
                ShowCurrentResult();
                SaveSettingsSafely();
                UpdateMonitorCard();
            };

            Label alertLabel = SmallLabel("上限温度の通知", 14, 64);
            _heatAlertThreshold = new NumericUpDown
            {
                Left = 210,
                Top = 60,
                Width = 80,
                Minimum = 75,
                Maximum = 105,
                Value = (decimal)_settings.AbsoluteAlertC,
                DecimalPlaces = 0,
                TextAlign = HorizontalAlignment.Right
            };
            _heatAlertThreshold.ValueChanged += delegate
            {
                _settings.AbsoluteAlertC = (double)_heatAlertThreshold.Value;
                SaveSettingsSafely();
                UpdateMonitorCard();
            };

            _startupCheck = new CheckBox { Left = 14, Top = 98, Width = 276, Height = 25, Text = "Windowsログイン時に自動起動", ForeColor = TextPrimary };
            _startupCheck.CheckedChanged += StartupCheckChanged;
            Label note = new Label
            {
                Left = 14,
                Top = 125,
                Width = 276,
                Height = 40,
                Text = "ログオン時は管理者センサーを使い、負荷なしでタスクトレイ監視します。",
                ForeColor = TextSecondary
            };
            group.Controls.AddRange(new Control[] { _heatMonitorCheck, alertLabel, _heatAlertThreshold, _startupCheck, note });
            return group;
        }

        private GroupBox BuildToolsGroup()
        {
            GroupBox group = NewGroup("記録・ツール", 310, 187);
            _reportButton = NewButton("HTML＋CSVレポート保存", 14, 28, 276, Color.FromArgb(42, 70, 94), TextPrimary);
            _reportButton.Enabled = false;
            _reportButton.Click += SaveReportClicked;
            _repairSensorButton = NewButton("温度取得を再検出・修復", 14, 67, 276, Color.FromArgb(91, 73, 35), TextPrimary);
            _repairSensorButton.Click += RepairSensorAccess;
            Button sensors = NewButton("検出センサー一覧", 14, 106, 133, Color.FromArgb(42, 55, 75), TextPrimary);
            sensors.Click += delegate { ShowSensorList(); };
            Button guide = NewButton("安全な使い方", 157, 106, 133, Color.FromArgb(42, 55, 75), TextPrimary);
            guide.Click += delegate { ShowSafetyGuide(); };
            Button folder = NewButton("レポート保存先を開く", 14, 145, 276, Color.FromArgb(42, 55, 75), TextPrimary);
            folder.Click += delegate
            {
                try { Process.Start(ReportWriter.ResolveReportDirectory()); }
                catch (Exception ex) { MessageBox.Show(ex.Message, "保存先", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            };
            group.Controls.AddRange(new Control[] { _reportButton, _repairSensorButton, sensors, guide, folder });
            return group;
        }

        private GroupBox NewGroup(string text, int width, int height)
        {
            return new GroupBox
            {
                Text = text,
                Width = width,
                Height = height,
                ForeColor = TextPrimary,
                BackColor = PanelBackground,
                Margin = new Padding(0, 0, 0, 10),
                Font = new Font("Yu Gothic UI", 9F, FontStyle.Bold)
            };
        }

        private Label SmallLabel(string text, int left, int top)
        {
            // Keep fixed-position labels clear of the input controls that begin at X=112.
            return new Label { Text = text, Left = left, Top = top, Width = 94, Height = 24, ForeColor = TextSecondary, Font = new Font("Yu Gothic UI", 9F) };
        }

        private static Button NewButton(string text, int left, int top, int width, Color back, Color fore)
        {
            return new Button
            {
                Text = text,
                Left = left,
                Top = top,
                Width = width,
                Height = 32,
                FlatStyle = FlatStyle.Flat,
                BackColor = back,
                ForeColor = fore,
                Font = new Font("Yu Gothic UI", 9F, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
        }
    }
}
