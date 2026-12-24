function Get-PortableFiles {
    $ids = @{}
    $paths = @{}
    foreach ($line in Get-Content -LiteralPath (Join-Path $PSScriptRoot 'portable-files.inc')) {
        if ($line -match '^\s*(//.*)?$') { continue }
        if ($line -cnotmatch '^(GUI|RUNTIME|DOCUMENT)_FILE\(([1-9][0-9]{0,4}), "\.\./((?:build/gui/|runtime/|licenses/)?[\w-][\w.-]*)"\)$') {
            throw "Invalid portable file declaration: $line"
        }
        $id = [int]$Matches[2]
        $path = $Matches[3]
        $kind = $Matches[1]
        if ($id -gt 65535 -or ($kind -eq 'RUNTIME') -ne $path.StartsWith('runtime/') -or
            ($kind -eq 'GUI') -ne $path.StartsWith('build/gui/') -or $path.EndsWith('.')) {
            throw "Invalid portable resource: $line"
        }
        $ids.Add($id, $path)
        $paths.Add($path, $id)
        [pscustomobject]@{ Id = $id; Path = $path; Runtime = $kind -ne 'DOCUMENT' }
    }
    if (!$paths.ContainsKey('build/gui/mknkLaptopFanChecker.exe') -or !$paths.ContainsKey('README.md')) {
        throw 'Incomplete portable file list.'
    }
}

function Assert-PortableResources([string]$ProjectRoot) {
    if (!('FanChecker.PortableResources' -as [type])) {
        Add-Type -Namespace FanChecker -Name PortableResources -MemberDefinition @'
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr LoadLibraryEx(string path, IntPtr file, uint flags);
        [DllImport("kernel32.dll")]
        public static extern bool FreeLibrary(IntPtr module);
        [DllImport("kernel32.dll", EntryPoint = "FindResourceW")]
        private static extern IntPtr FindResource(IntPtr module, IntPtr name, IntPtr type);
        [DllImport("kernel32.dll")]
        private static extern uint SizeofResource(IntPtr module, IntPtr info);
        [DllImport("kernel32.dll")]
        private static extern IntPtr LoadResource(IntPtr module, IntPtr info);
        [DllImport("kernel32.dll")]
        private static extern IntPtr LockResource(IntPtr resource);

        public static string Hash(IntPtr module, int id)
        {
            IntPtr info = FindResource(module, (IntPtr)id, (IntPtr)10); // RT_RCDATA
            if (info == IntPtr.Zero) return null;
            uint length = SizeofResource(module, info);
            IntPtr data = LockResource(LoadResource(module, info));
            if (data == IntPtr.Zero || length == 0) return null;
            byte[] bytes = new byte[checked((int)length)];
            Marshal.Copy(data, bytes, 0, bytes.Length);
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
        }
'@
    }
    $launcher = Join-Path $ProjectRoot 'mknkLaptopFanChecker.exe'
    # LOAD_LIBRARY_AS_DATAFILE_EXCLUSIVE maps resources without running the app.
    $module = [FanChecker.PortableResources]::LoadLibraryEx($launcher, [IntPtr]::Zero, 0x40)
    if ($module -eq [IntPtr]::Zero) { throw 'Cannot read launcher resources.' }
    try {
        $files = @(Get-PortableFiles)
        foreach ($file in $files) {
            $expected = (Get-FileHash -LiteralPath (Join-Path $ProjectRoot $file.Path) -Algorithm SHA256).Hash
            if ([FanChecker.PortableResources]::Hash($module, $file.Id) -ne $expected) {
                throw "Stale portable resource: $($file.Path). Rebuild the launcher."
            }
        }
        Write-Host "Verified $($files.Count) embedded resources."
    } finally {
        [void][FanChecker.PortableResources]::FreeLibrary($module)
    }
}
