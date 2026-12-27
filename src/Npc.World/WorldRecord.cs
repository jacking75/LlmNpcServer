using System.Collections.Immutable;

namespace Npc.World;

/// <summary>저널 한 줄의 종류. <b>번호를 바꾸지 않는다</b> — 저장된 저널이 통째로 못 읽힌다.</summary>
public enum RecordKind : byte
{
    /// <summary>새 epoch 의 시작. 첫 줄이면 초기 재고가 실린다. 열려 있던 예약은 전부 풀린다.</summary>
    EpochOpened = 1,

    /// <summary>작업 시작. 재료를 예약했다.</summary>
    WorkReserved,

    /// <summary>작업 완료. 재료가 빠지고 산출물이 생겼다.</summary>
    WorkSettled,

    /// <summary>작업이 성립하지 않았거나 중단됐다.</summary>
    WorkFailed,

    /// <summary>거래 예약. 사는 쪽의 통화와 파는 쪽의 물건을 묶었다.</summary>
    TradeReserved,

    /// <summary>거래 확정.</summary>
    TradeSettled,

    /// <summary>거래가 성립하지 않았다.</summary>
    TradeFailed,

    /// <summary>먹거나 마셨다.</summary>
    Consumed,

    /// <summary>먹거나 마실 것이 없었다.</summary>
    ConsumeFailed,

    /// <summary>자기 일터에 넣거나 꺼냈다.</summary>
    Moved,

    /// <summary>주기 이체.</summary>
    Transferred,

    /// <summary>짐이 떠났다.</summary>
    ShipmentSent,

    /// <summary>짐이 닿았다.</summary>
    ShipmentArrived,

    /// <summary>경제 주기 마감. 공급·가격·목표가 바뀌었다.</summary>
    PeriodClosed,

    /// <summary>밖에서 넣은 충격. 공급원·운송로·시장을 멈추거나 되살린다.</summary>
    Shock,

    /// <summary>같은 자리에서 말을 섞었다.</summary>
    Talked,

    /// <summary>먹을 것을 나눠 주었다.</summary>
    Helped,

    /// <summary>하루 마감. 만료된 관계와 기억을 지운다.</summary>
    DayClosed,

    /// <summary>처리 등급이 바뀌었다.</summary>
    TierChanged,

    /// <summary>먼 주민의 개체별 갱신.</summary>
    RemoteStepped,

    /// <summary>비활성 존의 집계 갱신.</summary>
    AggregateStepped,

    /// <summary>고중요도 결정을 물었다.</summary>
    DecisionOpened,

    /// <summary>고중요도 결정이 채택되거나 거절됐다.</summary>
    DecisionClosed,

    /// <summary>한 주민의 관계와 기억을 지웠다.</summary>
    Forgotten,

    /// <summary>다른 샤드로 내보냈다. 확정된 뒤에 이 기록이 그대로 전문이 된다.</summary>
    Sent,

    /// <summary>다른 샤드에서 온 것을 받았다. 번호마다 한 번만 적용된다.</summary>
    Received,
}

/// <summary>세계의 경계. 계정이 아닌 자리에서 들어오거나 나간 양을 음수 번호로 적는다.</summary>
public static class Boundary
{
    /// <summary>초기 재고.</summary>
    public const int Initial = -1;

    /// <summary>생산.</summary>
    public const int Produced = -2;

    /// <summary>소비.</summary>
    public const int Consumed = -3;

    /// <summary>폐기.</summary>
    public const int Discarded = -4;

    /// <summary>샤드 사이의 길. 내보내면 여기로 가고 받으면 여기서 온다.</summary>
    public const int Away = -5;
}

/// <summary>
/// 분개 한 줄. <paramref name="Account"/> 가 음수면 <see cref="Boundary"/> 다.
/// 한 기록의 분개는 재화마다 합이 0 이다 — 그래서 물건이 생기거나 사라지려면 경계를 지나야 한다.
/// </summary>
public readonly record struct Posting(int Account, int Good, int Amount);

/// <summary>NPC 런타임에 알릴 결과의 종류.</summary>
public enum OutcomeKind : byte
{
    /// <summary>재고가 바뀌었다.</summary>
    Inventory = 1,

    /// <summary>스텝이 끝났다.</summary>
    Completed,

    /// <summary>스텝이 실패했다.</summary>
    Failed,
}

/// <summary>
/// outbox 한 줄. 원장 변화와 <b>같은 기록</b>에 실려 한 번에 저장된다.
/// </summary>
public readonly record struct Outcome(
    OutcomeKind Kind, int Resident, uint Correlation, int Good, int Amount, byte Reason);

/// <summary>저널 한 줄. 상태를 바꾸는 것은 이것뿐이다.</summary>
public sealed record WorldRecord
{
    /// <summary>순번. 1 부터 빈틈없이 오른다.</summary>
    public required long Seq { get; init; }

    /// <summary>일어난 틱.</summary>
    public required long Tick { get; init; }

    /// <summary>종류.</summary>
    public required RecordKind Kind { get; init; }

    /// <summary>원인이 된 기록의 순번. 없으면 0.</summary>
    public long Cause { get; init; }

    /// <summary>한 주민의 첨자. 없으면 -1.</summary>
    public int Actor { get; init; } = -1;

    /// <summary>상대 주민의 첨자. 없으면 -1.</summary>
    public int Subject { get; init; } = -1;

    /// <summary>장소 code. 없으면 0.</summary>
    public int Place { get; init; }

    /// <summary>명령의 상관 ID. epoch 과 합쳐 멱등 키가 된다. 없으면 0.</summary>
    public uint Correlation { get; init; }

