using Npc.World;

namespace Npc.Tests.World;

/// <summary>
/// 나눠 맡은 세계 전체를 센다. 존과 주민은 정확히 한 곳에 — 어느 샤드이거나, 확정됐지만 아직 안 받은 기록 한 줄이거나 —
/// 있고, 샤드들이 내보낸 양은 그 줄들에 든 양과 같다.
/// </summary>
internal static class ShardAudit
{
    /// <summary>깨진 규칙. 비어 있으면 중복도 유실도 없다.</summary>
    /// <param name="states">샤드 1 부터의 확정된 상태.</param>
    /// <param name="sent">샤드 1 부터의 저널에 있는, 보낸 기록 전부.</param>
    public static IReadOnlyList<string> Check(IReadOnlyList<WorldState> states, IReadOnlyList<IEnumerable<WorldRecord>> sent)
    {
        WorldDefinition def = states[0].Definition;
        var broken = new List<string>();
        int[] zones = new int[states[0].ZoneCapacity], people = new int[states[0].Residents.Length];
        long[] away = new long[def.Goods.Length], afloat = new long[def.Goods.Length];

        foreach (WorldState state in states)
        {
            broken.AddRange(state.CheckInvariants().Select(b => $"샤드 {state.Shard}: {b}"));

            for (int zone = 0; zone < zones.Length; zone++)
            {
                zones[zone] += state.OwnsZone(zone) ? 1 : 0;
            }

            for (int i = 0; i < people.Length; i++)
            {
                people[i] += state.Owns(i) ? 1 : 0;
            }

            for (int good = 0; good < away.Length; good++)
            {
                away[good] += state.Away(good);
            }
        }

        for (int from = 0; from < states.Count; from++)
        {
            foreach (WorldRecord record in sent[from].Where(
                r => r.Args[1] > states[r.Args[0] - 1].ReceivedFrom(from + 1).Number))
            {
                foreach ((int person, _, _) in states[0].PeopleIn(record))
                {
                    people[person]++;
                }

                if ((ShardCargo)record.Args[2] == ShardCargo.Zone)
                {
                    zones[record.Args[WorldState.CargoBody]]++;
                }

                foreach ((int good, int amount) in ContentsOf(record))
                {
                    afloat[good] += amount;
                }
            }
        }

        broken.AddRange(zones.Select((n, zone) => (n, zone)).Where(z => z.n != 1).Select(z => $"존 {z.zone} 의 소유자가 {z.n} 이다"));
        broken.AddRange(people.Select((n, i) => (n, i)).Where(p => p.n != 1).Select(p => $"주민 {p.i} 가 {p.n} 곳에 있다"));

        for (int good = 0; good < away.Length; good++)
        {
            if (away[good] != afloat[good])
            {
                broken.Add($"{def.NameOf(good)}: 내보낸 채인 것 {away[good]} ≠ 건너는 기록에 든 것 {afloat[good]}");
            }
        }

        return broken;
    }

    private static IEnumerable<(int Good, int Amount)> ContentsOf(WorldRecord sent) => (ShardCargo)sent.Args[2] switch
    {
        ShardCargo.Goods => sent.Args.Skip(WorldState.CargoBody + 3).Chunk(3).Select(c => (c[1], c[2])),
        _ => sent.Postings.Where(p => p.Account == Boundary.Away).Select(p => (p.Good, p.Amount)),
    };
}
