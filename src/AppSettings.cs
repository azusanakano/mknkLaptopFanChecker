using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;

namespace Mknk.LaptopFanChecker
{
    public sealed class AppSettings
    {
        public double AbsoluteAlertC { get; set; }
        public double SustainedAlertC { get; set; }
        public int SustainedSeconds { get; set; }
        public double IdleHighAlertC { get; set; }
        public double IdleLoadMaximumPercent { get; set; }
        public int IdleHighSeconds { get; set; }
        public double RapidRiseDeltaC { get; set; }
        public int RapidRiseSeconds { get; set; }
        public double RapidRiseMinimumC { get; set; }
        public int RepeatSuppressionMinutes { get; set; }
        public bool HeatMonitoringEnabled { get; set; }
        public bool ShowWindowOnCriticalAlert { get; set; }
        public bool MetricOverlayEnabled { get; set; }
        public Point? MetricOverlayLocation { get; set; }
        public bool SmartBoostEnabled { get; set; }
        public DateTime? LastSmartBoostAttemptUtc { get; set; }

        public AppSettings()
        {
            AbsoluteAlertC = 92.0;
            SustainedAlertC = 85.0;
            SustainedSeconds = 30;
            IdleHighAlertC = 80.0;
            IdleLoadMaximumPercent = 25.0;
            IdleHighSeconds = 60;
            RapidRiseDeltaC = 15.0;
            RapidRiseSeconds = 60;
            RapidRiseMinimumC = 75.0;
            RepeatSuppressionMinutes = 10;
            HeatMonitoringEnabled = true;
            ShowWindowOnCriticalAlert = true;
        }

