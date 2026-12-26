using System.Collections.Immutable;
using Npc.Contracts;
using Npc.Core;
using Npc.MasterData;
using Npc.MasterData.Scenarios;

namespace Npc.Sim;

/// <summary>
/// 시나리오 스크립트 주입기. docs/02 §5.
///
/// jsonl 의 <c>at_tick</c> 에 이벤트를 밀어넣는다. 공성·재해·킬스위치가 이걸로 온다.
/// <b>±0틱</b>에 정확히 발생해야 한다 — 시나리오 A/B/C 의 재현성이 여기 달려 있다.
///
/// KillSwitch 는 이벤트가 아니다. 티어를 끊는 신호이고, <see cref="Switches"/> 에 세운다 —
/// 티어 라우터(<c>TieredPlanCompiler</c>)와 플랜 스토어가 그 상태를 읽는다 (docs/15 §4).
/// 발생 순서는 <see cref="KillSwitchesFired"/> 에 따로 남긴다.
/// </summary>
public sealed class ScenarioRunner
{
    private readonly ImmutableArray<ScenarioStep> _steps;
    private readonly List<KillSwitchTarget> _killSwitches = [];
    private readonly List<ScenarioSim> _carried = [];
    private int _next;

    private ScenarioRunner(ImmutableArray<ScenarioStep> steps) => _steps = steps;

    /// <summary>틱 오름차순으로 정렬된 스텝.</summary>
    public ImmutableArray<ScenarioStep> Steps => _steps;

    /// <summary>주입한 이벤트 수.</summary>
    public int Injected { get; private set; }

    /// <summary>
    /// 끊긴 것들. 호스트가 이 인스턴스를 티어 라우터·플랜 스토어에 물려 준다 —
    /// 발생 목록만 남기면 "끊었다고 적어 두고 실제로는 계속 도는" 상태를 못 잡는다.
    /// </summary>
    public KillSwitchState Switches { get; } = new();

    /// <summary>발생한 킬스위치 대상. 발생 순서대로.</summary>
    public IReadOnlyList<KillSwitchTarget> KillSwitchesFired => _killSwitches;

    /// <summary>남은 스텝이 있는가.</summary>
    public bool HasMore => _next < _steps.Length;

    /// <summary>
    /// 빈 시나리오를 새로 만든다. <b>나눠 쓰는 하나를 두지 않는다</b> — 줄이 없어도 킬스위치와 이어받은 조건은
    /// 회차의 상태다. 한 프로세스의 두 호스트가 나눠 쓰면 한쪽의 차단이 옆까지 끊고, 틱이 겹치면 던진다.
    /// </summary>
    public static ScenarioRunner CreateEmpty() => new([]);

    /// <summary>jsonl 파일에서 읽는다.</summary>
    public static ScenarioRunner Load(string path, MasterDataSet data) =>
        Parse(File.ReadLines(path), data);

    /// <summary>
    /// jsonl 줄들에서 읽는다. 기대 줄은 형식만 검사하고 넘긴다 — 판정은 회차가 끝난 뒤
    /// <c>npc world test</c> 가 기록에서 한다.
    /// </summary>
    public static ScenarioRunner Parse(IEnumerable<string> lines, MasterDataSet data)
    {
        return new ScenarioRunner(ScenarioScript.Parse(lines, data).Steps);
    }

    /// <summary>이미 지난 틱의 줄을 건너뛴다. 되살린 회차가 같은 사건을 두 번 넣지 않게 한다.</summary>
    public void SkipTo(Tick tick)
    {
        while (_next < _steps.Length && _steps[_next].AtTick <= tick.Value && tick.Value > 0)
        {
            // 조건은 구간 동안 이어진다. 버리면 닫아 둔 시장이 되살린 회차에서 조용히 열린다.
            if (_steps[_next].Sim is { } sim)
            {
                _carried.Add(sim);
            }

            _next++;
        }
    }

    /// <summary>이 틱에 예약된 것을 전부 주입한다.</summary>
    public void Tick(Tick now, SimWorld world)
    {
        ArgumentNullException.ThrowIfNull(world);

        foreach (ScenarioSim carried in _carried)
        {
            world.Impose(carried);
        }

        _carried.Clear();

        while (_next < _steps.Length && _steps[_next].AtTick <= now.Value)
        {
            ScenarioStep step = _steps[_next++];

            if (step.KillSwitch is { } target)
            {
                _killSwitches.Add(target);
                Switches.Fire(target);
                continue;
            }

            if (step.World is { } directive)
            {
                // 조용히 넘기면 공급을 끊은 적 없는 회차가 "끊어도 멀쩡하다" 로 읽힌다.
                (world.Authority ?? throw new InvalidOperationException(
                        $"시나리오의 세계 지시 '{directive.Name}' 는 독립 세계(--world)에서만 쓴다."))
                    .Direct(directive.Name, directive.Target, directive.On, now);

                Injected++;
                continue;
            }

            if (step.Sim is { } sim)
            {
                world.Impose(sim);
                continue;
            }

            if (step.Kind is not { } kind)
            {
                continue;
            }

            world.Emit(new GameEvent
            {
                Kind = kind,
                Sequence = 0,
                OccurredAt = now,
                Zone = step.Zone,
                Code = step.Code,
            });

            Injected++;
        }
    }
}
