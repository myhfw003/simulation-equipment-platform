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
    private readonly long _ticksPerStep = TimeSpan.FromSeconds(engine.StepSeconds).Ticks;
    private long _advanced;
    private long _speedBaseAdvanced;
    private long _speedBaseTimestamp;
    private double _speed = 1.0;
    private int _stepRequests;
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

    private void Rebase()
    {
        Interlocked.Exchange(ref _speedBaseAdvanced, Interlocked.Read(ref _advanced));
        Interlocked.Exchange(ref _speedBaseTimestamp, _clock.GetTimestamp());
    }

    private double SecondsAt(long steps) => TimeSpan.FromTicks(checked(steps * _ticksPerStep)).TotalSeconds;

    /// <summary>只有诊断实验订阅事实；由唯一推进任务在每批已提交步之后顺序落库。</summary>
    public async Task RunAsync(
        CancellationToken cancellationToken, Func<SimulationEvent, double, Task>? record = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(_ticksPerStep);
        // 先固定激活时刻，再让出启动线程；极小步长可能一直需要追帧。
        // 顺序不能反：基准定在让出之后，就成了「续体恰好被调度的那一刻」。
        // 激活与计时之间隔着的任何时间都会被整段吞掉，仿真停在起点永远不动。
        Interlocked.Exchange(ref _speedBaseTimestamp, _clock.GetTimestamp());
        await Task.Yield();
        Queue<SimulationEvent>? events = record is null ? null : new();
        if (events is not null)
        {
            // 脚本描述的是计划，观察是学生判断；只有引擎提交的状态转换才是真值。
            // 例如热源开启不代表温度已经越阈。回调只入队，不在仿真步内等待数据库。
            engine.EventOccurred += events.Enqueue;
        }

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                int requested = Interlocked.Exchange(ref _stepRequests, 0);
                if (requested > 0)
                {
                    // 单步：只推进请求的步数，暂停状态下也一样。
                    await AdvanceAsync(requested, events, record, cancellationToken);
                    continue;
                }

                if (_paused)
                {
                    await Task.Delay(2, cancellationToken);
                    continue;
                }

                long baseAdvanced = Interlocked.Read(ref _speedBaseAdvanced);
                long baseTimestamp = Interlocked.Read(ref _speedBaseTimestamp);
                long elapsed = _clock.GetElapsedTime(baseTimestamp).Ticks;
                long target = baseAdvanced + (long)(elapsed * _speed / _ticksPerStep);
                long advanced = Interlocked.Read(ref _advanced);
                if (target <= advanced)
                {
                    await Task.Delay(2, cancellationToken);
                    continue;
                }

                int steps = (int)Math.Min(target - advanced, MaxCatchUpSteps);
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

    private async Task AdvanceAsync(
        int steps,
        Queue<SimulationEvent>? events,
        Func<SimulationEvent, double, Task>? record,
        CancellationToken cancellationToken)
    {
        engine.Advance(steps);
        Interlocked.Add(ref _advanced, steps);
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
