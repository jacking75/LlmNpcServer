using System.Collections.Immutable;
using Npc.Contracts;

namespace Npc.World;

/// <summary>주민이 지금 어디 있는가. 이동은 링크의 게임서버 쪽이 맡으므로 밖에서 묻는다.</summary>
public interface IWorldPresence
{
    /// <summary>지금 서 있는 장소.</summary>
    PoiId PlaceOf(int resident);

    /// <summary>세계에 올라와 있는가.</summary>
    bool IsPresent(int resident);
}

/// <summary>
/// 권한 판정. 명령과 틱을 받아 <see cref="WorldRecord"/> 를 만들고 그것으로만 상태를 바꾼다.
///
/// 단일 스레드다. 시각은 틱뿐이고 난수가 없다. 파일도 모른다 —
/// 만든 기록을 <see cref="Drain"/> 으로 내주면 부르는 쪽이 저장한 뒤에 결과를 알린다.
/// </summary>
public sealed partial class WorldEngine
{
    private readonly WorldDefinition _def;
    private readonly WorldState _state;
    private readonly IWorldPresence _presence;
    private readonly ZoneReach _reach;
    private readonly List<int> _trading = [];
    private List<WorldRecord> _pending = [];

    private readonly Dictionary<int, List<int>> _present = [];
    private long _presentAt = -1;

    /// <summary>엔진을 만든다. 상태를 읽어 이어 갈 수도 있다.</summary>
    public WorldEngine(WorldState state, IWorldPresence presence)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(presence);

