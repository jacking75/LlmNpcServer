using System.Buffers.Text;
using System.Collections.Immutable;
using System.Text.Json;
using Npc.Contracts;

namespace Npc.WorldSpec.Runs;

/// <summary>기록 한 줄. 명령이거나 이벤트다.</summary>
/// <param name="Line">파일의 줄 번호. 1 부터.</param>
/// <param name="IsCommand">명령인가. 아니면 이벤트다.</param>
/// <param name="Kind"><see cref="NpcCommandKind"/> 또는 <see cref="GameEventKind"/>.</param>
/// <param name="Npc">전역 NPC id. 0 = 특정 NPC 의 것이 아니다.</param>
/// <param name="Tick">명령을 낸 틱 또는 이벤트가 일어난 틱.</param>
/// <param name="Sequence">이벤트 시퀀스. 명령은 0.</param>
/// <param name="Correlation">상관 ID.</param>
/// <param name="Poi">대상 장소 또는 일어난 장소.</param>
/// <param name="Zone">존.</param>
/// <param name="Code">이벤트의 세부 코드.</param>
/// <param name="Signature">
/// 내용의 지문. <b>시퀀스와 상관 ID 는 뺀다</b> — 한 번 갈라진 뒤에는 같은 행동에도 다른 번호가 붙는다.
/// 누구의 것인지도 넣지 않는다. 인원이 바뀐 세계와 견줄 때는 번호가 아니라 이름으로 짝을 짓는다.
/// </param>
public readonly record struct LinkRow(
    int Line,
    bool IsCommand,
    byte Kind,
    int Npc,
    long Tick,
    long Sequence,
    uint Correlation,
    ushort Poi,
    ushort Zone,
    byte Code,
    ulong Signature)
{
    /// <summary>이 종류의 이벤트인가.</summary>
    public bool Is(GameEventKind kind) => !IsCommand && Kind == (byte)kind;

    /// <summary>이 종류의 명령인가.</summary>
    public bool Is(NpcCommandKind kind) => IsCommand && Kind == (byte)kind;
}

/// <summary>
/// 링크 기록(<c>link.jsonl</c>)을 읽는다.
///
/// <para>
/// 기록기의 타입(<c>Npc.Gateway.LinkRecord</c>)으로 역직렬화하지 않는다. 이 프로젝트는 링크 구현을
/// 참조하지 않고, NPC 500 의 하루가 40MB 라 줄마다 객체를 만들면 읽는 데 여러 초가 걸린다.
/// 두 표현이 어긋나는지는 <c>LinkLogTests</c> 가 기록기의 출력으로 본다.
/// </para>
/// </summary>
public sealed class LinkLog
{
    private LinkLog(ImmutableArray<LinkRow> rows, long ticks, long lastTick, int commands)
    {
        Rows = rows;
        Ticks = ticks;
        LastTick = lastTick;
        Commands = commands;
    }

    /// <summary>틱 신호를 뺀 줄 전부. 파일 순서다.</summary>
    public ImmutableArray<LinkRow> Rows { get; }

    /// <summary>틱 신호 수.</summary>
    public long Ticks { get; }

    /// <summary>마지막 틱.</summary>
    public long LastTick { get; }

    /// <summary>명령 수.</summary>
    public int Commands { get; }

    /// <summary>파일을 읽는다.</summary>
    /// <exception cref="InvalidDataException">기록의 모양이 아니다.</exception>
    public static LinkLog Read(string path) => Parse(File.ReadAllBytes(path));

