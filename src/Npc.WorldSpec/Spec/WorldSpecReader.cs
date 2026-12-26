using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npc.WorldSpec.Diagnostics;

namespace Npc.WorldSpec.Spec;

/// <summary>읽은 원천 하나. 선언과, 그 선언이 어디에 적혀 있었는지를 같이 든다.</summary>
/// <param name="Document">선언.</param>
/// <param name="Sha256">파일 바이트의 SHA-256.</param>
/// <param name="Lines">JSON Pointer → 줄 번호.</param>
public sealed record WorldSource(WorldSpecDocument Document, string Sha256, IReadOnlyDictionary<string, int> Lines)
{
    /// <summary>줄 번호. 모르면 0.</summary>
    public int LineOf(string pointer) => Lines.GetValueOrDefault(pointer);
}

/// <summary>
/// <c>world.json</c> 을 읽는다. 여기서 보는 것은 구조(<c>W1xx</c>)뿐이다 —
/// 이름이 실제로 있는지, 정원이 맞는지는 컴파일러가 본다.
/// </summary>
public static class WorldSpecReader
{
    /// <summary>선언의 JSON 표기.</summary>
    public static JsonSerializerOptions Json { get; } = new(WorldEnvelope.Json)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary><c>world.schema.json</c> 의 내용.</summary>
    public static string RenderSchema() => WorldShape.RenderSchema();

    /// <summary>폴더의 <c>world.json</c> 을 읽는다. 구조가 어긋나면 null 이고 이유는 <paramref name="bag"/> 에 있다.</summary>
    public static WorldSource? Load(string worldDirectory, DiagnosticBag bag)
    {
        ArgumentException.ThrowIfNullOrEmpty(worldDirectory);
        ArgumentNullException.ThrowIfNull(bag);

        string path = Path.Combine(worldDirectory, WorldFolder.SpecFile);

        if (!File.Exists(path))
        {
            bag.Error("W100", string.Empty, $"{path} 가 없다.");
            return null;
        }

        return Parse(File.ReadAllBytes(path), bag);
    }

    /// <summary>바이트에서 읽는다.</summary>
    public static WorldSource? Parse(byte[] utf8, DiagnosticBag bag)
    {
        ArgumentNullException.ThrowIfNull(utf8);
        ArgumentNullException.ThrowIfNull(bag);

        int before = bag.Items.Count(d => d.Severity == DiagnosticSeverity.Error);

        if (SpecNode.Parse(utf8, bag) is not { } root || !SupportedVersion(root, bag))
        {
            return null;
        }

        WorldShape.Root.Check(root, bag);
        CheckSections(root, bag);
        CheckIds(root, bag);

        if (bag.Items.Count(d => d.Severity == DiagnosticSeverity.Error) > before)
        {
            return null;
        }

        var lines = new Dictionary<string, int>(StringComparer.Ordinal);
        root.CollectLines(lines);

        return new WorldSource(
            root.ToJson().Deserialize<WorldSpecDocument>(Json)!,
            Convert.ToHexStringLower(SHA256.HashData(utf8)),
            lines);
    }

    /// <summary>판이 다르면 나머지를 보지 않는다. 항목마다 오류를 쏟아 봐야 이유는 하나다.</summary>
    private static bool SupportedVersion(SpecNode root, DiagnosticBag bag)
    {
        SpecNode? version = Member(root, "schemaVersion");

        if (version is not { Type: JsonTokenType.Number }
            || !int.TryParse(version.Text, out int number)
            || number == WorldShape.SchemaVersion)
        {
            return true;
        }

        bag.Error(
            "W108", version.Pointer,
            $"schemaVersion {number} 은 이 npc 가 읽는 판({WorldShape.SchemaVersion})이 아니다.", line: version.Line);

        return false;
    }

    /// <summary>가져온 세계와 선언한 세계를 섞지 않는다. 섞으면 어느 쪽이 원천인지 알 수 없다.</summary>
    private static void CheckSections(SpecNode root, DiagnosticBag bag)
    {
        if (root.Type != JsonTokenType.StartObject)
        {
            return;
        }

        if (Member(root, "import") is not null)
        {
            foreach ((string name, SpecNode value) in root.Members)
            {
                if (name is "regions" or "states" or "items" or "recipes" or "actions" or "professions" or "economy")
                {
                    bag.Error(
                        "W103", value.Pointer, $"`import` 를 쓰는 세계에는 `{name}` 을 적지 않는다.",
                        "가져온 세계의 원천은 v1 마스터데이터다. 그쪽을 고치거나, `import` 를 지우고 선언으로 쓴다.", value.Line);
                }
            }

            return;
        }

        foreach (string name in new[] { "regions", "professions" })
        {
            if (Member(root, name) is null)
            {
                bag.Error("W102", string.Empty, $"'{name}' 이 없다.", $"`{name}` 을 더한다 — 적어도 하나는 있어야 세계가 돈다.", root.Line);
            }
        }
    }

    private static void CheckIds(SpecNode root, DiagnosticBag bag)
    {
        Unique(Entries(root, "regions"), "구역", bag);
        Unique(Entries(root, "regions").SelectMany(r => Entries(r, "places")), "장소", bag);
        Unique(Entries(root, "states"), "상태", bag);
        Unique(Entries(root, "items"), "아이템", bag);
        Unique(Entries(root, "recipes"), "레시피", bag);
        Unique(Entries(root, "actions"), "행동", bag);
        Unique(Entries(root, "professions"), "직업", bag);

        if (Member(root, "economy") is { } economy)
        {
            Unique(Entries(economy, "accounts"), "계정", bag);
            Unique(Entries(economy, "sources"), "공급원", bag);
            Unique(Entries(economy, "routes"), "운송로", bag);
            Unique(Entries(economy, "transfers"), "이체", bag);
        }
    }

    private static void Unique(IEnumerable<SpecNode> entries, string what, DiagnosticBag bag)
    {
        var seen = new Dictionary<string, SpecNode>(StringComparer.Ordinal);

        foreach (SpecNode entry in entries)
        {
            if (Member(entry, "id") is not { Type: JsonTokenType.String } id)
            {
                continue;
            }

            if (seen.TryGetValue(id.Text, out SpecNode? first))
            {
                bag.Error(
                    "W109", id.Pointer, $"{what} '{id.Text}' 이 이미 {first.Line}번째 줄에 있다.", line: id.Line);
            }
            else
            {
                seen.Add(id.Text, id);
            }
        }
    }

    private static IEnumerable<SpecNode> Entries(SpecNode node, string name) => Member(node, name)?.Items ?? [];

    private static SpecNode? Member(SpecNode node, string name) =>
        node.Members.Find(m => string.Equals(m.Name, name, StringComparison.Ordinal)).Value;
}
