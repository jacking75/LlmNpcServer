using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Npc.Contracts;
using Npc.Core;
using Npc.Core.Plan;
using Npc.Core.Validation;

namespace Npc.MasterData;

/// <summary>POI 타입. docs/01 §4 의 8종.</summary>
public enum PoiType
{
    Home,
    Workplace,
    Market,
    Tavern,
    Temple,
    Gate,
    Field,
    Wilderness,
}

/// <summary>존 정의. docs/01 §4.</summary>
public sealed record ZoneDef(
    ZoneId Code,
    string Id,
    string NameKey,
    ImmutableArray<ZoneId> Adjacent,
    RegionState DefaultRegionState,
    Climate DefaultClimate,
    int Capacity);

/// <summary>관심지점 정의. docs/01 §4.</summary>
/// <param name="Code">POI code. 거리 행렬의 첨자는 <c>Code - 1</c> 이다.</param>
/// <param name="Id">문자열 id.</param>
/// <param name="Zone">소속 존.</param>
/// <param name="Type">8종 타입.</param>
/// <param name="Subtype">세부 종류. 아키타입의 workplace_poi_type 이 이 값을 가리킨다.</param>
/// <param name="Pos">좌표.</param>
/// <param name="Capacity">정원.</param>
/// <param name="OpenFrom">개방 시작 시간대.</param>
/// <param name="OpenTo">개방 종료 시간대.</param>
/// <param name="Grants">이 POI 에 있을 때 서는 플래그.</param>
/// <param name="AllowedArchetypeMask">
/// 여기서 일하는 아키타입의 비트셋. 0 이면 제한 없음.
/// <b>출입 허가가 아니라 근무 허가다</b> — 시장·선술집·신전·성문은 누구나 드나든다.
/// </param>
/// <param name="Resources">채집 가능 자원.</param>
public sealed record PoiDef(
    PoiId Code,
    string Id,
    ZoneId Zone,
    PoiType Type,
    string Subtype,
    WorldPos Pos,
    int Capacity,
    TimeOfDay OpenFrom,
    TimeOfDay OpenTo,
    WorldFlags Grants,
    ulong AllowedArchetypeMask,
    ImmutableArray<ItemId> Resources)
{
    /// <summary>이 아키타입이 여기서 일할 수 있는가. 비트 검사 한 번. 마스크 0 은 제한 없음이다.</summary>
    public bool Allows(ArchetypeId archetype) =>
        AllowedArchetypeMask == 0 || (archetype.Value < 64 && (AllowedArchetypeMask & (1UL << archetype.Value)) != 0);

    /// <summary>
    /// 근무 허가가 출입까지 제한하는 POI 인가.
    /// 일터·채집지·야외 작업지는 아무나 들어가서 일할 수 없지만,
    /// 시장·선술집·신전·성문·주거는 공공장소라 누구나 드나든다.
    /// </summary>
    public bool IsWorkSite => Type is PoiType.Workplace or PoiType.Field or PoiType.Wilderness;

    /// <summary>이 아키타입이 들어갈 수 있는가. 공공장소는 언제나 참이다.</summary>
    public bool CanEnter(ArchetypeId archetype) => !IsWorkSite || Allows(archetype);
}

/// <summary>zones.json 의 읽기 전용 인덱스.</summary>
public sealed class ZoneTable
{
    private readonly ZoneDef?[] _byCode;
    private readonly Dictionary<string, ZoneDef> _byId;

    internal ZoneTable(ZoneDef?[] byCode, Dictionary<string, ZoneDef> byId, ImmutableArray<ZoneDef> zones)
    {
        _byCode = byCode;
        _byId = byId;
        Zones = zones;
    }

    /// <summary>code 오름차순의 모든 존.</summary>
    public ImmutableArray<ZoneDef> Zones { get; }

    /// <summary>존 수.</summary>
    public int Count => Zones.Length;

    /// <summary>code 로 조회.</summary>
    public ZoneDef this[ZoneId code] =>
        (uint)code.Value < (uint)_byCode.Length && _byCode[code.Value] is { } def
            ? def
            : throw new ArgumentOutOfRangeException(nameof(code), $"정의되지 않은 zone code: {code.Value}");

    /// <summary>문자열 id 로 조회.</summary>
    public bool TryGet(string id, out ZoneDef def) => _byId.TryGetValue(id, out def!);
}

/// <summary>
/// pois.json + poi_distances.bin 의 읽기 전용 인덱스.
/// 거리 조회는 배열 첨자 한 번이다 — <c>$nearest_*</c> 바인딩이 틱 루프에서 돌 수 있어야 한다.
/// </summary>
public sealed class PoiTable
{
    private readonly PoiDef?[] _byCode;
    private readonly Dictionary<string, PoiDef> _byId;
    private readonly Half[] _distances;   // n × n. 첨자 = code - 1
    private readonly int _matrixSize;
    private readonly ImmutableArray<PoiId>[] _byZone;
    private readonly ImmutableArray<PoiId>[] _byType;
    private readonly Dictionary<string, ImmutableArray<PoiId>> _bySubtype;

    internal PoiTable(
        PoiDef?[] byCode,
        Dictionary<string, PoiDef> byId,
        ImmutableArray<PoiDef> pois,
        Half[] distances,
        int matrixSize,
        ImmutableArray<PoiId>[] byZone,
        ImmutableArray<PoiId>[] byType,
        Dictionary<string, ImmutableArray<PoiId>> bySubtype)
    {
        _byCode = byCode;
        _byId = byId;
        Pois = pois;
        _distances = distances;
        _matrixSize = matrixSize;
        _byZone = byZone;
        _byType = byType;
        _bySubtype = bySubtype;

        foreach (PoiDef poi in pois)
        {
            LocationFlags |= poi.Grants & ~WorldFlagTable.Core;
        }
    }

    /// <summary>
    /// 장소가 세우는 플래그 전체. 다른 곳에 도착하면 이 비트를 통째로 내린다.
    ///
    /// 코어의 위치 플래그 8개에, <b>이 세계의 장소가 세우는 세계 정의 플래그</b>를 더한 것이다 (V2-114).
    /// 뒤쪽을 빼면 대장간이 세운 상태가 집에 가서도 남는다. 로드할 때 한 번 계산한다.
    /// </summary>
    public WorldFlags LocationFlags { get; } =
        WorldFlags.AtHome | WorldFlags.AtWorkplace | WorldFlags.AtMarket | WorldFlags.AtTavern
        | WorldFlags.AtTemple | WorldFlags.AtGate | WorldFlags.AtField | WorldFlags.InWilderness;

    /// <summary>code 오름차순의 모든 POI.</summary>
    public ImmutableArray<PoiDef> Pois { get; }

    /// <summary>POI 수.</summary>
    public int Count => Pois.Length;

    /// <summary>code 로 조회.</summary>
    public PoiDef this[PoiId code] =>
        (uint)code.Value < (uint)_byCode.Length && _byCode[code.Value] is { } def
            ? def
            : throw new ArgumentOutOfRangeException(nameof(code), $"정의되지 않은 poi code: {code.Value}");

    /// <summary>문자열 id 로 조회.</summary>
    public bool TryGet(string id, out PoiDef def) => _byId.TryGetValue(id, out def!);

    /// <summary>두 POI 사이의 거리(m). 배열 첨자 한 번. 할당 0.</summary>
    public float Distance(PoiId a, PoiId b)
    {
        int i = a.Value - 1;
        int j = b.Value - 1;

        if ((uint)i >= (uint)_matrixSize || (uint)j >= (uint)_matrixSize)
        {
            return float.PositiveInfinity;
        }

        return (float)_distances[(i * _matrixSize) + j];
    }

    /// <summary>이 존 안의 POI (code 오름차순).</summary>
    public ImmutableArray<PoiId> InZone(ZoneId zone) =>
        (uint)zone.Value < (uint)_byZone.Length ? _byZone[zone.Value] : [];

    /// <summary>이 타입의 POI (code 오름차순).</summary>
    public ImmutableArray<PoiId> OfType(PoiType type) => _byType[(int)type];

    /// <summary>이 subtype 의 POI (code 오름차순).</summary>
    public ImmutableArray<PoiId> OfSubtype(string subtype) =>
        _bySubtype.TryGetValue(subtype, out ImmutableArray<PoiId> list) ? list : [];

