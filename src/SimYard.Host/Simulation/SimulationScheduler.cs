using System.Diagnostics;

namespace SimYard.Host.Simulation;

/// <summary>
/// 进程级仿真调度器：一条时间队列装所有在跑且未暂停的实例，一个定时器唤醒，到期的实例批量推进。
/// </summary>
/// <remarks>
/// <para>
/// 每个实例一任务、2ms 轮询的写法在实例上千时会被定时器唤醒淹没；这里把唤醒次数压到与实例数无关，
/// 只保留「还有多久到下一个到期项」。
/// </para>
/// <para>
/// 一个实例永远只在调度器线程里推进，引擎「单线程 + 不可变快照」的约定不变。
/// 非调度线程只改实例的暂停 / 倍速 / 单步状态，按「标记脏」排队，由调度器到点重算下一次到期时刻。
/// </para>
/// </remarks>
public sealed class SimulationScheduler : IAsyncDisposable
{
    private readonly TimeProvider _clock;
    private readonly object _gate = new();
    private readonly Dictionary<long, ScheduledRun> _entries = [];
    private readonly PriorityQueue<ScheduledRun, long> _queue = new();
    private readonly SemaphoreSlim _wake = new(0);
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _loop;
    private long _nextId;
    private long _ticket;
    private bool _drained;

    public SimulationScheduler(TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
        _loop = Task.Run(() => RunAsync(_cts.Token));
    }

    /// <summary>当前入队的未暂停实例数。</summary>
    public int ActiveCount
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>最近一次调度循环里所有实例的推进耗时（毫秒），供容量实验读取。</summary>
    public double LastPassMilliseconds { get; private set; }

    /// <summary>注册一个实例（创建时调用，状态为 Created，尚未开始推进）。</summary>
    public long Register(RunInstance instance)
    {
        lock (_gate)
        {
            long id = ++_nextId;
            _entries[id] = new ScheduledRun(id, instance);
            return id;
        }
    }

    /// <summary>注销一个实例（停止后调用，保证不再被推进）。</summary>
    public void Unregister(long id)
    {
        lock (_gate)
        {
            if (_entries.Remove(id, out ScheduledRun? run))
            {
                run.Removed = true;
            }
        }
    }

