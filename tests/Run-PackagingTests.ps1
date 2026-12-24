param([string]$ApplicationPath = (Join-Path $PSScriptRoot '..\mknkLaptopFanChecker.exe'))
$ErrorActionPreference = 'Stop'
$source = Split-Path -Parent $PSScriptRoot
$temp = (Get-Item -LiteralPath ([IO.Path]::GetTempPath())).FullName.TrimEnd('\')
$fixture = Join-Path $temp ("fan-package-" + [guid]::NewGuid().ToString('N'))
$failures = @()

function Test-StaleResource([string]$RelativePath) {
    $file = Join-Path $fixture $RelativePath
    $original = [IO.File]::ReadAllBytes($file)
    try {
        # Appending a byte preserves the PE version of the GUI.
        $stream = [IO.File]::Open($file, [IO.FileMode]::Append)
        try { $stream.WriteByte(32) } finally { $stream.Dispose() }
        try {
            & (Join-Path $fixture 'Package-Release.ps1')
            return $false
        } catch {
            if (!$_.Exception.Message.Contains("Stale portable resource: $RelativePath")) { throw }
            return $true
        }
    } finally {
        [IO.File]::WriteAllBytes($file, $original)
    }
}

New-Item -ItemType Directory -Path $fixture | Out-Null
try {
    foreach ($dir in 'runtime', 'licenses', 'src', 'native-launcher-source', 'build/gui') {
        New-Item -ItemType Directory -Path (Join-Path $fixture $dir) | Out-Null
    }
    $required = @('Package-Release.ps1', 'Build-Windows.ps1', 'App.config', 'app.ico', 'app.manifest',
        'native-launcher-source/launcher.cpp', 'native-launcher-source/launcher.manifest', 'native-launcher-source/app.ico',
        'native-launcher-source/Build-NativeLauncher.ps1', 'native-launcher-source/launcher.rc',
        'native-launcher-source/portable-files.inc', 'native-launcher-source/PortableFiles.ps1')
    Copy-Item -LiteralPath $ApplicationPath -Destination (Join-Path $fixture 'mknkLaptopFanChecker.exe')
    . (Join-Path $source 'native-launcher-source/PortableFiles.ps1')
    $required += (Get-PortableFiles).Path
    foreach ($name in $required) {
        Copy-Item -LiteralPath (Join-Path $source $name) -Destination (Join-Path $fixture $name)
    }
    Get-ChildItem -LiteralPath (Join-Path $source 'src') -File -Filter '*.cs' |
        Copy-Item -Destination (Join-Path $fixture 'src')
    Set-Content -LiteralPath (Join-Path $fixture 'runtime/settings.ini') -Value 'private test data'
    foreach ($name in 'README.md', 'build/gui/mknkLaptopFanChecker.exe') {
        if (!(Test-StaleResource $name)) { $failures += "accepted stale $name" }
    }
    if (Test-Path -LiteralPath (Join-Path $fixture 'artifacts')) { $failures += 'wrote artifacts before verification' }
    # Build a synthetic older portable host only inside the test fixture.
    $version = (Get-Item -LiteralPath $ApplicationPath).VersionInfo.ProductVersion
    foreach ($file in 'src/AppInfo.cs','app.manifest','native-launcher-source/launcher.rc','native-launcher-source/launcher.manifest') {
        $path = Join-Path $fixture $file
        $text = [IO.File]::ReadAllText($path).Replace($version, '0.0.1').Replace($version.Replace('.', ',') + ',0', '0,0,1,0')
        [IO.File]::WriteAllText($path, $text, [Text.UTF8Encoding]::new($false))
    }
    & (Join-Path $fixture 'Build-Windows.ps1') -OutputDirectory 'alternate'
    $output = @(Get-ChildItem -LiteralPath (Join-Path $fixture 'alternate') -Force)
    if ($output.Count -ne 1 -or $output[0].Name -cne 'mknkLaptopFanChecker.exe') { $failures += 'expected only one portable EXE' }
    if ($failures.Count) { throw ($failures -join ', ') }
    Write-Host 'PASS: alternate build excludes private files and stale resources fail before packaging'
    $hostPath = Join-Path $fixture 'alternate/更新 テスト.exe'
    Move-Item -LiteralPath $output[0].FullName -Destination $hostPath
    $test = Join-Path $fixture 'UpdateWindowsTests.exe'
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $sources = @('AppPaths.cs','AppInfo.cs','PortableHost.cs','PendingUpdate.cs','PortableRelease.cs') |
        ForEach-Object { Join-Path $source "src/$_" }
    & $compiler /nologo /warnaserror+ /target:exe /codepage:65001 "/out:$test" /reference:System.Net.Http.dll /reference:System.Runtime.Serialization.dll $sources (Join-Path $PSScriptRoot 'PortableUpdateWindowsTests.cs')
    if ($LASTEXITCODE) { throw 'Update tests failed to compile.' }

    $start = [Diagnostics.ProcessStartInfo]::new($hostPath, '--demo')
    $start.UseShellExecute = $false
    $start.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
    $start.WorkingDirectory = $fixture
    $launcher = [Diagnostics.Process]::Start($start)
    $gui = $null
    try {
        $deadline = [DateTime]::UtcNow.AddSeconds(20)
        do {
            Start-Sleep -Milliseconds 200
            $gui = Get-Process -Name mknkLaptopFanChecker -ErrorAction SilentlyContinue |
                Where-Object { $_.Parent.Id -eq $launcher.Id } | Select-Object -First 1
            if ($launcher.HasExited -or [DateTime]::UtcNow -gt $deadline) { throw 'Test host did not start.' }
        } until ($gui -and $gui.MainWindowTitle.Contains('v0.0.1 [デモ]'))
        & $test $fixture
        if ($LASTEXITCODE -or $gui.HasExited) { throw 'Update while the old host is mapped failed.' }
    } finally {
        if ($gui -and !$gui.HasExited) { $gui.Kill() }
        if (!$launcher.WaitForExit(10000)) { $launcher.Kill($true) }
    }
    & $test $fixture cleanup
    if ($LASTEXITCODE) { throw 'Update cleanup failed.' }
    & (Join-Path $PSScriptRoot 'Run-PortableTests.ps1') -ApplicationPath $hostPath
} finally {
    $owned = Get-Item -LiteralPath $fixture -Force
    if ($owned.Parent.FullName.TrimEnd('\') -eq $temp -and $owned.Name -match '^fan-package-[0-9a-f]{32}$' -and
        !($owned.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $owned.FullName -Recurse -Force
    }
}
