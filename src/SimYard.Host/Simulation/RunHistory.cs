using System.Diagnostics;
using SimYard.Core;
using SimYard.Core.Engine;

namespace SimYard.Host.Simulation;

/// <summary>
/// 一帧历史：某个仿真整秒时刻，全部点位的值与质量。
/// </summary>
/// <param name="ElapsedSeconds">采样时刻（仿真起点后的秒数，取整）。</param>
/// <param name="SimTime">该时刻的仿真时钟。</param>
/// <param name="Values">点位值，下标与所属 <see cref="RunHistory.Keys"/> 一一对应。</param>
/// <param name="Qualities">点位质量（<see cref="TagQuality"/> 的数值），下标与 <see cref="Values"/> 一致。</param>
/// <remarks>数组只为紧凑存储；读取方不要修改。</remarks>
public sealed record HistoryFrame(
    double ElapsedSeconds,
    DateTimeOffset SimTime,
    double[] Values,
    byte[] Qualities);

/// <summary>
/// 实例的点位历史环形缓冲：每推进 1 个仿真秒记一帧，最多保留最近 <see cref="CapacitySeconds"/> 秒。
/// </summary>
/// <remarks>
/// <para>
/// 只在内存里，随实例一起消失——实例重启后不恢复，历史也就没有意义。
/// </para>
/// <para>
/// 点位键在创建时算好，帧里只存值数组与质量数组，不再每帧建两个字典；
/// 按 20 个点位估算，每帧约 0.2–0.3 KB（原字典版约 1 KB）。
/// </para>
/// <para>
/// 记录在仿真推进线程上做，读取可能来自 HTTP 线程，所以内部加锁。
/// 帧本身不可变；读取返回列表副本，调用方拿到后可以放心枚举。
/// </para>
/// </remarks>
public sealed class RunHistory
{
    /// <summary>默认保留的秒数（30 分钟）。</summary>
    public const int DefaultCapacitySeconds = 1800;

    /// <summary>批量创建的实例默认保留的秒数（5 分钟）。</summary>
    public const int BulkCapacitySeconds = 300;

    /// <summary>内存预算紧张时可缩短到的最少秒数。</summary>
    public const int MinCapacitySeconds = 60;

    // 估算口径：每帧对象与两个数组头约 96 字节，每个点位 8 字节值 + 1 字节质量。
    private const int FrameHeaderBytes = 96;
    private const int BytesPerValue = sizeof(double) + sizeof(byte);
    private const int KeyBytes = 64;

    private readonly object _gate = new();
    private readonly Queue<HistoryFrame> _frames = new();
    private readonly string[] _keys;
    private readonly Dictionary<string, int> _index;
    private int _capacity;
    private long _lastRecordedSecond = -1;
    private long _lastAccess = Stopwatch.GetTimestamp();

    /// <summary>创建历史缓冲。</summary>
    /// <param name="keys">点位键（「组件Id.点位名」），顺序固定，帧内数组按此下标取值。</param>
    /// <param name="capacitySeconds">最多保留多少帧（每秒一帧）。</param>
    public RunHistory(IReadOnlyList<string> keys, int capacitySeconds = DefaultCapacitySeconds)
    {
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacitySeconds);
        _keys = [.. keys.Distinct(StringComparer.Ordinal)];
        _index = new Dictionary<string, int>(_keys.Length, StringComparer.Ordinal);
        for (int i = 0; i < _keys.Length; i++)
        {
            _index[_keys[i]] = i;
        }

        _capacity = capacitySeconds;
    }

    /// <summary>点位键，帧内数组按此顺序排列。</summary>
    public IReadOnlyList<string> Keys => _keys;

    /// <summary>最多保留的帧数（可随全局内存预算调小）。</summary>
    public int CapacitySeconds => Volatile.Read(ref _capacity);

    /// <summary>最近一次访问（记录或读取）的单调时间戳，供内存预算按最久未访问优先缩短。</summary>
    public long LastAccessTimestamp => Interlocked.Read(ref _lastAccess);

    /// <summary>每多保留一秒历史大约占用的字节数。</summary>
    public int BytesPerSecond => FrameHeaderBytes + _keys.Length * BytesPerValue;

    /// <summary>当前历史占用的估算字节数。</summary>
    public long EstimatedBytes
    {
        get
        {
            lock (_gate)
            {
                return _keys.Length * KeyBytes + (long)_frames.Count * BytesPerSecond;
            }
        }
    }

    /// <summary>标记一次读取访问（用于最久未访问排序）。</summary>
    public void Touch() => Interlocked.Exchange(ref _lastAccess, Stopwatch.GetTimestamp());

    /// <summary>调整保留秒数；调小时立即丢掉超出窗口的旧帧。</summary>
    public void Resize(int capacitySeconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacitySeconds);
        lock (_gate)
        {
            _capacity = capacitySeconds;
            while (_frames.Count > _capacity)
            {
                _frames.Dequeue();
            }
        }
    }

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

            double[] values = new double[_keys.Length];
            byte[] qualities = new byte[_keys.Length];
            foreach (TagState state in tags)
            {
                if (_index.TryGetValue(state.ComponentId + "." + state.TagName, out int slot))
                {
                    values[slot] = state.Value;
                    qualities[slot] = (byte)state.Quality;
                }
            }

            _frames.Enqueue(new HistoryFrame(second, simTime, values, qualities));
            while (_frames.Count > _capacity)
            {
                _frames.Dequeue();
            }

            Interlocked.Exchange(ref _lastRecordedSecond, second);
            Interlocked.Exchange(ref _lastAccess, Stopwatch.GetTimestamp());
            return true;
        }
    }

    /// <summary>当前保留的全部帧，按仿真时刻升序。</summary>
    public IReadOnlyList<HistoryFrame> Snapshot()
    {
        Touch();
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
