using Npc.World;

namespace Npc.Tests.World;

/// <summary>
/// V2-602 — 존 분할과 소유권 이전. 어느 순간에 죽어도, 편지가 겹치거나 뒤집히거나 사라져도
/// 존·주민·통화·재고가 정확히 한 곳에 있다.
/// </summary>
public sealed class WorldShardTests
{
    /// <summary>본 시험과 대조군이 같이 도는 씨앗. 이 묶음에서 깨진 규칙이 하나도 빠짐없이 잡혀야 본 시험의 통과가 뜻을 갖는다.</summary>
    private const int Seeds = 8;

    [Theory]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public void HandoffsUnderFaults_NeverDuplicateOrLose(int shards, bool coarse)
    {
        (int handoffs, int crossings, int goods, int crashes) = (0, 0, 0, 0);

        for (int seed = 1; seed <= Seeds; seed++)
        {
            var town = new ShardedTown(shards, seed, coarse: coarse);

            Assert.Empty(Run(town));
            (handoffs, crossings) = (handoffs + town.Handoffs, crossings + town.Crossings);
            (goods, crashes) = (goods + town.Goods, crashes + town.Crashes);
        }

        // 시험이 실제로 겪었는가. 아무것도 건너지 않으면 위의 단언은 거저 통과한다.
        Assert.True(
            handoffs > 50 && crossings > 500 && goods > 100 && crashes > 100,
            $"이전 {handoffs} · 사람 {crossings} · 짐 {goods} · 죽음 {crashes}");
    }

    /// <summary>대조군. 규칙을 하나씩 빼면 위의 검사가 실제로 잡는다.</summary>
    [Theory]
    [InlineData(nameof(Sabotage.SendBeforeDurable))]
    [InlineData(nameof(Sabotage.AcknowledgeBeforeDurable))]
    [InlineData(nameof(Sabotage.IgnoreNumbers))]
    public void BrokenRule_IsCaught(string rule)
    {
        var broken = new List<string>();

        for (int seed = 1; seed <= Seeds && broken.Count == 0; seed++)
        {
            broken.AddRange(Run(new ShardedTown(2, seed, sabotage: Enum.Parse<Sabotage>(rule))));
        }

        Assert.NotEmpty(broken);
    }

    /// <summary>존을 넘긴 뒤에 옛 소유자가 그 존에 쓰면 원장이 적용하지 않는다. 상태도 그대로다.</summary>
    [Fact]
    public void LateWriteByOldOwner_IsRefused()
    {
        var town = new ShardedTown(2, seed: 1);
        ShardedTown.Node old = town.Shards[0];
        int account = Enumerable.Range(0, town.Def.Accounts.Length).Select(old.State.DeclaredAccount)
            .First(a => old.State.Balance(a, WorldDefinition.Currency) > 0);
        var late = new WorldRecord
        {
            Seq = old.State.Seq + 1,
            Tick = old.Tick,
            Kind = RecordKind.Moved,
            Postings =
            [
                new Posting(account, WorldDefinition.Currency, -1),
                new Posting(Boundary.Discarded, WorldDefinition.Currency, 1),
            ],
        };

        // 대조: 넘기기 전이라면 받아들여지는 기록이다. 거절의 까닭이 소유권뿐이다.
        WorldState.Load(town.Def, Town.People(60), old.State.Save()).Apply(late);

        Assert.True(old.Engine.Release(old.State.ZoneOf(account), 2, old.Tick));

        string before = old.State.Hash();
        Assert.Throws<WorldInvariantException>(() => old.State.Apply(late with { Seq = old.State.Seq + 1 }));
        Assert.Equal(before, old.State.Hash());
    }

    /// <summary>제안을 기다리던 주민이 떠나면 요청도 닫힌다. 남으면 뒤늦은 답이 이 샤드에 없는 사람에게 플랜을 준다.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ResidentWaitingForAProposal_LeavesNothingOpen(bool withTheZone)
    {
        var town = new ShardedTown(2, seed: 1) { Trouble = 0, CrashOneIn = 0 };
        ShardedTown.Node old = town.Shards[0];

        // 가진 것을 다 먹이고 일을 시키지 않으면, 배고파진 주민이 묻기 시작한다.
        for (int who = 0; who < old.State.Residents.Length; who++)
        {
            foreach (int food in Enumerable.Range(0, town.Def.Goods.Length).Where(town.Def.IsFood))
            {
                old.Engine.Change(who, ++old.Correlation[who], town.Def.Goods[food], -old.State.Balance(who, food), old.Tick);
            }
        }

        for (int i = 0; i < 1_000 && old.State.Decisions.Count == 0; i++)
        {
            town.Step(act: false);
        }

        OpenDecision asked = old.State.Decisions[0];
        int home = old.State.ZoneOf(asked.Resident), gone = withTheZone ? home : town.Zones.First(z => z != home);
        Assert.True(old.Engine.Release(gone, 2, old.Tick));

        if (!withTheZone)
        {
            Assert.Contains(old.State.Decisions, d => d.RequestId == asked.RequestId);
            Assert.True(old.Engine.Depart(asked.Resident, Town.Data.Pois.Pois.First(p => p.Zone.Value == gone).Code, old.Tick));
        }

        Assert.Null(old.Engine.Propose(asked.RequestId, DecisionWhy.None, old.Tick));
        Assert.Contains(
            old.Engine.Drain(),
            r => r.Kind == RecordKind.DecisionClosed && r.Cause == asked.Seq && r.Reason == (byte)DecisionWhy.Gone);
    }

