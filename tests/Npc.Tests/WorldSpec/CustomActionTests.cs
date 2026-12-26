using System.Text.Json;
using System.Text.Json.Nodes;
using Npc.Contracts;
using Npc.Core;
using Npc.Core.Plan;
using Npc.Core.Validation;
using Npc.Gateway;
using Npc.Host;
using Npc.Llm;
using Npc.MasterData;
using Npc.Sim.Validation;
using Npc.WorldSpec.Compile;
using Npc.WorldSpec.Diagnostics;

namespace Npc.Tests.WorldSpec;

/// <summary>
/// V2-115 · U10 — 세계가 정의한 상태와 행동이 <b>데이터만으로</b> 돈다. 서버를 다시 빌드하지 않는다.
/// 이 프로세스 안에서 호스트를 돌리므로 다른 시험과 겹치지 않게 한다.
/// </summary>
[Collection(Npc.Tests.Runtime.AllocationCollection.Name)]
public sealed class CustomActionTests
{
    /// <summary>
    /// 고를 수 있는 명령 여섯 가지를 행동 하나씩으로 쓴다. 주문서를 받아(상태가 서고) 장터에 건네는(내려가는)
    /// 것이 상태의 왕복이다.
    /// </summary>
    internal static WorldFixture World()
    {
        var world = new WorldFixture();

        world.Edit(root =>
        {
            root.Set("states", """[{ "id": "HasOrder", "desc": "건네야 할 주문이 있다" }]""");
            root.Set("items/+", """{ "id": "order_slip", "name": "주문서", "category": "product", "grants": ["HasOrder"] }""");
            root.Set("actions", """
                [
                  { "id": "take_order", "desc": "주문서를 받는다", "command": "InventoryChange", "item": "order_slip", "amount": 1,
                    "requires": ["AtWorkplace"], "forbids": ["HasOrder"], "grants": ["HasOrder"], "gameMinutes": 5 },
                  { "id": "deliver_order", "desc": "주문서를 건넨다", "command": "InventoryChange", "item": "order_slip", "amount": -1,
                    "requires": ["AtMarket", "HasOrder"], "clears": ["HasOrder"], "gameMinutes": 5 },
                  { "id": "stroll_gate", "desc": "성문까지 걸어간다", "command": "MoveTo", "target": "$gate", "grants": ["AtGate"], "gameMinutes": 30 },
                  { "id": "read_notice", "desc": "게시판을 읽는다", "command": "Interact", "target": "$gate",
                    "requires": ["AtGate"], "gameMinutes": 10 },
                  { "id": "sweep_floor", "desc": "바닥을 쓴다", "command": "SetVisualState", "visual": "Working",
                    "requires": ["AtWorkplace"], "gameMinutes": 20 },
                  { "id": "bow_low", "desc": "깊이 고개를 숙인다", "command": "PlayAnimation", "animation": "bow", "gameMinutes": 1 },
                  { "id": "cry_wares", "desc": "값을 외친다", "command": "Speak", "dialogue": "trade", "requires": ["AtMarket"], "gameMinutes": 15 }
                ]
                """);

            JsonArray allowed = root.At("professions/2/allowedActions").AsArray();

            foreach (string id in new[] { "take_order", "deliver_order", "stroll_gate", "read_notice", "sweep_floor", "cry_wares" })
            {
                allowed.Add(id);
            }

            root.Set("professions/2/fallback", """
                [ "go_work", "take_order", "sweep_floor", "go_market", "cry_wares", "deliver_order", "stroll_gate", "read_notice", "go_home", "sleep" ]
                """);

            root.At("professions/3/allowedActions").AsArray().Add("bow_low");
            root.Set("professions/3/fallback/7", "\"bow_low\"");
        });

        return world;
    }

