using System.Globalization;
using Npc.Core;
using Npc.Planning;

namespace Npc.Host.Observability;

/// <summary>
/// 예산 경보를 콘솔에 옮긴다. 같은 까닭이 이어지면 처음 한 줄만 바로 적고, 그 뒤는 1분에 합계 한 줄이다.
///
/// 재계획 요청이 예산보다 많은 것은 늘 있는 일이다. 건마다 적으면 초당 640줄이 나와 하루에 4 GB 가 쌓인다.
/// 줄이는 것은 글뿐이다. 건수는 <see cref="ReplanBudget"/> 이 모두 세고 <c>/metrics</c> 가 보여 준다.
/// </summary>
/// <param name="log">콘솔.</param>
/// <param name="millis">단조 시계(ms). 게임 시각이 아니다. 배속으로 돌려도 줄 수가 늘지 않는다.</param>
internal sealed class BudgetAlarmLog(TextWriter log, Func<long>? millis = null)
{
    /// <summary>합계를 적는 간격(ms).</summary>
    public const int IntervalMs = 60_000;

    private readonly Func<long> _millis = millis ?? (() => Environment.TickCount64);
    private readonly object _gate = new();
    private readonly List<Repeat> _repeats = [];

    /// <summary><see cref="ReplanBudget.Alarm"/> 에 그대로 꽂는다. 워커 여럿이 부른다.</summary>
    public void OnBudgetAlarm(ReplanBudgetAlarm alarm)
    {
        // 레이트리미터는 정상 동작의 일부라 로그를 남기지 않는다. 캡·강등·거절만 올린다.
        if (alarm.Kind == ReplanBudgetAlarmKind.RateLimited)
        {
            return;
        }

        lock (_gate)
        {
            long now = _millis();

            // 캡이 풀렸다. 여태 센 것을 털고 처음부터 다시 센다 — 다음에 닿는 캡도 바로 보여야 한다.
            if (alarm.Kind == ReplanBudgetAlarmKind.CapReleased)
            {
                foreach (Repeat open in _repeats)
                {
                    WriteTotal(open, now);
                }

                _repeats.Clear();
                log.WriteLine(Text(alarm));
                return;
            }

            Repeat? repeat = _repeats.Find(x =>
                x.Last.Kind == alarm.Kind && x.Last.Requested == alarm.Requested && x.Last.Granted == alarm.Granted);

            if (repeat is null)
            {
                _repeats.Add(new Repeat { Last = alarm, Since = now });
                log.WriteLine(Text(alarm));
                return;
            }

            repeat.Last = alarm;
            repeat.Count++;

            if (now - repeat.Since >= IntervalMs)
            {
                WriteTotal(repeat, now);
            }
        }
    }

    private void WriteTotal(Repeat repeat, long now)
    {
        if (repeat.Count > 0)
        {
            log.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"{Text(repeat.Last)} · 지난 {(now - repeat.Since) / 1000}초 {repeat.Count}건"));
        }

        repeat.Since = now;
        repeat.Count = 0;
    }

    private static string Text(ReplanBudgetAlarm alarm) =>
        $"budget: {alarm.Kind} · 요청 {alarm.Requested} → {alarm.Granted} · "
        + $"오늘 {alarm.TokensToday} tok · ${alarm.CostToday:0.####} · tick {alarm.At.Value}";

    /// <summary>같은 까닭의 줄 하나. 마지막에 적은 뒤로 몇 건이 더 왔는지 센다.</summary>
    private sealed class Repeat
    {
        public ReplanBudgetAlarm Last { get; set; }

        public long Since { get; set; }

        public long Count { get; set; }
    }
}
