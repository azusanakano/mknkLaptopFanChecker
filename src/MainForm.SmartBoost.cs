using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Mknk.LaptopFanChecker
{
    public sealed partial class MainForm
    {
        private SmartBoostPolicy _boostPolicy;
        private readonly MemoryPressureMonitor _memoryPressureMonitor = new MemoryPressureMonitor();
        private Task<MemoryBoostResult> _boostTask;
        private CancellationTokenSource _boostCancellation;
        private readonly Stopwatch _sinceMemoryCheck = new Stopwatch();
        private Label _memoryLabel;
        private Label _memoryPressureLabel;
        private Label _boostStatusLabel;
        private CheckBox _boostEnabledCheck;
        private bool _waitingForTest;

        private Control BuildSmartBoostGroup()
        {
            _boostPolicy = new SmartBoostPolicy(_settings.LastSmartBoostAttemptUtc);
            GroupBox group = NewGroup("スマートブースト（メモリ）", 310, 200);
            _boostEnabledCheck = new CheckBox
            {
                Left = 14, Top = 25, Width = 278, Height = 26,
                Text = "メモリ整理を自動実行", ForeColor = TextPrimary,
                Checked = !_demoMode && _settings.SmartBoostEnabled, Enabled = !_demoMode
            };
            _boostEnabledCheck.CheckedChanged += delegate
            {
                _settings.SmartBoostEnabled = _boostEnabledCheck.Checked;
                if (!_settings.SmartBoostEnabled && _boostCancellation != null)
                    _boostCancellation.Cancel();
                _boostPolicy.OnEnabledChanged(_settings.SmartBoostEnabled);
                _boostStatusLabel.Text = _settings.SmartBoostEnabled ? "Windowsのメモリ不足を監視中" : "自動実行OFF";
                if (!_settings.SmartBoostEnabled)
                    _memoryPressureLabel.Text = "メモリ状態: 自動監視OFF";
                SaveSettingsSafely();
                if (_settings.SmartBoostEnabled)
                    UpdateSmartBoost();
            };
            _memoryLabel = new Label { Left = 14, Top = 54, Width = 278, Height = 22, ForeColor = Accent, Text = "メモリ使用率: 確認中" };
            _memoryPressureLabel = new Label
            {
                Left = 14, Top = 77, Width = 278, Height = 22, ForeColor = TextPrimary,
                Text = _demoMode ? "メモリ状態: デモ表示" : (_settings.SmartBoostEnabled ? "メモリ状態: 確認中" : "メモリ状態: 自動監視OFF")
            };
            _boostStatusLabel = new Label
            {
                Left = 14, Top = 101, Width = 278, Height = 36, ForeColor = TextPrimary,
                Text = _demoMode ? "デモでは実行しません" : (_settings.SmartBoostEnabled ? "Windowsのメモリ不足を監視中" : "自動実行OFF"), AutoEllipsis = true
            };
            Label note = new Label
            {
                Left = 14, Top = 141, Width = 278, Height = 48, ForeColor = TextSecondary,
                Font = new Font("Yu Gothic UI", 8.5F),
                Text = "ON時に即実行／以後は不足が30秒継続時。\r\n自動再実行は30分間隔・ファンテスト中は待機。\r\n整理後、一時的に動作が遅くなる場合があります。"
            };
            group.Controls.AddRange(new Control[] { _boostEnabledCheck, _memoryLabel, _memoryPressureLabel, _boostStatusLabel, note });
            return group;
        }

        // Keep ownership until the UI thread consumes the result and disposes its token.
        private bool BoostIsRunning { get { return _boostTask != null; } }

        private void FinishCompletedBoost()
        {
            if (_boostTask == null || !_boostTask.IsCompleted) return;
            try
            {
                MemoryBoostResult result = _boostTask.GetAwaiter().GetResult();
                string usage = result.Before != null && result.After != null
                    ? String.Format(" / 使用率 {0:0}% → {1:0}%", result.Before.UsedPercent, result.After.UsedPercent) : String.Empty;
                _boostStatusLabel.Text = DateTime.Now.ToString("HH:mm") +
                    (result.Cancelled ? " 中止" : " 整理 " + result.TrimmedProcesses + "件") + usage;
            }
            catch (OperationCanceledException) { _boostStatusLabel.Text = "メモリ整理を中止しました。"; }
            catch (Exception ex) { _boostStatusLabel.Text = "メモリ整理を完了できません: " + ex.Message; }
            finally
            {
                _boostTask = null;
                _boostCancellation.Dispose();
                _boostCancellation = null;
                _startButton.Enabled = !IsTestActive();
            }
        }

        private void UpdateSmartBoost()
        {
            if (_closing || _memoryLabel == null) return;
            FinishCompletedBoost();
            if (_sinceMemoryCheck.IsRunning && _sinceMemoryCheck.Elapsed.TotalSeconds < 5 && !_boostPolicy.HasPendingImmediateRun)
                return;
            _sinceMemoryCheck.Restart();
            DateTime nowUtc = DateTime.UtcNow;
            bool? lowMemory = RefreshMemoryReadings();
            bool testing = _startingTest || IsTestActive();
            if (_settings.SmartBoostEnabled && testing && !_demoMode)
            {
                _waitingForTest = true;
                _boostStatusLabel.Text = "ファンテスト中のため待機";
            }
            else if (_settings.SmartBoostEnabled && BoostIsRunning && _boostPolicy.HasPendingImmediateRun)
                _boostStatusLabel.Text = "実行中の整理が完了したら実行します。";
            else if (_waitingForTest)
            {
                _waitingForTest = false;
                _boostStatusLabel.Text = _settings.SmartBoostEnabled ? "Windowsのメモリ不足を監視中" : "自動実行OFF";
            }

            bool blocked = _demoMode || testing || BoostIsRunning;
            if (_boostPolicy.ShouldRun(nowUtc, lowMemory, _settings.SmartBoostEnabled, blocked))
                StartSmartBoost();
        }

        private bool? RefreshMemoryReadings()
        {
            MemoryReading memory = _demoMode
                ? new MemoryReading { TotalBytes = 16UL * 1024 * 1024 * 1024, AvailableBytes = 9UL * 1024 * 1024 * 1024 }
                : MemoryBoost.ReadMemory();
            _memoryLabel.Text = memory == null ? "メモリ使用率: 取得不可" :
                String.Format("メモリ使用率: {0:0}%（{1:0.0} GB中）", memory.UsedPercent, memory.TotalBytes / 1073741824.0);
            bool? lowMemory = !_demoMode && _settings.SmartBoostEnabled ? _memoryPressureMonitor.ReadLowMemory() : null;
            _memoryPressureLabel.Text = _demoMode ? "メモリ状態: デモ表示" : !_settings.SmartBoostEnabled ? "メモリ状態: 自動監視OFF" :
                !lowMemory.HasValue ? "メモリ状態: 取得不可（自動整理は待機）" :
                lowMemory.Value ? "メモリ状態: Windowsが不足を検知" : "メモリ状態: 不足通知なし";
            return lowMemory;
        }

        private void StartSmartBoost()
        {
            _settings.LastSmartBoostAttemptUtc = _boostPolicy.LastAttemptUtc;
            if (!SaveSettingsSafely())
            {
                _boostStatusLabel.Text = "実行時刻を保存できないため、整理を見送りました。";
                return;
            }
            _boostStatusLabel.Text = "バックグラウンドアプリのメモリを整理中…";
            _startButton.Enabled = false;
            _boostCancellation = new CancellationTokenSource();
            CancellationToken token = _boostCancellation.Token;
            _boostTask = Task.Factory.StartNew(() => MemoryBoost.Run(token), token, TaskCreationOptions.None, TaskScheduler.Default);
        }
    }
}
