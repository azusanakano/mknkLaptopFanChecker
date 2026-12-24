using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Mknk.LaptopFanChecker
{
    internal static class PortableHost
    {
        public static string InitialHash { get; private set; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ProcessEntry
        {
            public uint Size, Usage, Id;
            public UIntPtr Heap;
            public uint Module, Threads, Parent;
            public int Priority;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
        }

        [DllImport("kernel32.dll")] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32First(IntPtr snapshot, ref ProcessEntry entry);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry entry);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
        [DllImport("kernel32.dll", EntryPoint = "FindResourceW")] private static extern IntPtr FindResource(IntPtr module, IntPtr name, IntPtr type);
        [DllImport("kernel32.dll")] private static extern bool FreeLibrary(IntPtr module);

        private static string ParentPath()
        {
            IntPtr snapshot = CreateToolhelp32Snapshot(2, 0); // TH32CS_SNAPPROCESS
            if (snapshot == new IntPtr(-1)) return null;
            try
            {
                using (Process self = Process.GetCurrentProcess())
                {
                    var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf(typeof(ProcessEntry)) };
                    for (bool ok = Process32First(snapshot, ref entry); ok; ok = Process32Next(snapshot, ref entry))
                    {
                        if (entry.Id != self.Id) continue;
                        using (Process parent = Process.GetProcessById((int)entry.Parent))
                            return parent.MainModule.FileName;
                    }
                }
                return null;
            }
            finally { CloseHandle(snapshot); }
        }

        public static bool Initialize()
        {
            const string variable = "MKNK_FAN_PORTABLE_EXE";
            string supplied = Environment.GetEnvironmentVariable(variable);
            Environment.SetEnvironmentVariable(variable, null);
            if (String.IsNullOrWhiteSpace(supplied)) return false;
            try
            {
                // Derive the target from the live parent, not a user-supplied path.
                string path = ParentPath();
                if (!String.Equals(path, supplied, StringComparison.OrdinalIgnoreCase) ||
                    Inspect(path) != new Version(AppInfo.Version)) return false;
                InitialHash = FileHash(path);
                AppPaths.Initialize(path);
                return true;
            }
            catch (Exception) { return false; }
        }

        public static Version Inspect(string path)
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            Version version;
            if (info.OriginalFilename != PortableRelease.AssetName || info.ProductName != AppInfo.ProductName ||
                !Version.TryParse(info.ProductVersion, out version) || version.Build < 0 || version.Revision != -1 ||
                info.FileVersion != info.ProductVersion)
                throw new InvalidDataException("製品名または版番号が一致しません。");

            using (var reader = new BinaryReader(File.OpenRead(path)))
            {
                if (reader.ReadUInt16() != 0x5A4D) throw new InvalidDataException();
                reader.BaseStream.Position = 0x3c;
                reader.BaseStream.Position = reader.ReadUInt32();
                if (reader.ReadUInt32() != 0x4550 || reader.ReadUInt16() != 0x8664)
                    throw new InvalidDataException("x64版のEXEではありません。");
            }
            // Read resources only. Do not load executable code from the download.
            IntPtr module = LoadLibraryEx(path, IntPtr.Zero, 2); // LOAD_LIBRARY_AS_DATAFILE
            if (module == IntPtr.Zero) throw new InvalidDataException();
            try
            {
                foreach (int id in new[] { 201, 202, 203, 204, 301 })
                    if (FindResource(module, (IntPtr)id, (IntPtr)10) == IntPtr.Zero)
                        throw new InvalidDataException("ポータブル版の内蔵ファイルが不足しています。");
            }
            finally { FreeLibrary(module); }
            return version;
        }

        public static string Hash(Stream input)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "");
        }

        public static string FileHash(string path)
        {
            using (var stream = File.OpenRead(path)) return Hash(stream);
        }
    }
}
