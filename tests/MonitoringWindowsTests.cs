using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Mknk.LaptopFanChecker;

internal static class MonitoringWindowsTests
{
    private const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
    private static int failures;

    private sealed class Reader : ISensorReader
    {
        public SystemProfile Profile { get; private set; }
        public Func<SensorSnapshot> Next = Reading;
        public Func<string> Diagnostics = () => "monitoring";
        public int DiagnosticReads;
        public Reader() { Profile = new SystemProfile(); }
        public SensorSnapshot Read() { return Next(); }
        public string GetRawSensorReport() { DiagnosticReads++; return Diagnostics(); }
        public string Reload() { return null; }
        public void SetTestPhase(TestPhase phase) { }
        public void Dispose() { }
    }

    private static SensorSnapshot Reading()
    {
        return new SensorSnapshot { TemperatureC = 45, CpuLoadPercent = 12, FanRpm = 800, FanSensorAvailable = true };
    }

    private static SensorSnapshot PartialReading()
    {
        var snapshot = Reading();
        snapshot.TemperatureIsCpuDirect = true;
        snapshot.TemperatureFailureReason = "partial socket";
        typeof(SensorSnapshot).GetProperty("PartialTemperatureSource", Private).SetValue(snapshot, "cpu0");
        return snapshot;
    }

    private static T Field<T>(object owner, string name)
    {
        return (T)owner.GetType().GetField(name, Private).GetValue(owner);
    }

    private static void Check(bool ok, string description)
    {
        if (ok) return;
        failures++;
        Console.Error.WriteLine("FAIL: " + description);
    }

    private static void CheckTray(MainForm form, AppSettings settings)
    {
        typeof(MainForm).GetField("_shownTrayHint", Private).SetValue(form, true);
        form.Close();
        Check(!form.IsDisposed && !form.Visible && Field<NotifyIcon>(form, "_trayIcon").Visible,
            "closing the window keeps the tray icon alive");
        settings.MetricOverlayEnabled = true;
        typeof(MainForm).GetMethod("ShowFromTray", Private).Invoke(form, new object[] { false });
        Check(form.Visible && settings.MetricOverlayEnabled, "temporary restore preserves the overlay preference");
        settings.MetricOverlayEnabled = false;
    }

    private static void CheckOverlayControls()
    {
        Type type = typeof(MainForm).GetNestedType("MetricOverlayForm", BindingFlags.NonPublic);
        var workArea = new Rectangle(0, 0, 1280, 720);
        using (var overlay = (Form)Activator.CreateInstance(type, SystemFonts.DefaultFont, workArea, new Point(45, 60)))
        {
            // Use a hidden form. Never reposition the desktop cursor.
            IntPtr handle = overlay.Handle;
            typeof(Form).GetMethod("OnLoad", Private).Invoke(overlay, new object[] { EventArgs.Empty });
            Check(overlay.Location == new Point(45, 60), "restore saved overlay position");
            var args = new MouseEventArgs(MouseButtons.Left, 1, 4, 4, 0);
            var card = ((TableLayoutPanel)overlay.Controls[0]).GetControlFromPosition(0, 0);
            typeof(Control).GetMethod("OnMouseDown", Private).Invoke(card.Controls[0], new object[] { args });
            Check(overlay.Capture, "left drag captures mouse input on a label");
            Point offset = overlay.PointToClient(Cursor.Position);
            offset.Offset(-15, -5);
            type.GetField("_dragOffset", Private).SetValue(overlay, offset);
            type.GetMethod("OnMouseMove", Private).Invoke(overlay, new object[] { args });
            overlay.Capture = false;
            Check(overlay.Location != new Point(45, 60), "simulated drag offset moves the overlay");
            object[] key = { Message.Create(handle, 0x0100, (IntPtr)Keys.Escape, IntPtr.Zero), Keys.Escape };
            bool consumed = (bool)type.GetMethod("ProcessCmdKey", Private).Invoke(overlay, key);
            Check(consumed && overlay.IsDisposed, "escape closes the overlay");
        }
    }

    private static void CheckOverlayExit(MainForm form, AppSettings settings)
    {
        // Keep the saved state unchanged so this test never writes the user's settings.
        settings.MetricOverlayEnabled = true;
        settings.MetricOverlayLocation = Screen.PrimaryScreen.WorkingArea.Location;
        typeof(MainForm).GetMethod("ShowMetricOverlay", Private).Invoke(form, null);
        var overlay = Field<Form>(form, "_metricOverlay");
        var exit = overlay.Controls.Find("overlayExitButton", true).OfType<Button>().SingleOrDefault();
        Check(exit != null && exit.Visible && exit.Enabled && exit.Text == "終了", "overlay has an exit button");
        if (exit == null) return;

        Check(overlay.TopMost && !form.Visible && exit.Parent.ClientRectangle.Contains(exit.Bounds) &&
            !exit.Parent.Controls.OfType<Label>().Any(label => label.Bounds.IntersectsWith(exit.Bounds)),
            "exit is inside the overlay and clear of the fan caption");
        var tray = Field<NotifyIcon>(form, "_trayIcon");
        exit.PerformClick();
        Check(form.IsDisposed && overlay.IsDisposed && !tray.Visible && Field<bool>(form, "_allowExit"),
            "overlay exit shuts down the main form and tray instead of restoring the main window");
        Check(settings.MetricOverlayEnabled, "exit preserves the overlay for next launch");
    }

