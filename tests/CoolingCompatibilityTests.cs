using System;
using Mknk.LaptopFanChecker;

internal static class CoolingCompatibilityTests
{
    public static void Run(Action<bool, string> assert)
    {
        SensorSnapshot snapshot = new SensorSnapshot();
        CoolingSensorSelection selector = new CoolingSensorSelection();
        selector.SelectFan(new[] { Sensor("CPU Pump", "Fan", 2200), Sensor("Fan #1", "Fan", 600), Sensor("Chassis Fan", "Fan", 2000) }, snapshot);
        assert(!snapshot.FanSensorAvailable, "pump and unidentified desktop fans cannot certify CPU fan");
        SensorRecord first = Sensor("CPU Fan", "Fan", 500);
        SensorRecord second = Sensor("CPU Optional Fan", "Fan", 1200);
        selector.SelectFan(new[] { first, second }, snapshot);
        assert(snapshot.FanSensorAvailable && snapshot.FanRpm == 500, "select explicit CPU fan");
        second.Value = 3000;
        snapshot = new SensorSnapshot();
        selector.SelectFan(new[] { second, first }, snapshot);
        assert(snapshot.FanRpm == 500, "CPU fan identity does not follow fastest RPM");
        snapshot = new SensorSnapshot();
        selector.SelectFan(new[] { second }, snapshot);
        assert(!snapshot.FanSensorAvailable, "sensor loss does not silently switch fans");
        CheckFanSelection(assert);
        snapshot = new SensorSnapshot();
        CoolingSensorSelection.SelectTemperature(new[] { Sensor("CPU Package", "Temperature", 60, "Cpu", "cpu0"), Sensor("Core Max", "Temperature", 105, "Cpu", "cpu1") }, snapshot);
        assert(snapshot.TemperatureC == 105, "hottest socket wins over temperature label priority");
        snapshot = new SensorSnapshot();
        CoolingSensorSelection.SelectTemperature(new[] { Sensor("CPU Core Distance to TjMax", "Temperature", 95, "Cpu") }, snapshot);
        assert(!snapshot.TemperatureC.HasValue, "distance to TjMax is not a temperature");
        snapshot = new SensorSnapshot();
        CoolingSensorSelection.SelectTemperature(new[] { Sensor("Core (Tctl)", "Temperature", 95, "Cpu"), Sensor("Core (Tdie)", "Temperature", 75, "Cpu") }, snapshot);
        assert(snapshot.TemperatureC == 75, "Tdie avoids control-temperature offset");
        snapshot = new SensorSnapshot();
        CoolingSensorSelection.SelectCpuLoad(new[] { Sensor("CPU Total", "Load", 0, "Cpu", "cpu0"), Sensor("CPU Total", "Load", 100, "Cpu", "cpu1") }, snapshot);
        assert(snapshot.CpuLoadPercent == 50, "load includes all CPU sockets");
        SensorRecord[] power = {
            Sensor("CPU Cores", "Power", 6, "Cpu", "cpu0"),
            Sensor("CPU Package", "Power", 6.9, "Cpu", "cpu0"),
            Sensor("CPU Package", "Temperature", 58, "Cpu", "cpu0"),
            Sensor("CPU Package", "Power", 36, "GpuIntel", "gpu"),
            Sensor("CPU Platform", "Power", 12, "Cpu", "cpu0"),
            Sensor("PL2 Power Limit", "Power", 64, "Cpu", "cpu0")
        };
        assert(PowerMetrics.PackageWatts(power, 1) == 6.9, "select CPU package only, never cores, PL2, platform or GPU");
        assert(PowerMetrics.PackageWatts(new[] { Sensor("Package", "Power", 19, "Cpu") }, 1) == 19,
            "LibreHardwareMonitor AMD package power label");
        assert(PowerMetrics.PackageWatts(power, 2) == null, "a missing socket must not look like low total power");
        assert(PowerMetrics.PackageWatts(new[] { power[1], Sensor("CPU Package", "Power", 12, "Cpu", "cpu1") }, 2) == 18.9,
            "both sockets contribute to package power");
        foreach (double invalid in new[] { 0, -1, Double.NaN, Double.PositiveInfinity, 99999 })
        {
            power[1].Value = invalid;
            assert(PowerMetrics.PackageWatts(power, 1) == null && PowerMetrics.FormatWatts(invalid) == "取得不可",
                "unreadable package power is not zero: " + invalid);
        }
        assert(PowerMetrics.DecodeDynamicPl1(0xA0E03, 0x00fe8038) == 7.0, "PL1 enable and 56 eighth-watt units, ignoring time and clamp bits");
        assert(PowerMetrics.DecodeDynamicPl1(0xA0E02, 0x00008038) == 14.0, "PL1 uses the reported power unit");
        assert(!PowerMetrics.DecodeDynamicPl1(3, 56).HasValue && !PowerMetrics.DecodeDynamicPl1(3, 0x8000).HasValue &&
            !PowerMetrics.DecodeDynamicPl1(0xffffffff, 0xffffffff).HasValue, "disabled, zero and invalid PL1 are unavailable");
        assert(PowerMetrics.Preflight(WindowsPowerMode.BetterBattery, 7).Contains("電力効率優先") &&
            PowerMetrics.Preflight(WindowsPowerMode.BetterBattery, 7).Contains("7.0 W") &&
            PowerMetrics.Preflight(WindowsPowerMode.BatterySaver, null).Contains("制限"), "efficiency mode warns about limited heating before test");
        assert(PowerMetrics.Preflight(WindowsPowerMode.Balanced, 7).Contains("制限") &&
            !PowerMetrics.Preflight(WindowsPowerMode.Balanced, 25).Contains("制限"), "low PL1 warning independent of power mode");
        assert(PowerMetrics.Preflight(null, null).Contains("取得不可") &&
            !PowerMetrics.Preflight(null, null).Contains("バランス"), "unknown power mode is not assumed balanced");
    }

