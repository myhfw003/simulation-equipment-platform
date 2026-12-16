using System.Globalization;
using System.Text;
using SimYard.Core;
using SimYard.Protocols.Abstractions;

namespace SimYard.Host.Simulation;

/// <summary>一次运行的接线清单。仅投影已构建的点位与协议映射，不包含连接凭据或实时值。</summary>
public sealed record WiringSheet(
    int SchemaVersion, string RunId, int? LessonId, string? SnapshotHash, IReadOnlyList<WiringPoint> Rows)
{
    public static WiringSheet From(RunContext context, int? lessonId = null, string? snapshotHash = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        // 有分区时，绑定挂在各自的站号下；没有分区就是单一站号的全部绑定。
        List<(int UnitId, RegisterBinding Binding)> mappings = [];
        if (context.ModbusPartitions.Count > 0)
        {
            foreach (ModbusPartition partition in context.ModbusPartitions)
            {
                mappings.AddRange(partition.Bindings.Select(binding => (partition.UnitId, binding)));
            }
        }
        else
        {
            mappings.AddRange(context.RegisterBindings.Select(binding => (context.ConnectionInfo.UnitId, binding)));
        }

        ILookup<(string ComponentId, string TagName), (int UnitId, RegisterBinding Binding)> registers = mappings
            .OrderBy(mapping => mapping.Binding.Area)
            .ThenBy(mapping => mapping.Binding.StartAddress)
            .ToLookup(mapping => (mapping.Binding.ComponentId, mapping.Binding.TagName));
        ILookup<string, MqttBinding> devices = context.MqttBindings
            .OrderBy(binding => binding.DeviceId, StringComparer.Ordinal)
            .ThenBy(binding => binding.TelemetryTopicTemplate, StringComparer.Ordinal)
            .ThenBy(binding => binding.CommandTopicTemplate, StringComparer.Ordinal)
            .ToLookup(binding => binding.ComponentId, StringComparer.Ordinal);

        List<WiringPoint> rows = [];
        foreach ((string pointId, Tag tag) in context.Tags.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            // 使用引擎已登记的组件和点位标识，绝不从协议地址或列表下标生成 ID。
            string componentId = pointId[..^(tag.Name.Length + 1)];
            bool acceptsCommand = tag.Access != TagAccess.Read;
            ModbusMapping[] modbus = registers[(componentId, tag.Name)]
                .Select(mapping => new ModbusMapping(
                    mapping.UnitId,
                    mapping.Binding.Area.ToString(),
                    mapping.Binding.DisplayAddress,
                    mapping.Binding.AddressBase,
                    mapping.Binding.StartAddress,
                    RegisterBinding.WordCount(tag.DataType),
                    mapping.Binding.ByteOrder.ToString(),
                    tag.Scale,
                    tag.Offset,
                    acceptsCommand && mapping.Binding.Area is RegisterArea.Coil or RegisterArea.HoldingRegister))
                .ToArray();
            MqttMapping[] mqtt = devices[componentId]
                .Select(binding => new MqttMapping(
                    binding.DeviceId,
                    binding.ExpandTopic(binding.TelemetryTopicTemplate, context.RunId),
                    acceptsCommand ? binding.ExpandTopic(binding.CommandTopicTemplate, context.RunId) : null,
                    tag.Name))
                .ToArray();

            rows.Add(new WiringPoint(componentId, pointId, tag.Name, tag.DisplayName, tag.Unit,
                tag.DataType.ToString(), tag.Access.ToString(), modbus, mqtt));
        }

        return new WiringSheet(1, context.RunId, lessonId, snapshotHash, rows);
    }

    /// <summary>UTF-8 BOM。按 pointId 合并续行；两个协议的别名各自列出，不生成笛卡尔积。</summary>
    public byte[] ToCsv()
    {
        using MemoryStream stream = new();
        using (StreamWriter writer = new(stream, new UTF8Encoding(true), leaveOpen: true) { NewLine = "\r\n" })
        {
            writer.WriteLine("schemaVersion,runId,lessonId,snapshotHash,deviceId,pointId,tagName,displayName,unit,"
                + "dataType,access,unitId,area,displayAddress,addressBase,offset,wordCount,byteOrder,scale,"
                + "valueOffset,writable,mqttDeviceId,telemetryTopic,commandTopic,field");
            foreach (WiringPoint row in Rows)
            {
                int count = Math.Max(1, Math.Max(row.Modbus.Count, row.Mqtt.Count));
                for (int i = 0; i < count; i++)
                {
                    ModbusMapping? register = row.Modbus.ElementAtOrDefault(i);
                    MqttMapping? device = row.Mqtt.ElementAtOrDefault(i);
                    object?[] cells =
                    [
                        SchemaVersion, RunId, LessonId, SnapshotHash, row.DeviceId, row.PointId, row.TagName,
                        row.DisplayName, row.Unit, row.DataType, row.Access, register?.UnitId, register?.Area,
                        register?.DisplayAddress, register?.AddressBase, register?.Offset, register?.WordCount,
                        register?.ByteOrder, register?.Scale, register?.ValueOffset, register?.Writable,
                        device?.DeviceId, device?.TelemetryTopic, device?.CommandTopic, device?.Field,
                    ];
                    writer.WriteLine(string.Join(',', cells.Select(Cell)));
                }
            }
        }

        return stream.ToArray();
    }

    private static string Cell(object? value)
    {
        if (value is bool flag)
        {
            return flag ? "true" : "false";
        }

        if (value is not string text)
        {
            return Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        }

        // 引号仅防串列。对可能被表格软件解释为公式的文本另加文本前缀；数值不走此分支。
        ReadOnlySpan<char> trimmed = text.AsSpan().TrimStart();
        if ((!trimmed.IsEmpty && "=+-@＝＋－＠".Contains(trimmed[0]))
            || (text.Length > 0 && char.IsControl(text[0])))
        {
            text = "'" + text;
        }

        return "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }
}

/// <summary>逻辑设备 ID 和点位 ID 在通信地址变化后仍保持不变；未映射的协议返回空数组。</summary>
public sealed record WiringPoint(
    string DeviceId, string PointId, string TagName, string DisplayName, string Unit, string DataType,
    string Access, IReadOnlyList<ModbusMapping> Modbus, IReadOnlyList<MqttMapping> Mqtt);

/// <summary>Offset 是协议起始地址，ValueOffset 是换算偏置；工程值 = 原始值 × Scale + ValueOffset。</summary>
public sealed record ModbusMapping(
    int UnitId, string Area, int DisplayAddress, int AddressBase, int Offset, int WordCount,
    string ByteOrder, double Scale, double ValueOffset, bool Writable);

/// <summary>Field 是 tags 对象内的键，遥测已使用工程值。只读点无命令主题。</summary>
public sealed record MqttMapping(string DeviceId, string TelemetryTopic, string? CommandTopic, string Field);
