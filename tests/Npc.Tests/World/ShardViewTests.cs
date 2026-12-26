using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Npc.Contracts;
using Npc.Host;
using Npc.Host.World;
using Npc.MasterData;
using Npc.Studio;
using Npc.Studio.Services;
using Npc.Tests.Runtime;
using Npc.World.Storage;

namespace Npc.Tests.World;

/// <summary>
/// V2-602 — 나눠 맡은 세계의 샤드 하나가 사람에게 하는 말. 맡지 않은 것을 없는 것이나 빈 것으로 말하면
/// 읽는 사람은 물건이 사라졌다고 본다.
/// </summary>
[Trait("Category", "Persistence")]
[Collection(AllocationCollection.Name)]
public sealed class ShardViewTests : IDisposable
{
    private const string Moved = "farmlands";

    private readonly string _dir = Directory.CreateTempSubdirectory("npc-shard-view-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>존 하나를 넘긴 두 샤드를 세워 둔 채 묻는다. 어긋난 답을 모아 한 번에 보인다.</summary>
    [Fact]
    public async Task EachShard_SpeaksOnlyForWhatItHolds()
    {
        int[] ports = [ShardProcess.FreePort(), ShardProcess.FreePort()];
        await using Seat first = await Seat.OpenAsync(1, ports, Path.Combine(_dir, "s1")), second = await Seat.OpenAsync(2, ports, Path.Combine(_dir, "s2"));
        var waited = Stopwatch.StartNew();

        long landed = long.MaxValue;

        // 받은 기록이 확정되어 읽기 모델에 오를 때까지 조금 더 돈다.
        while (!first.HandedOver(Moved) || !second.HandedOver(Moved) || second.World.State.Tick < (landed = Math.Min(landed, second.World.State.Tick)) + 100)
        {
            Assert.True(waited.Elapsed < TimeSpan.FromSeconds(60), $"{Moved} 가 넘어가지 않았다\n{first.Log}\n{second.Log}");
            await Task.Delay(20);
        }

        // 세운 뒤에 묻는다. 도는 동안에는 묻는 사이에 사람이 건너간다.
        await first.StopAsync();
        await second.StopAsync();

        List<string> wrong = [.. await first.ProblemsAsync(other: 2), .. await second.ProblemsAsync(other: 1)];

        // 짝 맞게 다시 선 샤드가 남의 주민을 한 번 올렸다 내리면, 런타임은 없던 사람을 보았다고 듣는다.
        // 상대도 내린다. 부치던 사람이 그때 닿으면 올라오는 것이 맞다.
        int[] elsewhere = [.. second.Strangers()];
        await first.DisposeAsync();
        await second.DisposeAsync();
        string trace = Path.Combine(_dir, "again.jsonl");
        await using Seat again = await Seat.OpenAsync(2, ports, Path.Combine(_dir, "s2"), "--days", "1", "--link", "record", "--trace", trace);
        Assert.Equal(WorldStart.Paired, again.World.Start);
        await again.StopAsync(cancel: false);
        await again.DisposeAsync();

        wrong.AddRange(File.ReadLines(trace).Select(l => JsonDocument.Parse(l).RootElement)
            .Where(l => l.TryGetProperty("Event", out JsonElement e) && e.ValueKind == JsonValueKind.Object
                && e.GetProperty("Kind").GetInt32() == (int)GameEventKind.NpcSpawned
                && elsewhere.Contains(e.GetProperty("Npc").GetProperty("Value").GetInt32()))
            .Take(1).Select(l => $"다시 선 샤드 2 가 맡지 않은 주민을 올렸다: {l}"));

        Assert.True(wrong.Count == 0, string.Join('\n', wrong));
    }

    /// <summary>웹과 샤드 전문까지 갖춘 서버 하나. 진짜 <c>Program</c> 이 여는 것과 같은 라우트다.</summary>
    private sealed class Seat : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly HttpClient _http;
        private readonly StringWriter _log = new(CultureInfo.InvariantCulture);
        private readonly NpcHost _host;
        private readonly WebApplication _app;
        private readonly string _url;
        private Task _running = Task.CompletedTask;
        private bool _disposed;

        private Seat(int shard, int[] ports, string dir, string[] more)
        {
            _url = $"http://127.0.0.1:{ports[shard - 1]}";
            _http = new HttpClient { BaseAddress = new Uri(_url) };
            string[] args =
            [
                "--loopback", "--no-llm", "--max-speed", "--time-scale", "1200", "--npcs", "60", "--days", "0",
                "--snapshot-interval-s", "0", "--masterdata", Town.MasterDataPath, "--planstore", Path.Combine(Town.Root, "planstore"),
                "--world", Town.SimPath, "--world-state", dir, "--port", $"{ports[shard - 1]}", "--shard", $"{shard}",
                "--shards", TestPaths.At("deploy", "shards.market-town.json"),
                "--world-peers", $"{3 - shard}=http://127.0.0.1:{ports[2 - shard]}", .. more,
            ];
            Assert.True(HostOptions.TryParse(args, out HostOptions options, out string? error), error);
            Assert.True(options.TryResolvePaths(out options, out error), error);

            // 진짜 fsync 와 나쁜 망은 ShardFaultTests 가 본다.
            StandaloneWorld.JournalOpener.Value = path => new Unsynced(path);

            try
            {
                _host = NpcHost.Create(options, TextWriter.Synchronized(_log));
            }
            finally
            {
                StandaloneWorld.JournalOpener.Value = null;
            }

            WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls(_url);
            _app = builder.Build();
            _app.MapStandaloneWorld(World);
            _app.MapShards(World);
        }

        public StandaloneWorld World => _host.World!;

        public string Log => _log.ToString();

        public static async Task<Seat> OpenAsync(int shard, int[] ports, string dir, params string[] more)
        {
            var seat = new Seat(shard, ports, dir, more);
            await seat._app.StartAsync();
            seat.World.StartShards();
            seat._running = Task.Run(() => seat._host.RunAsync(seat._stop.Token));
            return seat;
        }

        /// <summary>이 샤드가 알기에 그 존을 샤드 2 가 맡았는가.</summary>
        public bool HandedOver(string zone)
        {
            Assert.True(World.Definition.Data.Zones.TryGet(zone, out ZoneDef def));
            return World.State.ZoneOwner(def.Code.Value) == 2;
        }

        public async Task StopAsync(bool cancel = true)
        {
            if (cancel)
            {
                await _stop.CancelAsync();
            }

            await _running.WaitAsync(TimeSpan.FromSeconds(60));
        }

        /// <summary>이 샤드가 맡지 않은 주민의 NPC id.</summary>
        public IEnumerable<int> Strangers() =>
            Enumerable.Range(0, World.State.Residents.Length).Where(i => !World.State.Owns(i)).Select(i => World.State.Residents[i].Id);

        /// <summary>이 샤드의 답 가운데 틀린 것.</summary>
        public async Task<ImmutableArray<string>> ProblemsAsync(int other)
        {
            var wrong = ImmutableArray.CreateBuilder<string>();
            string me = $"샤드 {3 - other}";
            var summary = new StringWriter(CultureInfo.InvariantCulture);
            World.Report(summary);
            bool crossed = false;

            foreach (JsonElement good in (await GetAsync(WorldRoutes.Economy)).GetProperty("goods").EnumerateArray())
            {
                long Of(string name) => good.TryGetProperty(name, out JsonElement value) ? value.GetInt64() : 0;
                long away = World.State.Away(GoodOf(good.GetProperty("id").GetString()!));
                crossed |= away != 0;

                if (Of("initial") + Of("produced") - Of("consumed") - Of("discarded") - Of("away") != Of("held"))
                {
                    wrong.Add($"{me} 의 수지가 맞지 않는다: {good}");
                }

                if (away != 0 && !summary.ToString().Contains($"내보냄 {away} ", StringComparison.Ordinal))
                {
                    wrong.Add($"{me} 의 종료 요약에 {good.GetProperty("id")} 의 내보냄 {away} 가 없다");
                }
            }

            Assert.True(crossed, "두 샤드 사이에 오간 것이 없다. 시험이 볼 것이 없다");
            Assert.Empty(World.Status().Broken);

            string[] accounts =
            [
                .. (await GetAsync($"{WorldRoutes.Ledger}?limit=500&kind={(other == 2 ? "Sent" : "Received")}")).GetProperty("entries")
                    .EnumerateArray().SelectMany(e => e.GetProperty("postings").EnumerateArray()).Select(p => p.GetProperty("account").GetString()!),
            ];

            if (!accounts.Contains("away") || accounts.Contains("npc:"))
            {
                wrong.Add($"{me} 의 원장이 다른 샤드를 이렇게 부른다: {string.Join(", ", accounts.Distinct().Take(4))}");
            }

            string[] handed =
            [
                .. (await GetAsync($"{WorldRoutes.History}?limit=500&kind=OwnerChanged")).GetProperty("entries")
                    .EnumerateArray().Select(h => h.GetProperty("what").GetString()!),
            ];

            if (!handed.SequenceEqual([$"zone:{Moved}"]))
            {
                wrong.Add($"{me} 의 역사가 넘어간 존을 이렇게 부른다: {string.Join(", ", handed)}");
            }

            // 맡지 않은 주민은 누구에게 물어야 하는지를 답한다. Studio 도 같은 것을 말한다.
            // 선 순간에 모두가 한쪽에 가 있을 수 있다. 그때 다른 쪽에는 물을 사람이 반드시 있다.
            int[] strangers = [.. Strangers()];
            using var studio = new LiveClient(new StudioOptions(Town.MasterDataPath, "127.0.0.1", 0, ReadOnly: true) { Server = _url });

            foreach (int stranger in strangers.Take(1))
            {
                using HttpResponseMessage answer = await _http.GetAsync(WorldRoutes.Resident.Replace("{npc}", $"{stranger}", StringComparison.Ordinal));
                string body = await answer.Content.ReadAsStringAsync();

                if (answer.StatusCode != HttpStatusCode.NotFound || JsonDocument.Parse(body).RootElement.GetProperty("shard").GetInt32() != other)
                {
                    wrong.Add($"{me} 가 맡지 않은 주민을 이렇게 답한다: {(int)answer.StatusCode} {body}");
                }

                string problem = (await studio.ResidentAsync(stranger)).Problem;

                if (!problem.Contains($"샤드 {other}", StringComparison.Ordinal))
                {
                    wrong.Add($"Studio 가 맡지 않은 주민을 이렇게 말한다: '{problem}'");
                }
            }

            // 맡은 주민은 전처럼 답한다. 샤드 1 이 먼저 서므로 샤드 2 의 사람은 전부 건너는 중일 수 있다.
            foreach (int mine in World.State.Residents.Select(r => r.Id).Except(strangers).Take(1))
            {
                Assert.Equal(mine, (await GetAsync(WorldRoutes.Resident.Replace("{npc}", $"{mine}", StringComparison.Ordinal))).GetProperty("npc").GetInt32());
            }

            return wrong.ToImmutable();
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            await StopAsync();
            await _host.DisposeAsync();
            await _app.DisposeAsync();
            _http.Dispose();
            _stop.Dispose();
            await _log.DisposeAsync();
        }

        private int GoodOf(string id) => Enumerable.Range(0, World.State.GoodCount).First(g => World.Definition.NameOf(g) == id);

        private async Task<JsonElement> GetAsync(string route)
        {
            using HttpResponseMessage answer = await _http.GetAsync(route);
            string body = await answer.Content.ReadAsStringAsync();
            Assert.True(answer.IsSuccessStatusCode, $"{route}: {(int)answer.StatusCode} {body}");
            return JsonDocument.Parse(body).RootElement.Clone();
        }
    }
}