    private static void CheckFanSelection(Action<bool, string> assert)
    {
        var selection = new CoolingSensorSelection();
        var first = Sensor("CPU Fan", "Fan", 0);
        var second = Sensor("CPU Optional Fan", "Fan", 1350);
        var control = Sensor("CPU Optional Fan", "Control", 38);
        foreach (double? value in new double?[] { null, Double.NaN, Double.PositiveInfinity, -1, 30001 })
        {
            selection.Reset();
            first.Value = value;
            var snapshot = new SensorSnapshot();
            selection.SelectFan(new[] { first, second, control }, snapshot);
            assert(snapshot.FanSensorAvailable && snapshot.FanRpm == 1350 && snapshot.FanControlPercent == 38,
                "an invalid first fan must not hide a usable CPU fan and its control: " + value);
        }
        first.Value = 0;
        var locked = new SensorSnapshot();
        selection.SelectFan(new[] { first, second }, locked);
        assert(locked.FanRpm == 1350, "keep the chosen fan when the first candidate recovers");
        second.Value = null;
        var gap = new SensorSnapshot();
        selection.SelectFan(new[] { first, second, control }, gap);
        assert(!gap.FanSensorAvailable && !gap.FanRpm.HasValue && !gap.FanControlPercent.HasValue,
            "a missing value on the chosen fan leaves a gap");
        selection.Reset();
        second.Value = 30000;
        var zero = new SensorSnapshot();
        selection.SelectFan(new[] { second, first }, zero);
        assert(zero.FanSensorAvailable && zero.FanRpm == 0, "an actual zero is valid and sort order is stable");
        selection.Reset();
        first.Value = null;
        selection.SelectFan(new[] { first }, new SensorSnapshot());
        var recovered = new SensorSnapshot();
        selection.SelectFan(new[] { second }, recovered);
        assert(recovered.FanRpm == 30000, "an empty first reading does not lock selection");
    }

    private static SensorRecord Sensor(string name, string type, double value, string hardware = "SuperIO", string id = "board0")
    {
        return new SensorRecord { SensorName = name, SensorType = type, Value = value, HardwareType = hardware,
            HardwareIdentifier = id, Identifier = id + "/" + type + "/" + name, HardwareName = id, Path = id };
    }
}
