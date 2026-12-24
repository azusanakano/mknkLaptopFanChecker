using System;
using System.Collections.Generic;
using System.Linq;

namespace Mknk.LaptopFanChecker
{
    internal sealed class CoolingSensorSelection
    {
        private string _fanKey;
        private int _observedSocketCount;

        // Re-detecting a fan must not forget a previously visible CPU.
        public void Reset() { _fanKey = null; }

        public void SelectCpuMetrics(IList<SensorRecord> records, SensorSnapshot snapshot, int? sockets, bool interrupted)
        {
            int detected = records.Where(r => r.IsCpu).Select(r => r.HardwareKey).Distinct().Count();
            _observedSocketCount = Math.Max(_observedSocketCount, detected);
            int expected = Math.Max(sockets.GetValueOrDefault(), _observedSocketCount);
            SelectTemperature(records, snapshot, expected, interrupted);
            SelectCpuLoad(records, snapshot);
            snapshot.CpuClockGHz = CpuClockMetrics.SelectGHz(records);
            if (!interrupted && detected >= expected)
                snapshot.CpuPackagePowerW = PowerMetrics.PackageWatts(records, sockets);
        }

        public static void SelectTemperature(IList<SensorRecord> records, SensorSnapshot snapshot,
            int? expectedSockets = null, bool interrupted = false)
        {
            List<SensorRecord> candidates = records.Where(r => r.IsCpu && Is(r.SensorType, "Temperature") &&
                Valid(r.Value, 0.01, 125.99) && !Contains(r.SensorName, "distance") && !Contains(r.SensorName, "tjmax")).ToList();
            // Tctl can include a control offset. Prefer the actual die temperature on the same CPU.
            HashSet<string> hasTdie = new HashSet<string>(candidates.Where(r => Contains(r.SensorName, "tdie")).Select(r => r.HardwareKey));
            SensorRecord selected = candidates.Where(r => !(Contains(r.SensorName, "tctl") && !Contains(r.SensorName, "tdie") && hasTdie.Contains(r.HardwareKey)))
                .OrderByDescending(r => r.Value.Value).FirstOrDefault();
            if (selected == null) return;
            snapshot.TemperatureC = selected.Value;
            snapshot.TemperatureSensorName = selected.SensorName + " / " + selected.HardwareName;
            snapshot.TemperatureIsCpuDirect = true;
            var measured = new HashSet<string>(candidates.Select(r => r.HardwareKey));
            if (interrupted || measured.Count < expectedSockets || records.Any(r => r.IsCpu && !measured.Contains(r.HardwareKey)))
            {
                snapshot.PartialTemperatureSource = String.Join("\n", measured.OrderBy(k => k, StringComparer.Ordinal));
                snapshot.TemperatureSensorName = "一部のみ / " + snapshot.TemperatureSensorName;
                snapshot.TemperatureFailureReason = interrupted
                    ? "センサーの読み取りが途中で中断しました。"
                    : "温度を取得できないCPUがあります。取得できた中の最高温度を表示します。";
            }
        }

        public static void SelectCpuLoad(IList<SensorRecord> records, SensorSnapshot snapshot)
        {
            double sum = 0.0;
            int weights = 0;
            var loads = records.Where(r => r.IsCpu && Is(r.SensorType, "Load") && SensorSnapshot.IsValidCpuLoad(r.Value));
            foreach (IGrouping<string, SensorRecord> cpu in loads.GroupBy(r => r.HardwareKey))
            {
                SensorRecord total = cpu.FirstOrDefault(r => Contains(r.SensorName, "total"));
                List<SensorRecord> cores = cpu.Where(r => Contains(r.SensorName, "core") && !Contains(r.SensorName, "max") && !Contains(r.SensorName, "average")).ToList();
                if (total == null && cores.Count == 0) continue;
                int weight = Math.Max(1, cores.Count);
                sum += (total != null ? total.Value.Value : cores.Average(r => r.Value.Value)) * weight;
                weights += weight;
            }
            snapshot.CpuLoadPercent = weights == 0 ? null : (double?)(sum / weights);
        }

        public void SelectFan(IList<SensorRecord> records, SensorSnapshot snapshot)
        {
            // Lock only after a valid reading (including zero). Later gaps must not switch fans.
            var candidates = records.Where(r => Is(r.SensorType, "Fan") && Valid(r.Value, 0, 30000) && IsCpuFan(r));
            SensorRecord selected = _fanKey == null
                ? candidates.OrderBy(r => r.SensorKey, StringComparer.Ordinal).FirstOrDefault()
                : candidates.FirstOrDefault(r => r.SensorKey == _fanKey);
            if (selected == null) return;
            _fanKey = selected.SensorKey;
            snapshot.FanSensorAvailable = true;
            snapshot.FanRpm = selected.Value;
            snapshot.FanSensorName = selected.SensorName + " / " + selected.HardwareName;
            SensorRecord control = records.FirstOrDefault(r => Is(r.SensorType, "Control") &&
                r.HardwareKey == selected.HardwareKey && Is(r.SensorName, selected.SensorName) && Valid(r.Value, 0, 100));
            if (control != null) snapshot.FanControlPercent = control.Value;
        }

        private static bool IsCpuFan(SensorRecord record)
        {
            string name = (record.SensorName ?? String.Empty).ToLowerInvariant();
            if (Contains(record.HardwareType, "gpu") || name.Contains("gpu") || name.Contains("pump") || name.Contains("ポンプ") ||
                name.Contains("chassis") || name.Contains("case") || name.Contains("system") || name.Contains("sys") || name.Contains("psu") || name.Contains("aio"))
                return false;
            return name.StartsWith("cpu", StringComparison.Ordinal) || name.StartsWith("processor", StringComparison.Ordinal) || record.IsCpu;
        }

        private static bool Contains(string value, string token) { return (value ?? String.Empty).IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0; }
        private static bool Is(string left, string right) { return String.Equals(left, right, StringComparison.OrdinalIgnoreCase); }
        private static bool Valid(double? value, double min, double max) { return value.HasValue && value.Value >= min && value.Value <= max; }
    }
}
