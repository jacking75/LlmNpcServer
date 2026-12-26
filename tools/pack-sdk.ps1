# Npc.Sdk 와 그것이 끌고 오는 패키지를 폴더 하나(로컬 NuGet 피드)로 묶는다. 공개 피드에는 올리지 않는다.
#
#   ./tools/pack-sdk.ps1 -Output dist/sdk-feed
#
# 게임 쪽에서는 이 폴더를 NuGet.config 의 source 로 주고 <PackageReference Include="Npc.Sdk" Version="*" /> 를 적는다.
# 같은 버전으로 다시 묶으면 NuGet 전역 캐시의 옛것이 쓰인다. 시험할 때는 NUGET_PACKAGES 를 빈 폴더로 준다.
param(
    [string]$Output = 'dist/sdk-feed'
)

$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$feed = if ([IO.Path]::IsPathRooted($Output)) { $Output } else { Join-Path $repoRoot $Output }

New-Item -ItemType Directory -Path $feed -Force | Out-Null
Get-ChildItem -LiteralPath $feed -Filter '*.nupkg' | Remove-Item -Force

# 묶을 프로젝트는 참조를 따라가 정한다. 목록을 손으로 적으면 참조가 늘 때 빠진다.
$queue = [Collections.Generic.Queue[string]]::new()
$projects = [Collections.Generic.List[string]]::new()
$queue.Enqueue((Join-Path $repoRoot 'src/Npc.Sdk/Npc.Sdk.csproj'))
$queue.Enqueue((Join-Path $repoRoot 'src/Npc.Sdk.Sidecar/Npc.Sdk.Sidecar.csproj'))

while ($queue.Count -gt 0) {
    $project = [IO.Path]::GetFullPath($queue.Dequeue())
    if ($projects.Contains($project)) { continue }
    $projects.Add($project)
    foreach ($node in ([xml](Get-Content -LiteralPath $project -Raw)).SelectNodes('//ProjectReference')) {
        $queue.Enqueue((Join-Path (Split-Path -Parent $project) $node.Include))
    }
}

foreach ($project in $projects) {
    dotnet pack $project -c Release -o $feed --nologo -v q -m:4
    if ($LASTEXITCODE -ne 0) { throw "dotnet pack 실패: $project" }
}

# 바깥 패키지도 같이 넣는다. 인터넷 없이 이 폴더만으로 복원된다.
foreach ($project in $projects) {
    $assetsPath = Join-Path (Split-Path -Parent $project) 'obj/project.assets.json'
    $assets = Get-Content -LiteralPath $assetsPath -Raw | ConvertFrom-Json
    $folders = @($assets.packageFolders.PSObject.Properties.Name)

    # 빌드에만 쓰는 분석기(PrivateAssets=all)는 받는 쪽에 필요 없다.
    $buildOnly = @($assets.project.frameworks.PSObject.Properties.Value.dependencies.PSObject.Properties |
        Where-Object { $_.Value.suppressParent -eq 'All' } | ForEach-Object Name)
    foreach ($library in $assets.libraries.PSObject.Properties) {
        if ($library.Value.type -ne 'package' -or $buildOnly -contains $library.Name.Split('/')[0]) { continue }
        $file = $library.Name.Replace('/', '.').ToLowerInvariant() + '.nupkg'
        $source = $folders | ForEach-Object { Join-Path (Join-Path $_ $library.Value.path) $file } |
            Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
        if (-not $source) { throw "패키지 원본을 찾지 못했다: $($library.Name)" }
        Copy-Item -LiteralPath $source -Destination $feed -Force
    }
}

Get-ChildItem -LiteralPath $feed -Filter '*.nupkg' | Sort-Object Name | ForEach-Object { Write-Output $_.Name }
