using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Npc.Contracts;
using Npc.Core;

namespace Npc.MasterData.Scenarios;

/// <summary>시나리오 한 줄의 문제.</summary>
/// <param name="Line">1 부터 세는 줄 번호.</param>
/// <param name="Message">무엇이 잘못됐는가.</param>
public sealed record ScenarioProblem(int Line, string Message);

/// <summary>세계에 넣는 사건 한 줄 (<c>at_tick</c>).</summary>
/// <param name="AtTick">이 틱에 주입한다.</param>
/// <param name="Kind">주입할 이벤트. 이벤트가 아니면 null.</param>
/// <param name="Zone">대상 존.</param>
/// <param name="Code">RegionState / Climate / TimeOfDay 의 ordinal.</param>
/// <param name="KillSwitch">끊을 대상. 이벤트가 아니라 티어 차단 신호다. 3종이다.</param>
/// <param name="Sim">게임서버 대역에게 거는 조건. 이벤트가 아니다.</param>
/// <param name="World">독립 세계에 넣는 지시. 이벤트가 아니다.</param>
public sealed record ScenarioStep(
    long AtTick,
    GameEventKind? Kind,
    ZoneId Zone,
    byte Code,
    KillSwitchTarget? KillSwitch,
    ScenarioSim? Sim = null,
    WorldDirective? World = null);

/// <summary>독립 세계에 넣는 지시. 이름과 대상은 그 세계가 푼다 — 여기서는 있는지 모른다.</summary>
/// <param name="Name">지시 이름.</param>
/// <param name="Target">대상 id.</param>
/// <param name="On">켜는가. <c>until_tick</c> 이 있으면 그 틱에 끄는 줄이 하나 더 생긴다.</param>
public readonly record struct WorldDirective(string Name, string Target, bool On);

/// <summary>대역에게 거는 조건의 종류.</summary>
public enum ScenarioSimKind : byte
{
    /// <summary>장소를 닫는다. 그곳으로 가는 이동과 그곳에서의 상호작용이 실패한다.</summary>
    ClosePlace,

    /// <summary>두 장소 사이의 이동을 막는다. 양방향이다.</summary>
    BlockRoute,

    /// <summary>한 종류의 명령을 정한 사유로 실패시킨다.</summary>
    FailCommand,
}

/// <summary>
/// 대역에게 거는 조건 (<c>sim</c>). <b>NPC 서버에는 알리지 않는다</b> — 명령의 결과로만 드러난다.
/// 계약에 새 이벤트를 만들지 않고 이미 있는 실패 사유만 쓴다.
/// </summary>
/// <param name="Kind">종류.</param>
/// <param name="AtTick">이 틱부터 낸 명령에 걸린다.</param>
/// <param name="UntilTick">이 틱부터 낸 명령에는 걸리지 않는다. 없으면 끝까지다.</param>
/// <param name="Place">대상 장소. 비어 있으면 장소를 가리지 않는다.</param>
/// <param name="From">막을 길의 한쪽 끝. <see cref="ScenarioSimKind.BlockRoute"/> 에만 있다.</param>
/// <param name="Command">실패시킬 명령. <see cref="ScenarioSimKind.FailCommand"/> 에만 있다.</param>
/// <param name="Reason">실패 사유.</param>
/// <param name="Text">원문. 원인을 말할 때 그대로 보여 준다.</param>
public sealed record ScenarioSim(
    ScenarioSimKind Kind,
    long AtTick,
    long UntilTick,
    ImmutableArray<PoiId> Place,
    ImmutableArray<PoiId> From,
    NpcCommandKind? Command,
    ActionFailReason Reason,
    string Text)
{
    /// <summary>
    /// 이 조건이 그 명령을 실패시키는가. 실패시키면 사유를, 아니면 null 을 준다.
    ///
    /// <b>대역과 비교기가 같은 함수를 부른다.</b> 대역이 막은 명령을 비교기가 "왜 막혔는지 모른다" 고
    /// 하거나 그 반대가 되지 않게 하려는 것이다.
    /// </summary>
    /// <param name="command">명령 종류.</param>
    /// <param name="target">대상 장소. 없으면 0.</param>
    /// <param name="at">NPC 가 있는 장소.</param>
    /// <param name="issuedAt">
    /// 명령을 낸 틱. 적용한 틱으로 재면 링크 지연에 따라 경계가 움직인다.
    /// </param>
    public ActionFailReason? Refuses(NpcCommandKind command, PoiId target, PoiId at, long issuedAt)
    {
        if (issuedAt < AtTick || issuedAt >= UntilTick)
        {
            return null;
        }

        PoiId where = target.Value == 0 ? at : target;

        return Kind switch
        {
            ScenarioSimKind.ClosePlace when command == NpcCommandKind.MoveTo && Place.Contains(target) =>
                ActionFailReason.Unreachable,

            // 이미 안에 있던 NPC 도 그곳에서 일을 볼 수 없다. Interact 가 가질 수 있는 사유 안에서 고른다.
            ScenarioSimKind.ClosePlace when command == NpcCommandKind.Interact && Place.Contains(where) =>
                ActionFailReason.InsufficientResource,

            ScenarioSimKind.BlockRoute when command == NpcCommandKind.MoveTo
                && ((From.Contains(at) && Place.Contains(target)) || (Place.Contains(at) && From.Contains(target))) =>
                ActionFailReason.Unreachable,

            ScenarioSimKind.FailCommand when command == Command && (Place.IsEmpty || Place.Contains(where)) =>
                Reason,

            _ => null,
        };
    }
}

