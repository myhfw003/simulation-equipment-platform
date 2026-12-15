using SimYard.Core.Engine;

namespace SimYard.Host.Simulation;

/// <summary>以单调时钟为准推进仿真，定时器只负责等待；每轮限制追帧步数。</summary>
internal sealed class SimulationRunner(SimulationEngine engine, TimeProvider? clock = null)
{
    private const int MaxCatchUpSteps = 100;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly long _ticksPerStep = TimeSpan.FromSeconds(engine.StepSeconds).Ticks;
    private long _completedSteps;

    public double ElapsedSeconds => SecondsAt(Interlocked.Read(ref _completedSteps));

    private double SecondsAt(long steps) => TimeSpan.FromTicks(checked(steps * _ticksPerStep)).TotalSeconds;

    /// <summary>只有诊断实验订阅事实；由唯一推进任务在每批已提交步之后顺序落库。</summary>
    public async Task RunAsync(
        CancellationToken cancellationToken, Func<SimulationEvent, double, Task>? record = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(_ticksPerStep);
        long start = _clock.GetTimestamp();
        // 先固定激活时刻，再让出启动线程；极小步长可能一直需要追帧。
        await Task.Yield();
        long advanced = 0;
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
                long target = _clock.GetElapsedTime(start).Ticks / _ticksPerStep;
                if (target <= advanced)
                {
                    await Task.Delay(2, cancellationToken);
                    continue;
                }

                int steps = (int)Math.Min(target - advanced, MaxCatchUpSteps);
                engine.Advance(steps);
                advanced += steps;
                Interlocked.Exchange(ref _completedSteps, advanced);
                // 停止不能截断已发生的事件；写入失败则向宿主报告推进故障，不伪造成功。
                if (events is not null)
                {
                    while (events.TryDequeue(out SimulationEvent? occurrence))
                    {
                        // 一轮追帧可能跨过多个事件，必须分别取发生步，不能统一记作本轮末尾。
                        await record!(occurrence, SecondsAt(occurrence.StepCount));
                    }
                }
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
}
