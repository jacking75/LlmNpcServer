using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json.Serialization;
using Npc.World;
using Npc.World.Storage;

namespace Npc.Host.World;

/// <summary>독립 세계의 상태 한 장.</summary>
/// <param name="CostP50Ms">세계 갱신이 드라이버 틱에 쓴 시간. NPC 틱의 p50·p99 와 다른 값이다.</param>
/// <param name="CostBytesPerTick">세계 갱신이 드라이버 틱마다 할당한 평균 바이트. NPC 틱의 <c>bytesPerTick</c>(목표 0)과 다른 값이다.</param>
/// <param name="SnapshotTick">마지막으로 남긴 스냅숏의 틱. 아직 없거나 저장소를 두지 않았으면 -1.</param>
/// <param name="SnapshotFailures">스냅숏을 남기지 못한 횟수. 세계는 계속되지만 다시 띄울 때 재생할 저널이 길어진다.</param>
/// <param name="SnapshotError">마지막 스냅숏을 남기지 못한 까닭. 남겼으면 null.</param>
/// <param name="Broken">깨진 원장 규칙. 비어 있어야 정상이다.</param>
public sealed record WorldStatusView(
    string WorldId, long Tick, int Epoch, long Seq, long DurableSeq, string Start, long StartTick, string? Fault,
    int Residents, string StateHash, double CostP50Ms, double CostP99Ms, double CostMaxMs, long CostBytesPerTick,
    long SnapshotTick, int SnapshotFailures, string? SnapshotError, IReadOnlyList<string> Broken);

/// <summary>재화 하나의 수지. <paramref name="Held"/> = 초기 + 생산 − 소비 − 폐기 − 내보냄 이다.</summary>
/// <param name="Away">다른 샤드로 내보낸 것에서 받은 것을 뺀 양. 나누지 않은 세계에는 없으므로 0 이면 적지 않는다.</param>
public sealed record GoodView(
    string Id, long Initial, long Produced, long Consumed, long Discarded, long Held,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] long Away = 0);

/// <summary>시장이 값을 매기는 재화 하나.</summary>
public sealed record MarketView(
    string Account, string Good, int Price, int BasePrice, int Stock, int TargetStock, int Unmet, bool Stockout, bool Closed);

/// <summary>선언 계정 하나.</summary>
public sealed record AccountView(string Id, string Role, bool Closed, IReadOnlyDictionary<string, int> Holdings);

/// <summary>공급원이나 운송로 하나.</summary>
public sealed record FlowView(string Id, string Good, int Amount, bool Stopped);

/// <summary>경제 한 장.</summary>
public sealed record EconomyView(
    long Tick, IReadOnlyList<GoodView> Goods, IReadOnlyList<MarketView> Markets, IReadOnlyList<AccountView> Accounts,
    IReadOnlyList<FlowView> Sources, IReadOnlyList<FlowView> Routes);

/// <summary>읽기 모델과 비용 계측. 상태는 드라이버 스레드에서만 읽으므로 질문을 줄 세워 틱 끝에 답한다.</summary>
internal sealed partial class StandaloneWorld
{
    /// <summary>답을 기다릴 수 있는 질문 수. 넘으면 바로 거절한다 — 구경이 세계를 늦추면 안 된다.</summary>
    public const int MaxQuestions = 16;

    private const int CostSamples = 4_096;

    private readonly ConcurrentQueue<Action> _questions = new();
    private readonly Lock _answering = new();
    private readonly long[] _costs = new long[CostSamples];
    private int _asked;
    private volatile bool _closed;
    private Cost _cost;
    private long _costCount;
    private long _costBytes;

    /// <summary>드라이버 스레드가 여기까지 쓴 시간과 할당.</summary>
    private readonly record struct Cost(long Ticks, long Bytes)
    {
        public static Cost Now => new(Stopwatch.GetTimestamp(), GC.GetAllocatedBytesForCurrentThread());
    }

