using System.Diagnostics;
using SimYard.Core.Engine;

namespace SimYard.Host.Simulation;

/// <summary>
/// 按真实时间推进仿真时钟。
/// </summary>
/// <remarks>
/// 以挂钟为准而不是靠定时器累加：定时器的漂移会累积，而挂钟比对可以定期补齐。
/// 单次循环的追帧步数有上限，避免机器卡顿后出现「越追越慢」的雪崩。
/// </remarks>
internal sealed class SimulationRunner(SimulationEngine engine)
{
    private const int MaxCatchUpSteps = 100;

    /// <summary>持续推进，直到取消。</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        // 与引擎累加的时间单位一致，不把每秒步数取整（例如步长 0.3 秒、3 秒）。
        long ticksPerStep = TimeSpan.FromSeconds(engine.StepSeconds).Ticks;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ticksPerStep);
        var watch = Stopwatch.StartNew();
        long advanced = 0;

        while (!cancellationToken.IsCancellationRequested)
        {
            long target = watch.Elapsed.Ticks / ticksPerStep;

            if (target > advanced)
            {
                var steps = (int)Math.Min(target - advanced, MaxCatchUpSteps);
                engine.Advance(steps);
                advanced += steps;
            }
            else
            {
                await Task.Delay(2, cancellationToken);
            }
        }
    }
}