        _state = state;
        _def = state.Definition;
        _presence = presence;
        _reach = new ZoneReach(state);
    }

    /// <summary>상태. 읽기만 한다.</summary>
    public WorldState State => _state;

    /// <summary>아직 내주지 않은 기록 수.</summary>
    public int PendingCount => _pending.Count;

    /// <summary>쌓인 기록을 넘긴다. 한 틱에 한 번 부르고, 받은 묶음이 저장의 한 트랜잭션이다.</summary>
    public IReadOnlyList<WorldRecord> Drain()
    {
        if (_pending.Count == 0)
        {
            return [];
        }

        List<WorldRecord> drained = _pending;
        _pending = [];
        return drained;
    }

    /// <summary>
    /// 새 epoch 을 연다. 처음이면 초기 재고를 넣고, 이어 가는 것이면 앞 소유자가 묶어 둔 예약을 전부 푼다 —
    /// 그 명령의 결과를 알릴 곳이 이미 없다.
    /// </summary>
    public void Open(long tick)
    {
        var postings = ImmutableArray.CreateBuilder<Posting>();
        bool fresh = _state.Seq == 0;

        if (_state.Seq > 0 && _state.Shard != Seat)
        {
            throw new InvalidOperationException($"샤드 {_state.Shard} 의 세계를 샤드 {Seat} 로 열 수 없다.");
        }

        // 나눠 맡는 세계의 처음 재고는 세계를 여는 샤드가 전부 갖는다. 나머지는 빈손으로 시작해 존을 넘겨받는다.
        if (fresh && Seat <= WorldState.FounderShard)
        {
            for (int i = 0; i < _state.Residents.Length; i++)
            {
                foreach (var slot in _def.Data.Archetypes[new ArchetypeId((ushort)_state.Residents[i].Profession)].InitialInventory)
                {
                    if (_def.GoodOf(slot.Item) is var good and >= 0)
                    {
                        Move(postings, Boundary.Initial, i, good, slot.Count);
                    }
                }
            }

            for (int a = 0; a < _def.Accounts.Length; a++)
            {
                for (int good = 0; good < _state.GoodCount; good++)
                {
                    Move(postings, Boundary.Initial, _state.DeclaredAccount(a), good, _def.Accounts[a].Stock[good]);
                }
            }

            for (int s = 0; s < _def.Sources.Length; s++)
            {
                Move(postings, Boundary.Initial, _state.SourceAccount(s), _def.Sources[s].Good, _def.Sources[s].Initial);
            }
        }

        _trading.Clear();
        Commit(new WorldRecord
        {
            Seq = _state.Seq + 1,
            Tick = tick,
            Kind = RecordKind.EpochOpened,
            Args = fresh && Seat > 0 ? [_state.Epoch + 1, Seat] : [_state.Epoch + 1],
            Postings = postings.ToImmutable(),
        });

        if (fresh)
        {
            // 첫 마감까지 기다리면 먼 마을 사람들까지 한 시간을 가까이서 돈다. 아직 아무도 움직이지 않았으니 흔들릴 것도 없다.
            ReviewTiers(tick, promoteOnly: false);
        }
    }

    /// <summary>
    /// 한 틱을 진행한다. 지난 틱에 예약한 거래를 확정하고, 닿은 짐을 내리고, 주기가 되면 경제를 마감한다.
    /// </summary>
    public void Step(long tick)
    {
        ExpireDecisions(tick);
        SettleTrades(tick);
        ReceiveShipments(tick);

        bool closing = tick % _def.PeriodTicks == 0;

        if (closing)
        {
            RunTransfers(tick);
        }

        StepCoarse(tick);

        if (closing)
        {
            ClosePeriod(tick);
            OpenDecisions(tick);
            SendShipments(tick);
            PlaceOrders(tick);
            ReviewTiers(tick, promoteOnly: false);
        }

        if (tick % _def.DayTicks == 0)
        {
            Commit(tick, RecordKind.DayClosed, args: [(int)(tick / _def.DayTicks)]);
        }
    }

    /// <summary>밖에서 넣는 충격. 이미 그 상태면 아무 일도 하지 않는다.</summary>
    /// <returns>상태가 바뀌었는가.</returns>
    public bool Shock(ShockKind kind, int target, bool on, long tick)
    {
        bool now = kind switch
        {
            ShockKind.Source => _state.IsSourceStopped(target),
            ShockKind.Route => _state.IsRouteClosed(target),
            ShockKind.Account => _state.IsAccountClosed(target),
            ShockKind.Focus => _state.IsFocused(target),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        int account = kind switch
        {
            ShockKind.Source => _state.SourceAccount(target),
            ShockKind.Route => _state.RouteAccount(target),
            ShockKind.Account => _state.DeclaredAccount(target),
            _ => -1,
        };

        // 남이 맡은 것은 그쪽이 멈춘다. 넘겨받을 때 표시도 같이 온다.
        if (now == on || (account >= 0 && !_state.Owns(account)))
        {
            return false;
        }

        Commit(tick, RecordKind.Shock, args: [(int)kind, target, on ? 1 : 0]);

        if (kind == ShockKind.Focus)
        {
            ReviewTiers(tick, promoteOnly: true);
        }

        return true;
    }

    // ── 작업 ─────────────────────────────────────────────────────

    /// <summary>
    /// 작업을 시작한다. 재료를 예약하고 실제로 할 수 있는 횟수를 돌려준다. 0 이면 거절했고 결과는 기록에 실렸다.
    /// </summary>
    public int BeginWork(int resident, uint correlation, ItemId item, int batches, long tick)
    {
        if (!_state.Owns(resident) || _state.IsClosed(resident, correlation) || _state.Open(resident)?.Correlation == correlation)
        {
            return 0;
        }

        Abandon(resident, tick);

        int good = _def.GoodOf(item);
        PoiId place = _presence.PlaceOf(resident);
        int want = Math.Max(1, batches);
        int room = _def.Household.CarryLimit - _state.StockOf(resident);
        var holds = ImmutableArray.CreateBuilder<Posting>();
        ActionFailReason reason = ActionFailReason.None;
        int source = -1;

        if (_def.RecipeFor(good) is { } recipe)
        {
            int declared = _def.AccountAt(place);
            bool shop = declared >= 0 && _def.Accounts[declared].Role == AccountRole.Workshop;
            int account = shop ? _state.DeclaredAccount(declared) : -1;

            // 재료를 전부 들고 온 몫은 자리를 따지지 않는다. 산출물만 세면 밀가루를 한가득 든 제빵사가 영영 못 굽는다.
            int carried = recipe.Inputs.Min(i => _state.Available(resident, i.Good) / i.Count);
            want = Math.Min(want, Math.Max(carried, room / Math.Max(1, recipe.Outputs.Sum(o => o.Count))));

            if (shop && _state.IsAccountClosed(declared))
            {
                reason = ActionFailReason.Rejected;
            }
            else if (want <= 0)
            {
                reason = ActionFailReason.InventoryFull;
            }
            else
            {
                foreach (GoodAmount input in recipe.Inputs)
                {
                    int supply = _state.Available(resident, input.Good)
                        + (shop ? _state.Available(account, input.Good) : 0);
                    want = Math.Min(want, supply / input.Count);
                }

                if (want <= 0)
                {
                    reason = ActionFailReason.InsufficientResource;
                }

                foreach (GoodAmount input in want > 0 ? recipe.Inputs : [])
                {
                    int need = input.Count * want;
                    int own = Math.Min(need, _state.Available(resident, input.Good));

                    if (own > 0)
                    {
                        holds.Add(new Posting(resident, input.Good, own));
                    }

                    if (need > own)
                    {
                        holds.Add(new Posting(account, input.Good, need - own));
                    }
                }
            }
        }
        else
        {
            source = SourceAt(place, good);
            want = Math.Min(want, room);

            if (source < 0)
            {
                reason = ActionFailReason.PreconditionFailed;
            }
            else if (want <= 0)
            {
                reason = ActionFailReason.InventoryFull;
            }
            else
            {
                want = Math.Min(want, _state.Available(_state.SourceAccount(source), good));

                if (want <= 0)
                {
                    reason = ActionFailReason.InsufficientResource;
                }
                else
                {
                    holds.Add(new Posting(_state.SourceAccount(source), good, want));
                }
            }
        }

        bool refused = reason != ActionFailReason.None;

        Commit(new WorldRecord
        {
            Seq = _state.Seq + 1,
            Tick = tick,
            Kind = refused ? RecordKind.WorkFailed : RecordKind.WorkReserved,
            Actor = resident,
            Place = place.Value,
            Correlation = correlation,
            Reason = (byte)reason,
            Args = [good, refused ? Math.Max(1, batches) : want, source],
            Holds = holds.ToImmutable(),
            Outbox = refused ? [Failure(resident, correlation, reason)] : [],
        });

        return refused ? 0 : want;
    }

    /// <summary>작업이 끝났다. 재료가 빠지고 산출물이 들어온다. 예약이 없으면 아무 일도 없다.</summary>
    public void FinishWork(int resident, uint correlation, long tick)
    {
        if (_state.Open(resident) is not { Kind: RecordKind.WorkReserved } op || op.Correlation != correlation)
        {
            return;
        }

        int good = op.Args[0], batches = op.Args[1];
        var postings = ImmutableArray.CreateBuilder<Posting>();

        if (op.Args[2] >= 0)
        {
            Move(postings, _state.SourceAccount(op.Args[2]), resident, good, batches);
        }
        else
        {
            foreach (Posting hold in op.Holds)
            {
                Move(postings, hold.Account, Boundary.Consumed, hold.Good, hold.Amount);
            }

            foreach (GoodAmount output in _def.RecipeFor(good)!.Outputs)
            {
                Move(postings, Boundary.Produced, resident, output.Good, output.Count * batches);
            }
        }

        var outbox = Changes(postings, resident, correlation: 0);
        outbox.Add(new Outcome(OutcomeKind.Completed, resident, correlation, good, batches, 0));

        Commit(new WorldRecord
        {
            Seq = _state.Seq + 1,
            Tick = tick,
            Kind = RecordKind.WorkSettled,
            Cause = op.Seq,
            Actor = resident,
            Place = op.Place,
            Correlation = correlation,
            Args = op.Args,
            Postings = postings.ToImmutable(),
            Outbox = outbox.ToImmutable(),
        });
    }

    /// <summary>
    /// 자리를 떠났거나 다른 일을 시작했다. 묶어 둔 것을 풀고 산출물은 없다.
    /// 확정을 기다리는 거래는 그대로 둔다 — 이미 값을 치르기로 했다.
    /// </summary>
    public void Abandon(int resident, long tick)
    {
        if (_state.Open(resident) is { Kind: RecordKind.WorkReserved } op)
        {
            Close(op, resident, tick, RecordKind.WorkFailed, (byte)ActionFailReason.Interrupted, outbox: []);
        }
        else if (_state.Open(resident) is { Kind: RecordKind.TradeReserved } trade)
        {
            Settle(resident, trade, tick);
            _trading.Remove(resident);
        }
    }

    // ── 재고 변경 명령 ───────────────────────────────────────────

    /// <summary>
    /// <c>InventoryChange</c> 를 푼다. 음수면 소비, 양수면 서 있는 자리의 역할이 사기·팔기·넣기·꺼내기를 정한다.
    /// </summary>
    public void Change(int resident, uint correlation, ItemId item, int amount, long tick)
    {
        if (!_state.Owns(resident) || _state.IsClosed(resident, correlation) || _state.Open(resident)?.Correlation == correlation)
        {
            return;
        }

        Abandon(resident, tick);

        int good = _def.GoodOf(item);

        if (amount < 0)
        {
            Consume(resident, correlation, good, -amount, tick);
            return;
        }

        int declared = _def.AccountAt(_presence.PlaceOf(resident));

        if (declared >= 0 && _def.Accounts[declared].Role == AccountRole.Workshop)
        {
            Shelve(resident, correlation, good, amount, declared, tick);
        }
        else
        {
            Trade(resident, correlation, good, amount, declared, tick);
        }
    }

    private void Consume(int resident, uint correlation, int good, int amount, long tick)
    {
        bool enough = _state.Available(resident, good) >= amount;
        var postings = ImmutableArray.CreateBuilder<Posting>();

        if (enough)
        {
            Move(postings, resident, Boundary.Consumed, good, amount);
        }

        Commit(new WorldRecord
        {
            Seq = _state.Seq + 1,
            Tick = tick,
            Kind = enough ? RecordKind.Consumed : RecordKind.ConsumeFailed,
            Actor = resident,
            Place = _presence.PlaceOf(resident).Value,
            Correlation = correlation,
            Reason = enough ? (byte)0 : (byte)ActionFailReason.InsufficientResource,
            Args = [good, amount],
            Postings = postings.ToImmutable(),
            Outbox = enough
                ? [new Outcome(OutcomeKind.Inventory, resident, correlation, good, -amount, 0)]
                : [Failure(resident, correlation, ActionFailReason.InsufficientResource)],
        });
    }

    /// <summary>자기 일터에서는 들고 있으면 넣고 없으면 꺼낸다. 명령에 방향이 실리지 않아 자리와 소지로 가른다.</summary>
    private void Shelve(int resident, uint correlation, int good, int amount, int declared, long tick)
    {
        int account = _state.DeclaredAccount(declared);
        int held = _state.Available(resident, good);
        bool deposit = held > 0;
        int moved = deposit
            ? Math.Min(Math.Min(amount, held), _def.Accounts[declared].Capacity - _state.StockOf(account))
            : Math.Min(Math.Min(amount, _state.Available(account, good)), _def.Household.CarryLimit - _state.StockOf(resident));

        ActionFailReason reason = _state.IsAccountClosed(declared) ? ActionFailReason.Rejected
            : moved > 0 ? ActionFailReason.None
            : deposit ? ActionFailReason.InventoryFull : ActionFailReason.InsufficientResource;
        var postings = ImmutableArray.CreateBuilder<Posting>();

        if (reason == ActionFailReason.None)
        {
            Move(postings, deposit ? resident : account, deposit ? account : resident, good, moved);
        }

        Commit(new WorldRecord
        {
            Seq = _state.Seq + 1,
            Tick = tick,
            Kind = RecordKind.Moved,
            Actor = resident,
            Place = _presence.PlaceOf(resident).Value,
            Correlation = correlation,
            Reason = (byte)reason,
            Args = [good, reason == ActionFailReason.None ? (deposit ? moved : -moved) : 0, declared],
            Postings = postings.ToImmutable(),
            Outbox = reason == ActionFailReason.None
                ? [new Outcome(OutcomeKind.Inventory, resident, correlation, good, deposit ? -moved : moved, 0)]
                : [Failure(resident, correlation, reason)],
        });
    }

    // ── 공통 ─────────────────────────────────────────────────────

    private int SourceAt(PoiId place, int good)
    {
        for (int s = 0; s < _def.Sources.Length; s++)
        {
            if (_def.Sources[s].Good == good && _def.Sources[s].Places.Contains(place))
            {
                return s;
            }
        }

        return -1;
    }

    private void Close(
        OpenOp op, int resident, long tick, RecordKind kind, byte reason, ImmutableArray<Outcome> outbox) =>
        Commit(new WorldRecord
        {
            Seq = _state.Seq + 1,
            Tick = tick,
            Kind = kind,
            Cause = op.Seq,
            Actor = resident,
            Place = op.Place,
            Correlation = op.Correlation,
            Reason = reason,
            Args = kind == RecordKind.TradeFailed ? [.. op.Args.AsSpan(0, 5), 0] : op.Args,
            Outbox = outbox,
        });

    private void Commit(
        long tick, RecordKind kind, ImmutableArray<int> args, ImmutableArray<Posting> postings = default,
        int place = 0, long cause = 0, ImmutableArray<Outcome> outbox = default) =>
        Commit(new WorldRecord
        {
            Seq = _state.Seq + 1,
            Tick = tick,
            Kind = kind,
            Place = place,
            Cause = cause,
            Args = args,
            Postings = postings.IsDefault ? [] : postings,
            Outbox = outbox.IsDefault ? [] : outbox,
        });

    private void Commit(WorldRecord record)
    {
        _state.Apply(record);
        _pending.Add(record);
    }

    private static Outcome Failure(int resident, uint correlation, ActionFailReason reason) =>
        new(OutcomeKind.Failed, resident, correlation, 0, 0, (byte)reason);

    private static void Move(ImmutableArray<Posting>.Builder postings, int from, int to, int good, int amount)
    {
        if (amount != 0)
        {
            postings.Add(new Posting(from, good, -amount));
            postings.Add(new Posting(to, good, amount));
        }
    }

    /// <summary>분개에서 그 주민의 재고 변화만 뽑는다.</summary>
    private static ImmutableArray<Outcome>.Builder Changes(
        ImmutableArray<Posting>.Builder postings, int resident, uint correlation)
    {
        var changes = ImmutableArray.CreateBuilder<Outcome>();

        foreach (Posting posting in postings)
        {
            if (posting.Account == resident)
            {
                changes.Add(new Outcome(OutcomeKind.Inventory, resident, correlation, posting.Good, posting.Amount, 0));
            }
        }

        return changes;
    }

    /// <summary>그 자리에 있는 주민. 번호 오름차순이고 틱마다 한 번만 센다.</summary>
    private List<int> PresentAt(PoiId place, long tick)
    {
        if (_presentAt != tick)
        {
            _presentAt = tick;

            foreach (List<int> list in _present.Values)
            {
                list.Clear();
            }

            for (int i = 0; i < _state.Residents.Length; i++)
            {
                // 다른 샤드로 넘긴 사람은 대역에서 내려가기까지 한 틱을 더 서 있다.
                if (_state.Owns(i) && _presence.IsPresent(i))
                {
                    int at = _presence.PlaceOf(i).Value;

                    if (!_present.TryGetValue(at, out List<int>? list))
                    {
                        _present[at] = list = [];
                    }

                    list.Add(i);
                }
            }
        }

        return _present.TryGetValue(place.Value, out List<int>? found) ? found : [];
    }
}
