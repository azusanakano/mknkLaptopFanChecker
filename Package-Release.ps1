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
if (-not (Test-Path (Join-Path $projectRoot 'build\gui\mknkLaptopFanChecker.exe'))) {
    throw 'Managed application is missing. Run Build-Windows.ps1 before packaging.'
}

$launcherVersion = (Get-Item -LiteralPath (Join-Path $projectRoot 'mknkLaptopFanChecker.exe')).VersionInfo.ProductVersion
$guiVersion = (Get-Item -LiteralPath (Join-Path $projectRoot 'build\gui\mknkLaptopFanChecker.exe')).VersionInfo.ProductVersion
if (-not $Version) { $Version = $guiVersion }
if ($Version -notmatch '^\d+\.\d+\.\d+$' -or $Version -ne $guiVersion -or $Version -ne $launcherVersion) {
    throw 'The package, launcher and GUI must have the same product version. Rebuild both executables.'
}
. (Join-Path $projectRoot 'native-launcher-source/PortableFiles.ps1')
Assert-PortableResources $projectRoot
$packageName = "NekoSystem-PCFanChecker-$Version-win64"
$stage = Join-Path $outputRoot $packageName
$archive = Join-Path $outputRoot ($packageName + '.zip')

if (Test-Path -LiteralPath $stage) {
    $existing = Get-Item -LiteralPath $stage -Force
    if (-not $existing.PSIsContainer -or $existing.Parent.FullName -ne (Get-Item -LiteralPath $outputRoot).FullName -or
        $existing.Name -ne $packageName -or ($existing.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Unexpected release staging directory.'
    }
}
New-Item -ItemType Directory -Force -Path $stage | Out-Null

# The stage might contain a user's reports. Never delete or archive the directory.
$exe = Join-Path $stage 'mknkLaptopFanChecker.exe'
Copy-Item -LiteralPath (Join-Path $projectRoot 'mknkLaptopFanChecker.exe') -Destination $exe -Force
Compress-Archive -LiteralPath $exe -DestinationPath $archive -CompressionLevel Optimal -Force
$zipHash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
"$zipHash  $packageName.zip" | Set-Content -LiteralPath ($archive + '.sha256') -Encoding ascii
Write-Host "Portable EXE: $exe"
Write-Host "Created: $archive"
