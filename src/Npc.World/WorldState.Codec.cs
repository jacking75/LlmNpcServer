using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace Npc.World;

/// <summary>상태의 정규 이진 표현. 스냅숏 본문이자 상태 해시의 입력이다.</summary>
public sealed partial class WorldState
{
    /// <summary>상태 본문의 형식 버전.</summary>
    public const int CodecVersion = 1;

    /// <summary>상태를 바이트로 적는다. 같은 상태면 같은 바이트다.</summary>
    public byte[] Save()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8);

        writer.Write7BitEncodedInt(CodecVersion);
        writer.Write7BitEncodedInt(Residents.Length);
        writer.Write7BitEncodedInt(AccountCount);
        writer.Write7BitEncodedInt(GoodCount);
        writer.Write7BitEncodedInt64(Seq);
        writer.Write7BitEncodedInt64(Tick);
        writer.Write7BitEncodedInt(Epoch);

        Ints(writer, _balance);
        Longs(writer, _initial);
        Longs(writer, _produced);
        Longs(writer, _consumed);
        Longs(writer, _discarded);
        Bools(writer, _sourceStopped);
        Bools(writer, _accountClosed);
        Bools(writer, _routeClosed);
        Bools(writer, _focused);
        Longs(writer, _shipArrival);
        Ints(writer, _price);
        Ints(writer, _unmet);
        Bools(writer, _stockout);
        Bools(writer, _priceHigh);
        Longs(writer, _lastMeal);
        writer.Write(_goal);
        Ints(writer, _goalVersion);
        writer.Write(_tier);
        Longs(writer, _coarseAt);
        Ints(writer, _share);
        Longs(writer, _day);
        Ints(writer, _reputation);

        foreach (uint correlation in _recent)
        {
            writer.Write7BitEncodedInt64(correlation);
        }

        writer.Write(_recentAt);

        foreach (OpenOp? op in _open)
        {
            writer.Write(op is not null);

            if (op is not null)
            {
                WorldRecordCodec.Write(writer, new WorldRecord
                {
                    Seq = op.Seq,
                    Tick = op.Tick,
                    Kind = op.Kind,
                    Correlation = op.Correlation,
                    Place = op.Place,
                    Subject = op.Subject,
                    Args = op.Args,
                    Holds = op.Holds,
                });
            }
        }

        foreach (List<Relation>? edges in _relations)
        {
            writer.Write7BitEncodedInt(edges?.Count ?? 0);

            foreach (Relation r in edges ?? [])
            {
                writer.WriteSigned(r.Other);
                writer.WriteSigned(r.Affinity);
                writer.WriteSigned(r.Interactions);
                writer.Write7BitEncodedInt64(r.LastTick);
                writer.Write7BitEncodedInt64(r.LastTalkTick);
            }
        }

        foreach (List<Memory>? memories in _memories)
        {
            writer.Write7BitEncodedInt(memories?.Count ?? 0);

            foreach (Memory m in memories ?? [])
            {
                writer.Write((byte)m.Kind);
                writer.WriteSigned(m.Other);
                writer.WriteSigned(m.Good);
                writer.WriteSigned(m.Importance);
                writer.Write7BitEncodedInt64(m.Tick);
                writer.Write7BitEncodedInt64(m.Cause);
            }
        }

        writer.Write7BitEncodedInt64(HistoryCount);
        writer.Write(HistoryHash);
        writer.Write7BitEncodedInt(_history.Count);

        foreach (HistoryEntry h in _history)
        {
            writer.Write7BitEncodedInt64(h.Id);
            writer.Write7BitEncodedInt64(h.Tick);
            writer.Write((byte)h.Kind);
            writer.Write7BitEncodedInt64(h.Cause);
            writer.WriteSigned(h.Actor);
            writer.WriteSigned(h.Subject);
            writer.WriteSigned(h.Place);
            writer.WriteSigned(h.Target);
            writer.WriteSigned(h.Before);
            writer.WriteSigned(h.After);
        }

        writer.Write7BitEncodedInt(NextRequest);
        writer.Write7BitEncodedInt(_decisions.Count);

        foreach (OpenDecision d in _decisions)
        {
            writer.Write7BitEncodedInt(d.RequestId);
            writer.Write7BitEncodedInt(d.Resident);
            writer.Write7BitEncodedInt(d.GoalVersion);
            writer.Write7BitEncodedInt64(d.Seq);
            writer.Write7BitEncodedInt64(d.Tick);
            writer.Write7BitEncodedInt64(d.Deadline);
        }

        WriteShard(writer);
        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>상태 본문의 SHA-256.</summary>
    public string Hash() => Convert.ToHexStringLower(SHA256.HashData(Save()));

    /// <summary>본문을 읽어 되살린다. 규모가 다르거나 규칙이 깨져 있으면 던진다.</summary>
    public static WorldState Load(WorldDefinition definition, ImmutableArray<Resident> residents, ReadOnlySpan<byte> body)
    {
        var state = new WorldState(definition, residents);
        using var reader = new BinaryReader(new MemoryStream(body.ToArray()), Encoding.UTF8);

        try
        {
            state.Read(reader);
        }
        catch (Exception e) when (e is EndOfStreamException or FormatException or IndexOutOfRangeException)
        {
            throw new InvalidDataException("세계 상태 본문이 중간에 끊겼다.", e);
        }

        return state.CheckInvariants() is { IsEmpty: false } broken
            ? throw new InvalidDataException("세계 상태가 원장 규칙을 어긴다: " + broken[0])
            : state;
    }

    private void Read(BinaryReader reader)
    {
        int version = reader.Read7BitEncodedInt();
        (int, int, int) shape = (reader.Read7BitEncodedInt(), reader.Read7BitEncodedInt(), reader.Read7BitEncodedInt());

        if (version != CodecVersion || shape != (Residents.Length, AccountCount, GoodCount))
        {
            throw new InvalidDataException($"세계 상태의 형식이 다르다: 버전 {version} · 규모 {shape}.");
        }

        Seq = reader.Read7BitEncodedInt64();
        Tick = reader.Read7BitEncodedInt64();
        Epoch = reader.Read7BitEncodedInt();

        Ints(reader, _balance);
        Longs(reader, _initial);
        Longs(reader, _produced);
        Longs(reader, _consumed);
        Longs(reader, _discarded);
        Bools(reader, _sourceStopped);
        Bools(reader, _accountClosed);
        Bools(reader, _routeClosed);
        Bools(reader, _focused);
        Longs(reader, _shipArrival);
        Ints(reader, _price);
        Ints(reader, _unmet);
        Bools(reader, _stockout);
        Bools(reader, _priceHigh);
        Longs(reader, _lastMeal);
        reader.BaseStream.ReadExactly(_goal);
        Ints(reader, _goalVersion);
        reader.BaseStream.ReadExactly(_tier);
        Longs(reader, _coarseAt);
        Ints(reader, _share);
        Longs(reader, _day);
        Ints(reader, _reputation);

        for (int i = 0; i < _recent.Length; i++)
        {
            _recent[i] = (uint)reader.Read7BitEncodedInt64();
        }

        reader.BaseStream.ReadExactly(_recentAt);

        for (int i = 0; i < _open.Length; i++)
        {
            if (!reader.ReadBoolean())
            {
                continue;
            }

            WorldRecord op = WorldRecordCodec.Read(reader);
            _open[i] = new OpenOp(op.Kind, op.Correlation, op.Seq, op.Tick, op.Place, op.Subject, op.Args, op.Holds);
            Shift(op.Holds, 1, _reserved);
        }

        for (int i = 0; i < _relations.Length; i++)
        {
            for (int n = reader.ReadLength(); n > 0; n--)
            {
                (_relations[i] ??= []).Add(new Relation(
                    reader.ReadSigned(), reader.ReadSigned(), reader.ReadSigned(), reader.Read7BitEncodedInt64(),
                    reader.Read7BitEncodedInt64()));
            }
        }

        for (int i = 0; i < _memories.Length; i++)
        {
            for (int n = reader.ReadLength(); n > 0; n--)
            {
                (_memories[i] ??= []).Add(new Memory(
                    (MemoryKind)reader.ReadByte(), reader.ReadSigned(), reader.ReadSigned(), reader.ReadSigned(),
                    reader.Read7BitEncodedInt64(), reader.Read7BitEncodedInt64()));
            }
        }

        HistoryCount = reader.Read7BitEncodedInt64();
        HistoryHash = reader.ReadUInt64();

        for (int n = reader.ReadLength(); n > 0; n--)
        {
            _history.Enqueue(new HistoryEntry(
                reader.Read7BitEncodedInt64(), reader.Read7BitEncodedInt64(), (HistoryKind)reader.ReadByte(),
                reader.Read7BitEncodedInt64(), reader.ReadSigned(), reader.ReadSigned(), reader.ReadSigned(),
                reader.ReadSigned(), reader.ReadSigned(), reader.ReadSigned()));
        }

        NextRequest = reader.Read7BitEncodedInt();

        for (int n = reader.ReadLength(); n > 0; n--)
        {
            _decisions.Add(new OpenDecision(
                reader.Read7BitEncodedInt(), reader.Read7BitEncodedInt(), reader.Read7BitEncodedInt(),
                reader.Read7BitEncodedInt64(), reader.Read7BitEncodedInt64(), reader.Read7BitEncodedInt64()));
        }

        ReadShard(reader);
    }

    private static void Ints(BinaryWriter writer, int[] values)
    {
        foreach (int value in values)
        {
            writer.WriteSigned(value);
        }
    }

    private static void Ints(BinaryReader reader, int[] values)
    {
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = reader.ReadSigned();
        }
    }

    private static void Longs(BinaryWriter writer, long[] values)
    {
        foreach (long value in values)
        {
            writer.Write7BitEncodedInt64(value);
        }
    }

    private static void Longs(BinaryReader reader, long[] values)
    {
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = reader.Read7BitEncodedInt64();
        }
    }

    private static void Bools(BinaryWriter writer, bool[] values)
    {
        foreach (bool value in values)
        {
            writer.Write(value);
        }
    }

    private static void Bools(BinaryReader reader, bool[] values)
    {
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = reader.ReadBoolean();
        }
    }
}
