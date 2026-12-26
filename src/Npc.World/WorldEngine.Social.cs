using System.Collections.Immutable;
using Npc.Core.Plan;

namespace Npc.World;

/// <summary>대화·도움·목표. 상대는 언제나 같은 자리에 실제로 있는 주민이다.</summary>
public sealed partial class WorldEngine
{
    /// <summary>
    /// 말을 건다. 같은 자리에 그 직업의 주민이 없으면 일어난 일이 아니므로 아무것도 적지 않는다.
    /// </summary>
    /// <param name="resident">거는 주민.</param>
    /// <param name="profession">찾는 직업. 음수면 아무나.</param>
    /// <param name="tick">틱.</param>
    /// <returns>대화가 일어났는가.</returns>
    public bool Talk(int resident, int profession, long tick)
    {
        if (!_def.Social || !_state.Owns(resident))
        {
            return false;
        }

        long cooldown = _def.SocialRules.TalkCooldownHours * _def.DayTicks / 24;
        int best = -1;
        (int Affinity, uint Order) rank = default;

        foreach (int other in PresentAt(_presence.PlaceOf(resident), tick))
        {
            if (other == resident || (profession >= 0 && _state.Residents[other].Profession != profession))
            {
                continue;
            }

            int affinity = 0;

            if (_state.TryRelation(resident, other, out Relation relation))
            {
                if (relation.LastTalkTick != 0 && tick - relation.LastTalkTick < cooldown)
                {
                    continue;
                }

                affinity = relation.Affinity;
            }

            // 가까운 사이가 먼저다. 모르는 사이끼리는 해시로 갈라 한 사람에게 몰리지 않게 한다.
            var candidate = (affinity, PlanHash.Mix(resident, other));

            if (best < 0 || candidate.CompareTo(rank) > 0)
            {
                (best, rank) = (other, candidate);
            }
        }

        if (best < 0)
        {
            return false;
        }

        Commit(new WorldRecord
        {
            Seq = _state.Seq + 1,
            Tick = tick,
            Kind = RecordKind.Talked,
            Actor = resident,
            Subject = best,
            Place = _presence.PlaceOf(resident).Value,
        });

        return true;
    }

    /// <summary>한 주민과 닿은 관계·기억을 지운다.</summary>
    public void Forget(int resident, long tick) => Commit(new WorldRecord
    {
        Seq = _state.Seq + 1,
        Tick = tick,
        Kind = RecordKind.Forgotten,
        Actor = resident,
    });

    /// <summary>
    /// 굶주린 주민을 도울 사람. 같은 자리에 있고, 그 사람이 이쪽을 충분히 좋아하고, 나눠도 자기 몫이 남아야 한다.
    /// </summary>
    private int FriendWithFood(int resident, long tick, out int food)
    {
        food = -1;

        if (!_def.Social || _state.Urgency(resident, tick) < _def.Decisions.RationUrgency || FoodOf(resident) >= 0)
        {
            return -1;
        }

        int best = -1, affinity = _def.SocialRules.HelpThreshold - 1;

        foreach (int other in PresentAt(_presence.PlaceOf(resident), tick))
        {
            if (other != resident && _state.Affinity(other, resident) > affinity && Spare(other) is var spare and >= 0)
            {
                (best, affinity, food) = (other, _state.Affinity(other, resident), spare);
            }
        }

        return best;
    }

    private void Help(int giver, int receiver, uint correlation, long cause, long tick)
    {
        int food = Spare(giver);
        var postings = ImmutableArray.CreateBuilder<Posting>(2);
        Move(postings, giver, receiver, food, 1);

        Commit(new WorldRecord
        {
            Seq = _state.Seq + 1,
            Tick = tick,
            Kind = RecordKind.Helped,
            Cause = cause,
            Actor = giver,
            Subject = receiver,
            Place = _presence.PlaceOf(receiver).Value,
            Args = [food, 1],
            Postings = postings.ToImmutable(),
            Outbox =
            [
                new Outcome(OutcomeKind.Inventory, giver, 0, food, -1, 0),
                new Outcome(OutcomeKind.Inventory, receiver, correlation, food, 1, 0),
            ],
        });
    }

    /// <summary>들고 있는 첫 먹을 것. 없으면 -1.</summary>
    private int FoodOf(int account)
    {
        for (int good = 1; good < _state.GoodCount; good++)
        {
            if (_def.IsFood(good) && _state.Available(account, good) > 0)
            {
                return good;
            }
        }

        return -1;
    }

    /// <summary>하나를 나눠도 하나가 남는 먹을 것. 없으면 -1.</summary>
    private int Spare(int resident)
    {
        for (int good = 1; good < _state.GoodCount; good++)
        {
            if (_def.IsFood(good) && _state.Available(resident, good) >= 2)
            {
                return good;
            }
        }

        return -1;
    }

    /// <summary>목표를 다시 정한다. 바뀐 것만 적는다.</summary>
    private int ReviewGoals(long tick, long period, ImmutableArray<int>.Builder args)
    {
        int cheapest = CheapestFood();
        int changed = 0;

        for (int i = 0; i < _state.Residents.Length; i++)
        {
            // 가까운 존은 한 번 걸러 보고, 먼 존은 개체의 목표를 두지 않는다.
            if (!_state.Owns(i) || _state.TierOf(i) > Fidelity.Local || (_state.TierOf(i) == Fidelity.Local && (period & 1) != 0))
            {
                continue;
            }

            int urgency = _state.Urgency(i, tick);
            Goal goal = urgency < _def.Decisions.RationUrgency || FoodOf(i) >= 0 ? Goal.Routine
                : cheapest > 0 && _state.Available(i, WorldDefinition.Currency) < cheapest ? Goal.EarnCoins
                : Goal.FindFood;

            if (goal != _state.GoalOf(i))
            {
                args.AddRange(i, (int)goal, urgency);
                changed++;

                if (AsksForProposals && goal != Goal.Routine && _state.TierOf(i) == Fidelity.Active)
                {
                    _wanting.Add((urgency, i));
                }
            }
        }

        return changed;
    }

    /// <summary>지금 살 수 있는 먹을 것의 최저가. 어디에도 없으면 0.</summary>
    private int CheapestFood()
    {
        int cheapest = 0;

        for (int m = 0; m < _def.Markets.Length; m++)
        {
            MarketGoodDef market = _def.Markets[m];

            if (_def.IsFood(market.Good) && _state.Available(_state.DeclaredAccount(market.Account), market.Good) > 0
                && (cheapest == 0 || _state.Price(m) < cheapest))
            {
                cheapest = _state.Price(m);
            }
        }

        return cheapest;
    }
}
