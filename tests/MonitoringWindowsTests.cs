using System;
using System.Collections.Generic;
using System.Diagnostics;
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
        public Reader() { Profile = new SystemProfile(); }
        public SensorSnapshot Read() { return Next(); }
        public string GetRawSensorReport() { return ""; }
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
                if (failures == 0) Console.WriteLine("PASS: " + version + " title, header, tray and monitoring recovery");
                return failures == 0 ? 0 : 1;
            }
            finally { typeof(MainForm).GetMethod("ExitApplication", Private).Invoke(form, null); }
        }
    }
}
