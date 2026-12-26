using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using Npc.Contracts;
using Npc.Gateway;
using Npc.Host.Metrics;
using Npc.Planning;

namespace Npc.Host;

/// <summary>
/// 회차 요약 파일 (<c>--report</c>). 콘솔의 종료 요약과 같은 숫자를 기계가 읽는 모양으로 쓴다.
///
/// <b>같은 입력이면 같아야 하는 것(<c>counts</c>)과 실행마다 다른 것(<c>timing</c>)을 가른다.</b>
/// 섞어 두면 회차를 비교하는 쪽이 벽시계 숫자를 행동 차이로 읽는다.
/// </summary>
internal static class RunReport
{
    /// <summary>파일 형식 이름.</summary>
    public const string Schema = "npc.world.summary/1";

    /// <summary>요약 한 장의 재료.</summary>
    public sealed record Inputs(
        HostOptions Options,
        HostSnapshot Host,
        MetricsSnapshot Metrics,
        string ContentHash,
        string StructuralHash,
        string PrefixSha256,
        string RosterHash,
        long StartTick,
        PlanSetStamp? Plans,
        long SimCommandsDropped,
        string? Issue,
        DecisionRecorder? Decisions,
        ReplayGameServerLink? Replay,
        RunPace? Pace);

    /// <summary>파일로 쓴다. 폴더가 없으면 만든다.</summary>
    public static void Write(string path, Inputs inputs)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(inputs);

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);

        using FileStream file = File.Create(path);
        using var json = new Utf8JsonWriter(file, new JsonWriterOptions
        {
            Indented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });

        HostOptions options = inputs.Options;
        HostSnapshot host = inputs.Host;
        MetricsSnapshot metrics = inputs.Metrics;

        json.WriteStartObject();
        json.WriteString("schema", Schema);
        json.WriteString("version", host.Version);

        json.WriteStartObject("conditions");
        json.WriteString("contentHash", inputs.ContentHash);
        json.WriteString("structuralHash", inputs.StructuralHash);
        json.WriteString("prefixSha256", inputs.PrefixSha256);
        json.WriteString("rosterHash", inputs.RosterHash);
        json.WriteString("link", options.Link.ToString().ToLowerInvariant());
        json.WriteBoolean("gameServer", options.UsesGameServer || options.Link == LinkKind.Tcp);
        json.WriteString("tier", host.Tier);
        json.WriteString("scenario", options.Scenario is { } scenario ? Path.GetFileName(scenario) : null);
        json.WriteNumber("seed", options.Seed);
        json.WriteNumber("npcs", host.Npcs);
        json.WriteNumber("timeScale", options.TimeScale);
        json.WriteNumber("startHour", options.StartHour);
        json.WriteNumber("startTick", inputs.StartTick);

        if (inputs.Plans is { } plans)
        {
            json.WriteStartObject("plans");
            json.WriteNumber("generated", plans.Generated);
            json.WriteNumber("pinned", plans.Pinned);
            json.WriteString("sha256", plans.Sha256);
            json.WriteEndObject();
        }

        json.WriteNumber("days", options.Days);
        json.WriteNumber("failRate", options.FailRate);
        json.WriteNumber("dropRate", options.DropRate);
        json.WriteEndObject();

        json.WriteStartObject("counts");
        json.WriteNumber("ticks", host.TicksProcessed);
        json.WriteNumber("events", host.EventsDrained);
        json.WriteNumber("commands", host.CommandsEmitted);
        json.WriteNumber("steps", host.StepsAdvanced);
        json.WriteNumber("timeouts", host.TimeoutsSynthesized);
        json.WriteNumber("interrupts", host.InterruptsForced);
        json.WriteNumber("deviations", host.Deviations);
        json.WriteNumber("replanQueued", host.ReplanQueued);
        json.WriteNumber("eventGaps", metrics.Link.EventGaps);
        json.WriteNumber("linkCommandsDropped", host.Link.CommandsDropped);
        json.WriteNumber("simCommandsDropped", inputs.SimCommandsDropped);
        json.WriteNumber("llmCalls", host.LlmCalls);
        json.WriteEndObject();

        json.WriteStartObject("timing");
        json.WriteNumber("tickP50Ms", metrics.Tick.P50Ms);
        json.WriteNumber("tickP99Ms", metrics.Tick.P99Ms);
        json.WriteNumber("tickMaxMs", metrics.Tick.MaxMs);
        json.WriteNumber("overruns", metrics.Tick.Overruns);
        json.WriteNumber("bytesPerTick", metrics.Tick.BytesPerTick);
        json.WriteNumber("eventBacklogs", host.EventBacklogs);

        if (inputs.Pace is { MaxSpeed: false } pace)
        {
            json.WriteNumber("lateTicks", pace.LateTicks);
            json.WriteNumber("latestMs", pace.WorstMs);
            json.WriteNumber("latestTick", pace.WorstTick);
        }

        json.WriteEndObject();

        WriteProcess(json);

        if (inputs.Decisions is { } decisions)
        {
            json.WriteStartObject("decisions");
            json.WriteString("file", Path.GetFileName(decisions.Path));
            json.WriteNumber("written", decisions.Written);
            json.WriteNumber("lost", decisions.Lost);

            if (decisions.Error is { } error)
            {
                json.WriteString("error", error);
            }

            json.WriteEndObject();
        }

        if (inputs.Replay is { } replay)
        {
            WriteReplay(json, replay);
        }

        json.WriteStartObject("verdict");
        json.WriteBoolean("ok", inputs.Issue is null);
        json.WriteString("issue", inputs.Issue);
        json.WriteEndObject();

        json.WriteEndObject();
    }

    /// <summary>
    /// 재생이 기록과 같은 명령을 냈는가. <b>다르면 처음 갈라진 자리를 적는다</b> — 뒤는 전부 그 여파라
    /// 몇 건이 다른지는 원인을 찾는 데 도움이 되지 않는다.
    /// </summary>
    /// <summary>프로세스 하나가 쓴 것. NPC 틱과 세계 갱신과 대역이 다 들어 있어 어느 하나의 비용이 아니다.</summary>
    private static void WriteProcess(Utf8JsonWriter json)
    {
        using var process = Process.GetCurrentProcess();

        json.WriteStartObject("process");
        json.WriteNumber("wallMs", (long)(DateTime.Now - process.StartTime).TotalMilliseconds);
        json.WriteNumber("cpuMs", (long)process.TotalProcessorTime.TotalMilliseconds);
        json.WriteNumber("peakWorkingSetBytes", process.PeakWorkingSet64);
        json.WriteNumber("heapBytes", GC.GetTotalMemory(forceFullCollection: false));
        json.WriteNumber("allocatedBytes", GC.GetTotalAllocatedBytes());
        json.WriteNumber("gen0", GC.CollectionCount(0));
        json.WriteNumber("gen1", GC.CollectionCount(1));
        json.WriteNumber("gen2", GC.CollectionCount(2));
        json.WriteNumber("gcPauseMs", GC.GetTotalPauseDuration().TotalMilliseconds);
        json.WriteEndObject();
    }

    private static void WriteReplay(Utf8JsonWriter json, ReplayGameServerLink replay)
    {
        IReadOnlyList<NpcCommand> recorded = replay.RecordedCommands;
        List<NpcCommand> emitted = replay.Commands;
        int common = Math.Min(recorded.Count, emitted.Count);
        int index = 0;

        while (index < common && recorded[index] == emitted[index])
        {
            index++;
        }

        bool match = index == recorded.Count && index == emitted.Count;

        json.WriteStartObject("replay");
        json.WriteNumber("recorded", recorded.Count);
        json.WriteNumber("emitted", emitted.Count);
        json.WriteBoolean("match", match);

        if (!match)
        {
            json.WriteStartObject("firstMismatch");
            json.WriteNumber("index", index);
            WriteCommand(json, "recorded", index < recorded.Count ? recorded[index] : null);
            WriteCommand(json, "emitted", index < emitted.Count ? emitted[index] : null);
            json.WriteEndObject();
        }

        json.WriteEndObject();
    }

    private static void WriteCommand(Utf8JsonWriter json, string name, NpcCommand? command)
    {
        if (command is not { } value)
        {
            json.WriteNull(name);
            return;
        }

        json.WriteStartObject(name);
        json.WriteNumber("tick", value.IssuedAt.Value);
        json.WriteNumber("npc", value.Npc.Value);
        json.WriteString("command", value.Kind.ToString());
        json.WriteNumber("correlation", value.Correlation.Value);
        json.WriteNumber("poi", value.TargetPoi.Value);
        json.WriteEndObject();
    }
}
