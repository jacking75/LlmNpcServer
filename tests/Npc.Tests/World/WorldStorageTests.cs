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

    /// <summary>
    /// 스냅숏이 담은 구간은 풀지 않지만 검사는 한다. 하지 않으면 스냅숏이 전부 망가져 저널만 남은 날에야
    /// 저널도 진작 망가져 있었다는 것을 안다.
    /// </summary>
    [Fact]
    public void DamageUnderTheSnapshot_StillStopsTheStart()
    {
        (Town town, string identity) = Run(_dir, ticks: 600, snapshotAt: 500);
        Assert.Equal(500, Recover(town, identity).SnapshotTick);

        // 프레임의 마지막 바이트다. 표지·길이·순번은 멀쩡해서 검사합만이 안다.
        byte[] bytes = File.ReadAllBytes(Journal(_dir));
        int quarter = bytes.Length / 4;
        bytes[quarter + bytes.AsSpan(quarter).IndexOf("NPWF"u8) - 1] ^= 0xFF;
        File.WriteAllBytes(Journal(_dir), bytes);

        Assert.Throws<WorldStorageException>(() => Recover(town, identity));
    }

    /// <summary>
    /// 머리말을 쓰다 죽은 파일에는 기록이 없다. 머리말이 망가진 파일에는 있다 — 둘을 같게 보면 그 epoch 이 통째로
    /// 사라지고 새 세계가 뜬다.
    /// </summary>
    [Fact]
    public void DamagedHeader_IsNotAnEmptyJournal()
    {
        (Town town, string identity) = Run(_dir, ticks: 60);
        byte[] bytes = File.ReadAllBytes(Journal(_dir));

        File.WriteAllBytes(Journal(_dir), bytes[..50]);
        Assert.NotEmpty(Recover(town, identity).Notes);

        // 신원의 길이가 파일보다 길어진다.
        (bytes[8], bytes[9], bytes[10]) = (0xFF, 0xFF, 0x7F);
        File.WriteAllBytes(Journal(_dir), bytes);
        Assert.Throws<WorldStorageException>(() => Recover(town, identity));
    }

    // ── 조각으로 읽기 ────────────────────────────────────────────

    /// <summary>기록·길이·표지가 조각의 어디에 걸려도 같은 것을 읽고, 같은 것을 버리고, 같은 것을 거절한다.</summary>
    [Fact]
    public void ChunkBoundary_ChangesNothing()
    {
        (Town town, string identity) = Run(_dir, ticks: 40);
        string path = Journal(_dir);
        byte[] whole = File.ReadAllBytes(path);
        int lastFrameAt = whole.AsSpan().LastIndexOf("NPWF"u8);
        long known = town.State.Seq / 2;

        // 마지막 프레임 하나만 온전히 남는다. 그 표지를 놓치면 망가진 것을 끊긴 것으로 읽는다.
        byte[] damaged = [.. whole];
        damaged[lastFrameAt - 1] ^= 0xFF;

        foreach (int chunk in (int[])[.. Enumerable.Range(15, 32), 500, 1_000, 5_000, whole.Length])
        {
            File.WriteAllBytes(path, whole);
            Assert.Equal(Bytes(town.Journal), Bytes(Read(chunk, 0, out long torn)));
            Assert.Equal(0, torn);

            // 이미 아는 순번이 프레임의 끝에도 가운데에도 온다.
            known++;
            List<WorldRecord> rest = Read(chunk, known, out _);
            Assert.InRange(rest[0].Seq, 2, known + 1);
            Assert.Equal(Bytes(town.Journal.Skip((int)rest[0].Seq - 1)), Bytes(rest));

            File.WriteAllBytes(path, whole[..^1]);
            List<WorldRecord> cut = Read(chunk, 0, out torn);
            Assert.Equal(whole.Length - 1 - lastFrameAt, torn);
            Assert.Equal(Bytes(town.Journal.Take(cut.Count)), Bytes(cut));

            File.WriteAllBytes(path, damaged);
            Assert.Throws<WorldStorageException>(() => Read(chunk, 0, out _));
            Assert.Throws<WorldStorageException>(() => Read(chunk, town.State.Seq, out _));
        }

        List<WorldRecord> Read(int chunk, long after, out long torn)
        {
            using JournalReader journal = JournalReader.Open(path, identity, chunk)!;
            List<WorldRecord> records = [.. journal.Records(after)];
            torn = journal.TornBytes;
            return records;
        }
    }

    /// <summary>
    /// 저널은 지우지 않아 끝없이 자란다. 다시 뜨는 메모리가 그것을 따라가면 며칠 돌린 세계가 어느 날 뜨지 못한다
    /// (60 MB 에서 700 MB 를 썼고 2 GB 를 넘으면 열지 못했다).
    /// </summary>
    [Fact]
    public void Reading_DoesNotCostTheLengthOfTheJournal()
    {
        (Town town, string identity) = Run(_dir, ticks: 600);
        string path = Path.Combine(_dir, "long.wal");
        byte[][] frames = [.. town.Journal.Chunk(200).Select(JournalFile.Frame)];

        using (FileStream file = File.Create(path))
        {
            file.Write(JournalFile.Header(identity, 1, 1));

            for (int i = 0; i < 40; i++)
            {
                foreach (byte[] frame in frames)
                {
                    file.Write(frame);
                }
            }
        }

        long budget = new FileInfo(path).Length / 4;
        Assert.InRange(Allocated(journal => Assert.Empty(journal.Records(after: town.State.Seq))), 1, budget);
        Assert.InRange(Allocated(journal => Assert.Equal(1, journal.Records(after: 0).First().Seq)), 1, budget);

        long Allocated(Action<JournalReader> read)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();

            using (JournalReader journal = JournalReader.Open(path, identity)!)
            {
                read(journal);
            }

            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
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

    private static byte[] Bytes(IEnumerable<WorldRecord> records) => JournalFile.Frame([.. records]);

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