    /// <summary>사유. 뜻은 종류마다 다르다.</summary>
    public byte Reason { get; init; }

    /// <summary>분개.</summary>
    public ImmutableArray<Posting> Postings { get; init; } = [];

    /// <summary>새로 묶는 양.</summary>
    public ImmutableArray<Posting> Holds { get; init; } = [];

    /// <summary>종류별 인자. 자리는 <c>docs/index.html#manual-design</c> §10 의 표가 정한다.</summary>
    public ImmutableArray<int> Args { get; init; } = [];

    /// <summary>런타임에 알릴 결과.</summary>
    public ImmutableArray<Outcome> Outbox { get; init; } = [];
}

/// <summary>저널 한 줄의 이진 표현. 리틀엔디언 가변 길이 정수뿐이다.</summary>
public static class WorldRecordCodec
{
    /// <summary>쓴다.</summary>
    public static void Write(BinaryWriter writer, WorldRecord record)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(record);

        writer.Write7BitEncodedInt64(record.Seq);
        writer.Write7BitEncodedInt64(record.Tick);
        writer.Write((byte)record.Kind);
        writer.Write(record.Reason);
        writer.Write7BitEncodedInt64(record.Cause);
        writer.WriteSigned(record.Actor);
        writer.WriteSigned(record.Subject);
        writer.WriteSigned(record.Place);
        writer.Write7BitEncodedInt64(record.Correlation);
        WritePostings(writer, record.Postings);
        WritePostings(writer, record.Holds);
        writer.Write7BitEncodedInt(record.Args.Length);

        foreach (int arg in record.Args)
        {
            writer.WriteSigned(arg);
        }

        writer.Write7BitEncodedInt(record.Outbox.Length);

        foreach (Outcome outcome in record.Outbox)
        {
            writer.Write((byte)outcome.Kind);
            writer.WriteSigned(outcome.Resident);
            writer.Write7BitEncodedInt64(outcome.Correlation);
            writer.WriteSigned(outcome.Good);
            writer.WriteSigned(outcome.Amount);
            writer.Write(outcome.Reason);
        }
    }

    /// <summary>읽는다. 모르는 종류면 <see cref="InvalidDataException"/> 이다.</summary>
    public static WorldRecord Read(BinaryReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);

        long seq = reader.Read7BitEncodedInt64();
        long tick = reader.Read7BitEncodedInt64();
        var kind = (RecordKind)reader.ReadByte();

        if (kind is 0 or > RecordKind.Received)
        {
            throw new InvalidDataException($"기록 {seq} 의 종류 {(byte)kind} 를 모른다.");
        }

        byte reason = reader.ReadByte();
        long cause = reader.Read7BitEncodedInt64();
        int actor = reader.ReadSigned();
        int subject = reader.ReadSigned();
        int place = reader.ReadSigned();
        uint correlation = (uint)reader.Read7BitEncodedInt64();
        ImmutableArray<Posting> postings = ReadPostings(reader);
        ImmutableArray<Posting> holds = ReadPostings(reader);
        int[] args = new int[reader.ReadLength()];

        for (int i = 0; i < args.Length; i++)
        {
            args[i] = reader.ReadSigned();
        }

        var outbox = new Outcome[reader.ReadLength()];

        for (int i = 0; i < outbox.Length; i++)
        {
            outbox[i] = new Outcome(
                (OutcomeKind)reader.ReadByte(), reader.ReadSigned(), (uint)reader.Read7BitEncodedInt64(),
                reader.ReadSigned(), reader.ReadSigned(), reader.ReadByte());
        }

        return new WorldRecord
        {
            Seq = seq,
            Tick = tick,
            Kind = kind,
            Reason = reason,
            Cause = cause,
            Actor = actor,
            Subject = subject,
            Place = place,
            Correlation = correlation,
            Postings = postings,
            Holds = holds,
            Args = ImmutableCollectionsMarshalOf(args),
            Outbox = [.. outbox],
        };
    }

    private static ImmutableArray<int> ImmutableCollectionsMarshalOf(int[] values) =>
        System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsImmutableArray(values);

    private static void WritePostings(BinaryWriter writer, ImmutableArray<Posting> postings)
    {
        writer.Write7BitEncodedInt(postings.Length);

        foreach (Posting posting in postings)
        {
            writer.WriteSigned(posting.Account);
            writer.WriteSigned(posting.Good);
            writer.WriteSigned(posting.Amount);
        }
    }

    private static ImmutableArray<Posting> ReadPostings(BinaryReader reader)
    {
        var postings = new Posting[reader.ReadLength()];

        for (int i = 0; i < postings.Length; i++)
        {
            postings[i] = new Posting(reader.ReadSigned(), reader.ReadSigned(), reader.ReadSigned());
        }

        return System.Runtime.InteropServices.ImmutableCollectionsMarshal.AsImmutableArray(postings);
    }

    internal static void WriteSigned(this BinaryWriter writer, int value) =>
        writer.Write7BitEncodedInt((value << 1) ^ (value >> 31));

    internal static int ReadSigned(this BinaryReader reader)
    {
        int raw = reader.Read7BitEncodedInt();
        return (int)((uint)raw >> 1) ^ -(raw & 1);
    }

    /// <summary>길이를 읽는다. 깨진 바이트가 거대한 배열을 잡게 하지 않는다.</summary>
    internal static int ReadLength(this BinaryReader reader)
    {
        int length = reader.Read7BitEncodedInt();
        long left = reader.BaseStream.Length - reader.BaseStream.Position;

        return length >= 0 && length <= left
            ? length : throw new InvalidDataException($"길이 {length} 가 남은 바이트 {left} 를 넘는다.");
    }
}
