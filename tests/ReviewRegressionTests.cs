using System;
using System.Collections.Generic;
using System.IO;
using Mknk.LaptopFanChecker;

internal static class ReviewRegressionTests
{
    public static void Run(Action<bool, string> assert)
    {
        CheckTemperatureCoverage(assert);
        CheckPreflight(assert);
        CheckMeasurements(assert);
        CheckPortableSettings(assert);
        CheckDriverActions(assert);
        CheckTaskRemoval(assert);
    }

    private static void CheckTaskRemoval(Action<bool, string> assert)
    {
        var commands = new List<string>();
        string error = StartupTaskManager.RemoveScheduledTask(command => {
            commands.Add(command);
            return new StartupTaskManager.ProcessResult { ExitCode = -1, Output = "timeout" };
        });
        assert(error != null && error.Contains("timeout") && commands.Count == 1 && commands[0].StartsWith("/Query "),
            "an interrupted startup query cannot confirm removal");
        error = StartupTaskManager.RemoveScheduledTask(command =>
            new StartupTaskManager.ProcessResult { ExitCode = 1, Output = "access denied" });
        assert(error != null && error.Contains("access denied"), "a failed task query cannot prove absence");
        commands.Clear();
        error = StartupTaskManager.RemoveScheduledTask(command => {
            commands.Add(command);
            return new StartupTaskManager.ProcessResult { ExitCode = 0 };
        });
        assert(error == null && commands.Count == 2 && commands[0].StartsWith("/Query ") && commands[1].StartsWith("/Delete "),
            "remove only a task found by the query");
        error = StartupTaskManager.RemoveScheduledTask(command => command.StartsWith("/Query ")
            ? new StartupTaskManager.ProcessResult { ExitCode = 0 }
            : new StartupTaskManager.ProcessResult { ExitCode = 1, Output = "denied" });
        assert(error != null && error.Contains("denied"), "retain a task deletion failure");
    }

    private static SensorRecord Cpu(string id, double value)
    {
        return new SensorRecord { HardwareType = "Cpu", HardwareIdentifier = id, HardwareName = id,
            SensorName = "CPU Package", SensorType = "Temperature", Value = value };
    }

    private static SensorSnapshot Reading(double first, double second)
    {
        var snapshot = new SensorSnapshot { Timestamp = new DateTime(2026, 1, 1) };
        CoolingSensorSelection.SelectTemperature(new[] { Cpu("A", first), Cpu("B", second) }, snapshot);
        return snapshot;
    }

    private static void CheckTemperatureCoverage(Action<bool, string> assert)
    {
        var both = Reading(55, 78);
        var partial = Reading(61, Double.NaN);
        var hot = Reading(92, Double.NaN);
        assert(both.TemperatureC == 78 && partial.TemperatureC == 61, "keep the highest available reading visible");
        var missing = new SensorSnapshot();
        CoolingSensorSelection.SelectTemperature(new[] { Cpu("A", 55) }, missing, 2);
        assert(!missing.HasCompleteTemperature && missing.HasUsableTemperature, "missing socket without any records");
        var interrupted = new SensorSnapshot();
        CoolingSensorSelection.SelectTemperature(new[] { Cpu("A", 54) }, interrupted, 1, true);
        assert(!interrupted.HasCompleteTemperature && interrupted.TemperatureC == 54, "interrupted enumeration");
        assert(both.HasCompleteTemperature && new SensorSnapshot { TemperatureC = 47 }.HasCompleteTemperature,
            "complete direct readings and the confirmed ACPI fallback remain usable");
        assert(!PowerMetrics.RequiresReconfirmation(both, missing), "missing temperatures exit confirmation");
        var selector = new CoolingSensorSelection();
        selector.SelectCpuMetrics(new[] { Cpu("A", 65), Cpu("B", 55) }, new SensorSnapshot(), null, false);
        selector.Reset();
        var afterReload = new SensorSnapshot();
        var watts = Cpu("A", 9);
        watts.SensorType = "Power";
        selector.SelectCpuMetrics(new[] { Cpu("A", 58), watts }, afterReload, null, false);
        assert(!afterReload.HasCompleteTemperature && !afterReload.CpuPackagePowerW.HasValue,
            "a previously detected socket is still required after reload without system topology");
        var restored = new SensorSnapshot();
        selector.SelectCpuMetrics(new[] { Cpu("A", 71), Cpu("B", 81) }, restored, null, false);
        assert(restored.HasCompleteTemperature && restored.TemperatureC == 81, "all sockets returned");
        foreach (int second in new[] { 0, 10, 11, 40, 41 })
        {
            var test = new FanTestSession(second == 0 ? partial : both, TestDurations.Quick(), 80, 92);
            for (int i = 1; i <= second; i++) test.Record(i == second ? partial : both, i);
            assert(!test.IsActive && test.Samples.Count == second &&
                FanTestEvaluator.Evaluate(test.Samples, 92, true, false, test.Phase).Level == VerdictLevel.Unknown,
                "partial CPU temperatures must stop the test at second " + second);
        }
        var unsafeTest = new FanTestSession(both, TestDurations.Quick(), 80, 92);
        unsafeTest.Record(hot, 1);
        assert(unsafeTest.Phase == TestPhase.SafetyStop && unsafeTest.Samples[1].Phase == TestPhase.SafetyStop,
            "a partial reading at 92 C still trips protection and stays outside averages");
        var monitor = new MonitoringSession();
        var settings = new AppSettings();
        monitor.Record(both, settings);
        monitor.Record(partial, settings);
        monitor.Record(both, settings);
        var chart = monitor.Samples;
        assert(!chart[1].CanFollow(chart[0], true) && !chart[2].CanFollow(chart[1], true) &&
            chart[2].CanFollow(chart[1], false), "a partial reading breaks only the temperature series");
        assert(monitor.Record(hot, settings) != null && monitor.CurrentAlert.Critical,
            "monitor still alerts on a hot partial reading");
        monitor.Record(partial, settings);
        monitor.Record(Reading(Double.NaN, 60), settings);
        assert(chart[4].CanFollow(chart[3], true) && !chart[5].CanFollow(chart[4], true),
            "partial temperature history can continue only on the same sockets");
    }

