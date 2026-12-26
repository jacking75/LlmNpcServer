using System.Globalization;
using System.Text;
using Npc.Contracts;
using Npc.Sdk.Sidecar;
using SidecarSample;

Console.OutputEncoding = Encoding.UTF8;

if (Flag("--bundle") is not { } path)
{
    Console.Error.WriteLine(
        "쓰는 법: SidecarSample --bundle <연동 번들> [--port 7010] [--time-scale 60] [--wire 1|2] [--seconds 0] [--start-tick 0]");

    return 2;
}

int timeScale = Number("--time-scale", 60);
int seconds = Number("--seconds", 0);
var start = new Tick(Number("--start-tick", 0));   // 다시 띄울 때 저장해 둔 틱. 실제 게임은 저장 파일에서 읽는다

await using NpcSidecar npc = NpcSidecar.Listen(new SidecarOptions
{
    Bundle = WorldBundle.Load(path),
    Port = Number("--port", 7010),
    TimeScale = timeScale,
    MaxProtocolVersion = Number("--wire", 2),
    Secret = SidecarOptions.SecretFromEnvironment(),
    StartTick = start,
});

using var stop = new CancellationTokenSource();

Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};

if (seconds > 0)
{
    stop.CancelAfter(TimeSpan.FromSeconds(seconds));
}

npc.LinkChanged += s => Console.WriteLine($"연결: {s.State} (세션 {s.Session}, 와이어 v{s.ProtocolVersion})");
npc.Warning += text => Console.WriteLine("주의: " + text);

var game = new MiniGame(npc, timeScale);
var pacer = new TickPacer(start);

Console.WriteLine($"{npc.Port} 포트에서 NPC 서버를 기다린다. NPC {npc.Bundle.Npcs.Length}명.");

while (!stop.IsCancellationRequested)
{
    while (pacer.TryNext(out Tick tick))
    {
        game.Step(tick);

        if (tick.Value % 100 == 0)
        {
            Report();
        }
    }

    Thread.Sleep(1);   // 게임 엔진이면 여기서 한 프레임을 그린다
}

Report();

return 0;

void Report()
{
    SidecarStats s = npc.Stats;

    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
        $"틱 {npc.Now.Value} · {s.State} · 명령 {s.CommandsReceived} (끝냄 {game.Finished}, 남음 {s.CommandsPending}) · "
        + $"사건 {s.EventsSent} · 버림 {s.CommandsDropped + s.RepliesDiscarded} · 주의 {s.Warnings}"));
}

string? Flag(string name) => Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;

int Number(string name, int fallback) =>
    Flag(name) is { } text ? int.Parse(text, CultureInfo.InvariantCulture) : fallback;
