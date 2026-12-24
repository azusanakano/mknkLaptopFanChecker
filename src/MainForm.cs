using System;
using System.Drawing;
using System.Media;
using System.Windows.Forms;

namespace Mknk.LaptopFanChecker
{
    public sealed partial class MainForm : Form
    {
        private readonly ISensorReader _reader;
        private readonly bool _startupMonitorMode;
        private readonly bool _demoMode;
        private readonly MonitoringSession _monitoring = new MonitoringSession();
        private readonly AppSettings _settings;
        private readonly Timer _timer;
        private readonly NotifyIcon _trayIcon;
        private readonly Icon _applicationIcon;

        private bool _closing;
        private SensorSnapshot _lastSnapshot;
        private string _alertLogStatus;
        private bool _allowExit;
        private bool _initializingStartup;
        private bool _shownTrayHint;

        public MainForm(ISensorReader reader, bool startupMonitorMode, bool demoMode)
        {
            _reader = reader;
            _startupMonitorMode = startupMonitorMode;
            _demoMode = demoMode;
            _settings = AppSettings.Load();

            Text = AppInfo.ProductName + " " + AppInfo.VersionLabel + (_demoMode ? " [デモ]" : "");
            _applicationIcon = LoadApplicationIcon();
            Icon = (Icon)_applicationIcon.Clone();
            BackColor = WindowBackground;
            ForeColor = TextPrimary;
            Font = new Font("Yu Gothic UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            MinimumSize = new Size(1040, 700);
            Size = new Size(1450, 1100);
            StartPosition = FormStartPosition.CenterScreen;

            BuildInterface();
            _trayIcon = BuildTrayIcon();
            _timer = new Timer { Interval = 1000 };
            _timer.Tick += TimerTick;

            Shown += OnShown;
            Resize += OnResize;
            FormClosing += OnFormClosing;
        }

        private NotifyIcon BuildTrayIcon()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add("画面を開く", null, delegate { ShowFromTray(); });
            menu.Items.Add("最前面表示", null, delegate { ShowMetricOverlay(); });
            menu.Items.Add("CPUファンテスト", null, delegate { ShowFromTray(rememberMode: false); StartTestClicked(this, EventArgs.Empty); });
            AddUpdateMenu(menu);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("終了", null, delegate { ExitApplication(); });
            NotifyIcon icon = new NotifyIcon
            {
                Icon = _applicationIcon,
                Text = "ネコシステム社 CPUファン監視 " + AppInfo.VersionLabel,
                ContextMenuStrip = menu,
                Visible = true
            };
            icon.DoubleClick += delegate { ShowFromTray(); };
            return icon;
        }

