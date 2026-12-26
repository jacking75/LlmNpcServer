using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Npc.Contracts;
using Npc.Core;
using Npc.MasterData;
using Npc.Narrative;
using Npc.Planning;
using Npc.WorldSpec.Runs;

namespace Npc.Cli.World;

/// <summary>
/// <c>npc world forecast</c> — 돌리기 전에 NPC 하나의 하루를 말한다. 서버를 띄우지 않는다.
///
/// 셈은 전부 <c>Npc.Narrative</c> 가 한다. <c>npc forecast</c> · Studio 와 같은 함수라 같은 답이 나온다.
/// 여기서 더하는 것은 <b>무엇을 가정했고 어디까지 믿을 수 있는가</b>다.
/// </summary>
internal static class ForecastVerb
{
    public static ImmutableArray<string> Options { get; } = ["--npc", "--horizon", "--bucket"];

    public static int Run(WorldContext context)
    {
        if (context.Option("--npc") is not { } who)
        {
            return context.BadUsage("누구의 하루인지 `--npc <이름|번호>` 로 준다. 이름은 `<직업>_<두 자리 순번>` 이다.");
        }

        if (context.Option("--horizon") is { } horizon && horizon != "1d")
        {
            return context.BadUsage($"--horizon {horizon} 은 셈할 수 없다. 하루(1d)까지다. 더 긴 것은 `npc world preview --days N` 으로 돌려 본다.");
        }

        RunTarget target = RunTarget.Open(context.Positional[0]);
        MasterDataSet data = MasterDataLoader.Load(target.Masterdata);
        NpcInstanceTable roster = NpcInstanceTable.Load(Path.Combine(target.Masterdata, "npc_instances.json"), data);
        var names = new NpcNames(roster, data);

        if (!names.TryFind(who, out NpcInstanceDef npc))
        {
            string known = string.Join(" · ", roster.Instances.GroupBy(n => n.Archetype).OrderBy(g => g.Key.Value)
                .Select(g => $"{names.Of(g.First().Id)}~{names.Of(g.Last().Id)[^2..]}"));
            return context.BadUsage($"NPC '{who}' 가 없다. 있는 것: {known}");
        }

        ForecastSubject subject = DayForecast.Of(data, npc);
        ArchetypeDef profession = subject.Archetype;
        int start = target.StartHour ?? RunTarget.DefaultStartHour;
        BucketKey bucket = data.Fallbacks!.For(profession.Code)!.Bucket with { T = data.Buckets.TimeOfDayAt(start) };

        if (context.Option("--bucket") is { } situation && !PlanStoreIo.TryParseBucket($"{profession.Id}@{situation}", data, out bucket))
        {
            return context.BadUsage($"--bucket {situation} 을 모른다. `<시간대>.<지역 상태>.<기후>` 다. 예: Night.War.Storm");
        }

        // 폴백은 로더가 있음을 보장한다 (V7).
        Forecast day = DayForecast.RunFallback(data, subject, bucket, start)!;
        PoiId stands = subject.Workplace.Value != 0 ? subject.Workplace : subject.Home;
        ImmutableArray<(Situation Situation, Reaction Reaction)> reactions =
            [.. ReactionForecast.Presets.Select(s => (s, ReactionForecast.Run(data, profession, s, subject, stands)))];
        ILookup<ZoneId, NpcInstanceDef> peers = roster.Instances.Where(n => n.Archetype == npc.Archetype).ToLookup(n => n.Zone);
        ImmutableArray<(ZoneId Zone, int Count)> placement = PlacementForecast.ByZone(data, profession, peers.Sum(z => z.Count()));
        ImmutableArray<Caveat> caveats = Caveats(data, day, stands, target.Planstore is not null);

        var payload = new JsonObject
        {
            ["npc"] = new JsonObject
            {
                ["id"] = npc.Id,
                ["name"] = names.Of(npc.Id),
                ["profession"] = profession.Id,
                ["home"] = Place(data, subject.Home),
                ["workplace"] = Place(data, subject.Workplace),
            },
            ["horizon"] = "1d",
            ["certainty"] = "assumed",
            ["situation"] = new JsonObject
            {
                ["startsAt"] = Clock(day.StartClockSeconds),
                ["time"] = bucket.T.ToString(),
                ["region"] = bucket.R.ToString(),
                ["climate"] = bucket.C.ToString(),
                ["states"] = States(data, data.InitialFlags(bucket)),
            },
            ["plan"] = new JsonObject
            {
                ["id"] = profession.FallbackPlanId,
                ["origin"] = "fallback",
                ["onStepFail"] = day.Plan.OnFail.ToString(),
                ["repeats"] = day.Plan.Loop,
                ["repeatCheck"] = day.Loop.Message,
            },
            ["timeline"] = new JsonArray([.. day.Segments.Select(s => (JsonNode)Segment(data, day, s))]),
            ["coveredSeconds"] = day.CoveredSeconds,
            ["stoppedForReplan"] = day.StoppedForReplan,
            ["candidates"] = new JsonArray([.. profession.AllowedActions.Select(a => (JsonNode)Candidate(data, day, data.Actions[a]))]),
            ["notAllowed"] = new JsonArray([.. NotAllowed(data, profession).Select(id => (JsonNode)id)]),
            ["reactions"] = new JsonArray([.. reactions.Select(r => (JsonNode)new JsonObject
            {
                ["situation"] = r.Situation.Id,
                ["label"] = r.Situation.Label,
                ["rule"] = r.Reaction.Matched?.Id,
                ["action"] = r.Reaction.Matched is { } rule ? data.ActionName(rule.Action) : null,
                ["place"] = Place(data, r.Reaction.TargetPoi),
                ["text"] = r.Reaction.Sentence,
            })]),
            ["placement"] = new JsonArray([.. data.Zones.Zones
                .Select(z => (Zone: z, Expected: placement.FirstOrDefault(p => p.Zone == z.Code).Count, Actual: peers[z.Code].Count()))
                .Where(z => z.Expected + z.Actual > 0)
                .Select(z => (JsonNode)new JsonObject { ["region"] = z.Zone.Id, ["expected"] = z.Expected, ["actual"] = z.Actual })]),
            ["assumptions"] = List(caveats, assumption: true),
            ["limits"] = List(caveats, assumption: false),
        };

        return context.Complete(payload, Render(data, names.Of(npc.Id), day, reactions, peers, caveats));
    }

