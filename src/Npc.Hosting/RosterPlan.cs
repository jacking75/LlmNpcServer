using System.Collections.Immutable;
using Npc.Contracts;
using Npc.MasterData;

namespace Npc.Hosting;

/// <summary>이 프로세스가 돌릴 NPC 를 어떻게 고르는가.</summary>
public sealed record RosterRequest
{
    /// <summary>돌릴 NPC 수. 실제 수는 존 필터와 인스턴스 표가 줄일 수 있다.</summary>
    public required int Npcs { get; init; }

    /// <summary>존 필터 (존 id). 비어 있으면 전체다.</summary>
    public ImmutableArray<string> Zones { get; init; } = [];

    /// <summary>샤드 번호 (A-08). 0 이면 단일 샤드다.</summary>
    public int Shard { get; init; }

    /// <summary>샤드 정의 파일. <see cref="Shard"/> 가 0 이 아닐 때만 읽는다.</summary>
    public string? ShardsPath { get; init; }

    /// <summary>런타임 스폰·디스폰을 받는가 (B-05). 여유 슬롯과 해시의 대상이 달라진다.</summary>
    public bool DynamicRoster { get; init; }

    /// <summary>잡아 둘 슬롯 수. 0 이면 알아서 정한다.</summary>
    public int Capacity { get; init; }
}

/// <summary>
/// 고른 로스터와 거기서 정해지는 값들. 상태 배열을 잡기 전에 확정한다.
///
/// 선택 규칙은 <see cref="NpcRoster"/> 한 곳에 있다 (T6-11). 게임서버도 같은 함수를 부르므로
/// 첨자가 어긋나지 않는다 — 어긋나면 대장장이에게 밭을 갈라고 명령하게 된다.
/// </summary>
public sealed class RosterPlan
{
    private RosterPlan(NpcInstanceTable instances, NpcRoster roster, ulong zoneMask, string hash, int capacity)
    {
        Instances = instances;
        Roster = roster;
        ZoneMask = zoneMask;
        Hash = hash;
        Capacity = capacity;
    }

    /// <summary>인스턴스 표 전체. "누가 존재할 수 있는가" 다.</summary>
    public NpcInstanceTable Instances { get; }

    /// <summary>고른 NPC. 순서가 곧 런타임 첨자다.</summary>
    public NpcRoster Roster { get; }

    /// <summary>샤드·존 비트마스크 (A-08). 0 이면 전체다.</summary>
    public ulong ZoneMask { get; }

    /// <summary>
    /// 핸드셰이크와 스냅샷에 싣는 로스터 해시.
    ///
    /// B-05 — 동적 로스터면 초기 활성 집합이 아니라 <b>"누가 존재할 수 있는가"</b> 를 해시한다.
    /// 활성 집합을 못 박으면 런타임 스폰이 그 순간 해시를 어긋나게 만든다.
    ///
    /// <b>양쪽이 같이 켜야 한다.</b> 기능 협상은 핸드셰이크 중에 끝나므로 해시를 협상 결과로
    /// 고를 수 없다. 한쪽만 켜면 <c>RosterMismatch</c> 로 거절되고, 그것이 의도다.
    /// </summary>
    public string Hash { get; }

    /// <summary>상태 배열의 슬롯 수. 틱 루프에서 늘릴 수 없다 (AGENTS.md §2.1).</summary>
    public int Capacity { get; }

    /// <summary>고른 수.</summary>
    public int Count => Roster.Count;

    /// <summary>
    /// 로스터를 고른다.
    /// </summary>
    /// <param name="request">무엇을 고를 것인가.</param>
    /// <param name="data">마스터데이터.</param>
    /// <param name="instances">인스턴스 표.</param>
    /// <param name="log">줄인 이유를 적는 곳.</param>
    /// <exception cref="ArgumentException">모르는 존·샤드이거나 고른 결과가 0 마리다.</exception>
    public static RosterPlan Select(
        RosterRequest request, MasterDataSet data, NpcInstanceTable instances, TextWriter log)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(instances);
        ArgumentNullException.ThrowIfNull(log);

        // <b>할당보다 먼저 뽑는다.</b> --zone 이 걸리면 실제 마릿수가 --npcs 보다 작아지는데,
        // 그 값을 모른 채 배열을 잡으면 뒤쪽이 영원히 비고, 무엇보다 로스터 해시가 게임서버와
        // 어긋나 연결이 거절된다. 샤드가 있으면 존 목록·비트마스크가 샤드에서 온다.
        ShardDef? shard = ShardOf(request, data);
        ZoneId[] zoneFilter = ZoneFilter(request, data, shard);
        ulong zoneMask = shard?.Mask ?? ShardTable.MaskOf(zoneFilter);

        if (shard is { } shardDef)
        {
            log.WriteLine(
                $"shard {shardDef.Shard}: 존 {shardDef.Zones.Length}개 · mask 0x{shardDef.Mask:x}"
                + (shardDef.Description.Length == 0 ? string.Empty : $" — {shardDef.Description}"));
        }

