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
}
