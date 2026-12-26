using System.Text.Json.Serialization;
using Npc.Contracts;
using Npc.Core;
using Npc.MasterData.Scenarios;

namespace Npc.WorldSpec.Runs;

/// <summary>말한 것을 얼마나 믿을 수 있는가. <b>퍼센트를 쓰지 않는다.</b></summary>
[JsonConverter(typeof(CertaintyConverter))]
public enum Certainty
{
    /// <summary>모른다. 이유를 지어내지 않는다.</summary>
    Unknown,

    /// <summary>기록에 있다.</summary>
    Confirmed,

    /// <summary>기록에는 없고 정의에서 따라 나온다.</summary>
    Assumed,

    /// <summary>엔진이 다루지 않는 것이다.</summary>
    Unsupported,
}

/// <summary><c>"confirmed"</c> 처럼 소문자로 쓴다.</summary>
public sealed class CertaintyConverter() :
    JsonStringEnumConverter<Certainty>(System.Text.Json.JsonNamingPolicy.CamelCase, allowIntegerValues: false);

/// <summary>원인.</summary>
/// <param name="Kind">이름. 시나리오의 조건(<c>ClosePlace</c>)이나 이벤트 종류다. 모르면 <c>unknown</c>.</param>
/// <param name="Detail">사람용 한 문장.</param>
/// <param name="Certainty">확실성.</param>
/// <param name="Sequence">근거 이벤트의 시퀀스.</param>
/// <param name="Scenario">근거 시나리오 줄.</param>
public sealed record RunCause(
    string Kind, string Detail, Certainty Certainty, long? Sequence = null, string? Scenario = null)
{
    /// <summary>이름이 붙지 않은 원인.</summary>
    public const string UnknownKind = "unknown";

    /// <summary>설명할 수 없다. 왜 못 하는지는 말한다.</summary>
    public static RunCause Unexplained(string why) =>
        new(UnknownKind, $"설명 불가 — {why}", Certainty.Unknown);
}

/// <summary>
/// 회차 기록에서 원인을 찾는다. <b>기록에 있는 것만 원인이라고 한다</b> — 시기가 비슷하다는 것은 근거가 아니다.
/// </summary>
public sealed class RunEvidence
{
    private readonly Dictionary<uint, (LinkRow Command, ushort At)> _commands = [];
    private readonly Dictionary<long, LinkRow> _events = [];

    /// <summary>기록을 한 번 훑는다.</summary>
    public RunEvidence(RunRecord run)
    {
        ArgumentNullException.ThrowIfNull(run);
        Run = run;

        var at = new Dictionary<int, ushort>();

        foreach (LinkRow row in run.Link.Rows)
        {
            if (row.IsCommand)
            {
                _commands[row.Correlation] = (row, at.GetValueOrDefault(row.Npc));
                continue;
            }

            _events[row.Sequence] = row;

            if (row.Poi != 0 && (row.Is(GameEventKind.NpcSpawned) || row.Is(GameEventKind.NpcArrived)))
            {
                at[row.Npc] = row.Poi;
            }
        }
    }

    /// <summary>회차.</summary>
    public RunRecord Run { get; }

    /// <summary>상관 ID 로 명령을 찾는다.</summary>
    public LinkRow? CommandOf(uint correlation) =>
        _commands.TryGetValue(correlation, out (LinkRow Command, ushort At) found) ? found.Command : null;

    /// <summary>시퀀스로 이벤트를 찾는다.</summary>
    public LinkRow? EventOf(long sequence) => _events.TryGetValue(sequence, out LinkRow row) ? row : null;

    /// <summary>줄의 장소. 실패 이벤트에는 장소가 없으므로 그 명령이 향하던 곳을 쓴다.</summary>
    public ushort PlaceOf(LinkRow row) =>
        row.Poi != 0 || row.IsCommand ? row.Poi : CommandOf(row.Correlation)?.Poi ?? 0;

    /// <summary>
    /// 이 이벤트를 일으킨 시나리오의 줄. 시나리오가 일으킨 것이 아니면 null 이다.
    /// </summary>
    public RunCause? ScenarioCauseOf(LinkRow row)
    {
        foreach (ScenarioStep step in Run.Scenario.Steps)
        {
            if (step.Sim is { } sim)
            {
                if (row.Is(GameEventKind.NpcActionFailed)
                    && _commands.TryGetValue(row.Correlation, out (LinkRow Command, ushort At) sent)
                    && sim.Refuses(
                        (NpcCommandKind)sent.Command.Kind, new PoiId(sent.Command.Poi), new PoiId(sent.At),
                        sent.Command.Tick) == (ActionFailReason)row.Code)
                {
                    return new RunCause(
                        sim.Kind.ToString(), Describe(sim), Certainty.Confirmed, row.Sequence, sim.Text);
                }
            }
            else if (step.Kind is { } kind
                && row.Is(kind)
                && row.Npc == 0
                && row.Tick == step.AtTick
                && row.Zone == step.Zone.Value
                && row.Code == step.Code)
            {
                return new RunCause(
                    kind.ToString(), $"시나리오가 {step.AtTick}틱에 {FactOf(row)} 을 넣었다", Certainty.Confirmed, row.Sequence);
            }
        }

        return null;
    }

    /// <summary>이벤트가 알린 사실. <c>RegionState=War</c> 처럼 쓴다.</summary>
    public string FactOf(LinkRow row) => (GameEventKind)row.Kind switch
    {
        GameEventKind.ZoneStateChanged => $"RegionState={(RegionState)row.Code}",
        GameEventKind.WeatherChanged => $"Climate={(Climate)row.Code}",
        GameEventKind.GameTimeChanged => $"TimeOfDay={(TimeOfDay)row.Code}",
        GameEventKind.NpcActionFailed => $"NpcActionFailed={(ActionFailReason)row.Code}",
        GameEventKind kind => kind.ToString(),
    };

    private static string Describe(ScenarioSim sim)
    {
        string window = sim.UntilTick == long.MaxValue
            ? $"{sim.AtTick}틱부터"
            : $"{sim.AtTick}틱부터 {sim.UntilTick}틱 앞까지";

        return sim.Kind switch
        {
            ScenarioSimKind.ClosePlace => $"시나리오가 {window} 장소를 닫았다",
            ScenarioSimKind.BlockRoute => $"시나리오가 {window} 길을 막았다",
            _ => $"시나리오가 {window} {sim.Command} 를 {sim.Reason} 로 실패시켰다",
        };
    }
}