    /// <summary>
    /// 이틀을 실제 런타임과 게임 대역으로 돌린다. 행동마다 선언한 명령이 선언한 값으로 나가고, 실패도 타임아웃도 없다.
    /// </summary>
    [Fact]
    public async Task CustomActions_RunWithoutRebuildingTheServer()
    {
        using WorldFixture world = World();
        world.Build();
        CompiledWorld compiled = world.Compile();
        string trace = Path.Combine(world.Directory, "trace.jsonl");

        Assert.True(HostOptions.TryParse(
            [
                "--link", "record", "--trace", trace, "--npcs", "60", "--time-scale", "60", "--days", "2", "--max-speed", "--no-dashboard",
                "--no-llm", "--snapshot-dir", Path.Combine(world.Directory, "state"), "--restore", "none", "--player-bots", "0",
                "--planstore", Directory.CreateDirectory(Path.Combine(world.Directory, "planstore")).FullName,
            ],
            out HostOptions options, out string? error), error);

        await using (NpcHost host = NpcHost.Create(options with { MasterData = Path.Combine(world.Generated, "masterdata") }, TextWriter.Null))
        {
            await host.RunAsync(CancellationToken.None, null, TextWriter.Null);

            Assert.Equal(0, host.Snapshot().TimeoutsSynthesized);
        }

        MasterDataSet data = compiled.Data;
        PoiId gate = data.Pois.Pois.Single(p => p.Type == PoiType.Gate).Code;
        ItemId slip = data.Items.Items.Single(i => i.Id == "order_slip").Code;
        int bow = data.Actions.Animations.IndexOf("bow");
        ILookup<string, NpcCommand> commands = File.ReadLines(trace)
            .Select(line => JsonSerializer.Deserialize(line, LinkRecordJsonContext.Default.LinkRecord)!)
            .Where(r => r.Kind == RecordKind.Command)
            .Select(r => r.Command!.Value)
            .ToLookup(c => data.Archetypes[compiled.Instances.Instances.Single(n => n.Id == c.Npc.Value).Archetype].Id);

        // 받는 행동은 HasOrder 가 없어야 하고 건네는 행동은 있어야 한다. 상태가 서지 않으면 건네지 못하고,
        // 내려가지 않으면 이틀째에 받지 못한다. 그래서 두 바퀴 이상 돌았는지 본다.
        Assert.True(Baker(c => c.Kind == NpcCommandKind.InventoryChange && c.Item == slip && c.Amount == 1) >= 2 * 8);
        Assert.True(Baker(c => c.Kind == NpcCommandKind.InventoryChange && c.Item == slip && c.Amount == -1) >= 2 * 8);
        Assert.True(Baker(c => c.Kind == NpcCommandKind.MoveTo && c.TargetPoi == gate) >= 2 * 8);
        Assert.True(Baker(c => c.Kind == NpcCommandKind.Interact && c.TargetPoi == gate) >= 2 * 8);
        Assert.True(Baker(c => c.Kind == NpcCommandKind.SetVisualState && c.Visual == VisualState.Working) >= 2 * 8);
        Assert.True(Baker(c => c.Kind == NpcCommandKind.Speak) >= 2 * 8);
        Assert.True(commands["merchant"].Count(c => c.Kind == NpcCommandKind.PlayAnimation && c.Animation.Value == bow) >= 2 * 10);

        int Baker(Func<NpcCommand, bool> match) => commands["baker"].Count(match);
    }

    /// <summary>
    /// 런타임이 플랜을 받을 때 거치는 4단을 폴백도 전부 통과한다. 컴파일러는 3단까지만 본다 — 4단은 게임 대역이
    /// 있어야 하는데 <c>Npc.WorldSpec</c> 은 대역을 모른다.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EveryFallback_SurvivesTheDryRun(bool custom)
    {
        using WorldFixture world = custom ? World() : new WorldFixture();
        MasterDataSet data = world.Compile().Data;
        var validator = new DryRunValidator(data);

        foreach (FallbackPlanEntry fallback in data.Fallbacks!.Plans)
        {
            var bucket = new BucketKey(fallback.Archetype, TimeOfDay.Morning, RegionState.Peace, Climate.Fair);
            ValidationResult result = validator.Validate(
                fallback.Plan, new ValidationContext(bucket, data.InitialFlags(bucket), ValidationContext.SeedOf(bucket), 36));

            Assert.True(result.IsValid, $"{fallback.Id}: {result.Code} {result.Detail}");
        }
    }

