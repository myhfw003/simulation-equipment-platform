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
        Assert.Equal(1, sample.Default);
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
