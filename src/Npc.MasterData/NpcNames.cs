using System.Collections.Immutable;
using System.Globalization;

namespace Npc.MasterData;

/// <summary>
/// NPC 의 사람용 이름. <c>&lt;직업 id&gt;_&lt;두 자리 순번&gt;</c> 이고(<c>blacksmith_02</c>) 순번은 그 직업 안에서
/// 인스턴스 id 오름차순, 1 부터다.
///
/// 이름은 파일에 저장하지 않는다 — 인스턴스 표에서 언제나 같은 값이 나온다.
/// </summary>
public sealed class NpcNames
{
    private readonly ImmutableDictionary<string, int> _idOf;
    private readonly ImmutableDictionary<int, string> _nameOf;
    private readonly ImmutableDictionary<int, NpcInstanceDef> _byId;

    /// <summary>인스턴스 표에서 이름을 만든다.</summary>
    public NpcNames(NpcInstanceTable instances, MasterDataSet data)
    {
        ArgumentNullException.ThrowIfNull(instances);
        ArgumentNullException.ThrowIfNull(data);

        var idOf = ImmutableDictionary.CreateBuilder<string, int>(StringComparer.Ordinal);
        var nameOf = ImmutableDictionary.CreateBuilder<int, string>();
        var ordinals = new Dictionary<int, int>();

        foreach (NpcInstanceDef npc in instances.Instances)
        {
            int ordinal = ordinals.GetValueOrDefault(npc.Archetype.Value) + 1;
            string name = string.Create(
                CultureInfo.InvariantCulture, $"{data.Archetypes[npc.Archetype].Id}_{ordinal:D2}");

            ordinals[npc.Archetype.Value] = ordinal;
            idOf[name] = npc.Id;
            nameOf[npc.Id] = name;
        }

        _idOf = idOf.ToImmutable();
        _nameOf = nameOf.ToImmutable();
        _byId = instances.Instances.ToImmutableDictionary(n => n.Id);
    }

    /// <summary>번호로 이름을 찾는다. 모르는 번호면 번호를 그대로 글자로 준다.</summary>
    public string Of(int id) =>
        _nameOf.TryGetValue(id, out string? name) ? name : id.ToString(CultureInfo.InvariantCulture);

    /// <summary>이름이나 숫자 id 로 NPC 를 찾는다.</summary>
    public bool TryFind(string text, out NpcInstanceDef npc)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (!_idOf.TryGetValue(text, out int id)
            && !int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out id))
        {
            npc = default;
            return false;
        }

        return _byId.TryGetValue(id, out npc);
    }
}