    private static void CheckPreflight(Action<bool, string> assert)
    {
        var shown = new SensorSnapshot { TemperatureC = 50, PowerMode = WindowsPowerMode.Balanced, DynamicPl1W = 25 };
        var latest = new SensorSnapshot { TemperatureC = 51, PowerMode = shown.PowerMode, DynamicPl1W = 7 };
        assert(PowerMetrics.RequiresReconfirmation(shown, latest), "PL1 fell while confirmation was open");
        latest.DynamicPl1W = 24;
        assert(!PowerMetrics.RequiresReconfirmation(shown, latest), "ordinary PL1 changes need no new confirmation");
        shown.DynamicPl1W = 7;
        latest.DynamicPl1W = 6;
        assert(!PowerMetrics.RequiresReconfirmation(shown, latest), "do not repeat a warning already shown");
        latest.PowerMode = WindowsPowerMode.BetterBattery;
        assert(PowerMetrics.RequiresReconfirmation(shown, latest), "power mode change still needs confirmation");
        latest.TemperatureC = null;
        assert(!PowerMetrics.RequiresReconfirmation(shown, latest) && !PowerMetrics.RequiresReconfirmation(shown, null),
            "leave the confirmation loop when sensors are lost");
    }

    private static void CheckMeasurements(Action<bool, string> assert)
    {
        foreach (double invalid in new[] { Double.PositiveInfinity, Double.NaN })
            assert(new SystemProfile { CpuBaseSpeedMHz = invalid }.CpuBaseSpeedText == "取得不可",
                "reject nonfinite CPU base speed " + invalid);
        var reading = new SensorSnapshot { CpuLoadPercent = 255 };
        assert(!reading.ToSample(TestPhase.Load, 0).CpuLoadPercent.HasValue, "invalid CPU load is missing");
        var samples = new List<TelemetrySample>();
        for (int i = 0; i < 10; i++)
            samples.Add(new TelemetrySample { CpuLoadPercent = 255, CpuPackagePowerW = 5, ElapsedSeconds = i });
        assert(String.IsNullOrEmpty(PowerMetrics.FindRestriction(samples)), "invalid load does not prove power throttling");
        var output = new StringWriter();
        ReportWriter.WriteCsv(output, new[] { new TelemetrySample(), new TelemetrySample { FanRpm = 0, FanSensorAvailable = true } });
        var rows = output.ToString().Split('\n');
        assert(rows[1].Contains(",\"\",\"\",\"\",\"\",\"false\",") && rows[2].Contains(",\"0\",\"\",\"true\","),
            "CSV distinguishes four missing numbers from measured zero RPM");
    }

    private static void CheckPortableSettings(Action<bool, string> assert)
    {
        string legacy = Path.GetTempFileName();
        string portable = legacy + ".portable";
        try
        {
            File.WriteAllText(legacy, "MetricOverlayEnabled=True");
            assert(!AppSettings.LoadPortable(portable, legacy, true).MetricOverlayEnabled,
                "a fresh demo must not inherit a hidden window from this PC");
            assert(AppSettings.LoadPortable(portable, legacy, false).MetricOverlayEnabled, "normal legacy fallback");
            File.WriteAllText(portable, "AbsoluteAlertC=89");
            assert(AppSettings.LoadPortable(portable, legacy, true).AbsoluteAlertC == 89, "demo respects portable settings");
        }
        finally { File.Delete(legacy); File.Delete(portable); }

        DateTime now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var policy = new SmartBoostPolicy(now.AddDays(2));
        bool early = false;
        for (int seconds = 0; seconds < 1800; seconds += 10)
            early |= policy.ShouldRun(now.AddSeconds(seconds), true, true, false);
        assert(!early && policy.ShouldRun(now.AddMinutes(30), true, true, false),
            "a future timestamp must still allow a retry after one full cooldown");
    }

    private static void CheckDriverActions(Action<bool, string> assert)
    {
        var s = new SensorSnapshot();
        assert(SensorDiagnostics.ManualDriverAction(s, true) == DriverAction.None, "demo never offers a driver");
        assert(SensorDiagnostics.ManualDriverAction(s, false) == DriverAction.InstallOrUpdate, "missing driver");
        s.LowLevelDriverInstalled = true;
        assert(SensorDiagnostics.ManualDriverAction(s, false) == DriverAction.None, "missing permissions do not call for repair");
        s.ProcessElevated = true;
        assert(SensorDiagnostics.ManualDriverAction(s, false) == DriverAction.Repair, "disconnected installed driver");
        s.LowLevelDriverLoaded = true;
        assert(SensorDiagnostics.ManualDriverAction(s, false) == DriverAction.None, "do not reinstall a connected driver");
        s.LowLevelDriverOutdated = true;
        assert(SensorDiagnostics.ManualDriverAction(s, false) == DriverAction.InstallOrUpdate,
            "missing temperature with an outdated driver can still offer an update");
        s.TemperatureC = 60;
        assert(SensorDiagnostics.ManualDriverAction(s, false) == DriverAction.None, "working temperature needs no repair");
    }
}
