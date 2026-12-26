#:project ../src/Npc.MasterData/Npc.MasterData.csproj

// masterdata/poi_distances.bin 생성기.
//
// .NET 10 파일 기반 앱이다. 추가 도구 설치 없이 그대로 돈다:
//     dotnet run tools/gen_poi_distances.cs
//
// 만드는 일은 src/Npc.MasterData/Authoring/PoiDistanceGenerator.cs 가 한다. 여기는 인자와 출력만 둔다 —
// npc world build 가 SDK 없이 같은 결과를 내야 해서 로직이 라이브러리에 있다.

using System.Globalization;
using Npc.MasterData.Authoring;

string? masterDataArg = null;
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--masterdata" && i + 1 < args.Length) masterDataArg = args[++i];
    else throw new ArgumentException($"모르는 인자다: {args[i]}");
}

string masterData = masterDataArg is null ? Path.Combine(FindRepoRoot(), "masterdata") : Path.GetFullPath(masterDataArg);

PoiDistances distances = PoiDistanceGenerator.Generate(masterData);
File.WriteAllBytes(Path.Combine(masterData, "poi_distances.bin"), distances.Bytes);

long size = distances.Bytes.Length;
Console.WriteLine(string.Create(
    CultureInfo.InvariantCulture,
    $"poi_distances.bin: POI {distances.Size}개 · {size:N0} bytes ({size / 1024.0:F1} KB) · 최대 거리 {distances.MaxDistance:F1}m"));

// 어떤 입력으로 만들었는지 남긴다 (F-04). 남기지 않으면 입력이 바뀌었는데 다시 만들지 않은
// 상태를 아무도 모른다 — 검증도 통과하고 기동도 되지만 NPC 가 낡은 거리표로 걸어간다.
DerivedArtifacts.Record(masterData, "poi_distances.bin");
Console.WriteLine($"{DerivedArtifacts.FileName}: poi_distances.bin 기록");

static string FindRepoRoot()
{
    var dir = new DirectoryInfo(Directory.GetCurrentDirectory());

    while (dir is not null)
    {
        if (File.Exists(Path.Combine(dir.FullName, "NpcServer.sln")))
        {
            return dir.FullName;
        }

        dir = dir.Parent;
    }

    throw new InvalidOperationException("NpcServer.sln 을 찾지 못했다. 저장소 루트에서 실행해라.");
}
