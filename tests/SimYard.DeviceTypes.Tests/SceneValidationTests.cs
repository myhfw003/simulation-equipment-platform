using SimYard.Core.Engine;
using SimYard.DeviceTypes.Greenhouse;
using SimYard.Scenes;

namespace SimYard.DeviceTypes.Tests;

public sealed class SceneValidationTests
{
    [Fact]
    public void 不支持的版本和无效起始时刻不会静默回退()
    {
        SceneBuilder builder = GreenhouseTemplate.CreateBuilder();
        List<ComponentTemplate> devices = [new() { Id = "fan", Type = "Fan" }];
        Assert.Throws<SceneValidationException>(() =>
            builder.Build(new SceneTemplate { SchemaVersion = 2, Components = devices }));
        Assert.Throws<SceneValidationException>(() =>
            builder.Build(new SceneTemplate { StartTime = "24:00:00", Components = devices }));
        Assert.Throws<SceneValidationException>(() =>
            builder.Build(new SceneTemplate { StepSeconds = 0, Components = devices }));
    }

    [Theory]
    [InlineData(0.3, 0.9)]
    [InlineData(3.0, 9.0)]
    public void 非整除秒步长也能按指定整数步采样(double step, double period)
    {
        SceneTemplate template = new()
        {
            StepSeconds = step,
            Components = GreenhouseTemplate.CreateDefault().Components,
            Connections = GreenhouseTemplate.CreateDefault().Connections,
        };
        // 场景里的每支传感器都要按新的步长重设采样周期，否则步长与周期不再整除。
        foreach (string id in new[] { "th", "lux", "co2" })
        {
            template.Components.Single(c => c.Id == id).Parameters["sampleSeconds"] = period;
        }
        BuiltScene scene = GreenhouseTemplate.CreateBuilder().Build(template);
        scene.Engine.Advance(3);
        Assert.Equal(scene.StartTime.Add(TimeSpan.FromSeconds(period)), scene.Engine.SimTime);
        Assert.All(scene.Engine.Snapshot("th"), sample => Assert.True(sample.Value > 0));
    }

    [Theory]
    [InlineData("env.temperatur", "th.temperature")]
    [InlineData("env.temperature", "th.unknown")]
    [InlineData("th.temperature", "env.temperature")]
    [InlineData("valve.flow", "th.temperature")]
    [InlineData("env.temperature", "other.temperature")]
    public void 构建时定位接线错误(string from, string to)
    {
        SceneTemplate template = GreenhouseTemplate.CreateDefault();
        template.Connections[0] = new ConnectionTemplate { From = from, To = to };
        SceneValidationException error = Assert.Throws<SceneValidationException>(
            () => GreenhouseTemplate.CreateBuilder().Build(template));
        Assert.Contains(from, error.Message);
        Assert.Contains(to, error.Message);
    }

    [Fact]
    public void 同一输出可分送多处_同一输入不可重复驱动()
    {
        SceneTemplate template = GreenhouseTemplate.CreateDefault();
        template.Connections[1] = new ConnectionTemplate { From = "env.temperature", To = "th.humidity" };
        SceneBuilder builder = GreenhouseTemplate.CreateBuilder();
        builder.Build(template);
        template.Connections.Add(new ConnectionTemplate { From = "env.humidity", To = "th.humidity" });
        Assert.Throws<SceneValidationException>(() => builder.Build(template));
    }

    [Theory]
    [InlineData("fan", "rampSeconds", -5)]
    [InlineData("env", "thermalCapacity", 0)]
    [InlineData("env", "referenceLight", 0)]
    [InlineData("th", "sampleSeconds", 0.25)]
    public void 参数错误在构建时指出所属字段(string id, string name, double value)
    {
        SceneTemplate template = GreenhouseTemplate.CreateDefault();
        template.Components.Single(c => c.Id == id).Parameters[name] = value;
        SceneValidationException error = Assert.Throws<SceneValidationException>(
            () => GreenhouseTemplate.CreateBuilder().Build(template));
        Assert.Contains(name, error.Message);
    }

    [Fact]
    public void 冲突和越界地址不能静默重映射()
    {
        SceneTemplate template = GreenhouseTemplate.CreateDefault();
        SceneBuilder builder = GreenhouseTemplate.CreateBuilder();
        template.Bindings.Add(template.Bindings[0]);
        Assert.Throws<SceneValidationException>(() => builder.Build(template));
        template.Bindings[^1] = new BindingTemplate { Component = "fan", Tag = "speedActual", Address = 65536 };
        Assert.Throws<SceneValidationException>(() => builder.Build(template));
    }

    [Fact]
    public void 功率与光效按模板作用于实际连线()
    {
        SceneTemplate template = GreenhouseTemplate.CreateDefault();
        ComponentTemplate env = template.Components.Single(c => c.Id == "env");
        env.Parameters["growLightLuxPerWatt"] = 50;
        env.Parameters["growLightPower"] = 300;
        SimulationEngine engine = GreenhouseTemplate.CreateBuilder().Build(template).Engine;
        GrowLight lamp = engine.Components.OfType<GrowLight>().Single();
        Assert.Equal(300, lamp.RatedPower);
        Assert.True(engine.TryWriteBatch([new("lamp", "on", 1, "test"), new("lamp", "power", 200, "test")]));
        engine.Advance(2);
        Assert.Equal(70000, engine.Components.OfType<GreenhouseProcess>().Single().Light);
    }
}
