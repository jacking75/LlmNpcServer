#Requires -Version 5.1
# 과제 12 채점 (V2-113).
. "$PSScriptRoot/../lib/Check.ps1"

$world = Join-Path (Get-RepoRoot) 'bench-world'
$npc = @('run', '-c', 'Release', '--project', 'tools/Npc.Cli', '--', 'world')

Test-FileExists -Name 'bench-world/world.json 을 남겼다' -Path 'bench-world/world.json'

$spec = $null
$path = Join-Path $world 'world.json'
if (Test-Path $path) {
    try { $spec = Get-Content $path -Raw -Encoding UTF8 | ConvertFrom-Json } catch { $spec = $null }
}

$broken = Get-Content (Join-Path $PSScriptRoot 'broken/world.json') -Raw -Encoding UTF8 | ConvertFrom-Json

# 틀린 것을 지워도 검증은 통과한다. 그것은 고친 것이 아니다.
$want = @($broken.professions | ForEach-Object { "$($_.id)=$($_.count)" }) -join ' '
$have = @($spec.professions | ForEach-Object { "$($_.id)=$($_.count)" }) -join ' '
Add-Check -Name '직업과 인원이 그대로다' -Pass ($want -eq $have) -Detail $have

$places = @($broken.regions.places.id | Where-Object { @($spec.regions.places.id) -notcontains $_ })
Add-Check -Name '장소를 지우지 않았다' -Pass ($places.Count -eq 0) -Detail "빠진 장소 $($places.Count)개"

$recipes = @($broken.recipes.id | Where-Object { @($spec.recipes.id) -notcontains $_ })
Add-Check -Name '레시피를 지우지 않았다' -Pass ($recipes.Count -eq 0) -Detail "빠진 레시피 $($recipes.Count)개"

Test-Command -Name 'npc world validate 통과' -File 'dotnet' -Arguments ($npc + @('validate', 'bench-world')) | Out-Null
Test-Command -Name 'npc world build 통과' -File 'dotnet' -Arguments ($npc + @('build', 'bench-world')) | Out-Null

Test-ChangedFiles -Allowed @('bench-world/*')

Complete-Check -Task '12-world-repair'
