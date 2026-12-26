using System.Buffers.Binary;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Npc.World.Storage;

/// <summary>
/// 저널 한 파일을 조각으로 읽는다. 저널은 지우지 않아 끝없이 자라므로 메모리에 통째로 올리지 않는다.
///
/// <b>검사합은 모든 프레임에서 본다.</b> 이미 아는 기록이 든 프레임은 풀지 않을 뿐이다 — 스냅숏이 담은 구간이라고
/// 검사까지 건너뛰면, 그 스냅숏이 망가진 날에야 저널도 망가져 있었다는 것을 안다.
/// </summary>
internal sealed class JournalReader : IDisposable
{
    /// <summary>한 번에 읽는 바이트. 프레임은 보통 몇 KB 다.</summary>
    public const int ChunkBytes = 1 << 16;

    /// <summary>머리말은 이보다 짧다. 신원은 SHA-256 이다.</summary>
    private const int HeaderRoom = 4096;

    /// <summary>프레임 앞의 기록 수와 첫 순번이 차지할 수 있는 최대.</summary>
    private const int PeekBytes = 15;

    private readonly SafeFileHandle _file;
    private readonly long _length;
    private readonly string _name;
    private readonly byte[] _chunk;
    private long _chunkAt;
    private int _chunkFilled;
    private long _at;

    private JournalReader(string path, int chunkBytes)
    {
        _file = File.OpenHandle(path, options: FileOptions.SequentialScan);
        _length = RandomAccess.GetLength(_file);
        _name = Path.GetFileName(path);
        _chunk = new byte[(int)Math.Min(chunkBytes, Math.Max(_length, PeekBytes))];
    }

    /// <summary>끝에서 끊겨 버린 바이트 수. <see cref="Records"/> 를 끝까지 읽어야 정해진다.</summary>
    public long TornBytes { get; private set; }

    /// <summary>저널을 연다.</summary>
    /// <param name="path">파일.</param>
    /// <param name="identity">세계의 신원. 다르면 예외다.</param>
    /// <param name="chunkBytes">한 번에 읽는 바이트. <see cref="PeekBytes"/> 이상이다.</param>
    /// <returns>쓰다 죽어 머리말조차 없으면 null.</returns>
    public static JournalReader? Open(string path, string identity, int chunkBytes = ChunkBytes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(chunkBytes, PeekBytes);
        var journal = new JournalReader(path, chunkBytes);

        try
        {
            if (journal.ReadHeader(identity))
            {
                return journal;
            }
        }
        catch
        {
            journal.Dispose();
            throw;
        }

        journal.Dispose();
        return null;
    }

    public void Dispose() => _file.Dispose();

    /// <summary>
    /// 기록을 순서대로 낸다. 끝에서 끊긴 프레임은 확정된 적이 없으므로 버리고 바이트 수만 알린다.
    /// <b>그 뒤에 온전한 프레임이 더 있으면 끊긴 것이 아니라 망가진 것이다</b> — 확정된 기록을 잃으므로 멈춘다.
    /// </summary>
    /// <param name="after">이미 아는 순번. 여기까지만 든 프레임은 검사합만 보고 풀지 않는다. 걸친 프레임은 통째로 낸다.</param>
    public IEnumerable<WorldRecord> Records(long after)
    {
        while (_at < _length)
        {
            if (!IsFrame(_at, out int length))
            {
                if (AnyFrameAfter(_at))
                {
                    throw new WorldStorageException(
                        $"{_name} 의 {_at} 바이트에서 저널이 망가졌고 그 뒤에 온전한 기록이 남아 있다. "
                        + "확정된 기록을 버리고 진행하지 않는다. 백업에서 되돌린다.");
                }

                TornBytes = _length - _at;
                yield break;
            }

            foreach (WorldRecord record in Decode(_at, length, after))
            {
                yield return record;
            }

            _at += JournalFile.FrameOverhead + length;
        }
    }

    private bool ReadHeader(string identity)
    {
        byte[] head = new byte[(int)Math.Min(_length, HeaderRoom)];
        Fill(head, 0);
        using var reader = new BinaryReader(new MemoryStream(head), Encoding.UTF8);

        try
        {
            if (reader.ReadUInt32() != JournalFile.HeaderMagic)
            {
                throw new WorldStorageException($"{_name} 은 세계 저널이 아니다.");
            }

            if (reader.ReadInt32() is var version && version != JournalFile.FormatVersion)
            {
                throw new WorldStorageException(
                    $"{_name} 의 형식 버전 {version} 을 모른다. 아는 것은 {JournalFile.FormatVersion} 이다.");
            }

            string found = reader.ReadString();
            _ = reader.ReadInt32();
            _ = reader.ReadInt64();
            int end = (int)reader.BaseStream.Position;

            if (reader.ReadUInt32() != Checksum.Of(head.AsSpan(0, end)))
            {
                throw Damaged();
            }

            if (found != identity)
            {
                throw new WorldStorageException(
                    $"{_name} 은 다른 세계의 저널이다 ({JournalFile.Short(found)} ≠ {JournalFile.Short(identity)}). "
                    + "정의·마스터데이터·주민·배속 중 하나가 바뀌었다. "
                    + "이어 가려면 되돌리고, 새로 시작하려면 다른 폴더를 준다.");
            }
        }
        catch (Exception e) when (e is IOException or FormatException)
        {
            // 머리말이 끊긴 파일에는 프레임이 있을 수 없다. 있으면 신원의 길이가 망가진 것이고, 빈 파일로 치면
            // 그 epoch 의 기록이 통째로 사라진다.
            return AnyFrameAfter(0) ? throw Damaged() : false;
        }

        _at = reader.BaseStream.Position;
        return true;

        WorldStorageException Damaged() => new($"{_name} 의 머리말이 망가졌다.");
    }

