param(
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version,
    [string]$OutputDirectory = 'artifacts'
)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$outputRoot = [System.IO.Path]::GetFullPath((Join-Path $projectRoot $OutputDirectory))

if (-not (Test-Path (Join-Path $projectRoot 'mknkLaptopFanChecker.exe'))) {
    throw 'Native launcher is missing. Build it before packaging.'
}
if (-not (Test-Path (Join-Path $projectRoot 'runtime\mknkLaptopFanChecker.exe'))) {
    throw 'Managed application is missing. Run Build-Windows.ps1 before packaging.'
}

$launcherVersion = (Get-Item -LiteralPath (Join-Path $projectRoot 'mknkLaptopFanChecker.exe')).VersionInfo.ProductVersion
$guiVersion = (Get-Item -LiteralPath (Join-Path $projectRoot 'runtime\mknkLaptopFanChecker.exe')).VersionInfo.ProductVersion
if (-not $Version) { $Version = $guiVersion }
if ($Version -notmatch '^\d+\.\d+\.\d+$' -or $Version -ne $guiVersion -or $Version -ne $launcherVersion) {
    throw 'The package, launcher and GUI must have the same product version. Rebuild both executables.'
}
$packageName = "NekoSystem-PCFanChecker-$Version-win64"
$stage = Join-Path $outputRoot $packageName
$archive = Join-Path $outputRoot ($packageName + '.zip')

if (Test-Path -LiteralPath $stage) {
    $existing = Get-Item -LiteralPath $stage -Force
    if (-not $existing.PSIsContainer -or $existing.Parent.FullName -ne (Get-Item -LiteralPath $outputRoot).FullName -or
        $existing.Name -ne $packageName -or ($existing.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Unexpected release staging directory.'
    }
    Remove-Item -LiteralPath $existing.FullName -Recurse -Force
}
if (Test-Path -LiteralPath $archive) { Remove-Item -LiteralPath $archive -Force }
New-Item -ItemType Directory -Force -Path $stage | Out-Null

$files = @(
    'mknkLaptopFanChecker.exe', 'app.ico', 'README.md', 'RELEASE_NOTES.md',
    'LICENSE.txt', 'NATIVE_COMPONENTS.md', 'SECURITY.md', 'THIRD_PARTY_NOTICES.md'
)
foreach ($file in $files) {
    Copy-Item (Join-Path $projectRoot $file) (Join-Path $stage $file) -Force
}
# Reports may contain device details. Only ship the application and its runtime dependencies.
$runtimeStage = New-Item -ItemType Directory -Path (Join-Path $stage 'runtime')
$runtimeFiles = @('mknkLaptopFanChecker.exe', 'mknkLaptopFanChecker.exe.config', 'PawnIO_setup.exe',
    'IntelMCHBAR.bin', 'LibreHardwareMonitorLib.xml')
Get-ChildItem -LiteralPath (Join-Path $projectRoot 'runtime') -File |
    Where-Object { $_.Extension -eq '.dll' -or $_.Name -in $runtimeFiles } |
    Copy-Item -Destination $runtimeStage.FullName
Copy-Item (Join-Path $projectRoot 'licenses') (Join-Path $stage 'licenses') -Recurse -Force
Copy-Item (Join-Path $projectRoot 'resources') (Join-Path $stage 'resources') -Recurse -Force

$checksumPath = Join-Path $stage 'CHECKSUMS.txt'
$stageLength = $stage.Length + 1
Get-ChildItem $stage -File -Recurse |
    Where-Object { $_.FullName -ne $checksumPath } |
    Sort-Object FullName |
    ForEach-Object {
        $relative = $_.FullName.Substring($stageLength).Replace('\', '/')
        $hash = (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  $relative"
    } | Set-Content $checksumPath -Encoding ascii

Compress-Archive -Path $stage -DestinationPath $archive -CompressionLevel Optimal
$zipHash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
"$zipHash  $packageName.zip" | Set-Content -LiteralPath ($archive + '.sha256') -Encoding ascii
Write-Host "Created: $archive"
