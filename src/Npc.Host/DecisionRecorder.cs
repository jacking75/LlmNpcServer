using System.Buffers;
using System.Collections.Concurrent;
using System.Text.Encodings.Web;
using System.Text.Json;
using Npc.Contracts;
using Npc.Core;
using Npc.Core.Plan;
using Npc.Host.Replan;
using Npc.Llm;
using Npc.MasterData;
using Npc.Planning;
using Npc.Runtime;

namespace Npc.Host;

/// <summary>
/// 결정 기록을 파일로 쓴다 (<c>--decisions</c>). 링을 <b>틱 루프 밖</b>에서 비우고 번호를 이름으로 바꾼다.
///
/// <para>
/// 형식은 JSONL 이다. 첫 줄이 회차 조건, 마지막 줄이 건수와 <b>잃은 건수</b>다. 마지막 줄이 없으면
/// 끝까지 쓰지 못한 회차다 — 읽는 쪽이 그것을 온전한 기록으로 세지 않게 하려는 것이다.
/// </para>
///
/// <para>
/// 결정 번호는 틱 루프의 것만 순증한다. 재계획 워커의 채택·거절은 스레드 스케줄에 따라 순서가 달라지므로
/// 다른 번호(<c>worker</c>)를 쓴다 — 섞으면 같은 입력의 두 회차가 다른 번호를 갖는다.
/// </para>
/// </summary>
internal sealed class DecisionRecorder : IAsyncDisposable
{
    /// <summary>파일 형식 이름.</summary>
    public const string Schema = "npc.world.decisions/1";

    private const int BatchSize = 1_024;
    private const int IdleDelayMs = 2;

    private readonly DecisionRing _ring;
    private readonly MasterDataSet _data;
    private readonly NpcStore _store;
    private readonly PlanStore _plans;
    private readonly InterruptMatcher _interrupts;
    private readonly TextWriter _log;
    private readonly FileStream _file;
    private readonly ArrayBufferWriter<byte> _buffer = new(1 << 16);
    private readonly Utf8JsonWriter _json;
    private readonly ConcurrentQueue<WorkerResult> _worker = new();
    private readonly DecisionRecord[] _batch = new DecisionRecord[BatchSize];
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _pump;

    private long _workerWritten;
    private bool _completed;

    private readonly record struct WorkerResult(
        long Tick, int Npc, BucketKey Bucket, string? Goal, string Code, string Detail);

    /// <summary>파일을 열고 쓰기를 시작한다.</summary>
    public DecisionRecorder(
        DecisionRing ring,
        string path,
        MasterDataSet data,
        NpcStore store,
        PlanStore plans,
        InterruptMatcher interrupts,
        HostOptions options,
        TextWriter log)
    {
        ArgumentNullException.ThrowIfNull(ring);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        _ring = ring;
        _data = data;
        _store = store;
        _plans = plans;
        _interrupts = interrupts;
        _log = log;
        Path = System.IO.Path.GetFullPath(path);

        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);

        _file = new FileStream(Path, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 16);
        _json = new Utf8JsonWriter(
            _buffer, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

        _json.WriteStartObject();
        _json.WriteString("schema", Schema);
        _json.WriteString("contentHash", data.ContentHash);
        _json.WriteNumber("seed", options.Seed);
        _json.WriteNumber("npcs", store.Count);
        _json.WriteNumber("timeScale", options.TimeScale);
        EndLine();
        Flush();

        _pump = Task.Run(PumpAsync, CancellationToken.None);
    }

    /// <summary>쓰는 파일.</summary>
    public string Path { get; }

    /// <summary>파일에 쓴 결정 수.</summary>
    public long Written { get; private set; }

    /// <summary>링이 넘쳐 잃은 결정 수.</summary>
    public long Lost => _ring.Lost;

    /// <summary>파일 쓰기가 실패한 이유. 없으면 null.</summary>
    public string? Error { get; private set; }

    /// <summary>재계획 워커의 채택·거절을 적는다. 워커 스레드에서 부른다.</summary>
    /// <param name="job">재계획 요청.</param>
    /// <param name="result">컴파일 결과. 플랜이 없으면 거절이다.</param>
    /// <param name="tick">반영한 틱.</param>
    public void OnReplanResult(ReplanJob job, PlanCompileResult result, Tick tick)
    {
        // 검증을 통과했는데 플랜이 없으면 호출 자체가 실패했거나 예산이 막은 것이다.
        string code = result.Validation.IsValid ? "NoPlan" : result.Validation.Code;

        _worker.Enqueue(new WorkerResult(
            tick.Value, job.GlobalNpc, job.Bucket, result.Plan?.Goal, code,
            result.Stats.Error ?? result.Validation.Detail));
    }

    /// <summary>남은 것을 전부 쓰고 닫는다. 틱 루프와 워커가 멈춘 뒤에 부른다.</summary>
    public async Task CompleteAsync()
    {
        if (_completed)
        {
            return;
        }

        _completed = true;

        await _stop.CancelAsync().ConfigureAwait(false);
        await _pump.ConfigureAwait(false);

        if (Error is null)
        {
            try
            {
                DrainAll();

                _json.WriteStartObject();
                _json.WriteBoolean("end", true);
                _json.WriteNumber("written", Written);
                _json.WriteNumber("lost", _ring.Lost);
                _json.WriteNumber("worker", _workerWritten);
                EndLine();
                Flush();
            }
            catch (IOException ex)
            {
                Fail(ex);
            }
        }

        await _file.DisposeAsync().ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await CompleteAsync().ConfigureAwait(false);

        _json.Dispose();
        _stop.Dispose();
    }

