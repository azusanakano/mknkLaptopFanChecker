using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Mknk.LaptopFanChecker
{
    internal sealed class MonitoringSession
    {
        private const int ChartCapacity = 300;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly List<TelemetrySample> _chart = new List<TelemetrySample>();
        private readonly List<TelemetrySample> _heatHistory = new List<TelemetrySample>();
        private readonly HeatAnomalyDetector _detector = new HeatAnomalyDetector();

        public IList<TelemetrySample> Samples { get; private set; }
        public HeatAlert CurrentAlert
        {
            get { return _heatHistory.Count == 0 ? null : _detector.CurrentAlert; }
        }

        public MonitoringSession()
        {
            Samples = _chart.AsReadOnly();
        }

        public HeatAlert Record(SensorSnapshot snapshot, AppSettings settings, bool reloaded = false)
        {
            TelemetrySample sample = snapshot.ToSample(TestPhase.Monitoring, _clock.Elapsed.TotalSeconds);
            sample.StartsNewSeries = reloaded;
            _chart.Add(sample);
            if (_chart.Count > ChartCapacity) _chart.RemoveAt(0);

            // Keep chart gaps, but only compare uninterrupted readings from the same kind of sensor.
            if (!settings.HeatMonitoringEnabled || !snapshot.HasUsableTemperature)
            {
                ResetHeatHistory();
                return null;
            }
            if (_heatHistory.Count > 0 && !sample.CanFollow(_heatHistory[_heatHistory.Count - 1], temperatureSeries: true))
                ResetHeatHistory();

            _heatHistory.Add(sample);
            DateTime cutoff = snapshot.Timestamp.AddMinutes(-10);
            _heatHistory.RemoveAll(s => s.Timestamp < cutoff);
            return _detector.Check(_heatHistory, snapshot, settings);
        }

        public void ResetHeatHistory()
        {
            // An interrupted observation must not cause duplicate notifications.
            _heatHistory.Clear();
        }
    }
}
