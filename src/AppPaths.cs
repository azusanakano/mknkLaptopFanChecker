using System;
using System.IO;

namespace Mknk.LaptopFanChecker
{
    internal static class AppPaths
    {
        // The native host owns the temporary directory. Never store user data or
        // register a logon task there. Only the test harness runs without the host.
        public static string PortableExecutable { get; private set; }

        public static void Initialize(string launcher)
        {
            PortableExecutable = String.IsNullOrEmpty(launcher) ? null : Path.GetFullPath(launcher);
        }

        public static string ApplicationDirectory
        {
            get
            {
                return PortableExecutable == null ? AppDomain.CurrentDomain.BaseDirectory
                    : Path.GetDirectoryName(PortableExecutable);
            }
        }
    }
}
