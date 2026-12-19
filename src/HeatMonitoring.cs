using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Mknk.LaptopFanChecker
{
    public enum HeatAlertKind
    {
        AbsoluteHigh,
        SustainedHigh,
        IdleHigh,
        RapidRise
    }

    public sealed class HeatAlert
    {
        public HeatAlertKind Kind { get; set; }
        public DateTime Timestamp { get; set; }
        public string Title { get; set; }
        public string Message { get; set; }
        public double TemperatureC { get; set; }
        public double? CpuLoadPercent { get; set; }
        public double? FanRpm { get; set; }
        public bool Critical { get; set; }
    }

    public sealed class HeatAnomalyDetector
    {
        private readonly Dictionary<HeatAlertKind, DateTime> _lastAlerts = new Dictionary<HeatAlertKind, DateTime>();

        internal HeatAlert CurrentAlert { get; private set; }

        public HeatAlert Check(IList<TelemetrySample> history, SensorSnapshot current, AppSettings settings)
        {
            // Pick the highest-priority condition before suppressing repeat notifications.
            CurrentAlert = Detect(history, current, settings);
            if (CurrentAlert == null) return null;

            DateTime previous;
            if (_lastAlerts.TryGetValue(CurrentAlert.Kind, out previous) && current.Timestamp >= previous &&
                (current.Timestamp - previous).TotalMinutes < settings.RepeatSuppressionMinutes)
                return null;

            _lastAlerts[CurrentAlert.Kind] = current.Timestamp;
            return CurrentAlert;
        }

        private static HeatAlert Detect(IList<TelemetrySample> history, SensorSnapshot current, AppSettings settings)
        {
            if (!settings.HeatMonitoringEnabled || !current.HasUsableTemperature)
                return null;

            DateTime now = current.Timestamp;
            double temperature = current.TemperatureC.Value;

            if (temperature >= settings.AbsoluteAlertC)
                return CreateAlert(HeatAlertKind.AbsoluteHigh, current, true, "高温通知：設定上限に到達",
                    String.Format("CPU温度 {0:0.0}℃。負荷作業を止め、吸排気とファンを確認してください。", temperature));

            if (temperature >= settings.SustainedAlertC &&
                IsSustained(Window(history, now, settings.SustainedSeconds), settings.SustainedSeconds, settings.SustainedAlertC, 0.8))
                return CreateAlert(HeatAlertKind.SustainedHigh, current,
                    temperature >= settings.AbsoluteAlertC - 2.0, "異常発熱：高温が持続",
                    String.Format("{0:0}℃以上が約{1}秒続いています。冷却系と実行中の処理を確認してください。",
                        settings.SustainedAlertC, settings.SustainedSeconds));

            if (temperature >= settings.IdleHighAlertC && SensorSnapshot.IsValidCpuLoad(current.CpuLoadPercent))
            {
                var idle = PairedWindow(history, now, settings.IdleHighSeconds);
                if (IsSustained(idle, settings.IdleHighSeconds, settings.IdleHighAlertC, 0.75))
                {
                    double averageLoad = idle.Average(s => s.CpuLoadPercent.Value);
                    if (averageLoad <= settings.IdleLoadMaximumPercent)
                        return CreateAlert(HeatAlertKind.IdleHigh, current, false, "異常発熱：低負荷なのに高温",
                            String.Format("平均CPU負荷 {0:0}% で {1:0}℃以上が続いています。埃詰まりやファン停止の疑いがあります。",
                                averageLoad, settings.IdleHighAlertC));
                }
            }

            if (temperature < settings.RapidRiseMinimumC) return null;
            List<TelemetrySample> riseWindow = Window(history, now, settings.RapidRiseSeconds);
            riseWindow.RemoveAll(s => !s.TemperatureC.HasValue);
            if (!HasCoverage(riseWindow, Math.Min(20, settings.RapidRiseSeconds))) return null;
            // The rise may have started after a warmer reading at the edge of the window.
            TelemetrySample lowest = riseWindow.Aggregate((a, b) => a.TemperatureC <= b.TemperatureC ? a : b);
            double rise = temperature - lowest.TemperatureC.Value;
            if (rise < settings.RapidRiseDeltaC) return null;

            return CreateAlert(HeatAlertKind.RapidRise, current, temperature >= settings.SustainedAlertC,
                "異常発熱：急上昇", String.Format("CPU温度が約{0:0}秒で +{1:0.0}℃ 上昇し、{2:0.0}℃です。",
                (now - lowest.Timestamp).TotalSeconds, rise, temperature));
        }

        private static bool IsSustained(IList<TelemetrySample> samples, int seconds, double threshold, double fraction)
        {
            return HasCoverage(samples, seconds) &&
                samples.Count(s => s.TemperatureC >= threshold) >= samples.Count * fraction;
        }

        private static HeatAlert CreateAlert(HeatAlertKind kind, SensorSnapshot current,
            bool critical, string title, string message)
        {
            return new HeatAlert
            {
                Kind = kind,
                Timestamp = current.Timestamp,
                Title = title,
                Message = message,
                TemperatureC = current.TemperatureC.Value,
                CpuLoadPercent = current.CpuLoadPercent,
                FanRpm = current.FanRpm,
                Critical = critical
            };
        }

        private static List<TelemetrySample> Window(IList<TelemetrySample> history, DateTime now, int seconds)
        {
            DateTime cutoff = now.AddSeconds(-seconds);
            return history.Where(s => s.Timestamp >= cutoff && s.Timestamp <= now).OrderBy(s => s.Timestamp).ToList();
        }

        private static bool HasCoverage(IList<TelemetrySample> values, int requiredSeconds)
        {
            return values.Count >= Math.Max(3, requiredSeconds / TelemetrySample.MaxIntervalSeconds) &&
                (values[values.Count - 1].Timestamp - values[0].Timestamp).TotalSeconds >= requiredSeconds * 0.8;
        }

        private static List<TelemetrySample> PairedWindow(IList<TelemetrySample> history, DateTime now, int seconds)
        {
            // Only idle heat requires load readings. Keep the temperature history for other alerts.
            var pairs = Window(history, now, seconds);
            pairs.RemoveAll(s => !s.TemperatureC.HasValue || !SensorSnapshot.IsValidCpuLoad(s.CpuLoadPercent));
            for (int i = pairs.Count - 1; i > 0; i--)
            {
                if ((pairs[i].Timestamp - pairs[i - 1].Timestamp).TotalSeconds <= TelemetrySample.MaxIntervalSeconds) continue;
                pairs.RemoveRange(0, i);
                break;
            }
            return pairs;
        }
    }

    public static class HeatAlertLogger
    {
        public static string Append(HeatAlert alert, SensorSnapshot snapshot, SystemProfile profile)
        {
            string directory = Path.Combine(AppSettings.SettingsDirectory, "HeatAlerts");
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, "HeatAlerts_" + DateTime.Now.ToString("yyyyMM") + ".csv");
            bool newFile = !File.Exists(path);
            using (StreamWriter writer = new StreamWriter(path, true, new UTF8Encoding(true)))
            {
                if (newFile)
                    writer.WriteLine("timestamp,kind,temperature_c,cpu_load_percent,fan_rpm,model,cpu,sensor_source,message");
                writer.WriteLine(Csv.Row(
                    alert.Timestamp.ToString("yyyy-MM-dd HH:mm:ss"),
                    alert.Kind.ToString(),
                    alert.TemperatureC.ToString("0.0", CultureInfo.InvariantCulture),
                    snapshot.CpuLoadPercent.HasValue ? snapshot.CpuLoadPercent.Value.ToString("0.0", CultureInfo.InvariantCulture) : "",
                    snapshot.FanRpm.HasValue ? snapshot.FanRpm.Value.ToString("0", CultureInfo.InvariantCulture) : "",
                    profile.DisplayName,
                    profile.CpuName,
                    snapshot.SensorSource,
                    alert.Message));
            }
            return path;
        }
    }
}
