using System.Text.Json.Nodes;
using Npc.MasterData;

namespace Npc.Tests.MasterData;

/// <summary>
/// 코어 플래그가 엔진과 어긋난 세계는 기동하지 않는다 (V2-114).
/// 받아 주면 엔진이 <c>AtHome</c> 으로 읽는 bit 가 그 세계에서는 다른 뜻이 된다.
/// </summary>
public sealed class CoreVocabularyTests
{
    /// <summary>사유에 <b>무엇이 어긋났는지</b>가 있어야 한다. "플래그가 다르다" 만으로는 못 고친다.</summary>
    [Theory]
    [InlineData("missing", "AtHome (bit 0) 이 없다")]
    [InlineData("moved", "AtHome 의 bit 가 45 인데 빌드는 0 이다")]
    [InlineData("taken", "MyState 가 코어 플래그 AtHome 의 bit 0 을 쓴다")]
    [InlineData("duplicate", "bit 45 가 중복이다")]
    [InlineData("range", "bit 64 이 0~63 범위를 벗어난다")]
    [InlineData("reserved", "'None' 를 쓸 수 없다")]
    public void MismatchedWorld_FailsToLoad(string change, string expected)
    {
        JsonNode root = JsonNode.Parse(File.ReadAllText(Path.Combine(TestPaths.MasterData, "world_flags.json")))!;
        JsonArray flags = root["flags"]!.AsArray();
        JsonNode home = flags.Single(flag => (string?)flag!["id"] == "AtHome")!;

        switch (change)
        {
            case "missing": flags.Remove(home); break;
            case "moved": home["bit"] = 45; break;
            case "taken": home["id"] = "MyState"; break;
            case "duplicate": flags.Add(Flag("A", 45)); flags.Add(Flag("B", 45)); break;
            case "range": flags.Add(Flag("A", 64)); break;
            default: flags.Add(Flag("None", 45)); break;
        }

        InvalidDataException error = Assert.Throws<InvalidDataException>(
            () => CoreVocabulary.ParseWorldFlags(root.ToJsonString()));

        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    private static JsonObject Flag(string id, int bit) => new() { ["bit"] = bit, ["id"] = id };
}