    /// <summary>
    /// 이 위치에서 가장 가까운, <paramref name="who"/> 가 들어갈 수 있는 그 타입의 POI (T22).
    ///
    /// <para>
    /// <b>규칙을 여기 둔 이유는 하나다</b> — <c>SimWorld</c>(게임서버 대역)와 동작 예측이
    /// 각자 "가장 가까운 것" 을 고르면 둘이 다른 POI 를 고를 수 있고, 그러면 화면이 그리는
    /// 경로와 드라이런이 도는 경로가 갈린다. 런타임 <c>PoiBinder</c> 는 별도다 —
    /// 그쪽은 같은 POI 로 몰리는 것을 막으려 가까운 후보 몇 개 중 해시로 고르고,
    /// 틱 루프 할당 0 규약 때문에 <c>stackalloc</c> 으로 짜여 있다.
    /// </para>
    ///
    /// <para>동률은 code 오름차순이다. 후보가 없으면 <c>default</c>.</para>
    /// </summary>
    /// <param name="type">찾을 POI 타입.</param>
    /// <param name="from">기준 위치. 0 이면 거리를 0 으로 본다(첫 후보를 고른다).</param>
    /// <param name="who">근무 허가를 볼 아키타입.</param>
    public PoiId NearestEnterable(PoiType type, PoiId from, ArchetypeId who)
    {
        PoiId best = default;
        float bestDistance = float.PositiveInfinity;

        foreach (PoiId id in OfType(type))
        {
            if (!this[id].CanEnter(who))
            {
                continue;
            }

            float distance = from.Value == 0 ? 0 : Distance(from, id);

            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = id;
            }
        }

        return best;
    }

    /// <summary>같은 규칙을 여러 타입에 걸쳐. 앞 타입을 먼저 보고, 없을 때만 다음으로 간다.</summary>
    /// <param name="types">우선순위 순의 POI 타입.</param>
    /// <param name="from">기준 위치.</param>
    /// <param name="who">근무 허가를 볼 아키타입.</param>
    public PoiId NearestEnterable(ReadOnlySpan<PoiType> types, PoiId from, ArchetypeId who)
    {
        foreach (PoiType type in types)
        {
            PoiId found = NearestEnterable(type, from, who);

            if (found.Value != 0)
            {
                return found;
            }
        }

        return default;
    }

    /// <summary>이 타입의 첫 번째(code 최소) 출입 가능 POI. 거리 정보가 없을 때 쓴다.</summary>
    /// <param name="type">POI 타입.</param>
    /// <param name="who">근무 허가를 볼 아키타입.</param>
    public PoiId FirstEnterable(PoiType type, ArchetypeId who)
    {
        foreach (PoiId id in OfType(type))
        {
            if (this[id].CanEnter(who))
            {
                return id;
            }
        }

        return default;
    }
}

/// <summary>
/// context_buckets.json 의 읽기 전용 인덱스. docs/01 §6.
/// 버킷이 함의하는 초기 <see cref="WorldFlags"/> 를 준다 — 검증기 3단의 <c>ctx.InitialFlags</c> 다.
///
/// <para>
/// <b>버킷 키 공간의 크기도 여기가 정한다</b> (F-05). <c>BucketKey.ArchetypeCount</c> 라는
/// C# 상수였는데, 그러면 아키타입 하나 추가에 코드 수정과 빌드가 따라오고 파일이 41 인데
/// 바이너리가 40 이면 가장 찾기 어려운 종류의 오류가 난다. 배열은 기동 시
/// <see cref="TotalKeys"/> 로 한 번 잡는다 — 틱 루프 밖이다 (AGENTS.md §2.1).
/// </para>
/// </summary>
public sealed class BucketSpace
{
    /// <summary>
    /// 아키타입 수 권장 상한. 하드 상한은 <see cref="MaxArchetypes"/> 지만,
    /// 아키타입은 프롬프트 프리픽스의 카탈로그에 전부 실리므로 실질 제약은 토큰 비용이다
    /// (실측 프리픽스 11,967 토큰 · 아키타입 40).
    /// </summary>
    public const int RecommendedMaxArchetypes = 128;

    /// <summary>
    /// 아키타입 수 하드 상한. <c>NpcRefCodes</c> 의 payload 가 정한다 —
    /// <c>nearest:&lt;archetype&gt;</c> 를 인코딩할 수 없으면 플랜이 엉뚱한 NPC 를 가리킨다.
    /// </summary>
    public const int MaxArchetypes = NpcRefCodes.MaxPayload + 1;

    private readonly WorldFlags[] _timeFlags;
    private readonly WorldFlags[] _regionFlags;
    private readonly WorldFlags[] _climateFlags;
    private readonly (int From, int To)[] _gameHours;
    private readonly int[] _prebakePriority;

    internal BucketSpace(
        WorldFlags[] timeFlags,
        WorldFlags[] regionFlags,
        WorldFlags[] climateFlags,
        (int From, int To)[] gameHours,
        int declaredTotalKeys,
        int[] prebakePriority,
        int archetypeCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(archetypeCount);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(archetypeCount, MaxArchetypes);

        _timeFlags = timeFlags;
        _regionFlags = regionFlags;
        _climateFlags = climateFlags;
        _gameHours = gameHours;
        _prebakePriority = prebakePriority;
        DeclaredTotalKeys = declaredTotalKeys;
        ArchetypeCount = archetypeCount;
    }

    /// <summary>context_buckets.json 이 선언한 total_keys. V6 이 실제 조합 수와 대조한다.</summary>
    public int DeclaredTotalKeys { get; }

    /// <summary>
    /// 아키타입 수. archetypes.json 이 정한다.
    /// <b>코드는 이 값만 읽고 <see cref="DeclaredTotalKeys"/> 는 읽지 않는다</b> —
    /// 선언값은 V6 이 대조하는 사람용 기록이다.
    /// </summary>
    public int ArchetypeCount { get; }

    /// <summary>한 아키타입이 갖는 버킷 수. 6 × 4 × 3 = 72.</summary>
    public static int PerArchetype => BucketKey.PerArchetype;

    /// <summary>전체 버킷 키 수. 아키타입 수 × 72.</summary>
    public int TotalKeys => ArchetypeCount * BucketKey.PerArchetype;

    /// <summary>이 키가 로스터 안인가.</summary>
    public bool Contains(BucketKey key) => key.A.Value < ArchetypeCount;

    /// <summary>이 첨자가 이 공간 안인가.</summary>
    public bool Contains(int index) => (uint)index < (uint)TotalKeys;

    /// <summary>
    /// 첨자를 키로. <b><see cref="BucketKey.FromIndex"/> 와 달리 로스터 상한까지 본다</b> —
    /// 범위 밖 첨자는 존재하지 않는 아키타입의 플랜을 가리킨다.
    /// </summary>
    public BucketKey FromIndex(int index)
    {
        if (!Contains(index))
        {
            throw new ArgumentOutOfRangeException(
                nameof(index), $"버킷 인덱스는 0..{TotalKeys - 1} 이다: {index}");
        }

        return BucketKey.FromIndex(index);
    }

    /// <summary>이 버킷이 함의하는 초기 상태. 검증기 3단이 여기서 시작한다.</summary>
    public WorldFlags InitialFlags(BucketKey key) =>
        _timeFlags[(int)key.T] | _regionFlags[(int)key.R] | _climateFlags[(int)key.C];

    /// <summary>이 시간대가 세우는 플래그.</summary>
    public WorldFlags FlagsOf(TimeOfDay time) => _timeFlags[(int)time];

    /// <summary>이 지역 상태가 세우는 플래그.</summary>
    public WorldFlags FlagsOf(RegionState state) => _regionFlags[(int)state];

    /// <summary>이 기후가 세우는 플래그.</summary>
    public WorldFlags FlagsOf(Climate climate) => _climateFlags[(int)climate];

