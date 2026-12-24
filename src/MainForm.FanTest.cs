using System;
using System.Diagnostics;
using System.Media;
using System.Windows.Forms;

namespace Mknk.LaptopFanChecker
{
    public sealed partial class MainForm
    {
        private readonly CpuStressRunner _stress = new CpuStressRunner();
        private readonly Stopwatch _testClock = new Stopwatch();
        private FanTestSession _test;
        private EvaluationResult _evaluation;
        private string _testSensorReport;
        private bool _startingTest;

        private bool IsTestActive()
        {
            return _test != null && _test.IsActive;
        }

        private void StartTestClicked(object sender, EventArgs e)
        {
            if (_startingTest || _closing || !_timer.Enabled) return;
            _startingTest = true;
            try { PrepareAndStartTest(); }
            finally
            {
                _startingTest = false;
                _boostPolicy.ShouldRun(DateTime.UtcNow, null, _settings.SmartBoostEnabled, true);
            }
        }

        private void PrepareAndStartTest()
        {
            if (BoostIsRunning)
            {
                _statusLabel.Text = "メモリ整理の完了後にテストを開始できます。";
                return;
            }
            if (IsTestActive())
                return;
            if (_lastSnapshot == null || !_lastSnapshot.HasCompleteTemperature)
            {
                MessageBox.Show("CPU温度の取得が不十分なため、安全な負荷テストを開始できません。\r\n［温度取得を再検出・修復］を実行し、必要な場合はPCを再起動してください。", "温度センサーが必要です", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            bool directTemperatureConfirmed = _lastSnapshot.TemperatureIsCpuDirect;
            if (!directTemperatureConfirmed)
            {
                TestDurations durations = SelectedDurations();
                string message = String.Format(
                    "ACPI温度を使用するため、CPU直結温度に比べて保護停止の精度が下がります。\r\n\r\n" +
                    "検査時間は合計{0}秒です。うち{1}秒間のCPU負荷設定は{2}%です。\r\nこの設定で検査を実行しますか？",
                    durations.TotalSeconds, durations.LoadSeconds, SelectedLoadPercent());
                DialogResult acpi = MessageBox.Show(message, "間接温度センサー", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (acpi != DialogResult.Yes)
                    return;
            }

            if ((SystemInformation.PowerStatus.BatteryChargeStatus & BatteryChargeStatus.NoSystemBattery) == 0 &&
                SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline)
            {
                DialogResult battery = MessageBox.Show("ACアダプターが接続されていません。バッテリー時は性能制限で判定が不正確になります。\r\n続行しますか？", "AC接続を推奨", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (battery != DialogResult.Yes)
                    return;
            }

            // The sensor timer continues to run while the confirmation is open.
            while (_lastSnapshot != null && _lastSnapshot.HasCompleteTemperature)
            {
                SensorSnapshot shown = _lastSnapshot;
                DialogResult prepared = MessageBox.Show(
                    "開始前の確認\r\n\r\n" + PowerMetrics.Preflight(shown.PowerMode, shown.DynamicPl1W) +
                    "\r\n\r\n・機種に合った向きで安定した場所へ設置する\r\n・吸気口と排気口を塞がない\r\n・HWiNFO等の他のセンサー監視ソフトを閉じる\r\n・異臭、煙、膨張バッテリーがあるPCでは実行しない\r\n\r\n" +
                    (_demoMode ? "デモ用の測定値で検査を再現します。続行しますか？" : "CPUへ設定した負荷を掛けます。続行しますか？"),
                    "安全確認", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (prepared != DialogResult.Yes) return;
                if (!PowerMetrics.RequiresReconfirmation(shown, _lastSnapshot)) break;
            }

            // Modal confirmations keep the sensor timer running. Recheck its latest result.
            if (_closing || !_timer.Enabled || _lastSnapshot == null || !_lastSnapshot.HasCompleteTemperature ||
                (directTemperatureConfirmed && !_lastSnapshot.TemperatureIsCpuDirect))
            {
                _statusLabel.Text = "温度センサーが変化したため開始できません。再検出後にやり直してください。";
                return;
            }

            BeginTest();
        }

        private void BeginTest()
        {
            _test = new FanTestSession(_lastSnapshot, SelectedDurations(), SelectedLoadPercent(), (double)_safetyCutoff.Value);
            _testClock.Restart();
            _monitoring.ResetHeatHistory();
            _evaluation = null;
            _testSensorReport = null;
            _airflowCheck.Checked = false;
            _noiseCheck.Checked = false;
            ApplyTestPhase();
        }

        private void RecordTestSample(SensorSnapshot snapshot, double elapsedSeconds)
        {
            TestPhase previous = _test.Phase;
            _test.Record(snapshot, elapsedSeconds);
            if (_test.Phase != previous)
                ApplyTestPhase();
            else
                RefreshTestProgress();
        }

        private void AbortTest()
        {
            if (!IsTestActive()) return;
            _test.Abort();
            ApplyTestPhase();
        }

        internal void StopForSensorLoss()
        {
            if (IsTestActive())
                RecordTestSample(null, _testClock.Elapsed.TotalSeconds);
        }

        private void ApplyTestPhase()
        {
            TestPhase phase = _test.Phase;
            // Stop workers before any UI updates, reader callbacks or modal notifications.
            if (phase != TestPhase.Load) _stress.Stop();
            if (!_test.IsActive)
            {
                _testClock.Stop();
                // Capture the last reading before the reader returns to monitoring.
                _testSensorReport = ReadSensorReport();
            }

            try { _reader.SetTestPhase(phase); }
            catch (Exception ex)
            {
                if (_test.IsActive) throw;
                _statusLabel.Text = "センサーへの終了通知に失敗しました。 " + ex.Message;
            }

            if (phase == TestPhase.Idle)
            {
                SetTestControls(true);
                SetResultDisplay(VerdictLevel.Unknown, "待機温度を測定中", "まず無負荷状態を記録します。負荷工程は自動で始まります。", "テスト中は吸排気口を塞がないでください。");
            }
            else if (phase == TestPhase.Load)
            {
                if (!_demoMode)
                {
                    FanTestSession run = _test;
                    _stress.Start(run.LoadPercent, run.LoadSeconds,
                        () => run.IsSamplingCurrent(_testClock.Elapsed.TotalSeconds));
                    run.RecordWorkerCount(_stress.WorkerCount);
                }
                SetResultDisplay(VerdictLevel.Unknown, "CPU負荷中", "動的PL1・CPU消費電力と、温度・ファン回転数の変化を記録しています。", "設定温度へ達すると負荷を即時停止します。");
            }
            else if (phase == TestPhase.Cooldown)
            {
                SetResultDisplay(VerdictLevel.Unknown, "冷却応答を測定中", "負荷を停止し、温度低下とファン減速を記録しています。", "冷却工程が終わるまでPCを同じ場所に置いてください。");
            }
            else
            {
                SetTestControls(false);
                Reevaluate();
            }
            RefreshTestProgress();

            if (phase == TestPhase.Complete)
                _trayIcon.ShowBalloonTip(5000, "CPUファンテスト完了", _evaluation.Verdict, ToToolTipIcon(_evaluation.Level));
            else if (phase == TestPhase.SamplingInterrupted || phase == TestPhase.TemperatureIncomplete)
                _trayIcon.ShowBalloonTip(5000, _evaluation.Verdict, _evaluation.RecommendedAction, ToolTipIcon.Warning);
            else if (phase == TestPhase.SafetyStop)
            {
                UpdateMetrics(_lastSnapshot);
                ShowSafetyStop(_test.Samples[_test.Samples.Count - 1].TemperatureC.Value);
            }
        }

        private void ShowSafetyStop(double temperature)
        {
            SystemSounds.Hand.Play();
            _trayIcon.ShowBalloonTip(10000, "高温保護停止", String.Format("CPU温度 {0:0.0}℃。負荷を停止しました。", temperature), ToolTipIcon.Error);
            MessageBox.Show(String.Format("CPU温度が {0:0.0}℃ に達したため、負荷を自動停止しました。\r\nPCが冷えるまで待ち、冷却系を点検してください。", temperature), "高温保護停止", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        private void Reevaluate()
        {
            _evaluation = _test.Evaluate(_airflowCheck.Checked, _noiseCheck.Checked, _reader.Profile.CpuLogicalProcessorCount);
            ShowCurrentResult();
        }

        private void ObservationChanged(object sender, EventArgs e)
        {
            if (_evaluation != null && !IsTestActive())
                Reevaluate();
        }

        private void SetTestControls(bool active)
        {
            _startButton.Enabled = !active;
            _stopButton.Enabled = active;
            _reportButton.Enabled = !active && _test.Samples.Count > 0;
            _presetCombo.Enabled = !active;
            _loadCombo.Enabled = !active;
            _safetyCutoff.Enabled = !active;
            // Startup registration waits for Windows on the same thread as the sensor timer.
            _startupCheck.Enabled = !active && !_demoMode;
            _repairSensorButton.Enabled = !active;
            UpdateMonitorCard();
        }

        private void RefreshTestProgress()
        {
            _chart.SetSamples(_test.Samples);
            TestPhase phase = _test.Phase;
            _phaseLabel.Text = "状態：" + ReportWriter.PhaseName(phase);
            int seconds = Math.Min(_test.TotalSeconds, (int)_testClock.Elapsed.TotalSeconds);
            _progress.Value = phase == TestPhase.Complete ? 100 : seconds * 100 / _test.TotalSeconds;
            if (!_test.IsActive)
            {
                _countdownLabel.Text = phase == TestPhase.Complete ? "完了" : phase == TestPhase.Aborted ? "中断" : "停止";
                return;
            }
            _countdownLabel.Text = (_test.TotalSeconds - seconds) + " 秒";
        }

        private TestDurations SelectedDurations()
        {
            if (_presetCombo.SelectedIndex == 0) return TestDurations.Quick();
            if (_presetCombo.SelectedIndex == 2) return TestDurations.Thorough();
            return TestDurations.Standard();
        }

        private int SelectedLoadPercent()
        {
            if (_loadCombo.SelectedIndex == 0) return 70;
            if (_loadCombo.SelectedIndex == 2) return 90;
            return 80;
        }

        private SavedReport SaveTestReport()
        {
            return ReportWriter.Save(_reader.Profile, _test.Samples, _evaluation,
                _airflowCheck.Checked, _noiseCheck.Checked, _testSensorReport);
        }

        private void SaveReportClicked(object sender, EventArgs e)
        {
            if (IsTestActive() || _evaluation == null || _test.Samples.Count == 0)
                return;
            SavedReport saved;
            try { saved = SaveTestReport(); }
            catch (Exception ex)
            {
                MessageBox.Show("レポートを保存できませんでした。\r\n" + ex.Message, "保存エラー", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            _statusLabel.Text = "レポート保存: " + saved.HtmlPath;
            DialogResult open = MessageBox.Show("HTMLレポートとCSVログを保存しました。\r\n\r\n" + saved.HtmlPath + "\r\n\r\nレポートを開きますか？", "保存完了", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
            if (open != DialogResult.Yes) return;
            try { Process.Start(saved.HtmlPath); }
            catch (Exception ex)
            {
                MessageBox.Show("保存済みのレポートを開けませんでした。\r\n" + saved.HtmlPath + "\r\n" + ex.Message,
                    "レポートを開く", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
    }
}
