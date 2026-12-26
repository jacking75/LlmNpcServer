namespace Npc.World;

/// <summary>한 틱 경계의 세계. <paramref name="Host"/> 는 세계 밖(대역의 위치 등)의 몫이라 뜻을 모른다.</summary>
public sealed record WorldSnapshot(long Tick, long Seq, int Epoch, byte[] State, byte[] Host);

/// <summary>
/// 기록을 오래 남기는 곳. 넘기는 것과 확정되는 것이 다르다 —
/// <see cref="DurableSeq"/> 에 오르기 전에는 누구에게도 성공을 알리지 않는다.
/// </summary>
public interface IWorldStore : IDisposable
{
    /// <summary>여기까지 확정됐다.</summary>
    long DurableSeq { get; }

    /// <summary>더 쓸 수 없게 된 까닭. 한번 서면 내려가지 않는다.</summary>
    string? Fault { get; }

    /// <summary>한 틱의 기록을 한 트랜잭션으로 넘긴다. 줄이 찼거나 고장났으면 false 이고 아무것도 넘기지 않았다.</summary>
    bool TryAppend(IReadOnlyList<WorldRecord> batch);

    /// <summary>스냅숏을 줄에 세운다. 줄이 찼으면 버린다 — 저널이 있으므로 잃는 것이 없다.</summary>
    bool TrySnapshot(WorldSnapshot snapshot);

    /// <summary>확정을 기다린다. 고장나거나 시간이 지나면 false.</summary>
    bool WaitDurable(long seq, TimeSpan timeout);
}

/// <summary>남기지 않는 저장소. 받은 즉시 확정으로 친다. 프로세스가 끝나면 세계도 끝난다.</summary>
public sealed class MemoryWorldStore : IWorldStore
{
    /// <inheritdoc/>
    public long DurableSeq { get; private set; }

    /// <inheritdoc/>
    public string? Fault => null;

    /// <inheritdoc/>
    public bool TryAppend(IReadOnlyList<WorldRecord> batch)
    {
        ArgumentNullException.ThrowIfNull(batch);

        if (batch.Count > 0)
        {
            DurableSeq = batch[^1].Seq;
        }

        return true;
    }

    /// <inheritdoc/>
    public bool TrySnapshot(WorldSnapshot snapshot) => true;

    /// <inheritdoc/>
    public bool WaitDurable(long seq, TimeSpan timeout) => seq <= DurableSeq;

    /// <inheritdoc/>
    public void Dispose()
    {
    }
}