    private static void CheckHeader(MainForm form, string version)
    {
        Control label = form.Controls.Find("appVersionLabel", true).Single();
        Check(label.Visible && label.Text == version && label.Parent.ClientRectangle.Contains(label.Bounds) &&
            !label.Parent.Controls.OfType<Button>().Any(button => button.Bounds.IntersectsWith(label.Bounds)),
            "visible version in the header at width " + form.Width);
    }

    private static void CheckChartLines(int interval, bool sameSource, bool expectTemperature, bool expectLoad,
        double elapsed = 1.0)
    {
        var start = Reading();
        var end = Reading();
        end.Timestamp = start.Timestamp.AddSeconds(interval);
        end.TemperatureIsCpuDirect = !sameSource;
        var convert = typeof(SensorSnapshot).GetMethod("ToSample", Private);
        var samples = new[] {
            (TelemetrySample)convert.Invoke(start, new object[] { TestPhase.Monitoring, 0.0 }),
            (TelemetrySample)convert.Invoke(end, new object[] { TestPhase.Monitoring, elapsed })
        };
        using (var chart = new TelemetryChart { Size = new Size(600, 300) })
        using (var bitmap = new Bitmap(chart.Width, chart.Height))
        {
            chart.SetSamples(samples);
            chart.DrawToBitmap(bitmap, chart.ClientRectangle);
            bool temperature = false, load = false;
            for (int y = 40; y < bitmap.Height - 40; y++)
            {
                Color pixel = bitmap.GetPixel(bitmap.Width / 2, y);
                temperature |= pixel.B > 200 && pixel.G > 155 && pixel.R < 100;
                load |= pixel.R > 200 && pixel.G > 130 && pixel.B < 100;
            }
            string context = interval + " s, elapsed = " + elapsed + " s, same temperature source = " + sameSource;
            Check(temperature == expectTemperature, "temperature line at " + context);
            Check(load == expectLoad, "load line at " + context);
        }
    }

    private static HeatAlert Reload(MainForm form)
    {
        // Stop before external notifications and logging. Never save a synthetic alarm.
        var read = typeof(MainForm).GetMethod("ReadAndRecordSensors", Private);
        return (HeatAlert)read.Invoke(form, new object[] { true });
    }

    private static void CheckReload(MainForm form, Reader reader, string normal)
    {
        var chart = Field<TelemetryChart>(form, "_chart");
        var title = Field<Label>(form, "_resultTitle");
        int before = Field<IList<TelemetrySample>>(chart, "_samples").Count;
        reader.Next = () => new SensorSnapshot { TemperatureC = 88 };
        var alert = Reload(form);
        Check(alert != null && alert.Kind == HeatAlertKind.AbsoluteHigh && alert.Critical,
            "first reading after reload triggers the configured temperature limit");
        var samples = Field<IList<TelemetrySample>>(chart, "_samples");
        Check(samples.Count == before + 1 && samples.Last().TemperatureC == 88, "record the reload exactly once");
        Check(Reload(form) == null && title.Text.Contains("設定上限"),
            "a repeated reload suppresses the notification but keeps the warning visible");
        reader.Next = delegate { throw new InvalidOperationException("simulated reload failure"); };
        bool failed = false;
        try { Reload(form); }
        catch (TargetInvocationException ex) { failed = ex.InnerException is InvalidOperationException; }
        samples = Field<IList<TelemetrySample>>(chart, "_samples");
        Check(failed && samples.Count == before + 3 && !samples.Last().TemperatureC.HasValue &&
            title.Text.Contains("取得できません"), "a failed reload records a gap and reports an error");
        reader.Next = Reading;
        typeof(MainForm).GetMethod("RefreshSensors", Private).Invoke(form, null);
        Check(title.Text == normal, "cooling restores monitoring after the warning");
    }

