using System;
using System.Collections.Generic;
using System.Globalization;

namespace Mknk.LaptopFanChecker
{
    public enum TestPhase
    {
        Monitoring,
        Idle,
        Load,
        Cooldown,
        Complete,
        Aborted,
        SafetyStop,
        SensorLost,
        SensorChanged,
        SamplingInterrupted,
        TemperatureIncomplete
    }

    public enum VerdictLevel
    {
        Unknown,
        Normal,
        Caution,
        Suspect
    }

    // Windows EFFECTIVE_POWER_MODE (powersetting.h). Zero means battery saver.
    public enum WindowsPowerMode
    {
        BatterySaver = 0,
        BetterBattery = 1,
        Balanced = 2,
        HighPerformance = 3,
        MaxPerformance = 4,
        GameMode = 5,
        MixedReality = 6
    }

    public sealed class SystemProfile
    {
        public string Manufacturer { get; set; }
        public string Model { get; set; }
        public string CpuName { get; set; }
        public double? CpuBaseSpeedMHz { get; set; }
        public int? CpuSocketCount { get; set; }
        public int? CpuCoreCount { get; set; }
        public int? CpuLogicalProcessorCount { get; set; }
        public string OperatingSystem { get; set; }

        public SystemProfile()
        {
            Manufacturer = "不明";
            Model = "不明";
            CpuName = "不明";
            CpuBaseSpeedMHz = null;
            OperatingSystem = Environment.OSVersion.VersionString;
        }

        public string DisplayName
        {
            get { return (Manufacturer + " " + Model).Trim(); }
        }

        public string CpuSocketCountText { get { return FormatCpuCount(CpuSocketCount); } }
        public string CpuCoreCountText { get { return FormatCpuCount(CpuCoreCount); } }
        public string CpuLogicalProcessorCountText { get { return FormatCpuCount(CpuLogicalProcessorCount); } }

        public string CpuTopologyText
        {
            get
            {
                return "ソケット: " + CpuSocketCountText + "    コア: " + CpuCoreCountText +
                    "    論理プロセッサ数: " + CpuLogicalProcessorCountText;
            }
        }

        private static string FormatCpuCount(int? count)
        {
            return count.HasValue && count.Value > 0 ? count.Value.ToString(CultureInfo.InvariantCulture) : "取得不可";
        }

        public string CpuBaseSpeedText
        {
            get
            {
                if (!(CpuBaseSpeedMHz > 0 && CpuBaseSpeedMHz < Double.PositiveInfinity))
                    return "取得不可";
                if (CpuBaseSpeedMHz.Value >= 1000.0)
                    return (CpuBaseSpeedMHz.Value / 1000.0).ToString("0.00", CultureInfo.InvariantCulture) + " GHz";
                return CpuBaseSpeedMHz.Value.ToString("0", CultureInfo.InvariantCulture) + " MHz";
            }
        }
    }

    internal sealed class SensorRecord
    {
        public string HardwareIdentifier { get; set; }
        public string Identifier { get; set; }
        public string HardwareType { get; set; }
        public string HardwareName { get; set; }
        public string Path { get; set; }
        public string SensorName { get; set; }
        public string SensorType { get; set; }
        public double? Value { get; set; }

        public bool IsCpu { get { return String.Equals(HardwareType, "Cpu", StringComparison.OrdinalIgnoreCase); } }
        public string HardwareKey { get { return HardwareIdentifier ?? Path ?? HardwareName ?? String.Empty; } }
        public string SensorKey { get { return Identifier ?? (HardwareKey + "|" + SensorName); } }
    }

    public sealed class SensorSnapshot
    {
        public DateTime Timestamp { get; set; }
        public double? TemperatureC { get; set; }
        public double? CpuLoadPercent { get; set; }
        public double? CpuClockGHz { get; set; }
        public WindowsPowerMode? PowerMode { get; set; }
        public double? DynamicPl1W { get; set; }
        public double? CpuPackagePowerW { get; set; }
        public double? FanRpm { get; set; }
        public double? FanControlPercent { get; set; }
        public bool FanSensorAvailable { get; set; }
        public bool TemperatureIsCpuDirect { get; set; }
        public string TemperatureSensorName { get; set; }
        public string FanSensorName { get; set; }
        public string SensorSource { get; set; }
        public string Error { get; set; }
        public bool LowLevelDriverInstalled { get; set; }
        internal bool LowLevelDriverOutdated { get; set; }
        public bool LowLevelDriverLoaded { get; set; }
        public bool ProcessElevated { get; set; }
        public string LowLevelDriverVersion { get; set; }
        public string TemperatureFailureReason { get; set; }

        public SensorSnapshot()
        {
            Timestamp = DateTime.Now;
            TemperatureSensorName = "未検出";
            FanSensorName = "未検出";
            SensorSource = "未検出";
            Error = String.Empty;
            LowLevelDriverVersion = "未導入";
            TemperatureFailureReason = String.Empty;
        }

        public bool HasUsableTemperature
        {
            get { return TemperatureC > 0 && TemperatureC < Double.PositiveInfinity; }
        }

        // A partial maximum is useful for alerts, but cannot protect a load test.
        internal string PartialTemperatureSource { get; set; }
        internal bool HasCompleteTemperature
        {
            get { return HasUsableTemperature && PartialTemperatureSource == null; }
        }

