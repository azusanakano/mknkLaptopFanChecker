using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using LibreHardwareMonitor.Hardware.Cpu;

namespace Mknk.LaptopFanChecker
{
    // The MMIO limit used by notebook firmware can differ from MSR_PKG_POWER_LIMIT.
    // Only read the power unit and the low dword of the package limit, never PL2 or an MSR fallback.
    internal sealed class IntelPl1Reader : IDisposable
    {
        private const string ModuleHash = "3F82B832D99B4AAC37D2A20FDB7C9BAA2A3BC0488612C9019C9484EB0E8A6EAE";
        private const ulong PackagePowerSkuUnit = 0x5938;
        private const ulong PackageRaplLimit = 0x59A0;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern IntPtr GetProcAddress(IntPtr library, [MarshalAs(UnmanagedType.LPStr)] string name);
        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern bool FreeLibrary(IntPtr library);

        private delegate int Open(out IntPtr handle);
        private delegate int Load(IntPtr handle, byte[] module, UIntPtr size);
        private delegate int Execute(IntPtr handle, [MarshalAs(UnmanagedType.LPStr)] string name,
            ref ulong input, UIntPtr inputCount, out ulong output, UIntPtr outputCount, out UIntPtr count);
        private delegate int Close(IntPtr handle);

        private IntPtr _library;
        private IntPtr _handle;
        private Execute _execute;
        private Close _close;

        public static IntelPl1Reader TryOpen(GenericCpu cpu)
        {
            if (cpu == null || !Environment.Is64BitProcess) return null;
            IntelPl1Reader reader = new IntelPl1Reader();
            try
            {
                CpuId id = cpu.CpuId[0][0];
                if (id.Vendor != Vendor.Intel || id.Family != 6 || !SupportedClient(id.Model)) return null;
                if (reader.Initialize()) return reader;
            }
            catch (Exception) { } // Optional sensor. A missing DLL/module must not interrupt thermal protection.
            reader.Dispose();
            return null;
        }

        private static bool SupportedClient(uint model)
        {
            // Intel Core client families with the 5938h/59A0h register layout.
            switch (model)
            {
                case 0x4E: case 0x5E: case 0x8E: case 0x9E: // Skylake, Kaby/Coffee Lake
                case 0xA5: case 0xA6: case 0x7D: case 0x7E: // Comet/Ice Lake
                case 0x8C: case 0x8D: case 0xA7: // Tiger/Rocket Lake
                case 0x97: case 0x9A: case 0xB7: case 0xBA: case 0xBF: // Alder/Raptor Lake
                    return true;
                default: return false;
            }
        }

        private bool Initialize()
        {
            byte[] module = File.ReadAllBytes(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "IntelMCHBAR.bin"));
            using (SHA256 hash = SHA256.Create())
                if (BitConverter.ToString(hash.ComputeHash(module)).Replace("-", "") != ModuleHash) return false;

            // Load only the existing driver installation, never a library in the working directory.
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (String.IsNullOrEmpty(programs)) return false;
            const uint SearchSystem32 = 0x800;
            _library = LoadLibraryEx(Path.Combine(programs, "PawnIO", "PawnIOLib.dll"), IntPtr.Zero, SearchSystem32);
            if (_library == IntPtr.Zero) return false;
            Open open = (Open)Marshal.GetDelegateForFunctionPointer(GetProcAddress(_library, "pawnio_open"), typeof(Open));
            Load load = (Load)Marshal.GetDelegateForFunctionPointer(GetProcAddress(_library, "pawnio_load"), typeof(Load));
            _execute = (Execute)Marshal.GetDelegateForFunctionPointer(GetProcAddress(_library, "pawnio_execute"), typeof(Execute));
            _close = (Close)Marshal.GetDelegateForFunctionPointer(GetProcAddress(_library, "pawnio_close"), typeof(Close));
            return open(out _handle) == 0 && _handle != IntPtr.Zero && load(_handle, module, (UIntPtr)module.Length) == 0;
        }

        private uint? ReadDword(ulong offset)
        {
            ulong value;
            UIntPtr count;
            if (_execute(_handle, "ioctl_read_dword", ref offset, (UIntPtr)1, out value, (UIntPtr)1, out count) != 0 ||
                count != (UIntPtr)1) return null;
            return unchecked((uint)value);
        }

        public double? ReadWatts()
        {
            if (_handle == IntPtr.Zero) return null;
            uint? units = ReadDword(PackagePowerSkuUnit);
            uint? limit = ReadDword(PackageRaplLimit);
            return units.HasValue && limit.HasValue ? PowerMetrics.DecodeDynamicPl1(units.Value, limit.Value) : null;
        }

        public void Dispose()
        {
            if (_handle != IntPtr.Zero) _close(_handle);
            if (_library != IntPtr.Zero) FreeLibrary(_library);
            _handle = _library = IntPtr.Zero;
        }
    }
}
