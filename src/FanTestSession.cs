using System;
using System.Collections.Generic;

namespace Mknk.LaptopFanChecker
{
    // One run owns its settings and samples even after the controls are re-enabled.
    internal sealed class FanTestSession
    {
        private readonly bool _startedWithDirectTemperature;
        private readonly int _idleSeconds;
        private readonly int _cooldownSeconds;
        private readonly List<TelemetrySample> _samples = new List<TelemetrySample>();
        private readonly object _samplingLock = new object();
        private double _lastSampleSeconds;
        private bool _samplingExpired;
        private double _phaseStarted;
        private int _workerCount;

        public TestPhase Phase { get; private set; }
        public int LoadPercent { get; private set; }
        public int LoadSeconds { get; private set; }
        public double SafetyCutoffC { get; private set; }
        public int TotalSeconds { get; private set; }
        public IList<TelemetrySample> Samples { get; private set; }
        public bool IsActive
        {
            get { return Phase == TestPhase.Idle || Phase == TestPhase.Load || Phase == TestPhase.Cooldown; }
        }

        public FanTestSession(SensorSnapshot initial, TestDurations durations, int loadPercent, double safetyCutoffC)
        {
            _startedWithDirectTemperature = initial != null && initial.TemperatureIsCpuDirect;
            _idleSeconds = durations.IdleSeconds;
            _cooldownSeconds = durations.CooldownSeconds;
            TotalSeconds = durations.TotalSeconds;
            LoadSeconds = durations.LoadSeconds;
            LoadPercent = loadPercent;
            SafetyCutoffC = safetyCutoffC;
            Samples = _samples.AsReadOnly();
            Phase = TestPhase.Idle;
            Record(initial, 0);
        }

        public void Record(SensorSnapshot snapshot, double elapsedSeconds)
        {
            if (!IsActive) return;
            if (snapshot == null || !snapshot.HasUsableTemperature)
            {
                Phase = TestPhase.SensorLost;
                return;
            }

            // CPU and ACPI readings are not comparable. A hot reading still triggers protection.
            bool changed = snapshot.TemperatureIsCpuDirect != _startedWithDirectTemperature;
            bool timely = CheckSampling(elapsedSeconds, received: true);
            if (snapshot.TemperatureC >= SafetyCutoffC)
            {
                bool comparable = !changed && timely && snapshot.HasCompleteTemperature;
                _samples.Add(snapshot.ToSample(comparable ? Phase : TestPhase.SafetyStop, elapsedSeconds));
                Phase = TestPhase.SafetyStop;
                return;
            }
            if (!snapshot.HasCompleteTemperature)
            {
                Phase = TestPhase.TemperatureIncomplete;
                return;
            }
            if (changed)
            {
                Phase = TestPhase.SensorChanged;
                return;
            }
            if (!timely)
            {
                Phase = TestPhase.SamplingInterrupted;
                return;
            }

            _samples.Add(snapshot.ToSample(Phase, elapsedSeconds));
            AdvancePhase(elapsedSeconds);
        }

        // Workers check the same monotonic clock while the UI may be blocked in a sensor read.
        public bool IsSamplingCurrent(double elapsedSeconds)
        {
            return CheckSampling(elapsedSeconds, received: false);
        }

        private bool CheckSampling(double elapsedSeconds, bool received)
        {
            lock (_samplingLock)
            {
                // Once a worker stops, a delayed callback must not revive this run.
                double interval = elapsedSeconds - _lastSampleSeconds;
                if (interval > TelemetrySample.MaxIntervalSeconds || (received && interval < 0))
                    _samplingExpired = true;
                if (received && !_samplingExpired) _lastSampleSeconds = elapsedSeconds;
                return !_samplingExpired;
            }
        }

        private void AdvancePhase(double elapsedSeconds)
        {
            double timeInPhase = elapsedSeconds - _phaseStarted;
            if (Phase == TestPhase.Idle && timeInPhase >= _idleSeconds)
                Phase = TestPhase.Load;
            else if (Phase == TestPhase.Load && timeInPhase >= LoadSeconds)
                Phase = TestPhase.Cooldown;
            else if (Phase == TestPhase.Cooldown && timeInPhase >= _cooldownSeconds)
                Phase = TestPhase.Complete;
            else
                return;
            _phaseStarted = elapsedSeconds;
        }

        public void Abort()
        {
            if (IsActive) Phase = TestPhase.Aborted;
        }

        public void RecordWorkerCount(int count)
        {
            if (Phase != TestPhase.Load) throw new InvalidOperationException("CPU負荷工程ではありません。");
            _workerCount = count;
        }

        public EvaluationResult Evaluate(bool airflowConfirmed, bool abnormalNoise, int? logicalProcessors)
        {
            EvaluationResult result = FanTestEvaluator.Evaluate(Samples, SafetyCutoffC, airflowConfirmed, abnormalNoise, Phase);
            if (_workerCount > 0 && _workerCount < logicalProcessors)
            {
                result.Limitation += String.Format(" 負荷対象は {0}/{1} 論理プロセッサで、CPU全体の検査ではありません。", _workerCount, logicalProcessors);
                if (result.Level == VerdictLevel.Normal)
                {
                    result.Level = VerdictLevel.Caution;
                    result.Verdict = "部分検査：負荷対象が一部CPUのみ";
                    result.RecommendedAction = "CPU全体に負荷を掛けられる環境で再検査し、排気と異音も確認してください。";
                }
            }
            return result;
        }
    }
}