    /// <summary>
    /// 플래그에서 지역 상태를 읽는다. <see cref="FlagsOf(RegionState)"/> 의 역이다.
    /// 재계획 요청의 버킷 키와 시간대 전환이 같이 쓴다 (docs/14 §4·§5).
    ///
    /// <para><b>이 역은 일대일이 아니다.</b> <c>context_buckets.json</c> 이
    /// <c>Peace</c>·<c>Alert</c> 에 같은 <c>RegionPeaceful</c> 을,
    /// <c>War</c>·<c>Disaster</c> 에 같은 <c>RegionUnderAttack</c> 을 준다.
    /// 플래그만으로는 둘을 가를 수 없으므로 <b>같은 플래그를 공유하는 상태 중
    /// <c>prebake_priority</c> 가 가장 높은 것</b>을 대표로 고른다 —
    /// 프리베이크가 먼저 채우는 버킷을 런타임도 먼저 찾게 하는 것이 캐시 히트율의 유일한 근거다.
    /// 가중치는 마스터데이터에서 온다 (AGENTS.md §2.4).</para>
    ///
    /// <para>⚠ <b>ordinal 내림차순으로 고르면 안 된다.</b> 그러면 <c>RegionPeaceful</c> 이
    /// 늘 <c>Alert</c>(1) 로 읽혀 평시 NPC 전원이 <c>*.Alert.*</c> 버킷을 찾는다 —
    /// 프리베이크는 <c>Peace</c>(가중치 10)를 먼저 채우므로 <b>평시가 통째로 캐시 미스</b>가 된다.
    /// P1 의 <c>BucketTransition.RegionOf</c> 가 그렇게 되어 있었고 T4-13 에서 이 메서드로 교체했다.</para>
    ///
    /// <para><b>정확한 값은 존 상태 표에서 온다</b>(T4-13 <c>ZoneStateTable</c>).
    /// 이 메서드는 그 표가 없는 경로의 최선 추정이다 — <c>Alert</c> 와 <c>Disaster</c> 는
    /// 여기서 절대 나오지 않는다.</para>
    /// </summary>
    public RegionState RegionStateOf(WorldFlags flags)
    {
        int best = -1;
        int bestPriority = int.MinValue;

        for (int i = 0; i < _regionFlags.Length; i++)
        {
            WorldFlags required = _regionFlags[i];

            // 플래그가 없는 상태는 "아무 플래그로도 식별되지 않는다" 는 뜻이라 후보가 아니다.
            if (required == WorldFlags.None || (flags & required) != required)
            {
                continue;
            }

            int priority = PrebakePriorityOf((RegionState)i);

            // 같으면 ordinal 이 작은 쪽 — 순서가 흔들리면 같은 상태가 회차마다 다른 버킷을 찾는다.
            if (best >= 0 && priority <= bestPriority)
            {
                continue;
            }

            best = i;
            bestPriority = priority;
        }

        return best < 0 ? RegionState.Peace : (RegionState)best;
    }

    /// <summary>
    /// 플래그에서 기후를 읽는다. <see cref="FlagsOf(Climate)"/> 의 역이다.
    ///
    /// <b>역시 일대일이 아니다</b> — <c>Fair</c> 와 <c>Cold</c> 는 둘 다 플래그가 없다.
    /// 플래그가 없는 상태는 후보에서 빠지므로 결과는 <c>Fair</c>(기본) 또는 <c>Storm</c> 이다.
    /// <c>Cold</c> 를 정확히 알아야 하면 존 상태 표(T4-13)를 봐야 한다.
    /// </summary>
    public Climate ClimateOf(WorldFlags flags)
    {
        // 기후에는 prebake_priority 가 없다. 후보가 여럿이면 ordinal 이 작은 쪽을 고른다.
        for (int i = 0; i < _climateFlags.Length; i++)
        {
            WorldFlags required = _climateFlags[i];

            if (required != WorldFlags.None && (flags & required) == required)
            {
                return (Climate)i;
            }
        }

        return Climate.Fair;
    }

    /// <summary>지금 상태의 버킷 키. 아키타입과 시간대는 밖에서 주고 나머지는 플래그에서 읽는다.</summary>
    public BucketKey KeyOf(ArchetypeId archetype, TimeOfDay time, WorldFlags flags) =>
        new(archetype, time, RegionStateOf(flags), ClimateOf(flags));

    /// <summary>
    /// 이 지역 상태의 프리베이크 우선순위 가중치. <c>context_buckets.json</c> 의 <c>prebake_priority</c> (docs/01 §6).
    ///
    /// 클수록 먼저 만든다 — <b>중단되어도 실제로 많이 쓰이는 버킷이 먼저 채워져야 한다</b> (docs/13 §4).
    /// 파일에 없는 값은 0 이다. 코드에 가중치를 하드코딩하지 않는다 (AGENTS.md §2.4).
    /// </summary>
    public int PrebakePriorityOf(RegionState state) =>
        (uint)(int)state < (uint)_prebakePriority.Length ? _prebakePriority[(int)state] : 0;

    /// <summary>게임 시각(0~23)이 속한 시간대.</summary>
    public TimeOfDay TimeOfDayAt(int gameHour)
    {
        gameHour = ((gameHour % 24) + 24) % 24;

        for (int i = 0; i < _gameHours.Length; i++)
        {
            (int from, int to) = _gameHours[i];

            bool inside = from <= to
                ? gameHour >= from && gameHour < to
                : gameHour >= from || gameHour < to;   // Night 처럼 자정을 넘는 구간

            if (inside)
            {
                return (TimeOfDay)i;
            }
        }

        return TimeOfDay.Night;
    }

    /// <summary>이 시간대의 게임 시각 구간 [from, to).</summary>
    public (int From, int To) GameHoursOf(TimeOfDay time) => _gameHours[(int)time];
}

/// <summary>파일 하나의 해시. 부분 무효화 판정(docs/01 §11)에 쓴다.</summary>
public readonly record struct FileHash(string FileName, string Sha256);

/// <summary>
/// 마스터데이터 전체. docs/01 §11.
/// 기동 시 전량 로드 → 검증 → 읽기 전용 인덱스로 컴파일 → 이후 불변.
///
/// docs/01 §11 의 <c>PromptPrefix Prefix</c> 는 여기에 없다.
/// <see cref="PromptPrefix"/> 는 <c>Npc.Llm</c> 에 있고(docs/01 §10.2),
/// <c>Npc.MasterData → Npc.Llm</c> 참조는 AGENTS.md §3 이 금지한다.
/// P1 에는 LLM 이 없으므로 P2 에서 조립 위치를 정한다.
/// </summary>
public sealed class MasterDataSet : IPlanValidationVocabulary
{
    /// <summary>
    /// 이 세계의 플래그 이름표. 코어 플래그와 <c>world_flags.json</c> 이 정의한 플래그를 합친 것이다.
    /// 플래그 이름을 풀거나 보여 주는 자리는 전부 이것을 거친다.
    /// </summary>
    public required WorldFlagTable Flags { get; init; }

    /// <summary>액션 카탈로그.</summary>
    public required ActionCatalog Actions { get; init; }

    /// <summary>
    /// 대사 주제 표 (D-02). 파일이 없으면 null 이고, 그때 <c>DialogueId</c> 는 옛 방식
    /// (심볼 사전순 첨자)으로 매겨진다 — 최소 픽스처로 도는 테스트가 그 경로다.
    ///
    /// <b>문구는 여기 없다.</b> 패킷은 code 만 싣고(N3) 문구를 고르는 것은 표시 계층이다.
    /// </summary>
    public DialogueTable? Dialogues { get; init; }

    /// <summary>
    /// 로컬라이즈 표 (D-02). 파일이 없으면 비어 있다 — <b>오류가 아니다</b>.
    ///
    /// <b>표시 계층이라 누락이 기동을 막지 않는다.</b> 대신 기동 로그가 무엇이 빠졌는지 세고,
    /// CI 게이트가 그 수를 0 으로 요구한다.
    /// </summary>
    public ImmutableArray<LocalizationTable> Locales { get; init; } = [];

    /// <summary>
    /// 세력 표 (D-04). 파일이 없으면 null 이고, 그때 <c>npc_overrides.json</c> 의
    /// <c>faction</c> 은 읽히지 않는다 — 표가 없으면 code 로 바꿀 방법이 없다.
    ///
    /// <b>적대 판정은 여기서 하지 않는다.</b> 게임서버 몫이고(B-06), 이 표는 그 판정에
    /// 실어 줄 code 를 정할 뿐이다.
    /// </summary>
    public FactionTable? Factions { get; init; }

    /// <summary>아이템·레시피.</summary>
    public required ItemTable Items { get; init; }

    /// <summary>존.</summary>
    public required ZoneTable Zones { get; init; }

    /// <summary>POI + 거리 행렬.</summary>
    public required PoiTable Pois { get; init; }

