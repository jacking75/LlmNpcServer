using Npc.Contracts;

namespace Npc.World;

/// <summary>
/// 먼 존의 거친 갱신이 쓰는 표. 존마다 누가 살고 어디서 캐고 어디서 사고파는가.
///
/// <b>자리는 가장 가까운 존의 것만이다.</b> 가까이서 돌 때 사람은 자기 일터와 가까운 시장에만 간다.
/// 세계 전체를 차례로 훑으면 먼 마을 사람들이 관심 존의 밭을 비우고, 비용도 주민 수 × 시장 수로 는다.
/// </summary>
internal sealed class ZoneReach
{
    private readonly int[][] _people;
    private readonly int[][] _sources;
    private readonly int[][] _markets;
    private readonly int[][] _food;
    private readonly int _goods;

    public ZoneReach(WorldState state)
    {
        WorldDefinition def = state.Definition;
        int zones = state.ZoneCapacity;
        _goods = state.GoodCount;
        _people = new int[zones][];
        _sources = new int[zones * _goods][];
        _markets = new int[zones * _goods][];
        _food = new int[zones][];

        ILookup<int, int> people = Enumerable.Range(0, state.Residents.Length).ToLookup(i => (int)state.Residents[i].Zone.Value);

        for (int zone = 0; zone < zones; zone++)
        {
            _people[zone] = [.. people[zone]];

            // 등급이 없는 세계와 아무도 살지 않는 존은 이 표를 묻지 않는다.
            int[] hops = def.Fidelity is null || _people[zone].Length == 0 ? [] : HopsFrom(def, zones, zone);

            for (int good = 0; good < _goods; good++)
            {
                _sources[(zone * _goods) + good] = hops.Length == 0 ? []
                    : Nearest(def, hops, def.Sources.Length, s => def.Sources[s].Good == good, s => def.Sources[s].Places);
                _markets[(zone * _goods) + good] = hops.Length == 0 ? []
                    : Nearest(def, hops, def.Markets.Length, m => def.Markets[m].Good == good, m => def.Accounts[def.Markets[m].Account].Places);
            }

            _food[zone] = [.. Enumerable.Range(0, _goods).Where(def.IsFood).SelectMany(g => Markets(zone, g)).Order()];
        }
    }

    /// <summary>그 존의 주민. 존은 바뀌지 않는다.</summary>
    public int[] PeopleOf(int zone) => _people[zone];

    /// <summary>그 물건이 나는 자리.</summary>
    public int[] Sources(int zone, int good) => _sources[(zone * _goods) + good];

    /// <summary>그 물건을 사고파는 자리.</summary>
    public int[] Markets(int zone, int good) => _markets[(zone * _goods) + good];

    /// <summary>먹을 것을 파는 자리. 선언한 차례다.</summary>
    public int[] FoodMarkets(int zone) => _food[zone];

    private static int[] Nearest(
        WorldDefinition def, int[] hops, int count, Func<int, bool> matches, Func<int, IReadOnlyList<PoiId>> places)
    {
        (int Index, int Hops)[] all =
        [
            .. Enumerable.Range(0, count).Where(matches)
                .Select(i => (i, places(i).Select(p => hops[def.Data.Pois[p].Zone.Value]).DefaultIfEmpty(int.MaxValue).Min())),
        ];

        return all.Length == 0 ? [] : [.. all.Where(a => a.Hops == all.Min(b => b.Hops)).Select(a => a.Index)];
    }

    /// <summary>그 존에서 다른 존까지의 홉. 길이 없으면 <see cref="int.MaxValue"/>.</summary>
    private static int[] HopsFrom(WorldDefinition def, int zones, int from)
    {
        int[] hops = new int[zones];
        Array.Fill(hops, int.MaxValue);
        hops[from] = 0;
        var queue = new Queue<int>([from]);

        while (queue.TryDequeue(out int zone))
        {
            foreach (ZoneId next in def.Data.Zones[new ZoneId((ushort)zone)].Adjacent)
            {
                if (hops[next.Value] == int.MaxValue)
                {
                    hops[next.Value] = hops[zone] + 1;
                    queue.Enqueue(next.Value);
                }
            }
        }

        return hops;
    }
}
