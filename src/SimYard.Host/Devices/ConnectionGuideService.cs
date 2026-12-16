using System.Globalization;
using System.Text;
using SimYard.Core;
using SimYard.Host.Contracts;
using SimYard.Host.Simulation;
using SimYard.Protocols.Abstractions;

namespace SimYard.Host.Devices;

/// <summary>
/// 连接指南：把「怎么连上我的设备」一次说清楚。
/// </summary>
/// <remarks>
/// <para>
/// 学生最需要的就是三样东西：连哪台服务器、用几号站、哪个地址是什么量。
/// 指南把这三样连同可复制的客户端代码一起给出，照抄就能跑通。
/// </para>
/// <para>
/// 指南里的地址与平台实际地址来自同一套装配逻辑（地址分配器是唯一真源），
/// 讲义上印的和这里看到的必然一致。
/// </para>
/// </remarks>
public sealed class ConnectionGuideService
{
    /// <summary>
    /// 生成连接指南。
    /// </summary>
    /// <param name="run">运行实例。</param>
    /// <param name="modbusHost">对外公布的 Modbus 地址。</param>
    /// <param name="mqttHost">对外公布的 MQTT 地址。</param>
    public ConnectionGuide Build(RunInstance run, string modbusHost, string mqttHost)
    {
        ArgumentNullException.ThrowIfNull(run);

        RunConnectionInfo info = run.Context.ConnectionInfo;
        List<GuideDeviceGroup> groups = [];

        foreach (RunDeviceGroup group in run.DeviceGroups)
        {
            ModbusPartition? partition = run.Context.ModbusPartitions
                .FirstOrDefault(item => item.UnitId == group.UnitId);

            List<GuidePoint> points = [];
            foreach (RegisterBinding binding in partition?.Bindings ?? [])
            {
                Tag? tag = run.Context.FindTag(binding.ComponentId, binding.TagName);
                if (tag is null)
                {
                    continue;
                }

                points.Add(new GuidePoint(
                    binding.ComponentId,
                    tag.Name,
                    tag.DisplayName,
                    tag.Unit,
                    tag.DataType.ToString(),
                    tag.Access.ToString(),
                    binding.Area.ToString(),
                    binding.DisplayAddress,
                    binding.StartAddress,
                    RegisterBinding.WordCount(tag.DataType),
                    tag.Scale,
                    tag.Offset,
                    group.Writable && tag.Access != TagAccess.Read,
                    group.UnitId));
            }

            List<GuideDevice> devices = group.Devices
                .Select(device => new GuideDevice(
                    device.SerialNumber, device.DisplayName, device.Type, device.Manufacturer, device.Model))
                .ToList();

            groups.Add(new GuideDeviceGroup(group.UnitId, group.Writable, devices, points));
        }

        GuidePoint? sample = groups
            .SelectMany(group => group.Points)
            .FirstOrDefault(point => point.Writable)
            ?? groups.SelectMany(group => group.Points).FirstOrDefault();

        return new ConnectionGuide(
            run.Id,
            "modbus-tcp",
            modbusHost,
            info.Port,
            groups,
            mqttHost,
            info.MqttPort,
            info.MqttUserName,
            info.MqttTopicPrefix,
            BuildCSharp(modbusHost, info.Port, sample),
            BuildPython(modbusHost, info.Port, sample));
    }

    /// <summary>C# 客户端示例。填的是真实的地址与站号，照抄就能跑。</summary>
    private static string BuildCSharp(string host, int port, GuidePoint? sample)
    {
        var builder = new StringBuilder();
        builder.AppendLine("using Modbus.Device;");
        builder.AppendLine("using System.Net.Sockets;");
        builder.AppendLine();
        builder.AppendLine($"// 仿真温室服务器：{host}:{port}");
        builder.AppendLine("using var socket = new TcpClient();");
        builder.AppendLine($"await socket.ConnectAsync(\"{host}\", {port});");
        builder.AppendLine("using ModbusIpMaster master = ModbusIpMaster.CreateIp(socket);");
        builder.AppendLine();

        if (sample is null)
        {
            builder.AppendLine("// 这个实例里没有可映射的点位。");
            return builder.ToString();
        }

        builder.AppendLine($"// 读{sample.DisplayName}：站号 {sample.UnitId}，寄存器 {sample.DisplayAddress}");
        builder.AppendLine(
            $"ushort[] raw = master.ReadHoldingRegisters({sample.UnitId}, {sample.StartAddress}, {sample.WordCount});");
        builder.AppendLine($"double value = raw[0] / {Format(sample.Scale)};");
        builder.AppendLine($"Console.WriteLine($\"{sample.DisplayName}：{{value:F1}} {sample.Unit}\");");
        return builder.ToString();
    }

    /// <summary>Python 客户端示例（pymodbus）。</summary>
    private static string BuildPython(string host, int port, GuidePoint? sample)
    {
        var builder = new StringBuilder();
        builder.AppendLine("from pymodbus.client import ModbusTcpClient");
        builder.AppendLine();
        builder.AppendLine($"client = ModbusTcpClient(\"{host}\", port={port})");
        builder.AppendLine("client.connect()");
        builder.AppendLine();

        if (sample is null)
        {
            builder.AppendLine("# 这个实例里没有可映射的点位。");
            return builder.ToString();
        }

        builder.AppendLine($"# 读{sample.DisplayName}：站号 {sample.UnitId}，寄存器 {sample.DisplayAddress}");
        builder.AppendLine("# pymodbus 3.10 起站号参数叫 device_id；3.9 及更早的版本写 slave= 即可。");
        builder.AppendLine(
            $"rr = client.read_holding_registers({sample.StartAddress}, count={sample.WordCount}, device_id={sample.UnitId})");
        builder.AppendLine($"value = rr.registers[0] / {Format(sample.Scale)}");
        builder.AppendLine($"print(f\"{sample.DisplayName}：{{value:.1f}} {sample.Unit}\")");
        return builder.ToString();
    }

    /// <summary>倍率写成 C# 与 Python 都能直接抄的形式。</summary>
    private static string Format(double scale) =>
        scale.ToString("0.#########", CultureInfo.InvariantCulture);
}