    /// <summary>아키타입.</summary>
    public required ArchetypeTable Archetypes { get; init; }

    /// <summary>버킷 공간.</summary>
    public required BucketSpace Buckets { get; init; }

    /// <summary>인터럽트 규칙.</summary>
    public required InterruptRules Interrupts { get; init; }

    /// <summary>
    /// 폴백 플랜. docs/01 §8. fallback_plans.json 이 없으면 null.
    /// 로더가 이 인스턴스를 만든 뒤에 채운다 — PlanTable 이 MasterDataSet 을 필요로 해서
    /// 생성자 안에서는 만들 수 없다.
    /// </summary>
    public PlanTable? Fallbacks { get; internal set; }

    /// <summary>파일별 해시. 파일명 오름차순.</summary>
    public required ImmutableArray<FileHash> FileHashes { get; init; }

    /// <summary>
    /// 낡은 파생물 (F-04). <c>derived.lock.json</c> 이 기록한 입력 해시와 지금 파일이 다른 것.
    ///
    /// <b>기동을 막지 않는다.</b> 개발 중에는 낡은 거리표로도 돌려 볼 수 있어야 하고,
    /// 판정은 사람이 한다 — 호출부가 이 목록을 <b>경고로 낸다</b>.
    /// 빈 배열이면 최신이거나 <c>derived.lock.json</c> 이 없다는 뜻이 아니다:
    /// 기록이 없으면 낡은 것으로 본다 (<c>DerivedArtifacts.Check</c>).
    /// </summary>
    public ImmutableArray<Authoring.DerivedStatus> StaleArtifacts { get; init; } = [];

    /// <summary>
    /// 거리표를 읽었는가 (H07). 거짓이면 <see cref="PoiTable.Distance"/> 가 전부 0 이다 —
    /// <b>편집 도구가 "거리표가 낡아 시간을 못 센다" 를 화면에 적어야 한다.</b>
    /// 기동 경로에서는 언제나 참이다 (거리표가 낡으면 로더가 던진다).
    /// </summary>
    public bool DistancesAvailable { get; init; } = true;

    /// <summary>
    /// 전체 콘텐츠 해시. 이 값이 바뀌면 프리베이크된 플랜 스토어가 전량 무효다 (docs/01 §11).
    /// 같은 입력이면 언제 계산해도 같은 값이 나온다 — 시각도 난수도 섞지 않는다.
    /// </summary>
    public required string ContentHash { get; init; }

    /// <summary>
    /// 구조 해시 (B-04). id·code·bit 대응 · POI 좌표·존 · 버킷 차원만 담는다.
    ///
    /// <b>핸드셰이크에서 이것만 완전 일치를 요구한다.</b> <see cref="ContentHash"/> 불일치는
    /// 경고 후 수락이다 — 게임서버와 NPC 서버가 다른 파이프라인으로 배포되는 상용에서
    /// 한쪽이 밸런스를 먼저 받은 상태는 정상 운영의 일부이지 장애가 아니다.
    ///
    /// 계산은 <see cref="StructuralHash"/> 에 있다. 파일 바이트가 아니라 로드된 표에서 뽑는다.
    /// </summary>
    public required string StructuralHash { get; init; }

    /// <summary>파일 하나의 해시 조회. 부분 무효화 판정용.</summary>
    public string? HashOf(string fileName)
    {
        foreach (FileHash hash in FileHashes)
        {
            if (string.Equals(hash.FileName, fileName, StringComparison.Ordinal))
            {
                return hash.Sha256;
            }
        }

        return null;
    }

    // ------------------------------------------------------------------ IPlanVocabulary
    //
    // docs/03 §5 의 컴파일 어휘. CompiledPlan 은 Npc.Core 에 있고 ActionCatalog 는 여기 있는데
    // AGENTS.md §3 이 Core → MasterData 를 금지하므로, Core 가 선언한 인터페이스를 여기서 구현한다.

    /// <inheritdoc />
    public bool TryGetAction(string actionId, out ActionId action)
    {
        if (Actions.TryGet(actionId, out ActionDef def))
        {
            action = def.Code;
            return true;
        }

        action = default;
        return false;
    }

    /// <inheritdoc />
    public string ActionName(ActionId action) => Actions[action].Id;

    /// <inheritdoc />
    public StepFlags FlagsOf(ActionId action)
    {
        ActionDef def = Actions[action];
        return new StepFlags(def.Requires, def.RequiresAny, def.Forbids, def.Grants, def.Clears);
    }

    /// <inheritdoc />
    public int DefaultTimeoutSeconds(ActionId action) => Actions[action].DefaultTimeoutSeconds;

    /// <inheritdoc />
    public bool TryGetItem(string itemId, out ItemId item)
    {
        if (Items.TryGet(itemId, out ItemDef def))
        {
            item = def.Code;
            return true;
        }

        item = default;
        return false;
    }

