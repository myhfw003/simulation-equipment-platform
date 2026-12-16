using SimYard.Core;
using SimYard.DeviceTypes.Greenhouse;
using SimYard.Protocols.Abstractions;
using SimYard.Scenes;

namespace SimYard.DeviceTypes.Tests;

/// <summary>设备场景装配的测试。</summary>
public sealed class DeviceSceneAssemblerTests
{
    private static readonly IReadOnlyList<DeviceTypeDescriptor> Catalog =
        GreenhouseTemplate.CreateBuilder().DescribeTypes();

    [Fact]
    public void 设备自动接到过程对象_不用人工画线()
    {
        AssembledScene scene = Assemble([Group(1, Device("d1", "SN-001", "TempHumiditySensor"))]);

        // 变送器的温度与湿度两端都来自过程对象。
        Assert.Contains(scene.Template.Connections, connection =>
            connection.From == "env.temperature" && connection.To == "d1.temperature");
        Assert.Contains(scene.Template.Connections, connection =>
            connection.From == "env.humidity" && connection.To == "d1.humidity");
    }

    [Fact]
    public void 执行器接到过程对象_方向由端口方向决定()
    {
        AssembledScene scene = Assemble([Group(1, Device("d1", "SN-001", "TempHumiditySensor"))],
            actuators: [new DeviceSceneActuator("Fan")]);

        // 风扇的速度输出流向过程的风机转速输入。
        Assert.Contains(scene.Template.Connections, connection =>
            connection.From == "act0.speed" && connection.To == "env.fanSpeed");
    }

    [Fact]
    public void 没有风扇时探头的转速端子被跳过_而不是接线失败()
    {
        AssembledScene scene = Assemble([Group(1, Device("d1", "SN-001", "TemperatureProbe"))]);

        // 过程对象没有转速输入，探头的 fanSpeed 端子接不上，跳过即可。
        Assert.DoesNotContain(scene.Template.Connections, connection => connection.To.Contains("fanSpeed"));
        Assert.Contains(scene.Template.Connections, connection =>
            connection.From == "env.temperature" && connection.To == "d1.temperature");
    }

    [Fact]
    public void 有风扇时探头接到风扇的速度输出()
    {
        AssembledScene scene = Assemble([Group(1, Device("d1", "SN-001", "TemperatureProbe"))],
            actuators: [new DeviceSceneActuator("Fan")]);

        Assert.Contains(scene.Template.Connections, connection =>
            connection.From == "act0.speed" && connection.To == "d1.fanSpeed");
    }

    [Fact]
    public void 两个设备组各有独立站号与地址空间()
    {
        AssembledScene scene = Assemble(
        [
            Group(1, Device("a1", "SN-001", "TempHumiditySensor"), Device("a2", "SN-002", "TempHumiditySensor")),
            Group(2, Device("b1", "SN-003", "TempHumiditySensor")),
        ]);

        Assert.Equal([1, 2], scene.Groups.Select(group => group.UnitId));
        Assert.Equal([40001, 40002, 40003, 40004],
            scene.Groups[0].Bindings.Select(binding => binding.DisplayAddress));
        Assert.Equal([40001, 40002],
            scene.Groups[1].Bindings.Select(binding => binding.DisplayAddress));
    }

    [Fact]
    public void 组内设备按排序键排地址_与传入顺序无关()
    {
        AssembledScene scene = Assemble([Group(1,
            Device("z", "SN-002", "TempHumiditySensor"),
            Device("a", "SN-001", "TempHumiditySensor"))]);

        // 排序键 SN-001 在前，它占 40001 与 40002。
        RegisterBinding first = scene.Groups[0].Bindings[0];
        Assert.Equal("a", first.ComponentId);
        Assert.Equal(40001, first.DisplayAddress);
    }

    [Fact]
    public void 共享设备组不可写_个人设备组可写()
    {
        AssembledScene scene = Assemble(
        [
            new DeviceGroupInput(1, true, [Device("a1", "SN-001", "TempHumiditySensor")]),
            new DeviceGroupInput(248, false, [Device("s1", "SN-002", "TempHumiditySensor")]),
        ]);

        Assert.True(scene.Groups[0].Writable);
        Assert.False(scene.Groups[1].Writable);
    }

    [Fact]
    public void 站号重复直接报错()
    {
        SceneValidationException exception = Assert.Throws<SceneValidationException>(() => Assemble(
        [
            new DeviceGroupInput(1, true, [Device("a1", "SN-001", "TempHumiditySensor")]),
            new DeviceGroupInput(1, true, [Device("b1", "SN-002", "TempHumiditySensor")]),
        ]));

        Assert.Contains("站号重复", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 装配出来的场景能被场景构建器接受()
    {
        AssembledScene scene = Assemble(
            [Group(1, Device("a1", "SN-001", "TempHumiditySensor"), Device("a2", "SN-002", "TemperatureProbe"))],
            actuators: [new DeviceSceneActuator("Fan"), new DeviceSceneActuator("Heater")]);

        BuiltScene built = GreenhouseTemplate.CreateBuilder().Build(scene.Template);

        // 过程 1 + 执行器 2 + 设备 2
        Assert.Equal(5, built.Engine.Components.Count);
        Assert.Single(built.Engine.Components.OfType<TemperatureHumiditySensor>());
        Assert.Single(built.Engine.Components.OfType<TemperatureProbe>());
    }

    private static AssembledScene Assemble(
        IReadOnlyList<DeviceGroupInput> groups,
        IReadOnlyList<DeviceSceneActuator>? actuators = null) =>
        DeviceSceneAssembler.Assemble(
            new DeviceSceneSpec
            {
                Name = "装配测试",
                ProcessParameters = new Dictionary<string, double> { ["initialTemperature"] = 25 },
                Actuators = actuators ?? [],
            },
            groups,
            Catalog);

    private static DeviceGroupInput Group(int unitId, params DeviceAssemblyItem[] devices) =>
        new(unitId, true, devices);

    private static DeviceAssemblyItem Device(string componentId, string serial, string type)
    {
        DeviceTypeDescriptor descriptor = Catalog.First(item => item.Type == type);
        return new DeviceAssemblyItem
        {
            ComponentId = componentId,
            Type = type,
            SortKey = serial,
            Parameters = descriptor.Parameters.ToDictionary(
                parameter => parameter.Name,
                parameter => parameter.DefaultNumber ?? 0),
            Tags = descriptor.Tags,
        };
    }
}
