using System;
using Mknk.LaptopFanChecker;

internal static class MonitoringSessionTests
{
    private static SensorSnapshot Reading(int second, double? temperature, bool direct = true)
    {
        return new SensorSnapshot {
            Timestamp = new DateTime(2026, 1, 1, 12, 0, 0).AddSeconds(second),
            TemperatureC = temperature, TemperatureIsCpuDirect = direct, CpuLoadPercent = 10
        };
    }

    public static void Run(Action<bool, string> assert)
    {
        CheckLoadGaps(assert);
        CheckRapidRise(assert);
        CheckCooling(assert, HeatAlertKind.SustainedHigh, 85, 24);
        CheckCooling(assert, HeatAlertKind.IdleHigh, 80, 48);
        CheckReload(assert);
        foreach (string interruption in new[] { "missing", "disabled", "clock", "source", "reset", "gap" })
        {
            var session = new MonitoringSession();
            var settings = new AppSettings();
            for (int i = 0; i < 24; i++) session.Record(Reading(i, 87), settings);
            switch (interruption)
            {
                case "missing":
                    session.Record(Reading(24, null), settings);
                    break;
                case "disabled":
                    settings.HeatMonitoringEnabled = false;
                    session.Record(Reading(24, 87), settings);
                    settings.HeatMonitoringEnabled = true;
                    break;
                case "clock":
                    session.Record(Reading(22, 87), settings);
                    break;
                case "reset":
                    session.ResetHeatHistory();
                    break;
            }

            bool direct = interruption != "source";
            int resume = interruption == "gap" ? 27 : 25;
            assert(session.Record(Reading(resume, 87, direct), settings) == null,
                interruption + " interrupts sustained heat");
            assert(session.Samples.Count >= 25, "chart history survives " + interruption);
            HeatAlert alert = null;
            for (int i = resume + 1; i <= resume + 30 && alert == null; i++)
                alert = session.Record(Reading(i, 87, direct), settings);
            assert(alert != null && alert.Kind == HeatAlertKind.SustainedHigh,
                "fresh sustained heat after " + interruption);
        }

        var monitor = new MonitoringSession();
        var defaults = new AppSettings();
        var delayed = new MonitoringSession();
        for (int i = 0; i < 24; i++) delayed.Record(Reading(i, 87), defaults);
        assert(delayed.Record(Reading(26, 87), defaults) != null, "a three-second delay is tolerated");
        var resumed = new MonitoringSession();
        resumed.Record(Reading(-1, 87), defaults);
        HeatAlert premature = null;
        for (int i = 25; i <= 47; i++)
            premature = resumed.Record(Reading(i, 87), defaults) ?? premature;
        assert(premature == null, "a long pause cannot establish idle heat");
        monitor.Record(Reading(0, null), defaults);
        HeatAlert critical = monitor.Record(Reading(1, 92), defaults);
        assert(critical != null && critical.Critical, "absolute heat needs no previous reading");
        monitor.Record(Reading(2, null), defaults);
        assert(monitor.Record(Reading(3, 92), defaults) == null, "a gap does not cancel repeat suppression");

        var longWindow = new MonitoringSession();
        var slow = new AppSettings { IdleHighSeconds = 600 };
        HeatAlert idle = null;
        for (int i = 0; i <= 600; i++)
            idle = longWindow.Record(Reading(i, 82), slow) ?? idle;
        assert(idle != null && idle.Kind == HeatAlertKind.IdleHigh, "ten-minute monitoring outlives chart history");
        assert(longWindow.Samples.Count == 300 && longWindow.Samples[0].Timestamp == Reading(301, 82).Timestamp,
            "chart contains the latest 300 samples");
    }

    private static void CheckReload(Action<bool, string> assert)
    {
        var session = new MonitoringSession();
        var settings = new AppSettings();
        for (int i = 0; i < 24; i++) session.Record(Reading(i, 87), settings);
        assert(session.Record(Reading(24, 87), settings, reloaded: true) == null &&
            !session.Samples[24].CanFollow(session.Samples[23], temperatureSeries: true),
            "reload starts new chart and alert history even with the same sensor");
        var alert = session.Record(Reading(25, 92), settings, reloaded: true);
        assert(alert != null && alert.Critical, "reload still checks the absolute limit");
        assert(session.Record(Reading(26, 93), settings) == null &&
            session.CurrentAlert != null && session.CurrentAlert.TemperatureC == 93,
            "the screen uses the latest temperature despite notification suppression");
        session.ResetHeatHistory();
        assert(session.CurrentAlert == null, "reset clears the current warning");
        assert(session.Record(Reading(27, 92), settings) == null && session.CurrentAlert != null,
            "a new series retains suppression but still shows current heat");
        settings.HeatMonitoringEnabled = false;
        assert(session.Record(Reading(28, 92), settings, reloaded: true) == null && session.CurrentAlert == null,
            "disabled monitoring stays silent on reload");
    }

