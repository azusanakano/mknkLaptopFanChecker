using System;
using System.Drawing;
using System.Windows.Forms;

namespace Mknk.LaptopFanChecker
{
    public sealed partial class MainForm
    {
        private MetricOverlayForm _metricOverlay;

        private void ShowMetricOverlay()
        {
            if (_metricOverlay != null)
            {
                _metricOverlay.Activate();
                return;
            }

            Point? savedLocation = _settings.MetricOverlayLocation;
            Screen screen = savedLocation.HasValue ? Screen.FromPoint(savedLocation.Value) :
                Visible ? Screen.FromControl(this) : Screen.FromPoint(Cursor.Position);
            _metricOverlay = new MetricOverlayForm(Font, screen.WorkingArea, savedLocation);
            _metricOverlay.ExitButton.Click += delegate { ExitApplication(); };
            _metricOverlay.Cards.UpdateValues(_lastSnapshot, _settings);
            _metricOverlay.FormClosed += OnMetricOverlayClosed;
            _metricOverlay.MouseUp += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left)
                    RememberMetricOverlay(true, ((Form)sender).Location);
            };
            _metricOverlay.Show();
            Hide();
            RememberMetricOverlay(true, _metricOverlay.Location);
        }

        private void RememberMetricOverlay(bool enabled, Point? location = null)
        {
            location = location ?? _settings.MetricOverlayLocation;
            if (_settings.MetricOverlayEnabled == enabled && _settings.MetricOverlayLocation == location)
                return;

            _settings.MetricOverlayEnabled = enabled;
            _settings.MetricOverlayLocation = location;
            SaveSettingsSafely();
        }

        private void UpdateOverlayMetrics(SensorSnapshot snapshot)
        {
            if (_metricOverlay != null)
                _metricOverlay.Cards.UpdateValues(snapshot, _settings);
        }

        private bool CloseMetricOverlay()
        {
            if (_metricOverlay == null)
                return false;

            MetricOverlayForm overlay = _metricOverlay;
            _metricOverlay = null;
            overlay.Close();
            return true;
        }

        private void OnMetricOverlayClosed(object sender, FormClosedEventArgs e)
        {
            Form overlay = (Form)sender;
            if (_metricOverlay == overlay)
            {
                _metricOverlay = null;
                if (e.CloseReason == CloseReason.UserClosing)
                {
                    ShowMainWindow(true);
                    RememberMetricOverlay(false, overlay.Location);
                    return;
                }
            }
            RememberMetricOverlay(_settings.MetricOverlayEnabled, overlay.Location);
        }

        private sealed class CpuMetricCards
        {
            private readonly Label _tempValue;
            private readonly Label _tempDetail;
            private readonly Label _loadValue;
            private readonly Label _powerDetail;
            private readonly Label _clockValue;
            private readonly Label _clockDetail;
            private readonly Label _fanValue;
            private readonly Label _fanDetail;

            public CpuMetricCards(TableLayoutPanel table, bool showPower = false, Button exitButton = null)
            {
                table.Controls.Add(BuildMetricCard("CPU 温度", out _tempValue, out _tempDetail, Accent), 0, 0);
                Label loadDetail;
                table.Controls.Add(BuildMetricCard("CPU 負荷", out _loadValue, out loadDetail, Color.FromArgb(255, 174, 66)), 1, 0);
                if (showPower) _powerDetail = loadDetail;
                else loadDetail.Text = "リアルタイム";
                table.Controls.Add(BuildMetricCard("CPU 実働速度", out _clockValue, out _clockDetail, Color.FromArgb(110, 220, 160)), 2, 0);
                table.Controls.Add(BuildMetricCard("CPU ファン", out _fanValue, out _fanDetail,
                    Color.FromArgb(217, 111, 255), exitButton), 3, 0);
            }

            public void UpdateValues(SensorSnapshot snapshot, AppSettings settings)
            {
                snapshot = snapshot ?? new SensorSnapshot();
                _tempValue.Text = snapshot.HasUsableTemperature ? snapshot.TemperatureC.Value.ToString("0.0") + " ℃" : "—";
                _tempDetail.Text = snapshot.HasUsableTemperature
                    ? snapshot.TemperatureSensorName
                    : "未検出（修復ボタンを実行）";
                _tempValue.ForeColor = !snapshot.HasUsableTemperature ? TextSecondary :
                    snapshot.TemperatureC.Value >= settings.AbsoluteAlertC ? Red :
                    snapshot.TemperatureC.Value >= settings.SustainedAlertC ? Amber : Accent;

                _loadValue.Text = snapshot.CpuLoadPercent.HasValue ? snapshot.CpuLoadPercent.Value.ToString("0") + " %" : "—";
                if (_powerDetail != null)
                {
                    _powerDetail.Text = "電力 " + PowerMetrics.FormatWatts(snapshot.CpuPackagePowerW) +
                        " / PL1 " + PowerMetrics.FormatWatts(snapshot.DynamicPl1W);
                    _powerDetail.ForeColor = PowerMetrics.NeedsPowerCheck(snapshot.PowerMode, snapshot.DynamicPl1W) ? Amber : TextSecondary;
                }
                _clockValue.Text = CpuClockMetrics.FormatGHz(snapshot.CpuClockGHz);
                _clockDetail.Text = snapshot.CpuClockGHz.HasValue ? "コア平均 / リアルタイム" : "動作クロック未検出";
                _fanValue.Text = snapshot.FanRpm.HasValue ? snapshot.FanRpm.Value.ToString("0") + " RPM" : "未特定";
                _fanDetail.Text = snapshot.FanSensorAvailable ? snapshot.FanSensorName : "温度挙動で間接判定";
            }
        }

        private sealed class MetricOverlayForm : Form
        {
            private Point _dragOffset;

            public CpuMetricCards Cards { get; private set; }
            public Button ExitButton { get; private set; }

            public MetricOverlayForm(Font font, Rectangle workArea, Point? savedLocation)
            {
                SuspendLayout();
                Text = "CPU 最前面表示";
                Font = font;
                AutoScaleDimensions = new SizeF(96F, 96F);
                AutoScaleMode = AutoScaleMode.Dpi;
                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                Location = workArea.Location;
                ClientSize = new Size(784, 108);
                ShowInTaskbar = false;
                TopMost = true;
                BackColor = Color.Fuchsia;
                TransparencyKey = BackColor;
                Opacity = 0.90;

                TableLayoutPanel table = NewMetricCardTable(4);
                table.BackColor = BackColor;
                ExitButton = NewButton("終了", 0, 0, 54, Color.FromArgb(139, 49, 63), Color.White);
                ExitButton.Name = "overlayExitButton";
                ExitButton.AccessibleName = "アプリを終了";
                ExitButton.FlatAppearance.BorderSize = 0;
                ExitButton.FlatAppearance.MouseOverBackColor = Color.FromArgb(184, 55, 75);
                Cards = new CpuMetricCards(table, showPower: true, exitButton: ExitButton);
                foreach (Control card in table.Controls)
                    EnableCardInteraction(card);
                Controls.Add(table);

                Load += delegate
                {
                    Point target = savedLocation ?? new Point(workArea.Right - Width - 12, workArea.Top + 12);
                    Location = new Point(
                        Math.Max(workArea.Left, Math.Min(target.X, workArea.Right - Width)),
                        Math.Max(workArea.Top, Math.Min(target.Y, workArea.Bottom - Height)));
                };
                ResumeLayout(true);
            }

            private void EnableCardInteraction(Control control)
            {
                if (control is Button) return;
                foreach (Control child in control.Controls) EnableCardInteraction(child);
                control.MouseDown += delegate(object sender, MouseEventArgs e)
                {
                    if (e.Button == MouseButtons.Left)
                    {
                        _dragOffset = PointToClient(Cursor.Position);
                        Capture = true;
                    }
                };
                control.MouseUp += delegate(object sender, MouseEventArgs e)
                {
                    if (e.Button == MouseButtons.Right)
                        Close();
                };
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (Capture && e.Button == MouseButtons.Left)
                {
                    Point pointer = Cursor.Position;
                    Location = new Point(pointer.X - _dragOffset.X, pointer.Y - _dragOffset.Y);
                }
            }

            protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
            {
                if (keyData == Keys.Escape)
                {
                    Close();
                    return true;
                }
                return base.ProcessCmdKey(ref msg, keyData);
            }
        }
    }
}
