using System;
using Mknk.LaptopFanChecker;

internal static class FanTestSessionTests
{
    private static SensorSnapshot Reading(double? temperature, bool direct = true)
    {
        return new SensorSnapshot {
            Timestamp = new DateTime(2026, 1, 1), TemperatureC = temperature,
            TemperatureIsCpuDirect = direct, CpuLoadPercent = 80, CpuClockGHz = 2.6,
            PowerMode = WindowsPowerMode.Balanced, DynamicPl1W = 25, CpuPackagePowerW = 21
        };
    }

    public static void Run(Action<bool, string> assert)
    {
        var durations = TestDurations.Quick();
        var run = new FanTestSession(Reading(48), durations, 80, 92);
        durations.IdleSeconds = 100;
        for (int i = 1; i < 9; i++) run.Record(Reading(50), i);
        run.Record(Reading(50), 9.9);
        assert(run.Phase == TestPhase.Idle && run.TotalSeconds == 70, "the current run owns its preset");
        run.Record(Reading(50), 10);
        int firstLoad = run.Samples.Count;
        assert(run.Phase == TestPhase.Load && run.Samples[firstLoad - 1].Phase == TestPhase.Idle,
            "transition samples belong to the phase that produced them");
        run.RecordWorkerCount(4);
        for (int i = 11; i <= 40; i++) run.Record(Reading(84), i);
        assert(run.Phase == TestPhase.Cooldown && run.Samples[firstLoad].ElapsedSeconds == 11,
            "elapsed time controls the load interval independently of wall-clock changes");
        var sample = run.Samples[firstLoad];
        assert(sample.CpuClockGHz == 2.6 && sample.PowerMode == WindowsPowerMode.Balanced &&
            sample.DynamicPl1W == 25 && sample.CpuPackagePowerW == 21, "session retains power and clock readings");
        for (int i = 41; i <= 70; i++) run.Record(Reading(55), i);
        assert(!run.IsActive && run.Phase == TestPhase.Complete, "cooldown completes the test");
        int count = run.Samples.Count;
        run.Record(Reading(100), 71);
        run.Abort();
        assert(run.Phase == TestPhase.Complete && run.Samples.Count == count, "a finished test cannot be overwritten by a late reading");
        var result = run.Evaluate(true, false, 4);
        assert(result.Level == VerdictLevel.Normal && result.SafetyCutoffC == 92, "original cutoff governs the result");
        assert(run.Evaluate(false, true, 4).Level == VerdictLevel.Suspect, "observations still update the verdict");
        var partial = run.Evaluate(true, false, 8);
        assert(partial.Level == VerdictLevel.Caution &&
            run.Evaluate(false, true, 8).Level == VerdictLevel.Suspect, "partial CPU coverage cannot pass or hide an abnormality");
        assert(partial.RecommendedAction.Contains("再検査") && partial.Limitation.Contains("4/8"),
            "the recommendation for partial CPU coverage asks for a retest");
        assert(run.Evaluate(false, true, 8).RecommendedAction == run.Evaluate(false, true, 4).RecommendedAction,
            "partial CPU coverage preserves the abnormal noise recommendation");

        CheckTemperatureSources(assert);
        CheckSamplingIntervals(assert);
        foreach (SensorSnapshot invalid in new[] { null, Reading(null), Reading(Double.NaN), Reading(Double.PositiveInfinity),
            Reading(0), Reading(-1) })
        {
            var lost = new FanTestSession(Reading(50), TestDurations.Quick(), 80, 92);
            lost.Record(invalid, 10);
            assert(lost.Phase == TestPhase.SensorLost && lost.Samples.Count == 1 &&
                lost.Evaluate(false, false, 8).Level == VerdictLevel.Unknown, "invalid temperature stops before load");
        }
        foreach (int at in new[] { 0, 10, 40, 70 })
        {
            var hot = new FanTestSession(Reading(at == 0 ? 92 : 50), TestDurations.Quick(), 80, 92);
            for (int i = 1; i <= at; i++) hot.Record(Reading(i == at ? 92 : 55), i);
            assert(hot.Phase == TestPhase.SafetyStop && hot.Samples[at].TemperatureC == 92 &&
                hot.Evaluate(false, false, 8).Level == VerdictLevel.Suspect, "cutoff wins at second " + at);
        }
        var stopped = new FanTestSession(Reading(50, false), TestDurations.Standard(), 70, 85);
        for (int i = 1; i <= 20; i++) stopped.Record(Reading(51, false), i);
        assert(stopped.Phase == TestPhase.Load && stopped.LoadSeconds == 60, "confirmed indirect sensor can start load");
        stopped.Abort();
        var aborted = stopped.Evaluate(false, false, 8);
        assert(stopped.Phase == TestPhase.Aborted && !aborted.CompletedAllPhases && aborted.SafetyCutoffC == 85 &&
            !aborted.Limitation.Contains("負荷対象"), "new run cannot inherit parameters or worker counts");
    }

