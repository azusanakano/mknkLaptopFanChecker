using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using Mknk.LaptopFanChecker;

internal static class EvaluatorTests
{
    private static int _passed;

    private static int Main()
    {
        try
        {
            DirectRpmNormal();
            CoolingNearCutoff();
            FanTestSessionTests.Run(Assert);
            MonitoringSessionTests.Run(Assert);
            ZeroRpmHotIsSuspect();
            IndirectCoolingIsNormalTrend();
            CoolingStartsAtLoadEnd();
            PowerLimitedCooling();
            PowerConditionsDoNotHideFaults();
            PowerReadingBoundaries();
            PowerReport();
            SafetyStopIsSuspect();
            AbnormalNoiseIsSuspect();
            AbortedTestIsUnknown();
            AbsoluteHeatAlert();
            RepeatedAbsoluteAlertIsSuppressed();
            SustainedHeatAlert();
            IdleHighAlert();
            RapidRiseAlert();
            InvalidReadingsDoNotTriggerHeatAlerts();
            CpuBaseSpeedFormatting();
            CpuClockSelection();
            CpuTopologyCounts();
            SmartBoostTests.Run(Assert);
            CoolingCompatibilityTests.Run(Assert);
            ReviewRegressionTests.Run(Assert);
            DesktopCoolingEvaluation();
            MetricOverlaySettingsRoundTrip();
            SettingsReplacement();
            InvalidAlertSettingsAreIsolated();
            MissingFanBaselineIsNotZero();
            StartupRunCommandUsesNativeLauncher();
            StartupTaskUsesElevatedManagedMonitor();
            PortablePathsFollowTheLauncher();
            MissingTemperatureDriverDiagnostics();
            ReportUsesLastReading();
            ReportFilesAreGenerated();
            ReportPairFailure();
            Console.WriteLine("PASS: " + _passed + " tests");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FAIL: " + ex.Message);
            return 1;
        }
    }

    private static void DirectRpmNormal()
    {
        List<TelemetrySample> samples = BuildTest(true, 50, 82, 52, 0, 3400);
        EvaluationResult result = FanTestEvaluator.Evaluate(samples, 92, true, false, TestPhase.Complete);
        Assert(result.Level == VerdictLevel.Normal, "direct RPM normal");
    }

    private static void ZeroRpmHotIsSuspect()
    {
        List<TelemetrySample> samples = BuildTest(true, 48, 88, 86, 0, 0);
        EvaluationResult result = FanTestEvaluator.Evaluate(samples, 95, false, false, TestPhase.Complete);
        Assert(result.Level == VerdictLevel.Suspect, "zero RPM hot");
    }

    private static void IndirectCoolingIsNormalTrend()
    {
        List<TelemetrySample> samples = BuildTest(false, 48, 82, 60, null, null);
        EvaluationResult result = FanTestEvaluator.Evaluate(samples, 92, true, false, TestPhase.Complete);
        Assert(result.Level == VerdictLevel.Normal && !result.DirectRpmAssessment, "indirect cooling");
    }

    private static void CoolingStartsAtLoadEnd()
    {
        List<TelemetrySample> samples = BuildTest(false, 45, 77, 53, null, null);
        foreach (TelemetrySample sample in samples)
        {
            if (sample.Phase == TestPhase.Load && sample.ElapsedSeconds >= 60) sample.TemperatureC = 54;
            if (sample.Phase == TestPhase.Cooldown) sample.TemperatureC = 53;
        }
        EvaluationResult result = FanTestEvaluator.Evaluate(samples, 92, false, false, TestPhase.Complete);
        Assert(result.CooldownDropC == 1 && result.MaximumTemperatureC > 65,
            "a temperature fall while stress is still running is not post-load cooling");
        Assert(result.Level == VerdictLevel.Caution, "a sustained temperature drop during load alone cannot certify cooling");
    }

    private static List<TelemetrySample> PoweredTest(bool hasFan, double? pl1, double? watts)
    {
        List<TelemetrySample> samples = BuildTest(hasFan, 44, 66, 49, 500, 2200);
        foreach (TelemetrySample s in samples)
        {
            if (!hasFan) s.FanRpm = null;
            s.PowerMode = WindowsPowerMode.Balanced;
            s.DynamicPl1W = s.Phase == TestPhase.Load ? pl1 : 7;
            s.CpuPackagePowerW = s.Phase == TestPhase.Load ? watts : 3;
        }
        return samples;
    }

    private static EvaluationResult Evaluate(List<TelemetrySample> samples)
    {
        return FanTestEvaluator.Evaluate(samples, 92, true, false, TestPhase.Complete);
    }

    private static void CoolingNearCutoff()
    {
        foreach (bool direct in new[] { true, false })
        {
            var samples = PoweredTest(direct, 25, 22);
            foreach (var sample in samples)
                if (sample.Phase != TestPhase.Idle) sample.TemperatureC = 90;
            var hot = Evaluate(samples);
            Assert(hot.Level == VerdictLevel.Suspect && hot.Verdict.Contains("冷却不足"),
                "90 C through cooldown must not pass even when RPM rises: " + hot.Verdict);
            Assert(hot.DirectRpmAssessment == direct && hot.Basis.Contains("2200 RPM") == direct &&
                hot.Verdict.Contains("間接判定") != direct, "identify the available evidence for poor cooling");
            foreach (var sample in samples)
                if (sample.Phase == TestPhase.Cooldown) sample.TemperatureC = 88;
            Assert(Evaluate(samples).Level == VerdictLevel.Normal, "exactly 2 C cooling is outside the persistent heat rule");
            foreach (var sample in samples)
                if (sample.Phase == TestPhase.Load) sample.TemperatureC = 86;
            var warmer = Evaluate(samples);
            Assert(warmer.CooldownDropC == -2 && warmer.Basis.Contains("上昇") && !warmer.Basis.Contains("-2"),
                "describe an increase in temperature during cooldown");
            foreach (var sample in samples)
            {
                if (sample.Phase == TestPhase.Cooldown) sample.TemperatureC = 89;
                if (sample.Phase == TestPhase.Load) sample.DynamicPl1W = sample.CpuPackagePowerW = 7;
            }
            Assert(Evaluate(samples).Level == VerdictLevel.Suspect, "late heat at cutoff minus three overrides a power warning");
            Assert(FanTestEvaluator.Evaluate(samples, 95, true, false, TestPhase.Complete).Level == VerdictLevel.Caution,
                "the test's own cutoff determines the warning threshold");
            if (!direct) continue;
            foreach (var sample in samples)
                if (sample.Phase == TestPhase.Load) sample.FanRpm = 0;
            Assert(Evaluate(samples).Verdict.Contains("回転"), "no rotation at high temperature has its own warning");
        }
    }

