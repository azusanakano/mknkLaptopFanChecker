using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Mknk.LaptopFanChecker
{
    internal static class PowerMetrics
    {
        // Screening criteria for a repeat test, not processor ratings or proof of throttling.
        private const double LowWatts = 8.0;
        private const int Window = 5;

        public static double? PackageWatts(IEnumerable<SensorRecord> records, int? sockets)
        {
            var cpus = records.Where(r => r.IsCpu).GroupBy(r => r.HardwareKey).ToList();
            if (cpus.Count == 0 || (sockets.HasValue && cpus.Count != sockets.Value)) return null;
            double total = 0;
            foreach (var cpu in cpus)
            {
                SensorRecord package = cpu.FirstOrDefault(r => String.Equals(r.SensorType, "Power", StringComparison.OrdinalIgnoreCase) &&
                    (String.Equals(r.SensorName, "CPU Package", StringComparison.OrdinalIgnoreCase) ||
                     String.Equals(r.SensorName, "Package", StringComparison.OrdinalIgnoreCase)));
                if (package == null || !Valid(package.Value)) return null;
                total += package.Value.Value;
            }
            return total;
        }

        // Intel PACKAGE_POWER_SKU_UNIT[3:0] and PACKAGE_RAPL_LIMIT[15:0] (MCHBAR).
        public static double? DecodeDynamicPl1(uint units, uint limit)
        {
            if (units == UInt32.MaxValue || limit == UInt32.MaxValue || (limit & 0x8000) == 0) return null;
            double watts = (limit & 0x7fff) / (double)(1 << (int)(units & 0xf));
            return Valid(watts) ? (double?)watts : null;
        }

        public static bool Valid(double? watts)
        {
            return watts > 0 && watts <= 1000;
        }

        public static string FormatWatts(double? watts)
        {
            return Valid(watts) ? watts.Value.ToString("0.0", CultureInfo.InvariantCulture) + " W" : "取得不可";
        }

        public static bool IsEfficiencyMode(WindowsPowerMode? mode)
        {
            return mode == WindowsPowerMode.BatterySaver || mode == WindowsPowerMode.BetterBattery;
        }

        public static string FormatMode(WindowsPowerMode? mode)
        {
            switch (mode)
            {
                case WindowsPowerMode.BatterySaver: return "省エネ機能";
                case WindowsPowerMode.BetterBattery: return "電力効率優先";
                case WindowsPowerMode.Balanced: return "バランス";
                case WindowsPowerMode.HighPerformance: return "高パフォーマンス";
                case WindowsPowerMode.MaxPerformance: return "最適なパフォーマンス";
                case WindowsPowerMode.GameMode: return "ゲームモード";
                case WindowsPowerMode.MixedReality: return "Mixed Reality";
                default: return "取得不可";
            }
        }

        public static bool NeedsPowerCheck(WindowsPowerMode? mode, double? pl1)
        {
            return IsEfficiencyMode(mode) || (Valid(pl1) && pl1 <= LowWatts);
        }

        internal static bool RequiresReconfirmation(SensorSnapshot shown, SensorSnapshot latest)
        {
            if (latest == null || !latest.HasCompleteTemperature) return false;
            return latest.PowerMode != shown.PowerMode ||
                (!NeedsPowerCheck(shown.PowerMode, shown.DynamicPl1W) &&
                  NeedsPowerCheck(latest.PowerMode, latest.DynamicPl1W));
        }

        public static string Preflight(WindowsPowerMode? mode, double? pl1)
        {
            string message = "Windows 電源モード　" + FormatMode(mode) + "　　動的PL1　" + FormatWatts(pl1);
            if (NeedsPowerCheck(mode, pl1))
                return message + "\r\n電力制限で十分に発熱しない可能性があります。AC接続と電源モードを確認してください。";
            if (!mode.HasValue)
                return message + "\r\nWindowsの設定で電源モードを確認してください。";
            return message;
        }

        private struct LoadReference
        {
            public double Watts;
            public double TemperatureC;
        }

        public static string FindRestriction(List<TelemetrySample> load)
        {
            double priorLimit = 0;
            List<LoadReference> earlier = new List<LoadReference>();
            for (int i = 0; i + Window <= load.Count; i++)
            {
                List<TelemetrySample> block = load.GetRange(i, Window);
                if (block[Window - 1].ElapsedSeconds - block[0].ElapsedSeconds > 8) continue;
                bool haveLimit = block.All(s => Valid(s.DynamicPl1W));
                bool havePower = block.All(s => Valid(s.CpuPackagePowerW));
                bool busy = block.All(s => SensorSnapshot.IsValidCpuLoad(s.CpuLoadPercent) && s.CpuLoadPercent >= 60);
                bool lowLimit = haveLimit && block.All(s => s.DynamicPl1W <= LowWatts);
                bool lowPower = havePower && busy && block.All(s => s.CpuPackagePowerW <= LowWatts);
                bool reducedLimit = haveLimit && block.All(s => s.DynamicPl1W <= priorLimit * 0.75) &&
                    (!havePower || block.All(s => s.CpuPackagePowerW >= s.DynamicPl1W * 0.85));

                // Keep temperature and watts paired. An early turbo burst and a later hot
                // interval at unchanged power must not combine into a fictitious drop.
                bool powerAndHeatFell = false;
                if (havePower && busy && block.All(s => s.TemperatureC.HasValue))
                {
                    double watts = block.Max(s => s.CpuPackagePowerW.Value);
                    double temperature = block.Max(s => s.TemperatureC.Value);
                    powerAndHeatFell = earlier.Any(r => watts <= r.Watts * 0.70 && temperature <= r.TemperatureC - 4);
                    earlier.Add(new LoadReference {
                        Watts = block.Min(s => s.CpuPackagePowerW.Value),
                        TemperatureC = block.Min(s => s.TemperatureC.Value)
                    });
                }
                if (lowLimit || lowPower || reducedLimit || powerAndHeatFell)
                {
                    string reason = reducedLimit ? "負荷中に動的PL1が低下しました。" :
                        lowLimit ? "負荷中の動的PL1が低い状態です。" :
                        lowPower ? "高負荷でもCPU消費電力が低い状態です。" : "高負荷のまま消費電力と温度が低下しました。";
                    return reason + " 動的PL1 " + FormatWatts(block.Where(s => Valid(s.DynamicPl1W)).Average(s => s.DynamicPl1W)) +
                        "、CPU消費電力 " + FormatWatts(block.Where(s => Valid(s.CpuPackagePowerW)).Average(s => s.CpuPackagePowerW)) + "。";
                }
                if (block.All(s => IsEfficiencyMode(s.PowerMode) && !Valid(s.CpuPackagePowerW)))
                    return "省電力モードでCPU消費電力を取得できず、負荷中の発熱量を確認できません。";

                // Compare sustained levels. A one-sample boost must not establish the reference.
                if (haveLimit) priorLimit = Math.Max(priorLimit, block.Min(s => s.DynamicPl1W.Value));
            }
            return null;
        }
    }
}
