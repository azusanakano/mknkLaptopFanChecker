using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Mknk.LaptopFanChecker
{
    internal enum DriverAction { None, InstallOrUpdate, Repair }

    public static class SensorDiagnostics
    {
        internal const string ReportUnavailable = "センサー一覧を取得できませんでした。";

        internal static DriverAction ManualDriverAction(SensorSnapshot reading, bool demo)
        {
            if (demo || reading == null || reading.HasUsableTemperature) return DriverAction.None;
            if (reading.LowLevelDriverOutdated) return DriverAction.InstallOrUpdate;
            if (reading.LowLevelDriverLoaded) return DriverAction.None;
            if (!reading.LowLevelDriverInstalled) return DriverAction.InstallOrUpdate;
            return reading.ProcessElevated ? DriverAction.Repair : DriverAction.None;
        }

        internal static string BuildReport(SystemProfile profile, SensorSnapshot reading, IList<SensorRecord> records,
            Version requiredDriverVersion, string openError)
        {
            if (reading == null) return ReportUnavailable;

            StringBuilder builder = new StringBuilder();
            builder.AppendLine("ネコシステム社 CPUファンチェッカー - センサー一覧");
            builder.AppendLine("取得日時: " + reading.Timestamp.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            builder.AppendLine("PC: " + profile.DisplayName);
            builder.AppendLine("CPU: " + profile.CpuName);
            builder.AppendLine("CPU構成（Windows）: " + profile.CpuTopologyText);
            builder.AppendLine("CPU基本速度（Windows ProcessorInformation）: " + profile.CpuBaseSpeedText);
            builder.AppendLine("CPU実働速度（コア平均）: " + CpuClockMetrics.FormatGHz(reading.CpuClockGHz));
            builder.AppendLine("Windows 電源モード: " + PowerMetrics.FormatMode(reading.PowerMode));
            builder.AppendLine("動的PL1（Intel MMIO）: " + PowerMetrics.FormatWatts(reading.DynamicPl1W));
            builder.AppendLine("CPU消費電力（CPU Package）: " + PowerMetrics.FormatWatts(reading.CpuPackagePowerW));
            builder.AppendLine("管理者権限: " + (reading.ProcessElevated ? "あり" : "なし"));
            builder.AppendLine("PawnIO必要版: " + requiredDriverVersion);
            builder.AppendLine("PawnIO導入版: " + reading.LowLevelDriverVersion);
            builder.AppendLine("PawnIO接続: " + (reading.LowLevelDriverLoaded ? "成功" : "失敗"));
            if (!String.IsNullOrWhiteSpace(reading.TemperatureFailureReason))
                builder.AppendLine("温度取得診断: " + reading.TemperatureFailureReason);
            if (!String.IsNullOrWhiteSpace(openError))
                builder.AppendLine("初期化メモ: " + openError);
            builder.AppendLine();

            if (records.Count == 0)
            {
                builder.AppendLine("LibreHardwareMonitorのセンサーは検出されませんでした。");
                builder.AppendLine("管理者権限、BIOS/EC対応、他の監視ソフトとの競合を確認してください。");
            }
            else
            {
                foreach (SensorRecord record in records.OrderBy(r => r.Path).ThenBy(r => r.SensorType).ThenBy(r => r.SensorName))
                {
                    builder.Append(record.Path).Append(" | ")
                        .Append(record.SensorType).Append(" | ")
                        .Append(record.SensorName).Append(" = ")
                        .AppendLine(record.Value.HasValue ? record.Value.Value.ToString("0.###", CultureInfo.InvariantCulture) : "null");
                }
            }
            return builder.ToString();
        }

        internal static bool NeedsDriverUpdate(Version installed, Version required)
        {
            if (installed == null || required == null) return false;
            // The uninstall entry can omit a zero revision (2.2.0 vs 2.2.0.0).
            if (installed.Build >= 0 && installed.Revision < 0)
                installed = new Version(installed.Major, installed.Minor, installed.Build, 0);
            return installed < required;
        }

        public static string ExplainMissingTemperature(
            Version installedDriverVersion,
            Version requiredDriverVersion,
            bool driverLoaded,
            bool processElevated,
            int cpuTemperatureSensorCount)
        {
            if (installedDriverVersion == null)
                return "PawnIOセンサードライバー未導入";

            if (NeedsDriverUpdate(installedDriverVersion, requiredDriverVersion))
                return "PawnIO " + installedDriverVersion + " は古いため " + requiredDriverVersion + " 以上へ更新が必要";

            if (!processElevated)
                return "管理者権限がないためPawnIOへ接続できません";

            if (!driverLoaded)
                return "PawnIOドライバーへ接続できません（PC再起動またはドライバー修復が必要）";

            if (cpuTemperatureSensorCount > 0)
                return "CPU温度センサーは検出しましたが値を読めません（BIOS・他ソフト競合を確認）";

            return "CPU温度センサーを列挙できません（BIOS・機種対応を確認）";
        }
    }
}
