param(
    [string]$OutputDirectory = ".."
)

$ErrorActionPreference = "Stop"
$sourceRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$output = if ([IO.Path]::IsPathRooted($OutputDirectory)) { [IO.Path]::GetFullPath($OutputDirectory) }
          else { [IO.Path]::GetFullPath((Join-Path $sourceRoot $OutputDirectory)) }
New-Item -ItemType Directory -Force -Path $output | Out-Null

$compiler = Get-Command cl.exe -ErrorAction SilentlyContinue
$resourceCompiler = Get-Command rc.exe -ErrorAction SilentlyContinue
if (-not $compiler -or -not $resourceCompiler) {
    throw "Visual Studio 2022 Build Tools の x64 Native Tools Command Prompt から実行してください。"
}

$intermediate = Join-Path $output ([guid]::NewGuid().ToString('N'))
Push-Location $sourceRoot
try {
    & rc.exe /nologo /fo "$intermediate.res" launcher.rc
    if ($LASTEXITCODE -ne 0) { throw "リソースのコンパイルに失敗しました。" }

    & cl.exe /nologo /std:c++20 /O2 /EHsc /MT /DUNICODE /D_UNICODE /utf-8 `
        launcher.cpp "$intermediate.res" /Fo"$intermediate.obj" /Fe:"$output\mknkLaptopFanChecker.exe" `
        /link /SUBSYSTEM:WINDOWS /MACHINE:X64 /MANIFEST:NO shell32.lib user32.lib advapi32.lib ole32.lib
    if ($LASTEXITCODE -ne 0) { throw "ネイティブランチャーのビルドに失敗しました。" }
} finally {
    Pop-Location
    Remove-Item -LiteralPath "$intermediate.res", "$intermediate.obj" -ErrorAction SilentlyContinue
}

Write-Host "Built: $output\mknkLaptopFanChecker.exe"