    /// <summary>
    /// 예상마다 무엇을 놓고 셈했고 어디서 틀릴 수 있는가. 어느 예상의 것인지(<c>timeline · reactions · placement</c>)를 같이 적는다.
    /// </summary>
    private static ImmutableArray<Caveat> Caveats(MasterDataSet data, Forecast day, PoiId stands, bool hasPlans)
    {
        BucketKey at = day.Bucket;
        var caveats = ImmutableArray.CreateBuilder<Caveat>();

        Assume("timeline", $"{Clock(day.StartClockSeconds)} 에 집에서 시작한다. 하루 내내 상황이 그대로다: {Lexicon.Of(at.R)} · {Lexicon.Of(at.C)}. 위협도 없다.");
        Assume("timeline", $"폴백 플랜 `{day.Subject.Archetype.FallbackPlanId}` 을 따르고, 모든 행동이 성공한다.");
        Assume("timeline", "이동 시간은 장소 사이의 거리와 걸음 속도로, 일하는 시간은 레시피와 행동의 정의로 셈한다.");
        Assume("reactions", $"그 상황의 상태만 서 있고 `{Place(data, stands)}` 에 있다.");
        Assume("placement", "일터의 정원에 비례해 나눈다. `actual` 은 명단에서 센 수다.");

        Limit("timeline", "실제로는 행동마다 조금씩 흔들리고, 길과 결과는 게임이 정한다.");
        Limit("timeline", hasPlans
            ? "이 세계에는 구운 플랜이 있다. 상황에 맞는 플랜이 있으면 서버는 폴백 대신 그것을 따른다."
            : "LLM 을 켜면 서버가 상황에 맞는 새 플랜을 받아 이 시간표와 달라진다.");

        if (day.StoppedForReplan)
        {
            Limit("timeline", "마지막 줄에서 새 플랜을 요청한다. 그 뒤는 셈할 수 없다.");
        }

        Limit("reactions", "언제 그런 일이 생기는지는 말하지 않는다. 한 번에 한 가지 상황만 본다.");
        Limit("placement", "집의 빈자리와 일터까지의 거리를 보지 않는 어림이다.");

        return caveats.ToImmutable();

        void Assume(string about, string text) => caveats.Add(new Caveat(true, about, text));
        void Limit(string about, string text) => caveats.Add(new Caveat(false, about, text));
    }

