namespace Npc.Tests.World;

/// <summary>정해진 만큼만 받고 그 뒤로는 프레임 중간에서 실패하는 디스크.</summary>
internal sealed class FullDisk(Stream inner, int room) : Shim(inner)
{
    private int _left = room;

    public override void Write(byte[] buffer, int offset, int count)
    {
        int fit = Math.Min(_left, count);
        Inner.Write(buffer, offset, fit);
        _left -= fit;

        if (fit < count)
        {
            Inner.Flush();
            throw new IOException("디스크가 찼다");
        }
    }
}

internal sealed class SlowDisk(Stream inner, ManualResetEventSlim gate) : Shim(inner)
{
    public override void Write(byte[] buffer, int offset, int count)
    {
        gate.Wait();
        Inner.Write(buffer, offset, count);
    }
}

/// <summary>
/// 디스크까지 내리지 않는 파일. 프로세스가 살아 있는 동안의 내용은 같으므로, 전원과 상관없는 시험이
/// 틱마다 fsync 를 기다리지 않게 한다.
/// </summary>
internal sealed class Unsynced(string path) : Shim(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read))
{
    public override void Write(byte[] buffer, int offset, int count) => Inner.Write(buffer, offset, count);
}

internal abstract class Shim(Stream inner) : Stream
{
    protected Stream Inner { get; } = inner;

    public override bool CanRead => false;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => Inner.Length;

    public override long Position { get => Inner.Position; set => throw new NotSupportedException(); }

    public override void Flush() => Inner.Flush();

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Inner.Dispose();
        }

        base.Dispose(disposing);
    }
}