    private static void CheckTestReports(MainForm form, Reader reader)
    {
        var begin = typeof(MainForm).GetMethod("BeginTest", Private);
        var record = typeof(MainForm).GetMethod("RecordTestSample", Private);
        var refresh = typeof(MainForm).GetMethod("RefreshSensors", Private);
        var abort = typeof(MainForm).GetMethod("AbortTest", Private);
        var startup = Field<CheckBox>(form, "_startupCheck");
        var repair = Field<Button>(form, "_repairSensorButton");
        var monitor = Field<Label>(form, "_monitorValue");
        // Simulate the enabled control without invoking Windows registration in demo mode.
        startup.Enabled = true;
        reader.Diagnostics = () => "test <sensors>";
        begin.Invoke(form, null);
        Check(!startup.Enabled && !repair.Enabled, "block registration and sensor repair during testing");
        Check(monitor.Text == "検査中" && Field<Label>(form, "_monitorDetail").Text.Contains("92℃"),
            "show the test protection threshold instead of the monitoring threshold");
        for (int i = 1; i <= 70; i++)
            record.Invoke(form, new object[] { Reading(), (double)i });
        Check(reader.DiagnosticReads == 1, "capture sensor diagnostics when the test finishes");
        Check(!startup.Enabled && repair.Enabled && monitor.Text == "監視中", "restore demo controls after completion");

        reader.Diagnostics = () => "later monitoring";
        refresh.Invoke(form, null);
        CheckSavedReport(form, "test &lt;sensors&gt;", 71);
        Field<CheckBox>(form, "_noiseCheck").Checked = true;
        CheckSavedReport(form, "test &lt;sensors&gt;", 71);
        Check(reader.DiagnosticReads == 1, "re-evaluation and repeat saves use the original diagnostics");

        string verdict = Field<Label>(form, "_resultTitle").Text;
        reader.Next = () => new SensorSnapshot { TemperatureC = 89 };
        Reload(form);
        Field<CheckBox>(form, "_noiseCheck").Checked = false;
        Check(Field<Label>(form, "_resultTitle").Text.Contains("設定上限"), "observations cannot hide a current warning");
        Field<CheckBox>(form, "_noiseCheck").Checked = true;
        reader.Next = Reading;
        refresh.Invoke(form, null);
        Check(Field<Label>(form, "_resultTitle").Text == verdict, "cooling restores the saved test verdict");
        CheckSavedReport(form, "test &lt;sensors&gt;", 71);

        begin.Invoke(form, null);
        reader.Diagnostics = delegate { throw new InvalidOperationException("diagnostic failure"); };
        abort.Invoke(form, null);
        reader.Diagnostics = () => "later monitoring";
        CheckSavedReport(form, "センサー一覧を取得できませんでした", 1);
        Check(reader.DiagnosticReads == 2, "a failed capture must not reuse a previous or later reading");

        begin.Invoke(form, null);
        for (int i = 1; i <= 10; i++)
            record.Invoke(form, new object[] { Reading(), (double)i });
        reader.Diagnostics = () => "changed source";
        reader.Next = () => new SensorSnapshot { TemperatureC = 65, TemperatureIsCpuDirect = true };
        refresh.Invoke(form, null);
        Check(Field<Label>(form, "_resultTitle").Text.Contains("取得元") && Field<Button>(form, "_startButton").Enabled &&
            !Field<Button>(form, "_stopButton").Enabled && Field<Button>(form, "_reportButton").Enabled,
            "a source change during load stops the run and enables saving");
        CheckSavedReport(form, "changed source", 11);
        Check(reader.DiagnosticReads == 3, "the interrupted test captures its own diagnostics once");

        reader.Next = Reading;
        refresh.Invoke(form, null);
        begin.Invoke(form, null);
        for (int i = 1; i <= 15; i++)
            record.Invoke(form, new object[] { Reading(), (double)i });
        reader.Diagnostics = () => "interrupted load";
        record.Invoke(form, new object[] { Reading(), 40.0 });
        Check(Field<Label>(form, "_resultTitle").Text.Contains("測定") && Field<Button>(form, "_startButton").Enabled &&
            !Field<Button>(form, "_stopButton").Enabled && monitor.Text == "監視中",
            "a long delay during load ends the test and restores monitoring");
        Check(Field<Button>(form, "_reportButton").Enabled, "allow saving a test interrupted by a sampling gap");
        CheckSavedReport(form, "interrupted load", 16);

        reader.Next = () => new SensorSnapshot { TemperatureC = 52, TemperatureIsCpuDirect = true };
        refresh.Invoke(form, null);
        begin.Invoke(form, null);
        for (int i = 1; i <= 10; i++)
            record.Invoke(form, new object[] { reader.Next(), (double)i });
        reader.Diagnostics = () => "partial socket";
        reader.Next = PartialReading;
        refresh.Invoke(form, null);
        Check(monitor.Text == "監視制限" && Field<Label>(form, "_resultTitle").Text.Contains("一部") &&
            !Field<Button>(form, "_stopButton").Enabled, "partial coverage stops the load and limits monitoring");
        CheckSavedReport(form, "partial socket", 11);
    }

