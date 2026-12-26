using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npc.MasterData.Authoring;
using Npc.WorldSpec.Compile;
using Npc.WorldSpec.Diagnostics;

namespace Npc.Cli.World;

/// <summary><c>npc world diff</c> — 지금 빌드하면 앞선 생성물에서 무엇이 달라지는가. 폴더를 바꾸지 않는다.</summary>
internal static class DiffVerb
{
    /// <summary>사람에게 보일 때 늘어놓는 이름의 수. 나머지는 수만 말한다. <c>--json</c> 에는 전부 있다.</summary>
    private const int Shown = 5;

    public static int Run(WorldContext context)
    {
        string directory = context.Positional[0];

        if (WorldCompiler.Compile(directory, context.Diagnostics) is not { } world)
        {
            return context.Complete(ok: false);
        }

        WorldDiff diff = WorldDiff.Of(directory, world);

        JsonObject payload = JsonSerializer.SerializeToNode(diff, WorldEnvelope.Json)!.AsObject();
        payload["plans"] = diff.Plans.ToString().ToLowerInvariant();

        return context.Complete(new JsonObject { ["diff"] = payload }, Describe(diff));
    }

    private static string Describe(WorldDiff diff)
    {
        if (diff.FromContentHash is null)
        {
            return $"아직 만든 적이 없다. 빌드하면 파일 {diff.ChangedFiles.Length}개, NPC {diff.ToNpcs} 이 생긴다.";
        }

        if (diff.ChangedFiles.IsEmpty)
        {
            return $"달라지는 것이 없다 — 콘텐츠 해시 {diff.ToContentHash[..12]}";
        }

        var text = new StringBuilder();
        text.Append($"콘텐츠 해시  {diff.FromContentHash[..12]} → {diff.ToContentHash[..12]}\n");
        text.Append($"바뀌는 파일  {string.Join(" · ", diff.ChangedFiles)}\n");

        foreach (NameChange change in diff.Names)
        {
            text.Append($"{change.Kind}  ");
            text.AppendJoin("  ", new[] { Listed("+", change.Added), Listed("-", change.Removed) }.Where(s => s.Length > 0)).Append('\n');
        }

        if (diff.FromNpcs != diff.ToNpcs)
        {
            text.Append($"NPC          {diff.FromNpcs} → {diff.ToNpcs}\n");
        }

        if (!diff.Renumbered.IsEmpty)
        {
            NpcRenumbering first = diff.Renumbered[0];
            text.Append($"NPC 번호     {diff.Renumbered.Length}명이 바뀐다 (예: {first.Name} {first.From} → {first.To}). 게임이 번호를 저장해 두었으면 이름으로 옮긴다\n");
        }

        text.Append(diff.StructuralChanged
            ? "게임서버     구조 해시가 바뀐다. 번호 번들을 다시 받아 함께 띄운다\n"
            : "게임서버     그대로 붙는다\n");
        text.Append(diff.Plans switch
        {
            InvalidationScope.None => "구운 플랜    그대로 쓴다",
            InvalidationScope.Partial => "구운 플랜    바뀐 것만 다시 굽는다",
            _ => $"구운 플랜    전부 무효다. 다시 구우면 {diff.PlanBuckets}건이다. 굽지 않으면 `fallback` 대로 돈다",
        });

        return text.ToString();
    }

    private static string Listed(string sign, IReadOnlyCollection<string> names) => names.Count == 0
        ? string.Empty
        : string.Join(' ', names.Take(Shown).Select(n => sign + n)) + (names.Count > Shown ? $" 외 {names.Count - Shown}" : string.Empty);
}
