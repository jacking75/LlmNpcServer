using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json.Nodes;
using Npc.Core;
using Npc.WorldSpec.Locking;

namespace Npc.WorldSpec.Compile;

/// <summary>
/// 세계가 선언하지 않는 것 — 코어 플래그, 내장 행동, 버킷 축, 인터럽트, 대사 주제, 세력, 프롬프트 규칙.
/// 원천은 저장소의 <c>masterdata/</c> 이고 어셈블리에 담겨 있다. 사본을 따로 고치지 않는다.
/// </summary>
internal static class PresetBase
{
    private const string Prefix = "Npc.WorldSpec.base.";

    private static readonly Lazy<ImmutableSortedDictionary<string, string>> s_files = new(ReadAll);

    /// <summary>잠금에 적는 이름과 판. 여기 담긴 파일의 번호가 바뀌면 판을 올린다.</summary>
    public static PresetRef Ref { get; } = new(WorldPresets.Default, 1);

    /// <summary>프롬프트 파일. 이름은 <c>prompt/…</c> 다.</summary>
    public static IEnumerable<KeyValuePair<string, string>> Prompt =>
        s_files.Value.Where(f => f.Key.StartsWith("prompt/", StringComparison.Ordinal));

    /// <summary>파일의 내용. 줄 끝은 LF 다.</summary>
    public static string Text(string name) => s_files.Value[name];

    /// <summary>파일을 새로 읽는다. 부르는 쪽이 고쳐도 다음 번에 영향이 없다.</summary>
    public static JsonObject Json(string name) => JsonNode.Parse(Text(name))!.AsObject();

    /// <summary>내장 행동의 정의. id 로 찾는다.</summary>
    public static ImmutableSortedDictionary<string, JsonObject> Actions { get; } =
        Json("actions.json")["actions"]!.AsArray().ToImmutableSortedDictionary(
            a => a!["id"]!.GetValue<string>(), a => a!.AsObject(), StringComparer.Ordinal);

    /// <summary>preset 이 아는 아이템의 정의.</summary>
    public static ImmutableSortedDictionary<string, JsonObject> Items { get; } =
        Json("items.json")["items"]!.AsArray().ToImmutableSortedDictionary(
            i => i!["id"]!.GetValue<string>(), i => i!.AsObject(), StringComparer.Ordinal);

    /// <summary>대사 주제.</summary>
    public static ImmutableArray<string> Dialogues { get; } =
        [.. Json("dialogue_lines.json")["lines"]!.AsArray().Select(l => l!["id"]!.GetValue<string>())];

    /// <summary>preset 의 플래그 이름과 bit.</summary>
    public static ImmutableSortedDictionary<string, int> Flags { get; } =
        Json("world_flags.json")["flags"]!.AsArray().ToImmutableSortedDictionary(
            f => f!["id"]!.GetValue<string>(), f => f!["bit"]!.GetValue<int>(), StringComparer.Ordinal);

    /// <summary>인터럽트가 부르는 행동. 어느 직업도 허용하지 않아도 카탈로그에는 있어야 한다.</summary>
    public static ImmutableArray<string> InterruptActions { get; } =
        [.. Json("interrupts.json")["rules"]!.AsArray().Select(r => r!["then"]!["action"]!.GetValue<string>()).Distinct(StringComparer.Ordinal)];

    /// <summary>번호를 고를 때 비워 둬야 하는 자리.</summary>
    public static LockSpace Space { get; } = new(
        [.. Json("world_flags.json")["reserved_bits"]!.AsArray().Select(b => b!.GetValue<int>())],
        Actions.Values.Max(a => a["code"]!.GetValue<int>()) + 1);

    /// <summary>
    /// 엔진이 이벤트를 보고 세우는 코어 플래그. 장소나 아이템이 세우면 엔진이 다음 이벤트에서 지운다.
    /// </summary>
    public static bool IsEngineOwned(string flag) =>
        Enum.TryParse(flag, out WorldFlags core) && core != WorldFlags.HasRawMaterial
        && !AliasRegistry.Places.Any(p => string.Equals(p.Grants, flag, StringComparison.Ordinal));

    private static ImmutableSortedDictionary<string, string> ReadAll()
    {
        Assembly assembly = Assembly.GetExecutingAssembly();
        var files = ImmutableSortedDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);

        foreach (string resource in assembly.GetManifestResourceNames())
        {
            if (!resource.StartsWith(Prefix, StringComparison.Ordinal))
            {
                continue;
            }

            using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);
            files[resource[Prefix.Length..].Replace('\\', '/')] = reader.ReadToEnd().ReplaceLineEndings("\n");
        }

        return files.ToImmutable();
    }
}
