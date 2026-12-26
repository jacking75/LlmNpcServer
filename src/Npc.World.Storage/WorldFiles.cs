using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Npc.World.Storage;

/// <summary>세계 폴더의 파일을 쓸 수 없다. 조용히 새 세계를 만들지 않고 멈춘다.</summary>
public sealed class WorldStorageException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>CRC-32 (IEEE). 표준 라이브러리에 없고 이것 하나 때문에 패키지를 들이지 않는다.</summary>
internal static class Checksum
{
    private static readonly uint[] s_table = [.. Enumerable.Range(0, 256).Select(i =>
    {
        uint value = (uint)i;

        for (int bit = 0; bit < 8; bit++)
        {
            value = (value & 1) != 0 ? 0xEDB8_8320u ^ (value >> 1) : value >> 1;
        }

        return value;
    })];

    /// <summary>이어 셀 때의 처음 값. 다 더한 뒤 뒤집으면 <see cref="Of"/> 와 같다.</summary>
    public const uint Start = 0xFFFF_FFFFu;

    public static uint Of(ReadOnlySpan<byte> data) => ~Add(Start, data);

    public static uint Add(uint running, ReadOnlySpan<byte> data)
    {
        foreach (byte b in data)
        {
            running = s_table[(running ^ b) & 0xFF] ^ (running >> 8);
        }

        return running;
    }
}

/// <summary>
/// 저널 한 파일. 프로세스가 세계를 열 때마다 새 파일이다(<c>journal-&lt;epoch&gt;.wal</c>).
///
/// 머리말 뒤에 프레임이 이어진다: 표지 · 길이 · CRC · 본문. <b>프레임 하나가 한 틱의 트랜잭션이다</b> —
/// 원장 변화와 outbox 가 함께 남거나 함께 사라진다.
/// </summary>
internal static class JournalFile
{
    public const uint HeaderMagic = 0x4A57_504E;   // "NPWJ"
    public const uint FrameMagic = 0x4657_504E;    // "NPWF"
    public const int FormatVersion = 1;
    public const int FrameOverhead = 12;

    public static string NameOf(int epoch) => string.Create(CultureInfo.InvariantCulture, $"journal-{epoch:D6}.wal");

    public static byte[] Header(string identity, int epoch, long firstSeq)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8);
        writer.Write(HeaderMagic);
        writer.Write(FormatVersion);
        writer.Write(identity);
        writer.Write(epoch);
        writer.Write(firstSeq);
        writer.Flush();
        writer.Write(Checksum.Of(stream.ToArray()));
        writer.Flush();
        return stream.ToArray();
    }

    /// <summary>프레임을 만든다.</summary>
    public static byte[] Frame(IReadOnlyList<WorldRecord> batch)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8);
        writer.Write(FrameMagic);
        writer.Write(0);
        writer.Write(0u);
        writer.Write7BitEncodedInt(batch.Count);

        foreach (WorldRecord record in batch)
        {
            WorldRecordCodec.Write(writer, record);
        }

        writer.Flush();
        byte[] bytes = stream.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), bytes.Length - FrameOverhead);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), Checksum.Of(bytes.AsSpan(FrameOverhead)));
        return bytes;
    }

    public static string Short(string hash) => hash.Length <= 8 ? hash : hash[..8];
}

/// <summary>스냅숏 한 파일(<c>world-&lt;tick&gt;-&lt;seq&gt;.snap</c>). 임시 파일에 다 쓴 뒤 이름을 바꾼다.</summary>
internal static class SnapshotImage
{
    public const uint Magic = 0x5357_504E;   // "NPWS"
    public const int FormatVersion = 1;

    public static string NameOf(WorldSnapshot snapshot) =>
        string.Create(CultureInfo.InvariantCulture, $"world-{snapshot.Tick:D12}-{snapshot.Seq:D16}.snap");

    public static void Write(string path, WorldSnapshot snapshot, string identity)
    {
        using var body = new MemoryStream();
        using (var writer = new BinaryWriter(body, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(Magic);
            writer.Write(FormatVersion);
            writer.Write(identity);
            writer.Write(snapshot.Tick);
            writer.Write(snapshot.Seq);
            writer.Write(snapshot.Epoch);
            writer.Write(snapshot.State.Length);
            writer.Write(snapshot.State);
            writer.Write(snapshot.Host.Length);
            writer.Write(snapshot.Host);
        }

        string temp = path + ".tmp";

        try
        {
            using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                file.Write(body.GetBuffer(), 0, (int)body.Length);
                Span<byte> crc = stackalloc byte[4];
                BinaryPrimitives.WriteUInt32LittleEndian(crc, Checksum.Of(body.GetBuffer().AsSpan(0, (int)body.Length)));
                file.Write(crc);
                file.Flush(flushToDisk: true);
            }

            File.Move(temp, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // 이름이 매번 달라 남겨 두면 쌓인다. 디스크가 모자라 실패한 것이면 더 모자라게 한다.
            File.Delete(temp);
            throw;
        }
    }

    /// <summary>읽는다. 망가졌으면 까닭을, 다른 세계 것이면 예외를 낸다.</summary>
    public static WorldSnapshot? TryRead(string path, string identity, out string? damage)
    {
        byte[] bytes = File.ReadAllBytes(path);
        string name = Path.GetFileName(path);

        if (bytes.Length < 8
            || Checksum.Of(bytes.AsSpan(0, bytes.Length - 4)) != BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(bytes.Length - 4)))
        {
            damage = $"{name} 의 CRC 가 맞지 않는다";
            return null;
        }

        using var reader = new BinaryReader(new MemoryStream(bytes), Encoding.UTF8);

        if (reader.ReadUInt32() != Magic || reader.ReadInt32() != FormatVersion)
        {
            damage = $"{name} 의 형식을 모른다";
            return null;
        }

        string found = reader.ReadString();

        if (found != identity)
        {
            throw new WorldStorageException(
                $"{name} 은 다른 세계의 스냅숏이다 ({JournalFile.Short(found)} ≠ {JournalFile.Short(identity)}).");
        }

        damage = null;
        return new WorldSnapshot(
            reader.ReadInt64(), reader.ReadInt64(), reader.ReadInt32(),
            reader.ReadBytes(reader.ReadInt32()), reader.ReadBytes(reader.ReadInt32()));
    }
}
