using System.Text.Json;

namespace Npc.WorldSpec.Runs;

/// <summary>갈라진 자리의 명령 한쪽.</summary>
/// <param name="Tick">낸 틱.</param>
/// <param name="Npc">전역 NPC id.</param>
/// <param name="Command">명령 종류.</param>
/// <param name="Correlation">상관 ID.</param>
/// <param name="Poi">대상 장소의 번호. 없으면 0.</param>
public sealed record ReplayCommand(long Tick, int Npc, string Command, uint Correlation, ushort Poi);

/// <summary>재생 결과.</summary>
/// <param name="Recorded">기록에 있던 명령 수.</param>
/// <param name="Emitted">재생이 낸 명령 수.</param>
/// <param name="Match">전부 같은가.</param>
/// <param name="FirstMismatch">처음 갈라진 명령의 순번(0 부터). 같으면 null.</param>
/// <param name="Expected">그 자리에 기록돼 있던 명령. 재생이 더 냈으면 null.</param>
/// <param name="Actual">그 자리에 재생이 낸 명령. 재생이 덜 냈으면 null.</param>
public sealed record ReplayResult(
    int Recorded, int Emitted, bool Match, int? FirstMismatch, ReplayCommand? Expected, ReplayCommand? Actual)
{
    /// <summary>서버 요약의 <c>replay</c> 절에서 읽는다.</summary>
    public static ReplayResult From(JsonElement replay)
    {
        bool match = replay.GetProperty("match").GetBoolean();
        JsonElement first = match ? default : replay.GetProperty("firstMismatch");

        return new ReplayResult(
            replay.GetProperty("recorded").GetInt32(),
            replay.GetProperty("emitted").GetInt32(),
            match,
            match ? null : first.GetProperty("index").GetInt32(),
            match ? null : CommandOf(first.GetProperty("recorded")),
            match ? null : CommandOf(first.GetProperty("emitted")));
    }

    private static ReplayCommand? CommandOf(JsonElement command) =>
        command.ValueKind == JsonValueKind.Null
            ? null
            : new ReplayCommand(
                command.GetProperty("tick").GetInt64(),
                command.GetProperty("npc").GetInt32(),
                command.GetProperty("command").GetString()!,
                command.GetProperty("correlation").GetUInt32(),
                command.GetProperty("poi").GetUInt16());
}
