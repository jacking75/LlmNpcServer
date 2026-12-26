using System.Collections.Immutable;
using System.Text.Json.Nodes;
using Npc.MasterData.Scenarios;

namespace Npc.WorldSpec.Runs;

/// <summary>
/// 두 회차에서 하나만 다른 세계 지시. 길을 끊거나 공급을 멈추는 줄은 이벤트를 남기지 않으므로 기록만으로는 원인을 못 댄다.
///
/// 두 회차의 조건이 전부 같고 시나리오에서 다른 것이 이 지시 <b>하나뿐</b>이면, 같은 입력에서 같은 결과가 나오므로 그 뒤의
/// 차이는 여기서 왔다. 둘 이상 다르면 어느 것 때문인지 가를 수 없어 말하지 않는다.
/// </summary>
/// <param name="Directive">지시의 이름.</param>
/// <param name="Target">대상.</param>
/// <param name="AtTick">시작한 틱.</param>
/// <param name="UntilTick">되돌린 틱. 끝까지 갔으면 null.</param>
/// <param name="Line">시나리오의 줄.</param>
public sealed record RunShock(string Directive, string Target, long AtTick, long? UntilTick, string? Line)
{
    /// <summary>찾는다. 하나가 아니거나, 다시 돌리면 달라질 수 있는 회차가 끼면 null.</summary>
    public static RunShock? Between(RunRecord left, RunRecord right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);

        // 같은 입력이 같은 결과를 내지 않으면 남은 차이가 이 지시에서 왔다고 할 수 없다.
        if (!left.Manifest.Reproducible || !right.Manifest.Reproducible)
        {
            return null;
        }

        HashSet<object> a = [.. left.Scenario.Steps.Select(Key)];
        HashSet<object> b = [.. right.Scenario.Steps.Select(Key)];
        ScenarioStep[] only =
        [
            .. left.Scenario.Steps.Where(s => !b.Contains(Key(s))),
            .. right.Scenario.Steps.Where(s => !a.Contains(Key(s))),
        ];

        if (only.Length == 0
            || only.Any(s => s.World is null)
            || only.Select(s => (s.World!.Value.Name, s.World.Value.Target)).Distinct().Count() != 1
            || only.Count(s => s.World!.Value.On) != 1)
        {
            return null;
        }

        ScenarioStep start = only.Single(s => s.World!.Value.On);
        WorldDirective directive = start.World!.Value;

        return new RunShock(
            directive.Name, directive.Target, start.AtTick, only.FirstOrDefault(s => !s.World!.Value.On)?.AtTick,
            LineOf(left, directive, start.AtTick) ?? LineOf(right, directive, start.AtTick));

        // 조건(sim)은 안에 목록을 들고 있어 값으로 견줘지지 않는다. 적은 줄로 견준다.
        static object Key(ScenarioStep s) => (s.AtTick, s.Kind, s.Zone, s.Code, s.KillSwitch, s.Sim?.Text, s.World);
    }

    /// <summary>이 틱에 갈라진 까닭. 지시보다 먼저 갈라졌으면 이것 때문이 아니다.</summary>
    /// <param name="tick">갈라진 틱.</param>
    public RunCause? CauseOf(long tick) => tick < AtTick
        ? null
        : new RunCause(
            Directive,
            $"시나리오가 {AtTick}틱부터 {(UntilTick is { } until ? $"{until}틱 앞까지 " : string.Empty)}{Text} "
            + "두 회차에서 다른 조건은 이것뿐이다",
            Certainty.Assumed,
            Scenario: Line);

    private string Text => Directive switch
    {
        "CloseRoute" => $"운송로 {Target} 를 막았다.",
        "StopSource" => $"공급원 {Target} 를 멈췄다.",
        "CloseAccount" => $"{Target} 를 닫았다.",
        _ => $"{Directive}({Target}) 를 걸었다.",
    };

    private static string? LineOf(RunRecord run, WorldDirective directive, long tick)
    {
        string path = Path.Combine(run.Folder, RunFiles.Scenario);

        return !File.Exists(path)
            ? null
            : File.ReadLines(path).FirstOrDefault(line => line.Length > 0
                && JsonNode.Parse(line) is JsonObject row
                && (string?)row["world"] == directive.Name
                && (string?)row["target"] == directive.Target
                && (long?)row["at_tick"] == tick);
    }
}