        private static string LegacySettingsDirectory
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "mknkLaptopFanChecker");
            }
        }

        public static string SettingsDirectory
        {
            get
            {
                return AppPaths.PortableExecutable == null ? LegacySettingsDirectory
                    : Path.Combine(AppPaths.ApplicationDirectory, "mknkLaptopFanChecker-data");
            }
        }

        public static string SettingsPath
        {
            get { return Path.Combine(SettingsDirectory, "settings.ini"); }
        }

        public static AppSettings Load() { return Load(false); }

        internal static AppSettings Load(bool demo)
        {
            return AppPaths.PortableExecutable == null ? Load(SettingsPath) :
                LoadPortable(SettingsPath, Path.Combine(LegacySettingsDirectory, "settings.ini"), demo);
        }

        internal static AppSettings LoadPortable(string path, string legacyPath, bool demo)
        {
            return Load(demo || File.Exists(path) ? path : legacyPath);
        }

        internal static AppSettings Load(string path)
        {
            AppSettings settings = new AppSettings();
            try
            {
                if (!File.Exists(path))
                    return settings;
                foreach (string rawLine in File.ReadAllLines(path, Encoding.UTF8))
                {
                    string line = rawLine.Trim();
                    if (line.Length == 0 || line.StartsWith("#"))
                        continue;
                    int separator = line.IndexOf('=');
                    if (separator <= 0)
                        continue;
                    settings.ApplySetting(line.Substring(0, separator).Trim(), line.Substring(separator + 1).Trim());
                }
            }
            catch { }
            return settings;
        }

        public void Save()
        {
            Save(SettingsPath);
        }

        internal void Save(string path)
        {
            path = Path.GetFullPath(path);
            string directory = Path.GetDirectoryName(path);
            Directory.CreateDirectory(directory);
            // Finish writing on the same volume before replacing the last good settings.
            string temporary = Path.Combine(directory, Path.GetRandomFileName());
            var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                using (stream)
                using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                    writer.Write(Serialize());

                if (File.Exists(path))
                    File.Replace(temporary, path, null);
                else
                    File.Move(temporary, path);
            }
            catch
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                throw;
            }
        }

        private string Serialize()
        {
            StringBuilder builder = new StringBuilder();
            builder.AppendLine("# mknkLaptopFanChecker settings");
            Append(builder, "AbsoluteAlertC", AbsoluteAlertC);
            Append(builder, "SustainedAlertC", SustainedAlertC);
            Append(builder, "SustainedSeconds", SustainedSeconds);
            Append(builder, "IdleHighAlertC", IdleHighAlertC);
            Append(builder, "IdleLoadMaximumPercent", IdleLoadMaximumPercent);
            Append(builder, "IdleHighSeconds", IdleHighSeconds);
            Append(builder, "RapidRiseDeltaC", RapidRiseDeltaC);
            Append(builder, "RapidRiseSeconds", RapidRiseSeconds);
            Append(builder, "RapidRiseMinimumC", RapidRiseMinimumC);
            Append(builder, "RepeatSuppressionMinutes", RepeatSuppressionMinutes);
            Append(builder, "HeatMonitoringEnabled", HeatMonitoringEnabled);
            Append(builder, "ShowWindowOnCriticalAlert", ShowWindowOnCriticalAlert);
            Append(builder, "MetricOverlayEnabled", MetricOverlayEnabled);
            if (MetricOverlayLocation.HasValue)
            {
                Point location = MetricOverlayLocation.Value;
                Append(builder, "MetricOverlayLocation", String.Format(CultureInfo.InvariantCulture, "{0},{1}", location.X, location.Y));
            }
            Append(builder, "SmartBoostEnabled", SmartBoostEnabled);
            if (LastSmartBoostAttemptUtc.HasValue)
                Append(builder, "LastSmartBoostAttemptUtc", LastSmartBoostAttemptUtc.Value.ToString("o", CultureInfo.InvariantCulture));
            return builder.ToString();
        }

        private static void Append(StringBuilder builder, string key, object value)
        {
            string text = value is IFormattable
                ? ((IFormattable)value).ToString(null, CultureInfo.InvariantCulture)
                : Convert.ToString(value, CultureInfo.InvariantCulture);
            builder.Append(key).Append('=').AppendLine(text);
        }

        private void ApplySetting(string key, string value)
        {
            bool flag;
            DateTime instant;
            switch (key)
            {
                case "AbsoluteAlertC": AbsoluteAlertC = ReadNumber(value, AbsoluteAlertC, 75, 105); break;
                case "SustainedAlertC": SustainedAlertC = ReadNumber(value, SustainedAlertC, 70, 100); break;
                case "SustainedSeconds": SustainedSeconds = ReadInteger(value, SustainedSeconds, 10, 300); break;
                case "IdleHighAlertC": IdleHighAlertC = ReadNumber(value, IdleHighAlertC, 60, 100); break;
                case "IdleLoadMaximumPercent": IdleLoadMaximumPercent = ReadNumber(value, IdleLoadMaximumPercent, 5, 60); break;
                case "IdleHighSeconds": IdleHighSeconds = ReadInteger(value, IdleHighSeconds, 20, 600); break;
                case "RapidRiseDeltaC": RapidRiseDeltaC = ReadNumber(value, RapidRiseDeltaC, 5, 35); break;
                case "RapidRiseSeconds": RapidRiseSeconds = ReadInteger(value, RapidRiseSeconds, 15, 300); break;
                case "RapidRiseMinimumC": RapidRiseMinimumC = ReadNumber(value, RapidRiseMinimumC, 50, 100); break;
                case "RepeatSuppressionMinutes": RepeatSuppressionMinutes = ReadInteger(value, RepeatSuppressionMinutes, 1, 120); break;
                case "HeatMonitoringEnabled":
                    if (Boolean.TryParse(value, out flag)) HeatMonitoringEnabled = flag;
                    break;
                case "ShowWindowOnCriticalAlert":
                    if (Boolean.TryParse(value, out flag)) ShowWindowOnCriticalAlert = flag;
                    break;
                case "MetricOverlayEnabled":
                    if (Boolean.TryParse(value, out flag)) MetricOverlayEnabled = flag;
                    break;
                case "MetricOverlayLocation":
                    string[] coordinates = value.Split(',');
                    int x, y;
                    if (coordinates.Length == 2 &&
                        Int32.TryParse(coordinates[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out x) &&
                        Int32.TryParse(coordinates[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out y))
                        MetricOverlayLocation = new Point(x, y);
                    break;
                case "SmartBoostEnabled":
                    if (Boolean.TryParse(value, out flag)) SmartBoostEnabled = flag;
                    break;
                case "LastSmartBoostAttemptUtc":
                    if (DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out instant))
                        LastSmartBoostAttemptUtc = instant.ToUniversalTime();
                    break;
            }
        }

        private static double ReadNumber(string text, double fallback, double minimum, double maximum)
        {
            double value;
            if (!Double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) ||
                Double.IsNaN(value) || Double.IsInfinity(value))
                return fallback;
            return Math.Max(minimum, Math.Min(maximum, value));
        }

        private static int ReadInteger(string text, int fallback, int minimum, int maximum)
        {
            int value;
            if (!Int32.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
                return fallback;
            return Math.Max(minimum, Math.Min(maximum, value));
        }
    }
}
