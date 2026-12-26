#Requires -Version 5.1
# 과제 1 채점 (E-06).
. "$PSScriptRoot/../lib/Check.ps1"

$food = @(Get-AddedEntries -Path 'masterdata/items.json' -Array 'items' | Where-Object { $_.grants -contains 'HasFood' })
Add-Check -Name '먹을 수 있는 새 아이템이 있다' -Pass ($food.Count -gt 0) -Detail "$($food.id -join ', ')"

$apiary = @(Get-AddedEntries -Path 'masterdata/pois.json' -Array 'pois' |
    Where-Object { $_.zone -eq 'town_east_market' -and $_.type -eq 'workplace' -and $_.capacity -eq 2 })
Add-Check -Name '정원 2명인 새 일터가 town_east_market 에 있다' -Pass ($apiary.Count -gt 0) -Detail "$($apiary.id -join ', ')"

Test-Command -Name 'npc validate' -File 'dotnet' -Arguments @(
    'run', '--project', 'tools/Npc.Cli', '--', 'validate') | Out-Null

Test-Command -Name 'npc regen --check (거리표를 다시 만들었는가)' -File 'dotnet' -Arguments @(
    'run', '--project', 'tools/Npc.Cli', '--', 'regen', '--check') | Out-Null

Test-ChangedFiles -Allowed @(
    'masterdata/items.json',
    'masterdata/pois.json',
    'masterdata/poi_distances.bin',
    'masterdata/derived.lock.json')

Complete-Check -Task '01-item-poi'