    private static void CheckSavedReport(MainForm form, string expected, int count)
    {
        var saved = (SavedReport)typeof(MainForm).GetMethod("SaveTestReport", Private).Invoke(form, null);
        try
        {
            string html = File.ReadAllText(saved.HtmlPath);
            Check(html.Contains(expected) && !html.Contains("later monitoring"), "saved diagnostics: " + expected);
            Check(html.Contains(Field<Label>(form, "_resultTitle").Text), "HTML contains the current verdict");
            string version = FileVersionInfo.GetVersionInfo(typeof(MainForm).Assembly.Location).ProductVersion;
            Check(html.Contains(" " + version + " / "), "HTML footer matches the executable version");
            Check(File.ReadAllLines(saved.CsvPath).Length == count + 1, "CSV contains only the current test");
        }
        finally
        {
            File.Delete(saved.HtmlPath);
            File.Delete(saved.CsvPath);
        }
    }

    [STAThread]
    private static int Main()
    {
        Application.EnableVisualStyles();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        using (var reader = new Reader())
        using (var form = new MainForm(reader, false, true))
        {
            try
            {
                // Demo mode skips startup repair and memory cleanup. Change only in-memory settings.
                var settings = Field<AppSettings>(form, "_settings");
                settings.MetricOverlayEnabled = false;
                settings.HeatMonitoringEnabled = true;
                settings.AbsoluteAlertC = 88;
                settings.RepeatSuppressionMinutes = 10;
                form.ShowInTaskbar = false;
                form.Opacity = 0;
                form.Show();
                Application.DoEvents();
                Field<Timer>(form, "_timer").Stop();
                string version = "v" + FileVersionInfo.GetVersionInfo(typeof(MainForm).Assembly.Location).ProductVersion;
                Check(form.Text.Contains(" " + version + " ") && Field<NotifyIcon>(form, "_trayIcon").Text.EndsWith(version),
                    "title and tray agree with " + version);
                CheckHeader(form, version);
                form.Size = form.MinimumSize;
                CheckHeader(form, version);

                var refresh = typeof(MainForm).GetMethod("RefreshSensors", Private);
                var chart = Field<TelemetryChart>(form, "_chart");
                var title = Field<Label>(form, "_resultTitle");
                var monitor = Field<Label>(form, "_monitorValue");
                string normal = title.Text;
                foreach (string kind in new[] { "null", "exception", "missing temperature" })
                {
                    int before = Field<IList<TelemetrySample>>(chart, "_samples").Count;
                    reader.Next = delegate {
                        if (kind == "exception") throw new InvalidOperationException("simulated failure");
                        return kind == "null" ? null : new SensorSnapshot { CpuLoadPercent = 17 };
                    };
                    refresh.Invoke(form, null);
                    var samples = Field<IList<TelemetrySample>>(chart, "_samples");
                    Check(samples.Count == before + 1 && !samples.Last().TemperatureC.HasValue, kind + " leaves a gap on the chart");
                    Check(samples.Last().CpuLoadPercent == (kind == "missing temperature" ? (double?)17 : null),
                        kind + " keeps only valid measurements");
                    Check(monitor.Text == "監視不可" && title.Text.Contains("取得できません"), kind + " changes both displays");

                    reader.Next = Reading;
                    refresh.Invoke(form, null);
                    Check(monitor.Text == "監視中" && title.Text == normal, kind + " recovery restores both displays");
                }
                reader.Next = PartialReading;
                refresh.Invoke(form, null);
                Check(monitor.Text == "監視制限" && title.Text.Contains("一部"), "partial readings are visible");
                reader.Next = Reading;
                refresh.Invoke(form, null);
                Check(monitor.Text == "監視中" && title.Text == normal, "full coverage restores monitoring");
                CheckChartLines(3, true, true, true);
                CheckChartLines(4, true, false, false);
                CheckChartLines(1, true, false, false, elapsed: 3.001);
                CheckChartLines(-1, true, false, false);
                CheckChartLines(1, false, false, true);
                CheckReload(form, reader, normal);
                CheckTestReports(form, reader);
                CheckTray(form, settings);
                CheckOverlayControls();
                CheckOverlayExit(form, settings);
                if (failures == 0) Console.WriteLine("PASS: " + version + " title, header, tray, overlay exit, graph gaps, reload alerts, partial CPU coverage and saved reports");
                return failures == 0 ? 0 : 1;
            }
            finally { if (!form.IsDisposed) typeof(MainForm).GetMethod("ExitApplication", Private).Invoke(form, null); }
        }
    }
}