    /// <summary>
    /// 프롬프트의 예시가 이 세계의 말로 쓰여 있다. preset 의 예시를 그대로 실으면 없는 직업과 없는 아이템을 따라 하라고
    /// 가르치는 셈이다.
    /// </summary>
    [Fact]
    public void FewShots_SpeakThisWorld()
    {
        using WorldFixture world = World();
        world.Build();
        MasterDataSet data = world.Compile().Data;
        string masterdata = Path.Combine(world.Generated, "masterdata");
        string[] files = [.. Directory.GetFiles(Path.Combine(masterdata, "prompt", "fewshot"), "*.json")];

        Assert.NotEmpty(files);

        foreach (string file in files)
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(file));
            JsonElement request = document.RootElement.GetProperty("request");
            Assert.True(data.Archetypes.TryGet(request.GetProperty("archetype").GetString()!, out ArchetypeDef profession));
            var bucket = new BucketKey(
                profession.Code, Enum.Parse<TimeOfDay>(request.GetProperty("time_of_day").GetString()!),
                Enum.Parse<RegionState>(request.GetProperty("region_state").GetString()!), Enum.Parse<Climate>(request.GetProperty("climate").GetString()!));

            ValidationResult schema = SchemaValidator.Validate(document.RootElement.GetProperty("plan").GetRawText(), out PlanDocument? plan);
            Assert.True(schema.IsValid, $"{file}: {schema.Code} {schema.Detail}");
            ValidationResult vocabulary = VocabularyValidator.Validate(plan!, profession.Code, data);
            Assert.True(vocabulary.IsValid, $"{file}: {vocabulary.Code} {vocabulary.Detail}");
            ValidationResult coherence = CoherenceValidator.Validate(plan!, bucket, profession.Code, data);
            Assert.True(coherence.IsValid, $"{file}: {coherence.Code} {coherence.Detail}");

            // 예시의 요청은 서버가 실제로 보내는 것과 글자까지 같다. 만드는 코드가 두 벌이라 여기서 견준다.
            Assert.Contains(
                JsonNode.Parse(request.GetRawText())!.ToJsonString(),
                PlanRequestSuffix.Build(new PlanRequest(bucket, data.InitialFlags(bucket)), data), StringComparison.Ordinal);
        }

        PromptPrefix prefix = PromptPrefix.Build(data, masterdata);
        Assert.Contains("take_order", prefix.Text, StringComparison.Ordinal);
        Assert.True(prefix.TokenCount >= PromptPrefix.TokenFloor, $"프리픽스가 {prefix.TokenCount} 토큰이다.");
    }

    /// <summary>
    /// 명령이 일으키지 않는 효과를 적으면 말해 준다. 검증은 적힌 것을 믿고 지나가지만 런타임은 게임의 이벤트를 기다리므로,
    /// 그 상태를 기다리는 다음 행동이 조용히 건너뛰어진다.
    /// </summary>
    [Theory]
    [InlineData("grants", """{ "command": "PlayAnimation", "animation": "bow" }""", true)]
    [InlineData("grants", """{ "command": "InventoryChange", "item": "order_slip", "amount": -1 }""", true)]
    [InlineData("grants", """{ "command": "InventoryChange", "item": "order_slip", "amount": 1 }""", false)]
    [InlineData("clears", """{ "command": "InventoryChange", "item": "order_slip", "amount": 1 }""", true)]
    [InlineData("clears", """{ "command": "InventoryChange", "item": "order_slip", "amount": -1 }""", false)]
    public void PromisedEffect_IsCheckedAgainstTheCommand(string field, string command, bool warns)
    {
        using WorldFixture world = World();

        world.Edit(root =>
        {
            JsonObject action = JsonNode.Parse(command)!.AsObject();
            action["id"] = "odd_order";
            action["desc"] = "이상한 주문";
            action["gameMinutes"] = 5;
            action[field] = new JsonArray("HasOrder");
            root.At("actions").AsArray().Add(action);
        });

        var bag = new DiagnosticBag();
        Assert.NotNull(WorldCompiler.Compile(world.Directory, bag));
        Assert.Equal(warns, bag.Items.Any(d => d is { Code: "W411", Severity: DiagnosticSeverity.Warning } && d.Pointer == $"/actions/7/{field}/0"));
    }
}