    private static void PowerLimitedCooling()
    {
        List<TelemetrySample> samples = PoweredTest(false, 25, 22);
        foreach (TelemetrySample s in samples)
        {
            if (s.Phase != TestPhase.Load || s.ElapsedSeconds < 55) continue;
            s.DynamicPl1W = 7;
            s.CpuPackagePowerW = 6.9;
            s.TemperatureC = 55;
        }
        EvaluationResult result = Evaluate(samples);
        Assert(result.Level == VerdictLevel.Caution && !result.DirectRpmAssessment &&
            result.Basis.Contains("7.0 W") && result.Basis.Contains("6.9 W") && result.RecommendedAction.Contains("電源モード"),
            "7 W limit under load cannot turn falling temperature and manual airflow into an indirect pass");
        result = Evaluate(PoweredTest(true, 7, 7.2));
        Assert(result.Level == VerdictLevel.Caution && result.DirectRpmAssessment && result.MaximumFanRpm == 2200,
            "low sustained power retains observed fan RPM without certifying cooling");
        Assert(Evaluate(PoweredTest(false, 7, null)).Level == VerdictLevel.Caution, "low PL1 without power still warrants a retest");
        Assert(Evaluate(PoweredTest(false, null, 7.3)).Level == VerdictLevel.Caution, "low measured power under stress even without PL1");
        samples = PoweredTest(false, 30, 27);
        foreach (TelemetrySample s in samples)
        {
            if (s.Phase != TestPhase.Load || s.ElapsedSeconds < 55) continue;
            s.DynamicPl1W = 15;
            s.CpuPackagePowerW = 14.7;
            s.TemperatureC = 51;
        }
        Assert(Evaluate(samples).Level == VerdictLevel.Caution, "a sustained reduction to a higher PL1 also affects the test");
        foreach (TelemetrySample s in samples) s.DynamicPl1W = null;
        Assert(Evaluate(samples).Level == VerdictLevel.Caution, "falling package power and temperature at high load without a readable limit");
        foreach (TelemetrySample s in samples)
        {
            if (s.Phase == TestPhase.Load && s.ElapsedSeconds < 55) s.TemperatureC = 90;
            if (s.Phase == TestPhase.Cooldown) s.TemperatureC = 50;
        }
        Assert(Evaluate(samples).Level == VerdictLevel.Caution, "a resolved early hot peak is not sustained overheating near cutoff");
        samples = PoweredTest(false, null, null);
        foreach (TelemetrySample s in samples) s.PowerMode = WindowsPowerMode.BetterBattery;
        Assert(Evaluate(samples).Level == VerdictLevel.Caution, "efficiency mode with no power data is inconclusive");
    }

    private static void PowerConditionsDoNotHideFaults()
    {
        List<TelemetrySample> samples = PoweredTest(true, 7, 7);
        Assert(FanTestEvaluator.Evaluate(samples, 92, false, true, TestPhase.Complete).Level == VerdictLevel.Suspect,
            "abnormal noise takes priority over power");
        Assert(FanTestEvaluator.Evaluate(samples, 92, false, false, TestPhase.SensorLost).Level == VerdictLevel.Unknown &&
            FanTestEvaluator.Evaluate(samples, 92, false, false, TestPhase.Aborted).Level == VerdictLevel.Unknown,
            "power cannot override a stopped test");
        foreach (TelemetrySample s in samples)
        {
            if (s.Phase == TestPhase.Load) { s.TemperatureC = 86; s.FanRpm = 0; }
        }
        Assert(Evaluate(samples).Level == VerdictLevel.Suspect, "hot zero RPM still suspect when limited");
        foreach (TelemetrySample s in samples)
        {
            s.FanRpm = null;
            s.FanSensorAvailable = false;
            if (s.Phase != TestPhase.Idle) s.TemperatureC = 90;
        }
        Assert(Evaluate(samples).Level == VerdictLevel.Suspect, "poor cooling at high temperature still suspect when limited");
        foreach (TelemetrySample s in samples)
            if (s.Phase == TestPhase.Load) s.TemperatureC = 86;
        Assert(Evaluate(samples).Level == VerdictLevel.Suspect, "near-cutoff heat persisting into cooldown takes priority");
        samples[21].TemperatureC = 93;
        Assert(Evaluate(samples).Level == VerdictLevel.Suspect, "temperature cutoff takes priority over low power");
        Assert(FanTestEvaluator.Evaluate(samples.GetRange(0, 22), 92, false, false, TestPhase.SafetyStop).Level == VerdictLevel.Suspect,
            "safety cutoff during first seconds outranks insufficient power samples");
    }

