using SimYard.Core;
using SimYard.Scenes;

namespace SimYard.DeviceTypes.Tests;

/// <summary>
/// 设备类型元数据：端口与点位取自实际构建的组件，不另写一份描述。
/// </summary>
public sealed class DeviceTypeDescriptorTests
{
    [Fact]
    public void 元数据里的端口与点位与实际组件一致()
    {
        IReadOnlyList<DeviceTypeDescriptor> types = GreenhouseTemplate.CreateBuilder().DescribeTypes();

        DeviceTypeDescriptor probe = Assert.Single(types, item => item.Type == "TemperatureProbe");
        Assert.Equal("温度探头", probe.DisplayName);
        Assert.Equal("传感器", probe.Category);
        Assert.Contains(probe.Ports, port => port.Name == "temperature" && port.Direction == "In");
        Assert.Contains(probe.Tags, tag => tag.Name == "temperature" && tag.Semantic == "Measurement");
        Assert.Contains(probe.Tags, tag => tag.Name == "temperature" && tag.DataType == "Int16");
        Assert.Contains(probe.Tags, tag => tag.Name == "temperature" && tag.Unit == "℃");

        // 给定点位标成给定，不能被当成测量值承载故障。
        DeviceTypeDescriptor fan = Assert.Single(types, item => item.Type == "Fan");
        Assert.Contains(fan.Tags, tag => tag.Name == "speedSetpoint" && tag.Semantic == "Setpoint");
        Assert.Contains(fan.Tags, tag => tag.Name == "speedActual" && tag.Semantic == "Measurement");
    }

    [Fact]
    public void 参数描述随类型登记_每个注册类型都有显示名()
    {
        IReadOnlyList<DeviceTypeDescriptor> types = GreenhouseTemplate.CreateBuilder().DescribeTypes();

        Assert.NotEmpty(types);
        Assert.All(types, type => Assert.False(string.IsNullOrWhiteSpace(type.DisplayName)));
        Assert.All(types, type => Assert.NotEmpty(type.Category));

        DeviceTypeDescriptor probe = Assert.Single(types, item => item.Type == "TemperatureProbe");
        DeviceParameterDescriptor sample = Assert.Single(
            probe.Parameters, parameter => parameter.Name == "sampleSeconds");
        Assert.Equal(DeviceParameterKind.Number, sample.Kind);
        Assert.Equal("s", sample.Unit);
        Assert.Equal(1, sample.DefaultNumber);
        Assert.Null(sample.DefaultText);
    }

    [Fact]
    public void 枚举参数的默认值是选项本身而不是下标()
    {
        IReadOnlyList<DeviceTypeDescriptor> types = GreenhouseTemplate.CreateBuilder().DescribeTypes();

        DeviceTypeDescriptor probe = Assert.Single(types, item => item.Type == "TemperatureProbe");
        DeviceParameterDescriptor quality = Assert.Single(
            probe.Parameters, parameter => parameter.Name == "exposeQualityPoint");
        Assert.Equal(DeviceParameterKind.Enum, quality.Kind);
        Assert.Equal(["0", "1"], quality.Options);
        // 默认值是选中的那一项本身。前端拿它直接填表单，不必再按下标换算。
        Assert.Equal("0", quality.DefaultText);
        Assert.Null(quality.DefaultNumber);
    }

    [Fact]
    public void 设备改名后旧类型名仍能构建_但标为旧名()
    {
        IReadOnlyList<DeviceTypeDescriptor> types = GreenhouseTemplate.CreateBuilder().DescribeTypes();

        DeviceTypeDescriptor current = Assert.Single(types, item => item.Type == "SprayValve");
        Assert.Equal("喷淋阀", current.DisplayName);
        Assert.False(current.IsLegacy);

        DeviceTypeDescriptor legacy = Assert.Single(types, item => item.Type == "IrrigationValve");
        Assert.True(legacy.IsLegacy);

        // 已保存的模板里存的是旧类型名，改名不能让它构建失败。
        SceneTemplate template = GreenhouseTemplate.CreateDefault();
        int valveIndex = template.Components.FindIndex(item => item.Id == "valve");
        template.Components[valveIndex] = new ComponentTemplate { Id = "valve", Type = "IrrigationValve" };
        BuiltScene scene = GreenhouseTemplate.CreateBuilder().Build(template);
        Assert.Contains(scene.Engine.Components, item => item.Id == "valve");
    }

    [Fact]
    public void 参数没有声明范围时上下限为空()
    {
        IReadOnlyList<DeviceTypeDescriptor> types = GreenhouseTemplate.CreateBuilder().DescribeTypes();

        DeviceTypeDescriptor valve = Assert.Single(types, item => item.Type == "SprayValve");
        Assert.Empty(valve.Parameters);

        DeviceTypeDescriptor probe = Assert.Single(types, item => item.Type == "TemperatureProbe");
        DeviceParameterDescriptor seed = Assert.Single(
            probe.Parameters, parameter => parameter.Name == "seed");
        // 种子没有上限，用空值表示「不限」，不要拿 double.MaxValue 冒充。
        Assert.Null(seed.Max);
    }

    [Fact]
    public void 点位描述与场景构建出的引擎一致()
    {
        BuiltScene scene = GreenhouseTemplate.CreateBuilder().Build(GreenhouseTemplate.CreateDefault());
        DeviceTypeDescriptor sensor = Assert.Single(
            GreenhouseTemplate.CreateBuilder().DescribeTypes(), item => item.Type == "TempHumiditySensor");

        // 元数据是从引擎里读出来的，量程与换算必须与引擎中的定义完全相同。
        foreach (DeviceTagDescriptor tag in sensor.Tags)
        {
            Assert.True(scene.Engine.TryGetTag("th", tag.Name, out Tag? definition));
            Assert.Equal(definition!.Min, tag.Min);
            Assert.Equal(definition.Max, tag.Max);
            Assert.Equal(definition.Scale, tag.Scale);
        }
    }
}
