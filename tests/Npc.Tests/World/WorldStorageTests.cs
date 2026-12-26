using System.Globalization;
using Npc.World;
using Npc.World.Storage;

namespace Npc.Tests.World;

/// <summary>
/// V2-402 — 저널과 스냅숏. 확정된 것은 어떤 순서로 죽어도 남고, 확정되지 않은 것은 알리지 않는다.
/// </summary>
[Trait("Category", "Persistence")]
public sealed class WorldStorageTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("npc-world-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    // ── 되살리기 ─────────────────────────────────────────────────

    [Fact]
    public void Reopen_BringsBackExactlyWhatWasCommitted()
    {
        (Town town, string identity) = Run(_dir, ticks: 600, snapshotAt: 300);

        WorldRecovery recovery = Recover(town, identity);

        Assert.Equal(town.State.Hash(), recovery.State.Hash());
        Assert.Equal(300, recovery.SnapshotTick);
        Assert.InRange(recovery.ReplayedRecords, 1, town.Journal.Count - 1);
        Assert.Empty(recovery.Notes);

        // 스냅숏은 저널의 지름길일 뿐이다. 없어도 같은 세계가 나와야 스냅숏이 옳다.
        WorldRecovery fromJournal = Recover(town, identity, ignoreSnapshots: true);
        Assert.Equal(-1, fromJournal.SnapshotTick);
        Assert.Equal(recovery.State.Hash(), fromJournal.State.Hash());
    }

    /// <summary>epoch 이 여러 개여도 한 줄로 이어지고, 앞 소유자의 예약은 새 epoch 이 푼다.</summary>
    [Fact]
    public void Reopen_ChainsEpochs()
    {
        (Town first, string identity) = Run(_dir, ticks: 200);
        Town second = Continue(first, identity, ticks: 200);
        Town third = Continue(second, identity, ticks: 200);

        WorldRecovery recovery = Recover(first, identity, ignoreSnapshots: true);

        Assert.Equal(3, recovery.State.Epoch);
        Assert.Equal(third.State.Hash(), recovery.State.Hash());
        Assert.Empty(recovery.State.CheckInvariants());
    }

    // ── 쓰다 죽었다 ──────────────────────────────────────────────

    /// <summary>
    /// 마지막 프레임의 어느 바이트에서 끊겨도 그 프레임만 통째로 없던 일이 된다 — 원장만 남고 결과 통지가
    /// 빠지거나 그 반대인 상태가 없다.
    /// </summary>
    [Fact]
    public void TornTail_DropsTheWholeTransaction()
    {
        (Town town, string identity) = Run(_dir, ticks: 60);
        string path = Journal(_dir);
        byte[] whole = File.ReadAllBytes(path);
        long before = PreviousFrameSeq(town, identity, whole, out int lastFrameAt);

        foreach (int cut in (int[])[1, 5, 11, 12, 13, (whole.Length - lastFrameAt) / 2, whole.Length - lastFrameAt - 1])
        {
            File.WriteAllBytes(path, whole[..(lastFrameAt + cut)]);
            WorldRecovery recovery = Recover(town, identity);

            Assert.Equal(before, recovery.State.Seq);
            Assert.Equal(cut, recovery.TornBytes);
            Assert.NotEmpty(recovery.Notes);
            Assert.Empty(recovery.State.CheckInvariants());
        }

        // 대조 — 자르지 않으면 마지막까지 산다.
        File.WriteAllBytes(path, whole);
        Assert.Equal(town.State.Seq, Recover(town, identity).State.Seq);
    }

    /// <summary>끊긴 꼬리 뒤에 새 epoch 을 이어도 그다음 기동이 읽을 수 있어야 한다.</summary>
    [Fact]
    public void TornTail_DoesNotPoisonTheNextEpoch()
    {
        (Town town, string identity) = Run(_dir, ticks: 60);
        File.WriteAllBytes(Journal(_dir), File.ReadAllBytes(Journal(_dir))[..^7]);

        Town next = Continue(town, identity, ticks: 60);

        Assert.Equal(next.State.Hash(), Recover(town, identity).State.Hash());
    }

    /// <summary>
    /// 중간이 망가진 것은 끊긴 것과 다르다. 뒤에 확정된 기록이 남아 있는데 조용히 앞까지만 되살리면
    /// 알린 결과가 사라진다.
    /// </summary>
    [Fact]
    public void DamageInTheMiddle_StopsTheStart()
    {
        (Town town, string identity) = Run(_dir, ticks: 60);
        byte[] bytes = File.ReadAllBytes(Journal(_dir));
        bytes[bytes.Length / 2] ^= 0xFF;
        File.WriteAllBytes(Journal(_dir), bytes);

        Assert.Throws<WorldStorageException>(() => Recover(town, identity));
    }

    [Fact]
    public void DamagedSnapshot_FallsBackToOlderOneAndTheJournal()
    {
        (Town town, string identity) = Run(_dir, ticks: 600, snapshotAt: 200, secondSnapshotAt: 400);
        string newest = Directory.GetFiles(_dir, "world-*.snap").Order(StringComparer.Ordinal).Last();
        byte[] bytes = File.ReadAllBytes(newest);
        bytes[^20] ^= 0xFF;
        File.WriteAllBytes(newest, bytes);

        WorldRecovery recovery = Recover(town, identity);

        Assert.Equal(200, recovery.SnapshotTick);
        Assert.Equal(town.State.Hash(), recovery.State.Hash());
        Assert.NotEmpty(recovery.Notes);
    }

    /// <summary>스냅숏이 전부 망가져도 저널이 온전하면 잃는 것이 없다.</summary>
    [Fact]
    public void HalfWrittenSnapshot_IsNotReadAsOne()
    {
        (Town town, string identity) = Run(_dir, ticks: 300, snapshotAt: 200);
        string snapshot = Directory.GetFiles(_dir, "world-*.snap").Single();
        File.WriteAllBytes(snapshot, File.ReadAllBytes(snapshot)[..100]);

        WorldRecovery recovery = Recover(town, identity);

        Assert.Equal(-1, recovery.SnapshotTick);
        Assert.Equal(town.State.Hash(), recovery.State.Hash());
    }

    // ── 남의 것 ──────────────────────────────────────────────────

    [Fact]
    public void AnotherWorldsJournal_IsRefused()
    {
        (Town town, string identity) = Run(_dir, ticks: 60);
        string other = town.Def.IdentityOf(town.State.Residents, Town.TimeScale * 2);

        Assert.Throws<WorldStorageException>(() => Recover(town, other));
        Assert.Equal(town.State.Hash(), Recover(town, identity).State.Hash());
    }

    /// <summary>소유자는 하나다. 둘이 같은 저널에 쓰면 순번이 갈라져 되살릴 수 없다.</summary>
    [Fact]
    public void SecondOwner_IsRefusedUntilTheFirstLeaves()
    {
        Town town = Town.Open(60);
        string identity = Identity(town);

        using (FileWorldStore.Open(_dir, town.Def, town.State.Residents, identity, out _))
        {
            Assert.Throws<WorldStorageException>(
                () => FileWorldStore.Open(_dir, town.Def, town.State.Residents, identity, out _));
        }

        FileWorldStore.Open(_dir, town.Def, town.State.Residents, identity, out _).Dispose();
    }

    /// <summary>같은 저널을 복사해 넣어도(중복 재생) 원장이 두 번 움직이지 않는다.</summary>
    [Fact]
    public void DuplicatedRecords_ApplyOnce()
    {
        (Town town, string identity) = Run(_dir, ticks: 200);
        File.Copy(Journal(_dir), Path.Combine(_dir, "journal-000001b.wal"));

        WorldRecovery recovery = Recover(town, identity);

        Assert.Equal(town.State.Hash(), recovery.State.Hash());
        Assert.Equal(town.Journal.Count, recovery.ReplayedRecords);
    }

    // ── 디스크가 고장났다 ────────────────────────────────────────

    /// <summary>쓰기가 실패하면 그 뒤로 아무것도 확정됐다고 하지 않는다. 디스크에는 앞의 것만 남아 있다.</summary>
    [Fact]
    public void FailedWrite_IsNeverReportedAsDurable()
    {
        Town town = Town.Open(60);
        string identity = Identity(town);
        long durable;

        using (var store = FileWorldStore.Open(
            _dir, town.Def, town.State.Residents, identity, out _, path => new FullDisk(File.Create(path), 20_000)))
        {
            Assert.True(store.TryAppend([.. town.Journal]));
            Assert.True(store.WaitDurable(town.State.Seq, TimeSpan.FromSeconds(10)));

            for (int i = 0; i < 500 && store.Fault is null; i++)
            {
                int before = town.Journal.Count;
                town.Riot(i, 1);
                WorldRecord[] batch = [.. town.Journal.Skip(before)];

                if (batch.Length > 0 && store.TryAppend(batch))
                {
                    store.WaitDurable(batch[^1].Seq, TimeSpan.FromSeconds(10));
                }
            }

            Assert.NotNull(store.Fault);
            Assert.True(store.DurableSeq < town.State.Seq);
            Assert.False(store.WaitDurable(town.State.Seq, TimeSpan.FromSeconds(10)));
            Assert.False(store.TryAppend([town.Journal[^1]]));

            durable = store.DurableSeq;
        }

        Assert.Equal(durable, Recover(town, identity).State.Seq);
    }

    /// <summary>디스크가 느리면 줄이 찬다. 버리지 않고 못 받겠다고 답해야 세계가 느려질 수 있다.</summary>
    [Fact]
    public void FullQueue_RefusesInsteadOfDropping()
    {
        Town town = Town.Open(60);
        string identity = Identity(town);
        using var gate = new ManualResetEventSlim();

        using (var store = FileWorldStore.Open(
            _dir, town.Def, town.State.Residents, identity, out _, path => new SlowDisk(File.Create(path), gate)))
        {
            WorldRecord[]? refused = null;
            int accepted = 0;

            try
            {
                Assert.True(store.TryAppend([.. town.Journal]));

                for (int i = 0; refused is null && accepted <= FileWorldStore.QueueCapacity + 1; i++)
                {
                    int before = town.Journal.Count;
                    town.Riot(i, 1);
                    WorldRecord[] batch = [.. town.Journal.Skip(before)];

                    if (batch.Length > 0 && !store.TryAppend(batch))
                    {
                        refused = batch;
                    }
                    else if (batch.Length > 0)
                    {
                        accepted++;
                    }
                }

                Assert.NotNull(refused);
                Assert.Equal(0, store.DurableSeq);
            }
            finally
            {
                // 단언이 깨져도 열어 둔다. 닫힌 채로 두면 저장소를 닫을 때 쓰는 줄을 영원히 기다린다.
                gate.Set();
            }

            Assert.True(store.WaitDurable(refused[0].Seq - 1, TimeSpan.FromSeconds(10)));
            Assert.True(store.TryAppend(refused));
        }

        Assert.Equal(town.State.Hash(), Recover(town, identity).State.Hash());
    }

    // ── 도우미 ───────────────────────────────────────────────────

    private static string Identity(Town town) => town.Def.IdentityOf(town.State.Residents, Town.TimeScale);

    private static string Journal(string dir) => Directory.GetFiles(dir, "journal-*.wal").Order(StringComparer.Ordinal).Last();

    private WorldRecovery Recover(Town town, string identity, bool ignoreSnapshots = false) =>
        FileWorldStore.Recover(_dir, town.Def, town.State.Residents, identity, ignoreSnapshots);

    private static (Town Town, string Identity) Run(string dir, int ticks, int snapshotAt = 0, int secondSnapshotAt = 0)
    {
        Town town = Town.Open(60);
        string identity = Identity(town);

        using FileWorldStore store = FileWorldStore.Open(
            dir, town.Def, town.State.Residents, identity, out _, path => new Unsynced(path));
        Drive(town, store, [.. town.Journal], ticks, snapshotAt, secondSnapshotAt);
        return (town, identity);
    }

    private Town Continue(Town before, string identity, int ticks)
    {
        using FileWorldStore store = FileWorldStore.Open(
            _dir, before.Def, before.State.Residents, identity, out WorldRecovery recovery, path => new Unsynced(path));
        Town town = Town.Resume(recovery.State);
        Drive(town, store, [.. town.Journal], ticks, 0, 0);
        return town;
    }

    /// <summary>
    /// 스냅숏은 되살리기를 빠르게 할 뿐이고 저널은 지우지 않는다. 백업 프로그램이 옛 스냅숏을 잠깐 쥐고 있었다고
    /// 경제를 멈추지 않는다.
    /// </summary>
    [Fact]
    public void UnwritableSnapshot_DoesNotStopTheWorld()
    {
        Town town = Town.Open(60);
        string identity = Identity(town);

        using (FileWorldStore store = FileWorldStore.Open(_dir, town.Def, town.State.Residents, identity, out _))
        {
            Drive(town, store, [.. town.Journal], ticks: 200, snapshotAt: 100, secondSnapshotAt: 0);

            // 같은 이름의 폴더가 있으면 마지막에 이름을 바꾸지 못한다.
            var blocked = new WorldSnapshot(town.Tick, town.State.Seq, town.State.Epoch, town.State.Save(), []);
            string name = string.Create(CultureInfo.InvariantCulture, $"world-{blocked.Tick:D12}-{blocked.Seq:D16}.snap");
            Directory.CreateDirectory(Path.Combine(_dir, name));
            Assert.True(store.TrySnapshot(blocked));

            int before = town.Journal.Count;
            town.Riot(201, 1, perTick: 6);
            Assert.True(store.TryAppend([.. town.Journal.Skip(before)]));
            Assert.True(store.WaitDurable(town.State.Seq, TimeSpan.FromSeconds(10)), store.Fault);
            Assert.NotNull(store.SnapshotError);
        }

        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));

        WorldRecovery recovery = Recover(town, identity);
        Assert.Equal(100, recovery.SnapshotTick);
        Assert.Equal(town.State.Hash(), recovery.State.Hash());
    }

    private static void Drive(
        Town town, FileWorldStore store, WorldRecord[] opening, int ticks, int snapshotAt, int secondSnapshotAt)
    {
        Assert.True(store.TryAppend(opening));

        for (int i = 1; i <= ticks; i++)
        {
            int before = town.Journal.Count;
            town.Riot(i, 1, perTick: 6);

            if (town.Journal.Count > before)
            {
                WorldRecord[] batch = [.. town.Journal.Skip(before)];
                Assert.True(store.WaitDurable(batch[0].Seq - 1, TimeSpan.FromSeconds(10)));
                Assert.True(store.TryAppend(batch));
            }

            if (i == snapshotAt || i == secondSnapshotAt)
            {
                Assert.True(store.TrySnapshot(
                    new WorldSnapshot(town.Tick, town.State.Seq, town.State.Epoch, town.State.Save(), [])));
            }
        }
    }

    /// <summary>마지막 프레임이 시작하는 자리와, 그 앞까지의 마지막 순번.</summary>
    private long PreviousFrameSeq(Town town, string identity, byte[] whole, out int lastFrameAt)
    {
        ReadOnlySpan<byte> magic = "NPWF"u8;
        lastFrameAt = whole.AsSpan().LastIndexOf(magic);
        File.WriteAllBytes(Journal(_dir), whole[..lastFrameAt]);
        WorldRecovery before = Recover(town, identity);
        Assert.Equal(0, before.TornBytes);
        Assert.True(before.State.Seq < town.State.Seq);
        return before.State.Seq;
    }
}
