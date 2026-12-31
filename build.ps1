# WinSetupManager 빌드. Windows 내장 csc.exe 를 쓰므로 SDK 가 필요 없다.
param([string]$OutDir = (Join-Path $PSScriptRoot 'dist'))

$ErrorActionPreference = 'Stop'
$src = Join-Path $PSScriptRoot 'src\WinSetupManager'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$sources = Get-ChildItem $src -Filter *.cs | ForEach-Object { $_.FullName }
New-Item -ItemType Directory -Force $OutDir | Out-Null
$out = Join-Path $OutDir 'WinSetupManager.exe'
& $csc -nologo -warnaserror+ -target:winexe -platform:anycpu -optimize+ -codepage:65001 "-win32manifest:$src\app.manifest" "-out:$out" `
    -r:System.Management.dll -r:System.Windows.Forms.dll -r:System.Drawing.dll -r:System.Core.dll -r:Microsoft.CSharp.dll $sources
if ($LASTEXITCODE -ne 0) { throw 'csc 빌드 실패' }
Get-Item $out | Select-Object Name, Length