    /// <inheritdoc />
    public bool TryPackArgs(
        ActionId action,
        IReadOnlyDictionary<string, JsonElement> args,
        out PackedArgs packed,
        out string error)
    {
        ArgumentNullException.ThrowIfNull(args);

        ActionDef def = Actions[action];

        PoiSymbol poi = PoiSymbol.None;
        ItemId item = default;
        ushort count = 0;
        byte argFlags = 0;
        ushort npcRef = NpcRefCodes.None;

        foreach (ParamDef param in def.Params)
        {
            bool present = args.TryGetValue(param.Name, out JsonElement value);

            if (!present)
            {
                if (param.Required)
                {
                    error = $"필수 파라미터 '{param.Name}' 이 없다.";
                    packed = default;
                    return false;
                }

                // 기본값으로 채운다.
                switch (param.Type)
                {
                    case ParamType.Int:
                        count = (ushort)Math.Clamp(param.DefaultInt, 0, ushort.MaxValue);
                        break;

                    case ParamType.Enum when param.DefaultText is { } fallback:
                        argFlags = (byte)Math.Max(0, param.EnumValues.IndexOf(fallback));
                        break;

                    default:
                        break;
                }

                continue;
            }

            switch (param.Type)
            {
                case ParamType.PoiRef:
                    if (!PoiSymbols.TryParse(value.ValueKind == JsonValueKind.String ? value.GetString() : null, out poi))
                    {
                        error = $"'{param.Name}' 이 허용된 POI 심볼이 아니다: {value}";
                        packed = default;
                        return false;
                    }

                    break;

                case ParamType.Route:
                    // 순찰로는 첫 지점만 컴파일한다. 나머지 경유지는 P1 범위 밖이다.
                    JsonElement first = value.ValueKind == JsonValueKind.Array && value.GetArrayLength() > 0
                        ? value[0]
                        : value;

                    if (!PoiSymbols.TryParse(first.ValueKind == JsonValueKind.String ? first.GetString() : null, out poi))
                    {
                        error = $"'{param.Name}' 의 첫 지점이 허용된 POI 심볼이 아니다: {value}";
                        packed = default;
                        return false;
                    }

                    break;

                case ParamType.ItemRef:
                    if (value.ValueKind != JsonValueKind.String
                        || !Items.TryGet(value.GetString()!, out ItemDef itemDef))
                    {
                        error = $"'{param.Name}' 이 items.json 에 없는 아이템이다: {value}";
                        packed = default;
                        return false;
                    }

                    item = itemDef.Code;
                    break;

                case ParamType.Int:
                    if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int number))
                    {
                        error = $"'{param.Name}' 이 정수가 아니다: {value}";
                        packed = default;
                        return false;
                    }

                    count = (ushort)Math.Clamp(number, 0, ushort.MaxValue);
                    break;

                case ParamType.Enum:
                    int index = value.ValueKind == JsonValueKind.String
                        ? param.EnumValues.IndexOf(value.GetString()!)
                        : -1;

                    if (index < 0)
                    {
                        error = $"'{param.Name}' 이 허용된 열거값이 아니다: {value}";
                        packed = default;
                        return false;
                    }

                    argFlags = (byte)index;
                    break;

                case ParamType.NpcRef:
                    if (!TryPackNpcRef(value, out npcRef))
                    {
                        error = $"'{param.Name}' 이 허용된 npc_ref 심볼이 아니다: {value}";
                        packed = default;
                        return false;
                    }

                    break;

                case ParamType.ZoneRef:
                    // 플랜은 존 id 를 직접 쓰지 않는다 — 버킷 단위 재사용이 깨진다.
                    // 런타임이 NPC 의 현재 존을 쓴다.
                    break;

                default:
                    error = $"'{param.Name}' 의 타입을 모른다.";
                    packed = default;
                    return false;
            }
        }

        packed = new PackedArgs(poi, item, count, argFlags, npcRef);
        error = string.Empty;
        return true;
    }

    /// <inheritdoc />
    public void UnpackArgs(ActionId action, in PackedArgs packed, IDictionary<string, JsonElement> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        ActionDef def = Actions[action];

        foreach (ParamDef param in def.Params)
        {
            switch (param.Type)
            {
                case ParamType.PoiRef when packed.Poi != PoiSymbol.None:
                    args[param.Name] = Json(PoiSymbols.ToText(packed.Poi));
                    break;

                case ParamType.Route when packed.Poi != PoiSymbol.None:
                    args[param.Name] = JsonDocument.Parse(
                        $"[{JsonSerializer.Serialize(PoiSymbols.ToText(packed.Poi))}]").RootElement.Clone();
                    break;

                case ParamType.ItemRef when packed.Item.Value != 0:
                    args[param.Name] = Json(Items[packed.Item].Id);
                    break;

                case ParamType.Int:
                    args[param.Name] = JsonDocument.Parse(
                        packed.Count.ToString(CultureInfo.InvariantCulture)).RootElement.Clone();
                    break;

                case ParamType.Enum when packed.ArgFlags < param.EnumValues.Length:
                    args[param.Name] = Json(param.EnumValues[packed.ArgFlags]);
                    break;

                case ParamType.NpcRef when packed.NpcRef != NpcRefCodes.None:
                    args[param.Name] = Json(UnpackNpcRef(packed.NpcRef));
                    break;

                default:
                    break;
            }
        }

        static JsonElement Json(string text) =>
            JsonDocument.Parse(JsonSerializer.Serialize(text)).RootElement.Clone();
    }

    // ------------------------------------------------------------------ IPlanValidationVocabulary

    /// <inheritdoc />
    public bool IsActionAllowed(ArchetypeId archetype, ActionId action) => Archetypes[archetype].Allows(action);

    /// <inheritdoc />
    /// <remarks>
    /// 버킷(시간대·지역·기후) + 아키타입 기본 인벤토리 + <b>근무 시간대</b>.
    /// 근무 여부는 (아키타입 × 시간대)에서만 나오는 정보라 여기가 유일한 자리다 (docs/01 §5 duty_hours).
    /// </remarks>
    public WorldFlags InitialFlags(BucketKey bucket)
    {
        ArchetypeDef archetype = Archetypes[bucket.A];

        WorldFlags flags = Buckets.InitialFlags(bucket) | archetype.BaselineFlags;

        if (archetype.IsOnDuty(bucket.T))
        {
            flags |= WorldFlags.OnDuty;
        }

        return flags;
    }

    /// <inheritdoc />
    public bool CompletesOnArrival(ActionId action) =>
        Actions[action].CompletesOn.Contains(GameEventKind.NpcArrived);

    /// <inheritdoc />
    public bool CanBindSymbol(ArchetypeId archetype, PoiSymbol symbol)
    {
        ArchetypeDef def = Archetypes[archetype];

        return symbol switch
        {
            PoiSymbol.None => true,
            PoiSymbol.Home => Pois.OfType(PoiType.Home).Length > 0,
            PoiSymbol.Workplace => def.WorkplacePoiType is { } subtype && Pois.OfSubtype(subtype).Length > 0,
            PoiSymbol.Market => HasEnterable(PoiType.Market, archetype),
            PoiSymbol.Tavern => HasEnterable(PoiType.Tavern, archetype),
            PoiSymbol.Temple => HasEnterable(PoiType.Temple, archetype),
            PoiSymbol.Gate => HasEnterable(PoiType.Gate, archetype),
            PoiSymbol.NearestField => HasEnterable(PoiType.Field, archetype),
            PoiSymbol.NearestSafe => HasEnterable(PoiType.Gate, archetype) || HasEnterable(PoiType.Home, archetype),
            PoiSymbol.NearestShelter => HasEnterable(PoiType.Home, archetype),

            // D-04 — 순찰 지점은 개체마다 다르고 이 검사는 아키타입 단위다. 순찰로가 없으면
            // 일터로, 일터도 없으면 집으로 떨어지므로 <b>바인딩은 언제나 성립한다</b> —
            // 여기서 막으면 순찰로를 가진 개체까지 그 플랜을 못 쓴다.
            PoiSymbol.PatrolRoute => true,
            _ => false,
        };
    }

    private bool HasEnterable(PoiType type, ArchetypeId archetype)
    {
        foreach (PoiId id in Pois.OfType(type))
        {
            if (Pois[id].CanEnter(archetype))
            {
                return true;
            }
        }

        return false;
    }

    /// <inheritdoc />
    public WorldFlags WorldPlaceFlags => Pois.LocationFlags & ~WorldFlagTable.Core;

    /// <inheritdoc />
    public WorldFlags PlaceGrants(ArchetypeId archetype, PoiSymbol symbol)
    {
        // 일터는 직업마다 종류가 다르다. 농부의 일터가 밭이면 거기 도착한 NPC 에게 AtField 가 선다 —
        // 심볼만 보고 AtWorkplace 라고만 하면 실제로 되는 플랜을 검증이 막는다.
        WorldFlags known = symbol == PoiSymbol.Workplace ? Pois.LocationFlags : WorldPlaceFlags;

        // 장소가 세계 정의 상태를 세우지 않는 세계(예제 마을)에서는 여기서 끝난다.
        if (known == WorldFlags.None)
        {
            return WorldFlags.None;
        }

        ImmutableArray<PoiId> candidates = symbol switch
        {
            PoiSymbol.Home or PoiSymbol.NearestShelter => Pois.OfType(PoiType.Home),
            PoiSymbol.Workplace => Archetypes[archetype].WorkplacePoiType is { } subtype ? Pois.OfSubtype(subtype) : [],
            PoiSymbol.Market => Pois.OfType(PoiType.Market),
            PoiSymbol.Tavern => Pois.OfType(PoiType.Tavern),
            PoiSymbol.Temple => Pois.OfType(PoiType.Temple),
            PoiSymbol.Gate => Pois.OfType(PoiType.Gate),
            PoiSymbol.NearestField => Pois.OfType(PoiType.Field),
            PoiSymbol.NearestSafe => [.. Pois.OfType(PoiType.Gate), .. Pois.OfType(PoiType.Home)],

            // 순찰 지점은 개체마다 다르다. 아키타입 단위로는 아무것도 장담할 수 없다.
            _ => [],
        };

        WorldFlags common = WorldFlags.None;
        bool any = false;

        foreach (PoiId id in candidates)
        {
            PoiDef poi = Pois[id];

            if (!poi.CanEnter(archetype))
            {
                continue;
            }

            common = any ? common & poi.Grants : poi.Grants;
            any = true;
        }

        return common & known;
    }

    /// <inheritdoc />
    public string ItemName(ItemId item) => Items[item].Id;

    /// <inheritdoc />
    public WorldFlags ItemGrants(ItemId item) => Items.GrantsOf(item);

    /// <inheritdoc />
    public bool TryGetRecipeInputs(ItemId recipe, out ImmutableArray<PlanRecipeInput> inputs)
    {
        if (!Items.TryGetRecipe(Items[recipe].Id, out RecipeDef def))
        {
            inputs = [];
            return false;
        }

        var builder = ImmutableArray.CreateBuilder<PlanRecipeInput>(def.Inputs.Length);
        foreach (RecipeSlot slot in def.Inputs)
        {
            builder.Add(new PlanRecipeInput(slot.Item, slot.Count));
        }

        inputs = builder.ToImmutable();
        return true;
    }

    /// <inheritdoc />
    /// <remarks>
    /// 데이터로 판정한다. 채집 계열은 resource/crop 파라미터를 갖고,
    /// 수령 계열(PickUp·Withdraw)은 InventoryFull 을 금지 플래그로 갖는다.
    /// 액션 id 를 코드에 하드코딩하지 않는다.
    /// </remarks>
    public bool ProducesItem(ActionId action)
    {
        ActionDef def = Actions[action];

        return def.Param("resource") is not null
            || def.Param("crop") is not null
            || ((def.Forbids & WorldFlags.InventoryFull) != 0 && def.Param("item") is not null);
    }

    /// <inheritdoc />
    public bool ConsumesRecipe(ActionId action) => Actions[action].Param("recipe") is not null;

    /// <inheritdoc />
    public ValidationResult ValidateArgs(
        ActionId action, int stepIndex, IReadOnlyDictionary<string, JsonElement> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        ActionDef def = Actions[action];

        // --- 정의되지 않은 인자 ---
        foreach (string key in args.Keys.Order(StringComparer.Ordinal))
        {
            if (def.Param(key) is null)
            {
                return ValidationResult.Fail(
                    ValidationStage.Vocabulary, "V2.UNKNOWN_ARG", stepIndex,
                    $"{def.Id} 에 '{key}' 파라미터가 없다. 정의: {string.Join(", ", def.Params.Select(p => p.Name))}");
            }
        }

        foreach (ParamDef param in def.Params)
        {
            if (!args.TryGetValue(param.Name, out JsonElement value))
            {
                if (param.Required)
                {
                    return ValidationResult.Fail(
                        ValidationStage.Vocabulary, "V2.MISSING_REQUIRED_ARG", stepIndex,
                        $"{def.Id} 의 필수 파라미터 '{param.Name}' 이 없다.");
                }

                continue;
            }

            ValidationResult result = ValidateParam(def, param, value, stepIndex);
            if (!result.IsValid)
            {
                return result;
            }
        }

        return ValidationResult.Ok;
    }

    private ValidationResult ValidateParam(ActionDef def, ParamDef param, JsonElement value, int stepIndex)
    {
        switch (param.Type)
        {
            case ParamType.PoiRef:
                if (value.ValueKind != JsonValueKind.String)
                {
                    return TypeMismatch(def, param, value, stepIndex, "문자열 POI 심볼");
                }

                if (!PoiSymbols.TryParse(value.GetString(), out _))
                {
                    return ValidationResult.Fail(
                        ValidationStage.Vocabulary, "V2.UNKNOWN_POI", stepIndex,
                        $"{def.Id}.{param.Name} 의 '{value.GetString()}' 는 허용된 POI 심볼이 아니다. "
                        + $"허용: {string.Join(", ", PoiSymbols.Names.Skip(1))}");
                }

                break;

            case ParamType.Route:
                if (value.ValueKind != JsonValueKind.Array)
                {
                    return TypeMismatch(def, param, value, stepIndex, "POI 심볼 배열");
                }

                if (value.GetArrayLength() is < 2 or > 8)
                {
                    return ValidationResult.Fail(
                        ValidationStage.Vocabulary, "V2.RANGE", stepIndex,
                        $"{def.Id}.{param.Name} 의 길이가 {value.GetArrayLength()} 다. 2~8 이어야 한다.");
                }

                foreach (JsonElement waypoint in value.EnumerateArray())
                {
                    if (waypoint.ValueKind != JsonValueKind.String
                        || !PoiSymbols.TryParse(waypoint.GetString(), out _))
                    {
                        return ValidationResult.Fail(
                            ValidationStage.Vocabulary, "V2.UNKNOWN_POI", stepIndex,
                            $"{def.Id}.{param.Name} 의 '{waypoint}' 는 허용된 POI 심볼이 아니다.");
                    }
                }

                break;

            case ParamType.ItemRef:
                if (value.ValueKind != JsonValueKind.String)
                {
                    return TypeMismatch(def, param, value, stepIndex, "문자열 아이템 id");
                }

                // recipe 인자는 레시피 표를, 나머지는 아이템 표를 본다.
                if (string.Equals(param.Name, "recipe", StringComparison.Ordinal))
                {
                    if (!Items.TryGetRecipe(value.GetString()!, out _))
                    {
                        return ValidationResult.Fail(
                            ValidationStage.Vocabulary, "V2.UNKNOWN_RECIPE", stepIndex,
                            $"{def.Id}.{param.Name} 의 '{value.GetString()}' 는 items.json 의 레시피가 아니다.");
                    }
                }
                else if (!Items.TryGet(value.GetString()!, out _))
                {
                    return ValidationResult.Fail(
                        ValidationStage.Vocabulary, "V2.UNKNOWN_ITEM", stepIndex,
                        $"{def.Id}.{param.Name} 의 '{value.GetString()}' 는 items.json 에 없다.");
                }

                if (param.EnumValues.Length > 0 && !param.EnumValues.Contains(value.GetString()!))
                {
                    return ValidationResult.Fail(
                        ValidationStage.Vocabulary, "V2.UNKNOWN_ITEM", stepIndex,
                        $"{def.Id}.{param.Name} 은 {string.Join(", ", param.EnumValues)} 중 하나여야 한다.");
                }

                break;

            case ParamType.NpcRef:
                if (value.ValueKind != JsonValueKind.String)
                {
                    return TypeMismatch(def, param, value, stepIndex, "문자열 npc_ref 심볼");
                }

                if (!TryPackNpcRef(value, out _))
                {
                    return ValidationResult.Fail(
                        ValidationStage.Vocabulary, "V2.TYPE_MISMATCH", stepIndex,
                        $"{def.Id}.{param.Name} 의 '{value.GetString()}' 는 "
                        + "self / nearest:<archetype> / nearest:hostile_player / poi_owner:<poi> 가 아니다.");
                }

                break;

            case ParamType.ZoneRef:
                if (value.ValueKind != JsonValueKind.String || !Zones.TryGet(value.GetString()!, out _))
                {
                    return TypeMismatch(def, param, value, stepIndex, "zones.json 의 존 id");
                }

                break;

            case ParamType.Enum:
                if (value.ValueKind != JsonValueKind.String)
                {
                    return TypeMismatch(def, param, value, stepIndex, "문자열 열거값");
                }

                if (!param.EnumValues.Contains(value.GetString()!))
                {
                    return ValidationResult.Fail(
                        ValidationStage.Vocabulary, "V2.TYPE_MISMATCH", stepIndex,
                        $"{def.Id}.{param.Name} 은 {string.Join(", ", param.EnumValues)} 중 하나여야 한다. 받은 값: {value}");
                }

                break;

            case ParamType.Int:
                if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int number))
                {
                    return TypeMismatch(def, param, value, stepIndex, "정수");
                }

                if (number < param.Min || number > param.Max)
                {
                    return ValidationResult.Fail(
                        ValidationStage.Vocabulary, "V2.RANGE", stepIndex,
                        $"{def.Id}.{param.Name} 이 {number} 다. {param.Min}~{param.Max} 이어야 한다.");
                }

                break;

            default:
                return TypeMismatch(def, param, value, stepIndex, "알 수 없는 타입");
        }

        return ValidationResult.Ok;
    }

    private static ValidationResult TypeMismatch(
        ActionDef def, ParamDef param, JsonElement value, int stepIndex, string expected) =>
        ValidationResult.Fail(
            ValidationStage.Vocabulary, "V2.TYPE_MISMATCH", stepIndex,
            $"{def.Id}.{param.Name} 은 {expected} 여야 한다. 받은 값: {value}");

    private bool TryPackNpcRef(JsonElement value, out ushort code)
    {
        code = NpcRefCodes.None;

        if (value.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        string text = value.GetString()!;

        if (string.Equals(text, "self", StringComparison.Ordinal))
        {
            code = NpcRefCodes.Self();
            return true;
        }

        // B-06 — 적대 플레이어. nearest: 접두를 쓰지만 아키타입이 아니라 런타임 상태를 가리킨다.
        if (string.Equals(text, "nearest:hostile_player", StringComparison.Ordinal))
        {
            code = NpcRefCodes.HostilePlayer();
            return true;
        }

        if (text.StartsWith("nearest:", StringComparison.Ordinal))
        {
            return Archetypes.TryGet(text["nearest:".Length..], out ArchetypeDef archetype)
                && SetNearest(archetype, out code);
        }

        if (text.StartsWith("poi_owner:", StringComparison.Ordinal)
            && PoiSymbols.TryParse(text["poi_owner:".Length..], out PoiSymbol symbol))
        {
            code = NpcRefCodes.PoiOwner(symbol);
            return true;
        }

        return false;

        // payload 밖의 code 는 인코딩할 수 없다 — 조용히 잘라 다른 아키타입을 가리키게 두지
        // 않고 어휘 검증(2단)에서 떨어뜨린다. 상한은 BucketSpace.MaxArchetypes 와 같은 근거다.
        static bool SetNearest(ArchetypeDef archetype, out ushort code)
        {
            if (archetype.Code.Value > NpcRefCodes.MaxPayload)
            {
                code = NpcRefCodes.None;
                return false;
            }

            code = NpcRefCodes.NearestArchetype(archetype.Code.Value);
            return true;
        }
    }

    private string UnpackNpcRef(ushort code) => NpcRefCodes.KindOf(code) switch
    {
        NpcRefKind.Self => "self",
        NpcRefKind.NearestArchetype =>
            "nearest:" + Archetypes[new ArchetypeId((ushort)NpcRefCodes.PayloadOf(code))].Id,
        NpcRefKind.HostilePlayer => "nearest:hostile_player",
        NpcRefKind.PoiOwner =>
            "poi_owner:" + PoiSymbols.ToText((PoiSymbol)NpcRefCodes.PayloadOf(code)),
        _ => "self",
    };
}