    private async Task PumpAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                DrainAll();
                await Task.Delay(IdleDelayMs, _stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (IOException ex)
            {
                // 디스크가 찼다고 서버를 세우지 않는다. 대신 마지막 줄이 없어 온전하지 않은 기록이 된다.
                Fail(ex);
                return;
            }
        }
    }

    private void Fail(IOException ex)
    {
        Error = ex.Message;
        _log.WriteLine($"decisions: write failed — {ex.Message}");
    }

    private void DrainAll()
    {
        while (_ring.HasUnread)
        {
            int count = _ring.Drain(_batch);

            for (int i = 0; i < count; i++)
            {
                Write(in _batch[i]);
            }
        }

        while (_worker.TryDequeue(out WorkerResult result))
        {
            Write(in result);
        }

        Flush();
    }

    private void Write(in DecisionRecord record)
    {
        _json.WriteStartObject();
        _json.WriteNumber("id", record.Id);
        _json.WriteNumber("tick", record.Tick);
        _json.WriteNumber("npc", record.Npc);
        _json.WriteString("kind", record.Kind.ToString());
        _json.WriteString("cause", record.Cause.ToString());

        if (record.Parent != 0)
        {
            _json.WriteNumber("parent", record.Parent);
        }

        if (record.Sequence != 0)
        {
            _json.WriteNumber("sequence", record.Sequence);
        }

        if (record.Correlation != 0)
        {
            _json.WriteNumber("correlation", record.Correlation);
        }

        WritePlan(record.Npc, record.Plan);

        if (record.PreviousPlan != record.Plan)
        {
            _json.WriteNumber("previousPlan", record.PreviousPlan);
        }

        _json.WriteNumber("step", record.Step);

        if (record.Action != 0)
        {
            _json.WriteString("action", _data.ActionName(new ActionId(record.Action)));
        }

        switch (record.Kind)
        {
            case DecisionKind.Interrupt:
                _json.WriteString("event", ((GameEventKind)record.Code).ToString());

                if (record.Detail < _interrupts.Rules.Count)
                {
                    _json.WriteString("rule", _interrupts.Rules.Rules[record.Detail].Id);
                }

                break;

            case DecisionKind.StepFailed or DecisionKind.StepTimeout:
                _json.WriteString("reason", ((ActionFailReason)record.Detail).ToString());
                break;

            case DecisionKind.FailPolicy:
                _json.WriteString("policy", ((StepFailPolicy)record.Detail).ToString());
                break;

            case DecisionKind.RetryDelayed:
                _json.WriteNumber("failures", record.Code);
                _json.WriteNumber("untilTick", record.Tick + record.Detail);
                break;
        }

        _json.WriteStartArray("flags");

        if (record.Flags != WorldFlags.None)
        {
            foreach (string flag in _data.Flags.Format(record.Flags).Split('|'))
            {
                _json.WriteStringValue(flag);
            }
        }

        _json.WriteEndArray();
        EndLine();
        Written++;
    }

    private void WritePlan(int globalNpc, int planId)
    {
        _json.WriteNumber("plan", planId);

        // 개체 플랜은 512칸 링이라 쓰는 사이에 회수될 수 있다. 회수됐으면 번호만 남긴다.
        if (_store.SlotOf(globalNpc) is not (>= 0 and int slot)
            || !_plans.TryPeekFor(slot, planId, out CompiledPlan plan))
        {
            return;
        }

        _json.WriteString("goal", plan.Goal);
        _json.WriteString("origin", plan.Origin.ToString());
        _json.WriteNumber("planVersion", plan.Version);

        // 폴백과 최후 플랜은 버킷에 속하지 않는다.
        if (plan.Origin != PlanOrigin.Fallback)
        {
            _json.WriteString("bucket", plan.Bucket.Format(_data.Archetypes[plan.Bucket.A].Id));
        }
    }

    private void Write(in WorkerResult result)
    {
        _json.WriteStartObject();
        _json.WriteNumber("worker", ++_workerWritten);
        _json.WriteNumber("tick", result.Tick);

        if (result.Npc != 0)
        {
            _json.WriteNumber("npc", result.Npc);
        }

        _json.WriteString("kind", result.Goal is null ? "PlanRejected" : "PlanAccepted");
        _json.WriteString("cause", "Replan");
        _json.WriteString("bucket", result.Bucket.Format(_data.Archetypes[result.Bucket.A].Id));

        if (result.Goal is { } goal)
        {
            _json.WriteString("goal", goal);
        }
        else
        {
            _json.WriteString("reason", result.Code);
            _json.WriteString("detail", result.Detail);
        }

        EndLine();
    }

    private void EndLine()
    {
        _json.WriteEndObject();
        _json.Flush();
        _json.Reset();
        _buffer.Write("\n"u8);
    }

    private void Flush()
    {
        if (_buffer.WrittenCount == 0)
        {
            return;
        }

        _file.Write(_buffer.WrittenSpan);
        _file.Flush();
        _buffer.ResetWrittenCount();
    }
}