    private static void PowerReadingBoundaries()
    {
        List<TelemetrySample> samples = PoweredTest(false, 15, 14.9);
        samples[38].DynamicPl1W = 70;
        samples[38].CpuPackagePowerW = 70;
        samples[55].DynamicPl1W = 7;
        samples[55].CpuPackagePowerW = 6.8;
        Assert(Evaluate(samples).Level == VerdictLevel.Normal, "normal steady load near PL1 with isolated spikes and low idle/cooldown");
        foreach (TelemetrySample s in samples) s.PowerMode = WindowsPowerMode.BetterBattery;
        Assert(Evaluate(samples).Level == VerdictLevel.Normal, "mode alone is not evidence of a limit with adequate power");
        Assert(Evaluate(PoweredTest(false, null, null)).Level == VerdictLevel.Normal,
            "missing watts alone do not imply a restriction");
        Assert(Evaluate(PoweredTest(false, Double.NaN, 0)).Level == VerdictLevel.Normal,
            "invalid watts must not be interpreted as low power");
        samples = PoweredTest(false, 25, 24);
        foreach (TelemetrySample s in samples)
            if (s.Phase == TestPhase.Load && s.ElapsedSeconds < 30) s.CpuPackagePowerW = 42;
        Assert(Evaluate(samples).Level == VerdictLevel.Normal, "early turbo settling with temperature still rising is not a limit change");
        foreach (TelemetrySample s in samples)
        {
            if (s.Phase != TestPhase.Load) continue;
            if (s.ElapsedSeconds >= 50 && s.ElapsedSeconds < 60) s.TemperatureC = 81;
            if (s.ElapsedSeconds >= 60) s.DynamicPl1W = 16;
            s.CpuPackagePowerW = s.ElapsedSeconds < 30 ? 40 : 11;
        }
        Assert(Evaluate(samples).Level == VerdictLevel.Normal,
            "a limit above unchanged draw and power/temperature peaks at different times cannot prove a restriction");
        samples = PoweredTest(false, 24, 21);
        for (int i = 25; i < 29; i++) samples[i].DynamicPl1W = 7;
        Assert(Evaluate(samples).Level == VerdictLevel.Normal, "four low PL1 readings are not sustained");
        samples[29].DynamicPl1W = 7;
        Assert(Evaluate(samples).Level == VerdictLevel.Caution, "five consecutive low PL1 readings warrant a retest");
    }

    private static void PowerReport()
    {
        List<TelemetrySample> samples = PoweredTest(false, 7, 6.93);
        samples[0].PowerMode = WindowsPowerMode.BetterBattery;
        samples[1].PowerMode = WindowsPowerMode.MaxPerformance;
        samples[2].DynamicPl1W = null;
        samples[2].CpuPackagePowerW = null;
        SavedReport report = ReportWriter.Save(new SystemProfile(), samples, Evaluate(samples), true, false, "");
        try
        {
            string html = File.ReadAllText(report.HtmlPath);
            string[] csv = File.ReadAllLines(report.CsvPath);
            Assert(html.Contains("開始時の電源モード") && html.Contains("電力効率優先") &&
                html.Contains("最適なパフォーマンス") && html.Contains("バランス") &&
                html.Contains("動的PL1") && html.Contains("7.0 W") && html.Contains("6.9 W") &&
                html.Contains("判定保留") && html.Contains("取得不可"), "power conditions and changes in HTML report");
            Assert(csv[1].EndsWith(",\"BetterBattery\",\"7.00\",\"3.00\"") &&
                csv[3].EndsWith(",\"Balanced\",\"\",\"\"") && csv[21].EndsWith(",\"Balanced\",\"7.00\",\"6.93\""),
                "power conditions and changes in CSV report");
        }
        finally
        {
            File.Delete(report.HtmlPath);
            File.Delete(report.CsvPath);
        }
    }

    private static void SafetyStopIsSuspect()
    {
        List<TelemetrySample> samples = BuildTest(false, 50, 93, 91, null, null);
        EvaluationResult result = FanTestEvaluator.Evaluate(samples, 92, false, false, TestPhase.SafetyStop);
        Assert(result.Level == VerdictLevel.Suspect, "safety stop");
    }

    private static void AbnormalNoiseIsSuspect()
    {
        List<TelemetrySample> samples = BuildTest(true, 49, 78, 56, 500, 3100);
        EvaluationResult result = FanTestEvaluator.Evaluate(samples, 92, true, true, TestPhase.Complete);
        Assert(result.Level == VerdictLevel.Suspect, "abnormal noise");
    }

    private static void AbortedTestIsUnknown()
    {
        List<TelemetrySample> samples = BuildTest(true, 49, 78, 56, 500, 3100);
        EvaluationResult result = FanTestEvaluator.Evaluate(samples, 92, true, false, TestPhase.Aborted);
        Assert(result.Level == VerdictLevel.Unknown, "aborted test");
    }

    private static void AbsoluteHeatAlert()
    {
        AppSettings settings = new AppSettings();
        HeatAnomalyDetector detector = new HeatAnomalyDetector();
        SensorSnapshot current = Snapshot(DateTime.Now, 93, 20, 3000);
        HeatAlert alert = detector.Check(new List<TelemetrySample>(), current, settings);
        Assert(alert != null && alert.Kind == HeatAlertKind.AbsoluteHigh && alert.Critical, "absolute heat alert");
    }

    private static void RepeatedAbsoluteAlertIsSuppressed()
    {
        AppSettings settings = new AppSettings();
        HeatAnomalyDetector detector = new HeatAnomalyDetector();
        DateTime now = DateTime.Now;
        HeatAlert first = detector.Check(new List<TelemetrySample>(), Snapshot(now, 94, 20, 3200), settings);
        HeatAlert second = detector.Check(new List<TelemetrySample>(), Snapshot(now.AddSeconds(1), 94, 20, 3200), settings);
        Assert(first != null && second == null, "absolute alert suppression");
        Assert(detector.Check(new List<TelemetrySample>(), Snapshot(now.AddMinutes(10), 94, 20, 3200), settings) != null,
            "absolute alert can repeat when suppression expires");
        Assert(detector.Check(new List<TelemetrySample>(), Snapshot(now.AddMinutes(-30), 94, 20, 3200), settings) != null,
            "a backward clock adjustment cannot suppress a new high temperature indefinitely");
    }

    private static void SustainedHeatAlert()
    {
        AppSettings settings = new AppSettings { AbsoluteAlertC = 100 };
        HeatAnomalyDetector detector = new HeatAnomalyDetector();
        DateTime start = DateTime.Now.AddSeconds(-35);
        List<TelemetrySample> history = new List<TelemetrySample>();
        for (int i = 0; i <= 35; i++) history.Add(MonitorSample(start.AddSeconds(i), 87, 65));
        SensorSnapshot current = Snapshot(start.AddSeconds(35), 87, 65, 3500);
        HeatAlert alert = detector.Check(history, current, settings);
        Assert(alert != null && alert.Kind == HeatAlertKind.SustainedHigh, "sustained heat alert");
    }

