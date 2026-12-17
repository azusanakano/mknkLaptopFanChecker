using System;
using System.Collections.Generic;
using System.Diagnostics;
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

    private static void CheckHeader(MainForm form, string version)
    {
        Control label = form.Controls.Find("appVersionLabel", true).Single();
        Check(label.Visible && label.Text == version && label.Parent.ClientRectangle.Contains(label.Bounds) &&
            !label.Parent.Controls.OfType<Button>().Any(button => button.Bounds.IntersectsWith(label.Bounds)),
            "visible version in the header at width " + form.Width);
    }

    private static void CheckTestReports(MainForm form, Reader reader)
    {
        var begin = typeof(MainForm).GetMethod("BeginTest", Private);
        var record = typeof(MainForm).GetMethod("RecordTestSample", Private);
        var refresh = typeof(MainForm).GetMethod("RefreshSensors", Private);
        var abort = typeof(MainForm).GetMethod("AbortTest", Private);
        reader.Diagnostics = () => "test <sensors>";
        begin.Invoke(form, null);
        for (int i = 1; i <= 70; i++)
            record.Invoke(form, new object[] { Reading(), (double)i });
        Check(reader.DiagnosticReads == 1, "capture sensor diagnostics when the test finishes");

        reader.Diagnostics = () => "later monitoring";
        refresh.Invoke(form, null);
        CheckSavedReport(form, "test &lt;sensors&gt;", 71);
        Field<CheckBox>(form, "_noiseCheck").Checked = true;
        CheckSavedReport(form, "test &lt;sensors&gt;", 71);
        Check(reader.DiagnosticReads == 1, "re-evaluation and repeat saves use the original diagnostics");

        begin.Invoke(form, null);
        reader.Diagnostics = delegate { throw new InvalidOperationException("diagnostic failure"); };
        abort.Invoke(form, null);
        reader.Diagnostics = () => "later monitoring";
        CheckSavedReport(form, "センサー一覧を取得できませんでした", 1);
        Check(reader.DiagnosticReads == 2, "a failed capture must not reuse a previous or later reading");

        begin.Invoke(form, null);
        record.Invoke(form, new object[] { Reading(), 10.0 });
        reader.Diagnostics = () => "changed source";
        reader.Next = () => new SensorSnapshot { TemperatureC = 65, TemperatureIsCpuDirect = true };
        refresh.Invoke(form, null);
        Check(Field<Label>(form, "_resultTitle").Text.Contains("取得元") && Field<Button>(form, "_startButton").Enabled &&
            !Field<Button>(form, "_stopButton").Enabled && Field<Button>(form, "_reportButton").Enabled,
            "a source change during load stops the run and enables saving");
        CheckSavedReport(form, "changed source", 2);
        Check(reader.DiagnosticReads == 3, "the interrupted test captures its own diagnostics once");
    }

    private static void CheckSavedReport(MainForm form, string expected, int count)
    {
        var saved = (SavedReport)typeof(MainForm).GetMethod("SaveTestReport", Private).Invoke(form, null);
        try
        {
            string html = File.ReadAllText(saved.HtmlPath);
            Check(html.Contains(expected) && !html.Contains("later monitoring"), "saved diagnostics: " + expected);
            Check(html.Contains(Field<Label>(form, "_resultTitle").Text), "HTML contains the current verdict");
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
                CheckTestReports(form, reader);
                if (failures == 0) Console.WriteLine("PASS: " + version + " title, header, tray, monitoring recovery and saved test reports");
                return failures == 0 ? 0 : 1;
            }
            finally { typeof(MainForm).GetMethod("ExitApplication", Private).Invoke(form, null); }
        }
    }
}
