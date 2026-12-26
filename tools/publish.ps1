# .NET 10 SDK와 Python 3.9+가 필요하다. Python은 zip의 Unix 경로와 실행 권한을 기록한다.
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('win-x64', 'linux-x64', 'osx-arm64')]
    [string]$Rid
)

$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$distRoot = Join-Path $repoRoot 'dist'
$versionProperties = ([xml](Get-Content (Join-Path $repoRoot 'src/Directory.Build.props') -Raw)).Project.PropertyGroup
$version = $versionProperties.VersionPrefix | Where-Object { $_ } | Select-Object -Last 1
if (-not $version) { throw 'src/Directory.Build.props에 VersionPrefix가 없다.' }
$suffix = $versionProperties.VersionSuffix | Where-Object { $_ } | Select-Object -Last 1
if ($suffix) { $version = "$version-$suffix" }
if (-not (Test-Path -LiteralPath (Join-Path $repoRoot 'LICENSE') -PathType Leaf)) {
    throw 'LICENSE가 없다. 배포 zip의 사용 조건을 먼저 확정해야 한다.'
}

New-Item -ItemType Directory -Path $distRoot -Force | Out-Null
$stage = Join-Path $distRoot ('.staging-' + [guid]::NewGuid().ToString('N'))
$stageFull = [IO.Path]::GetFullPath($stage)
$distFull = [IO.Path]::GetFullPath($distRoot)
if (-not $stageFull.StartsWith($distFull + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw "배포 임시 폴더가 dist 밖이다: $stageFull"
}
$package = Join-Path $stage 'npc-server'
New-Item -ItemType Directory -Path $package -Force | Out-Null

try {
    $apps = @(
        @{ Project = 'src/Npc.Host'; Folder = 'host'; Source = 'Npc.Host'; Target = 'npc-server' },
        @{ Project = 'tools/Npc.Cli'; Folder = 'cli'; Source = 'npc'; Target = 'npc' },
        @{ Project = 'tools/Npc.Studio'; Folder = 'studio'; Source = 'Npc.Studio'; Target = 'npc-studio' },
        @{ Project = 'tools/Npc.Conformance'; Folder = 'conformance'; Source = 'Npc.Conformance'; Target = 'npc-conformance' },
        @{ Project = 'testbed/Npc.TestGameServer'; Folder = 'test-game-server'; Source = 'Npc.TestGameServer'; Target = 'npc-test-gs' }
    )
    $extension = if ($Rid.StartsWith('win-')) { '.exe' } else { '' }
    foreach ($app in $apps) {
        $output = Join-Path $package (Join-Path 'bin' $app.Folder)
        # -m:1 — .NET SDK 11.0.100 은 병렬로 지으면 앞 프로젝트의 산출물을 놓칠 때가 있다 (CS0006 · MSB3030).
        dotnet publish (Join-Path $repoRoot $app.Project) -c Release -r $Rid --self-contained true -m:1 `
            -p:PublishSingleFile=true -p:PublishTrimmed=false -o $output
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish 실패: $($app.Project) $Rid" }
        $sourceExe = Join-Path $output ($app.Source + $extension)
        if (-not (Test-Path -LiteralPath $sourceExe)) { throw "실행 파일이 없다: $sourceExe" }
        $targetExe = Join-Path $output ($app.Target + $extension)
        if ($sourceExe -ne $targetExe) { Move-Item -LiteralPath $sourceExe -Destination $targetExe }
    }

    Copy-Item -LiteralPath (Join-Path $repoRoot 'masterdata') -Destination $package -Recurse
    Copy-Item -LiteralPath (Join-Path $repoRoot 'config/appsettings.Llm.json') -Destination $package
    Copy-Item -LiteralPath (Join-Path $repoRoot 'LICENSE') -Destination $package
    if (Test-Path -LiteralPath (Join-Path $repoRoot 'scenarios')) {
        Copy-Item -LiteralPath (Join-Path $repoRoot 'scenarios') -Destination $package -Recurse
    }
    $planTarget = Join-Path $package 'planstore'
    New-Item -ItemType Directory -Path $planTarget -Force | Out-Null
    foreach ($name in @('pinned', 'manifest.json')) {
        $source = Join-Path (Join-Path $repoRoot 'planstore') $name
        if (Test-Path -LiteralPath $source) { Copy-Item -LiteralPath $source -Destination $planTarget -Recurse }
    }
    $demoMarker = Join-Path $repoRoot 'planstore/demo-pack.txt'
    if (Test-Path -LiteralPath $demoMarker -PathType Leaf) {
        $demoPrefix = (Get-Content -LiteralPath $demoMarker -Raw).Trim()
        if ($demoPrefix -cnotmatch '^[0-9a-f]{8}$') { throw 'demo-pack.txt의 프리픽스가 잘못됐다.' }
        $demoSource = Join-Path (Join-Path $repoRoot 'planstore') $demoPrefix
        if (-not (Test-Path -LiteralPath (Join-Path $demoSource 'plans') -PathType Container)) {
            throw "데모 플랜 폴더가 없다: $demoSource"
        }
        $demoTarget = Join-Path $planTarget $demoPrefix
        New-Item -ItemType Directory -Path $demoTarget -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $demoSource 'plans') -Destination $demoTarget -Recurse
        $demoManifest = Join-Path $demoSource 'manifest.json'
        if (Test-Path -LiteralPath $demoManifest -PathType Leaf) {
            Copy-Item -LiteralPath $demoManifest -Destination $demoTarget
        }
        Copy-Item -LiteralPath $demoMarker -Destination $planTarget
    }
    $sampleTarget = Join-Path $package 'samples'
    New-Item -ItemType Directory -Path $sampleTarget -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $repoRoot 'samples/worlds') -Destination $sampleTarget -Recurse
    foreach ($name in @('python_gs', 'sidecar_python')) {
        Copy-Item -LiteralPath (Join-Path $repoRoot "samples/$name") -Destination $sampleTarget -Recurse
    }
    # 게임에 붙이는 SDK 와 그것으로 빌드되는 샘플 게임. SDK 와 그 의존은 sdk/ 에서만 가져온다.
    # nuget.org 는 .NET 10 보다 새 SDK 가 .NET 10 참조 팩을 받을 때만 쓰인다. .NET 10 SDK 면 인터넷이 필요 없다.
    & (Join-Path $PSScriptRoot 'pack-sdk.ps1') -Output (Join-Path $package 'sdk')
    # 언어별 SDK 는 소스로 넣는다. 예제가 저장소와 같은 상대 경로(sdk/python)로 찾는다.
    foreach ($name in @('python', 'cpp')) {
        Copy-Item -LiteralPath (Join-Path $repoRoot "sdk/$name") -Destination (Join-Path $package 'sdk') -Recurse
    }
    foreach ($game in @('embedded_game', 'sidecar_csharp')) {
    $gameSource = Join-Path $repoRoot "samples/$game"
    $gameTarget = Join-Path $sampleTarget $game
    New-Item -ItemType Directory -Path $gameTarget -Force | Out-Null
    Get-ChildItem -LiteralPath $gameSource | Where-Object { $_.Name -notin 'bin', 'obj' } |
        Copy-Item -Destination $gameTarget -Recurse
    Set-Content -LiteralPath (Join-Path $gameTarget 'NuGet.config') -Encoding ascii -Value @'
<configuration>
  <packageSources>
    <clear />
    <add key="npc-sdk" value="../../sdk" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="npc-sdk">
      <package pattern="Npc.*" />
      <package pattern="MemoryPack*" />
      <package pattern="Microsoft.Extensions.*" />
    </packageSource>
    <packageSource key="nuget.org">
      <package pattern="*" />
    </packageSource>
  </packageSourceMapping>
</configuration>
'@
    Set-Content -LiteralPath (Join-Path $gameTarget 'Directory.Packages.props') -Encoding ascii -Value @"
<Project>
  <PropertyGroup>
    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
  </PropertyGroup>
  <ItemGroup>
    <PackageVersion Include="Npc.Sdk" Version="$version" />
    <PackageVersion Include="Npc.Sdk.Sidecar" Version="$version" />
  </ItemGroup>
</Project>
"@
    }
    Copy-Item -LiteralPath (Join-Path $repoRoot 'QUICKSTART.md') -Destination $package
    # 문서끼리 서로 가리키므로 골라 담지 않는다. 용량이 큰 인포그래픽만 뺀다 (다른 문서가 가리키지 않는다).
    $docsTarget = Join-Path $package 'docs'
    New-Item -ItemType Directory -Path $docsTarget -Force | Out-Null
    Get-ChildItem -LiteralPath (Join-Path $repoRoot 'docs') | Where-Object { $_.Name -ne 'infographics' } |
        Copy-Item -Destination $docsTarget -Recurse

    # 실행 흔적은 배포물에 넣지 않는다.
    Get-ChildItem -LiteralPath $package -Recurse -Force -Directory -Filter '__pycache__' |
        Remove-Item -Recurse -Force

    # 만든 것을 zip 을 푼 자리에서 띄워 본다. 화면의 스타일과 스크립트가 빈 채로 나간 적이 있다 - 빌드는 성공했다.
    if ($Rid -eq 'win-x64') {
        $port = 25957
        $studio = Start-Process -FilePath (Join-Path $package 'bin/studio/npc-studio.exe') -WorkingDirectory $package `
            -ArgumentList '--port', $port, '--read-only' -WindowStyle Hidden -PassThru
        try {
            foreach ($asset in @('app.css', '_framework/blazor.web.js')) {
                $size = 0
                for ($try = 0; $try -lt 60 -and -not $studio.HasExited; $try++) {
                    try {
                        $size = (Invoke-WebRequest -UseBasicParsing -TimeoutSec 5 "http://127.0.0.1:$port/$asset").RawContentLength
                        break
                    }
                    catch { Start-Sleep -Milliseconds 500 }
                }
                if ($size -le 0) { throw "배포한 Studio 가 $asset 을 주지 않는다." }
            }
        }
        finally {
            if (-not $studio.HasExited) { $studio.Kill(); $studio.WaitForExit() }
        }
    }

    $zip = Join-Path $distRoot "npc-server-$version-$Rid.zip"
    if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip }
    if (-not (Get-Command python -ErrorAction SilentlyContinue)) {
        throw '휴대 가능한 zip 생성에 Python 3가 필요하다.'
    }
    python (Join-Path $repoRoot 'tools/package_zip.py') $package $zip
    if ($LASTEXITCODE -ne 0) { throw 'zip 생성에 실패했다.' }
}
finally {
    if (Test-Path -LiteralPath $stageFull) {
        Remove-Item -LiteralPath $stageFull -Recurse -Force
    }
}
