param([string]$ApplicationPath = (Join-Path $PSScriptRoot '..\build\gui\mknkLaptopFanChecker.exe'))

$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$dir = New-Item -ItemType Directory -Force -Path (Join-Path $PSScriptRoot 'bin\manual\monitoring')
$app = Join-Path $dir.FullName 'mknkLaptopFanChecker.exe'
Copy-Item -LiteralPath $ApplicationPath -Destination $app -Force
$output = Join-Path $dir.FullName 'MonitoringWindowsTests.exe'
& $compiler /nologo /target:exe /warnaserror+ /codepage:65001 "/out:$output" "/reference:$app" `
    /reference:System.Windows.Forms.dll /reference:System.Drawing.dll (Join-Path $PSScriptRoot 'MonitoringWindowsTests.cs')
if ($LASTEXITCODE -ne 0) { throw 'Monitoring test compilation failed' }
& $output
if ($LASTEXITCODE -ne 0) { throw 'Monitoring tests failed' }