        NpcRoster roster = NpcRoster.Select(instances, request.Npcs, zoneFilter);
        int npcs = roster.Count;

        if (npcs == 0)
        {
            // 0 마리로 기동하면 아무 일도 안 하는 서버가 조용히 뜬다. 존 오타의 전형적 증상이라
            // 여기서 멈추는 편이 싸다 — 게임서버 쪽은 같은 필터로 같은 0 을 얻어 해시는 맞는다.
            throw new ArgumentException(
                $"--zone {string.Join(",", request.Zones)} 에 해당하는 NPC 가 npc_instances.json 에 없다.",
                nameof(request));
        }

        if (npcs < request.Npcs)
        {
            string pool = zoneFilter.Length == 0
                ? $"npc_instances.json 에 {instances.Count} 마리뿐이라"
                : $"--zone {string.Join(",", request.Zones)} 안에 {npcs} 마리뿐이라";

            log.WriteLine($"warn: {pool} {npcs} 로 줄였다.");
        }

        string hash = request.DynamicRoster ? NpcRoster.HashOf(instances.Instances) : roster.Hash;

        // B-05 — 동적 로스터면 여유 슬롯을 미리 잡는다. 런타임 스폰이 앉을 자리는 기동 시에만 만들 수 있다.
        int capacity = request.Capacity > 0
            ? Math.Max(npcs, request.Capacity)
            : request.DynamicRoster ? (int)Math.Ceiling(npcs * 1.2) : npcs;

        if (capacity > npcs)
        {
            log.WriteLine($"roster: 슬롯 {capacity}개 (활성 {npcs} · 여유 {capacity - npcs})");
        }

        return new RosterPlan(instances, roster, zoneMask, hash, capacity);
    }

    /// <summary>
    /// 인스턴스 표의 가장 큰 id (A-08). 전역 id 역방향 표의 용량이다.
    ///
    /// <b>수로 대신하지 않는다.</b> id 는 1 부터이고 연속이라고 가정하지 않는다 —
    /// 생성기가 언젠가 구멍을 남기면 그때 조용히 범위 밖 접근이 된다.
    /// </summary>
    internal int MaxInstanceId()
    {
        int max = 0;

        for (int i = 0; i < Instances.Count; i++)
        {
            max = Math.Max(max, Instances[i].Id);
        }

        return max;
    }

    /// <summary>
    /// 샤드 번호를 정의로 푼다 (A-08). 0 이면 null — 단일 샤드다.
    ///
    /// <b>모르는 샤드 번호는 기동 실패다.</b> 조용히 전체로 떨어지면 두 프로세스가 같은 NPC 를
    /// 움직이게 되고, 그 사고는 "가끔 NPC 가 두 곳에 있는 것처럼 보인다" 로만 나타난다.
    /// </summary>
    private static ShardDef? ShardOf(RosterRequest request, MasterDataSet data)
    {
        if (request.Shard == 0)
        {
            return null;
        }

        string path = request.ShardsPath ?? ShardTable.DefaultPath;

        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                $"--shard {request.Shard} 인데 샤드 정의가 없다: {path}. "
                + "--shards 로 경로를 주거나 deploy/shards.json 을 만든다.", path);
        }

        ShardTable table = ShardTable.Load(path, data);

        return table.TryGet((ushort)request.Shard)
            ?? throw new ArgumentException(
                $"--shard {request.Shard} 가 {path} 에 없다. "
                + $"있는 것: {string.Join(", ", table.Shards.Select(sd => sd.Shard))}",
                nameof(request));
    }

    /// <summary>
    /// 존 id 를 code 로 푼다. <b>모르는 id 는 기동 실패다.</b>
    ///
    /// 조용히 무시하면 필터가 없는 것처럼 로스터가 커지고, 그 사고는 핸드셰이크 거절로만
    /// 나타난다 — 원인이 멀어져 "새로 만든 게임서버가 이상하다" 로 오해하기 쉽다.
    /// </summary>
    private static ZoneId[] ZoneFilter(RosterRequest request, MasterDataSet data, ShardDef? shard)
    {
        // A-08 — 샤드가 존 목록을 이미 담고 있다. --zone 은 무시한다: 두 곳에서 존을 정하면
        // 어긋나는 날이 오고, 어긋난 쪽이 로스터 해시를 바꿔 핸드셰이크에서만 드러난다.
        if (shard is { } def)
        {
            return [.. def.Zones];
        }

        if (request.Zones.IsDefaultOrEmpty)
        {
            return [];
        }

        var zones = new ZoneId[request.Zones.Length];

        for (int i = 0; i < zones.Length; i++)
        {
            string id = request.Zones[i];

            if (!data.Zones.TryGet(id, out ZoneDef zone))
            {
                throw new ArgumentException(
                    $"--zone '{id}' 를 zones.json 에서 못 찾았다. "
                    + $"있는 것: {string.Join(", ", data.Zones.Zones.Select(z => z.Id))}",
                    nameof(request));
            }

            zones[i] = zone.Code;
        }

        return zones;
    }
}
