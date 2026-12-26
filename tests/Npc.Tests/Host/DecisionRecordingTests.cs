using System.Text.Json;
using Npc.Core;
using Npc.Host;
using Npc.Tests.Runtime;

namespace Npc.Tests.Host;

/// <summary>
/// <c>--decisions</c> · <c>--report</c>. 기록은 행동을 바꾸지 않아야 하고, 같은 입력이면 같은 번호여야 한다.
/// </summary>
[Trait("Category", "Determinism")]
[Collection(AllocationCollection.Name)]
public sealed class DecisionRecordingTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("npc-decisions-").FullName;

    /// <inheritdoc/>
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public async Task Recording_DoesNotChangeBehaviour_AndIsReproducible()
    {
        await RunAsync("off", record: false);
        await RunAsync("a", record: true);
        await RunAsync("b", record: true);

        byte[] off = await File.ReadAllBytesAsync(Path.Combine(_dir, "off.link"));
        byte[] on = await File.ReadAllBytesAsync(Path.Combine(_dir, "a.link"));

        Assert.True(off.AsSpan().SequenceEqual(on), "기록을 켰더니 명령·이벤트 열이 달라졌다");

        byte[] a = await File.ReadAllBytesAsync(Path.Combine(_dir, "a.decisions"));
        byte[] b = await File.ReadAllBytesAsync(Path.Combine(_dir, "b.decisions"));

        Assert.True(a.AsSpan().SequenceEqual(b), "같은 입력인데 결정 기록이 다르다");

        // ── 내용 ── 종류가 전부 나오고 번호에 구멍이 없어야 "기록이 있다" 고 말할 수 있다.
        List<JsonElement> lines = [.. File.ReadLines(Path.Combine(_dir, "a.decisions"))
            .Select(line => JsonDocument.Parse(line).RootElement)];

        JsonElement end = lines[^1];
        JsonElement[] decisions = [.. lines.Skip(1).SkipLast(1)];

        Assert.Equal(0, end.GetProperty("lost").GetInt64());
        Assert.Equal(decisions.Length, end.GetProperty("written").GetInt64());
        Assert.Equal(
            Enumerable.Range(1, decisions.Length).Select(i => (long)i),
            decisions.Select(d => d.GetProperty("id").GetInt64()));

        var kinds = decisions.Select(d => d.GetProperty("kind").GetString()).ToHashSet();

        Assert.Empty(Enum.GetNames<DecisionKind>().Except(["None"]).Except(kinds!));

        // 존 상태 변화가 부른 교체는 그 이벤트까지 되짚을 수 있어야 한다.
        JsonElement zone = decisions.First(d => d.GetProperty("cause").GetString() == "ZoneState");
        JsonElement swap = decisions.First(d =>
            d.TryGetProperty("parent", out JsonElement parent)
            && parent.GetInt64() == zone.GetProperty("id").GetInt64());

        Assert.True(zone.GetProperty("sequence").GetInt64() > 0);
        Assert.Equal("PlanSwap", swap.GetProperty("kind").GetString());

        // 원인을 못 찾은 결정이 있으면 어느 배선이 빠졌다는 뜻이다.
        Assert.DoesNotContain(decisions, d => d.GetProperty("cause").GetString() == "Unknown");
    }

    private async Task RunAsync(string name, bool record)
    {
        string[] args =
        [
            "--npcs", "100", "--time-scale", "600", "--days", "1", "--max-speed", "--no-dashboard", "--no-llm",
            "--restore", "none", "--snapshot-interval-s", "0", "--fail-rate", "0.05", "--drop-rate", "0.02",
            "--scenario", TestPaths.At("scenarios", "siege.jsonl"),
            "--link", "record", "--trace", Path.Combine(_dir, name + ".link"),
            "--report", Path.Combine(_dir, name + ".summary"),
            .. record ? ["--decisions", Path.Combine(_dir, name + ".decisions")] : Array.Empty<string>(),
        ];

        Assert.True(HostOptions.TryParse(args, out HostOptions options, out string? error), error);

        await using NpcHost host = NpcHost.Create(options with { MasterData = TestPaths.MasterData }, TextWriter.Null);

        await host.RunAsync(CancellationToken.None);
        host.Report(TextWriter.Null);

        using JsonDocument summary = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(_dir, name + ".summary")));

        Assert.True(summary.RootElement.GetProperty("counts").GetProperty("commands").GetInt64() > 0);
        Assert.Equal(record, summary.RootElement.TryGetProperty("decisions", out _));
    }
}