    private static void CheckSamplingIntervals(Action<bool, string> assert)
    {
        foreach (int last in new[] { 7, 37, 67 })
        {
            var run = new FanTestSession(Reading(50), TestDurations.Quick(), 80, 92);
            for (int i = 1; i <= last; i++) run.Record(Reading(60), i);
            run.Record(Reading(70), last + 3.001);
            var result = run.Evaluate(true, false, 8);
            assert(!run.IsActive && !result.CompletedAllPhases && result.Level == VerdictLevel.Unknown &&
                result.Verdict.Contains("測定") && run.Samples.Count == last + 1,
                "a gap must not cross a phase boundary after second " + last + ": " + run.Phase);
            run.Record(Reading(92), last + 5);
            assert(run.Samples.Count == last + 1, "late callbacks cannot resume an interrupted run");

            run = new FanTestSession(Reading(50), TestDurations.Quick(), 80, 92);
            for (int i = 1; i <= last; i++) run.Record(Reading(60), i);
            run.Record(Reading(70), last + 3);
            assert(run.Phase == (last == 7 ? TestPhase.Load : last == 37 ? TestPhase.Cooldown : TestPhase.Complete),
                "a three-second gap is accepted at second " + last);
        }
        var blocked = new FanTestSession(Reading(50), TestDurations.Quick(), 80, 92);
        for (int i = 1; i <= 10; i++) blocked.Record(Reading(50), i);
        assert(blocked.IsSamplingCurrent(13), "workers tolerate a three-second interval");
        blocked.Record(Reading(65), 13);
        assert(blocked.IsSamplingCurrent(16) && !blocked.IsSamplingCurrent(16.01),
            "a fresh temperature extends the worker deadline, polling alone cannot");
        blocked.Record(Reading(60), 16);
        assert(blocked.Phase == TestPhase.SamplingInterrupted && ReportWriter.PhaseName(blocked.Phase).Contains("測定"),
            "a reading queued before expiry cannot resurrect workers that already stopped");

        var hot = new FanTestSession(Reading(50), TestDurations.Quick(), 80, 92);
        hot.Record(Reading(92), 10);
        assert(hot.Phase == TestPhase.SafetyStop && hot.Evaluate(false, false, 8).MaximumTemperatureC == 92,
            "a dangerous reading still triggers protection after a delay");
    }

    private static void CheckTemperatureSources(Action<bool, string> assert)
    {
        var mixed = new FanTestSession(Reading(50, false), TestDurations.Quick(), 80, 92);
        for (int i = 1; i <= 70; i++)
        {
            bool onCpu = i > 10 && i <= 40;
            mixed.Record(Reading(onCpu ? 84 : 50, onCpu), i);
        }
        var result = mixed.Evaluate(true, false, 8);
        assert(result.Level == VerdictLevel.Unknown && !result.CooldownDropC.HasValue,
            "ACPI / CPU / ACPI must not certify a 34 C cooling drop: " + result.Verdict);

        foreach (bool direct in new[] { false, true })
        {
            foreach (int at in new[] { 10, 11, 40, 41, 70 })
            {
                var run = new FanTestSession(Reading(50, direct), TestDurations.Quick(), 80, 92);
                for (int i = 1; i < at; i++) run.Record(Reading(60, direct), i);
                run.Record(Reading(70, !direct), at);
                var changed = run.Evaluate(false, true, 8);
                assert(run.Phase == TestPhase.SensorChanged && !run.IsActive && run.Samples.Count == at && changed.Level == VerdictLevel.Unknown &&
                    changed.Verdict.Contains("取得元") && ReportWriter.PhaseName(run.Phase).Contains("変更"),
                    "stop before mixing sources at " + at + " (direct=" + direct + ")");
            }
            var hot = new FanTestSession(Reading(50, direct), TestDurations.Quick(), 80, 92);
            for (int i = 1; i <= 10; i++) hot.Record(Reading(55, direct), i);
            hot.Record(Reading(92, !direct), 11);
            var safety = hot.Evaluate(false, false, 8);
            assert(hot.Phase == TestPhase.SafetyStop && safety.Level == VerdictLevel.Suspect &&
                safety.MaximumTemperatureC == 92 && hot.Samples[11].Phase == TestPhase.SafetyStop,
                "keep a hot reading from a different source for protection only");

            var stable = new FanTestSession(Reading(50, direct), TestDurations.Quick(), 80, 92);
            for (int i = 1; i <= 70; i++)
            {
                var sample = Reading(i > 10 && i <= 40 ? 84 : 50, direct);
                sample.TemperatureSensorName = direct ? "Core " + (i % 2) : "ACPI";
                stable.Record(sample, i);
            }
            assert(stable.Phase == TestPhase.Complete && stable.Evaluate(false, false, 8).Level == VerdictLevel.Normal,
                "consistent ACPI or alternating hottest CPU cores may complete");
        }
    }
}