    private static JsonObject Segment(MasterDataSet data, Forecast day, ForecastSegment segment)
    {
        ActionDef action = data.Actions[segment.Action];

        return new JsonObject
        {
            ["at"] = Clock(day.StartClockSeconds + segment.StartSeconds),
            ["startSeconds"] = segment.StartSeconds,
            ["endSeconds"] = segment.EndSeconds,
            ["step"] = segment.StepIndex + 1,
            ["lap"] = segment.Lap + 1,
            ["kind"] = segment.Kind.ToString(),
            ["action"] = segment.ActionId,
            ["place"] = Place(data, segment.To),
            ["text"] = segment.Caption,
            ["requires"] = States(data, action.Requires),
            ["statesAfter"] = States(data, segment.FlagsAfter),
            ["problem"] = segment.Code.Length == 0 ? null : new JsonObject { ["code"] = segment.Code, ["reason"] = segment.Reason },
        };
    }

    private static JsonObject Candidate(MasterDataSet data, Forecast day, ActionDef action) => new()
    {
        ["action"] = action.Id,
        ["desc"] = action.Description,
        ["inDay"] = day.Segments.Any(s => s.Action == action.Code),
        ["requires"] = States(data, action.Requires),
        ["requiresAny"] = States(data, action.RequiresAny),
        ["forbids"] = States(data, action.Forbids),
    };

    private static IEnumerable<string> NotAllowed(MasterDataSet data, ArchetypeDef profession) =>
        data.Actions.Actions.Where(a => !profession.AllowedActions.Contains(a.Code)).Select(a => a.Id);

    private static JsonArray List(ImmutableArray<Caveat> caveats, bool assumption) => new(
        [.. caveats.Where(c => c.Assumption == assumption).Select(c => (JsonNode)new JsonObject { ["about"] = c.About, ["text"] = c.Text })]);

    private static JsonArray States(MasterDataSet data, WorldFlags flags) =>
        new([.. data.Flags.Names.Where((_, i) => (flags & data.Flags.Values[i]) != 0).Select(n => (JsonNode)n)]);

    private static string? Place(MasterDataSet data, PoiId poi) => poi.Value == 0 ? null : data.Pois[poi].Id;

    private static string Clock(int seconds) => string.Create(
        CultureInfo.InvariantCulture, $"{seconds / 3600 % 24:00}:{seconds / 60 % 60:00}");

    private static string Render(
        MasterDataSet data, string name, Forecast day, ImmutableArray<(Situation Situation, Reaction Reaction)> reactions,
        ILookup<ZoneId, NpcInstanceDef> peers, ImmutableArray<Caveat> caveats)
    {
        ArchetypeDef profession = day.Subject.Archetype;
        var text = new StringBuilder();

        text.Append($"{name} 의 예상 하루다. 서버를 띄우지 않고 셈한 것이다.\n\n");
        text.Append(DayForecast.RenderMarkdown(data, day));

        text.Append("## 할 수 있는 행동과 조건\n\n");

        foreach (ActionId id in profession.AllowedActions)
        {
            ActionDef action = data.Actions[id];
            string[] conditions =
            [
                .. Condition("필요", action.Requires), .. Condition("하나 이상", action.RequiresAny), .. Condition("없어야", action.Forbids),
            ];
            text.Append($"- {(day.Segments.Any(s => s.Action == id) ? "●" : "○")} {action.Id}: {(conditions.Length == 0 ? "조건 없음" : string.Join(" · ", conditions))}\n");
        }

        text.Append("\n● 는 위 하루에 나오는 것이다. 못 하는 행동: ");
        text.AppendJoin(" · ", NotAllowed(data, profession)).Append('\n');

        text.Append("\n## 상황이 바뀌면\n\n");

        foreach ((Situation situation, Reaction reaction) in reactions)
        {
            text.Append($"- {situation.Label}: {reaction.Sentence}\n");
        }

        text.Append($"\n같은 직업이 사는 곳: {string.Join(" · ", peers.OrderBy(z => z.Key.Value).Select(z => $"{data.Zones[z.Key].Id} {z.Count()}명"))}\n");

        text.Append("\n## 가정과 한계\n\n");

        foreach (Caveat caveat in caveats)
        {
            text.Append($"- {(caveat.Assumption ? "가정" : "한계")} ({caveat.About}): {caveat.Text}\n");
        }

        return text.Append("\n실제로 돌려 보려면 `npc world preview <폴더>` 다.").ToString();

        IEnumerable<string> Condition(string label, WorldFlags flags) =>
            flags == WorldFlags.None ? [] : [$"{label} {data.Flags.Format(flags)}"];
    }

    /// <summary>가정이나 한계 하나.</summary>
    /// <param name="Assumption">가정이면 true, 한계면 false.</param>
    /// <param name="About">어느 예상의 것인가.</param>
    /// <param name="Text">본문.</param>
    private readonly record struct Caveat(bool Assumption, string About, string Text);
}