/// <summary>NPC 인스턴스 하나. docs/01 §9.</summary>
/// <param name="Id">1부터 시작하는 인스턴스 id. NpcStore 첨자는 <c>Id - 1</c> 이다.</param>
/// <param name="Archetype">아키타입 code.</param>
/// <param name="Zone">집이 있는 존.</param>
/// <param name="Home">집 POI.</param>
/// <param name="Workplace">일터 POI. 없으면 <c>default</c> (villager·child 등).</param>
/// <param name="Spawn">스폰 좌표.</param>
/// <param name="PatrolRoute">
/// 순찰로 POI (D-04). 비어 있으면 없다 — 플랜의 <c>$patrol_route</c> 는 그때 일터로 떨어진다.
///
/// <b>플랜은 이 배열을 모른다.</b> 버킷 플랜은 수천 NPC 가 공유하므로 심볼만 쓰고,
/// 개체 차이는 바인딩에서 난다 — 프롬프트 서픽스 300토큰 예산과 무관하다.
/// </param>
/// <param name="AggroRadiusM">경계 반경(m) (D-04). 0 이면 아키타입 기본값이다.</param>
/// <param name="Faction">
/// 세력 code (D-04). 0 = 미지정. <b>나가는 명령의 <c>Faction</c> 슬롯에 찍힌다</b> (B-02) —
/// 적대 판정은 게임서버 몫이고, NPC 서버는 그 판정의 재료를 실어 줄 뿐이다.
/// </param>
/// <param name="DialogueProfile">
/// 대화 성격 id (D-04). <b>NPC 서버는 저장만 한다</b> — 읽는 것은 대화 서비스(D-01)다.
/// </param>
/// <param name="ScheduleOffsetMinutes">
/// 시간대 전환 분산에 더할 분 (D-04). <b>결정론 지터에 가산이다</b> —
/// 난수가 아니므로 리플레이가 깨지지 않는다 (AGENTS.md §2.3).
/// </param>
public readonly record struct NpcInstanceDef(
    int Id,
    ArchetypeId Archetype,
    ZoneId Zone,
    PoiId Home,
    PoiId Workplace,
    WorldPos Spawn,
    ImmutableArray<PoiId> PatrolRoute = default,
    int AggroRadiusM = 0,
    FactionId Faction = default,
    string DialogueProfile = "",
    int ScheduleOffsetMinutes = 0)
{
    /// <summary>순찰로의 첫 지점. 없으면 <c>default</c>.</summary>
    public PoiId PatrolStart => PatrolRoute.IsDefaultOrEmpty ? default : PatrolRoute[0];
}

