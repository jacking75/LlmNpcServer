using System.Collections.Immutable;
using System.Text.Json;
using Npc.Core;

namespace Npc.WorldSpec.Runs;

/// <summary>결정 한 건. 필드의 뜻은 <c>docs/index.html#manual-design</c> §7 의 표다.</summary>
public sealed record DecisionRow(
    long Id,
    long Parent,
    long Tick,
    int Npc,
    DecisionKind Kind,
    DecisionCause Cause,
    long Sequence,
    uint Correlation,
    int Plan,
    string? Goal,
    string? Origin,
    int? PlanVersion,
    string? Bucket,
    int Step,
    string? Action,
    string? Event,
    string? Rule,
    string? Reason,
    string? Policy,
    int? Failures,
    long? UntilTick,
    ImmutableArray<string> Flags);

/// <summary>재계획 워커가 받은 답 한 건.</summary>
/// <param name="Tick">반영하거나 버린 틱.</param>
/// <param name="Npc">NPC. 여럿이 나눠 쓰는 계획이면 0 이다.</param>
/// <param name="Reason">버린 까닭. 채택했으면 null.</param>
public sealed record WorkerAnswer(long Tick, int Npc, string? Reason);

/// <summary>결정 기록(<c>decisions.jsonl</c>)을 읽는다. 재계획 워커의 줄은 번호 체계가 달라 따로 둔다.</summary>
/// <param name="Rows">번호 오름차순.</param>
/// <param name="Answers">워커가 받은 답. 적힌 순서다.</param>
/// <param name="Lost">링이 넘쳐 잃은 건수.</param>
/// <param name="Complete">마지막 줄까지 쓰였는가. 아니면 뒤가 잘린 기록이다.</param>
public sealed record DecisionLog(
    ImmutableArray<DecisionRow> Rows, ImmutableArray<WorkerAnswer> Answers, long Lost, bool Complete)
{
    /// <summary>이 기록만으로 "없었다" 고 말할 수 있는가.</summary>
    public bool Whole => Complete && Lost == 0;

    /// <summary>파일을 읽는다.</summary>
    public static DecisionLog Read(string path)
    {
        var rows = ImmutableArray.CreateBuilder<DecisionRow>();
        var answers = ImmutableArray.CreateBuilder<WorkerAnswer>();
        long lost = 0;
        bool complete = false;
        int line = 0;

        ReadOnlyMemory<byte> bytes = File.ReadAllBytes(path);

        while (!bytes.IsEmpty)
        {
            int end = bytes.Span.IndexOf((byte)'\n');
            ReadOnlyMemory<byte> text = end < 0 ? bytes : bytes[..end];

            bytes = end < 0 ? default : bytes[(end + 1)..];
            line++;

            if (text.Span.Trim((byte)'\r').IsEmpty)
            {
                continue;
            }

            try
            {
                using JsonDocument document = JsonDocument.Parse(text);
                JsonElement root = document.RootElement;

                if (root.TryGetProperty("id", out _))
                {
                    rows.Add(Parse(root));
                }
                else if (root.TryGetProperty("end", out _))
                {
                    lost = root.GetProperty("lost").GetInt64();
                    complete = true;
                }
                else if (root.TryGetProperty("worker", out _))
                {
                    answers.Add(new WorkerAnswer(
                        root.GetProperty("tick").GetInt64(),
                        root.TryGetProperty("npc", out JsonElement npc) ? npc.GetInt32() : 0,
                        root.TryGetProperty("reason", out JsonElement reason) ? reason.GetString() : null));
                }
            }
            catch (Exception e) when (e is JsonException or KeyNotFoundException or ArgumentException)
            {
                throw new InvalidDataException($"결정 기록 {line}번째 줄을 읽지 못했다: {e.Message}", e);
            }
        }

        return new DecisionLog(rows.ToImmutable(), answers.ToImmutable(), lost, complete);
    }

    /// <summary>번호로 찾는다. 잃었거나 없으면 null.</summary>
    public DecisionRow? Find(long id)
    {
        int low = 0;
        int high = Rows.Length - 1;

        while (low <= high)
        {
            int middle = (low + high) >>> 1;
            long at = Rows[middle].Id;

            if (at == id)
            {
                return Rows[middle];
            }

            if (at < id)
            {
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        return null;
    }

    /// <summary>
    /// 이 결정에서 부모를 따라 올라간 줄기. 첫 칸이 이 결정이고 마지막 칸이 뿌리다.
    /// 부모를 잃었으면 거기서 끊긴다.
    /// </summary>
    public ImmutableArray<DecisionRow> ChainOf(DecisionRow decision)
    {
        ArgumentNullException.ThrowIfNull(decision);

        var chain = ImmutableArray.CreateBuilder<DecisionRow>();

        for (DecisionRow? row = decision; row is not null; row = row.Parent == 0 ? null : Find(row.Parent))
        {
            chain.Add(row);
        }

        return chain.ToImmutable();
    }

    private static DecisionRow Parse(JsonElement root)
    {
        return new DecisionRow(
            root.GetProperty("id").GetInt64(),
            Long("parent"),
            root.GetProperty("tick").GetInt64(),
            root.GetProperty("npc").GetInt32(),
            Enum.Parse<DecisionKind>(root.GetProperty("kind").GetString()!),
            Enum.Parse<DecisionCause>(root.GetProperty("cause").GetString()!),
            Long("sequence"),
            (uint)Long("correlation"),
            root.GetProperty("plan").GetInt32(),
            Text("goal"),
            Text("origin"),
            root.TryGetProperty("planVersion", out JsonElement version) ? version.GetInt32() : null,
            Text("bucket"),
            (int)Long("step"),
            Text("action"),
            Text("event"),
            Text("rule"),
            Text("reason"),
            Text("policy"),
            root.TryGetProperty("failures", out JsonElement failures) ? failures.GetInt32() : null,
            root.TryGetProperty("untilTick", out JsonElement until) ? until.GetInt64() : null,
            [.. root.GetProperty("flags").EnumerateArray().Select(f => f.GetString()!)]);

        long Long(string name) => root.TryGetProperty(name, out JsonElement value) ? value.GetInt64() : 0;

        string? Text(string name) => root.TryGetProperty(name, out JsonElement value) ? value.GetString() : null;
    }
}