/// <summary>기대가 무엇을 찾는가.</summary>
public enum ExpectationKind : byte
{
    /// <summary>NPC 가 장소에 도착했다.</summary>
    NpcAt,

    /// <summary>NPC 서버가 장소를 대상으로 명령을 냈다.</summary>
    CommandTo,

    /// <summary>게임서버 이벤트가 왔다.</summary>
    Event,

    /// <summary>NPC 서버가 결정을 내렸다. 결정 기록이 있어야 판정된다.</summary>
    Decision,
}

/// <summary>기대 한 줄 (<c>expect</c> · <c>expect_not</c>). 회차가 끝난 뒤 기록에서 판정한다.</summary>
/// <param name="Line">줄 번호.</param>
/// <param name="Text">원문. 보고서에 그대로 싣는다.</param>
/// <param name="Negated"><c>expect_not</c> 인가.</param>
/// <param name="Kind">무엇을 찾는가.</param>
/// <param name="Npc">NPC 이름·번호 또는 직업 id. 없으면 아무나.</param>
/// <param name="Place">장소. 비어 있으면 가리지 않는다.</param>
/// <param name="Event"><see cref="ExpectationKind.Event"/> 가 찾는 이벤트.</param>
/// <param name="Code">이벤트의 세부 코드. 없으면 가리지 않는다.</param>
/// <param name="Decision">찾는 결정의 종류.</param>
/// <param name="Cause">찾는 결정의 원인.</param>
/// <param name="FromTick">이 틱부터.</param>
/// <param name="ToTick">이 틱까지(포함). 없으면 회차 끝까지.</param>
public sealed record ScenarioExpectation(
    int Line,
    string Text,
    bool Negated,
    ExpectationKind Kind,
    string? Npc,
    ImmutableArray<PoiId> Place,
    GameEventKind? Event,
    byte? Code,
    DecisionKind? Decision,
    DecisionCause? Cause,
    long FromTick,
    long? ToTick);

