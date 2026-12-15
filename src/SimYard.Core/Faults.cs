namespace SimYard.Core;

/// <summary>
/// 故障种类。设备级故障，与协议无关：无论走 Modbus 还是 MQTT，表现都是一样的。
/// </summary>
/// <remarks>
/// 故障由内核统一施加，设备类型本身不实现故障逻辑。这样新增设备类型不需要重写一遍
/// 停测、卡滞、漂移、噪声，也不会出现同一故障在不同设备上表现不一致的情况。
/// </remarks>
public enum FaultKind
{
    /// <summary>断线：测量停止更新，保留最后一次有效值与采样时刻，质量置为坏。</summary>
    Offline,

    /// <summary>卡滞：测量停止更新，保留最后一次有效值，质量仍为正常。通信正常但数据陈旧。</summary>
    Stuck,

    /// <summary>漂移：测量叠加随时间线性增长的偏差。幅度按每秒计。</summary>
    Drift,

    /// <summary>噪声：测量叠加额外噪声。幅度按标准差计。</summary>
    Noise,
}

/// <summary>
/// 一条故障规则。作用在「组件 + 点位」上，在指定的时间窗内生效。
/// </summary>
/// <param name="ComponentId">组件 Id。</param>
/// <param name="TagName">点位名。</param>
/// <param name="Kind">故障种类。</param>
/// <param name="StartSeconds">生效时刻，仿真起点后的秒数。</param>
/// <param name="EndSeconds">失效时刻。取 <see cref="double.MaxValue"/> 表示一直生效。</param>
/// <param name="Magnitude">幅度。漂移为每秒偏差，噪声为标准差，其余种类忽略。</param>
/// <param name="Seed">噪声的随机种子。取 0 时由组件与点位名派生，保证可重放。</param>
/// <remarks>
/// 时间用仿真时间，不用墙钟：同一份场景重跑，故障出现与消失的时刻必须一致。
/// 运行时注入的规则把 <paramref name="StartSeconds"/> 定为注入时的仿真时刻，
/// 并由调用方记入证据，复现时按同样的时刻重新注入。
/// </remarks>
public sealed record FaultRule(
    string ComponentId,
    string TagName,
    FaultKind Kind,
    double StartSeconds = 0,
    double EndSeconds = double.MaxValue,
    double Magnitude = 0,
    ulong Seed = 0);
