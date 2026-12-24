using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;

namespace Mknk.LaptopFanChecker
{
    internal static class Csv
    {
        public static string Row(params string[] fields)
        {
            return String.Join(",", fields.Select(Quote));
        }

        public static string Number(double? value, string format)
        {
            if (!value.HasValue || Double.IsNaN(value.Value) || Double.IsInfinity(value.Value))
                return String.Empty;
            return value.Value.ToString(format, CultureInfo.InvariantCulture);
        }

        private static string Quote(string value)
        {
            return "\"" + (value ?? String.Empty).Replace("\"", "\"\"") + "\"";
        }
    }

    public static class ReportWriter
    {
        public static SavedReport Save(
            SystemProfile profile,
            IList<TelemetrySample> samples,
            EvaluationResult evaluation,
            bool airflowConfirmed,
            bool abnormalNoise,
            string rawSensorReport)
        {
            string directory = ResolveReportDirectory();
            string model = SafeFileName(profile.Model);
            string stem = Path.Combine(directory, "FanCheck_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + model);
            return WritePair(stem, writer => WriteCsv(writer, samples),
                (writer, csvPath) => WriteHtml(writer, profile, samples, evaluation, airflowConfirmed, abnormalNoise, rawSensorReport, csvPath));
        }

        internal static SavedReport WritePair(string stem, Action<TextWriter> writeCsv, Action<TextWriter, string> writeHtml)
        {
            string path = stem;
            for (int suffix = 2; File.Exists(path + ".html") || File.Exists(path + ".csv"); suffix++)
                path = stem + "_" + suffix;
            string htmlPath = path + ".html";
            string csvPath = path + ".csv";

            // Reserve both names with CreateNew. Never delete a path we could not create.
            StreamWriter csv = null;
            StreamWriter html = null;
            try
            {
                using (csv = CreateReportFile(csvPath))
                using (html = CreateReportFile(htmlPath))
                {
                    writeCsv(csv);
                    writeHtml(html, csvPath);
                }
            }
            catch
            {
                if (html != null) DeleteIncompleteReport(htmlPath);
                if (csv != null) DeleteIncompleteReport(csvPath);
                throw;
            }
            return new SavedReport { HtmlPath = htmlPath, CsvPath = csvPath };
        }

        private static void DeleteIncompleteReport(string path)
        {
            // Cleanup is best effort. Preserve the error that caused the save to fail.
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        public static string ResolveReportDirectory()
        {
            string portable = Path.Combine(AppPaths.ApplicationDirectory, "Reports");
            try
            {
                Directory.CreateDirectory(portable);
                string probe = Path.Combine(portable, Path.GetRandomFileName());
                using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
                    return portable;
            }
            catch
            {
                string fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "mknkLaptopFanChecker", "Reports");
                Directory.CreateDirectory(fallback);
                return fallback;
            }
        }

        private static StreamWriter CreateReportFile(string path)
        {
            return new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None), new UTF8Encoding(true));
        }

        internal static void WriteCsv(TextWriter writer, IList<TelemetrySample> samples)
        {
            writer.WriteLine("timestamp,elapsed_seconds,phase,cpu_temperature_c,cpu_load_percent,fan_rpm,fan_control_percent,fan_sensor_available,temperature_sensor,fan_sensor,sensor_source,cpu_clock_ghz,power_mode,dynamic_pl1_w,cpu_package_power_w");
            foreach (TelemetrySample sample in samples)
            {
                writer.WriteLine(Csv.Row(
                    sample.Timestamp.ToString("yyyy-MM-dd HH:mm:ss"),
                    sample.ElapsedSeconds.ToString("0.0", CultureInfo.InvariantCulture),
                    PhaseName(sample.Phase),
                    Csv.Number(sample.TemperatureC, "0.0"),
                    Csv.Number(sample.CpuLoadPercent, "0.0"),
                    Csv.Number(sample.FanRpm, "0"),
                    Csv.Number(sample.FanControlPercent, "0.0"),
                    sample.FanSensorAvailable ? "true" : "false",
                    sample.TemperatureSensorName,
                    sample.FanSensorName,
                    sample.SensorSource,
                    Csv.Number(sample.CpuClockGHz, "0.00"),
                    sample.PowerMode.ToString(),
                    PowerMetrics.Valid(sample.DynamicPl1W) ? Csv.Number(sample.DynamicPl1W, "0.00") : String.Empty,
                    PowerMetrics.Valid(sample.CpuPackagePowerW) ? Csv.Number(sample.CpuPackagePowerW, "0.00") : String.Empty));
            }
        }

