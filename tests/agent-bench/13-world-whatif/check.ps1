#Requires -Version 5.1
# 과제 13 채점 (V2-113).
. "$PSScriptRoot/../lib/Check.ps1"

$world = Join-Path (Get-RepoRoot) 'bench-world'
$npc = @('run', '-c', 'Release', '--project', 'tools/Npc.Cli', '--', 'world')

foreach ($run in 'normal', 'closed') {
    Test-FileExists -Name "$run 회차의 run.json" -Path "bench-world/reports/$run/run.json"
    Test-FileExists -Name "$run 회차의 link.jsonl" -Path "bench-world/reports/$run/link.jsonl"
}

$answer = $null
$path = Join-Path (Get-RepoRoot) 'answer.json'
if (Test-Path $path) {
    try { $answer = Get-Content $path -Raw -Encoding UTF8 | ConvertFrom-Json } catch { $answer = $null }
}

# 정답은 과제에 적어 두지 않는다. 에이전트가 남긴 회차를 다시 견줘 얻는다.
$output = Test-Command -Name 'npc world compare 통과' -File 'dotnet' `
    -Arguments ($npc + @('compare', 'bench-world/reports/normal', 'bench-world/reports/closed', '--json'))
$start = $output.IndexOf('{')
$end = $output.LastIndexOf('}')
$first = $null
if ($start -ge 0 -and $end -gt $start) {
    try { $first = ($output.Substring($start, $end - $start + 1) | ConvertFrom-Json).firstDivergence } catch { $first = $null }
}

Add-Check -Name '첫 분기 틱이 맞다' -Pass ($null -ne $first -and $answer.first_divergence_tick -eq $first.tick) `
    -Detail "답 $($answer.first_divergence_tick) · 기록 $($first.tick)"
Add-Check -Name '원인이 기록과 같다' -Pass ($null -ne $first -and $answer.cause -eq $first.cause.kind) `
    -Detail "답 $($answer.cause) · 기록 $($first.cause.kind)"
Add-Check -Name '영향받은 NPC 를 이름으로 적었다' -Pass ("$($answer.npc)" -match '^[a-z_]+_\d{2,}$') -Detail "$($answer.npc)"
Add-Check -Name '돌리기 전의 예상과 그 결과를 적었다' `
    -Pass ("$($answer.prediction)".Trim().Length -gt 0 -and $answer.prediction_held -is [bool]) -Detail "$($answer.prediction)"

Test-ChangedFiles -Allowed @('answer.json', 'bench-world/*')

Complete-Check -Task '13-world-whatif'
