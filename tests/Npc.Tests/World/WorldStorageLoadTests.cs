using System.Diagnostics;
using System.Globalization;
using Npc.World;
using Npc.World.Storage;

namespace Npc.Tests.World;

/// <summary>
/// V2-402 — 저장소 처리량. <c>docs/measurements/v2/world_storage.csv</c> 를 덮어쓴다.
///
/// 요구는 "한 틱의 기록을 다음 틱 안에 디스크까지 내린다" 다. 표본 마을의 실제 기록을 쓴다 —
/// 지어낸 크기로 재면 프레임이 실제보다 작거나 크다.
/// </summary>
[Trait("Category", "Load")]
public sealed class WorldStorageLoadTests
{
    [Fact]
    public void Storage_KeepsUpWithTheTick()
    {
        var rows = new List<string>
        {
            "residents,records_per_tick,ticks,bytes_per_tick,commit_p50_ms,commit_p99_ms,commit_max_ms,records_per_s,replay_records_per_s,snapshot_bytes",
        };

        foreach ((int residents, int perTick) in ((int, int)[])[(100, 12), (1_000, 60), (1_000, 600)])
        {
            string dir = Directory.CreateTempSubdirectory("npc-world-load-").FullName;

            try
            {
                rows.Add(Measure(dir, residents, perTick, ticks: 2_000));
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }
        }

        File.WriteAllLines(TestPaths.At("docs", "measurements", "v2", "world_storage.csv"), rows);
    }

    private static string Measure(string dir, int residents, int perTick, int ticks)
    {
        Town town = Town.Open(residents);
        string identity = town.Def.IdentityOf(town.State.Residents, Town.TimeScale);
        double[] commit = new double[ticks];
        long bytes;
        int before = town.Journal.Count;

        using (FileWorldStore store = FileWorldStore.Open(dir, town.Def, town.State.Residents, identity, out _))
        {
            Assert.True(store.TryAppend([.. town.Journal]));

            for (int i = 0; i < ticks; i++)
            {
                int from = town.Journal.Count;
                town.Riot(i, 1, perTick);
                WorldRecord[] batch = [.. town.Journal.Skip(from)];

                if (batch.Length == 0)
                {
                    continue;
                }

                long started = Stopwatch.GetTimestamp();
                Assert.True(store.TryAppend(batch));
                Assert.True(store.WaitDurable(batch[^1].Seq, TimeSpan.FromSeconds(30)));
                commit[i] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            }

            bytes = store.BytesWritten;
        }

        int records = town.Journal.Count - before;
        long replayStarted = Stopwatch.GetTimestamp();
        WorldRecovery recovery = FileWorldStore.Recover(dir, town.Def, town.State.Residents, identity, ignoreSnapshots: true);
        double replay = Stopwatch.GetElapsedTime(replayStarted).TotalSeconds;
        Assert.Equal(town.State.Hash(), recovery.State.Hash());

        Array.Sort(commit);
        double total = commit.Sum() / 1_000;
        Assert.True(commit[(int)(ticks * 0.99)] < 100, $"p99 {commit[(int)(ticks * 0.99)]}ms 가 틱 간격 100ms 를 넘는다");

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{residents},{records / ticks},{ticks},{bytes / ticks},{commit[ticks / 2]:0.###},{commit[(int)(ticks * 0.99)]:0.###},"
            + $"{commit[^1]:0.###},{records / total:0},{recovery.ReplayedRecords / replay:0},{town.State.Save().Length}");
    }
}