    private static void IdleHighAlert()
    {
        AppSettings settings = new AppSettings { AbsoluteAlertC = 100, SustainedAlertC = 95 };
        HeatAnomalyDetector detector = new HeatAnomalyDetector();
        DateTime start = DateTime.Now.AddSeconds(-65);
        List<TelemetrySample> history = new List<TelemetrySample>();
        for (int i = 0; i <= 65; i++) history.Add(MonitorSample(start.AddSeconds(i), 82, 8));
        SensorSnapshot current = Snapshot(start.AddSeconds(65), 82, 8, 0);
        current.CpuLoadPercent = null;
        Assert(detector.Check(history, current, settings) == null,
            "a valid historical average does not establish current low load when the sensor is missing");
        current.CpuLoadPercent = 8;
        HeatAlert alert = detector.Check(history, current, settings);
        Assert(alert != null && alert.Kind == HeatAlertKind.IdleHigh, "idle high alert");
    }

    private static void RapidRiseAlert()
    {
        AppSettings settings = new AppSettings { AbsoluteAlertC = 100, SustainedAlertC = 95, IdleHighAlertC = 95 };
        HeatAnomalyDetector detector = new HeatAnomalyDetector();
        DateTime start = DateTime.Now.AddSeconds(-30);
        List<TelemetrySample> history = new List<TelemetrySample>();
        for (int i = 0; i <= 30; i++) history.Add(MonitorSample(start.AddSeconds(i), 58 + i * 0.7, 70));
        SensorSnapshot current = Snapshot(start.AddSeconds(30), 79, 70, 2800);
        HeatAlert alert = detector.Check(history, current, settings);
        Assert(alert != null && alert.Kind == HeatAlertKind.RapidRise, "rapid rise alert");
    }

    private static void ReportUsesLastReading()
    {
        var profile = new SystemProfile { CpuName = "Test CPU" };
        var required = new Version(2, 2, 0, 0);
        var reading = new SensorSnapshot {
            Timestamp = new DateTime(2026, 2, 3, 4, 5, 6), CpuClockGHz = 2.5, CpuPackagePowerW = 17,
            LowLevelDriverVersion = "2.3.0.0", LowLevelDriverLoaded = true, ProcessElevated = true
        };
        var records = new[] {
            new SensorRecord { Path = "EC", SensorType = "Fan", SensorName = "Fan", Value = null },
            new SensorRecord { Path = "CPU", SensorType = "Temperature", SensorName = "Package", Value = 62.25 }
        };
        string text = SensorDiagnostics.BuildReport(profile, reading, records, required, "");
        Assert(text.Contains("2026-02-03 04:05:06") && text.Contains("Test CPU") && text.Contains("2.50 GHz") &&
            text.Contains("17.0 W"), "sensor list uses the reading time, clock and package power");
        Assert(text.Contains("管理者権限: あり") && text.Contains("PawnIO必要版: 2.2.0.0") &&
            text.Contains("PawnIO導入版: 2.3.0.0") && text.Contains("PawnIO接続: 成功"),
            "sensor list uses captured driver details without probing the machine again");
        Assert(text.Contains("Package = 62.25") && text.Contains("Fan = null") &&
            text.IndexOf("Package = 62.25", StringComparison.Ordinal) < text.IndexOf("Fan = null", StringComparison.Ordinal),
            "ordered raw sensor list preserves missing readings");
        Assert(SensorDiagnostics.BuildReport(profile, null, records, required, "") == SensorDiagnostics.ReportUnavailable,
            "a failed read cannot expose old sensor values");
        reading.TemperatureFailureReason = "temperature absent";
        string empty = SensorDiagnostics.BuildReport(profile, reading, new SensorRecord[0], required, "open failed");
        Assert(empty.Contains("temperature absent") && empty.Contains("open failed") && empty.Contains("検出されません"),
            "empty sensor lists retain failure details");
    }

    private static void ReportFilesAreGenerated()
    {
        List<TelemetrySample> samples = BuildTest(true, 49, 80, 55, 400, 3200);
        samples[0].CpuClockGHz = 0.8;
        samples[1].CpuClockGHz = 3.456;
        EvaluationResult result = FanTestEvaluator.Evaluate(samples, 92, true, false, TestPhase.Complete);
        SystemProfile profile = new SystemProfile { Manufacturer = "MKNK", Model = "Test Laptop", CpuName = "Test CPU", CpuBaseSpeedMHz = 2800.0,
            CpuSocketCount = 2, CpuCoreCount = 24, CpuLogicalProcessorCount = 48 };
        SavedReport saved = ReportWriter.Save(profile, samples, result, true, false, "CPU Package / CPU Fan");
        SavedReport second = null;
        try
        {
            second = ReportWriter.Save(profile, samples, result, true, false, "<second>");
            string html = File.ReadAllText(saved.HtmlPath);
            string[] csv = File.ReadAllLines(saved.CsvPath);
            Assert(html.Contains(AppInfo.ProductName + " " + AppInfo.Version + " / "), "report shows the application version");
            Assert(result.CooldownChangeText.Contains("低下") && result.Basis.Contains(result.CooldownChangeText) &&
                html.Contains("冷却工程の温度変化</b><span>" + result.CooldownChangeText + "</span>"),
                "report and verdict describe the same cooling direction");
            Assert(saved.HtmlPath != second.HtmlPath && saved.CsvPath != second.CsvPath &&
                html.Contains("CPU Package / CPU Fan") && File.ReadAllText(second.HtmlPath).Contains("&lt;second&gt;"),
                "rapid saves preserve both reports and escape raw sensor names");
            Assert(html.Contains("正常傾向") && html.Contains("2.80 GHz") && html.Contains("CPU実働速度") &&
                html.Contains("0.80 GHz") && html.Contains("3.46 GHz") && html.Contains("取得不可"), "report values");
            Assert(html.Contains("ソケット</b><span>2</span>") && html.Contains("コア</b><span>24</span>") &&
                html.Contains("論理プロセッサ数</b><span>48</span>"), "report topology");
            Assert(csv[0].Contains("cpu_temperature_c") && csv[0].Contains("cpu_clock_ghz") &&
                csv[1].Split(',')[11] == "\"0.80\"" && csv[2].Split(',')[11] == "\"3.46\"" &&
                csv[3].Split(',')[11] == "\"\"", "report clock column");
            Assert(csv[0].EndsWith(",power_mode,dynamic_pl1_w,cpu_package_power_w") && csv[3].EndsWith(",\"\",\"\",\"\""),
                "CSV preserves original columns and leaves unavailable power readings empty");
        }
        finally
        {
            File.Delete(saved.HtmlPath);
            File.Delete(saved.CsvPath);
            if (second != null) { File.Delete(second.HtmlPath); File.Delete(second.CsvPath); }
        }
    }

