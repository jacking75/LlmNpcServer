using System.Collections.Immutable;
using System.Numerics;
using System.Text;

namespace Npc.Core;

/// <summary>
/// 한 세계의 월드 플래그 이름 ↔ bit 표 (V2-114).
///
/// <para>
/// <b>플래그는 두 단이다.</b> 엔진이 이름으로 읽는 코어 플래그는 <see cref="WorldFlags"/> 의 멤버이고
/// 빌드에 고정된다. 나머지는 세계가 <c>world_flags.json</c> 에서 정의하며 엔진은 bit 로만 다룬다.
/// 이 표가 둘을 합쳐 이름을 돌려주므로, 플래그를 사람에게 보여 주거나 이름을 푸는 자리는
/// <b>반드시 그 세계의 표</b>(<c>MasterDataSet.Flags</c>)를 거친다. <c>WorldFlags.ToString()</c> 은
/// 코어 이름만 알아서 세계 정의 플래그가 섞이면 숫자를 낸다.
/// </para>
///
/// 값은 로더가 채운다 — <c>Npc.Core</c> 는 <c>Npc.MasterData</c> 를 모른다. 만들어진 뒤에는 불변이다.
/// 틱 루프에서 부르지 않는다 (<see cref="Format"/> 은 할당한다).
/// </summary>
public sealed class WorldFlagTable
{
    /// <summary>쓸 수 있는 bit 수. <see cref="WorldFlags"/> 는 64비트다.</summary>
    public const int MaxFlags = 64;

    private readonly Dictionary<string, WorldFlags> _byName;

    /// <summary>표를 만든다. 이름이나 bit 가 겹치거나 범위를 벗어나면 예외다.</summary>
    /// <param name="flags">이름과 bit. 순서는 상관없다 — 안에서 bit 오름차순으로 정렬한다.</param>
    public WorldFlagTable(IEnumerable<(string Id, int Bit)> flags)
    {
        ArgumentNullException.ThrowIfNull(flags);

        (string Id, int Bit)[] sorted = [.. flags.OrderBy(flag => flag.Bit)];

        _byName = new Dictionary<string, WorldFlags>(sorted.Length, StringComparer.Ordinal);

        foreach ((string id, int bit) in sorted)
        {
            if (!IsValidName(id))
            {
                throw new InvalidDataException(
                    $"world_flags.json: 플래그 이름 '{id}' 를 쓸 수 없다. 영문자로 시작하고 영문자·숫자·밑줄만 쓴다 (None 은 예약어다).");
            }

            if (bit is < 0 or >= MaxFlags)
            {
                throw new InvalidDataException($"world_flags.json: bit {bit} 이 0~63 범위를 벗어난다 ({id}).");
            }

            var value = (WorldFlags)(1UL << bit);

            if ((All & value) != 0)
            {
                throw new InvalidDataException($"world_flags.json: bit {bit} 가 중복이다 ({id}).");
            }

            if (!_byName.TryAdd(id, value))
            {
                throw new InvalidDataException($"world_flags.json: id '{id}' 가 중복이다.");
            }

            All |= value;
        }

        Names = [.. sorted.Select(flag => flag.Id)];
        Values = [.. sorted.Select(flag => (WorldFlags)(1UL << flag.Bit))];
    }

    /// <summary>엔진이 이름으로 읽는 코어 플래그 전부. 빌드에 고정된다.</summary>
    public static WorldFlags Core { get; } =
        Enum.GetValues<WorldFlags>().Aggregate(WorldFlags.None, (all, flag) => all | flag);

    /// <summary>정의된 플래그 개수.</summary>
    public int Count => Names.Length;

    /// <summary>정의된 모든 bit 의 OR.</summary>
    public WorldFlags All { get; }

    /// <summary>bit 번호 오름차순의 플래그 이름.</summary>
    public ImmutableArray<string> Names { get; }

    /// <summary>bit 번호 오름차순의 플래그 값. <see cref="Names"/> 와 첨자가 같다.</summary>
    public ImmutableArray<WorldFlags> Values { get; }

    /// <summary>이 플래그의 bit 번호.</summary>
    public static int BitOf(WorldFlags flag) => BitOperations.TrailingZeroCount((ulong)flag);

    /// <summary>flag id 문자열 → 비트. 이 세계에 없는 이름이면 false 다.</summary>
    public bool TryParse(string? id, out WorldFlags flag)
    {
        if (id is not null && _byName.TryGetValue(id, out flag))
        {
            return true;
        }

        flag = WorldFlags.None;
        return false;
    }

    /// <summary>비트마스크를 사람이 읽는 이름 목록으로. 예: "AtHome|HasFood".</summary>
    public string Format(WorldFlags flags)
    {
        if (flags == WorldFlags.None)
        {
            return nameof(WorldFlags.None);
        }

        var sb = new StringBuilder();

        for (int i = 0; i < Values.Length; i++)
        {
            if ((flags & Values[i]) == 0)
            {
                continue;
            }

            if (sb.Length > 0)
            {
                sb.Append('|');
            }

            sb.Append(Names[i]);
        }

        return sb.ToString();
    }

    private static bool IsValidName(string id) =>
        id.Length > 0
        && char.IsAsciiLetter(id[0])
        && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')
        && id != nameof(WorldFlags.None);
}
