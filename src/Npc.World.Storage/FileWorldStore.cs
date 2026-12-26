using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace Npc.World.Storage;

/// <summary>되살린 세계.</summary>
/// <param name="State">저널의 끝까지 재생한 상태.</param>
/// <param name="Host">딛고 선 스냅숏의 세계 밖 몫. 스냅숏이 없었으면 비었다.</param>
/// <param name="SnapshotTick">딛고 선 스냅숏의 틱. 없으면 -1.</param>
/// <param name="ReplayedRecords">스냅숏 뒤에 재생한 기록 수.</param>
/// <param name="TornBytes">끝에서 끊겨 버린 바이트 수. 확정된 적 없는 것이다.</param>
/// <param name="Notes">건너뛴 파일과 까닭.</param>
public sealed record WorldRecovery(
    WorldState State, byte[] Host, long SnapshotTick, long ReplayedRecords, long TornBytes, ImmutableArray<string> Notes)
{
    /// <summary>스냅숏 뒤로 확정된 기록이 하나도 없는가. 그때만 그 틱의 다른 스냅숏과 짝이 맞는다.</summary>
    public bool IsExactlySnapshot => SnapshotTick >= 0 && ReplayedRecords == 0;
}

/// <summary>
/// 파일 저장소. 저널에 덧붙이고 디스크까지 내린 뒤에 확정으로 친다. 쓰기는 전용 스레드 하나가 한다.
///
/// 폴더 하나를 한 프로세스만 연다(<c>world.lock</c>). 그래서 옛 소유자가 뒤늦게 쓰는 일이 없다.
/// </summary>
public sealed class FileWorldStore : IWorldStore
{
    /// <summary>줄의 길이(틱). 차면 <see cref="TryAppend"/> 가 거절한다.</summary>
    public const int QueueCapacity = 64;

    /// <summary>남겨 두는 스냅숏 수.</summary>
    public const int KeepSnapshots = 3;

    private const string LockName = "world.lock";

    private readonly string _dir;
    private readonly string _identity;
    private readonly FileStream _lock;
    private readonly Func<string, Stream> _open;
    private readonly BlockingCollection<object> _queue = new(QueueCapacity);
    private readonly ManualResetEventSlim _progress = new();
    private Thread? _writer;
    private Stream? _journal;
    private long _durable;
    private string? _fault;
    private string? _snapshotError;
    private int _snapshotFailures;

    private FileWorldStore(string dir, string identity, FileStream held, Func<string, Stream> open)
    {
        _dir = dir;
        _identity = identity;
        _lock = held;
        _open = open;
    }

    /// <inheritdoc/>
    public long DurableSeq => Volatile.Read(ref _durable);

    /// <inheritdoc/>
    public string? Fault => Volatile.Read(ref _fault);

    /// <summary>디스크까지 내린 횟수.</summary>
    public long Flushes { get; private set; }

    /// <summary>저널에 쓴 바이트.</summary>
    public long BytesWritten { get; private set; }

    /// <summary>마지막으로 쓴 스냅숏의 틱.</summary>
    public long LastSnapshotTick { get; private set; } = -1;

    /// <summary>마지막 스냅숏을 남기지 못한 까닭. 남겼으면 null 이다.</summary>
    public string? SnapshotError => Volatile.Read(ref _snapshotError);

    /// <summary>스냅숏을 남기지 못한 횟수. 늘기만 한다.</summary>
    public int SnapshotFailures => Volatile.Read(ref _snapshotFailures);