        private static void WriteHtml(
            TextWriter writer,
            SystemProfile profile,
            IList<TelemetrySample> samples,
            EvaluationResult result,
            bool airflowConfirmed,
            bool abnormalNoise,
            string rawSensorReport,
            string csvPath)
        {
            string color = result.Level == VerdictLevel.Normal ? "#18a66a" :
                result.Level == VerdictLevel.Caution ? "#d59618" :
                result.Level == VerdictLevel.Suspect ? "#dc4d5a" : "#718096";
            StringBuilder html = new StringBuilder();
            html.Append("<!doctype html><html lang=\"ja\"><head><meta charset=\"utf-8\">");
            html.Append("<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">");
            html.Append("<title>CPUファン検査レポート</title><style>");
            html.Append("body{font-family:'Yu Gothic UI','Meiryo',sans-serif;background:#f3f6fa;color:#1d2939;margin:0;padding:28px}main{max-width:1080px;margin:auto;background:#fff;border-radius:18px;padding:30px;box-shadow:0 10px 35px #172b4d18}h1{margin:0 0 6px;color:#12304a}.sub{color:#667085}.verdict{margin:24px 0;padding:20px;border-left:8px solid ").Append(color).Append(";background:").Append(color).Append("12;border-radius:10px}.verdict h2{margin:0 0 8px;color:").Append(color).Append("}.grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(190px,1fr));gap:12px}.card{border:1px solid #d8e1ea;border-radius:10px;padding:14px}.card b{display:block;font-size:12px;color:#667085}.card span{font-size:22px;font-weight:700}.section{margin-top:26px}table{border-collapse:collapse;width:100%;font-size:12px}th,td{border-bottom:1px solid #e6ebf0;padding:7px;text-align:left}th{background:#f7f9fb;position:sticky;top:0}.scroll{max-height:430px;overflow:auto;border:1px solid #e0e6ed;border-radius:10px}pre{white-space:pre-wrap;background:#101828;color:#d0d5dd;padding:16px;border-radius:10px;max-height:300px;overflow:auto}.notice{padding:14px;background:#fff7e6;border-radius:10px;color:#694f00}small{color:#667085}</style></head><body><main>");
            html.Append("<h1>").Append(H(AppInfo.ProductName)).Append("</h1><div class=\"sub\">検査レポート / 保存日時 ")
                .Append(H(DateTime.Now.ToString("yyyy年M月d日 HH:mm:ss"))).Append("</div>");
            html.Append("<div class=\"verdict\"><h2>").Append(H(result.Verdict)).Append("</h2><p>")
                .Append(H(result.Basis)).Append("</p><p><b>限界：</b>").Append(H(result.Limitation))
                .Append("</p><p><b>推奨：</b>").Append(H(result.RecommendedAction)).Append("</p></div>");

            html.Append("<div class=\"grid\">");
            Card(html, "PC", profile.DisplayName);
            Card(html, "CPU", profile.CpuName);
            Card(html, "CPU基本速度（Windows）", profile.CpuBaseSpeedText);
            Card(html, "ソケット", profile.CpuSocketCountText);
            Card(html, "コア", profile.CpuCoreCountText);
            Card(html, "論理プロセッサ数", profile.CpuLogicalProcessorCountText);
            List<TelemetrySample> load = samples.Where(s => s.Phase == TestPhase.Load).ToList();
            Card(html, "開始時の電源モード", PowerMetrics.FormatMode(samples.Select(s => s.PowerMode).FirstOrDefault()));
            Card(html, "動的PL1（負荷中の最小値）", PowerMetrics.FormatWatts(
                load.Where(s => PowerMetrics.Valid(s.DynamicPl1W)).Min(s => s.DynamicPl1W)));
            Card(html, "CPU消費電力（負荷中の平均）", PowerMetrics.FormatWatts(
                load.Where(s => PowerMetrics.Valid(s.CpuPackagePowerW)).Average(s => s.CpuPackagePowerW)));
            Card(html, "最高CPU温度", Number(result.MaximumTemperatureC, "0.0") + " ℃");
            Card(html, "冷却工程の温度変化", result.CooldownChangeText);
            Card(html, "最大ファン回転", Number(result.MaximumFanRpm, "0") + " RPM");
            Card(html, "待機時からの増加", Number(result.FanIncreaseRpm, "+0;-0;0") + " RPM");
            Card(html, "判定方式", result.DirectRpmAssessment ? "RPM直接＋温度" : "温度挙動による間接");
            Card(html, "保護停止値", result.SafetyCutoffC.ToString("0") + " ℃");
            html.Append("</div>");

            html.Append("<div class=\"section\"><h2>人による確認</h2><ul><li>負荷中に排気が強くなった：")
                .Append(airflowConfirmed ? "はい" : "未確認").Append("</li><li>擦れ音・唸り・周期音：")
                .Append(abnormalNoise ? "あり" : "なし／未確認").Append("</li></ul></div>");

            html.Append("<div class=\"section\"><h2>測定ログ</h2><p><small>CSV: ")
                .Append(H(Path.GetFileName(csvPath))).Append("<br>CPU実働速度はコア平均、CPU消費電力はパッケージ全体の値です。")
                .Append("動的PL1は長時間の電力上限です。冷却量は負荷終了直前から冷却終了時までの温度差です。</small></p>")
                .Append("<div class=\"scroll\"><table><thead><tr><th>時刻</th><th>工程</th><th>経過</th><th>温度</th><th>CPU負荷</th><th>CPU実働速度</th>")
                .Append("<th>電源モード</th><th>動的PL1</th><th>CPU消費電力</th><th>Fan</th><th>センサー</th></tr></thead><tbody>");
            foreach (TelemetrySample sample in samples)
            {
                html.Append("<tr><td>").Append(H(sample.Timestamp.ToString("HH:mm:ss"))).Append("</td><td>")
                    .Append(H(PhaseName(sample.Phase))).Append("</td><td>").Append(sample.ElapsedSeconds.ToString("0")).Append(" 秒</td><td>")
                    .Append(H(Number(sample.TemperatureC, "0.0"))).Append(" ℃</td><td>").Append(H(Number(sample.CpuLoadPercent, "0.0"))).Append(" %</td><td>")
                    .Append(H(CpuClockMetrics.FormatGHz(sample.CpuClockGHz))).Append("</td><td>")
                    .Append(H(PowerMetrics.FormatMode(sample.PowerMode))).Append("</td><td>")
                    .Append(H(PowerMetrics.FormatWatts(sample.DynamicPl1W))).Append("</td><td>")
                    .Append(H(PowerMetrics.FormatWatts(sample.CpuPackagePowerW))).Append("</td><td>")
                    .Append(H(Number(sample.FanRpm, "0"))).Append(" RPM</td><td>").Append(H(sample.FanSensorName)).Append("</td></tr>");
            }
            html.Append("</tbody></table></div></div>");
            html.Append("<div class=\"section\"><h2>検出センサー（検査終了時の参考情報）</h2><pre>").Append(H(rawSensorReport)).Append("</pre></div>");
            html.Append("<div class=\"section notice\"><b>注意：</b>本ツールは故障の可能性を絞る検査補助です。CPUファンのRPMを特定できない構成では温度挙動から推定します。メーカー診断、目視、排気・異音確認を置き換えません。ファン制御値やBIOS設定は変更しません。</div>");
            html.Append("<p><small>").Append(H(AppInfo.ProductName)).Append(" ").Append(H(AppInfo.Version))
                .Append(" / ネコシステム社 / Sensor engine: LibreHardwareMonitor 0.9.6 (MPL-2.0)</small></p>");
            html.Append("</main></body></html>");
            writer.Write(html.ToString());
        }

        private static void Card(StringBuilder html, string label, string value)
        {
            html.Append("<div class=\"card\"><b>").Append(H(label)).Append("</b><span>").Append(H(value)).Append("</span></div>");
        }

        private static string H(string value)
        {
            return WebUtility.HtmlEncode(value ?? String.Empty);
        }

        private static string Number(double? value, string format)
        {
            return value.HasValue ? value.Value.ToString(format, CultureInfo.InvariantCulture) : "—";
        }

        private static string SafeFileName(string value)
        {
            string result = String.IsNullOrWhiteSpace(value) ? "PC" : value;
            foreach (char invalid in Path.GetInvalidFileNameChars())
                result = result.Replace(invalid, '_');
            if (result.Length > 50)
                result = result.Substring(0, 50);
            return result.Trim();
        }

        public static string PhaseName(TestPhase phase)
        {
            switch (phase)
            {
                case TestPhase.Idle: return "待機";
                case TestPhase.Load: return "CPU負荷";
                case TestPhase.Cooldown: return "冷却";
                case TestPhase.Complete: return "完了";
                case TestPhase.Aborted: return "中断";
                case TestPhase.SafetyStop: return "高温停止";
                case TestPhase.SensorLost: return "温度取得不能で停止";
                case TestPhase.TemperatureIncomplete: return "CPU温度の一部欠測で停止";
                case TestPhase.SensorChanged: return "温度の取得元変更で停止";
                case TestPhase.SamplingInterrupted: return "温度測定の中断で停止";
                default: return "常時監視";
            }
        }
    }
}
