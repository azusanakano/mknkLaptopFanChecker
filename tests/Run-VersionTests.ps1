param(
    [ValidatePattern('^[0-9a-fA-F]{40}$')]
    [string]$BaseCommit,
    [string]$PackagePath
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$versionPattern = 'public const string Version = "(\d+\.\d+\.\d+)";'
$source = Get-Content -LiteralPath (Join-Path $root 'src\AppInfo.cs') -Raw
if ($source -notmatch $versionPattern) { throw 'Missing product version in AppInfo.cs' }
$version = $Matches[1]

if ($BaseCommit -and $BaseCommit -notmatch '^0+$') {
    git -C $root diff --quiet $BaseCommit -- src native-launcher-source app.manifest App.config mknkLaptopFanChecker.csproj app.ico
    if ($LASTEXITCODE -gt 1) { throw 'Failed to compare application sources.' }
    if ($LASTEXITCODE -eq 1) {
        $oldSource = git -C $root show "$($BaseCommit):src/AppInfo.cs" | Out-String
        if ($oldSource -match $versionPattern -and [version]$version -le [version]$Matches[1]) {
            throw 'Application changes need a new version. Run ./Update-Version.ps1 and rebuild both executables.'
        }
    }
}

foreach ($file in 'mknkLaptopFanChecker.exe', 'runtime\mknkLaptopFanChecker.exe') {
    $info = (Get-Item -LiteralPath (Join-Path $root $file)).VersionInfo
    $number = $info.FileMajorPart, $info.FileMinorPart, $info.FileBuildPart, $info.FilePrivatePart -join '.'
    if ($info.ProductVersion -ne $version -or $number -ne "$version.0") { throw "Version mismatch in $file" }
}
foreach ($file in 'app.manifest','native-launcher-source\launcher.manifest') {
    [xml]$manifest = Get-Content -LiteralPath (Join-Path $root $file) -Raw
    if ($manifest.assembly.assemblyIdentity.version -ne "$version.0") { throw "Version mismatch in $file" }
}
foreach ($file in 'README.md','GITHUB_RELEASE_GUIDE.md','RELEASE_NOTES.md') {
    $content = Get-Content -LiteralPath (Join-Path $root $file) -Raw -Encoding utf8
    if ($content -notmatch 'v(\d+\.\d+\.\d+)' -or $Matches[1] -ne $version) { throw "Version mismatch in $file" }
}
if ($env:GITHUB_REF_TYPE -eq 'tag' -and $env:GITHUB_REF_NAME -ne "v$version") { throw 'Version mismatch in release tag.' }
if ($PackagePath) {
    $zip = Get-Item -LiteralPath $PackagePath
    if ($zip.Name -ne "NekoSystem-PCFanChecker-$version-win64.zip") { throw 'Package name does not match the build.' }
}
Write-Host "PASS: product version $version"
