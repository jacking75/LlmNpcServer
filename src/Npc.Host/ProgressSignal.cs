using System.Globalization;

namespace Npc.Host;

/// <summary>
/// 띄운 쪽(<c>npc</c> · Studio)에게 처리한 틱 수를 표준출력 한 줄로 알린다.
///
/// 틱을 돌리는 스레드가 아니라 타이머가 읽어 보낸다. 틱 루프가 멎어도 이 줄은 나갈 수 있고,
/// 수가 늘지 않는 것이 곧 멎었다는 신호다. 첫 줄은 마스터데이터를 읽기 전에 보낸다 — 그 뒤 어디서 멎어도 드러난다.
/// </summary>
internal sealed class ProgressSignal : IDisposable
{
    /// <summary>줄의 앞부분. 읽는 쪽은 <c>Npc.WorldSpec</c> 의 <c>ServerProcess</c> 다.</summary>
    public const string Prefix = "@progress ";

    private static readonly TimeSpan s_period = TimeSpan.FromSeconds(1);

    private readonly TextWriter _output;
    private readonly Timer _timer;
    private readonly Lock _gate = new();
    private Func<long> _ticks = static () => 0;
    private long _last = -1;

    /// <summary>알리기 시작한다.</summary>
    public ProgressSignal(TextWriter output)
    {
        _output = output;
        Send();
        _timer = new Timer(_ => Send(), null, s_period, s_period);
    }

    /// <summary>무엇을 셀지 정한다. 그 전까지는 0 이다.</summary>
    public void Watch(Func<long> ticks) => Volatile.Write(ref _ticks, ticks);

    /// <summary>마지막 수를 알리고 멈춘다.</summary>
    public void Dispose()
    {
        _timer.Dispose();
        Send();
    }

    private void Send()
    {
        lock (_gate)
        {
            long now = Volatile.Read(ref _ticks)();

            if (now != _last)
            {
                _last = now;
                _output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{Prefix}{now}"));
            }
        }
    }
}
