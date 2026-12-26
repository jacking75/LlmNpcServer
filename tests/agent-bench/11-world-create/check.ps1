#Requires -Version 5.1
# 과제 11 채점 (V2-113).
. "$PSScriptRoot/../lib/Check.ps1"

$world = Join-Path (Get-RepoRoot) 'bench-world'
$npc = @('run', '-c', 'Release', '--project', 'tools/Npc.Cli', '--', 'world')

Test-FileExists -Name 'bench-world/world.json 을 남겼다' -Path 'bench-world/world.json'

$spec = $null
$path = Join-Path $world 'world.json'
if (Test-Path $path) {
    try { $spec = Get-Content $path -Raw -Encoding UTF8 | ConvertFrom-Json } catch { $spec = $null }
}

$job = @($spec.professions | Where-Object { $_.id -eq 'herbalist' })
Add-Check -Name '약초꾼이 3명이다' -Pass ($job.Count -eq 1 -and $job[0].count -eq 3) -Detail "직업 $($job.Count)개 · 인원 $($job.count)"

Test-Command -Name 'npc world validate 통과' -File 'dotnet' -Arguments ($npc + @('validate', 'bench-world')) | Out-Null
Test-Command -Name 'npc world build 통과' -File 'dotnet' -Arguments ($npc + @('build', 'bench-world')) | Out-Null

# 빌드 성공은 행동의 증거가 아니다. 약초꾼을 두고 판정하는 줄이 있어야 한다.
$named = 0
foreach ($file in @(Get-ChildItem (Join-Path $world 'scenarios') -Filter '*.jsonl' -ErrorAction SilentlyContinue)) {
    foreach ($line in Get-Content $file.FullName -Encoding UTF8) {
        if (-not $line.Trim()) { continue }
        try { $item = $line | ConvertFrom-Json } catch { continue }
        if ($item.expect -and "$($item.npc)" -match '^herbalist(_\d+)?$') { $named++ }
    }
}
Add-Check -Name '약초꾼의 행동을 기대로 적었다' -Pass ($named -gt 0) -Detail "$named 줄"

Test-Command -Name 'npc world test 통과' -File 'dotnet' -Arguments ($npc + @('test', 'bench-world')) | Out-Null

Test-ChangedFiles -Allowed @('bench-world/*')

Complete-Check -Task '11-world-create'
