using System.Text.Encodings.Web;
using System.Text.Json;
using Npc.Host.Metrics;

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
        long SimCommandsDropped,
        string? Issue,
        DecisionRecorder? Decisions);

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
        json.WriteString("tier", host.Tier);
        json.WriteString("scenario", options.Scenario is { } scenario ? Path.GetFileName(scenario) : null);
        json.WriteNumber("seed", options.Seed);
        json.WriteNumber("npcs", host.Npcs);
        json.WriteNumber("timeScale", options.TimeScale);
        json.WriteNumber("startHour", options.StartHour);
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
        json.WriteEndObject();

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

        json.WriteStartObject("verdict");
        json.WriteBoolean("ok", inputs.Issue is null);
        json.WriteString("issue", inputs.Issue);
        json.WriteEndObject();

        json.WriteEndObject();
    }
}
