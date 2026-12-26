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
    private const int Capacity = 1 << 16;   // 5,000 NPC 한 틱치를 넉넉히 담는다
    private const int Mask = Capacity - 1;

    private readonly NpcCommand[] _slots = new NpcCommand[Capacity];
    private long _head;   // 소비자
    private long _tail;   // 생산자

    /// <summary>버린 명령 수. 링이 가득 찼다면 Sim 이 밀린 것이다.</summary>
    public long Dropped { get; private set; }

    /// <summary>틱 루프에서 부른다. 할당 0.</summary>
    public void Enqueue(in NpcCommand command, Tick now)
    {
        _ = now;

        long tail = _tail;

        if (tail - Volatile.Read(ref _head) >= Capacity)
        {
            Dropped++;
            return;   // 명령은 유실될 수 있다 (docs/02 §1). 타임아웃 합성이 받아준다
        }

        _slots[tail & Mask] = command;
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

        command = _slots[head & Mask];
        Volatile.Write(ref _head, head + 1);
        return true;
    }
}
