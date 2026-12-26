using System.Collections.Immutable;
using System.Text;
using Npc.WorldSpec.Diagnostics;
using Npc.WorldSpec.Spec;

namespace Npc.WorldSpec.Locking;

/// <summary>이름 바꾸기의 결과.</summary>
/// <param name="Spec">새 <c>world.json</c> 바이트.</param>
/// <param name="Lock">새 잠금.</param>
/// <param name="Places">선언에서 바꾼 자리의 JSON Pointer.</param>
public sealed record RenameResult(byte[] Spec, WorldLock Lock, ImmutableArray<string> Places);

/// <summary>
/// 이름을 바꾼다. 선언의 그 이름을 가리키는 자리를 전부 고치고 잠금은 키만 바꾼다 — 번호가 그대로라
/// 구워 둔 플랜과 저장된 상태가 산다. 바뀐 글자 말고는 파일의 서식을 건드리지 않는다.
/// </summary>
public static class WorldRename
{
    private static readonly ImmutableDictionary<LockSection, References> s_references =
        new Dictionary<LockSection, References>
        {
            [LockSection.Regions] = new(["regions/*/id", "regions/*/adjacent/*", "economy/fidelity/focusZones/*"], []),
            [LockSection.Places] = new(
            [
                "regions/*/places/*/id", "professions/*/home", "professions/*/workplace",
                "economy/accounts/*/places/*", "economy/sources/*/places/*",
            ], []),
            [LockSection.Items] = new(
                [
                    "items/*/id", "regions/*/places/*/resources/*", "actions/*/item", "professions/*/fallback/*/args/*",
                    "economy/currency", "economy/sources/*/item", "economy/markets/*/goods/*/item",
                    "economy/traders/*/sells/*", "economy/substitutes/*/*", "economy/routes/*/item",
                ],
                ["recipes/*/inputs", "recipes/*/outputs", "professions/*/inventory", "economy/accounts/*/stock"]),
            [LockSection.Professions] = new(
            [
                "professions/*/id", "professions/*/fallback/*/args/*", "economy/traders/*/profession",
                "economy/transfers/*/fromProfession", "economy/transfers/*/toProfession",
            ], []),
            [LockSection.States] = new(
            [
                "states/*/id", "items/*/grants/*", "regions/*/places/*/grants/*", "actions/*/requires/*",
                "actions/*/requiresAny/*", "actions/*/forbids/*", "actions/*/grants/*", "actions/*/clears/*",
            ], []),
            [LockSection.Actions] = new(
                ["actions/*/id", "professions/*/allowedActions/*", "professions/*/fallback/*", "professions/*/fallback/*/action"], []),
        }.ToImmutableDictionary();

    /// <summary>바꾼다. 선언이 구조부터 틀렸거나 이름이 없으면 던진다.</summary>
    public static RenameResult Apply(byte[] spec, WorldLock worldLock, LockSection section, string from, string to)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(worldLock);

        var bag = new DiagnosticBag();
        SpecNode? root = SpecNode.Parse(spec, bag);
        WorldSpecReader.Parse(spec, bag);
        bag.ThrowIfErrors();

        WorldLock renamed = worldLock.Rename(section, from, to);
        var edits = new List<(int Start, int Length, string Text, string Pointer)>();
        Collect(root!, [], s_references[section], from, to, edits);

        using var output = new MemoryStream(spec.Length + 64);
        int preamble = SpecNode.PreambleLength(spec);
        int at = 0;

        foreach ((int start, int length, string text, _) in edits.OrderBy(e => e.Start))
        {
            output.Write(spec.AsSpan(at, preamble + start - at));
            output.Write(Encoding.UTF8.GetBytes($"\"{text}\""));
            at = preamble + start + length;
        }

        output.Write(spec.AsSpan(at));
        byte[] result = output.ToArray();

        // 새 이름의 모양은 구조 검사가 안다. 여기서 따로 판정하지 않는다.
        WorldSpecReader.Parse(result, bag);
        bag.ThrowIfErrors();

        return new RenameResult(result, renamed, [.. edits.OrderBy(e => e.Start).Select(e => e.Pointer)]);
    }

    private static void Collect(
        SpecNode node, ImmutableArray<string> path, References references, string from, string to,
        List<(int, int, string, string)> edits)
    {
        if (node.Type == System.Text.Json.JsonTokenType.String && references.Values.Any(p => Matches(p, path)))
        {
            // 상대를 가리키는 인자는 `nearest:<직업>` 꼴이다.
            string? replaced = string.Equals(node.Text, from, StringComparison.Ordinal) ? to
                : string.Equals(node.Text, "nearest:" + from, StringComparison.Ordinal) ? "nearest:" + to
                : null;

            if (replaced is not null)
            {
                edits.Add((node.Start, node.Length, replaced, node.Pointer));
            }
        }

        bool keyed = references.Keys.Any(p => Matches(p, path));

        for (int i = 0; i < node.Members.Count; i++)
        {
            (string name, SpecNode value) = node.Members[i];

            if (keyed && string.Equals(name, from, StringComparison.Ordinal))
            {
                edits.Add((node.MemberNames[i].Start, node.MemberNames[i].Length, to, value.Pointer));
            }

            Collect(value, path.Add(name), references, from, to, edits);
        }

        foreach (SpecNode item in node.Items)
        {
            Collect(item, path.Add("*"), references, from, to, edits);
        }
    }

    private static bool Matches(string pattern, ImmutableArray<string> path)
    {
        string[] parts = pattern.Split('/');

        if (parts.Length != path.Length)
        {
            return false;
        }

        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i] != "*" && !string.Equals(parts[i], path[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private sealed record References(ImmutableArray<string> Values, ImmutableArray<string> Keys);
}
