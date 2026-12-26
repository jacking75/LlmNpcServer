using System.Diagnostics;
using System.Text.Json;
using Npc.Tests.Runtime;

namespace Npc.Tests.World;

/// <summary>
/// V2-603 — 같은 기계의 진짜 프로세스 둘로 본다. 확정은 진짜 디스크이고 편지는 진짜 소켓을 지난다.
/// <b>다른 기계 사이의 시험이 아니다</b> (V2-908).
/// </summary>
[Trait("Category", "FaultInjection")]
[Collection(AllocationCollection.Name)]
public sealed class ShardFaultTests : IDisposable
{
    private static readonly string[] s_zones = ["town_center", "farmlands", "riverside", "highland"];

    private readonly string _dir = Directory.CreateTempSubdirectory("npc-shards-").FullName;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(8) };
    private readonly List<ShardProcess> _processes = [];

    public void Dispose()
    {
        _processes.ForEach(p => p.Dispose());
        _http.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    /// <summary>
    /// 나쁜 망 위에서 존을 이리저리 넘기다가 한쪽을 죽이고, 다른 쪽이 혼자 조금 더 돈 뒤에 그쪽도 죽인다.
    /// 둘 다 멈춘 그 순간의 저널을 센다 — 건너는 중인 것이 있어도 중복과 유실은 없어야 한다.
    /// </summary>
    [Fact]
    public async Task KilledDuringHandoff_NothingIsDuplicatedOrLost()
    {
        await using BadWire toFirst = await BadWire.OpenAsync(seed: 1), toSecond = await BadWire.OpenAsync(seed: 2);

        for (int round = 0; round < 4; round++)
        {
            ShardProcess first = Start(1, toFirst, toSecond), second = Start(2, toSecond, toFirst);
            await UntilAsync(
                async () => IsOpen(await first.LookAsync(_http)) && IsOpen(await second.LookAsync(_http)), "샤드가 서지 않았다");

            // 홀수 라운드에는 망이 아주 끊긴 채 넘긴다. 확정됐는데 떠나지 못한 것이 반드시 있을 때 죽는다.
            bool cut = round % 2 == 1;
            string zone = s_zones[round];
            await UntilAsync(
                async () => Owner(await first.LookAsync(_http), zone) == 1 || Owner(await second.LookAsync(_http), zone) == 2,
                $"{zone} 가 어디에도 닿지 않는다");
            (toFirst.Cut, toSecond.Cut) = (cut, cut);
            await UntilAsync(
                async () => await first.HandOffAsync(_http, zone, 2) || await second.HandOffAsync(_http, zone, 1), $"{zone} 를 넘기지 못한다");

            if (cut)
            {
                await UntilAsync(
                    async () => !Settled(await first.LookAsync(_http)) || !Settled(await second.LookAsync(_http)), "보낼 것이 확정되지 않는다");
            }

            // 짝수 라운드에서는 확정됐는지, 편지가 떠났는지, 상대가 받았는지가 그때그때 다르다.
            (ShardProcess dies, ShardProcess lingers) = round < 2 ? (first, second) : (second, first);
            dies.Kill();
            await Task.Delay(100 * round);
            lingers.Kill();
            (toFirst.Cut, toSecond.Cut) = (false, false);

            Assert.Empty(ShardJournals.Audit(out int crossing, first.Dir, second.Dir));
            Assert.True(!cut || crossing > 0, "건너는 중인 것이 없을 때 죽었다. 시험이 보려던 순간이 아니다");
        }

        (toFirst.Bad, toSecond.Bad) = (false, false);
        ShardProcess one = Start(1, toFirst, toSecond), two = Start(2, toSecond, toFirst);
        await UntilAsync(
            async () => Settled(await one.LookAsync(_http)) && Settled(await two.LookAsync(_http)), "망이 나아도 건너던 것이 닿지 않는다");
        Assert.Null(Fault(await one.LookAsync(_http)));
        Assert.Null(Fault(await two.LookAsync(_http)));
        one.Kill();
        two.Kill();
        Assert.Empty(ShardJournals.Audit(out _, one.Dir, two.Dir));
    }

    /// <summary>샤드 2 의 폴더 사본이 다른 자리에서 같이 돈다. 하나만 남고, 남은 쪽과 상대의 저널은 온전하다.</summary>
    [Fact]
    public async Task TwoWritersOfOneShard_OneStopsItself()
    {
        await using BadWire toFirst = await BadWire.OpenAsync(seed: 3), toSecond = await BadWire.OpenAsync(seed: 4);
        (toFirst.Bad, toSecond.Bad) = (false, false);
        ShardProcess first = Start(1, toFirst, toSecond), second = Start(2, toSecond, toFirst);
        await UntilAsync(async () => Owner(await second.LookAsync(_http), "farmlands") == 2, "첫 이전이 끝나지 않았다");

        // 같은 폴더를 둘이 열 수는 없다.
        ShardProcess intruder = Start(2, toSecond, toFirst, own: false);
        await UntilAsync(() => Task.FromResult(intruder.ExitCode is not null), "같은 폴더를 연 둘째가 끝나지 않았다");
        Assert.NotEqual(0, intruder.ExitCode);

        // 폴더를 베끼면 열린다. 그때는 상대가 가린다.
        second.Kill();
        string copy = Path.Combine(_dir, "copy");
        CopyFolder(second.Dir, copy);
        second = Start(2, toSecond, toFirst);
        ShardProcess twin = Start(2, toSecond, toFirst, own: false, dir: copy);

        await UntilAsync(
            async () => Fault(await second.LookAsync(_http)) is not null || Fault(await twin.LookAsync(_http)) is not null,
            "둘 다 멈추지 않았다");

        bool secondStopped = Fault(await second.LookAsync(_http)) is not null;
        ShardProcess survivor = secondStopped ? twin : second;
        toSecond.Target = survivor.Port;

        // 남은 쪽은 계속 산다 — 한 번 더 넘겨받고 멈추지 않는다.
        await UntilAsync(async () => await first.HandOffAsync(_http, "riverside", 2), "샤드 1 이 넘기지 못한다");
        await UntilAsync(async () => Owner(await survivor.LookAsync(_http), "riverside") == 2, "남은 쪽이 받지 못한다");
        Assert.Null(Fault(await survivor.LookAsync(_http)));
        Assert.Null(Fault(await first.LookAsync(_http)));

        _processes.ForEach(p => p.Kill());
        Assert.Empty(ShardJournals.Audit(out _, first.Dir, survivor.Dir));
    }

    private ShardProcess Start(int shard, BadWire inbound, BadWire outbound, bool own = true, string? dir = null)
    {
        int port = ShardProcess.FreePort();

        if (own)
        {
            inbound.Target = port;
        }

        var process = new ShardProcess(dir ?? Path.Combine(_dir, $"s{shard}"), shard, port, $"{3 - shard}=http://127.0.0.1:{outbound.Port}");
        _processes.Add(process);
        return process;
    }

    private async Task UntilAsync(Func<Task<bool>> done, string otherwise)
    {
        var waited = Stopwatch.StartNew();

        while (!await done())
        {
            Assert.True(
                waited.Elapsed < TimeSpan.FromSeconds(60),
                $"{otherwise}\n{string.Join("\n────\n", _processes.Select(p => $"exit {p.ExitCode}\n{p.Output}"))}");
            await Task.Delay(50);
        }
    }

    private static bool IsOpen(JsonElement? view) => view is { } v && v.GetProperty("open").GetBoolean();

    private static string? Fault(JsonElement? view) => view?.GetProperty("fault").GetString();

    private static int Owner(JsonElement? view, string zone) => view is not { } v ? 0 : v.GetProperty("zones").EnumerateArray()
        .First(z => z.GetProperty("zone").GetString() == zone).GetProperty("owner").GetInt32();

    private static bool Settled(JsonElement? view) =>
        IsOpen(view) && view is { } v && v.GetProperty("peers").EnumerateArray().All(p => p.GetProperty("waiting").GetInt32() == 0);

    private static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);

        foreach (string file in Directory.GetFiles(from))
        {
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        }
    }
}
