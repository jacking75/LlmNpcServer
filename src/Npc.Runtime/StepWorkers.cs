using Npc.Contracts;
using Npc.Core.Plan;

namespace Npc.Runtime;

/// <summary>
/// 틱 한 곳에서 스텝을 확정하고, 독립적인 명령 계산만 나눈다.
/// 배열은 한 회차 동안 재사용한다. 슬롯 순서와 계산 순서를 분리해 완료 순서가 결과에 섞이지 않는다.
/// </summary>
internal sealed class StepWorkers : IDisposable
{
    private const int Capacity = 8192;
    private const int Block = 64;
    private const int Width = CommandEmitter.MaxCommandsPerStep;
    private readonly NpcServerLoop _loop;
    private readonly PlanExecutor _executor;
    private readonly Lane[] _lanes;
    private readonly Job[] _jobs = new Job[Capacity];
    private readonly NpcCommand[] _commands = new NpcCommand[Capacity * Width];
    private readonly byte[] _remaining = new byte[ushort.MaxValue + 1];
    private readonly byte[] _owner = new byte[ushort.MaxValue + 1];
    private int _count;
    private Tick _tick;

    private struct Job
    {
        public int Npc;
        public ushort Zone;
        public CompiledStep Step;
        public CorrelationId Correlation;
        public int Written;
        public long Deadline;
    }

    public StepWorkers(NpcServerLoop loop, PlanExecutor executor, int count)
    {
        _loop = loop;
        _executor = executor;
        _lanes = new Lane[count];
        try
        {
            for (int i = 0; i < count; i++) _lanes[i] = new Lane(this, i);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Add(int npc, ushort zone, in CompiledStep step, CorrelationId correlation, Tick tick, IGameServerLink link)
    {
        ref Job job = ref _jobs[_count++];
        job.Npc = npc;
        job.Zone = zone;
        job.Step = step;
        job.Correlation = correlation;
        if (_count == Capacity) Flush(tick, link);
    }

    public void Flush(Tick tick, IGameServerLink link)
    {
        if (_count == 0) return;
        _tick = tick;
        if (_count < Block * _lanes.Length)
        {
            for (int i = 0; i < _count; i++) Prepare(i);
        }
        else
        {
            Partition();
            for (int i = 1; i < _lanes.Length; i++) _lanes[i].Start();
            _lanes[0].Compute();
            for (int i = 1; i < _lanes.Length; i++)
            {
                Lane lane = _lanes[i];
                lane.Finish();
                _loop.OffloadedSteps += lane.Count;
                _loop.WorkerAllocatedBytes += lane.Allocated;
            }

            foreach (Lane lane in _lanes)
            {
                if (lane.Error is { } error) throw new InvalidOperationException("NPC command worker failed.", error);
            }
        }

        for (int i = 0; i < _count; i++)
        {
            ref Job job = ref _jobs[i];
            _executor.Commit(job.Npc, job.Step, _commands.AsSpan(i * Width, job.Written), job.Deadline, link);
        }

        _count = 0;
    }

    // 인구 대신 이번에 명령을 내는 NPC 수로 나눈다. 이동한 NPC도 새 존에서 바로 배정된다.
    private void Partition()
    {
        foreach (Lane lane in _lanes) lane.Count = 0;
        for (int i = 0; i < _count; i++)
        {
            int zone = _jobs[i].Zone;
            if (_remaining[zone] == 0)
            {
                int least = 0;
                for (int j = 1; j < _lanes.Length; j++)
                {
                    if (_lanes[j].Count < _lanes[least].Count) least = j;
                }

                _owner[zone] = (byte)least;
                _remaining[zone] = Block;
            }

            _remaining[zone]--;
            Lane target = _lanes[_owner[zone]];
            target.Indices[target.Count++] = i;
        }

        for (int i = 0; i < _count; i++) _remaining[_jobs[i].Zone] = 0;
    }

    private void Prepare(int index)
    {
        ref Job job = ref _jobs[index];
        job.Written = _executor.Prepare(job.Npc, job.Step, job.Correlation, _tick,
            _commands.AsSpan(index * Width, Width), out job.Deadline);
    }

    public void Dispose()
    {
        foreach (Lane? lane in _lanes) lane?.Dispose();
    }

    // 유휴 스레드는 신호가 올 때까지 잔다. 틱 작성자는 자기 몫을 계산한 뒤 완료 게시만 확인한다.
    private sealed class Lane : IDisposable
    {
        private readonly StepWorkers _batch;
        private readonly Thread? _thread;
        private readonly AutoResetEvent? _start;
        private volatile bool _stop;
        private volatile bool _done;
        public readonly int[] Indices = new int[Capacity];
        public int Count;
        public Exception? Error;
        public long Allocated;

        public Lane(StepWorkers batch, int index)
        {
            _batch = batch;
            if (index == 0) return;
            _thread = new Thread(Run) { IsBackground = true, Name = $"NPC step {index}" };
            _start = new AutoResetEvent(false);
            try
            {
                _thread.Start();
            }
            catch
            {
                _start.Dispose();
                throw;
            }
        }

        public void Start()
        {
            _done = false;
            _start!.Set();
        }

        private void Run()
        {
            while (true)
            {
                _start!.WaitOne();
                if (_stop) return;
                long before = GC.GetAllocatedBytesForCurrentThread();
                Compute();
                Allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                _done = true;
            }
        }

        public void Compute()
        {
            try
            {
                for (int i = 0; i < Count; i++) _batch.Prepare(Indices[i]);
            }
            catch (Exception ex)
            {
                Error = ex;
            }
        }

        public void Finish()
        {
            var spin = new SpinWait();
            while (!_done) spin.SpinOnce(sleep1Threshold: -1);
        }

        public void Dispose()
        {
            if (_thread is null) return;
            _stop = true;
            _start!.Set();
            _thread.Join();
            _start.Dispose();
        }
    }
}