    private List<WorldRecord> Decode(long at, int length, long after)
    {
        long body = at + JournalFile.FrameOverhead;

        try
        {
            using (BinaryReader peek = Reader(body, Math.Min(length, PeekBytes)))
            {
                // 프레임 안의 순번은 이어진다. 마지막 것이 이미 아는 순번이면 전부 안다.
                if (peek.Read7BitEncodedInt() is var held && (held <= 0 || peek.Read7BitEncodedInt64() + held - 1 <= after))
                {
                    return [];
                }
            }

            using BinaryReader reader = Reader(body, length);
            var records = new List<WorldRecord>();

            for (int n = reader.Read7BitEncodedInt(); n > 0; n--)
            {
                records.Add(WorldRecordCodec.Read(reader));
            }

            return records;
        }
        catch (Exception e) when (e is EndOfStreamException or InvalidDataException or FormatException)
        {
            throw new WorldStorageException($"{_name} 의 {at} 바이트에 있는 프레임을 풀지 못했다: {e.Message}", e);
        }
    }

    /// <summary>그 자리에 온전한 프레임이 있는가. 길이는 검사합이 맞기 전에는 믿지 않으므로 그만큼 잡지도 않는다.</summary>
    private bool IsFrame(long at, out int length)
    {
        length = 0;

        if (_length - at < JournalFile.FrameOverhead)
        {
            return false;
        }

        ReadOnlySpan<byte> head = Window(at, JournalFile.FrameOverhead);

        if (BinaryPrimitives.ReadUInt32LittleEndian(head) != JournalFile.FrameMagic)
        {
            return false;
        }

        length = BinaryPrimitives.ReadInt32LittleEndian(head[4..]);
        uint expected = BinaryPrimitives.ReadUInt32LittleEndian(head[8..]);
        long body = at + JournalFile.FrameOverhead;

        if (length <= 0 || length > _length - body)
        {
            return false;
        }

        uint running = Checksum.Start;

        for (int done = 0, part; done < length; done += part)
        {
            part = Math.Min(length - done, _chunk.Length);
            running = Checksum.Add(running, Window(body + done, part));
        }

        return ~running == expected;
    }

    private bool AnyFrameAfter(long at)
    {
        ReadOnlySpan<byte> magic = "NPWF"u8;
        long from = at + 1;

        while (from <= _length - JournalFile.FrameOverhead)
        {
            ReadOnlySpan<byte> part = Window(from, (int)Math.Min(_length - from, _chunk.Length));
            int hit = part.IndexOf(magic);

            if (hit < 0)
            {
                // 표지가 두 조각에 걸칠 수 있다.
                from += part.Length - (magic.Length - 1);
                continue;
            }

            from += hit;

            if (IsFrame(from, out _))
            {
                return true;
            }

            from++;
        }

        return false;
    }

    /// <summary>파일의 한 구간을 읽는 손잡이. 조각보다 큰 프레임만 따로 잡는다.</summary>
    private BinaryReader Reader(long at, int length)
    {
        if (length <= _chunk.Length)
        {
            Window(at, length);
            return new BinaryReader(new MemoryStream(_chunk, (int)(at - _chunkAt), length, writable: false), Encoding.UTF8);
        }

        byte[] whole = new byte[length];
        Fill(whole, at);
        return new BinaryReader(new MemoryStream(whole, writable: false), Encoding.UTF8);
    }

    /// <summary>파일의 한 구간. 지금 조각에 다 들어 있지 않으면 그 자리부터 한 조각을 읽는다.</summary>
    private ReadOnlySpan<byte> Window(long at, int length)
    {
        if (at < _chunkAt || at + length > _chunkAt + _chunkFilled)
        {
            _chunkFilled = 0;
            int filled = (int)Math.Min(_chunk.Length, _length - at);
            Fill(_chunk.AsSpan(0, filled), at);
            (_chunkAt, _chunkFilled) = (at, filled);
        }

        return _chunk.AsSpan((int)(at - _chunkAt), length);
    }

    private void Fill(Span<byte> into, long at)
    {
        while (!into.IsEmpty)
        {
            int read = RandomAccess.Read(_file, into, at);

            if (read == 0)
            {
                throw new WorldStorageException($"{_name} 이 읽는 동안 짧아졌다. 다른 프로그램이 만지고 있다.");
            }

            into = into[read..];
            at += read;
        }
    }
}
