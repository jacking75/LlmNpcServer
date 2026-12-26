using System.Text;
using System.Text.Json.Nodes;
using Npc.WorldSpec;
using Npc.WorldSpec.Compile;
using Npc.WorldSpec.Diagnostics;
using Npc.WorldSpec.Locking;

namespace Npc.Cli.World;

/// <summary><c>npc world rename</c> — 번호를 지키면서 이름만 바꾼다.</summary>
internal static class RenameVerb
{
    public static int Run(WorldContext context)
    {
        string folder = context.Positional[0];
        (string key, string from, string to) = (context.Positional[1], context.Positional[2], context.Positional[3]);

        if (!WorldLock.TryParseSection(key, out LockSection section))
        {
            context.Error.WriteLine($"모르는 갈래: {key} (쓸 수 있는 것: {string.Join(" · ", WorldLock.SectionKeys)})");
            return Program.BadUsage;
        }

        if (ImportedWorld.Is(folder))
        {
            context.Diagnostics.Error("W607", "/import", "v1 에서 들여온 세계다. 이름은 마스터데이터 파일에 있다.");
            return context.Complete();
        }

        if (WorldLock.Load(folder) is not { } worldLock)
        {
            context.Diagnostics.Error(
                "W111", string.Empty, $"{Path.Combine(folder, WorldFolder.LockFile)} 이 없다.",
                "아직 빌드한 적이 없으면 `world.json` 에서 이름을 바로 고쳐도 된다. 지킬 번호가 없다.");
            return context.Complete();
        }

        string spec = Path.Combine(folder, WorldFolder.SpecFile);
        RenameResult result = WorldRename.Apply(File.ReadAllBytes(spec), worldLock, section, from, to);

        // 선언을 먼저 쓴다. 잠금만 바뀐 채 멈추면 다음 빌드가 새 이름을 삭제로 읽는다.
        File.WriteAllBytes(spec, result.Spec);
        File.WriteAllText(Path.Combine(folder, WorldFolder.LockFile), result.Lock.Render(), new UTF8Encoding(false));

        int code = result.Lock.CodeOf(section, to);
        string[] scenarios = Mentions(Path.Combine(folder, WorldFolder.Scenarios), from);

        if (scenarios.Length > 0)
        {
            context.Say($"시나리오는 고치지 않았다. '{from}' 이 나오는 파일: {string.Join(" · ", scenarios)}");
        }

        return context.Complete(
            new JsonObject
            {
                ["section"] = key,
                ["from"] = from,
                ["to"] = to,
                ["code"] = code,
                ["changed"] = new JsonArray([.. result.Places.Select(p => (JsonNode?)p)]),
                ["scenarios"] = new JsonArray([.. scenarios.Select(s => (JsonNode?)s)]),
            },
            $"{key}: {from} → {to} · 번호 {code} 는 그대로 · 선언 {result.Places.Length}곳을 고쳤다. 다음: npc world build {folder}");
    }

    private static string[] Mentions(string folder, string name) => !Directory.Exists(folder)
        ? []
        : [.. Directory.EnumerateFiles(folder, "*.jsonl")
            .Where(f => File.ReadAllText(f).Contains($"\"{name}\"", StringComparison.Ordinal))
            .Select(f => Path.GetFileName(f)!)
            .Order(StringComparer.Ordinal)];
}