    /// <summary>바이트에서 읽는다.</summary>
    public static LinkLog Parse(ReadOnlySpan<byte> bytes)
    {
        // 한 줄이 약 380바이트다. 넉넉히 잡아 다시 늘리는 복사를 줄인다.
        var rows = ImmutableArray.CreateBuilder<LinkRow>(Math.Max(16, bytes.Length / 350));
        long ticks = 0;
        long lastTick = 0;
        int commands = 0;
        int line = 0;

        while (!bytes.IsEmpty)
        {
            int end = bytes.IndexOf((byte)'\n');
            ReadOnlySpan<byte> text = (end < 0 ? bytes : bytes[..end]).Trim((byte)'\r');

            bytes = end < 0 ? default : bytes[(end + 1)..];
            line++;

            if (text.IsEmpty)
            {
                continue;
            }

            LinkRow row;

            try
            {
                row = ParseRow(text, line);
            }
            catch (JsonException e)
            {
                throw new InvalidDataException($"기록 {line}번째 줄을 읽지 못했다: {e.Message}", e);
            }

            if (row.Is(GameEventKind.TickSync))
            {
                ticks++;
                lastTick = row.Tick;
                continue;
            }

            commands += row.IsCommand ? 1 : 0;
            rows.Add(row);
        }

        return new LinkLog(rows.DrainToImmutable(), ticks, lastTick, commands);
    }

    private static LinkRow ParseRow(ReadOnlySpan<byte> text, int line)
    {
        var reader = new Utf8JsonReader(text);
        bool isCommand = false;
        bool known = false;
        byte kind = 0;
        int npc = 0;
        long tick = 0;
        long sequence = 0;
        uint correlation = 0;
        ushort poi = 0;
        ushort zone = 0;
        byte code = 0;
        ulong signature = 14_695_981_039_346_656_037;
        ReadOnlySpan<byte> field = default;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.PropertyName)
            {
                // 깊이 1 은 봉투, 2 는 패킷의 필드, 3 은 강타입 ID 의 Value 와 좌표다.
                if (reader.CurrentDepth == 1)
                {
                    bool command = reader.ValueTextEquals("Command"u8);

                    if (command || reader.ValueTextEquals("Event"u8))
                    {
                        isCommand = command;
                        known = true;
                    }
                }
                else if (reader.CurrentDepth == 2)
                {
                    field = reader.ValueSpan;
                }

                continue;
            }

            if (reader.TokenType != JsonTokenType.Number || reader.CurrentDepth < 2)
            {
                continue;
            }

            ReadOnlySpan<byte> raw = reader.ValueSpan;

            if (field.SequenceEqual("Sequence"u8))
            {
                sequence = Integer(raw);
                continue;
            }

            if (field.SequenceEqual("Correlation"u8))
            {
                correlation = (uint)Integer(raw);
                continue;
            }

            if (field.SequenceEqual("Npc"u8))
            {
                npc = (int)Integer(raw);
                continue;
            }

            foreach (byte b in raw)
            {
                signature = (signature ^ b) * 1_099_511_628_211;
            }

            signature = (signature ^ (byte)',') * 1_099_511_628_211;

            if (field.SequenceEqual("Kind"u8))
            {
                kind = (byte)Integer(raw);
            }
            else if (field.SequenceEqual("IssuedAt"u8) || field.SequenceEqual("OccurredAt"u8))
            {
                tick = Integer(raw);
            }
            else if (field.SequenceEqual("TargetPoi"u8) || field.SequenceEqual("Poi"u8))
            {
                poi = (ushort)Integer(raw);
            }
            else if (field.SequenceEqual("Zone"u8))
            {
                zone = (ushort)Integer(raw);
            }
            else if (field.SequenceEqual("Code"u8))
            {
                code = (byte)Integer(raw);
            }
        }

        return known && kind != 0
            ? new LinkRow(line, isCommand, kind, npc, tick, sequence, correlation, poi, zone, code,
                isCommand ? ~signature : signature)
            : throw new JsonException("Command 도 Event 도 아니다");
    }

    private static long Integer(ReadOnlySpan<byte> raw) =>
        Utf8Parser.TryParse(raw, out long value, out int used) && used == raw.Length
            ? value
            : throw new JsonException("정수 자리에 정수가 아닌 값이 있다");
}
