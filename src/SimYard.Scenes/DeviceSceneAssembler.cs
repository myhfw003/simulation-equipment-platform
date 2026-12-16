using SimYard.Core;
using SimYard.Protocols.Abstractions;

namespace SimYard.Scenes;

/// <summary>参与场景装配的一台设备。</summary>
public sealed record DeviceAssemblyItem
{
    /// <summary>场景内的组件 Id。全场景唯一。</summary>
    public required string ComponentId { get; init; }

    /// <summary>设备类型名。</summary>
    public required string Type { get; init; }

    /// <summary>排序键。决定同一组内的地址先后，必须用设备自身的身份。</summary>
    public required string SortKey { get; init; }

    /// <summary>组件参数。已含类型默认值与该设备的个体校准、噪声种子。</summary>
    public required IReadOnlyDictionary<string, double> Parameters { get; init; }

    /// <summary>该设备的点位。</summary>
    public required IReadOnlyList<DeviceTagDescriptor> Tags { get; init; }
}

/// <summary>装配出来的一个设备组。</summary>
public sealed record AssembledDeviceGroup
{
    /// <summary>站号。</summary>
    public required int UnitId { get; init; }

    /// <summary>是否可写。共享设备组为 false。</summary>
    public required bool Writable { get; init; }

    /// <summary>组内设备对应的组件 Id。</summary>
    public required IReadOnlyList<string> ComponentIds { get; init; }

    /// <summary>组内的寄存器绑定。地址空间独立于其它组。</summary>
    public required IReadOnlyList<RegisterBinding> Bindings { get; init; }
}

/// <summary>装配的结果。</summary>
public sealed record AssembledScene(SceneTemplate Template, IReadOnlyList<AssembledDeviceGroup> Groups);

/// <summary>设备组装配的输入。</summary>
/// <param name="UnitId">站号。</param>
/// <param name="Writable">是否可写。</param>
/// <param name="Devices">组内的设备。</param>
public sealed record DeviceGroupInput(int UnitId, bool Writable, IReadOnlyList<DeviceAssemblyItem> Devices);

/// <summary>场景的骨架：一个过程对象加若干执行器。</summary>
public sealed class DeviceSceneSpec
{
    /// <summary>场景名称。</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>仿真步长（秒）。</summary>
    public double StepSeconds { get; init; } = 0.1;

    /// <summary>仿真起始时刻。</summary>
    public string StartTime { get; init; } = "08:00:00";

    /// <summary>室外条件。</summary>
    public OutdoorTemplate Outdoor { get; init; } = new();

    /// <summary>过程组件的类型。</summary>
    public string ProcessType { get; init; } = "GreenhouseProcess";

    /// <summary>过程组件的参数。</summary>
    public IReadOnlyDictionary<string, double> ProcessParameters { get; init; } =
        new Dictionary<string, double>();

    /// <summary>执行器。它们接到过程上，是场景的一部分，不参与设备分配。</summary>
    public IReadOnlyList<DeviceSceneActuator> Actuators { get; init; } = [];
}

/// <summary>场景里的一个执行器。</summary>
/// <param name="Type">类型名。</param>
/// <param name="Count">数量。</param>
/// <param name="Parameters">参数覆盖。</param>
public sealed record DeviceSceneActuator(
    string Type,
    int Count = 1,
    IReadOnlyDictionary<string, double>? Parameters = null);

/// <summary>
/// 把设备组装成一个可运行的场景。
/// </summary>
/// <remarks>
/// <para>
/// 场景由一个过程对象、若干执行器和若干设备组成。接线不靠人工画：
/// 每种设备类型声明自己的接线端子，装配时按端子表自动连线，方向由端口方向决定。
/// </para>
/// <para>
/// 每个设备组分到一个站号，组内多台设备按排序键连续分配寄存器地址。
/// 组与组之间的地址空间互相独立。
/// </para>
/// </remarks>
public static class DeviceSceneAssembler
{
    private const string ProcessComponentId = "env";
    private const string ProcessPeerType = "GreenhouseProcess";

    /// <summary>
    /// 装配场景。
    /// </summary>
    /// <param name="spec">场景骨架。</param>
    /// <param name="groups">设备组。</param>
    /// <param name="types">设备类型目录。</param>
    /// <exception cref="SceneValidationException">类型未知、站号重复或接线不成立时。</exception>
    public static AssembledScene Assemble(
        DeviceSceneSpec spec,
        IReadOnlyList<DeviceGroupInput> groups,
        IReadOnlyList<DeviceTypeDescriptor> types)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(types);

        Dictionary<string, DeviceTypeDescriptor> catalog =
            types.ToDictionary(item => item.Type, StringComparer.OrdinalIgnoreCase);

        SceneTemplate template = new()
        {
            Name = spec.Name,
            StepSeconds = spec.StepSeconds,
            StartTime = spec.StartTime,
            Outdoor = spec.Outdoor,
        };

        // 过程对象：场景的被控对象本体。
        template.Components.Add(new ComponentTemplate
        {
            Id = ProcessComponentId,
            Type = spec.ProcessType,
            Parameters = spec.ProcessParameters.ToDictionary(pair => pair.Key, pair => pair.Value),
        });