/// <summary>
/// npc_instances.json 의 읽기 전용 인덱스. docs/01 §9.
///
/// <b>마스터데이터 본체와 따로 읽는다.</b> 3MB 넘는 산출물이라
/// 검증기나 단위 테스트가 매번 읽을 이유가 없다 — 호스트만 기동 시 1회 읽는다.
/// 같은 이유로 content_hash 에도 넣지 않는다. 인스턴스가 바뀌어도 프리베이크된 플랜은
/// 그대로다 (플랜은 버킷 단위이지 개체 단위가 아니다).
///
/// <c>trait_offsets</c> 는 P1 에서 읽지 않는다. 소요시간 랜덤화(P4)가 쓸 값이다.
/// </summary>
public sealed class NpcInstanceTable
{
    private NpcInstanceTable(int seed, ImmutableArray<NpcInstanceDef> instances)
    {
        Seed = seed;
        Instances = instances;
    }

    /// <summary>생성 시드. 같은 시드면 같은 파일이 나온다.</summary>
    public int Seed { get; }

    /// <summary>id 오름차순의 인스턴스.</summary>
    public ImmutableArray<NpcInstanceDef> Instances { get; }

    /// <summary>인스턴스 수.</summary>
    public int Count => Instances.Length;

    /// <summary>NpcStore 첨자로 조회.</summary>
    public NpcInstanceDef this[int index] => Instances[index];

    /// <summary>손편집 파일 이름 (D-04). <see cref="Load"/> 가 같은 폴더에서 찾는다.</summary>
    public const string OverrideFileName = "npc_overrides.json";

    /// <summary>
    /// 한 NPC 가 가질 수 있는 순찰 지점 수 (D-04). 넘으면 로드 실패다.
    ///
    /// <b>고정 폭이라 런타임이 배열을 잡을 수 있다.</b> <c>NpcStore</c> 는 NPC 당 이만큼을
    /// 한 줄로 들고 있고, 가변이면 틱 루프에서 간접 참조가 하나 늘어난다.
    /// </summary>
    public const int MaxPatrolWaypoints = 4;

    /// <summary>
    /// <c>schedule_offset_min</c> 의 절댓값 상한 (D-04). 게임 분 기준.
    ///
    /// <b>시간대 폭보다 커지면 안 된다.</b> 저녁 버킷으로 갈아타는 시각이 밤을 넘어가면
    /// 그 NPC 는 저녁 플랜을 아예 받지 못한다.
    /// </summary>
    public const int MaxScheduleOffsetMinutes = 120;

    /// <summary><c>aggro_radius_m</c> 의 상한 (D-04). 존 하나보다 커질 이유가 없다.</summary>
    public const int MaxAggroRadiusM = 200;

    /// <summary>masterdata/npc_instances.json 로드. 옆에 npc_overrides.json 이 있으면 병합한다 (D-04).</summary>
    public static NpcInstanceTable Load(string path, MasterDataSet data)
    {
        ArgumentNullException.ThrowIfNull(data);

        NpcInstancesFile file = JsonSerializer.Deserialize(
            File.ReadAllText(path), WorldJsonContext.Default.NpcInstancesFile)
            ?? throw new InvalidDataException("npc_instances.json 을 읽지 못했다.");

        var instances = ImmutableArray.CreateBuilder<NpcInstanceDef>(file.Npcs.Length);

        foreach (NpcInstanceDto dto in file.Npcs)
        {
            if (!data.Archetypes.TryGet(dto.Archetype, out ArchetypeDef archetype))
            {
                throw new InvalidDataException($"npc_instances.json: NPC {dto.Id} 의 아키타입 '{dto.Archetype}' 이 없다.");
            }

            if (!data.Pois.TryGet(dto.HomePoi, out PoiDef home))
            {
                throw new InvalidDataException($"npc_instances.json: NPC {dto.Id} 의 집 '{dto.HomePoi}' 가 없다.");
            }

            PoiId workplace = default;

            if (dto.WorkplacePoi is { } workId)
            {
                if (!data.Pois.TryGet(workId, out PoiDef work))
                {
                    throw new InvalidDataException($"npc_instances.json: NPC {dto.Id} 의 일터 '{workId}' 가 없다.");
                }

                workplace = work.Code;
            }

            instances.Add(new NpcInstanceDef(
                dto.Id,
                archetype.Code,
                home.Zone,
                home.Code,
                workplace,
                new WorldPos(dto.SpawnPos.X, dto.SpawnPos.Y, dto.SpawnPos.Z)));
        }

        // id 오름차순이어야 첨자(Id - 1)와 순서가 맞는다.
        instances.Sort((a, b) => a.Id.CompareTo(b.Id));

        ImmutableArray<NpcInstanceDef> merged = ApplyOverrides(
            instances.ToImmutable(),
            Path.Combine(Path.GetDirectoryName(path) ?? ".", OverrideFileName),
            data);

        return new NpcInstanceTable(file.Seed, merged);
    }