    /// <summary>같은 폴더의 사본이 둘 돌면, 먼저 이어받은 쪽만 남고 다른 쪽은 스스로 멈춘다.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    public void TwoOwnersOfOneShard_OnlyOneSurvives(int newerBy)
    {
        ShardedTown town = Quiet();
        ShardedTown.Node peer = town.Shards[0], real = town.Shards[1];
        ShardPort first = Copy(town, real, real.Durable, 100), second = Copy(town, real, real.Durable, 200);

        first.Commit(Opened(real.State.Epoch + 1));
        second.Commit(Opened(real.State.Epoch + 1 + newerBy));

        Assert.Equal(ShardVerdict.Ok, Exchange(second, peer.Port));
        Assert.Equal(ShardVerdict.Lost, Exchange(first, peer.Port));
        Assert.NotNull(first.Fault);
        Assert.Null(second.Fault);
        Assert.Null(peer.Port.Fault);
    }

    /// <summary>
    /// 사본 둘이 같은 epoch 으로 서고, 상대가 재기동해 누구를 만났는지 기억이 없을 때 낡은 쪽이 먼저 말을 건다.
    /// 상대는 저널에 남은 것만으로 가려야 한다.
    /// </summary>
    [Fact]
    public void StaleTwin_IsRefusedAfterPeerRestart()
    {
        ShardedTown town = Quiet();
        ShardedTown.Node peer = town.Shards[0], real = town.Shards[1];
        WorldRecord[] copied = [.. real.Durable];

        Assert.True(real.Engine.Release(town.Zones[1], 1, real.Tick));
        town.Settle();
        Assert.True(peer.State.OwnsZone(town.Zones[1]));
        peer.Restart();
        peer.Step();
        peer.Step();

        ShardPort twin = Copy(town, real, copied, 100);
        twin.Commit(Opened(real.State.Epoch));

        Assert.Equal(ShardVerdict.Lost, Exchange(twin, peer.Port));
        Assert.Equal(ShardVerdict.Ok, Exchange(real.Port, peer.Port));
        Assert.Null(real.Port.Fault);
    }

    /// <summary>확정했던 기록을 잃은 폴더(옛 백업)로 서면, 그 샤드가 멈추고 멀쩡한 상대는 계속 간다.</summary>
    [Fact]
    public void FolderThatLostRecords_StopsItself()
    {
        ShardedTown town = Quiet();
        ShardedTown.Node peer = town.Shards[0], real = town.Shards[1];
        int cut = real.Durable.FindLastIndex(r => r.Kind == RecordKind.Received);

        Assert.True(cut > 0, "받은 것이 없으면 잃을 것도 없다");

        ShardPort old = Copy(town, real, real.Durable.Take(cut), 100);
        old.Commit(Opened(real.State.Epoch + 1));

        Assert.Equal(ShardVerdict.Lost, Exchange(old, peer.Port));
        Assert.NotNull(old.Fault);
        Assert.Null(peer.Port.Fault);
    }

    /// <summary>첫 인사가 늦는 사이에 상대의 편지로 세계가 열렸다. 뒤늦은 거절이 멀쩡한 샤드를 멈추지 않는다.</summary>
    [Fact]
    public void LateGreeting_DoesNotStopAnOpenShard()
    {
        ShardedTown.Node peer = new ShardedTown(2, seed: 1).Shards[0];
        var fresh = new ShardPort("town", 2, 100, new WorldState(peer.State.Definition, Town.People(60)), [], [1]);
        ShardLetter greeting = fresh.LetterTo(1)!;

        Assert.Equal(ShardVerdict.Ok, fresh.Accept(peer.Port.LetterTo(2)!));
        fresh.Commit(Opened(1));
        Assert.Equal(ShardVerdict.Ok, Exchange(fresh, peer.Port));

        ShardVerdict late = peer.Port.Accept(greeting);
        Assert.Equal(ShardVerdict.Stale, late);
        fresh.AcceptReply(greeting, late, null);
        Assert.Null(fresh.Fault);
    }

    /// <summary>존 하나를 넘기고 다 닿은 두 샤드.</summary>
    private static ShardedTown Quiet()
    {
        var town = new ShardedTown(2, seed: 1);
        Assert.True(town.Shards[0].Engine.Release(town.Zones[1], 2, town.Shards[0].Tick));
        town.Settle();
        Assert.True(town.Shards[1].State.OwnsZone(town.Zones[1]));
        return town;
    }

    private static ShardPort Copy(ShardedTown town, ShardedTown.Node of, IEnumerable<WorldRecord> journal, int stamp)
    {
        var state = new WorldState(town.Def, Town.People(60));
        WorldRecord[] records = [.. journal];

        foreach (WorldRecord record in records)
        {
            state.Apply(record);
        }

        return new ShardPort("town", of.Number, stamp, state, records.Where(r => r.Kind == RecordKind.Sent), [1]);
    }

    private static WorldRecord Opened(int epoch) => new() { Seq = 1, Tick = 0, Kind = RecordKind.EpochOpened, Args = [epoch] };

    private static ShardVerdict Exchange(ShardPort asking, ShardPort answering)
    {
        ShardLetter letter = asking.LetterTo(1)!;
        ShardVerdict verdict = answering.Accept(letter);
        return asking.AcceptReply(letter, verdict, answering.LetterTo(letter.From, reply: true));
    }

    private static List<string> Run(ShardedTown town)
    {
        try
        {
            for (int i = 0; i < 600; i++)
            {
                town.Step();

                if (i % 20 == 0 && town.Audit() is { Count: > 0 } broken)
                {
                    return [.. broken];
                }
            }

            IReadOnlyList<string> lost = town.Settle();
            return [.. lost, .. town.Audit(), .. town.Shards.Select(s => s.Port.Fault).OfType<string>()];
        }
        catch (WorldInvariantException e)
        {
            return [e.Message];
        }
    }
}
