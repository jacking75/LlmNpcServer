#:project ../src/Npc.MasterData/Npc.MasterData.csproj

// masterdata/npc_instances.json 생성기.
//
// .NET 10 파일 기반 앱이다. 추가 도구 설치 없이 그대로 돈다:
//     dotnet run tools/gen_npcs.cs
//     dotnet run tools/gen_npcs.cs --seed 20260725 --out C:\tmp\npcs.json
//
// 만드는 일은 src/Npc.MasterData/Authoring/NpcInstanceGenerator.cs 가 한다. 여기는 인자와 출력만 둔다 —
// npc world build 가 SDK 없이 같은 결과를 내야 해서 로직이 라이브러리에 있다.
// npc_instances.json 은 산출물이다. 손으로 편집하지 않는다.

using System.Globalization;
using Npc.MasterData.Authoring;

int seed = NpcInstanceGenerator.DefaultSeed;
int population = NpcInstanceGenerator.DefaultPopulation;
string? outArg = null;
string? masterDataArg = null;

for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--":
            break;
        case "--seed" when i + 1 < args.Length:
            seed = int.Parse(args[++i], CultureInfo.InvariantCulture);
            break;
        case "--out" when i + 1 < args.Length:
            outArg = args[++i];
            break;
        case "--masterdata" when i + 1 < args.Length:
            masterDataArg = args[++i];
            break;
        // 부하 매트릭스의 10,000(스트레스) 축을 재려면 그만큼의 인스턴스가 있어야 한다
        // (docs/14 §6 · T4-16 에서 --npcs 10000 이 조용히 5,000 으로 줄던 문제).
        // 기본값을 바꾸지 않고 --out 으로 별도 파일에 뽑는 용도다.
        //
        // 상한은 pois.json 의 총 정원 9,238 이고 일터별로는 훨씬 적다 — 10,000 은
        // 'smithy' 배정에서 멈춘다. 월드가 5,000 인구로 설계돼 있다는 뜻이므로
        // 그 위를 재려면 pois.json 부터 늘려야 한다 (SSOT 변경 · AGENTS.md §2.4).
        case "--population" when i + 1 < args.Length:
            population = int.Parse(args[++i], CultureInfo.InvariantCulture);
            break;
        default:
            throw new ArgumentException($"모르는 인자다: {args[i]}");
    }
}

string masterData = masterDataArg is null ? Path.Combine(FindRepoRoot(), "masterdata") : Path.GetFullPath(masterDataArg);
string outPath = outArg ?? Path.Combine(masterData, "npc_instances.json");

GeneratedRoster roster = NpcInstanceGenerator.Generate(masterData, population, seed);
roster.ThrowIfOverCapacity();
File.WriteAllBytes(outPath, roster.Bytes);

Console.WriteLine($"{outPath}: NPC {roster.Population}마리, seed {seed}, {roster.Bytes.Length} bytes");

// 기본 위치에 썼을 때만 잠금을 갱신한다 (F-04) — --out 으로 딴 데 쓴 것은 masterdata 의 파생물이 아니다.
if (outArg is null)
{
    DerivedArtifacts.Record(masterData, "npc_instances.json");
    Console.WriteLine($"{DerivedArtifacts.FileName}: npc_instances.json 기록");
}

foreach ((string id, int count, int capacity) in roster.Zones)
{
    Console.WriteLine($"  {id,-20} {count,5} / {capacity}");
}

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

    throw new InvalidOperationException("NpcServer.sln 을 찾지 못했다. 저장소 루트에서 실행한다.");
}
