using Npc.Contracts;

namespace Npc.Hosting;

/// <summary>
/// 단일 생산자(틱 루프) · 단일 소비자(명령을 실행하는 쪽) 링 버퍼.
///
/// <c>ConcurrentQueue</c> 를 쓰지 않는 이유는 하나다 — <c>FlushAsync</c> 는 틱 루프 안에서
/// 불리므로 할당이 있으면 안 된다 (AGENTS.md §2.1). 여기는 미리 잡은 배열뿐이다.
/// </summary>
public sealed class CommandRing
{
    private readonly NpcCommand[] _slots;
    private readonly int _mask;

    public CommandRing() : this(1 << 16) { }

    /// <summary>기존 여유를 유지하되 링크가 한 번에 넘기는 배치보다 작지 않게 잡는다.</summary>
    public CommandRing(int minimum)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(minimum);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(minimum, 1 << 30);
        int capacity = 1 << 16;
        while (capacity < minimum) capacity <<= 1;
        _slots = new NpcCommand[capacity];
        _mask = capacity - 1;
    }

    private long _head;   // 소비자
    private long _tail;   // 생산자

    /// <summary>버린 명령 수. 링이 가득 찼다면 Sim 이 밀린 것이다.</summary>
    public long Dropped { get; private set; }

    /// <summary>틱 루프에서 부른다. 할당 0.</summary>
    public void Enqueue(in NpcCommand command, Tick now)
    {
        _ = now;

        long tail = _tail;

        if (tail - Volatile.Read(ref _head) >= _slots.Length)
        {
            Dropped++;
            return;   // 명령은 유실될 수 있다 (docs/02 §1). 타임아웃 합성이 받아준다
        }

        _slots[tail & _mask] = command;
        Volatile.Write(ref _tail, tail + 1);
    }

    /// <summary>드라이버에서 부른다.</summary>
    public bool TryDequeue(out NpcCommand command)
    {
        long head = _head;

        if (head >= Volatile.Read(ref _tail))
        {
            command = default;
            return false;
        }

        command = _slots[head & _mask];
        Volatile.Write(ref _head, head + 1);
        return true;
    }
}
