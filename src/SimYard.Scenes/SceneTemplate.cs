using System.Text.Json;
using System.Text.Json.Serialization;

namespace SimYard.Scenes;

/// <summary>
/// 场景模板：一次可运行的仿真场景的数据描述。可存成 JSON，供教师配置与版本管理。
/// </summary>
public sealed class SceneTemplate
{
    /// <summary>数据结构版本，用于后续迁移。</summary>
    public int SchemaVersion { get; init; } = 1;

    /// <summary>场景名称。</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>仿真步长（秒）。</summary>
    public double StepSeconds { get; init; } = 0.1;

    /// <summary>仿真起始时刻，格式 <c>HH:mm:ss</c>。</summary>
    public string StartTime { get; init; } = "08:00:00";

    /// <summary>室外条件。</summary>
    public OutdoorTemplate Outdoor { get; init; } = new();

    /// <summary>场景内的组件。</summary>
    public List<ComponentTemplate> Components { get; init; } = [];

    /// <summary>组件之间的连线。</summary>
    public List<ConnectionTemplate> Connections { get; init; } = [];

    /// <summary>点位与 Modbus 寄存器的绑定。</summary>
    public List<BindingTemplate> Bindings { get; init; } = [];

    /// <summary>声明式故障。课次冻结快照时一并冻结，学生领取后必然遇到同样的故障。</summary>
    public List<FaultTemplate> Faults { get; init; } = [];
}

/// <summary>
/// 模板里的一条故障声明。作用在「组件 + 点位」上，时间以仿真秒计。
/// </summary>
/// <param name="Component">组件 Id。</param>
/// <param name="Tag">点位名。必须是该组件的测量点位。</param>
/// <param name="Kind">故障种类：<c>offline</c> / <c>stuck</c> / <c>drift</c> / <c>noise</c>。</param>
/// <param name="StartSeconds">生效时刻，仿真起点后的秒数。</param>
/// <param name="EndSeconds">失效时刻。缺省表示一直生效。</param>
/// <param name="Magnitude">幅度。漂移为每秒偏差，噪声为标准差。</param>
/// <param name="Seed">噪声随机种子。缺省按组件与点位派生。</param>
public sealed class FaultTemplate
{
    /// <summary>组件 Id。</summary>
    public string Component { get; set; } = string.Empty;

    /// <summary>点位名。</summary>
    public string Tag { get; set; } = string.Empty;

    /// <summary>故障种类。</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>生效时刻，仿真起点后的秒数。</summary>
    public double StartSeconds { get; set; }

    /// <summary>失效时刻。缺省表示一直生效。</summary>
    public double? EndSeconds { get; set; }

    /// <summary>幅度。漂移为每秒偏差，噪声为标准差。</summary>
    public double Magnitude { get; set; }

    /// <summary>噪声随机种子。</summary>
    public ulong Seed { get; set; }
}

/// <summary>室外条件。</summary>
public sealed class OutdoorTemplate
{
    /// <summary>模式：<c>constant</c> 或 <c>diurnal</c>。</summary>
    public string Mode { get; init; } = "constant";

    /// <summary>室外温度（℃）。</summary>
    public double Temperature { get; init; } = 20;

    /// <summary>室外光照（lux）。</summary>
    public double Light { get; init; } = 60000;

    /// <summary>室外相对湿度（%）。</summary>
    public double Humidity { get; init; } = 60;

    /// <summary>室外 CO₂ 浓度（ppm）。</summary>
    public double Co2 { get; init; } = 420;

    /// <summary>日均温度（℃，日变化模式）。</summary>
    public double MeanTemperature { get; init; } = 18;

    /// <summary>日温度波动幅度（℃，日变化模式）。</summary>
    public double TemperatureAmplitude { get; init; } = 8;

    /// <summary>正午峰值光照（lux，日变化模式）。</summary>
    public double PeakLight { get; init; } = 80000;
}

/// <summary>场景中的一个组件。</summary>
public sealed class ComponentTemplate
{
    /// <summary>组件 Id，场景内唯一。</summary>
    public string Id { get; init; } = string.Empty;

    /// <summary>组件类型名，对应场景构建器里注册的类型。</summary>
    public string Type { get; init; } = string.Empty;

    /// <summary>组件参数。</summary>
    public Dictionary<string, double> Parameters { get; init; } = [];
}

/// <summary>组件之间的一条连线，格式 <c>组件Id.端口名</c>。</summary>
public sealed class ConnectionTemplate
{
    /// <summary>源，格式 <c>组件Id.端口名</c>。</summary>
    public string From { get; init; } = string.Empty;

    /// <summary>目标，格式 <c>组件Id.端口名</c>。</summary>
    public string To { get; init; } = string.Empty;
}

/// <summary>点位与 Modbus 寄存器的绑定。</summary>
public sealed class BindingTemplate
{
    /// <summary>组件 Id。</summary>
    public string Component { get; init; } = string.Empty;

    /// <summary>点位名。</summary>
    public string Tag { get; init; } = string.Empty;

    /// <summary>寄存器区：<c>coil</c> / <c>discrete</c> / <c>input</c> / <c>holding</c>。</summary>
    public string Area { get; init; } = "holding";

    /// <summary>起始地址，协议里的 0 基地址。</summary>
    public int Address { get; init; }

    /// <summary>字节序：<c>ABCD</c> / <c>BADC</c> / <c>CDAB</c> / <c>DCBA</c>。</summary>
    public string Order { get; init; } = "ABCD";

    /// <summary>地址基准：1 表示 40001 记法，0 表示 0 基记法。</summary>
    public int Base { get; init; } = 1;
}

/// <summary>场景模板的序列化设置。</summary>
public static class SceneTemplateSerializer
{
    /// <summary>与文档示例一致的 camelCase 设置。</summary>
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };
}