        // 执行器：先建，设备接线时优先找它们做对端。
        List<string> actuatorIds = [];
        int actuatorIndex = 0;
        foreach (DeviceSceneActuator actuator in spec.Actuators)
        {
            DeviceTypeDescriptor? type = catalog.GetValueOrDefault(actuator.Type);
            if (type is null)
            {
                throw new SceneValidationException($"未知的设备类型：{actuator.Type}。");
            }

            for (int i = 0; i < actuator.Count; i++)
            {
                string id = $"act{actuatorIndex++}";
                actuatorIds.Add(id);
                template.Components.Add(new ComponentTemplate
                {
                    Id = id,
                    Type = actuator.Type,
                    Parameters = Merge(type, actuator.Parameters),
                });
            }
        }

        // 组内设备先入场景：接线要遍历到它们，顺序不能反。
        foreach (DeviceGroupInput group in groups)
        {
            foreach (DeviceAssemblyItem device in group.Devices)
            {
                template.Components.Add(new ComponentTemplate
                {
                    Id = device.ComponentId,
                    Type = device.Type,
                    Parameters = device.Parameters.ToDictionary(pair => pair.Key, pair => pair.Value),
                });
            }
        }

        // 按类型归拢：接线时同类型的第一个实例作为对端，执行器优先。
        Dictionary<string, List<string>> byType = new(StringComparer.OrdinalIgnoreCase);
        foreach (string id in actuatorIds)
        {
            ComponentTemplate component = template.Components.First(item => item.Id == id);
            if (!byType.TryGetValue(component.Type, out List<string>? actuatorIdsOfType))
            {
                actuatorIdsOfType = [];
                byType[component.Type] = actuatorIdsOfType;
            }

            actuatorIdsOfType.Insert(0, id);
        }

        foreach (ComponentTemplate component in template.Components)
        {
            if (component.Type == spec.ProcessType && component.Id == ProcessComponentId)
            {
                continue;
            }

            if (!byType.TryGetValue(component.Type, out List<string>? ids))
            {
                ids = [];
                byType[component.Type] = ids;
            }

            ids.Add(component.Id);
        }

        // 接线。
        foreach (ComponentTemplate component in template.Components)
        {
            if (component.Type == spec.ProcessType && component.Id == ProcessComponentId)
            {
                continue;
            }

            DeviceTypeDescriptor? type = catalog.GetValueOrDefault(component.Type);
            if (type is null)
            {
                continue;
            }

            foreach (DeviceWireDescriptor wire in type.Wires)
            {
                string? peerId = ResolvePeer(wire.PeerType, spec.ProcessType, byType);
                if (peerId is null)
                {
                    // 对端不存在：这条线接不上，跳过。场景里没有风扇时探头就不接转速。
                    continue;
                }

                DevicePortDescriptor? port = type.Ports.FirstOrDefault(item => item.Name == wire.DevicePort);
                if (port is null)
                {
                    throw new SceneValidationException(
                        $"{component.Type} 声明的接线端子 {wire.DevicePort} 不是它的端口。");
                }

                // 设备的端口是输入则由对端流入，是输出则流向对端。
                template.Connections.Add(port.Direction == nameof(PortDirection.In)
                    ? new ConnectionTemplate { From = $"{peerId}.{wire.PeerPort}", To = $"{component.Id}.{wire.DevicePort}" }
                    : new ConnectionTemplate { From = $"{component.Id}.{wire.DevicePort}", To = $"{peerId}.{wire.PeerPort}" });
            }
        }

        // 分组分站号、分配地址。
        List<AssembledDeviceGroup> assembled = [];
        HashSet<int> unitIds = [];
        foreach (DeviceGroupInput group in groups)
        {
            if (!unitIds.Add(group.UnitId))
            {
                throw new SceneValidationException($"站号重复：{group.UnitId}。");
            }

            List<DevicePointPlan> plans = group.Devices
                .OrderBy(device => device.SortKey, StringComparer.Ordinal)
                .Select(device => new DevicePointPlan
                {
                    ComponentId = device.ComponentId,
                    SortKey = device.SortKey,
                    Tags = device.Tags,
                })
                .ToList();

            assembled.Add(new AssembledDeviceGroup
            {
                UnitId = group.UnitId,
                Writable = group.Writable,
                ComponentIds = group.Devices.Select(device => device.ComponentId).ToArray(),
                Bindings = AddressAllocator.Allocate(plans),
            });
        }

        return new AssembledScene(template, assembled);
    }

    /// <summary>找接线对端：过程对象按类型别名找，其余按类型找第一个实例。</summary>
    private static string? ResolvePeer(
        string peerType,
        string processType,
        IReadOnlyDictionary<string, List<string>> byType)
    {
        if (peerType.Equals(ProcessPeerType, StringComparison.OrdinalIgnoreCase)
            || peerType.Equals(processType, StringComparison.OrdinalIgnoreCase))
        {
            return ProcessComponentId;
        }

        return byType.TryGetValue(peerType, out List<string>? ids) && ids.Count > 0 ? ids[0] : null;
    }

    /// <summary>类型默认参数上叠加覆盖值。</summary>
    private static Dictionary<string, double> Merge(
        DeviceTypeDescriptor type,
        IReadOnlyDictionary<string, double>? overrides)
    {
        Dictionary<string, double> parameters = [];
        foreach (DeviceParameterDescriptor parameter in type.Parameters)
        {
            parameters[parameter.Name] = parameter.Kind == DeviceParameterKind.Number
                ? parameter.DefaultNumber ?? 0
                : double.TryParse(parameter.DefaultText, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double value)
                    ? value
                    : 0;
        }

        foreach ((string name, double value) in overrides ?? new Dictionary<string, double>())
        {
            parameters[name] = value;
        }

        return parameters;
    }
}