        private void OnShown(object sender, EventArgs e)
        {
            if (!_demoMode && AppPaths.PortableExecutable != null)
            {
                try { PendingUpdate.CleanupPrevious(AppPaths.PortableExecutable, PortableHost.InitialHash); }
                catch (Exception) { /* A locked backup must never prevent monitoring. */ }
            }
            bool startupEnabled = !_demoMode && StartupTaskManager.IsEnabled();
            string startupRepairError = null;
            if (startupEnabled && !_startupMonitorMode)
                startupRepairError = StartupTaskManager.Enable();

            SetStartupChecked(startupEnabled && startupRepairError == null);
            _startupCheck.Enabled = !_demoMode;

            if (startupRepairError != null)
            {
                MessageBox.Show(
                    "登録済みの自動起動を現在のアプリ保存場所へ更新できませんでした。\r\n\r\n" + startupRepairError +
                    "\r\n\r\n［Windowsログイン時に自動起動］をもう一度有効にしてください。",
                    "自動起動の修復が必要です",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }

            if (_settings.MetricOverlayEnabled)
                ShowMetricOverlay();

            if (_startupMonitorMode)
                BeginInvoke(new Action(StartMonitoring));
            else
                StartMonitoring();
        }

        private void StartMonitoring()
        {
            if (_closing) return;
            // Establish the startup view first. A critical first sample may need to reopen it.
            if (_startupMonitorMode && _metricOverlay == null)
            {
                WindowState = FormWindowState.Minimized;
                MinimizeToTray(false);
            }

            _timer.Start();
            HeatAlert alert = RefreshSensors();
            if (!_startupMonitorMode || alert != null || !_settings.HeatMonitoringEnabled) return;

            bool available = _lastSnapshot != null && _lastSnapshot.HasCompleteTemperature;
            _trayIcon.ShowBalloonTip(
                5000,
                available ? "CPU温度監視を開始" : "CPU温度の監視に制限があります",
                available
                    ? "異常発熱の監視を開始しました。負荷テストは実行しません。"
                    : "自動監視は起動しましたが、温度の取得が不十分です。ドライバーとセンサー一覧を確認してください。",
                available ? ToolTipIcon.Info : ToolTipIcon.Warning);
        }

        private void TimerTick(object sender, EventArgs e)
        {
            RefreshSensors();
            UpdateTick();
        }

        private HeatAlert RefreshSensors()
        {
            UpdateSmartBoost();
            return PollSensors(reload: false);
        }

        private HeatAlert PollSensors(bool reload)
        {
            HeatAlert notification = ReadAndRecordSensors(reload);
            if (notification != null) HandleHeatAlert(notification, _lastSnapshot);
            return notification;
        }

        private HeatAlert ReadAndRecordSensors(bool reload)
        {
            SensorSnapshot snapshot;
            try
            {
                if (reload) _reader.Reload();
                snapshot = _reader.Read();
            }
            catch (Exception ex)
            {
                _statusLabel.Text = "センサー取得エラー: " + ex.Message;
                RecordSensorReading(new SensorSnapshot(), reload);
                // A failed read is not evidence that the driver needs installation.
                if (reload) throw;
                return null;
            }

            if (snapshot == null)
                _statusLabel.Text = "センサー情報を取得できません。";
            else
                _statusLabel.Text = String.IsNullOrWhiteSpace(snapshot.Error)
                    ? "センサー更新: " + snapshot.Timestamp.ToString("HH:mm:ss")
                    : "注意: " + snapshot.Error;
            return RecordSensorReading(snapshot ?? new SensorSnapshot(), reload);
        }

        private HeatAlert RecordSensorReading(SensorSnapshot snapshot, bool reload)
        {
            _lastSnapshot = snapshot;
            HeatAlert notification = null;
            if (IsTestActive())
                RecordTestSample(snapshot, _testClock.Elapsed.TotalSeconds);
            else
            {
                HeatAlert previous = _monitoring.CurrentAlert;
                notification = _monitoring.Record(snapshot, _settings, reload);
                HeatAlert active = _monitoring.CurrentAlert;
                if (active == null || previous == null || previous.Kind != active.Kind)
                    _alertLogStatus = null;

                // Keep the test chart while the live warning temporarily takes priority.
                if (_test == null) _chart.SetSamples(_monitoring.Samples);
                ShowCurrentResult();
            }

            UpdateMetrics(_lastSnapshot);
            return notification;
        }

        private void ShowCurrentResult()
        {
            if (IsTestActive()) return;
            HeatAlert active = _monitoring.CurrentAlert;
            if (active != null)
                SetResultDisplay(active.Critical ? VerdictLevel.Suspect : VerdictLevel.Caution, active.Title, active.Message,
                    _alertLogStatus ?? "同じ種類の通知と記録を一時的に抑制しています。");
            else if (_evaluation != null)
                SetResultDisplay(_evaluation.Level, _evaluation.Verdict, _evaluation.Basis,
                    _evaluation.Limitation + "  推奨: " + _evaluation.RecommendedAction);
            else
                ShowMonitoringStatus(_lastSnapshot);
        }

        private void ShowMonitoringStatus(SensorSnapshot snapshot)
        {
            if (snapshot != null && !snapshot.HasCompleteTemperature)
            {
                string reason = String.IsNullOrWhiteSpace(snapshot.TemperatureFailureReason)
                    ? "CPU温度センサーを取得できません。"
                    : snapshot.TemperatureFailureReason;
                string title = snapshot.HasUsableTemperature ? "CPU温度を一部しか取得できません" : "CPU温度を取得できません";
                SetResultDisplay(VerdictLevel.Caution, title, reason,
                    "［温度取得を再検出・修復］を実行し、必要な場合はPCを再起動してください。");
                return;
            }

            bool enabled = _settings.HeatMonitoringEnabled;
            SetResultDisplay(VerdictLevel.Unknown, enabled ? "常時監視中" : "異常発熱の通知は停止中",
                enabled ? "CPU温度を監視しています。自動テストを実行すると、ファン応答を判定します。"
                        : "測定値は表示します。異常発熱の通知と記録は行いません。",
                "CPUファンのRPMが未特定の場合は、温度から間接判定します。");
        }

        private void HandleHeatAlert(HeatAlert alert, SensorSnapshot snapshot)
        {
            string path = String.Empty;
            try { path = HeatAlertLogger.Append(alert, snapshot, _reader.Profile); }
            catch (Exception ex) { _statusLabel.Text = "発熱警告ログの保存失敗: " + ex.Message; }
            _alertLogStatus = "検知ログ: " + (String.IsNullOrWhiteSpace(path) ? "保存できませんでした" : path);
            _resultLimit.Text = _alertLogStatus;
            SystemSounds.Exclamation.Play();
            _trayIcon.ShowBalloonTip(10000, alert.Title, alert.Message, alert.Critical ? ToolTipIcon.Error : ToolTipIcon.Warning);
            if (alert.Critical && _settings.ShowWindowOnCriticalAlert)
                ShowFromTray(rememberMode: false);
        }

        private void SetStartupChecked(bool enabled)
        {
            _initializingStartup = true;
            try { _startupCheck.Checked = enabled; }
            finally { _initializingStartup = false; }
        }

        private void StartupCheckChanged(object sender, EventArgs e)
        {
            if (_initializingStartup || _demoMode)
                return;
            if (_startupCheck.Checked && (_lastSnapshot == null || !_lastSnapshot.HasCompleteTemperature))
            {
                DialogResult register = MessageBox.Show(
                    "現在はCPU温度の取得が不十分です。\r\nドライバー修復やPC再起動後に取得できる場合があります。\r\n\r\n自動起動だけ先に登録しますか？",
                    "CPU温度の監視に制限があります", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (register != DialogResult.Yes)
                {
                    SetStartupChecked(false);
                    return;
                }
            }
            _startupCheck.Enabled = false;
            string error = _startupCheck.Checked
                ? StartupTaskManager.Enable()
                : StartupTaskManager.Disable();
            _startupCheck.Enabled = true;
            if (error != null)
            {
                SetStartupChecked(StartupTaskManager.IsEnabled());
                MessageBox.Show(error, "自動起動設定", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            else
            {
                _statusLabel.Text = _startupCheck.Checked
                    ? "Windowsログイン時の自動監視を有効にしました。"
                    : "Windowsログイン時の自動監視を無効にしました。";
            }
        }

        private void UpdateMetrics(SensorSnapshot snapshot)
        {
            snapshot = snapshot ?? new SensorSnapshot();
            _cpuMetricCards.UpdateValues(snapshot, _settings);
            UpdateOverlayMetrics(snapshot);
            _sourceLabel.Text = snapshot.SensorSource;
            UpdatePowerLabel(snapshot.PowerMode, snapshot.DynamicPl1W, snapshot.CpuPackagePowerW);
            UpdateMonitorCard();
        }

        private void UpdatePowerLabel(WindowsPowerMode? mode, double? pl1, double? power)
        {
            _powerLabel.Text = "電源モード　" + PowerMetrics.FormatMode(mode) +
                "      動的PL1　" + PowerMetrics.FormatWatts(pl1) + "      CPU消費電力　" + PowerMetrics.FormatWatts(power);
            _powerLabel.ForeColor = PowerMetrics.NeedsPowerCheck(mode, pl1) ? Amber : TextPrimary;
        }

        private void UpdateMonitorCard()
        {
            if (_monitorValue == null)
                return;
            bool temperatureAvailable = _lastSnapshot != null && _lastSnapshot.HasCompleteTemperature;
            if (IsTestActive())
            {
                _monitorValue.Text = "検査中";
                _monitorValue.ForeColor = Accent;
                _monitorDetail.Text = String.Format("保護停止 {0:0}℃", _test.SafetyCutoffC);
            }
            else if (_settings.HeatMonitoringEnabled && !temperatureAvailable)
            {
                bool partial = _lastSnapshot != null && _lastSnapshot.HasUsableTemperature;
                _monitorValue.Text = partial ? "監視制限" : "監視不可";
                _monitorValue.ForeColor = Amber;
                _monitorDetail.Text = partial ? "CPU温度の一部が未取得" : "CPU温度センサー未検出";
            }
            else
            {
                _monitorValue.Text = _settings.HeatMonitoringEnabled ? "監視中" : "停止中";
                _monitorValue.ForeColor = _settings.HeatMonitoringEnabled ? Green : TextSecondary;
                _monitorDetail.Text = _settings.HeatMonitoringEnabled
                    ? String.Format("上限 {0:0}℃ / 持続 {1:0}℃", _settings.AbsoluteAlertC, _settings.SustainedAlertC)
                    : "通知・記録は行いません";
            }
        }

        private void SetResultDisplay(VerdictLevel level, string title, string basis, string limitation)
        {
            Color color = level == VerdictLevel.Normal ? Green : level == VerdictLevel.Caution ? Amber : level == VerdictLevel.Suspect ? Red : Accent;
            _resultPanel.BackColor = Color.FromArgb(
                Math.Min(255, PanelBackground.R + color.R / 18),
                Math.Min(255, PanelBackground.G + color.G / 18),
                Math.Min(255, PanelBackground.B + color.B / 18));
            _resultTitle.ForeColor = color;
            _resultTitle.Text = title;
            _resultBasis.Text = basis;
            _resultLimit.Text = limitation;
        }

        private void RepairSensorAccess(object sender, EventArgs e)
        {
            if (IsTestActive())
            {
                MessageBox.Show("自動CPUファンテストを停止してから実行してください。", "センサー修復", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            _repairSensorButton.Enabled = false;
            _timer.Stop();
            bool checkedDriver = false;
            bool driverReady = false;
            try
            {
                PollSensors(reload: true);
                DriverAction action = SensorDiagnostics.ManualDriverAction(_lastSnapshot, _demoMode);
                if (action != DriverAction.None)
                {
                    checkedDriver = true;
                    driverReady = SensorDriverManager.OfferInstallOrUpdate(false, action == DriverAction.Repair);
                    PollSensors(reload: true);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("センサーの再初期化に失敗しました。\r\n" + ex.Message, "センサー修復エラー", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            finally
            {
                _repairSensorButton.Enabled = true;
                if (!_closing) _timer.Start();
            }

            if (_closing || _monitoring.CurrentAlert != null) return;
            if (_lastSnapshot.HasCompleteTemperature)
            {
                MessageBox.Show("CPU温度を取得できました。", driverReady ? "修復完了" : "再検出完了",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            string reason = String.IsNullOrWhiteSpace(_lastSnapshot.TemperatureFailureReason)
                ? "CPU温度センサーはまだ検出されていません。"
                : _lastSnapshot.TemperatureFailureReason;
            if (checkedDriver && !_lastSnapshot.LowLevelDriverLoaded)
                reason += driverReady ? "\r\n\r\nドライバーを有効にするため、PCを再起動してください。"
                                      : "\r\n\r\nドライバーの導入・更新・修復は完了していません。";
            MessageBox.Show(
                reason + "\r\n［検出センサー一覧］で取得状況を確認してください。",
                "CPU温度の取得確認", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private string ReadSensorReport()
        {
            try
            {
                string report = _reader.GetRawSensorReport();
                if (!String.IsNullOrWhiteSpace(report)) return report;
            }
            catch (Exception)
            {
                // Diagnostic details are optional. Keep the measured data and verdict available.
            }
            return SensorDiagnostics.ReportUnavailable;
        }

        private void ShowSensorList()
        {
            string report = ReadSensorReport();
            using (Form dialog = new Form
            {
                Text = "検出センサー一覧",
                Size = new Size(850, 600),
                StartPosition = FormStartPosition.CenterParent,
                BackColor = WindowBackground,
                ForeColor = TextPrimary,
                Font = Font
            })
            {
                TextBox text = new TextBox
                {
                    Dock = DockStyle.Fill,
                    Multiline = true,
                    ScrollBars = ScrollBars.Both,
                    ReadOnly = true,
                    WordWrap = false,
                    BackColor = Color.FromArgb(9, 14, 23),
                    ForeColor = TextPrimary,
                    Font = new Font("Consolas", 9F),
                    Text = report
                };
                Button copy = new Button { Dock = DockStyle.Bottom, Height = 38, Text = "クリップボードへコピー" };
                copy.Click += delegate { try { Clipboard.SetText(report); } catch { } };
                dialog.Controls.Add(text);
                dialog.Controls.Add(copy);
                dialog.ShowDialog(this);
            }
        }

        private void ShowSafetyGuide()
        {
            MessageBox.Show(
                "安全な検査条件\r\n\r\n1. 安定した電源へ接続し、吸排気を確保して設置する\r\n2. 吸排気口を塞がず、他の監視ソフトを終了する\r\n3. 異臭・煙・液体跡・膨張バッテリーがあれば負荷テストしない\r\n4. 高温停止後は十分に冷えるまで再実行しない\r\n5. RPM未特定なら排気と作動音を人が確認する\r\n\r\n本アプリはファン制御値、BIOS、電源設定を書き換えません。自動起動時は監視のみで、CPU負荷を掛けません。",
                "安全な使い方", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private bool SaveSettingsSafely()
        {
            try { _settings.Save(); return true; }
            catch (Exception ex) { _statusLabel.Text = "設定保存エラー: " + ex.Message; return false; }
        }

        private void ShowFromTray(bool rememberMode = true)
        {
            ShowMainWindow(CloseMetricOverlay());
            if (rememberMode)
                RememberMetricOverlay(false);
        }

        private void ShowMainWindow(bool keepWindowState)
        {
            ShowInTaskbar = true;
            Show();
            if (!keepWindowState || WindowState == FormWindowState.Minimized)
                WindowState = FormWindowState.Normal;
            Activate();
        }

        private void OnResize(object sender, EventArgs e)
        {
            if (WindowState == FormWindowState.Minimized)
                MinimizeToTray(!_startupMonitorMode);
        }

        private void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            if (!_allowExit && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                MinimizeToTray(true);
                return;
            }
            _closing = true;
            StopUpdateCheck(e.CloseReason);
            _timer.Stop();
            _timer.Dispose();
            _stress.Dispose();
            CloseMetricOverlay();
            _memoryPressureMonitor.Dispose();
            if (_boostCancellation != null)
                _boostCancellation.Cancel();
            _trayIcon.Visible = false;
            _trayIcon.ContextMenuStrip.Dispose();
            _trayIcon.Dispose();
            _applicationIcon.Dispose();
        }

        private void MinimizeToTray(bool showHint)
        {
            Hide();
            ShowInTaskbar = false;
            if (showHint && !_shownTrayHint)
            {
                _trayIcon.ShowBalloonTip(3500, "タスクトレイで常駐中", "画面を閉じても監視を継続します。終了するには、トレイメニューの「終了」を選んでください。", ToolTipIcon.Info);
                _shownTrayHint = true;
            }
        }

        private void ExitApplication()
        {
            _allowExit = true;
            Close();
        }

        private static ToolTipIcon ToToolTipIcon(VerdictLevel level)
        {
            if (level == VerdictLevel.Suspect) return ToolTipIcon.Error;
            if (level == VerdictLevel.Caution) return ToolTipIcon.Warning;
            return ToolTipIcon.Info;
        }

        private static Icon LoadApplicationIcon()
        {
            try
            {
                using (Icon extracted = Icon.ExtractAssociatedIcon(Application.ExecutablePath))
                {
                    if (extracted != null)
                        return (Icon)extracted.Clone();
                }
            }
            catch
            {
                // 埋め込みアイコンを取得できない環境ではWindows標準アイコンへ退避します。
            }
            return (Icon)SystemIcons.Application.Clone();
        }
    }
}
