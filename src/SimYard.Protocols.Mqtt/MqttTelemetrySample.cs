using SimYard.Core;
using SimYard.Core.Engine;
using SimYard.Protocols.Abstractions;

namespace SimYard.Protocols.Mqtt;

/// <summary>一台设备的 MQTT 主题样例：把模板展开成完整主题，再给一份当前载荷。</summary>
/// <param name="ComponentId">组件 Id（设备标识）。</param>
/// <param name="GroupId">设备组（站号）。</param>
/// <param name="Writable">是否接受命令。</param>
/// <param name="TelemetryTopic">遥测主题。</param>
/// <param name="CommandTopic">命令主题。只写设备没有命令主题时为 null。</param>
/// <param name="StatusTopic">状态主题。</param>
/// <param name="Payload">遥测载荷样例（当前快照按真实格式组包）。</param>
public sealed record MqttDeviceSample(
    string ComponentId,
    int GroupId,
    bool Writable,
    string TelemetryTopic,
    string? CommandTopic,
    string StatusTopic,
    string Payload);

/// <summary>
/// MQTT 遥测样例：用真实发布的同一个载荷构造器，给当前快照组一份报文。
/// </summary>
/// <remarks>
/// 样例不是另写的演示 JSON，而是 <see cref="MqttPayloads.Telemetry"/> 对当前快照的输出——
/// 学生拿它对字段名与嵌套结构，与真设备发出来的一字不差。
/// </remarks>
public static class MqttTelemetrySample
{
    /// <summary>按组件 Id 列出该实例的 MQTT 主题与当前载荷。</summary>
    public static MqttDeviceSample? Build(
        RunContext run,
        string componentId,
        DateTimeOffset timestamp,
        SimulationEngine? engine = null)
    {
        ArgumentNullException.ThrowIfNull(run);

        MqttBinding? binding = run.MqttBindings.FirstOrDefault(item =>
            string.Equals(item.ComponentId, componentId, StringComparison.Ordinal));
        if (binding is null)
        {
            return null;
        }

        IReadOnlyList<TagState> states = (engine ?? run.Engine).Snapshot(componentId);
        string telemetry = binding.ExpandTopic(binding.TelemetryTopicTemplate, run.RunId);
        string status = binding.ExpandTopic(binding.StatusTopicTemplate, run.RunId);
        string? command = binding.Writable
            ? binding.ExpandTopic(binding.CommandTopicTemplate, run.RunId)
            : null;

        return new MqttDeviceSample(
            binding.ComponentId,
            binding.GroupId,
            binding.Writable,
            telemetry,
            command,
            status,
            MqttPayloads.Telemetry(timestamp, states));
    }
}