    /// <summary>
    /// 손편집 파라미터를 id 로 얹는다 (D-04).
    ///
    /// <para>
    /// <b>파일을 가른 것이 이 기능의 전부다.</b> <c>npc_instances.json</c> 은
    /// <c>tools/gen_npcs.cs</c> 의 생성물이라 재생성하면 손편집이 통째로 사라진다 —
    /// 사람이 쓰는 쪽을 따로 두면 "재생성해도 순찰로가 남는다" 가 구현이 아니라 구조로 성립한다.
    /// </para>
    ///
    /// <para>파일이 없으면 원본 그대로 돌려준다. 전부 선택 필드다.</para>
    /// </summary>
    private static ImmutableArray<NpcInstanceDef> ApplyOverrides(
        ImmutableArray<NpcInstanceDef> instances, string path, MasterDataSet data)
    {
        if (!File.Exists(path))
        {
            return instances;
        }

        NpcOverridesFile? file = JsonSerializer.Deserialize(
            File.ReadAllText(path), WorldJsonContext.Default.NpcOverridesFile);

        if (file?.Overrides is not { Length: > 0 } overrides)
        {
            return instances;
        }

        ImmutableArray<NpcInstanceDef>.Builder builder = instances.ToBuilder();
        var seen = new HashSet<int>(overrides.Length);

        foreach (NpcOverrideDto dto in overrides)
        {
            if (!seen.Add(dto.Id))
            {
                throw new InvalidDataException($"{OverrideFileName}: id {dto.Id} 이 두 번 나온다.");
            }

            // 이진 탐색이 아니라 선형 — 손편집 파일이라 수천 줄이 될 물건이 아니다.
            int at = -1;

            for (int i = 0; i < builder.Count; i++)
            {
                if (builder[i].Id == dto.Id)
                {
                    at = i;
                    break;
                }
            }

            if (at < 0)
            {
                throw new InvalidDataException(
                    $"{OverrideFileName}: id {dto.Id} 이 npc_instances.json 에 없다.");
            }

            builder[at] = Merge(builder[at], dto, data);
        }

        return builder.ToImmutable();
    }

    /// <summary>한 줄을 얹는다. 없는 필드는 원본을 그대로 둔다.</summary>
    private static NpcInstanceDef Merge(NpcInstanceDef def, NpcOverrideDto dto, MasterDataSet data)
    {
        ImmutableArray<PoiId> route = def.PatrolRoute;

        if (dto.PatrolRoute is { Length: > 0 } waypoints)
        {
            if (waypoints.Length > MaxPatrolWaypoints)
            {
                throw new InvalidDataException(
                    $"{OverrideFileName}: NPC {dto.Id} 의 순찰 지점이 {waypoints.Length} 개다. "
                    + $"상한은 {MaxPatrolWaypoints} 다.");
            }

            ImmutableArray<PoiId>.Builder resolved =
                ImmutableArray.CreateBuilder<PoiId>(waypoints.Length);

            foreach (string id in waypoints)
            {
                if (!data.Pois.TryGet(id, out PoiDef poi))
                {
                    throw new InvalidDataException(
                        $"{OverrideFileName}: NPC {dto.Id} 의 순찰 지점 '{id}' 가 pois.json 에 없다.");
                }

                // 순찰로가 존을 넘으면 샤드를 넘을 수 있고, 그때 그 NPC 는 우리가 이벤트를
                // 받지 못하는 곳으로 걸어가 timeout_s 가 만료될 때까지 멈춘다 (A-08 과 같은 증상).
                if (poi.Zone != def.Zone)
                {
                    throw new InvalidDataException(
                        $"{OverrideFileName}: NPC {dto.Id} 의 순찰 지점 '{id}' 가 다른 존이다 "
                        + $"(NPC {def.Zone.Value}, POI {poi.Zone.Value}).");
                }

                resolved.Add(poi.Code);
            }

            route = resolved.ToImmutable();
        }

        int aggro = def.AggroRadiusM;

        if (dto.AggroRadiusM is { } radius)
        {
            if (radius is < 0 or > MaxAggroRadiusM)
            {
                throw new InvalidDataException(
                    $"{OverrideFileName}: NPC {dto.Id} 의 aggro_radius_m {radius} 가 "
                    + $"0~{MaxAggroRadiusM} 밖이다.");
            }

            aggro = radius;
        }

        FactionId faction = def.Faction;

        if (!string.IsNullOrEmpty(dto.Faction))
        {
            if (data.Factions is not { } table)
            {
                throw new InvalidDataException(
                    $"{OverrideFileName}: NPC {dto.Id} 이 세력 '{dto.Faction}' 을 쓰는데 "
                    + $"{FactionTable.FileName} 이 없다.");
            }

            if (!table.TryGet(dto.Faction, out faction))
            {
                throw new InvalidDataException(
                    $"{OverrideFileName}: NPC {dto.Id} 의 세력 '{dto.Faction}' 이 "
                    + $"{FactionTable.FileName} 에 없다.");
            }
        }

        int offset = def.ScheduleOffsetMinutes;

        if (dto.ScheduleOffsetMin is { } minutes)
        {
            if (Math.Abs(minutes) > MaxScheduleOffsetMinutes)
            {
                throw new InvalidDataException(
                    $"{OverrideFileName}: NPC {dto.Id} 의 schedule_offset_min {minutes} 가 "
                    + $"±{MaxScheduleOffsetMinutes} 밖이다.");
            }

            offset = minutes;
        }

        return def with
        {
            PatrolRoute = route,
            AggroRadiusM = aggro,
            Faction = faction,
            DialogueProfile = dto.DialogueProfile ?? def.DialogueProfile,
            ScheduleOffsetMinutes = offset,
        };
    }
}

// --- zones.json / pois.json / context_buckets.json / npc_instances.json 의 JSON DTO ---

internal sealed record ZonesFile(ZoneDto[] Zones);

internal sealed record ZoneDto(
    string Id,
    int Code,
    string NameKey,
    string[]? Adjacent,
    string DefaultRegionState,
    string DefaultClimate,
    int Capacity);

internal sealed record PoisFile(PoiDto[] Pois);

internal sealed record PoiDto(
    string Id,
    int Code,
    string Zone,
    string Type,
    string Subtype,
    PosDto Pos,
    int Capacity,
    OpenHoursDto? OpenHours,
    string[]? Grants,
    string[]? AllowedArchetypes,
    string[]? Resources);

internal sealed record PosDto(float X, float Y, float Z);

internal sealed record OpenHoursDto(string From, string To);

internal sealed record BucketsFile(
    Dictionary<string, DimensionDto> Dimensions,
    int TotalKeys,
    PrebakePriorityDto[]? PrebakePriority);

internal sealed record PrebakePriorityDto(string RegionState, int Weight);

internal sealed record DimensionDto(
    string[] Values,
    Dictionary<string, int[]>? GameHours,
    Dictionary<string, string?>? WorldFlag);

internal sealed record NpcInstancesFile(int Version, int Seed, NpcInstanceDto[] Npcs);

internal sealed record NpcInstanceDto(
    int Id,
    string Archetype,
    string Zone,
    string HomePoi,
    string? WorkplacePoi,
    PosDto SpawnPos);

internal sealed record NpcOverridesFile(int Version, NpcOverrideDto[] Overrides);

internal sealed record NpcOverrideDto(
    int Id,
    string[]? PatrolRoute,
    int? AggroRadiusM,
    string? Faction,
    string? DialogueProfile,
    int? ScheduleOffsetMin);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(ZonesFile))]
[JsonSerializable(typeof(PoisFile))]
[JsonSerializable(typeof(BucketsFile))]
[JsonSerializable(typeof(NpcInstancesFile))]
[JsonSerializable(typeof(NpcOverridesFile))]

// 스키마 발행 전용 (E-02). 로더는 쓰지 않지만 스키마는 이 모양에서 나온다 —
// SchemaDtoTests 가 실제 파일과의 드리프트를 막는다.
[JsonSerializable(typeof(WorldFlagsFile))]
[JsonSerializable(typeof(FallbackPlansFile))]
internal sealed partial class WorldJsonContext : JsonSerializerContext;
