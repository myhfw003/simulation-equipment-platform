using System.Globalization;
using SimYard.Core;
using SimYard.Core.Components;
using SimYard.Core.Engine;
using SimYard.Protocols.Abstractions;

namespace SimYard.Scenes;

/// <summary>构建好的场景。</summary>
/// <param name="Engine">仿真内核。</param>
/// <param name="RegisterBindings">Modbus 寄存器绑定。</param>
/// <param name="StartTime">仿真起始时刻。</param>
public sealed record BuiltScene(
    SimulationEngine Engine,
    IReadOnlyList<RegisterBinding> RegisterBindings,
    DateTimeOffset StartTime);

/// <summary>
/// 场景构建器：把场景模板变成可运行的引擎实例。
/// </summary>
/// <remarks>
/// 组件类型通过 <see cref="Register"/> 注册，构建器只认识类型名，不认识具体实现。
/// 这样新增设备类型不需要改构建器。
/// </remarks>
public sealed class SceneBuilder
{
    private readonly Dictionary<string, Func<SceneTemplate, ComponentTemplate, IComponent>> _factories =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>注册一个组件类型。</summary>
    public SceneBuilder Register(string type, Func<SceneTemplate, ComponentTemplate, IComponent> factory)
    {
        _factories[type] = factory;
        return this;
    }

    /// <summary>已注册的组件类型。</summary>
    public IReadOnlyCollection<string> RegisteredTypes => _factories.Keys;

    /// <summary>按模板构建场景。</summary>
    public BuiltScene Build(SceneTemplate template)
    {
        ArgumentNullException.ThrowIfNull(template);

        var startTime = ParseStartTime(template.StartTime);
        var engine = new SimulationEngine(template.StepSeconds, startTime);

        foreach (var componentTemplate in template.Components)
        {
            if (!_factories.TryGetValue(componentTemplate.Type, out var factory))
            {
                throw new InvalidOperationException(
                    $"未注册的组件类型：{componentTemplate.Type}（场景 {template.Name}）。");
            }

            var component = factory(template, componentTemplate);
            engine.Add(component);
        }

        foreach (var connection in template.Connections)
        {
            var (sourceId, sourcePort) = SplitEndpoint(connection.From);
            var (targetId, targetPort) = SplitEndpoint(connection.To);
            engine.Connect(new Connection(sourceId, sourcePort, targetId, targetPort));
        }

        var bindings = template.Bindings
            .Select(binding => new RegisterBinding
            {
                ComponentId = binding.Component,
                TagName = binding.Tag,
                Area = ParseArea(binding.Area),
                StartAddress = (ushort)binding.Address,
                ByteOrder = ParseByteOrder(binding.Order),
                AddressBase = binding.Base,
            })
            .ToList();

        return new BuiltScene(engine, bindings, startTime);
    }

    /// <summary>把 <c>08:00:00</c> 这样的时刻解析成当天的时间。</summary>
    public static DateTimeOffset ParseStartTime(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return new DateTimeOffset(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);
        }

        if (!TimeSpan.TryParse(value, CultureInfo.InvariantCulture, out var timeOfDay))
        {
            throw new FormatException($"无法解析起始时刻：{value}");
        }

        return new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero) + timeOfDay;
    }

    private static (string ComponentId, string Port) SplitEndpoint(string endpoint)
    {
        var separator = endpoint.IndexOf('.', StringComparison.Ordinal);
        if (separator <= 0 || separator == endpoint.Length - 1)
        {
            throw new FormatException($"连线的端点格式应为「组件Id.端口名」：{endpoint}");
        }

        return (endpoint[..separator], endpoint[(separator + 1)..]);
    }

    private static RegisterArea ParseArea(string value) => value.ToLowerInvariant() switch
    {
        "coil" => RegisterArea.Coil,
        "discrete" => RegisterArea.DiscreteInput,
        "input" => RegisterArea.InputRegister,
        "holding" => RegisterArea.HoldingRegister,
        _ => throw new FormatException($"未知的寄存器区：{value}"),
    };

    private static ByteOrder ParseByteOrder(string value) => value.ToUpperInvariant() switch
    {
        "ABCD" => ByteOrder.ABCD,
        "BADC" => ByteOrder.BADC,
        "CDAB" => ByteOrder.CDAB,
        "DCBA" => ByteOrder.DCBA,
        _ => throw new FormatException($"未知的字节序：{value}"),
    };
}