/// <summary>
/// 시나리오 파일(jsonl)의 내용. <b>파일을 읽는 코드는 여기 한 벌이다</b> — 대역(<c>Npc.Sim</c>)은
/// <see cref="Steps"/> 를 주입하고 채점기(<c>Npc.WorldSpec</c>)는 <see cref="Expectations"/> 를 판정한다.
///
/// <para>
/// <b>모르는 줄과 모르는 필드는 오류다.</b> 조용히 건너뛰면 오타 난 기대가 "통과" 로 세어진다.
/// 메모는 이름이 <c>_</c> 로 시작하는 필드에 적는다.
/// </para>
/// </summary>
/// <param name="Steps">세계에 넣는 사건. 틱 오름차순이고 같은 틱이면 파일 순서다.</param>
/// <param name="Expectations">기대. 파일 순서다.</param>
/// <param name="NegativeControl">기대가 깨져야 통과인가.</param>
/// <param name="TimeScale">이 파일의 틱이 기준으로 삼은 배속. 적지 않았으면 null.</param>
public sealed record ScenarioScript(
    ImmutableArray<ScenarioStep> Steps,
    ImmutableArray<ScenarioExpectation> Expectations,
    bool NegativeControl,
    int? TimeScale)
{
    /// <summary>대역에게 거는 조건이 있는가. 있으면 실제 게임서버에 붙여 돌릴 수 없다.</summary>
    public bool NeedsSim => Steps.Any(s => s.Sim is not null);

    /// <summary>읽는다. 문제가 하나라도 있으면 던진다.</summary>
    /// <exception cref="InvalidDataException">형식이 틀렸다. 문제를 전부 담는다.</exception>
    public static ScenarioScript Parse(IEnumerable<string> lines, MasterDataSet data)
    {
        var problems = new List<ScenarioProblem>();
        ScenarioScript script = Read(lines, data, problems);

        return problems.Count == 0
            ? script
            : throw new InvalidDataException(
                string.Join('\n', problems.Select(p => $"시나리오 {p.Line}번째 줄: {p.Message}")));
    }

    /// <summary>읽는다. 문제는 <paramref name="problems"/> 에 모으고 그 줄은 뺀다.</summary>
    public static ScenarioScript Read(
        IEnumerable<string> lines, MasterDataSet data, ICollection<ScenarioProblem> problems)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(problems);

        var steps = ImmutableArray.CreateBuilder<ScenarioStep>();
        var expectations = ImmutableArray.CreateBuilder<ScenarioExpectation>();
        bool negative = false;
        int? timeScale = null;
        int number = 0;

        foreach (string line in lines)
        {
            number++;
            string text = line.Trim();

            if (text.Length == 0 || text.StartsWith("//", StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                using JsonDocument document = JsonDocument.Parse(text);
                var row = new Row(document.RootElement, data);

                switch (row.Kind)
                {
                    case null:
                        break;   // 메모만 있는 줄

                    case "event":
                        steps.Add(ParseEvent(row));
                        break;

                    case "sim":
                        ScenarioSim sim = ParseSim(row, text);
                        steps.Add(new ScenarioStep(sim.AtTick, null, default, 0, null, sim));
                        break;

                    case "world":
                        steps.AddRange(ParseWorld(row));
                        break;

                    case "expect" or "expect_not":
                        expectations.Add(ParseExpectation(row, number, text));
                        break;

                    case "time_scale":
                        timeScale = row.Tick("time_scale") is > 0 and <= int.MaxValue and long scale
                            ? (int)scale
                            : throw new InvalidDataException("time_scale 은 1 이상이다.");
                        break;

                    default:
                        if (row.Text("control") != "negative")
                        {
                            throw new InvalidDataException("control 의 값은 negative 하나다.");
                        }

                        negative = true;
                        break;
                }

                row.RejectUnread();
            }
            catch (Exception e) when (e is InvalidDataException or JsonException)
            {
                problems.Add(new ScenarioProblem(number, e.Message));
            }
        }

        // 틱 오름차순, 같은 틱이면 파일 순서. 순서가 결정론이어야 리플레이가 일치한다.
        // OrderBy 는 안정 정렬이다.
        return new ScenarioScript(
            [.. steps.OrderBy(s => s.AtTick)], expectations.ToImmutable(), negative, timeScale);
    }

    /// <summary>
    /// 장소 이름을 POI 로 푼다. 장소 id → 세부 종류(<c>market_stall</c>) → 종류(<c>market</c> 이면
    /// 시장 전부) → 존 id 순으로 찾는다. 종류로 적은 시나리오는 어느 세계에서나 돈다.
    /// </summary>
    public static ImmutableArray<PoiId> PlaceOf(string name, MasterDataSet data)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(data);

        if (data.Pois.TryGet(name, out PoiDef poi))
        {
            return [poi.Code];
        }

        if (data.Pois.OfSubtype(name) is { IsDefaultOrEmpty: false } ofSubtype)
        {
            return ofSubtype;
        }

        ImmutableArray<PoiId> ofType = [.. data.Pois.Pois.Where(p => NameOf(p.Type) == name).Select(p => p.Code)];

        if (!ofType.IsEmpty)
        {
            return ofType;
        }

        if (data.Zones.TryGet(name, out ZoneDef zone)
            && data.Pois.InZone(zone.Code) is { IsDefaultOrEmpty: false } inZone)
        {
            return inZone;
        }

        throw new InvalidDataException(
            $"장소 '{name}' 가 없다. 장소 id, 장소 종류, 존 id 중 하나를 쓴다. "
            + $"장소 종류: {string.Join(", ", data.Pois.Pois.SelectMany(p => new[] { NameOf(p.Type), p.Subtype }).Distinct().Order(StringComparer.Ordinal))}");
    }

    /// <summary><c>pois.json</c> 의 <c>type</c> 에 적는 글자.</summary>
    private static string NameOf(PoiType type) => JsonNamingPolicy.SnakeCaseLower.ConvertName(type.ToString());

    private static ScenarioStep ParseEvent(Row row)
    {
        long atTick = row.Tick("at_tick") ?? throw new InvalidDataException("event 에는 at_tick 이 있어야 한다.");
        string name = row.Text("event")!;

        if (string.Equals(name, "KillSwitch", StringComparison.Ordinal))
        {
            string? target = row.Text("target");

            // 오타를 조용히 넘기면 안 끊긴 채로 시나리오 C 가 통과한다 — 게이트가 거짓이 된다.
            return KillSwitchState.TryParse(target, out KillSwitchTarget parsed)
                ? new ScenarioStep(atTick, null, default, 0, parsed)
                : throw new InvalidDataException(
                    $"모르는 KillSwitch 대상 '{target}'. {KillSwitchState.TargetNames} 중 하나다.");
        }

        GameEventKind kind = row.Enum<GameEventKind>("event")!.Value;
        ZoneId zone = default;

        if (row.Text("zone") is { } zoneId)
        {
            zone = row.Data.Zones.TryGet(zoneId, out ZoneDef def)
                ? def.Code
                : throw new InvalidDataException($"zones.json 에 없는 존 '{zoneId}'.");
        }

        return new ScenarioStep(atTick, kind, zone, row.Code(kind) ?? 0, null);
    }

    /// <summary>지시 하나. 끝나는 틱이 있으면 끄는 줄이 하나 더 생긴다.</summary>
    private static ImmutableArray<ScenarioStep> ParseWorld(Row row)
    {
        string name = row.Text("world")!;
        string target = row.Text("target") ?? throw new InvalidDataException("world 에는 target 이 있어야 한다.");
        (long at, long until) = Window(row, "world");

        ScenarioStep start = Step(at, on: true);
        return until == long.MaxValue ? [start] : [start, Step(until, on: false)];

        ScenarioStep Step(long tick, bool on) =>
            new(tick, null, default, 0, null, null, new WorldDirective(name, target, on));
    }

    /// <summary>구간. 끝을 적지 않았으면 회차 끝까지다.</summary>
    private static (long At, long Until) Window(Row row, string kind)
    {
        long at = row.Tick("at_tick") ?? throw new InvalidDataException($"{kind} 에는 at_tick 이 있어야 한다.");
        long until = row.Tick("until_tick") ?? long.MaxValue;

        return until > at
            ? (at, until)
            : throw new InvalidDataException($"until_tick({until}) 은 at_tick({at}) 보다 커야 한다.");
    }

    private static ScenarioSim ParseSim(Row row, string text)
    {
        ScenarioSimKind kind = row.Enum<ScenarioSimKind>("sim")!.Value;
        (long at, long until) = Window(row, "sim");

        ImmutableArray<PoiId> place = [];
        ImmutableArray<PoiId> from = [];
        NpcCommandKind? command = null;
        ActionFailReason reason = ActionFailReason.Unreachable;

        switch (kind)
        {
            case ScenarioSimKind.ClosePlace:
                place = row.Place("place") ?? throw new InvalidDataException("ClosePlace 에는 place 가 있어야 한다.");
                break;

            case ScenarioSimKind.BlockRoute:
                from = row.Place("from") ?? throw new InvalidDataException("BlockRoute 에는 from 이 있어야 한다.");
                place = row.Place("to") ?? throw new InvalidDataException("BlockRoute 에는 to 가 있어야 한다.");
                break;

            default:
                command = row.Enum<NpcCommandKind>("command")
                    ?? throw new InvalidDataException("FailCommand 에는 command 가 있어야 한다.");
                reason = row.Enum<ActionFailReason>("reason")
                    ?? throw new InvalidDataException("FailCommand 에는 reason 이 있어야 한다.");
                place = row.Place("place") ?? [];

                // 게임서버가 줄 수 없는 답을 주면 NPC 서버가 실제로는 겪지 않을 상황을 시험하게 된다.
                ImmutableArray<ActionFailReason> allowed = CommandResponses.For(command.Value).Failures;

                if (!allowed.Contains(reason))
                {
                    throw new InvalidDataException(
                        $"{command} 는 {reason} 로 실패하지 않는다. 쓸 수 있는 사유: {string.Join(", ", allowed)}");
                }

                break;
        }

        return new ScenarioSim(kind, at, until, place, from, command, reason, text);
    }

    private static ScenarioExpectation ParseExpectation(Row row, int line, string text)
    {
        ExpectationKind kind = row.Enum<ExpectationKind>(row.Kind!)!.Value;
        bool negated = row.Kind == "expect_not";
        long from = row.Tick("from_tick") ?? 0;
        long? to = row.Tick("to_tick");
        long? by = row.Tick("by_tick");

        if (to is not null && by is not null)
        {
            throw new InvalidDataException("by_tick 과 to_tick 은 같은 뜻이다. 하나만 쓴다.");
        }

        to ??= by;

        if (to < from)
        {
            throw new InvalidDataException($"끝 틱({to})이 시작 틱({from})보다 앞이다.");
        }

        string? npc = row.Name("npc");
        ImmutableArray<PoiId>? place = kind == ExpectationKind.Decision ? null : row.Place("place");
        GameEventKind? eventKind = null;
        byte? code = null;
        DecisionKind? decision = null;
        DecisionCause? cause = null;

        switch (kind)
        {
            case ExpectationKind.NpcAt or ExpectationKind.CommandTo when place is null:
                throw new InvalidDataException($"{kind} 에는 place 가 있어야 한다.");

            case ExpectationKind.Event:
                eventKind = row.Enum<GameEventKind>("event")
                    ?? throw new InvalidDataException("Event 에는 event 가 있어야 한다.");
                code = row.Code(eventKind.Value);
                break;

            case ExpectationKind.Decision:
                decision = row.Enum<DecisionKind>("decision")
                    ?? throw new InvalidDataException("Decision 에는 decision 이 있어야 한다.");
                cause = row.Enum<DecisionCause>("cause");
                break;
        }

        return new ScenarioExpectation(
            line, text, negated, kind, npc, place ?? [], eventKind, code, decision, cause, from, to);
    }

    /// <summary>한 줄을 읽는 도구. 읽은 필드를 기억해 두었다가 남은 것을 오류로 만든다.</summary>
    private sealed class Row
    {
        private static readonly string[] s_kinds = ["event", "sim", "world", "expect", "expect_not", "control", "time_scale"];

        private static readonly string[] s_fields =
        [
            .. s_kinds, "at_tick", "until_tick", "from_tick", "to_tick", "by_tick",
            "zone", "code", "target", "place", "from", "to", "command", "reason", "npc", "decision", "cause",
        ];

        private readonly JsonElement _root;
        private readonly HashSet<string> _read = new(StringComparer.Ordinal);

        public Row(JsonElement root, MasterDataSet data)
        {
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("한 줄은 JSON 객체 하나다.");
            }

            _root = root;
            Data = data;

            // 철자가 틀린 이름을 먼저 말한다. 뒤로 미루면 "place 가 없다" 만 나와 고칠 곳을 못 찾는다.
            Reject(n => !s_fields.Contains(n), "모르는 필드");

            // expect 줄의 event 는 종류가 아니라 조건이다. 그래서 뒤에 오는 이름이 이긴다.
            Kind = s_kinds.LastOrDefault(k => root.TryGetProperty(k, out _));

            if (s_kinds.Count(k => k != "event" && root.TryGetProperty(k, out _)) > 1)
            {
                throw new InvalidDataException("한 줄에는 event · sim · world · expect · expect_not · control · time_scale 중 하나만 쓴다.");
            }
        }

        public MasterDataSet Data { get; }

        public string? Kind { get; }

        public string? Text(string name)
        {
            if (!Find(name, out JsonElement value))
            {
                return null;
            }

            return value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : throw new InvalidDataException($"{name} 은 문자열이어야 한다.");
        }

        /// <summary>이름이나 번호. 번호도 글자로 돌려준다.</summary>
        public string? Name(string name) =>
            Find(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number
                ? value.GetRawText()
                : Text(name);

        public long? Tick(string name)
        {
            if (!Find(name, out JsonElement value))
            {
                return null;
            }

            return value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long tick) && tick >= 0
                ? tick
                : throw new InvalidDataException($"{name} 은 0 이상의 정수여야 한다.");
        }

        public T? Enum<T>(string name)
            where T : struct, Enum
        {
            if (Text(name) is not { } text)
            {
                return null;
            }

            // 숫자 문자열("3")은 이름이 아니다. TryParse 는 그것도 받는다.
            return System.Enum.IsDefined(typeof(T), text)
                ? System.Enum.Parse<T>(text)
                : throw new InvalidDataException(
                    $"모르는 {name} '{text}'. 있는 것: {string.Join(", ", System.Enum.GetNames<T>())}");
        }

        public ImmutableArray<PoiId>? Place(string name) =>
            Text(name) is { } text ? PlaceOf(text, Data) : null;

        /// <summary>code 는 이벤트 종류에 따라 다른 열거형이다.</summary>
        public byte? Code(GameEventKind kind)
        {
            if (!Find("code", out JsonElement value))
            {
                return null;
            }

            if (value.ValueKind == JsonValueKind.Number)
            {
                return value.TryGetByte(out byte number)
                    ? number
                    : throw new InvalidDataException("code 는 0~255 다.");
            }

            return kind switch
            {
                GameEventKind.ZoneStateChanged => (byte)Enum<RegionState>("code")!.Value,
                GameEventKind.WeatherChanged => (byte)Enum<Climate>("code")!.Value,
                GameEventKind.GameTimeChanged => (byte)Enum<TimeOfDay>("code")!.Value,
                GameEventKind.NpcActionFailed => (byte)Enum<ActionFailReason>("code")!.Value,
                _ => byte.TryParse(Text("code"), NumberStyles.Integer, CultureInfo.InvariantCulture, out byte raw)
                    ? raw
                    : throw new InvalidDataException($"{kind} 의 code '{Text("code")}' 를 모른다."),
            };
        }

        /// <summary>이 줄에서 뜻이 없는 필드가 있으면 거절한다. 적은 사람은 걸렸다고 믿는다.</summary>
        public void RejectUnread() => Reject(n => !_read.Contains(n), "이 줄에서 쓰지 않는 필드");

        private void Reject(Func<string, bool> wrong, string message)
        {
            string[] names = [.. _root.EnumerateObject()
                .Select(p => p.Name)
                .Where(n => !n.StartsWith('_') && wrong(n))];

            if (names.Length > 0)
            {
                throw new InvalidDataException($"{message}: {string.Join(", ", names)}. 메모는 이름을 _ 로 시작한다.");
            }
        }

        private bool Find(string name, out JsonElement value)
        {
            _read.Add(name);
            return _root.TryGetProperty(name, out value);
        }
    }
}
