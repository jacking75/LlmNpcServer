# 참조 코덱 확인 (B-03).
#
# docs/schema/wire/reference/ 의 파이썬·C++ 코덱과 그것을 쓰는 sdk/ 의 두 SDK 가 골든 바이트 벡터와 맞는지 본다.
#
#   .\tools\check_wire_reference.ps1
#
# 이 저장소는 파이썬도 C++ 컴파일러도 **빌드 의존이 아니다.** 없으면 그 항목을
# "미실시" 로 적고 넘어간다 — 없는 것을 통과로 세지 않되, 남의 빌드를 깨지도 않는다.
# 숫자(크기·오프셋) 대조는 도구 없이도 `dotnet test --filter WireReferenceTests` 가 한다.

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$codec = Join-Path $root 'docs\schema\wire\reference\npc_wire.py'

$failed = $false
$skipped = @()

Write-Host '== 참조 코덱 확인 ==' -ForegroundColor Cyan

# --- 파이썬: 골든 벡터로 자체 시험 ---------------------------------------

$python = Get-Command python -ErrorAction SilentlyContinue

if ($null -eq $python) {
    $python = Get-Command python3 -ErrorAction SilentlyContinue
}

if ($null -eq $python) {
    Write-Host 'python 없음 — 파이썬 참조 코덱 검증 미실시' -ForegroundColor Yellow
    $skipped += 'python'
}
else {
    $env:PYTHONIOENCODING = 'utf-8'
    & $python.Source $codec
    if ($LASTEXITCODE -ne 0) {
        Write-Host 'python 참조 코덱 실패' -ForegroundColor Red
        $failed = $true
    }

    # unittest 는 결과를 표준오류로 쓴다. Windows PowerShell 5.1 은 그것을 오류로 읽어 멈춘다.
    $env:PYTHONDONTWRITEBYTECODE = '1'
    $tests = Join-Path $root 'sdk\python\tests'
    $code = "import sys, unittest; sys.stderr = sys.stdout; " +
        "sys.exit(not unittest.main(module=None, argv=['sdk', 'discover', '-s', sys.argv[1]], exit=False).result.wasSuccessful())"
    & $python.Source -c $code $tests
    if ($LASTEXITCODE -ne 0) {
        Write-Host 'python SDK 시험 실패' -ForegroundColor Red
        $failed = $true
    }
}

# --- C++: SDK 의 골든 시험을 빌드해 돌린다 --------------------------------

$cxx = $null
foreach ($name in @('g++', 'clang++')) {
    $found = Get-Command $name -ErrorAction SilentlyContinue
    if ($null -ne $found) { $cxx = $found; break }
}

if ($null -eq $cxx) {
    Write-Host 'C++ 컴파일러 없음 — C++ SDK 골든 시험 미실시' -ForegroundColor Yellow
    $skipped += 'c++'
}
else {
    $exe = Join-Path ([System.IO.Path]::GetTempPath()) "npc_golden_$PID.exe"
    $arguments = @('-std=c++17', '-Wall', '-Wextra', '-I', (Join-Path $root 'sdk\cpp\include'),
        (Join-Path $root 'sdk\cpp\tests\golden.cpp'), '-o', $exe)
    if ($env:OS -eq 'Windows_NT') { $arguments += '-lws2_32' }

    & $cxx.Source @arguments
    if ($LASTEXITCODE -eq 0) { & $exe (Join-Path $root 'docs\schema\wire\vectors_v2') }
    if ($LASTEXITCODE -ne 0) {
        Write-Host 'C++ SDK 골든 시험 실패' -ForegroundColor Red
        $failed = $true
    }

    Remove-Item $exe -ErrorAction SilentlyContinue
}

# --- 판정 ------------------------------------------------------------------

if ($failed) {
    Write-Host ''
    Write-Host '참조 코덱이 골든 벡터와 어긋난다. docs/index.html#manual-layout-v2 를 먼저 본다.' -ForegroundColor Red
    exit 1
}

if ($skipped.Count -gt 0) {
    Write-Host ''
    Write-Host "미실시: $($skipped -join ', '). 숫자 대조는 WireReferenceTests 가 했다." -ForegroundColor Yellow
}

exit 0
