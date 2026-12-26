using System.Text.Json.Nodes;
using Npc.World;

namespace Npc.Tests.World;

/// <summary>V2-401 — 세계 규칙 파일. 틀린 정의는 기동하지 않고, 틀린 곳을 전부 한 번에 댄다.</summary>
public sealed class WorldDefinitionTests
{
    public static TheoryData<string, string> Broken => new()
    {
        { """{"schema":"npc.world.sim/2"}""", "/schema" },
        { """{"prices":{}}""", "/prices" },
        { """{"goods":["bread","moonstone"]}""", "/goods/1" },
        { """{"accounts":[{"id":"a","role":"bank","coins":1}]}""", "/accounts/0/role" },
        { """{"accounts":[{"id":"a","role":"market","places":["market"]},{"id":"b","role":"market","places":["market"]}]}""", "/accounts/1/places" },
        { """{"sources":[{"id":"s","item":"wheat","places":["nowhere"],"stock":1,"max":1,"perDay":1}]}""", "/sources/0/places" },
        { """{"accounts":[1]}""", "/accounts/0" },
        { """{"substitutes":["bread"]}""", "/substitutes/0" },
        { """{"transfers":[1]}""", "/transfers/0" },
        { """{"recipes":["gold"]}""", "/recipes/0" },
        { """{"markets":[{"account":"market","goods":[{"item":"bread","basePrice":8,"minPrice":9,"maxPrice":32,"targetStock":10}]}]}""", "/markets/0/goods/0" },
        { """{"markets":[{"account":"town_hall","goods":[{"item":"bread","basePrice":8,"minPrice":4,"maxPrice":32,"targetStock":10}]}]}""", "/markets/0/account" },
        { """{"routes":[{"id":"r","from":"granary","to":"granary","item":"wheat","batch":1,"reorderBelow":1,"travelMinutes":1}]}""", "/routes/0" },
        { """{"transfers":[{"id":"t","from":"town_hall","toProfession":"wizard","coins":1,"everyHours":24}]}""", "/transfers/0" },
        { """{"traders":[{"profession":"farmer","sells":["coin"]}]}""", "/traders/0/sells" },
    };

    [Fact]
    public void Sample_Parses()
    {
        WorldDefinition def = Town.Define(1_000);

        Assert.Equal("coin", def.NameOf(WorldDefinition.Currency));
        Assert.All(def.Markets, m => Assert.InRange(m.BasePrice, m.MinPrice, m.MaxPrice));
    }

    [Theory]
    [MemberData(nameof(Broken))]
    public void Broken_IsRefusedAtTheSpot(string patch, string pointer)
    {
        var e = Assert.Throws<WorldDefinitionException>(() => Town.Define(1_000, json =>
        {
            foreach ((string key, JsonNode? value) in JsonNode.Parse(patch)!.AsObject().ToArray())
            {
                json[key] = value!.DeepClone();
            }
        }));

        Assert.Contains(e.Problems, p => p.Pointer.StartsWith(pointer, StringComparison.Ordinal));
    }

    [Fact]
    public void Problems_AreReportedTogether()
    {
        var e = Assert.Throws<WorldDefinitionException>(() => Town.Define(1_000, json =>
        {
            json["goods"]!.AsArray().Add("moonstone");
            json["typo"] = 1;
        }));

        Assert.True(e.Problems.Length >= 2, e.Message);
    }

    /// <summary>인구를 줄이면 재고와 돈도 같이 준다. 안 그러면 100명짜리 마을에서 천 명분의 빵이 썩는다.</summary>
    [Fact]
    public void Quantities_FollowThePopulation()
    {
        WorldDefinition small = Town.Define(100), full = Town.Define(1_000);

        for (int m = 0; m < full.Markets.Length; m++)
        {
            Assert.Equal(full.Markets[m].TargetStock, small.Markets[m].TargetStock * 10);
            Assert.Equal(full.Markets[m].BasePrice, small.Markets[m].BasePrice);
        }
    }

    /// <summary>정의·주민·배속 중 하나만 달라도 다른 세계다. 저널을 남의 세계에 잇지 않는 근거다.</summary>
    [Fact]
    public void Identity_ChangesWithAnythingThatChangesTheWorld()
    {
        WorldDefinition def = Town.Define(100);
        string identity = def.IdentityOf(Town.People(100), Town.TimeScale);

        Assert.Equal(identity, Town.Define(100).IdentityOf(Town.People(100), Town.TimeScale));
        Assert.NotEqual(identity, def.IdentityOf(Town.People(99), Town.TimeScale));
        Assert.NotEqual(identity, def.IdentityOf(Town.People(100), Town.TimeScale * 2));
        Assert.NotEqual(identity, Town.Define(100, j => j["periodMinutes"] = 30).IdentityOf(Town.People(100), Town.TimeScale));
    }
}
