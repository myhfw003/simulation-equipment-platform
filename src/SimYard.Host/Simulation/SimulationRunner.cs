using SimYard.Core.Engine;

namespace SimYard.Host.Simulation;

/// <summary>
/// 以单调时钟为准推进仿真，定时器只负责等待；每轮限制追帧步数。
/// </summary>
/// <remarks>
/// 时钟控制（暂停 / 继续 / 单步 / 调速）只改推进节奏，不改仿真内核：内核仍然按固定步长推进，
/// 这里决定推进多少步。倍速与暂停都通过「重设基准」实现，暂停期间挂钟走过的时长不计入，
/// 恢复后不会出现一次性追帧的突跳。
/// </remarks>
internal sealed class SimulationRunner(SimulationEngine engine, TimeProvider? clock = null)
{
    private const int MaxCatchUpSteps = 100;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly long _ticksPerStep = (long)Math.Round(engine.StepSeconds * TimeSpan.TicksPerSecond);
    private long _advanced;
    private long _speedBaseAdvanced;
    private long _speedBaseTimestamp;
    private double _speed = 1.0;
    private long _stepRequests;
    private volatile bool _paused;

    /// <summary>已推进的仿真时长（秒）。与墙上时间无关，只随推进步数增长。</summary>
    public double ElapsedSeconds => SecondsAt(Interlocked.Read(ref _advanced));

    /// <summary>是否处于暂停状态。暂停时仿真时间不再前进。</summary>
    public bool IsPaused => _paused;

    /// <summary>当前倍速。1 为正常，范围 0.1~60。</summary>
    public double Speed => Volatile.Read(ref _speed);

    public void Pause() => _paused = true;

    public void Resume()
    {
        _paused = false;
        // 暂停期间的挂钟时长不算数，否则恢复会一次性追上一大段。
        Rebase();
    }

    /// <summary>设置倍速。基准同时重设，避免切换瞬间跳变。</summary>
    public void SetSpeed(double speed)
    {
        Volatile.Write(ref _speed, speed);
        Rebase();
    }

    /// <summary>请求单步推进。单步不受暂停与倍速影响。</summary>
    public void RequestStep(int steps = 1)
    {
        if (steps > 0)
        {
            Interlocked.Add(ref _stepRequests, steps);
        }
    }

    /// <summary>开始推进前重设基准时刻（仿真起点 = 此刻）。</summary>
    public void ResetBase() => Rebase();

    private void Rebase()
    {
        Interlocked.Exchange(ref _speedBaseAdvanced, Interlocked.Read(ref _advanced));
        Interlocked.Exchange(ref _speedBaseTimestamp, _clock.GetTimestamp());
    }

    // 时钟刻度 → 秒：1 秒 = TimeSpan.TicksPerSecond；步长换算保留足够精度供 ElapsedSeconds 使用。
    private double SecondsAt(long steps) => (double)steps * _ticksPerStep / TimeSpan.TicksPerSecond;