    /// <summary>폴더를 열어 세계를 되살린다. 비어 있으면 빈 세계다.</summary>
    /// <param name="dir">세계 상태 폴더.</param>
    /// <param name="definition">규칙.</param>
    /// <param name="residents">주민.</param>
    /// <param name="identity"><see cref="WorldDefinition.IdentityOf"/>.</param>
    /// <param name="recovery">되살린 세계.</param>
    /// <param name="open">저널 파일을 여는 법. 고장 시험이 갈아 끼운다.</param>
    public static FileWorldStore Open(
        string dir, WorldDefinition definition, ImmutableArray<Resident> residents, string identity,
        out WorldRecovery recovery, Func<string, Stream>? open = null)
    {
        Directory.CreateDirectory(dir);
        FileStream held;

        try
        {
            held = new FileStream(
                Path.Combine(dir, LockName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1,
                FileOptions.DeleteOnClose);
        }
        catch (IOException e)
        {
            throw new WorldStorageException($"{dir} 를 다른 프로세스가 쓰고 있다. 세계의 소유자는 하나다.", e);
        }

        try
        {
            recovery = Recover(dir, definition, residents, identity);

            return new FileWorldStore(dir, identity, held, open ?? (path => new FileStream(
                path, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 16)))
            {
                _durable = recovery.State.Seq,
            };
        }
        catch
        {
            held.Dispose();
            throw;
        }
    }

    /// <summary>폴더를 읽어 되살린다. 쓰지 않는다.</summary>
    /// <param name="dir">세계 상태 폴더.</param>
    /// <param name="definition">규칙.</param>
    /// <param name="residents">주민.</param>
    /// <param name="identity">세계의 신원.</param>
    /// <param name="ignoreSnapshots">저널만으로 처음부터 재생한다. 스냅숏이 옳은지 견줄 때 쓴다.</param>
    public static WorldRecovery Recover(
        string dir, WorldDefinition definition, ImmutableArray<Resident> residents, string identity,
        bool ignoreSnapshots = false)
    {
        var notes = ImmutableArray.CreateBuilder<string>();
        var state = new WorldState(definition, residents);
        byte[] host = [];
        long snapshotTick = -1;

        foreach (string path in ignoreSnapshots ? [] : Snapshots(dir))
        {
            WorldSnapshot? snapshot = SnapshotImage.TryRead(path, identity, out string? damage);

            if (snapshot is not null)
            {
                try
                {
                    state = WorldState.Load(definition, residents, snapshot.State);
                    (host, snapshotTick) = (snapshot.Host, snapshot.Tick);
                    break;
                }
                catch (InvalidDataException e)
                {
                    damage = $"{Path.GetFileName(path)}: {e.Message}";
                }
            }

            notes.Add($"스냅숏을 건너뛴다 — {damage}");
        }

        long replayed = 0, torn = 0;

        foreach (string path in Directory.GetFiles(dir, "journal-*.wal").Order(StringComparer.Ordinal))
        {
            using JournalReader? journal = JournalReader.Open(path, identity);

            if (journal is null)
            {
                notes.Add($"{Path.GetFileName(path)} 는 머리말도 다 쓰지 못했다. 확정된 기록이 없다");
                continue;
            }

            foreach (WorldRecord record in journal.Records(after: state.Seq))
            {
                try
                {
                    replayed += state.Apply(record) ? 1 : 0;
                }
                catch (WorldInvariantException e)
                {
                    throw new WorldStorageException($"{Path.GetFileName(path)} 를 재생하지 못했다: {e.Message}", e);
                }
            }

            if (journal.TornBytes > 0)
            {
                torn += journal.TornBytes;
                notes.Add($"{Path.GetFileName(path)} 의 끝 {journal.TornBytes} 바이트는 쓰다 만 것이라 버린다");
            }
        }

        return new WorldRecovery(state, host, snapshotTick, replayed, torn, notes.ToImmutable());
    }

    /// <inheritdoc/>
    public bool TryAppend(IReadOnlyList<WorldRecord> batch)
    {
        ArgumentNullException.ThrowIfNull(batch);

        if (Fault is not null)
        {
            return false;
        }

        if (batch.Count == 0)
        {
            return true;
        }

        if (_writer is null)
        {
            // 첫 묶음의 첫 줄이 epoch 를 정한다. 파일은 그때 연다.
            if (batch[0].Kind != RecordKind.EpochOpened)
            {
                throw new InvalidOperationException("저장소에 넘기는 첫 기록은 EpochOpened 여야 한다.");
            }

            _writer = new Thread(Write) { IsBackground = true, Name = "world-journal" };
            _writer.Start();
        }

        return _queue.TryAdd(batch);
    }

    /// <inheritdoc/>
    public bool TrySnapshot(WorldSnapshot snapshot) => Fault is null && _writer is not null && _queue.TryAdd(snapshot);

    /// <inheritdoc/>
    public bool WaitDurable(long seq, TimeSpan timeout)
    {
        long deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;

        while (DurableSeq < seq)
        {
            if (Fault is not null)
            {
                return false;
            }

            _progress.Reset();

            if (DurableSeq >= seq)
            {
                break;
            }

            if (Environment.TickCount64 >= deadline)
            {
                return false;
            }

            _progress.Wait(10);
        }

        return true;
    }

    /// <summary>남은 줄을 다 쓰고 닫는다.</summary>
    public void Dispose()
    {
        if (!_queue.IsAddingCompleted)
        {
            _queue.CompleteAdding();
            _writer?.Join();
            _journal?.Dispose();
            _lock.Dispose();
        }
    }

    private void Write()
    {
        try
        {
            foreach (object item in _queue.GetConsumingEnumerable())
            {
                if (item is WorldSnapshot snapshot)
                {
                    Save(snapshot);
                    continue;
                }

                var batch = (IReadOnlyList<WorldRecord>)item;

                if (_journal is null)
                {
                    int epoch = batch[0].Args[0];
                    _journal = _open(Path.Combine(_dir, JournalFile.NameOf(epoch)));
                    _journal.Write(JournalFile.Header(_identity, epoch, batch[0].Seq));
                }

                byte[] frame = JournalFile.Frame(batch);
                _journal.Write(frame);

                if (_journal is FileStream file)
                {
                    file.Flush(flushToDisk: true);
                }
                else
                {
                    _journal.Flush();
                }

                Flushes++;
                BytesWritten += frame.Length;
                Volatile.Write(ref _durable, batch[^1].Seq);
                _progress.Set();
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // 어디까지 내려갔는지 알 수 없다. 더 쓰지 않고, 확정하지 못한 것은 확정하지 않은 채 둔다.
            Volatile.Write(ref _fault, e.Message);
            _progress.Set();
        }
    }

    /// <summary>
    /// 스냅숏을 남긴다. <b>못 남겨도 고장이 아니다</b> — 저널은 지우지 않으므로 잃는 것이 없고 되살리기가 길어질 뿐이다.
    /// 디스크가 정말 찼으면 다음 저널 쓰기가 실패한다.
    /// </summary>
    private void Save(WorldSnapshot snapshot)
    {
        string path = Path.Combine(_dir, SnapshotImage.NameOf(snapshot));

        try
        {
            SnapshotImage.Write(path, snapshot, _identity);
            LastSnapshotTick = snapshot.Tick;
            Volatile.Write(ref _snapshotError, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Volatile.Write(ref _snapshotFailures, _snapshotFailures + 1);
            Volatile.Write(ref _snapshotError, e.Message);
            return;
        }

        foreach (string old in Snapshots(_dir).Skip(KeepSnapshots))
        {
            try
            {
                File.Delete(old);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // 남이 쥐고 있다. 놓은 다음 날 지운다.
            }
        }
    }

    private static IEnumerable<string> Snapshots(string dir) =>
        Directory.GetFiles(dir, "world-*.snap").OrderDescending(StringComparer.Ordinal);
}
