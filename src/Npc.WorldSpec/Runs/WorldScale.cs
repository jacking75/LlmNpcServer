using System.Collections.Immutable;

namespace Npc.WorldSpec.Runs;

/// <summary>
/// 회차 하나의 크기와 밀도. 주민 수가 다른 회차는 조건이 달라 원인을 가릴 수 없으므로 <b>한 사람당으로만 견준다.</b>
/// </summary>
/// <param name="Name">폴더의 이름.</param>
/// <param name="WorldId">세계.</param>
/// <param name="Residents">주민 수.</param>
/// <param name="Days">기록이 있는 날의 수.</param>
/// <param name="Tiers">처리 등급마다의 주민 수. 끝난 순간의 것이고, 이것을 적지 않던 서버의 보고서면 비어 있다.</param>
/// <param name="Talks">대화.</param>
/// <param name="Helps">나눔.</param>
/// <param name="Trades">이루어진 거래.</param>
/// <param name="Refused">안 된 거래.</param>
/// <param name="Relations">관계 줄.</param>
/// <param name="Facts">역사에 적힌 사건.</param>
/// <param name="Records">원장의 줄.</param>
/// <param name="Ticks">틱 수.</param>
/// <param name="Timing">세계 갱신에 든 시간. 벽시계라 돌릴 때마다 다르다.</param>
/// <param name="Openable">회차 조건이 같이 있어 열어 볼 수 있는가.</param>
public sealed record WorldScale(
    string Name, string WorldId, int Residents, int Days, ImmutableSortedDictionary<string, int> Tiers, long Talks, long Helps,
    long Trades, long Refused, int Relations, long Facts, long Records, long Ticks, WorldTiming Timing,
    bool Openable)
{
    /// <summary>회차 폴더에서 읽는다. 다른 기록은 열지 않으므로 큰 회차도 빠르다.</summary>
    /// <param name="folder">폴더. <c>simulation.json</c> 만 있으면 되고 회차 조건(<c>run.json</c>)이 없어도 된다.</param>
    /// <returns>사회를 기록한 세계의 보고서가 없으면 null.</returns>
    public static WorldScale? Read(string folder)
    {
        string path = Path.Combine(folder, RunFiles.Simulation);

        if (!File.Exists(path) || EconomyReport.Read(path) is not { Social: { } social, Timing: { } timing } report)
        {
            return null;
        }

        return new WorldScale(
            Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)), report.WorldId, report.Residents, social.TalksByDay.Count,
            report.Tiers,
            social.TalksByDay.Values.Sum(v => (long)v), social.HelpsByDay.Values.Sum(v => (long)v),
            report.Series.Points.Sum(p => (long)p.Trades), report.Series.Points.Sum(p => (long)p.Refused),
            social.Relations, report.History?.Count ?? 0, report.Seq, report.Tick, timing,
            RunRecord.IsRunFolder(folder));
    }
}
