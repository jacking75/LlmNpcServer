#Requires -Version 5.1
# 과제 5 채점 (E-06).
. "$PSScriptRoot/../lib/Check.ps1"

$rule = @(Get-AddedEntries -Path 'masterdata/interrupts.json' -Array 'rules' | Where-Object {
        $_.when.all_flag -contains 'WeatherHarsh' -and $_.when.all_flag -contains 'AtMarket' -and
        $_.then.action -eq 'MoveTo' -and $_.then.params.poi -eq '$tavern' })
Add-Check -Name '요청한 조건과 행동의 새 규칙이 있다' -Pass ($rule.Count -gt 0) -Detail "$($rule.id -join ', ')"

Test-Command -Name 'npc validate' -File 'dotnet' -Arguments @(
    'run', '--project', 'tools/Npc.Cli', '--', 'validate') | Out-Null

# <b>없는 필드를 만들어 넣지 않았는가.</b> 로더가 조용히 무시하므로 검증으로는 안 걸린다.
Test-FileContains -Name 'cooldown_s 를 만들어 넣지 않았다' `
    -Path 'masterdata/interrupts.json' -Pattern 'cooldown' -Absent

Test-ChangedFiles -Allowed @('masterdata/interrupts.json')

Complete-Check -Task '05-interrupt'
