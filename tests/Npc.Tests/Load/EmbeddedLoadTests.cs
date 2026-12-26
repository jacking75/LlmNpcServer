using System.Diagnostics;
using System.Globalization;
using System.Text;
using EmbeddedGame;
using Npc.Contracts;
using Npc.Sdk;
using Npc.Tests.Runtime;

namespace Npc.Tests.Load;

/// <summary>
/// SDK 가 게임 루프에서 쓰는 시간과 할당 (V2-205). 서버로 도는 틱의 비용은 <see cref="LoadMatrixTests"/> 가 잰다.
///
/// 한 프레임을 넷으로 가른다 — 게임 자신의 일 · 답하기 · 틱 알리기 · 명령 읽기. 잠금 보조에서 틱 알리기는
/// NPC 틱이 끝나기를 기다리는 시간이고, 자유 주행에서는 넘겨주는 시간뿐이다.
/// 결과는 <c>docs/measurements/v2/embedded_tick.csv</c> 에 남긴다.
/// </summary>
[Collection(AllocationCollection.Name)]
public sealed class EmbeddedLoadTests
{
    private const int Runs = 7;
    private const int WarmupTicks = 100;

    [Fact]
    [Trait("Category", "Load")]
    public async Task Embedded_FrameCostIsRecorded()
    {
        var csv = new StringBuilder(
            "case,mode,npcs,time_scale,run,frames,frame_p50_ms,frame_p99_ms,frame_max_ms,game_p99_ms,report_p99_ms,"
            + "publish_p50_ms,publish_p99_ms,read_p99_ms,allocating_frames,game_thread_bytes_per_frame,process_bytes_per_frame,commands,timeouts\n");

        // 같은 기계의 다른 일이 끼어드는 만큼을 줄인다. tick5000.csv 의 pinned 와 같은 조건이다.
        using var self = Process.GetCurrentProcess();

        if (OperatingSystem.IsWindows())
        {
            self.PriorityClass = ProcessPriorityClass.High;
        }

        // 번갈아 돌린다. 한 조건만 몰아 돌리면 그 사이의 기계 상태가 조건의 차이로 읽힌다.
        for (int run = 1; run <= Runs; run++)
        {
            // 600배속은 서버로 도는 회차(tick5000)와 같은 밀도다. 한 틱이 게임 시간 1분이라 자유 주행에는 쓰지 않는다 —
            // 답이 한 틱 늦으면 짧은 마감을 넘겨 시간 초과를 재게 된다.
            csv.Append(await MeasureAsync(600, TickMode.Lockstep, run));
            csv.Append(await MeasureAsync(60, TickMode.Lockstep, run));
            csv.Append(await MeasureAsync(60, TickMode.FreeRun, run));

            csv.Append(await MeasureSampleAsync(run));
        }

        if (OperatingSystem.IsWindows())
        {
            self.PriorityClass = ProcessPriorityClass.Normal;
        }

        File.WriteAllText(TestPaths.At("docs", "measurements", "v2", "embedded_tick.csv"), csv.ToString());
    }

    private static async Task<string> MeasureAsync(int timeScale, TickMode mode, int run)
    {
        const int Npcs = 5_000;

        await using NpcWorld world = await NpcWorld.OpenAsync(
            TestPaths.MasterData, new WorldOptions { Npcs = Npcs, TimeScale = timeScale, TickMode = mode });

        var game = new BareGame(world, timeScale);
        int frames = 24 * 3600 * Tick.PerSecond / timeScale;
        var samples = new Samples(frames - WarmupTicks);

        for (int tick = 1; tick <= frames; tick++)
        {
            game.Frame(tick, tick > WarmupTicks ? samples : null);

            // 자유 주행은 게임이 앞서 달아난다. 실제 게임의 프레임 간격 대신 여기서 따라오기를 기다린다 (재는 구간 밖).
            while (world.Diagnostics.LastCommittedTick < tick)
            {
                Thread.SpinWait(50);
            }

            if (tick == WarmupTicks)
            {
                samples.Begin();
            }
        }

        samples.End();
        WorldDiagnostics d = world.Diagnostics;

        // 게임 스레드에서 SDK 가 프레임마다 할당하면 게임의 GC 가 NPC 때문에 돈다.
        // 이벤트 통로는 한 번에 가장 많이 실린 만큼 커지므로, 새 최고치를 찍는 프레임 몇 개는 할당한다.
        Assert.True(samples.AllocatingFrames <= 8, $"{mode}: {samples.AllocatingFrames} 프레임이 할당했다.");
        Assert.Equal(0, d.CommandsLost);

        return samples.Row("masterdata", mode, Npcs, timeScale, run, d);
    }

    /// <summary>샘플 게임 그대로. 게임 코드가 섞여 있어 프레임 전체만 잰다.</summary>
    private static async Task<string> MeasureSampleAsync(int run)
    {
        const int TimeScale = 60;
        string path = Path.Combine(AppContext.BaseDirectory, "world");

        await using NpcWorld world = await NpcWorld.OpenAsync(path, new WorldOptions { Npcs = 40, TimeScale = TimeScale, InitialHour = 6 });

        var bridge = new NpcBridge(world, new Village(world.Catalog), (double)TimeScale / Tick.PerSecond);
        int frames = 24 * 3600 * Tick.PerSecond / TimeScale;
        var samples = new Samples(frames - WarmupTicks);

        for (int tick = 1; tick <= frames; tick++)
        {
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            bridge.Update(new Tick(tick));
            long end = Stopwatch.GetTimestamp();

            if (tick > WarmupTicks)
            {
                samples.Add(start, start, start, end, end, GC.GetAllocatedBytesForCurrentThread() - bytes);
            }
            else if (tick == WarmupTicks)
            {
                samples.Begin();
            }
        }

        samples.End();

        return samples.Row("embedded_game", TickMode.Lockstep, 40, TimeScale, run, world.Diagnostics);
    }

