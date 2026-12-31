# 자동 시험. 이 PC 의 설정, 프로그램, 드라이버를 바꾸지 않는다.
#   tests\run.ps1           logic, ui, system 을 동시에
#   tests\run.ps1 logic     가짜 저장소와 시험용 레지스트리 경로(HKCU\Software\WinSetupManagerTests)로 적용, 백업, 복원 시험
#   tests\run.ps1 ui        예시 값으로 화면을 그려 obj\tests 에 저장
#   tests\run.ps1 system    이 PC 의 설정과 장치를 읽기만 해서 출력
#   tests\run.ps1 pipe      관리자 쪽과의 통신 시험만 40초 동안 반복한다 (따로 실행)
#   tests\run.ps1 wu        Windows 업데이트에서 드라이버를 검색만 한다 (인터넷 필요, 따로 실행)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$out = Join-Path $root 'obj\tests'
New-Item -ItemType Directory -Force $out | Out-Null
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$sources = Get-ChildItem (Join-Path $root 'src\WinSetupManager') -Filter *.cs | ForEach-Object { $_.FullName }
$part = if ($args.Count) { $args[0] } else { 'all' }
$exe = Join-Path $out "Tests-$part.exe"   # 따로 실행해도 서로 덮어쓰지 않는다
& $csc -nologo -codepage:65001 -main:WinSetup.Tests "-out:$exe" `
    -r:System.Management.dll -r:System.Windows.Forms.dll -r:System.Drawing.dll -r:System.Core.dll -r:Microsoft.CSharp.dll $sources (Join-Path $PSScriptRoot 'Tests.cs')
if ($LASTEXITCODE -ne 0) { throw 'csc failed' }
if ($args.Count) { & $exe @args; exit $LASTEXITCODE }

$jobs = foreach ($n in 'logic', 'ui', 'system') {
    $log = Join-Path $out "$n.log"
    $p = Start-Process $exe $n -NoNewWindow -PassThru -RedirectStandardOutput $log
    $null = $p.Handle   # 없으면 끝난 뒤 ExitCode 를 읽지 못한다
    [pscustomobject]@{ Name = $n; Process = $p; Log = $log }
}
$failed = 0
foreach ($j in $jobs) {
    $j.Process.WaitForExit()
    "== $($j.Name)"
    Get-Content $j.Log -Encoding UTF8
    if ($j.Process.ExitCode -ne 0) { $failed++ }
}
exit $failed
