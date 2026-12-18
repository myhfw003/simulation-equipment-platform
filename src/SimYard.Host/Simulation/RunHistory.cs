using SimYard.Core.Engine;

namespace SimYard.Host.Simulation;

/// <summary>
/// 一帧历史：某个仿真整秒时刻，全部点位的值与质量。
/// </summary>
/// <param name="ElapsedSeconds">采样时刻（仿真起点后的秒数，取整）。</param>
/// <param name="SimTime">该时刻的仿真时钟。</param>
/// <param name="Values">点位值，按「组件Id.点位名」索引。</param>
/// <param name="Qualities">点位质量，与 <see cref="Values"/> 键一致。取值 Good / Bad / Uncertain。</param>
public sealed record HistoryFrame(
    double ElapsedSeconds,
    DateTimeOffset SimTime,
    IReadOnlyDictionary<string, double> Values,
    IReadOnlyDictionary<string, string> Qualities);

/// <summary>
/// 实例的点位历史环形缓冲：每推进 1 个仿真秒记一帧，最多保留最近 <see cref="CapacitySeconds"/> 秒。
/// </summary>
/// <remarks>
/// <para>
/// 只在内存里，随实例一起消失——实例重启后不恢复，历史也就没有意义。
/// </para>
/// <para>
/// 记录在仿真推进线程上做，读取可能来自 HTTP 线程，所以内部加锁。
/// 帧本身不可变；读取返回列表副本，调用方拿到后可以放心枚举。
/// 一帧二十来个点位大约 1 KB，30 分钟 = 1800 帧，一个实例约 2 MB。
/// </para>
/// </remarks>
public sealed class RunHistory
{
    /// <summary>默认保留的秒数（30 分钟）。</summary>
    public const int DefaultCapacitySeconds = 1800;

    private readonly object _gate = new();
    private readonly Queue<HistoryFrame> _frames = new();
    private readonly int _capacity;
    private long _lastRecordedSecond = -1;

    /// <summary>创建历史缓冲。</summary>
    /// <param name="capacitySeconds">最多保留多少帧（每秒一帧）。</param>
    public RunHistory(int capacitySeconds = DefaultCapacitySeconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacitySeconds);
        _capacity = capacitySeconds;
    }

    /// <summary>最多保留的帧数。</summary>
    public int CapacitySeconds => _capacity;

    /// <summary>
    /// 记录一帧。同一个仿真整秒只保留第一次采样——一个整秒内可能推进多步，甚至先暂停再单步。
    /// </summary>
    /// <param name="elapsedSeconds">当前已推进的仿真秒数。</param>
    /// <param name="simTime">当前仿真时钟。</param>
    /// <param name="tags">当前全部点位。</param>
    /// <returns>是否真的记下了新的一帧。</returns>
    public bool Record(double elapsedSeconds, DateTimeOffset simTime, IReadOnlyList<TagState> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);
        if (!double.IsFinite(elapsedSeconds) || elapsedSeconds < 0)
        {
            return false;
        }

        long second = (long)Math.Floor(elapsedSeconds);
        lock (_gate)
        {
            if (second <= _lastRecordedSecond)
            {
                return false;
            }

            Dictionary<string, double> values = new(StringComparer.Ordinal);
            Dictionary<string, string> qualities = new(StringComparer.Ordinal);
            foreach (TagState state in tags)
            {
                string key = state.ComponentId + "." + state.TagName;
                values[key] = state.Value;
                qualities[key] = state.Quality.ToString();
            }

            _frames.Enqueue(new HistoryFrame(second, simTime, values, qualities));
            while (_frames.Count > _capacity)
            {
                _frames.Dequeue();
            }

            Interlocked.Exchange(ref _lastRecordedSecond, second);
            return true;
        }
    }

    /// <summary>当前保留的全部帧，按仿真时刻升序。</summary>
    public IReadOnlyList<HistoryFrame> Snapshot()
    {
        lock (_gate)
        {
            return [.. _frames];
        }
    }

    /// <summary>当前保留的帧数。</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _frames.Count;
            }
        }
    }

    /// <summary>最近一帧的仿真整秒；还没有记录时为 -1。</summary>
    public long LastRecordedSecond => Interlocked.Read(ref _lastRecordedSecond);
}
