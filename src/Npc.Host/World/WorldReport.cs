using System.Text.Encodings.Web;
using System.Text.Json;

namespace Npc.Host.World;

/// <summary>
/// 끝난 회차의 세계 보고서 (<c>--world-report</c>). 두 회차를 견줄 때 읽는다.
/// <c>timing</c> 말고는 같은 입력이면 같다.
/// </summary>
internal static class WorldReport
{
    /// <summary>파일 형식 이름.</summary>
    public const string Schema = "npc.world.report/1";

    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>파일로 쓴다. 대역이 멈춘 뒤에 부른다.</summary>
    public static void Write(string path, StandaloneWorld world)
    {
        ArgumentNullException.ThrowIfNull(world);

        WorldStatusView s = world.Status();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);

        File.WriteAllText(path, JsonSerializer.Serialize(
            new
            {
                schema = Schema,
                s.WorldId,
                s.Tick,
                s.Epoch,
                s.Seq,
                s.Residents,
                s.StateHash,
                s.Fault,
                s.Broken,
                snapshot = new { s.SnapshotTick, s.SnapshotFailures, s.SnapshotError },
                economy = world.Economy(),
                series = world.Series(),
                trips = world.Trips(),
                refusals = world.Refusals(),
                groups = world.Groups(),
                tiers = Enumerable.Range(0, world.State.Residents.Length).Where(world.State.Owns).CountBy(world.State.TierOf).OrderBy(t => t.Key)
                    .ToDictionary(t => t.Key.ToString(), t => t.Value),
                social = world.Social(),
                proposals = world.Proposed(),
                history = world.History(Math.Max(0, world.State.HistoryCount - StandaloneWorld.MaxPage), StandaloneWorld.MaxPage, null),
                timing = new { s.CostP50Ms, s.CostP99Ms, s.CostMaxMs, s.CostBytesPerTick },
            },
            s_json));
    }
}