    /// <summary>
    /// 自驱动推进循环（每 2ms 醒来一次），只留给需要逐个事件同步落库的记录用例。
    /// 服务模式不做同步事件落库；实例由调度器按 <see cref="StepDue"/> / <see cref="ComputeNextDue"/> 推进。
    /// </summary>
    public async Task RunAsync(
        CancellationToken cancellationToken, Func<SimulationEvent, double, Task>? record = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(_ticksPerStep);
        Interlocked.Exchange(ref _speedBaseTimestamp, _clock.GetTimestamp());
        await Task.Yield();
        Queue<SimulationEvent>? events = record is null ? null : new();
        if (events is not null)
        {
            engine.EventOccurred += events.Enqueue;
        }

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                int steps = ComputeSteps();
                if (steps <= 0)
                {
                    await Task.Delay(2, cancellationToken);
                    continue;
                }

                await AdvanceAsync(steps, events, record, cancellationToken);
            }
        }
        finally
        {
            if (events is not null)
            {
                engine.EventOccurred -= events.Enqueue;
            }
        }
    }

    /// <summary>调度器每轮到点调用一次：按倍速、暂停与单步请求算出这次应推进的步数（最多追帧上限）。</summary>
    public int StepDue() => ComputeSteps();

    /// <summary>
    /// 下一次需要唤醒的时刻（TimeProvider 时间戳）。暂停且没有单步请求时返回 long.MaxValue，不入队。
    /// </summary>
    public long ComputeNextDue(long now)
    {
        if (Interlocked.Read(ref _stepRequests) > 0)
        {
            // 有单步请求：立刻推进，不必等步长时间。
            return now;
        }

        if (_paused)
        {
            return long.MaxValue;
        }

        double speed = Volatile.Read(ref _speed);
        long baseAdvanced = Interlocked.Read(ref _speedBaseAdvanced);
        long baseTimestamp = Interlocked.Read(ref _speedBaseTimestamp);
        long elapsed = _clock.GetElapsedTime(baseTimestamp).Ticks;
        long advanced = Interlocked.Read(ref _advanced);
        if (ComputeSteps() > 0)
        {
            return now;
        }

        if (_ticksPerStep <= 0 || speed <= 0)
        {
            return now;
        }

        // 下一次到期 = 从此刻起，推进到 advanced + 1 步还需要的基准时长（按倍速折算）。
        // TimeProvider 时间戳的刻度来自 TimestampFrequency（Linux 上常为 1e9），与 TimeSpan 的 1e7 不同，必须换算。
        long elapsedAtNext = (long)Math.Ceiling((advanced + 1 - baseAdvanced) * _ticksPerStep / speed);
        long remainingTicks = elapsedAtNext - elapsed;
        if (remainingTicks <= 0)
        {
            return now;
        }

        long due = now + TimeSpanTicksToTimestamp(remainingTicks);
        return due > now ? due : now;
    }

    private long TimeSpanTicksToTimestamp(long timeSpanTicks) =>
        Math.Max(1, (long)Math.Ceiling(timeSpanTicks * (double)_clock.TimestampFrequency / TimeSpan.TicksPerSecond));

    private int ComputeSteps()
    {
        long requested = Interlocked.Exchange(ref _stepRequests, 0);
        if (requested > 0)
        {
            // 单步：只推进请求的步数，暂停状态下也一样。
            return (int)Math.Min(requested, int.MaxValue);
        }

        if (_paused)
        {
            return 0;
        }

        double speed = Volatile.Read(ref _speed);
        long baseAdvanced = Interlocked.Read(ref _speedBaseAdvanced);
        long baseTimestamp = Interlocked.Read(ref _speedBaseTimestamp);
        long elapsed = _clock.GetElapsedTime(baseTimestamp).Ticks;
        long target = baseAdvanced + (long)(elapsed * speed / Math.Max(1, _ticksPerStep));
        long advanced = Interlocked.Read(ref _advanced);
        return target <= advanced ? 0 : (int)Math.Min(target - advanced, MaxCatchUpSteps);
    }

    /// <summary>
    /// 调度器调用：推进一次。诊断记录回调不在这里调用（由 RunAsync 单独处理），保持同步、不阻塞调度线程。
    /// </summary>
    public void AdvanceFromScheduler(int steps) => AdvanceCore(steps);

    private void AdvanceCore(int steps)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        engine.Advance(steps);
        double microseconds = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMicroseconds;
        SimulationMetrics.RecordStep(microseconds / Math.Max(1, steps));
        Interlocked.Add(ref _advanced, steps);
    }

    /// <summary>仿真时间与挂钟应推进时长之差（毫秒）：正数表示落后于挂钟。</summary>
    public double ClockJitterMilliseconds(long now)
    {
        if (_paused || Interlocked.Read(ref _stepRequests) > 0)
        {
            return 0;
        }

        double speed = Volatile.Read(ref _speed);
        long baseAdvanced = Interlocked.Read(ref _speedBaseAdvanced);
        long advanced = Interlocked.Read(ref _advanced);
        double wall = _clock.GetElapsedTime(Interlocked.Read(ref _speedBaseTimestamp), now).TotalMilliseconds;
        double sim = SecondsAt(advanced - baseAdvanced) * 1000.0 / speed;
        return wall - sim;
    }

    private async Task AdvanceAsync(
        int steps,
        Queue<SimulationEvent>? events,
        Func<SimulationEvent, double, Task>? record,
        CancellationToken cancellationToken)
    {
        AdvanceCore(steps);
        // 停止不能截断已发生的事件；写入失败则向宿主报告推进故障，不伪造成功。
        if (events is null)
        {
            return;
        }

        while (events.TryDequeue(out SimulationEvent? occurrence))
        {
            // 一轮追帧可能跨过多个事件，必须分别取发生步，不能统一记作本轮末尾。
            await record!(occurrence, SecondsAt(occurrence.StepCount));
        }

        cancellationToken.ThrowIfCancellationRequested();
    }
}
