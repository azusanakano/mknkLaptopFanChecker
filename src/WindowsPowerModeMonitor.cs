using System;
using System.Runtime.InteropServices;

namespace Mknk.LaptopFanChecker
{
    // Windows supplies the current effective mode on registration and every subsequent change.
    internal sealed class WindowsPowerModeMonitor : IDisposable
    {
        private delegate void ModeChanged(int mode, IntPtr context);

        [DllImport("powrprof.dll", ExactSpelling = true)]
        private static extern int PowerRegisterForEffectivePowerModeNotifications(
            uint version, ModeChanged callback, IntPtr context, out IntPtr registration);

        [DllImport("powrprof.dll", ExactSpelling = true)]
        private static extern int PowerUnregisterFromEffectivePowerModeNotifications(IntPtr registration);

        private readonly ModeChanged _callback;
        private IntPtr _registration;
        private volatile int _mode = -1;

        public WindowsPowerModeMonitor()
        {
            _callback = delegate(int mode, IntPtr context) { _mode = mode; };
            try
            {
                if (PowerRegisterForEffectivePowerModeNotifications(2, _callback, IntPtr.Zero, out _registration) != 0 &&
                    PowerRegisterForEffectivePowerModeNotifications(1, _callback, IntPtr.Zero, out _registration) != 0)
                    _registration = IntPtr.Zero;
            }
            catch (EntryPointNotFoundException) { } // Windows 10 before 1809.
            catch (DllNotFoundException) { }
        }

        public WindowsPowerMode? Current
        {
            get
            {
                int mode = _mode;
                return mode >= 0 && mode <= (int)WindowsPowerMode.MixedReality ? (WindowsPowerMode?)mode : null;
            }
        }

        public void Dispose()
        {
            if (_registration == IntPtr.Zero) return;
            PowerUnregisterFromEffectivePowerModeNotifications(_registration);
            _registration = IntPtr.Zero;
            GC.KeepAlive(_callback);
        }
    }
}
