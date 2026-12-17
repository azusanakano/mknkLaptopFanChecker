using System;
using System.Diagnostics;

namespace Mknk.LaptopFanChecker
{
    public sealed class DemoSensorReader : ISensorReader
    {
        private readonly Random _random = new Random(3939);
        private TestPhase _phase;
        private readonly Stopwatch _phaseClock = Stopwatch.StartNew();
        private double _temperature;
        private double _fan;

        public SystemProfile Profile { get; private set; }

        public DemoSensorReader()
        {
            Profile = new SystemProfile
            {
                Manufacturer = "MKNK Demo",
                Model = "PC Fan Test Model",
                CpuName = "Demo CPU 8-Core",
                CpuBaseSpeedMHz = 3200.0,
                CpuSocketCount = 1,
                CpuCoreCount = 8,
                CpuLogicalProcessorCount = 16,
                OperatingSystem = "Windows 11（デモ）"
            };
            _phase = TestPhase.Monitoring;
            _temperature = 47.0;
            _fan = 0.0;
        }

        public SensorSnapshot Read()
        {
            double seconds = _phaseClock.Elapsed.TotalSeconds;
            double targetTemp = 48.0;
            double targetFan = 0.0;
            double load = 7.0;

            if (_phase == TestPhase.Idle)
            {
                targetTemp = 49.0;
                targetFan = 0.0;
                load = 8.0;
            }
            else if (_phase == TestPhase.Load)
            {
                targetTemp = Math.Min(82.0, 52.0 + seconds * 0.65);
                targetFan = seconds < 5.0 ? 0.0 : Math.Min(3600.0, 500.0 + seconds * 85.0);
                load = 82.0;
            }
            else if (_phase == TestPhase.Cooldown || _phase == TestPhase.Complete)
            {
                targetTemp = Math.Max(51.0, 78.0 - seconds * 0.55);
                targetFan = Math.Max(500.0, 3000.0 - seconds * 55.0);
                load = 6.0;
            }

            _temperature += (targetTemp - _temperature) * 0.28;
            _fan += (targetFan - _fan) * 0.35;
            double jitter = (_random.NextDouble() - 0.5) * 0.35;

            return new SensorSnapshot
            {
                Timestamp = DateTime.Now,
                TemperatureC = _temperature + jitter,
                CpuLoadPercent = Math.Max(0.0, Math.Min(100.0, load + jitter * 4.0)),
                CpuClockGHz = (_phase == TestPhase.Load ? 3.8 : 1.2) + jitter,
                PowerMode = WindowsPowerMode.Balanced,
                DynamicPl1W = 25,
                CpuPackagePowerW = (_phase == TestPhase.Load ? 23 : 4) + jitter,
                FanRpm = Math.Max(0.0, _fan + jitter * 35.0),
                FanControlPercent = targetFan <= 0.0 ? 0.0 : Math.Min(100.0, targetFan / 40.0),
                FanSensorAvailable = true,
                TemperatureIsCpuDirect = true,
                TemperatureSensorName = "CPU Package（デモ）",
                FanSensorName = "CPU Fan（デモ）",
                SensorSource = "内蔵デモセンサー"
            };
        }

        public string GetRawSensorReport()
        {
            return "デモモード\r\nCPU > Temperature | CPU Package = simulated\r\nEC > Fan | CPU Fan = simulated\r\nCPU > Load | CPU Total = simulated\r\nCPU > Clock | CPU Core = simulated (MHz)\r\nCPU > Power | CPU Package = simulated (W)\r\n動的PL1 = 25 W（デモ）\r\n";
        }

        public void SetTestPhase(TestPhase phase)
        {
            _phase = phase;
            _phaseClock.Restart();
        }

        public void Dispose() { }

        public string Reload()
        {
            return null;
        }
    }
}
