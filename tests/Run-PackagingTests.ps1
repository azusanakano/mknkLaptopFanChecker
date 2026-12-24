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
    foreach ($dir in 'runtime', 'licenses', 'src', 'native-launcher-source') {
        New-Item -ItemType Directory -Path (Join-Path $fixture $dir) | Out-Null
    }
    $required = @('Package-Release.ps1', 'Build-Windows.ps1', 'App.config', 'app.ico', 'app.manifest',
        'mknkLaptopFanChecker.exe', 'native-launcher-source/portable-files.inc', 'native-launcher-source/PortableFiles.ps1')
    . (Join-Path $source 'native-launcher-source/PortableFiles.ps1')
    $required += (Get-PortableFiles).Path
    foreach ($name in $required) {
        Copy-Item -LiteralPath (Join-Path $source $name) -Destination (Join-Path $fixture $name)
    }
    Get-ChildItem -LiteralPath (Join-Path $source 'src') -File -Filter '*.cs' |
        Copy-Item -Destination (Join-Path $fixture 'src')
    Set-Content -LiteralPath (Join-Path $fixture 'runtime/settings.ini') -Value 'private test data'
    & (Join-Path $fixture 'Build-Windows.ps1') -OutputDirectory 'alternate'
    if (Test-Path -LiteralPath (Join-Path $fixture 'alternate/settings.ini')) { $failures += 'copied private settings' }
    if (!(Test-Path -LiteralPath (Join-Path $fixture 'alternate/LibreHardwareMonitorLib.dll'))) { throw 'Missing runtime' }
    foreach ($name in 'README.md', 'runtime/mknkLaptopFanChecker.exe') {
        if (!(Test-StaleResource $name)) { $failures += "accepted stale $name" }
    }
    if (Test-Path -LiteralPath (Join-Path $fixture 'artifacts')) { $failures += 'wrote artifacts before verification' }
    if ($failures.Count) { throw ($failures -join ', ') }
    Write-Host 'PASS: alternate build excludes private files and stale resources fail before packaging'
} finally {
    $owned = Get-Item -LiteralPath $fixture -Force
    if ($owned.Parent.FullName.TrimEnd('\') -eq $temp -and $owned.Name -match '^fan-package-[0-9a-f]{32}$' -and
        !($owned.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $owned.FullName -Recurse -Force
    }
}
