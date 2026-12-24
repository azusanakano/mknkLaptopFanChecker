param([string]$ApplicationPath = (Join-Path $PSScriptRoot '..\mknkLaptopFanChecker.exe'))

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$version = (Get-Item -LiteralPath $ApplicationPath).VersionInfo.ProductVersion
$testRoot = Join-Path ([IO.Path]::GetTempPath()) ("mknk-portable-" + [guid]::NewGuid().ToString('N'))
$folder = Join-Path $testRoot '単体 & USB'
$app = Join-Path $folder 'ファン 検査.exe'

function Assert-ExtractedFiles([string]$Directory, [string]$Source, [string[]]$Expected) {
    $actual = @(Get-ChildItem -LiteralPath $Directory -Recurse -File -Force)
    if ($actual.Count -ne $Expected.Count) { throw "Unexpected file count in $Directory" }
    foreach ($name in $Expected) {
        $hash = (Get-FileHash -LiteralPath (Join-Path $Directory $name) -Algorithm SHA256).Hash
        if ($hash -ne (Get-FileHash -LiteralPath (Join-Path $Source $name) -Algorithm SHA256).Hash) {
            throw "Incorrect bundled file: $name"
        }
    }
}

function Start-PortableTest([string]$Argument) {
    $info = [Diagnostics.ProcessStartInfo]::new($app, $Argument)
    $info.WorkingDirectory = $testRoot
    $info.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
    $info.UseShellExecute = $false
    $info.Environment['TEMP'] = $testRoot
    $info.Environment['TMP'] = $testRoot
    return [Diagnostics.Process]::Start($info)
}

New-Item -ItemType Directory -Path $folder | Out-Null
$launcher = $gui = $export = $null
try {
    Copy-Item -LiteralPath $ApplicationPath -Destination $app
    $direct = [Diagnostics.ProcessStartInfo]::new((Join-Path $root 'build\gui\mknkLaptopFanChecker.exe'), '--demo')
    $direct.WindowStyle = [Diagnostics.ProcessWindowStyle]::Hidden
    $direct.UseShellExecute = $false
    $direct.Environment['MKNK_FAN_PORTABLE_EXE'] = $app
    $payload = [Diagnostics.Process]::Start($direct)
    if (!$payload.WaitForExit(5000)) { $payload.Kill(); throw 'Private GUI ran independently.' }
    if ($payload.ExitCode -ne 2) { throw 'Unexpected result from direct GUI startup.' }
    $launcher = Start-PortableTest '--demo'
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    do {
        Start-Sleep -Milliseconds 150
        if ($launcher.HasExited) { throw "Launcher exited early: $($launcher.ExitCode)" }
        $gui = Get-Process -Name mknkLaptopFanChecker -ErrorAction SilentlyContinue |
            Where-Object { $_.Parent.Id -eq $launcher.Id } | Select-Object -First 1
        if ($gui -and $gui.MainWindowTitle.Contains("v$version [デモ]")) { break }
        if ([DateTime]::UtcNow -gt $deadline) { throw "Missing demo title: $($gui.MainWindowTitle)" }
    } while ($true)

    $runtime = Split-Path -Parent $gui.Path
    if ((Split-Path -Leaf $runtime) -notlike 'mknkFan-*') { throw 'Unexpected GUI directory.' }
    . (Join-Path $root 'native-launcher-source/PortableFiles.ps1')
    $names = @(Get-PortableFiles | Where-Object Runtime)
    if (@(Get-ChildItem -LiteralPath $runtime -Recurse -File -Force).Count -ne $names.Count) { throw 'Unexpected runtime files' }
    foreach ($file in $names) {
        $name = Split-Path -Leaf $file.Path
        if ((Get-FileHash -LiteralPath (Join-Path $runtime $name)).Hash -ne
            (Get-FileHash -LiteralPath (Join-Path $root $file.Path)).Hash) { throw "Incorrect file: $name" }
    }

    # Simulate a GUI crash. The native host must still remove its own temporary files.
    $gui.Kill()
    if (!$launcher.WaitForExit(10000) -or (Test-Path -LiteralPath $runtime)) { throw 'Runtime cleanup failed.' }
    if (@(Get-ChildItem -LiteralPath $folder -Force).Count -ne 1) { throw 'Demo left files next to the EXE.' }

    $export = Start-PortableTest '--export-docs'
    if (!$export.WaitForExit(10000) -or $export.ExitCode -ne 0) { throw 'Document export failed.' }
    $documents = @('README.md', 'RELEASE_NOTES.md', 'LICENSE.txt', 'NATIVE_COMPONENTS.md', 'SECURITY.md',
        'THIRD_PARTY_NOTICES.md') + @(Get-ChildItem -LiteralPath (Join-Path $root 'licenses') -File |
            ForEach-Object { 'licenses/' + $_.Name })
    Assert-ExtractedFiles (Join-Path $folder 'mknkLaptopFanChecker-docs') $root $documents
    Write-Host "PASS: v$version standalone demo, $($names.Count) runtime files, cleanup, $($documents.Count) documents"
} finally {
    if ($gui -and !$gui.HasExited) { $gui.Kill() }
    if ($launcher -and !$launcher.WaitForExit(5000)) { $launcher.Kill($true) }
    if ($export -and !$export.HasExited) { $export.Kill() }
    $owned = Get-Item -LiteralPath $testRoot -Force
    if ($owned.Parent.FullName -eq (Get-Item -LiteralPath ([IO.Path]::GetTempPath())).FullName.TrimEnd('\') -and
        $owned.Name -match '^mknk-portable-[0-9a-f]{32}$' -and !($owned.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $owned.FullName -Recurse -Force
    }
}
