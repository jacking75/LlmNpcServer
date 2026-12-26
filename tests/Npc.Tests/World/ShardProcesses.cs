using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Npc.Host;
using Npc.Host.World;
using Npc.World;
using Npc.World.Storage;

namespace Npc.Tests.World;

/// <summary>
/// 같은 기계에서 도는 진짜 <c>npc-server</c> 프로세스 하나. 샤드 하나를 맡는다.
/// 버릴 때 자기가 띄운 프로세스만 끈다.
/// </summary>
internal sealed class ShardProcess : IDisposable
{
    public const int Population = 60;

    private readonly ConcurrentQueue<string> _output = new();
    private readonly Process _process;

    public ShardProcess(string dir, int shard, int port, string peers)
    {
        (Dir, Port) = (dir, port);
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = TestPaths.RepoRoot,
        };

        // 시험을 부른 셸에 토큰이 있어도 이 프로세스들은 서로 무인증으로 말한다.
        start.Environment.Remove("NPC_ADMIN_TOKEN");

        foreach (string arg in (string[])
        [
            typeof(HostOptions).Assembly.Location, "--loopback", "--no-llm", "--max-speed", "--dev-control",
            "--time-scale", Text(Town.TimeScale), "--npcs", Text(Population), "--days", "0", "--snapshot-interval-s", "0",
            "--masterdata", Town.MasterDataPath, "--planstore", Path.Combine(Town.Root, "planstore"),
            "--world", Town.SimPath, "--world-state", dir, "--port", Text(port),
            "--shard", Text(shard), "--shards", TestPaths.At("deploy", "shards.market-town.json"), "--world-peers", peers,
        ])
        {
            start.ArgumentList.Add(arg);
        }

        _process = Process.Start(start)!;
        _process.OutputDataReceived += (_, e) => _output.Enqueue(e.Data ?? string.Empty);
        _process.ErrorDataReceived += (_, e) => _output.Enqueue(e.Data ?? string.Empty);
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
    }

    public string Dir { get; }

    public int Port { get; }

    public string Output => string.Join('\n', _output);

    /// <summary>스스로 끝났으면 그 코드. 아직 돌면 null.</summary>
    public int? ExitCode => _process.HasExited ? _process.ExitCode : null;

    /// <summary>빈 포트. 시험이 여럿 돌아도 겹치지 않는다.</summary>
    public static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    /// <summary>전원이 꺼진 것처럼 끝낸다.</summary>
    public void Kill()
    {
        if (!_process.HasExited)
        {
            _process.Kill(entireProcessTree: true);
        }

        _process.WaitForExit();
    }

    /// <summary>이 샤드가 보는 전체. 아직 답하지 못하면 null.</summary>
    public async Task<JsonElement?> LookAsync(HttpClient http)
    {
        try
        {
            return await http.GetFromJsonAsync<JsonElement>($"http://127.0.0.1:{Port}{ShardRoutes.Shards}");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            return null;
        }
    }

    /// <summary>존을 넘기라고 한다. 받아들였는가.</summary>
    public async Task<bool> HandOffAsync(HttpClient http, string zone, int to)
    {
        try
        {
            using HttpResponseMessage response = await http.PostAsync(
                $"http://127.0.0.1:{Port}{ShardRoutes.HandOff}?zone={zone}&to={to}", content: null);
            return response.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    public void Dispose()
    {
        Kill();
        _process.Dispose();
    }

    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);
}

/// <summary>샤드 둘 사이의 나쁜 망. 편지를 늦추고, 겹치고, 앞질러 보내고, 잃고, 답만 잃는다.</summary>
internal sealed class BadWire : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly Random _random;
    private readonly Lock _gate = new();
    private int _carried;

    private BadWire(WebApplication app, int port, int seed) => (_app, Port, _random) = (app, port, new Random(seed));

    public int Port { get; }

    /// <summary>편지가 갈 포트. 샤드가 다른 자리에서 다시 서면 바꾼다.</summary>
    public int Target { get; set; }

    /// <summary>망이 나쁜가. 끄면 그대로 전한다.</summary>
    public bool Bad { get; set; } = true;

    /// <summary>한 장도 지나가지 못하게 끊는다.</summary>
    public bool Cut { get; set; }

    public static async Task<BadWire> OpenAsync(int seed)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        int port = ShardProcess.FreePort();
        builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
        WebApplication app = builder.Build();
        var wire = new BadWire(app, port, seed);
        app.MapPost("/{**path}", wire.CarryAsync);
        await app.StartAsync();
        return wire;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        _http.Dispose();
    }

    private async Task CarryAsync(HttpContext context)
    {
        using var body = new MemoryStream();
        await context.Request.Body.CopyToAsync(body);
        byte[] letter = body.ToArray();
        string path = context.Request.Path;
        (int fate, int delay, int echo) = Roll();

        if (Cut || (Bad && fate < 2))
        {
            context.Abort();
            return;
        }

        if (Bad && fate < 5)
        {
            // 사본은 뒤에 떠난 편지보다도 늦게 닿는다. 순서가 뒤집힌다.
            _ = Task.Run(async () =>
            {
                await Task.Delay(echo);
                await SendAsync(path, letter);
            });
        }

        await Task.Delay(Bad ? delay : 0);
        byte[]? reply = await SendAsync(path, letter);

        if (reply is null || (Bad && fate == 9))
        {
            context.Abort();   // 편지는 닿았는데 답만 사라진 것도 여기다.
            return;
        }

        await context.Response.Body.WriteAsync(reply);
    }

    private async Task<byte[]?> SendAsync(string path, byte[] letter)
    {
        try
        {
            using var content = new ByteArrayContent(letter);
            using HttpResponseMessage response = await _http.PostAsync($"http://127.0.0.1:{Target}{path}", content);
            return response.IsSuccessStatusCode ? await response.Content.ReadAsByteArrayAsync() : null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return null;
        }
    }

    private (int Fate, int Delay, int Echo) Roll()
    {
        lock (_gate)
        {
            // 첫 편지는 반드시 겹친다. 나머지는 씨앗이 정한다.
            int fate = _carried++ == 0 ? 2 : _random.Next(10);
            return (fate, _random.Next(150), _random.Next(100, 1_500));
        }
    }
}

/// <summary>저널만 읽어 샤드들을 되살린다. 스냅숏도 프로세스의 말도 믿지 않는다.</summary>
internal static class ShardJournals
{
    /// <param name="afloat">확정됐지만 상대가 아직 받지 않은 기록의 수.</param>
    /// <param name="dirs">샤드 1 부터의 폴더.</param>
    public static IReadOnlyList<string> Audit(out int afloat, params string[] dirs)
    {
        // 프로세스가 읽은 글자 그대로 읽는다. 다시 쓴 JSON 이면 세계의 신원이 달라진다.
        WorldDefinition def = WorldDefinitionParser.Parse(
            File.ReadAllText(Town.SimPath), Town.Data, ShardProcess.Population, Town.TimeScale);
        var people = Town.People(ShardProcess.Population);
        string identity = def.IdentityOf(people, Town.TimeScale);

        WorldState[] states =
            [.. dirs.Select(d => FileWorldStore.Recover(d, def, people, identity, ignoreSnapshots: true).State)];

        afloat = 0;

        foreach (WorldState from in states)
        {
            foreach (WorldState to in states)
            {
                afloat += (int)(from.SentTo(to.Shard).Number - to.ReceivedFrom(from.Shard).Number);
            }
        }

        return ShardAudit.Check(states, [.. dirs.Select(d => ShardMail.Sent(d, identity))]);
    }
}