    /// <summary>实例状态变了（开始、暂停、恢复、倍速、单步、到期）：重排它，并提醒调度器重新算下一次唤醒。</summary>
    public void Notify(long id)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(id, out ScheduledRun? run))
            {
                run.Dirty = true;
            }
        }

        Wake();
    }

    private void Wake()
    {
        // 调度器空等时占着一个信号量名额，Release 叫醒它；它被叫醒后（TryWait 成功）名额空出来，
        // 下一次外部通知才能再叫醒。没有空等的调度器时 Release 不做事。
        bool release;
        lock (_gate)
        {
            release = _drained;
        }

        if (release)
        {
            try
            {
                _wake.Release();
            }
            catch (SemaphoreFullException)
            {
                // 已经有一个待取的唤醒名额，不重复。
            }
        }
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            long waitTicks = long.MaxValue;
            try
            {
                // 每一轮到这里 = 一次唤醒（进程启动后的第一轮也算）：把它处理到期项的耗时记下。
                Stopwatch passStart = Stopwatch.StartNew();
                waitTicks = ProcessDue(_clock.GetTimestamp());
                SimulationMetrics.RecordWake(passStart.Elapsed.TotalMicroseconds);
            }
            catch (Exception exception)
            {
                // 调度器不能因为单个实例失败而停摆：异常已由实例自己记录。
                Console.Error.WriteLine($"[SimulationScheduler] {exception.GetType().Name}: {exception.Message}");
            }

            if (waitTicks <= 0)
            {
                continue;
            }

            // 计数「真正睡下」的次数：有到期项但算出的等待太短时，循环会连续补跑而不睡。
            // 桌面/服务器计时器粒度约 1~15ms，界限内不足 1ms 的等待不会实际入眠。
            if (waitTicks < _clock.TimestampFrequency / 1000)
            {
                await Task.Delay(1, cancellationToken).ConfigureAwait(false);
            }

            // waitTicks 是 TimeProvider 时间戳刻度（TimestampFrequency），换算成时长再等。
            TimeSpan wait = waitTicks == long.MaxValue
                ? Timeout.InfiniteTimeSpan
                : TimeSpan.FromSeconds(Math.Max(1, waitTicks) / (double)_clock.TimestampFrequency);

            // 置位与复查在同一把锁里：ProcessDue 之后、置位之前来的通知会把实例标脏，这里看得到，不会丢唤醒。
            lock (_gate)
            {
                _drained = true;
                if (_entries.Values.Any(entry => entry.Dirty))
                {
                    _drained = false;
                    continue;
                }
            }

            try
            {
                await _wake.WaitAsync(wait, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            finally
            {
                lock (_gate)
                {
                    _drained = false;
                }
            }
        }
    }

    /// <summary>处理所有到期项，返回距离下一次到期还有多少 TimeProvider 时间片（无穷表示没有在跑的实例）。</summary>
    private long ProcessDue(long now)
    {
        Stopwatch passStart = Stopwatch.StartNew();
        long waitTicks;

        // 先把被外部改过状态的实例重算一遍到期时刻。
        List<ScheduledRun> dirty = [];
        lock (_gate)
        {
            foreach (ScheduledRun run in _entries.Values)
            {
                if (run.Dirty)
                {
                    run.Dirty = false;
                    dirty.Add(run);
                }
            }
        }

        foreach (ScheduledRun run in dirty)
        {
            Schedule(run);
        }

        while (true)
        {
            ScheduledRun? next;
            lock (_gate)
            {
                if (!_queue.TryPeek(out next, out long due) || due > now)
                {
                    next = null;
                }
                else
                {
                    _queue.Dequeue();
                }
            }

            if (next is null)
            {
                break;
            }

            if (next.Removed || next.Ticket != next.ScheduledTicket)
            {
                continue;
            }

            // 到期：推进一次（推进失败时实例会自己停止，停止会把它从表里拿掉）。
            try
            {
                next.Instance.StepFromScheduler();
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine($"[SimulationScheduler] 实例 {next.Instance.Id} 推进异常：{exception.GetType().Name}");
            }

            now = _clock.GetTimestamp();
            Schedule(next);
        }

        waitTicks = long.MaxValue;
        now = _clock.GetTimestamp();
        lock (_gate)
        {
            foreach (ScheduledRun run in _entries.Values)
            {
                if (run.NextDue != long.MaxValue)
                {
                    waitTicks = Math.Min(waitTicks, run.NextDue - now);
                }
            }
        }

        LastPassMilliseconds = passStart.Elapsed.TotalMilliseconds;
        return waitTicks == long.MaxValue ? long.MaxValue : Math.Max(0, waitTicks);
    }

    /// <summary>按实例当前状态重算下一次到期时刻并入队。暂停或已停止的实例不入队。</summary>
    private void Schedule(ScheduledRun run)
    {
        long now = _clock.GetTimestamp();
        long due = run.Instance.ComputeNextDue(now);
        lock (_gate)
        {
            if (run.Removed)
            {
                return;
            }

            run.NextDue = due;
            run.ScheduledTicket = ++_ticket;
            run.Ticket = run.ScheduledTicket;
            if (due != long.MaxValue)
            {
                _queue.Enqueue(run, due);
            }
        }
    }

    /// <summary>调度器里的一个实例条目。</summary>
    private sealed class ScheduledRun(long id, RunInstance instance)
    {
        public long Id { get; } = id;

        public RunInstance Instance { get; } = instance;

        public bool Dirty { get; set; } = true;

        public bool Removed { get; set; }

        public long NextDue { get; set; }

        public long ScheduledTicket { get; set; }

        public long Ticket { get; set; }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await _cts.CancelAsync();
        try
        {
            await _loop.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception)
        {
            // 调度循环已退出或超时：不再等待。
        }
    }

    private bool _disposed;
}
