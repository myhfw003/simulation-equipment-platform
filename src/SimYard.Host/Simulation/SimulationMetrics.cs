namespace SimYard.Host.Simulation;

/// <summary>容量实验用的进程内指标（docs/20 §6）：每步耗时、调度唤醒次数、tick 抖动。只读，不影响仿真行为。</summary>
public static class SimulationMetrics
{
    private static readonly long[] StepBucketUpperMicros = [25, 50, 100, 250, 500, 1000, 2500, 5000, 10000, 25000, long.MaxValue];
    private static readonly long[] WakeBucketUpperMicros = [250, 1000, 5000, 25000, 100000, 500000, long.MaxValue];
    private static readonly long[] JitterBucketUpperMs = [5, 20, 100, 500, 2000, long.MaxValue];

    private static long _steps;
    private static long _stepMicros;
    private static readonly long[] StepBuckets = new long[StepBucketUpperMicros.Length];
    private static long _wakes;
    private static readonly long[] WakeBuckets = new long[WakeBucketUpperMicros.Length];
    private static long _jitterSamples;
    private static long _jitterAbsMicros;
    private static readonly long[] JitterBuckets = new long[JitterBucketUpperMs.Length];

    /// <summary>记录一次引擎推进耗时（微秒）。</summary>
    public static void RecordStep(double microseconds)
    {
        Interlocked.Increment(ref _steps);
        Interlocked.Add(ref _stepMicros, (long)microseconds);
        int index = BucketIndex(StepBucketUpperMicros, (long)microseconds);
        Interlocked.Increment(ref StepBuckets[index]);
    }

    /// <summary>记录一次调度循环（定时器唤醒）处理耗时（微秒）。</summary>
    public static void RecordWake(double microseconds)
    {
        Interlocked.Increment(ref _wakes);
        int index = BucketIndex(WakeBucketUpperMicros, (long)microseconds);
        Interlocked.Increment(ref WakeBuckets[index]);
    }

    /// <summary>记录一次推进的 tick 抖动：仿真时间推进量与挂钟时长的偏差（毫秒，带符号取绝对值）。</summary>
    public static void RecordJitter(double deviationMilliseconds)
    {
        Interlocked.Increment(ref _jitterSamples);
        Interlocked.Add(ref _jitterAbsMicros, (long)(Math.Abs(deviationMilliseconds) * 1000.0));
        int index = BucketIndex(JitterBucketUpperMs, (long)Math.Abs(deviationMilliseconds));
        Interlocked.Increment(ref JitterBuckets[index]);
    }

    /// <summary>读取当前累计指标并清零计数器（可重复调用，返回自上次读取以来的增量）。</summary>
    public static SimulationMetricsSnapshot Take()
    {
        long steps = Interlocked.Exchange(ref _steps, 0);
        long stepMicros = Interlocked.Exchange(ref _stepMicros, 0);
        long[] stepCounts = SnapshotAndReset(StepBuckets);
        long wakes = Interlocked.Exchange(ref _wakes, 0);
        long[] wakeCounts = SnapshotAndReset(WakeBuckets);
        long jitterSamples = Interlocked.Exchange(ref _jitterSamples, 0);
        double jitterSumMs = Interlocked.Exchange(ref _jitterAbsMicros, 0) / 1000.0;
        long[] jitterCounts = SnapshotAndReset(JitterBuckets);
        return new SimulationMetricsSnapshot(
            steps,
            steps == 0 ? 0 : stepMicros / (double)steps,
            stepCounts,
            wakes,
            wakeCounts,
            jitterSamples,
            jitterSamples == 0 ? 0 : jitterSumMs / jitterSamples,
            jitterCounts);
    }

    private static int BucketIndex(long[] upper, long value)
    {
        for (int i = 0; i < upper.Length; i++)
        {
            if (value <= upper[i])
            {
                return i;
            }
        }

        return upper.Length - 1;
    }

    private static long[] SnapshotAndReset(long[] buckets)
    {
        long[] result = new long[buckets.Length];
        for (int i = 0; i < buckets.Length; i++)
        {
            result[i] = Interlocked.Exchange(ref buckets[i], 0);
        }

        return result;
    }

}

/// <summary>指标快照：<c>≤</c> 桶按上界排列，最后一项为兜底桶。</summary>
public sealed record SimulationMetricsSnapshot(
    long Steps,
    double MeanStepMicroseconds,
    IReadOnlyList<long> StepHistogram,
    long Wakes,
    IReadOnlyList<long> WakeHistogram,
    long JitterSamples,
    double MeanJitterMilliseconds,
    IReadOnlyList<long> JitterHistogram);

/// <summary>管理员实时指标接口的数据形状（窗口内的增量快照）。</summary>
public sealed record SimulationMetricsDto(
    DateTimeOffset Since,
    double Seconds,
    int ActiveInstances,
    long ModbusListeningPorts,
    long HistoryMegabytes,
    long Steps,
    double MeanStepMicroseconds,
    IReadOnlyList<long> StepHistogram,
    long Wakes,
    IReadOnlyList<long> WakeHistogram,
    long JitterSamples,
    double MeanJitterMilliseconds,
    IReadOnlyList<long> JitterHistogram);
