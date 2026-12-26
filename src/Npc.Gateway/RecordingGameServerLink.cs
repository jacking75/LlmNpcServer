using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Npc.Contracts;

namespace Npc.Gateway;

/// <summary>기록 줄의 종류.</summary>
public enum RecordKind
{
    /// <summary>NPC 서버 → 게임서버 명령.</summary>
    Command,

    /// <summary>게임서버 → NPC 서버 이벤트.</summary>
    Event,
}

/// <summary>기록 파일의 한 줄. docs/15 §3.</summary>
/// <param name="Kind">명령인가 이벤트인가.</param>
/// <param name="Command">명령. Kind 가 Event 면 null.</param>
/// <param name="Event">이벤트. Kind 가 Command 면 null.</param>
public sealed record LinkRecord(RecordKind Kind, NpcCommand? Command, GameEvent? Event);

/// <summary>기록 파일의 소스 생성 직렬화 컨텍스트. 런타임 리플렉션 0.</summary>
[JsonSourceGenerationOptions(WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(LinkRecord))]
public sealed partial class LinkRecordJsonContext : JsonSerializerContext;

/// <summary>
/// 기록 데코레이터. docs/02 §2 · docs/15 §3.
///
/// 안쪽 링크를 그대로 통과시키면서 명령과 이벤트를 jsonl 로 남긴다.
/// <b>시각은 <see cref="Tick"/> 만 기록한다</b> — 패킷에 <c>DateTime</c> 이 없으므로(N4)
/// 기록 파일에도 벽시계가 들어갈 자리가 없다. 그래서 리플레이가 100% 일치한다.
///
/// <para>
/// <b>적는 일도 틱 루프 안에서 일어나므로 할당하지 않는다</b> (AGENTS.md §2.1). 봉투만 손으로 쓰고 패킷은
/// 소스 생성 직렬화에 맡긴다. 줄마다 <see cref="LinkRecord"/> 와 문자열을 만들던 때는 명령 하나에 1KB 를 넘게
/// 할당해, 기록을 켠 회차의 판정이 늘 "틱 할당" 으로 떨어졌다.
/// </para>
/// </summary>
public sealed class RecordingGameServerLink : IGameServerLink
{
    /// <summary>이만큼 모이면 틱이 끝나기 전에도 내보낸다. 5,000 명이 한꺼번에 움직이는 틱은 2MB 를 넘게 적는다.</summary>
    private const int BufferBytes = 1 << 16;

    /// <summary>마지막 한 줄이 넘쳐도 버퍼를 다시 잡지 않을 여유. 한 줄은 1KB 가 안 된다.</summary>
    private const int LineRoom = 1 << 12;

    private static readonly byte[] s_newLine = Encoding.UTF8.GetBytes(Environment.NewLine);

    private readonly IGameServerLink _inner;
    private readonly Stream _file;
    private readonly bool _ownsFile;
    private readonly LoggingReader _events;
    private readonly ArrayBufferWriter<byte> _buffer = new(BufferBytes + LineRoom);
    private readonly Utf8JsonWriter _json;

    /// <summary>파일에 기록한다.</summary>
    public RecordingGameServerLink(IGameServerLink inner, string path)
        : this(inner, new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, bufferSize: 0), ownsFile: true)
    {
    }

    /// <summary>임의의 스트림에 기록한다. 테스트가 쓴다. 내보내는 것은 <see cref="FlushAsync"/> 다.</summary>
    public RecordingGameServerLink(IGameServerLink inner, Stream file, bool ownsFile = false)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(file);

        _inner = inner;
        _file = file;
        _ownsFile = ownsFile;
        _events = new LoggingReader(inner.Events, this);
        _json = new Utf8JsonWriter(_buffer);

        // 직렬화기는 처음 쓸 때 타입 정보를 만든다. 미루면 첫 명령을 내는 틱이 그 할당을 문다.
        WriteCommand(default);
        WriteEvent(default);
        _buffer.ResetWrittenCount();
    }

    /// <summary>기록한 명령 수.</summary>
    public long CommandsRecorded { get; private set; }

    /// <summary>기록한 이벤트 수.</summary>
    public long EventsRecorded { get; private set; }

    /// <summary>읽을 때 기록하는 이벤트 스트림.</summary>
    public ChannelReader<GameEvent> Events => _events;

    /// <inheritdoc />
    public LinkState State => _inner.State;

    /// <inheritdoc />
    public LinkStats Stats => _inner.Stats;

    /// <inheritdoc />
    public event Action<LinkState>? StateChanged
    {
        add => _inner.StateChanged += value;
        remove => _inner.StateChanged -= value;
    }

    /// <summary>명령을 기록하고 안쪽으로 넘긴다.</summary>
    public void Enqueue(in NpcCommand command)
    {
        WriteCommand(in command);
        CommandsRecorded++;
        _inner.Enqueue(in command);
    }

    /// <inheritdoc />
    public ValueTask FlushAsync(CancellationToken ct)
    {
        Drain();
        return _inner.FlushAsync(ct);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        Drain();

        if (_ownsFile)
        {
            await _file.DisposeAsync().ConfigureAwait(false);
        }

        _json.Dispose();
        await _inner.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>봉투를 연다. 읽는 쪽의 모양은 <see cref="LinkRecord"/> 다 — 빈 쪽은 적지 않는다.</summary>
    private void Begin(RecordKind kind, ReadOnlySpan<byte> packet)
    {
        _json.WriteStartObject();
        _json.WriteNumber("Kind"u8, (int)kind);
        _json.WritePropertyName(packet);
    }

    private void End()
    {
        _json.WriteEndObject();
        _json.Flush();
        _json.Reset();

        _buffer.Write(s_newLine);

        if (_buffer.WrittenCount >= BufferBytes)
        {
            Drain();
        }
    }

    private void Drain()
    {
        _file.Write(_buffer.WrittenSpan);
        _buffer.ResetWrittenCount();
    }

    private void WriteCommand(in NpcCommand command)
    {
        Begin(RecordKind.Command, "Command"u8);
        JsonSerializer.Serialize(_json, command, LinkRecordJsonContext.Default.NpcCommand);
        End();
    }

    private void WriteEvent(in GameEvent ev)
    {
        Begin(RecordKind.Event, "Event"u8);
        JsonSerializer.Serialize(_json, ev, LinkRecordJsonContext.Default.GameEvent);
        End();
    }

    private void RecordEvent(in GameEvent ev)
    {
        WriteEvent(in ev);
        EventsRecorded++;
    }

    /// <summary>읽히는 이벤트를 기록하는 리더. 별도 스레드를 두지 않아 순서가 결정론적이다.</summary>
    private sealed class LoggingReader(ChannelReader<GameEvent> inner, RecordingGameServerLink owner)
        : ChannelReader<GameEvent>
    {
        public override bool TryRead(out GameEvent item)
        {
            if (!inner.TryRead(out item))
            {
                return false;
            }

            owner.RecordEvent(in item);
            return true;
        }

        public override ValueTask<bool> WaitToReadAsync(CancellationToken ct = default) =>
            inner.WaitToReadAsync(ct);

        public override bool CanCount => inner.CanCount;

        public override int Count => inner.Count;

        public override Task Completion => inner.Completion;
    }
}