        internal static bool IsValidCpuLoad(double? percent)
        {
            return percent >= 0 && percent <= 100.5;
        }

        internal TelemetrySample ToSample(TestPhase phase, double elapsed)
        {
            return new TelemetrySample
            {
                Timestamp = this.Timestamp,
                ElapsedSeconds = elapsed,
                Phase = phase,
                TemperatureC = HasUsableTemperature ? this.TemperatureC : null,
                TemperatureIsCpuDirect = this.TemperatureIsCpuDirect,
                PartialTemperatureSource = this.PartialTemperatureSource,
                CpuLoadPercent = IsValidCpuLoad(CpuLoadPercent) ? CpuLoadPercent : null,
                CpuClockGHz = this.CpuClockGHz,
                PowerMode = this.PowerMode,
                DynamicPl1W = this.DynamicPl1W,
                CpuPackagePowerW = this.CpuPackagePowerW,
                FanRpm = this.FanRpm,
                FanControlPercent = this.FanControlPercent,
                FanSensorAvailable = this.FanSensorAvailable,
                TemperatureSensorName = this.TemperatureSensorName,
                FanSensorName = this.FanSensorName,
                SensorSource = this.SensorSource
            };
        }
    }

    public sealed class TelemetrySample
    {
        internal const int MaxIntervalSeconds = 3;
        internal bool TemperatureIsCpuDirect { get; set; }
        internal string PartialTemperatureSource { get; set; }
        internal bool StartsNewSeries { get; set; }

        internal bool CanFollow(TelemetrySample previous, bool temperatureSeries)
        {
            if (StartsNewSeries || (temperatureSeries && (TemperatureIsCpuDirect != previous.TemperatureIsCpuDirect ||
                PartialTemperatureSource != previous.PartialTemperatureSource)))
                return false;

            double elapsed = ElapsedSeconds - previous.ElapsedSeconds;
            double interval = (Timestamp - previous.Timestamp).TotalSeconds;
            return elapsed >= 0 && elapsed <= MaxIntervalSeconds && interval >= 0 && interval <= MaxIntervalSeconds;
        }

        public DateTime Timestamp { get; set; }
        public double ElapsedSeconds { get; set; }
        public TestPhase Phase { get; set; }
        public double? TemperatureC { get; set; }
        public double? CpuLoadPercent { get; set; }
        public double? CpuClockGHz { get; set; }
        public WindowsPowerMode? PowerMode { get; set; }
        public double? DynamicPl1W { get; set; }
        public double? CpuPackagePowerW { get; set; }
        public double? FanRpm { get; set; }
        public double? FanControlPercent { get; set; }
        public bool FanSensorAvailable { get; set; }
        public string TemperatureSensorName { get; set; }
        public string FanSensorName { get; set; }
        public string SensorSource { get; set; }
    }

    public sealed class TestDurations
    {
        public int IdleSeconds { get; set; }
        public int LoadSeconds { get; set; }
        public int CooldownSeconds { get; set; }

        public int TotalSeconds
        {
            get { return IdleSeconds + LoadSeconds + CooldownSeconds; }
        }

        public static TestDurations Quick()
        {
            return new TestDurations { IdleSeconds = 10, LoadSeconds = 30, CooldownSeconds = 30 };
        }

        public static TestDurations Standard()
        {
            return new TestDurations { IdleSeconds = 20, LoadSeconds = 60, CooldownSeconds = 60 };
        }

        public static TestDurations Thorough()
        {
            return new TestDurations { IdleSeconds = 30, LoadSeconds = 120, CooldownSeconds = 120 };
        }
    }

    public sealed class EvaluationResult
    {
        public VerdictLevel Level { get; set; }
        public string Verdict { get; set; }
        public string Basis { get; set; }
        public string Limitation { get; set; }
        public string RecommendedAction { get; set; }
        public bool DirectRpmAssessment { get; set; }
        public bool CompletedAllPhases { get; set; }
        public double? BaselineTemperatureC { get; set; }
        public double? MaximumTemperatureC { get; set; }
        public double? CooldownEndTemperatureC { get; set; }
        public double? CooldownDropC { get; set; }
        public string CooldownChangeText
        {
            get
            {
                if (!CooldownDropC.HasValue) return "未測定";
                double drop = Math.Round(CooldownDropC.Value, 1, MidpointRounding.AwayFromZero);
                if (drop == 0) return "0.0℃";
                return Math.Abs(drop).ToString("0.0", CultureInfo.InvariantCulture) + (drop > 0 ? "℃低下" : "℃上昇");
            }
        }
        public double? BaselineFanRpm { get; set; }
        public double? MaximumFanRpm { get; set; }
        public double? FanIncreaseRpm { get; set; }
        public double? LoadEndTemperatureSlopePerSecond { get; set; }
        public double SafetyCutoffC { get; set; }
        public List<string> Notes { get; private set; }

        public EvaluationResult()
        {
            Level = VerdictLevel.Unknown;
            Verdict = "未判定";
            Basis = "測定データがありません。";
            Limitation = "";
            RecommendedAction = "";
            Notes = new List<string>();
        }
    }

    public sealed class SavedReport
    {
        public string HtmlPath { get; set; }
        public string CsvPath { get; set; }
    }
}