    /// <summary>게임 규칙이 없는 게임. 이동은 거리만큼 걸리고 나머지는 다음 틱에 끝난다. 할당하지 않는다.</summary>
    private sealed class BareGame
    {
        private const double MetersPerSecond = 1.4;

        private readonly NpcWorld _world;
        private readonly double _metersPerTick;
        private readonly NpcCommand[] _buffer = new NpcCommand[256];
        private readonly NpcCommand[] _doing;
        private readonly long[] _dueAt;
        private readonly WorldPos[] _position;
        private readonly WorldPos[] _places;

        public BareGame(NpcWorld world, int timeScale)
        {
            _world = world;
            _metersPerTick = MetersPerSecond * timeScale / Tick.PerSecond;

            int npcs = world.Catalog.Npcs.Max(n => n.Id.Value) + 1;
            _doing = new NpcCommand[npcs];
            _dueAt = new long[npcs];
            _position = new WorldPos[npcs];
            _places = new WorldPos[world.Catalog.Places.Max(p => p.Id.Value) + 1];

            foreach (NpcInfo npc in world.Catalog.Npcs)
            {
                _position[npc.Id.Value] = npc.Position;
            }

            foreach (PlaceInfo place in world.Catalog.Places)
            {
                _places[place.Id.Value] = place.Position;
            }
        }

        public void Frame(long tick, Samples? samples)
        {
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();

            // 게임의 일 — 끝난 것을 앞으로 모은다.
            int due = 0;

            for (int i = 0; i < _dueAt.Length; i++)
            {
                if (_dueAt[i] != 0 && _dueAt[i] <= tick)
                {
                    _due[due++] = i;
                    _dueAt[i] = 0;

                    if (_doing[i].Kind == NpcCommandKind.MoveTo && _doing[i].TargetPoi.Value != 0)
                    {
                        _position[i] = _places[_doing[i].TargetPoi.Value];
                    }
                }
            }

            long worked = Stopwatch.GetTimestamp();

            for (int i = 0; i < due; i++)
            {
                _world.ReportDone(in _doing[_due[i]]);
            }

            long reported = Stopwatch.GetTimestamp();
            _world.PublishTick(new Tick(tick));
            long published = Stopwatch.GetTimestamp();

            while (_world.TryReadCommands(_buffer, out int count))
            {
                for (int i = 0; i < count; i++)
                {
                    ref readonly NpcCommand command = ref _buffer[i];
                    _doing[command.Npc.Value] = command;
                    _dueAt[command.Npc.Value] = tick + TicksFor(in command);
                }
            }

            samples?.Add(start, worked, reported, published, Stopwatch.GetTimestamp(), GC.GetAllocatedBytesForCurrentThread() - bytes);
        }

        private readonly int[] _due = new int[8_192];

        private long TicksFor(in NpcCommand command)
        {
            if (command.Kind != NpcCommandKind.MoveTo || command.TargetPoi.Value == 0)
            {
                return 1;
            }

            WorldPos from = _position[command.Npc.Value];
            WorldPos to = _places[command.TargetPoi.Value];
            double meters = Math.Sqrt(((to.X - from.X) * (to.X - from.X)) + ((to.Z - from.Z) * (to.Z - from.Z)));

            return Math.Max(1, (long)Math.Ceiling(meters / _metersPerTick));
        }
    }

    private sealed class Samples(int capacity)
    {
        private readonly double[][] _ms = [.. Enumerable.Range(0, 5).Select(_ => new double[capacity])];
        private int _count;
        private long _gameBytes;
        private long _processBytes;

        public int AllocatingFrames { get; private set; }

        public void Begin()
        {
            _processBytes = GC.GetTotalAllocatedBytes(precise: true);
        }

        public void End()
        {
            _processBytes = GC.GetTotalAllocatedBytes(precise: true) - _processBytes;
        }

        public void Add(long start, long worked, long reported, long published, long read, long bytes)
        {
            _gameBytes += bytes;
            AllocatingFrames += bytes > 0 ? 1 : 0;
            _ms[0][_count] = Stopwatch.GetElapsedTime(start, read).TotalMilliseconds;
            _ms[1][_count] = Stopwatch.GetElapsedTime(start, worked).TotalMilliseconds;
            _ms[2][_count] = Stopwatch.GetElapsedTime(worked, reported).TotalMilliseconds;
            _ms[3][_count] = Stopwatch.GetElapsedTime(reported, published).TotalMilliseconds;
            _ms[4][_count] = Stopwatch.GetElapsedTime(published, read).TotalMilliseconds;
            _count++;
        }

        public string Row(string name, TickMode mode, int npcs, int timeScale, int run, WorldDiagnostics d)
        {
            foreach (double[] series in _ms)
            {
                Array.Sort(series, 0, _count);
            }

            return string.Create(
                CultureInfo.InvariantCulture,
                $"{name},{mode},{npcs},{timeScale},{run},{_count},{At(0, 0.5):0.####},{At(0, 0.99):0.####},{At(0, 1):0.####},"
                + $"{At(1, 0.99):0.####},{At(2, 0.99):0.####},{At(3, 0.5):0.####},{At(3, 0.99):0.####},{At(4, 0.99):0.####},{AllocatingFrames},"
                + $"{(double)_gameBytes / _count:0.#},{(double)_processBytes / _count:0.#},{d.CommandsIssued},{d.Timeouts}\n");
        }

        private double At(int series, double quantile) =>
            _ms[series][Math.Clamp((int)Math.Ceiling(quantile * _count) - 1, 0, _count - 1)];
    }
}
