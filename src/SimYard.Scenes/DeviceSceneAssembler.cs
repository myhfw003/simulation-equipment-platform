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

    /// <summary>序列号。设备的身份，写进点表与接线单。</summary>
    public string SerialNumber { get; init; } = string.Empty;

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
    /// 装配场景：一个过程对象、若干执行器，加上各组的设备。
    /// </summary>
    /// <param name="spec">场景骨架。</param>
    /// <param name="groups">设备组。</param>
    /// <param name="types">设备类型目录。</param>
    public static AssembledScene Assemble(
        DeviceSceneSpec spec,
        IReadOnlyList<DeviceGroupInput> groups,
        IReadOnlyList<DeviceTypeDescriptor> types)
    {
        ArgumentNullException.ThrowIfNull(spec);
        Dictionary<string, DeviceTypeDescriptor> catalog = Catalog(types);

        SceneTemplate template = new()
        {
            Name = spec.Name,
            StepSeconds = spec.StepSeconds,
            StartTime = spec.StartTime,
            Outdoor = spec.Outdoor,
        };

        DeviceTypeDescriptor? processType = catalog.GetValueOrDefault(spec.ProcessType);
        if (processType is null)
        {
            throw new SceneValidationException($"未知的过程对象类型：{spec.ProcessType}。");
        }

        template.Components.Add(new ComponentTemplate
        {
            Id = ProcessComponentId,
            Type = spec.ProcessType,
            Parameters = Merge(processType, spec.ProcessParameters),
        });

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
                template.Components.Add(new ComponentTemplate
                {
                    Id = $"act{actuatorIndex++}",
                    Type = actuator.Type,
                    Parameters = Merge(type, actuator.Parameters),
                });
            }
        }

        // 执行器接到过程对象上。执行器是这次新建的，连接由这里补上；
        // 追加设备时只给设备连线，模板原有的连接不动。
        Dictionary<string, List<string>> actuatorByType = new(StringComparer.OrdinalIgnoreCase);
        foreach (ComponentTemplate component in template.Components)
        {
            if (component.Id == ProcessComponentId)
            {
                continue;
            }

            if (!actuatorByType.TryGetValue(component.Type, out List<string>? ids))
            {
                ids = [];
                actuatorByType[component.Type] = ids;
            }

            ids.Add(component.Id);
        }

        foreach (ComponentTemplate component in template.Components)
        {
            if (component.Id == ProcessComponentId)
            {
                continue;
            }

            DeviceTypeDescriptor? type = catalog.GetValueOrDefault(component.Type);
            if (type is null)
            {
                continue;
            }

            Wire(template, type, component.Id, processType.Type, actuatorByType);
        }

        return Append(template, groups, types);
    }

    /// <summary>
    /// 在既有场景模板上追加设备组。
    /// </summary>
    /// <remarks>
    /// 设备接到模板里的过程对象上，与模板自身的组件并存：教师设计的场景不被替换，
    /// 学生拿到的仍是那套场景，只是多出自己的那几台设备。
    /// </remarks>
    /// <param name="template">既有场景模板。</param>
    /// <param name="groups">设备组。</param>
    /// <param name="types">设备类型目录。</param>
    public static AssembledScene Append(
        SceneTemplate template,
        IReadOnlyList<DeviceGroupInput> groups,
        IReadOnlyList<DeviceTypeDescriptor> types)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(groups);
        Dictionary<string, DeviceTypeDescriptor> catalog = Catalog(types);

        // 过程对象：模板里类型为过程的那一个。
        ComponentTemplate? process = template.Components
            .FirstOrDefault(component => component.Type == ProcessPeerType);
        if (process is null)
        {
            throw new SceneValidationException($"场景里没有过程对象（{ProcessPeerType}），设备无处可接。");
        }

        // 按类型归拢模板里已有的组件：接线时同类型的第一个实例作为对端。
        Dictionary<string, List<string>> byType = new(StringComparer.OrdinalIgnoreCase);
        foreach (ComponentTemplate component in template.Components)
        {
            if (component.Id == process.Id)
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

        // 设备组件入场景。
        foreach (DeviceGroupInput group in groups)
        {
            foreach (DeviceAssemblyItem device in group.Devices)
            {
                if (template.Components.Any(component => component.Id == device.ComponentId))
                {
                    throw new SceneValidationException($"组件 Id 重复：{device.ComponentId}。");
                }

                template.Components.Add(new ComponentTemplate
                {
                    Id = device.ComponentId,
                    Type = device.Type,
                    Parameters = device.Parameters.ToDictionary(pair => pair.Key, pair => pair.Value),
                });

                if (!byType.TryGetValue(device.Type, out List<string>? deviceIds))
                {
                    deviceIds = [];
                    byType[device.Type] = deviceIds;
                }

                deviceIds.Add(device.ComponentId);
            }
        }

        // 接线：只给新加的设备连线，模板原有的连线不动。
        HashSet<string> deviceComponentIds = groups
            .SelectMany(group => group.Devices)
            .Select(device => device.ComponentId)
            .ToHashSet(StringComparer.Ordinal);

        foreach (DeviceGroupInput group in groups)
        {
            foreach (DeviceAssemblyItem device in group.Devices)
            {
                DeviceTypeDescriptor? type = catalog.GetValueOrDefault(device.Type);
                if (type is null)
                {
                    continue;
                }

                Wire(template, type, device.ComponentId, process.Type, byType);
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

    private static Dictionary<string, DeviceTypeDescriptor> Catalog(IReadOnlyList<DeviceTypeDescriptor> types) =>
        types.ToDictionary(item => item.Type, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 按类型声明的端子表给一个组件连线。
    /// </summary>
    /// <remarks>
    /// 方向由端口自身声明决定：设备的端口是输入则由对端流入，是输出则流向对端。
    /// 对端不存在时跳过这条线，不算失败 —— 场景里没有风扇时探头就不接转速。
    /// </remarks>
    private static void Wire(
        SceneTemplate template,
        DeviceTypeDescriptor type,
        string componentId,
        string processType,
        IReadOnlyDictionary<string, List<string>> byType)
    {
        foreach (DeviceWireDescriptor wire in type.Wires)
        {
            string? peerId = ResolvePeer(wire.PeerType, processType, byType);
            if (peerId is null)
            {
                continue;
            }

            DevicePortDescriptor? port = type.Ports.FirstOrDefault(item => item.Name == wire.DevicePort);
            if (port is null)
            {
                throw new SceneValidationException(
                    $"{type.Type} 声明的接线端子 {wire.DevicePort} 不是它的端口。");
            }

            template.Connections.Add(port.Direction == nameof(PortDirection.In)
                ? new ConnectionTemplate { From = $"{peerId}.{wire.PeerPort}", To = $"{componentId}.{wire.DevicePort}" }
                : new ConnectionTemplate { From = $"{componentId}.{wire.DevicePort}", To = $"{peerId}.{wire.PeerPort}" });
        }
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