    private static void CheckCooling(Action<bool, string> assert, HeatAlertKind kind, double threshold, int firstDue)
    {
        var session = new MonitoringSession();
        var settings = new AppSettings();
        for (int i = 0; i < firstDue; i++) session.Record(Reading(i, threshold), settings);
        assert(session.Record(Reading(firstDue, 45), settings) == null, kind + " cannot start after cooling");
        var hot = session.Record(Reading(firstDue + 1, threshold), settings);
        assert(hot != null && hot.Kind == kind, kind + " is still due at the threshold after cooling");
        assert(session.Record(Reading(firstDue + 2, threshold), settings) == null, kind + " suppresses repeats");
    }

    private static void CheckRapidRise(Action<bool, string> assert)
    {
        var settings = new AppSettings();
        var session = new MonitoringSession();
        for (int i = 0; i < 60; i++)
            session.Record(Reading(i, i < 30 ? 72 : 60 + (i - 30) * 0.5), settings);
        var rise = session.Record(Reading(60, 75), settings);
        assert(rise != null && rise.Kind == HeatAlertKind.RapidRise && rise.Message.Contains("30秒"),
            "a 15 C rise within the last minute can start after the first sample");
        assert(session.Record(Reading(61, 76), settings) == null, "repeated rapid rises are suppressed");

        session = new MonitoringSession();
        session.Record(Reading(0, 60), settings);
        for (int i = 1; i <= 60; i++) session.Record(Reading(i, 70), settings);
        assert(session.Record(Reading(61, 75), settings) == null, "an old minimum falls outside the window");
    }

    private static void CheckLoadGaps(Action<bool, string> assert)
    {
        var settings = new AppSettings();
        foreach (double? missing in new double?[] { null, -1, 101, Double.NaN, Double.PositiveInfinity })
        {
            var session = new MonitoringSession();
            HeatAlert alert = null;
            for (int i = 0; i <= 60; i++)
            {
                var sample = Reading(i, 82);
                if (i >= 12 && i < 48) sample.CpuLoadPercent = missing;
                alert = session.Record(sample, settings) ?? alert;
            }
            assert(alert == null, "unobserved load cannot establish low CPU usage across a 36-second gap");
            for (int i = 61; i <= 108 && alert == null; i++)
                alert = session.Record(Reading(i, 82), settings);
            assert(alert != null && alert.Kind == HeatAlertKind.IdleHigh, "fresh idle coverage after a load gap");
        }

        var brief = new MonitoringSession();
        var hot = new MonitoringSession();
        HeatAlert sustained = null;
        for (int i = 0; i < 48; i++)
        {
            var sample = Reading(i, 82);
            if (i == 20 || i == 21) sample.CpuLoadPercent = null;
            brief.Record(sample, settings);
            var noLoad = Reading(i, 87);
            noLoad.CpuLoadPercent = null;
            sustained = hot.Record(noLoad, settings) ?? sustained;
        }
        assert(sustained != null && sustained.Kind == HeatAlertKind.SustainedHigh,
            "temperature-only alerts survive missing CPU load");
        var current = Reading(48, 82);
        current.CpuLoadPercent = null;
        assert(brief.Record(current, settings) == null, "do not claim low load without a current reading");
        var recovered = brief.Record(Reading(49, 82), settings);
        assert(recovered != null && recovered.Kind == HeatAlertKind.IdleHigh,
            "up to three seconds between paired readings is acceptable");

        var delayed = new MonitoringSession();
        HeatAlert early = null;
        for (int i = 0; i <= 60; i++)
        {
            var sample = Reading(i, 82);
            if (i >= 20 && i <= 22) sample.CpuLoadPercent = null;
            early = delayed.Record(sample, settings) ?? early;
        }
        assert(early == null, "four seconds between paired readings starts a new idle window");
    }
}