    /// <summary>
    /// 틱 경계에서 읽는다. 한 틱에 하나씩만 답한다. 줄이 찼으면 null 이다.
    /// </summary>
    public async Task<T?> AskAsync<T>(Func<T> read, CancellationToken ct)
        where T : class
    {
        if (_closed)
        {
            lock (_answering)
            {
                return read();
            }
        }

        if (Interlocked.Increment(ref _asked) > MaxQuestions)
        {
            Interlocked.Decrement(ref _asked);
            return null;
        }

        var answer = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

        _questions.Enqueue(() =>
        {
            Interlocked.Decrement(ref _asked);

            try
            {
                answer.TrySetResult(read());
            }
            catch (Exception e)
            {
                answer.TrySetException(e);
            }
        });

        return await answer.Task.WaitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>상태 한 장.</summary>
    public WorldStatusView Status()
    {
        long[] costs = [.. _costs.Take((int)Math.Min(_costCount, CostSamples)).Order()];
        double At(double q) => costs.Length == 0
            ? 0 : costs[(int)Math.Min(costs.Length - 1, q * costs.Length)] * 1_000.0 / Stopwatch.Frequency;

        var files = _store as FileWorldStore;

        return new WorldStatusView(
            _def.WorldId, State.Tick, State.Epoch, State.Seq, _store.DurableSeq, Start.ToString(), StartTick, Fault,
            State.Residents.Length, State.Hash(), At(0.5), At(0.99), At(1),
            _costCount == 0 ? 0 : _costBytes / _costCount,
            files?.LastSnapshotTick ?? -1, files?.SnapshotFailures ?? 0, files?.SnapshotError, State.CheckInvariants());
    }

    /// <summary>경제 한 장.</summary>
    public EconomyView Economy()
    {
        int goods = State.GoodCount;
        string Name(int good) => _def.NameOf(good);

        return new EconomyView(
            State.Tick,
            [.. Enumerable.Range(0, goods).Select(g =>
            {
                (long initial, long produced, long consumed, long discarded) = State.Totals(g);
                long held = 0;

                for (int a = 0; a < State.AccountCount; a++)
                {
                    held += State.Balance(a, g);
                }

                return new GoodView(Name(g), initial, produced, consumed, discarded, held, State.Away(g));
            })],
            [.. _def.Markets.Select((m, i) => new MarketView(
                _def.Accounts[m.Account].Id, Name(m.Good), State.Price(i), m.BasePrice,
                State.Balance(State.DeclaredAccount(m.Account), m.Good), m.TargetStock, State.Unmet(i), State.IsStockout(i),
                State.IsAccountClosed(m.Account)))],
            [.. _def.Accounts.Select((a, i) => new AccountView(
                a.Id, a.Role.ToString(), State.IsAccountClosed(i),
                Enumerable.Range(0, goods).Where(g => State.Balance(State.DeclaredAccount(i), g) > 0)
                    .ToDictionary(Name, g => State.Balance(State.DeclaredAccount(i), g))))],
            [.. _def.Sources.Select((s, i) => new FlowView(
                s.Id, Name(s.Good), State.Balance(State.SourceAccount(i), s.Good), State.IsSourceStopped(i)))],
            [.. _def.Routes.Select((r, i) => new FlowView(
                r.Id, Name(r.Good), State.Balance(State.RouteAccount(i), r.Good), State.IsRouteClosed(i)))]);
    }

    /// <summary>끝난 회차의 요약.</summary>
    public void Report(TextWriter log)
    {
        ArgumentNullException.ThrowIfNull(log);

        WorldStatusView s = Status();
        log.WriteLine(
            $"world {s.WorldId} · epoch {s.Epoch} · 기록 {s.Seq} (확정 {s.DurableSeq}) · 해시 {s.StateHash[..12]} · "
            + $"갱신 p50 {s.CostP50Ms:0.###}ms · p99 {s.CostP99Ms:0.###}ms · max {s.CostMaxMs:0.###}ms · {s.CostBytesPerTick}B/틱");

        foreach (GoodView g in Economy().Goods)
        {
            log.WriteLine(
                $"  {g.Id}: 초기 {g.Initial} + 생산 {g.Produced} − 소비 {g.Consumed} − 폐기 {g.Discarded}"
                + (g.Away == 0 ? string.Empty : $" − 내보냄 {g.Away}") + $" = 보유 {g.Held}");
        }

        log.WriteLine(s.Broken.Count == 0 ? "  원장 규칙: 전부 선다" : "  원장 규칙이 깨졌다: " + string.Join(" / ", s.Broken));

        if (s.Fault is not null)
        {
            log.WriteLine($"  저장소 고장: {s.Fault}");
        }

        if (s.SnapshotFailures > 0)
        {
            log.WriteLine($"  스냅숏: {s.SnapshotFailures}번 남기지 못했다. 마지막으로 남긴 틱 {s.SnapshotTick}"
                + (s.SnapshotError is { } error ? $" · {error}" : string.Empty));
        }
    }

    private void Answer()
    {
        if (_questions.TryDequeue(out Action? question))
        {
            question();
        }
    }

    /// <summary>드라이버가 멈췄다. 남은 질문에 답하고, 뒤에 오는 것은 부른 스레드가 직접 읽는다.</summary>
    private void StopAnswering()
    {
        lock (_answering)
        {
            _closed = true;

            while (_questions.TryDequeue(out Action? question))
            {
                question();
            }
        }
    }

    /// <summary>시작한 때부터 지금까지를 이번 틱의 비용에 더한다.</summary>
    private void Charge(Cost started)
    {
        Cost now = Cost.Now;
        _cost = new Cost(_cost.Ticks + now.Ticks - started.Ticks, _cost.Bytes + now.Bytes - started.Bytes);
    }

    private void CloseTick()
    {
        _costs[_costCount++ % CostSamples] = _cost.Ticks;
        _costBytes += _cost.Bytes;
        _cost = default;
    }
}