    private static void ReportPairFailure()
    {
        string directory = Path.Combine(Path.GetTempPath(), "FanReport-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string stem = Path.Combine(directory, "test");
        try
        {
            // Existing single files reserve their whole pair, even when the other half is absent.
            File.WriteAllText(stem + ".html", "existing HTML");
            File.WriteAllText(stem + "_2.csv", "existing CSV");
            foreach (bool failCsv in new[] { false, true })
            {
                var failure = new IOException("simulated write failure");
                bool caught = false;
                try
                {
                    ReportWriter.WritePair(stem,
                        csv => { csv.Write("first row"); if (failCsv) throw failure; },
                        (html, path) => { html.Write("first line"); throw failure; });
                }
                catch (IOException error) { caught = error == failure; }
                Assert(caught, "report preserves the original write failure");
                Assert(Directory.GetFiles(directory).Length == 2, "failed report leaves no partial HTML or CSV");
            }
            string blocked = stem + "_3.html";
            Directory.CreateDirectory(blocked);
            try
            {
                bool denied = false;
                try { ReportWriter.WritePair(stem, csv => csv.Write("row"), (html, path) => html.Write(path)); }
                catch (UnauthorizedAccessException) { denied = true; }
                catch (IOException) { denied = true; }
                Assert(denied && Directory.Exists(blocked) && !File.Exists(stem + "_3.csv"),
                    "if the second file cannot be created only the first reservation is removed");
            }
            finally { Directory.Delete(blocked); }
            SavedReport saved = ReportWriter.WritePair(stem, csv => csv.Write("row"), (html, path) => html.Write(path));
            Assert(saved.CsvPath == stem + "_3.csv" && saved.HtmlPath == stem + "_3.html" &&
                File.ReadAllText(saved.HtmlPath) == saved.CsvPath && File.ReadAllText(saved.CsvPath) == "row",
                "retry uses the first unused pair and matching CSV reference");
            Assert(File.ReadAllText(stem + ".html") == "existing HTML" && File.ReadAllText(stem + "_2.csv") == "existing CSV",
                "failed attempts and retries preserve existing reports");
        }
        finally
        {
            foreach (string path in Directory.GetFiles(directory)) File.Delete(path);
            Directory.Delete(directory);
        }
    }

    private static void InvalidReadingsDoNotTriggerHeatAlerts()
    {
        var detector = new HeatAnomalyDetector();
        var settings = new AppSettings();
        var history = new List<TelemetrySample>();
        DateTime now = new DateTime(2026, 1, 1);
        Assert(detector.Check(history, Snapshot(now, Double.PositiveInfinity, 1, 1000), settings) == null,
            "invalid temperature cannot trigger or suppress a real alert");
        HeatAlert real = detector.Check(history, Snapshot(now, 92, 8, 900), settings);
        Assert(real != null && real.Critical && real.FanRpm == 900 && real.CpuLoadPercent == 8,
            "valid limit sample still reports live readings");
        for (int i = 0; i <= 60; i++)
            history.Add(new TelemetrySample { Timestamp = now.AddSeconds(i) });
        history[60].TemperatureC = 82;
        history[60].CpuLoadPercent = 10;
        Assert(detector.Check(history, Snapshot(now.AddSeconds(60), 82, 10, 1000), settings) == null,
            "a single valid idle sample cannot establish a minute of sustained heat");
    }

    private static void CpuBaseSpeedFormatting()
    {
        SystemProfile ghz = new SystemProfile { CpuBaseSpeedMHz = 2800.0 };
        SystemProfile mhz = new SystemProfile { CpuBaseSpeedMHz = 800.0 };
        SystemProfile unavailable = new SystemProfile();
        Assert(ghz.CpuBaseSpeedText == "2.80 GHz" &&
            mhz.CpuBaseSpeedText == "800 MHz" &&
            unavailable.CpuBaseSpeedText == "取得不可", "CPU base speed formatting");
    }

    private static void DesktopCoolingEvaluation()
    {
        List<TelemetrySample> quiet = BuildTest(true, 25, 40, 26, 250, 250);
        Assert(FanTestEvaluator.Evaluate(quiet, 92, false, false, TestPhase.Complete).Level == VerdictLevel.Normal, "quiet desktop fan below 300 RPM is rotating");
        List<TelemetrySample> passive = BuildTest(true, 25, 40, 26, 0, 0);
        Assert(FanTestEvaluator.Evaluate(passive, 92, false, false, TestPhase.Complete).Level == VerdictLevel.Caution, "low-temperature zero RPM is inconclusive, not failure");
        foreach (TelemetrySample sample in quiet)
            if (sample.Phase == TestPhase.Load) { sample.FanRpm = null; sample.FanSensorAvailable = false; }
        Assert(!FanTestEvaluator.Evaluate(quiet, 92, false, false, TestPhase.Complete).DirectRpmAssessment, "missing load RPM cannot become zero RPM");
        Assert(FanTestEvaluator.Evaluate(quiet, 92, false, false, TestPhase.SensorLost).Level == VerdictLevel.Unknown, "temperature loss is a stopped, inconclusive test");
        Assert(!new AppSettings().SmartBoostEnabled, "memory boost defaults off for old and new settings");
    }

    private static void CpuClockSelection()
    {
        List<SensorRecord> clocks = new List<SensorRecord>
        {
            Clock("CPU Core #1 (P-Core)", 4200), Clock("CPU Core #2 (E-Core)", 1800),
            Clock("Bus Speed", 100), Clock("Ring/LLC Clock", 3900),
            Clock("Core #1 (Effective)", 450), Clock("Cores (Average Effective)", 300),
            Clock("Cores (Average)", 2700), Clock("CPU Core #3", null),
            Clock("CPU Core #4", Double.NaN), Clock("CPU Core #5", Double.PositiveInfinity),
            Clock("CPU Core #6", -10), Clock("CPU Core #7", 0), Clock("CPU Core #8", 10001),
            new SensorRecord { HardwareType = "GpuIntel", SensorType = "Clock", SensorName = "CPU Core #1", Value = 900 },
            new SensorRecord { HardwareType = "Cpu", SensorType = "Load", SensorName = "CPU Core #1", Value = 80 }
        };
        Assert(CpuClockMetrics.SelectGHz(clocks) == 3.0, "hybrid CPU average excludes unrelated and invalid clocks");
        Assert(CpuClockMetrics.SelectGHz(new[] { Clock("P-Core #1", 4200), Clock("E-Core #2", 1800) }) == 3.0, "LibreHardwareMonitor hybrid Intel sensor names");
        Assert(CpuClockMetrics.SelectGHz(new[] { Clock("Core #1", 3600), Clock("Core #2", 4000) }) == 3.8, "AMD core clock average");
        Assert(CpuClockMetrics.SelectGHz(new[] { Clock("CPU Core", 800) }) == 0.8, "single core sub-GHz speed");
        Assert(CpuClockMetrics.SelectGHz(new[] { Clock("Cores (Average)", 2800), Clock("Bus Speed", 100) }) == 2.8, "aggregate clock fallback");
        Assert(!CpuClockMetrics.SelectGHz(new[] { Clock("Bus Speed", 100), Clock("Core #1 (Effective)", 500) }).HasValue &&
            !CpuClockMetrics.SelectGHz(new SensorRecord[0]).HasValue, "missing core clock remains unavailable");
        Assert(CpuClockMetrics.FormatGHz(0.8) == "0.80 GHz" && CpuClockMetrics.FormatGHz(null) == "取得不可", "live speed GHz formatting");
    }

    private static void MetricOverlaySettingsRoundTrip()
    {
        string path = Path.Combine(Path.GetTempPath(), "metric-overlay-" + Guid.NewGuid().ToString("N") + ".ini");
        try
        {
            File.WriteAllText(path, "AbsoluteAlertC=95\r\n");
            AppSettings settings = AppSettings.Load(path);
            Assert(!settings.MetricOverlayEnabled && !settings.MetricOverlayLocation.HasValue && settings.AbsoluteAlertC == 95,
                "legacy settings default to the normal window without a saved overlay position");

            Point position = new Point(-320, 160);
            settings.MetricOverlayEnabled = true;
            settings.MetricOverlayLocation = position;
            settings.Save(path);
            AppSettings restored = AppSettings.Load(path);
            Assert(restored.MetricOverlayEnabled && restored.AbsoluteAlertC == 95, "overlay preference and existing setting survive saving");
            Assert(restored.MetricOverlayLocation == position, "overlay position with a negative monitor coordinate survives saving");

            restored.MetricOverlayEnabled = false;
            restored.Save(path);
            AppSettings normal = AppSettings.Load(path);
            Assert(!normal.MetricOverlayEnabled && normal.MetricOverlayLocation == position, "returning to normal keeps the overlay position");

            File.WriteAllText(path, "MetricOverlayEnabled=True\r\nMetricOverlayLocation=-320,invalid\r\n");
            AppSettings invalidPosition = AppSettings.Load(path);
            Assert(invalidPosition.MetricOverlayEnabled && !invalidPosition.MetricOverlayLocation.HasValue,
                "an invalid overlay position leaves the chosen display mode intact");
        }
        finally { File.Delete(path); }
    }

    private static void SettingsReplacement()
    {
        string directory = Path.Combine(Path.GetTempPath(), "FanSettings-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, "settings.ini");
        try
        {
            var settings = new AppSettings { AbsoluteAlertC = 93 };
            settings.Save(path);
            string original = File.ReadAllText(path);
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream))
            {
                settings.AbsoluteAlertC = 96;
                settings.Save(path);
                Assert(reader.ReadToEnd() == original, "a reader of the previous settings must keep a complete copy");
                Assert(AppSettings.Load(path).AbsoluteAlertC == 96, "new readers see the replacement settings");
            }
            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
            {
                bool blocked = false;
                using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    settings.AbsoluteAlertC = 90;
                    try { settings.Save(path); }
                    catch (IOException) { blocked = true; }
                }
                Assert(blocked && AppSettings.Load(path).AbsoluteAlertC == 96, "a failed replacement keeps the previous settings");
            }
            Assert(Directory.GetFiles(directory).Length == 1, "no leftover files after a settings update");
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (Directory.Exists(directory)) Directory.Delete(directory);
        }
    }

    private static SensorRecord Clock(string name, double? mhz)
    {
        return new SensorRecord { HardwareType = "Cpu", HardwareName = "Test CPU", Path = "Test CPU", SensorType = "Clock", SensorName = name, Value = mhz };
    }

    private static void InvalidAlertSettingsAreIsolated()
    {
        string path = Path.Combine(Path.GetTempPath(), "fan-alerts-" + Guid.NewGuid().ToString("N") + ".ini");
        try
        {
            File.WriteAllText(path, "AbsoluteAlertC=NaN\r\nSustainedAlertC=Infinity\r\nIdleHighAlertC=-Infinity\r\n" +
                "RapidRiseDeltaC=1\r\nIdleLoadMaximumPercent=90\r\nSmartBoostEnabled=True\r\n");
            AppSettings settings = AppSettings.Load(path);
            Assert(settings.AbsoluteAlertC == 92 && settings.SustainedAlertC == 85 && settings.IdleHighAlertC == 80,
                "non-finite settings cannot disable alerts or break the temperature input");
            Assert(settings.RapidRiseDeltaC == 5 && settings.IdleLoadMaximumPercent == 60 && settings.SmartBoostEnabled,
                "finite settings still clamp and unrelated entries survive");
        }
        finally { File.Delete(path); }
    }

    private static void MissingFanBaselineIsNotZero()
    {
        List<TelemetrySample> samples = BuildTest(true, 50, 51, 51, null, 1200);
        EvaluationResult missing = Evaluate(samples);
        Assert(missing.DirectRpmAssessment && !missing.FanIncreaseRpm.HasValue && missing.Level == VerdictLevel.Caution,
            "a missing idle RPM cannot establish acceleration at constant temperature");
        foreach (TelemetrySample sample in samples)
            if (sample.Phase == TestPhase.Idle) sample.FanRpm = 0;
        Assert(Evaluate(samples).Level == VerdictLevel.Normal, "measured zero RPM is a valid idle baseline");
    }

    private static void CpuTopologyCounts()
    {
        byte[] smtCore = TopologyRecord(0, 48);
        smtCore[8] = 1; // LTP_PC_SMT: two logical processors still represent one core.
        smtCore[30] = 1; // GroupCount.
        smtCore[32] = 3; // Affinity mask for two logical processors.
        byte[] efficiencyCore = TopologyRecord(0, 48);
        efficiencyCore[9] = 1; // Different EfficiencyClass, still one physical core.
        List<byte> records = new List<byte>();
        records.AddRange(TopologyRecord(3, 64)); // One socket spans two groups.
        records.AddRange(smtCore);
        records.AddRange(efficiencyCore);
        records.AddRange(TopologyRecord(3, 48));
        records.AddRange(TopologyRecord(2, 80)); // Cache records do not count as cores.
        Assert(CpuTopologyReader.CountRecords(records.ToArray(), 3) == 2, "socket count uses packages, not groups");
        Assert(CpuTopologyReader.CountRecords(records.ToArray(), 0) == 2, "SMT and hybrid cores count once each");
        records.Clear();
        for (int i = 0; i < 144; i++) records.AddRange(TopologyRecord(0, 48));
        Assert(CpuTopologyReader.CountRecords(records.ToArray(), 0) == 144, "core count is not limited to 64");
        Assert(!CpuTopologyReader.CountRecords(new byte[0], 0).HasValue &&
            !CpuTopologyReader.CountRecords(TopologyRecord(2, 80), 0).HasValue, "missing topology is unavailable");
        Assert(!CpuTopologyReader.CountRecords(new byte[7], 0).HasValue &&
            !CpuTopologyReader.CountRecords(new byte[8], 0).HasValue, "truncated and zero-sized topology records rejected");
        byte[] oversized = TopologyRecord(0, 48);
        Array.Copy(BitConverter.GetBytes(UInt32.MaxValue), 0, oversized, 4, 4);
        Assert(!CpuTopologyReader.CountRecords(oversized, 0).HasValue, "oversized topology record rejected");
        SystemProfile profile = new SystemProfile { CpuSocketCount = 2, CpuCoreCount = 24, CpuLogicalProcessorCount = 48 };
        Assert(profile.CpuTopologyText == "ソケット: 2    コア: 24    論理プロセッサ数: 48", "topology labels keep physical and logical counts distinct");
        Assert(new SystemProfile().CpuSocketCountText == "取得不可" &&
            new SystemProfile { CpuCoreCount = 0 }.CpuCoreCountText == "取得不可", "unknown counts do not invent a value");
    }

    private static byte[] TopologyRecord(int relationship, int size)
    {
        byte[] data = new byte[size];
        Array.Copy(BitConverter.GetBytes(relationship), 0, data, 0, 4);
        Array.Copy(BitConverter.GetBytes(size), 0, data, 4, 4);
        return data;
    }

    private static void StartupRunCommandUsesNativeLauncher()
    {
        string root = Path.Combine(Path.GetTempPath(), "ネコシステム & PC " + Guid.NewGuid().ToString("N"));
        string runtime = Path.Combine(root, "runtime");
        string nativeLauncher = Path.Combine(root, "mknkLaptopFanChecker.exe");
        string managedExecutable = Path.Combine(runtime, "mknkLaptopFanChecker.exe");
        try
        {
            Directory.CreateDirectory(runtime);
            File.WriteAllText(managedExecutable, String.Empty);
            Assert(!File.Exists(StartupTaskManager.ResolveStartupExecutablePath(managedExecutable)),
                "missing native launcher cannot fall back to the GUI for --start-monitor-task");
            File.WriteAllText(nativeLauncher, String.Empty);
            string resolved = StartupTaskManager.ResolveStartupExecutablePath(managedExecutable);
            string command = StartupTaskManager.BuildRunCommand(resolved);
            Assert(resolved == nativeLauncher &&
                command == "\"" + nativeLauncher + "\" --start-monitor-task" &&
                command.Contains("ネコシステム & PC"), "startup Run command");
        }
        finally
        {
            try { Directory.Delete(root, true); }
            catch { }
        }
    }

    private static void StartupTaskUsesElevatedManagedMonitor()
    {
        string executable = Path.Combine(Path.GetTempPath(), "ネコシステム & PC", "runtime", "mknkLaptopFanChecker.exe");
        string xml = StartupTaskManager.BuildTaskXml(executable, "S-1-5-21-3939");
        Assert(xml.Contains("HighestAvailable") &&
            xml.Contains("--monitor") &&
            xml.Contains("ExecutionTimeLimit") &&
            xml.Contains("ネコシステム &amp; PC") &&
            xml.Contains("InteractiveToken"), "elevated startup task XML");
    }

    private static void PortablePathsFollowTheLauncher()
    {
        string root = Path.Combine(Path.GetTempPath(), "携帯 & PC " + Guid.NewGuid().ToString("N"));
        // Even a folder literally named "runtime" can contain a renamed, standalone EXE.
        string folder = Path.Combine(root, "runtime");
        string portable = Path.Combine(folder, "ファン 検査.exe");
        string gui = Path.Combine(root, "temporary", "mknkLaptopFanChecker.exe");
        string originalSettings = AppSettings.SettingsPath;
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(portable, String.Empty);
            AppPaths.Initialize(portable);
            string target = StartupTaskManager.ResolveStartupExecutablePath(gui);
            Assert(target == portable && StartupTaskManager.BuildRunCommand(target) ==
                "\"" + portable + "\" --start-monitor-task", "portable watchdog uses the outer EXE");
            string xml = StartupTaskManager.BuildTaskXml(target, "S-1-5-21-3939");
            Assert(xml.Contains("ファン 検査.exe") && xml.Contains("--monitor") &&
                !xml.Contains("temporary"), "portable task never depends on a temporary executable");
            Assert(AppSettings.SettingsPath == Path.Combine(folder, "mknkLaptopFanChecker-data", "settings.ini"),
                "portable settings live beside the launcher");
            Assert(!Directory.Exists(AppSettings.SettingsDirectory), "no portable data directory on startup");
            new AppSettings { AbsoluteAlertC = 89 }.Save();
            Assert(AppSettings.Load().AbsoluteAlertC == 89, "portable settings round-trip");
            string reports = ReportWriter.ResolveReportDirectory();
            Assert(reports == Path.Combine(folder, "Reports") && Directory.Exists(reports),
                "portable reports survive runtime cleanup");
        }
        finally
        {
            AppPaths.Initialize(null);
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
        Assert(AppSettings.SettingsPath == originalSettings, "development GUI retains its previous settings path");
    }

    private static void MissingTemperatureDriverDiagnostics()
    {
        Version required = new Version(2, 2, 0, 0);
        Assert(SensorDiagnostics.ExplainMissingTemperature(null, required, false, true, 0).Contains("未導入"), "missing PawnIO diagnosis");
        Assert(SensorDiagnostics.ExplainMissingTemperature(new Version(2, 1, 0, 0), required, false, true, 0).Contains("古い"), "old PawnIO diagnosis");
        Assert(SensorDiagnostics.ExplainMissingTemperature(new Version(2, 2, 0), required, false, true, 0).Contains("再起動"),
            "PawnIO 2.2.0 satisfies 2.2.0.0");
        Assert(SensorDiagnostics.ExplainMissingTemperature(new Version(2, 2, 0), new Version(2, 2, 0, 1), false, true, 0).Contains("古い"),
            "a required nonzero PawnIO revision still matters");
        Assert(SensorDiagnostics.ExplainMissingTemperature(new Version(2, 1, 9, 9), required, true, true, 0).Contains("古い"),
            "a higher build cannot compensate for an older minor version");
        Assert(SensorDiagnostics.ExplainMissingTemperature(required, required, false, false, 0).Contains("管理者権限"), "non-elevated diagnosis");
        Assert(SensorDiagnostics.ExplainMissingTemperature(required, required, false, true, 0).Contains("再起動"), "unloaded PawnIO diagnosis");
        Assert(SensorDiagnostics.ExplainMissingTemperature(required, required, true, true, 2).Contains("値を読めません"), "unreadable CPU sensor diagnosis");
        Assert(SensorDiagnostics.ExplainMissingTemperature(required, required, true, true, 0).Contains("列挙できません"), "unsupported CPU sensor diagnosis");
    }

    private static List<TelemetrySample> BuildTest(bool fanAvailable, double idleTemp, double maxTemp, double coolEnd, double? idleFan, double? maxFan)
    {
        List<TelemetrySample> samples = new List<TelemetrySample>();
        DateTime start = DateTime.Now;
        int second = 0;
        for (int i = 0; i < 20; i++, second++)
            samples.Add(TestSample(start.AddSeconds(second), second, TestPhase.Idle, idleTemp, 8, idleFan, fanAvailable));
        for (int i = 0; i < 60; i++, second++)
        {
            double ratio = i / 59.0;
            double temp = idleTemp + (maxTemp - idleTemp) * ratio;
            double? fan = idleFan.HasValue && maxFan.HasValue ? idleFan.Value + (maxFan.Value - idleFan.Value) * ratio : maxFan;
            samples.Add(TestSample(start.AddSeconds(second), second, TestPhase.Load, temp, 82, fan, fanAvailable));
        }
        for (int i = 0; i < 60; i++, second++)
        {
            double ratio = i / 59.0;
            double temp = maxTemp + (coolEnd - maxTemp) * ratio;
            double? fan = maxFan.HasValue ? (double?)Math.Max(0, maxFan.Value * (1.0 - ratio * 0.8)) : null;
            samples.Add(TestSample(start.AddSeconds(second), second, TestPhase.Cooldown, temp, 7, fan, fanAvailable));
        }
        return samples;
    }

    private static TelemetrySample TestSample(DateTime time, double elapsed, TestPhase phase, double temp, double load, double? fan, bool available)
    {
        return new TelemetrySample { Timestamp = time, ElapsedSeconds = elapsed, Phase = phase, TemperatureC = temp, CpuLoadPercent = load, FanRpm = fan, FanSensorAvailable = available };
    }

    private static TelemetrySample MonitorSample(DateTime time, double temp, double load)
    {
        return new TelemetrySample { Timestamp = time, ElapsedSeconds = 0, Phase = TestPhase.Monitoring, TemperatureC = temp, CpuLoadPercent = load };
    }

    private static SensorSnapshot Snapshot(DateTime time, double temp, double load, double fan)
    {
        return new SensorSnapshot { Timestamp = time, TemperatureC = temp, CpuLoadPercent = load, FanRpm = fan, FanSensorAvailable = true };
    }

    private static void Assert(bool condition, string name)
    {
        if (!condition) throw new Exception(name);
        _passed++;
    }
}
