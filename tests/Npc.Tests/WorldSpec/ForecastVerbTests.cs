using System.Text.Json.Nodes;
using Npc.Studio;
using Npc.Studio.Services;
using Npc.WorldSpec;
using Npc.WorldSpec.Runs;

namespace Npc.Tests.WorldSpec;

/// <summary>V2-108 — <c>npc world forecast</c>. 회차를 돌려 견주는 것이 있어 시간을 재는 시험과 겹치지 않게 한다.</summary>
[Collection(Npc.Tests.Runtime.AllocationCollection.Name)]
public sealed class ForecastVerbTests
{
    private static JsonNode Ask(WorldFixture world, params string[] options)
    {
        (int code, string output, string error) = DiagnosticCatalogTests.Run(
            ["world", "forecast", world.Directory, "--json", .. options]);

        Assert.True(code == 0, error);
        return JsonNode.Parse(output)!;
    }

    /// <summary>
    /// <c>npc forecast</c> 와 같은 시간표를 낸다. 셈이 두 벌이 되면 터미널과 Studio 가 다른 하루를 말한다.
    /// 이름으로 불러도 번호로 불러도 같다.
    /// </summary>
    [Fact]
    public void Timeline_IsTheOneNpcForecastGives()
    {
        using var world = new WorldFixture();
        world.Build();

        JsonNode byName = Ask(world, "--npc", "baker_02", "--horizon", "1d");
        string id = byName["npc"]!["id"]!.ToString();
        (int code, string table, _) = DiagnosticCatalogTests.Run(
            "forecast", "archetype", "baker", "--npc", id, "--masterdata", Path.Combine(world.Generated, "masterdata"));

        Assert.Equal(0, code);
        Assert.Contains(table, DiagnosticCatalogTests.Run("world", "forecast", world.Directory, "--npc", "baker_02").Output, StringComparison.Ordinal);
        Assert.Equal(byName.ToJsonString(), Ask(world, "--npc", id).ToJsonString());
        Assert.Equal(86_400, (int)byName["coveredSeconds"]!);
    }

    /// <summary>
    /// 예상의 하루는 회차가 시작하는 시각에 시작한다. 예상은 시간대의 처음에서, 회차는 <c>initialHour</c> 에서 시작해서
    /// 한 시간씩 밀려 보인 적이 있다. 8 은 아침의 한가운데이고 20 은 폴백의 시간대(아침)가 아니다.
    /// </summary>
    [Theory]
    [InlineData(8)]
    [InlineData(20)]
    public void Day_StartsWhenTheRunDoes(int hour)
    {
        using var world = new WorldFixture();
        world.Edit(root => root.Set("world/time/initialHour", hour.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        world.Build();

        string run = Path.Combine(world.Directory, "reports", "run");
        (int code, _, string error) = DiagnosticCatalogTests.Run("world", "preview", world.Directory, "--out", run);
        Assert.True(code == 0, error);
        int started = RunTimeline.ClockOf(RunManifest.Read(Path.Combine(run, RunFiles.Manifest)), tick: 0).SecondOfDay;

        Assert.Equal(hour * 3600, started);
        Assert.Equal($"{hour:00}:00", (string)Ask(world, "--npc", "blacksmith_01")["timeline"]![0]!["at"]!);

        var options = new StudioOptions(
            Path.Combine(world.Generated, "masterdata"), "127.0.0.1", 0, ReadOnly: true)
        { World = world.Directory };
        using var workspace = new StudioWorkspace(options);
        StudioForecast studio = new StudioForecastService(workspace, new StudioWorld(options, workspace)).Load("blacksmith")!;
        Assert.Equal(started, studio.Forecast.StartClockSeconds);
    }

    /// <summary>
    /// 예상은 선언에 적은 이름으로 말한다. 기본 사전에 없는 장소가 id 로 나와서 "장터" 를 "market" 이라 부른 적이 있다.
    /// 거래는 사는 것인지 파는 것인지 데이터에 없으므로 어느 쪽이라고도 하지 않는다 — 빵을 사 먹는 대장장이를 "빵을 판다" 고 했다.
    /// </summary>
    [Fact]
    public void Captions_UseTheNamesTheWorldGives()
    {
        using var world = new WorldFixture();
        world.Edit(root => root.Set("professions/1/name", "\"편자공\""));
        world.Build();

        string text = DiagnosticCatalogTests.Run("world", "forecast", world.Directory, "--npc", "blacksmith_01").Output;

        Assert.Contains("편자공의 하루", text, StringComparison.Ordinal);
        Assert.Contains("장터로 걸어간다", text, StringComparison.Ordinal);
        Assert.Contains("편자를 6개 만든다", text, StringComparison.Ordinal);
        Assert.Contains("빵을 거래한다", text, StringComparison.Ordinal);
        Assert.Contains("→ 성문\n", text.ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    /// <summary>예상마다 무엇을 놓고 셈했고 어디서 틀릴 수 있는지 적는다. 시간표만 있으면 약속으로 읽힌다.</summary>
    [Fact]
    public void EveryPrediction_StatesItsAssumptionsAndLimits()
    {
        using var world = new WorldFixture();
        world.Build();
        JsonNode forecast = Ask(world, "--npc", "farmer_01");

        foreach (string about in new[] { "timeline", "reactions", "placement" })
        {
            Assert.NotEmpty(forecast[about]!.AsArray());
            Assert.Contains(forecast["assumptions"]!.AsArray(), a => (string)a!["about"]! == about);
            Assert.Contains(forecast["limits"]!.AsArray(), l => (string)l!["about"]! == about);
        }
    }

    /// <summary>
    /// 조건을 바꾸면 예상이 따라 움직인다 (U07). 겁이 없어지면 위협 앞에서 달아나지 않는다. 다시 빌드하기 전에는
    /// 옛 생성물로 셈하지 않고 거절한다.
    /// </summary>
    [Fact]
    public void ChangedCondition_MovesTheForecast()
    {
        using var world = new WorldFixture();
        world.Build();
        Assert.Equal("Flee", Threat(Ask(world, "--npc", "farmer_01")));

        world.Edit(root => root.Set("professions/0/traits/courage", "90"));
        Assert.Contains("W603", DiagnosticCatalogTests.Run("world", "forecast", world.Directory, "--npc", "farmer_01").Error, StringComparison.Ordinal);

        world.Build();
        Assert.NotEqual("Flee", Threat(Ask(world, "--npc", "farmer_01")));

        static string Threat(JsonNode forecast) =>
            (string)forecast["reactions"]!.AsArray().First(r => (string)r!["situation"]! == "threat")!["action"]!;
    }

    [Theory]
    [InlineData("--npc", "baker_99")]
    [InlineData("--npc", "baker_01", "--horizon", "7d")]
    [InlineData("--npc", "baker_01", "--bucket", "Teatime.Peace.Fair")]
    [InlineData]
    public void WhatItCannotForecast_IsRefused(params string[] options)
    {
        using var world = new WorldFixture();
        world.Build();

        Assert.Equal(2, DiagnosticCatalogTests.Run(["world", "forecast", world.Directory, .. options]).Code);
    }
}
