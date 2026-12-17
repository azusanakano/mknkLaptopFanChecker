param(
    [ValidatePattern('^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$')]
    [string]$Version
)

$ErrorActionPreference = 'Stop'
$source = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'src\AppInfo.cs') -Raw
if ($source -notmatch 'public const string Version = "(\d+\.\d+\.\d+)";') {
    throw 'Cannot determine the current version.'
}
$old = [version]$Matches[1]
if (-not $Version) { $Version = "$($old.Major).$($old.Minor).$($old.Build + 1)" }
$next = [version]$Version
if ($next -le $old -or $next.Major -gt 65534 -or $next.Minor -gt 65534 -or $next.Build -gt 65534) {
    throw 'Specify a higher major.minor.patch version with each component between 0 and 65534.'
}

# Validate all inputs before writing any of them. Preserve existing line endings.
$changes = [ordered]@{}
foreach ($file in 'src\AppInfo.cs', 'app.manifest', 'native-launcher-source\launcher.manifest',
        'native-launcher-source\launcher.rc', 'README.md', 'GITHUB_RELEASE_GUIDE.md') {
    $path = Join-Path $PSScriptRoot $file
    $text = [IO.File]::ReadAllText($path)
    if (-not $text.Contains($old.ToString())) { throw "Expected v$old in $file" }
    $updated = $text.Replace($old.ToString(), $Version)
    if ($file.EndsWith('.rc')) {
        $from = $old.ToString().Replace('.', ',') + ',0'
        $to = $Version.Replace('.', ',') + ',0'
        if (-not $text.Contains($from)) { throw "Missing numeric file version in $file" }
        $updated = $updated.Replace($from, $to)
    }
    $changes[$path] = $updated
}
$notesPath = Join-Path $PSScriptRoot 'RELEASE_NOTES.md'
$notes = [IO.File]::ReadAllText($notesPath)
$heading = [regex]'(?m)^## '
if (-not $heading.IsMatch($notes)) { throw 'Missing release notes heading.' }
$pending = [regex]'(?m)^## 未リリース'
if ($pending.IsMatch($notes)) {
    $changes[$notesPath] = $pending.Replace($notes, "## v$Version", 1)
} else {
    $changes[$notesPath] = $heading.Replace($notes, "## v$Version"+[char]10+[char]10+"## ", 1)
}

foreach ($path in $changes.Keys) {
    [IO.File]::WriteAllText($path, $changes[$path], [Text.UTF8Encoding]::new($false))
}
Write-Host "Version v$old -> v$Version. Update the release notes and rebuild both executables."
