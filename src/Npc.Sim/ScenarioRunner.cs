using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Npc.Contracts;
using Npc.Core;
using Npc.MasterData;

namespace Npc.Sim;

/// <summary>시나리오 한 줄. docs/02 §5.</summary>
/// <param name="AtTick">이 틱에 주입한다.</param>
/// <param name="Kind">주입할 이벤트. KillSwitch 면 null.</param>
/// <param name="Zone">대상 존.</param>
/// <param name="Code">RegionState / Climate / TimeOfDay 의 ordinal.</param>
/// <param name="KillSwitch">
/// 끊을 대상. 이벤트가 아니라 티어 차단 신호다.
/// <b>3종이다</b> — 시나리오 C 는 <c>T2 → T1 → PlanStore</c> 순으로 끊는다 (docs/15 §4).
/// </param>
public sealed record ScenarioStep(
    long AtTick,
    GameEventKind? Kind,
    ZoneId Zone,
    byte Code,
    KillSwitchTarget? KillSwitch,
    WorldDirective? World = null);

/// <summary>독립 세계에 넣는 지시. 이름과 대상은 맡은 쪽(<see cref="IInteractionAuthority"/>)이 푼다.</summary>
/// <param name="Name">지시 이름.</param>
/// <param name="Target">대상 id.</param>
/// <param name="On">켜는가. <c>until_tick</c> 이 있으면 그 틱에 끄는 줄이 하나 더 생긴다.</param>
public readonly record struct WorldDirective(string Name, string Target, bool On);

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

    /// <summary>빈 시나리오.</summary>
    public static ScenarioRunner Empty { get; } = new([]);

    /// <summary>jsonl 파일에서 읽는다.</summary>
    public static ScenarioRunner Load(string path, MasterDataSet data) =>
        Parse(File.ReadLines(path), data);

    /// <summary>jsonl 줄들에서 읽는다.</summary>
    public static ScenarioRunner Parse(IEnumerable<string> lines, MasterDataSet data)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(data);

        var steps = ImmutableArray.CreateBuilder<ScenarioStep>();

        foreach (string line in lines)
        {
            string text = line.Trim();

            if (text.Length == 0 || text.StartsWith("//", StringComparison.Ordinal))
            {
                continue;
            }

            using JsonDocument doc = JsonDocument.Parse(text);
            JsonElement root = doc.RootElement;

            if (!root.TryGetProperty("at_tick", out JsonElement atTick))
            {
                continue;   // _comment 줄
            }

            if (root.TryGetProperty("world", out JsonElement directive))
            {
                string name = directive.GetString()!;
                string target = root.GetProperty("target").GetString()!;

                steps.Add(new ScenarioStep(
                    atTick.GetInt64(), null, default, 0, null, new WorldDirective(name, target, On: true)));

                if (root.TryGetProperty("until_tick", out JsonElement until))
                {
                    steps.Add(new ScenarioStep(
                        until.GetInt64(), null, default, 0, null, new WorldDirective(name, target, On: false)));
                }

                continue;
            }

            steps.Add(ParseStep(root, atTick.GetInt64(), data));
        }

        // 틱 오름차순, 같은 틱이면 파일 순서. 순서가 결정론이어야 리플레이가 일치한다.
        ImmutableArray<ScenarioStep> ordered = [.. steps.ToImmutable()
            .Select((s, i) => (Step: s, Index: i))
            .OrderBy(x => x.Step.AtTick)
            .ThenBy(x => x.Index)
            .Select(x => x.Step)];

        return new ScenarioRunner(ordered);
    }

    /// <summary>이미 지난 틱의 줄을 건너뛴다. 되살린 회차가 같은 사건을 두 번 넣지 않게 한다.</summary>
    public void SkipTo(Tick tick)
    {
        while (_next < _steps.Length && _steps[_next].AtTick <= tick.Value && tick.Value > 0)
        {
            _next++;
        }
    }

    /// <summary>이 틱에 예약된 것을 전부 주입한다.</summary>
    public void Tick(Tick now, SimWorld world)
    {
        ArgumentNullException.ThrowIfNull(world);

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

    private static ScenarioStep ParseStep(JsonElement root, long atTick, MasterDataSet data)
    {
        string name = root.GetProperty("event").GetString()!;

        if (string.Equals(name, "KillSwitch", StringComparison.Ordinal))
        {
            string? target = root.TryGetProperty("target", out JsonElement element)
                ? element.GetString()
                : null;

            // 오타를 조용히 넘기면 안 끊긴 채로 시나리오 C 가 통과한다 — 게이트가 거짓이 된다.
            if (!KillSwitchState.TryParse(target, out KillSwitchTarget parsed))
            {
                throw new InvalidDataException(
                    $"시나리오: 모르는 KillSwitch 대상 '{target}'. {KillSwitchState.TargetNames} 중 하나다.");
            }

            return new ScenarioStep(atTick, null, default, 0, parsed);
        }

        if (!Enum.TryParse(name, out GameEventKind kind))
        {
            throw new InvalidDataException($"시나리오: 모르는 이벤트 '{name}'.");
        }

        ZoneId zone = default;
        if (root.TryGetProperty("zone", out JsonElement zoneElement))
        {
            string zoneId = zoneElement.GetString()!;

            if (!data.Zones.TryGet(zoneId, out ZoneDef def))
            {
                throw new InvalidDataException($"시나리오: zones.json 에 없는 존 '{zoneId}'.");
            }

            zone = def.Code;
        }

        byte code = 0;
        if (root.TryGetProperty("code", out JsonElement codeElement))
        {
            code = ParseCode(kind, codeElement);
        }

        return new ScenarioStep(atTick, kind, zone, code, null);
    }

    /// <summary>code 는 이벤트 종류에 따라 다른 열거형이다 (docs/02 §3.3).</summary>
    private static byte ParseCode(GameEventKind kind, JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Number)
        {
            return element.GetByte();
        }

        string text = element.GetString()!;

        return kind switch
        {
            GameEventKind.ZoneStateChanged when Enum.TryParse(text, out RegionState state) => (byte)state,
            GameEventKind.WeatherChanged when Enum.TryParse(text, out Climate climate) => (byte)climate,
            GameEventKind.GameTimeChanged when Enum.TryParse(text, out TimeOfDay time) => (byte)time,
            _ => byte.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out byte raw)
                ? raw
                : throw new InvalidDataException($"시나리오: {kind} 의 code '{text}' 를 모른다."),
        };
    }
}
