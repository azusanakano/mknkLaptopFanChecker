param(
    [switch]$Run,
    [switch]$Demo,
    [string]$OutputDirectory = '.'
)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$runtimeDir = Join-Path $projectRoot 'runtime'
$outputDir = Join-Path $projectRoot 'build\gui'
$portableDir = [System.IO.Path]::GetFullPath((Join-Path $projectRoot $OutputDirectory))
if ($portableDir.TrimEnd('\') -in $outputDir, $runtimeDir) { throw 'Choose a directory outside the GUI and dependency folders.' }
$outputPath = Join-Path $outputDir 'mknkLaptopFanChecker.exe'
$manifestPath = Join-Path $projectRoot 'app.manifest'
$iconPath = Join-Path $projectRoot 'app.ico'
$configPath = Join-Path $projectRoot 'App.config'
$libraryPath = Join-Path $runtimeDir 'LibreHardwareMonitorLib.dll'

$compilerCandidates = @(
    "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe",
    "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe"
)
$compiler = $compilerCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $compiler) {
    throw '.NET Framework C# compiler was not found. Enable .NET Framework 4.8 in Windows Features.'
}
if (-not (Test-Path $libraryPath)) {
    throw 'LibreHardwareMonitorLib.dll is missing from the runtime folder.'
}
if (-not (Test-Path $iconPath)) {
    throw 'app.ico is missing from the application folder.'
}

$sources = Get-ChildItem (Join-Path $projectRoot 'src') -Filter '*.cs' | Sort-Object Name | ForEach-Object { $_.FullName }
$arguments = @(
    '/nologo',
    '/target:winexe',
    '/platform:anycpu',
    '/optimize+',
    '/warn:4',
    '/warnaserror+',
    '/codepage:65001',
    "/out:$outputPath",
    "/win32manifest:$manifestPath",
    "/win32icon:$iconPath",
    '/reference:System.dll',
    '/reference:System.Core.dll',
    '/reference:System.Drawing.dll',
    '/reference:System.Management.dll',
    '/reference:System.Net.Http.dll',
    '/reference:System.Runtime.Serialization.dll',
    '/reference:System.Xml.dll',
    '/reference:System.Windows.Forms.dll',
    "/reference:$libraryPath"
) + $sources

# The compiler bundled with .NET Framework predates deterministic builds.
$compilerHelp = & $compiler /help | Out-String
if ($compilerHelp -match '/deterministic') {
    $arguments = @('/deterministic+') + $arguments
}

Write-Host 'Building mknkLaptopFanChecker...'
New-Item -ItemType Directory -Force -Path $outputDir | Out-Null
& $compiler $arguments
if ($LASTEXITCODE -ne 0) {
    throw "Build failed with exit code $LASTEXITCODE"
}
Copy-Item -LiteralPath $configPath -Destination ($outputPath + '.config') -Force
if (!(Get-Command cl.exe -ErrorAction SilentlyContinue)) {
    $vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio\Installer\vswhere.exe'
    $vs = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
    if (!$vs) { throw 'Visual Studio C++ x64 build tools are required.' }
    Import-Module (Join-Path $vs 'Common7\Tools\Microsoft.VisualStudio.DevShell.dll')
    Enter-VsDevShell -VsInstallPath $vs -DevCmdArguments '-arch=x64 -host_arch=x64 -no_logo' -SkipAutomaticLocation
}
& (Join-Path $projectRoot 'native-launcher-source\Build-NativeLauncher.ps1') -OutputDirectory $portableDir
$outputPath = Join-Path $portableDir 'mknkLaptopFanChecker.exe'
Write-Host "Built portable EXE: $outputPath"

if ($Run) {
    if ($Demo) { Start-Process -FilePath $outputPath -ArgumentList '--demo' }
    else { Start-Process -FilePath $outputPath -Verb RunAs }
}
