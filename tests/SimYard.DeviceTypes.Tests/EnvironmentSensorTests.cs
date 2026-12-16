using SimYard.Core;
using SimYard.Core.Engine;
using SimYard.DeviceTypes.Greenhouse;
using SimYard.Protocols.Abstractions;
using SimYard.Scenes;

namespace SimYard.DeviceTypes.Tests;

/// <summary>
/// 新增的环境传感器：光照与二氧化碳。
/// 验证采样保持、一阶滞后、量程封顶与确定性。
/// </summary>
public sealed class EnvironmentSensorTests
{
    private static SimulationEngine BuildLightScene(
        double outdoorLight = 60000,
        double fullScale = 100000,
        double responseSeconds = 0.5,
        double noise = 0,
        ulong seed = 20260101)
    {
        var engine = new SimulationEngine(0.1, new DateTimeOffset(2026, 1, 1, 8, 0, 0, TimeSpan.Zero));
        var outdoor = new OutdoorConditions
        {
            Mode = "constant",
            Temperature = 20,
            Light = outdoorLight,
            Humidity = 60,
            Co2 = 420,
        };
        engine.Add(new GreenhouseProcess(outdoor: outdoor) { Id = "env" });
        engine.Add(new LightSensor(
            sampleSeconds: 1.0,
            responseSeconds: responseSeconds,
            noiseSigma: noise,
            fullScale: fullScale,
            seed: seed)
        {
            Id = "light",
        });
        engine.Connect(new Connection("env", "light", "light", "light"));
        return engine;
    }

    private static SimulationEngine BuildCo2Scene(double outdoorCo2 = 420)
    {
        var engine = new SimulationEngine(0.1, new DateTimeOffset(2026, 1, 1, 8, 0, 0, TimeSpan.Zero));
        var outdoor = new OutdoorConditions
        {
            Mode = "constant",
            Temperature = 20,
            Light = 60000,
            Humidity = 60,
            Co2 = outdoorCo2,
        };
        engine.Add(new GreenhouseProcess(outdoor: outdoor) { Id = "env" });
        engine.Add(new Co2Sensor(sampleSeconds: 2.0, responseSeconds: 5.0, noiseSigma: 0)
        {
            Id = "co2",
        });
        engine.Connect(new Connection("env", "co2", "co2", "co2"));
        return engine;
    }

    [Fact]
    public void 光照传感器读数跟随过程光照()
    {
        SimulationEngine engine = BuildLightScene();

        engine.Advance(60);

        Assert.True(engine.TryGetTagValue("light", "light", out double value));
        // 室外 60000 lux，过程稳定后读数应当贴近它（滞后与噪声都设为 0）。
        Assert.InRange(value, 59900, 60100);
    }

    [Fact]
    public void 补光灯把光照推过量程时读数封顶()
    {
        SimulationEngine engine = BuildLightScene();
        engine.Add(new GrowLight { Id = "lamp" });
        engine.Connect(new Connection("lamp", "power", "env", "growLight"));

        engine.Advance(60);
        engine.EnqueueWrite(new TagWriteCommand("lamp", "on", 1, "test"));
        engine.EnqueueWrite(new TagWriteCommand("lamp", "power", 800, "test"));
        // 60000 lux 日照 + 800 W × 100 lux/W = 140000 lux，超出 100000 lux 量程。
        engine.Advance(300);

        Assert.True(engine.TryGetTagValue("light", "light", out double value));
        Assert.Equal(100000, value, 3);
    }

    [Fact]
    public void 采样保持_两次采样之间读数不变()
    {
        SimulationEngine engine = BuildLightScene();

        // 跑过第一个采样周期（1 秒 = 10 步）。
        engine.Advance(20);
        Assert.True(engine.TryGetTagValue("light", "light", out double first));

        // 下一个采样周期到来之前，读数应保持不变。
        engine.Advance(5);
        Assert.True(engine.TryGetTagValue("light", "light", out double held));
        Assert.Equal(first, held, 6);

        // 采样周期到了才更新。
        engine.Advance(5);
        Assert.True(engine.TryGetTagValue("light", "light", out double next));
        Assert.Equal(first, next, 6);
    }

    [Fact]
    public void 响应时间内读数落后于真实光照()
    {
        // 日变化模式下光照正在上升：响应时间 30 秒的仪表应当落在真实值后面。
        var outdoor = new OutdoorConditions
        {
            Mode = "diurnal",
            Temperature = 20,
            MeanTemperature = 18,
            TemperatureAmplitude = 8,
            PeakLight = 80000,
            Humidity = 60,
            Co2 = 420,
        };
        var process = new GreenhouseProcess(outdoor: outdoor) { Id = "env" };
        var engine = new SimulationEngine(0.1, new DateTimeOffset(2026, 1, 1, 7, 0, 0, TimeSpan.Zero));
        engine.Add(process);
        engine.Add(new LightSensor(sampleSeconds: 1.0, responseSeconds: 30, noiseSigma: 0) { Id = "light" });
        engine.Connect(new Connection("env", "light", "light", "light"));

        engine.Advance(600);

        Assert.True(engine.TryGetTagValue("light", "light", out double reading));
        double actual = process.Light;

        Assert.True(reading < actual - 50, $"读数应当落后于真实光照：读数 {reading:F1}，实际 {actual:F1}。");
        Assert.True(reading > actual * 0.5, $"读数不应偏离太远：读数 {reading:F1}，实际 {actual:F1}。");
    }

    [Fact]
    public void 相同种子两次运行读数一致()
    {
        SimulationEngine first = BuildLightScene(noise: 500);
        SimulationEngine second = BuildLightScene(noise: 500);

        first.Advance(120);
        second.Advance(120);

        Assert.True(first.TryGetTagValue("light", "light", out double a));
        Assert.True(second.TryGetTagValue("light", "light", out double b));
        Assert.Equal(a, b, 9);
    }

    [Fact]
    public void 二氧化碳传感器读数跟随过程浓度()
    {
        SimulationEngine engine = BuildCo2Scene();

        engine.Advance(600);

        Assert.True(engine.TryGetTagValue("co2", "co2", out double value));
        // 室外 420 ppm，密闭温室会因呼吸作用缓慢升高，但仍在同一量级。
        Assert.InRange(value, 400, 600);
    }

    [Fact]
    public void 质量镜像点随测量点同步()
    {
        var engine = new SimulationEngine(0.1, new DateTimeOffset(2026, 1, 1, 8, 0, 0, TimeSpan.Zero));
        // 没有过程组件提供输入：测量点保持 Uncertain，镜像点应当与之一致。
        engine.Add(new LightSensor(sampleSeconds: 1.0, noiseSigma: 0) { Id = "light", ExposeQualityPoint = true });
        engine.Advance(20);

        Assert.True(engine.TryGetTag("light", "quality", out Tag? quality));
        Assert.NotNull(quality);
        Assert.Equal("light", quality.QualityMirrorOf);
        Assert.True(engine.TryGetTagValue("light", "quality", out double value));
        Assert.Equal((int)TagQuality.Uncertain, value);
    }

    [Fact]
    public void 设备类型元数据登记了两个新传感器()
    {
        IReadOnlyList<DeviceTypeDescriptor> types = GreenhouseTemplate.CreateBuilder().DescribeTypes();

        DeviceTypeDescriptor light = Assert.Single(types, item => item.Type == "LightSensor");
        Assert.Equal("光照传感器", light.DisplayName);
        Assert.Equal("传感器", light.Category);
        Assert.Contains(light.Ports, port => port.Name == "light" && port.Direction == "In");
        DeviceTagDescriptor lightTag = Assert.Single(light.Tags, tag => tag.Name == "light");
        Assert.Equal("Measurement", lightTag.Semantic);
        Assert.Equal("UInt32", lightTag.DataType);
        Assert.Equal("lx", lightTag.Unit);
        Assert.Equal(100000, lightTag.Max);

        DeviceTypeDescriptor co2 = Assert.Single(types, item => item.Type == "Co2Sensor");
        Assert.Equal("二氧化碳传感器", co2.DisplayName);
        Assert.Contains(co2.Ports, port => port.Name == "co2" && port.Direction == "In");
        DeviceTagDescriptor co2Tag = Assert.Single(co2.Tags, tag => tag.Name == "co2");
        Assert.Equal("UInt16", co2Tag.DataType);
        Assert.Equal("ppm", co2Tag.Unit);
        Assert.Equal(5000, co2Tag.Max);

        // 采样周期登记为参数，前端据此生成表单。
        DeviceParameterDescriptor sample = Assert.Single(
            light.Parameters, parameter => parameter.Name == "sampleSeconds");
        Assert.Equal(DeviceParameterKind.Number, sample.Kind);
        Assert.Equal(1, sample.DefaultNumber);
    }

    [Fact]
    public void 光照占两个字寄存器_与需求规格的点表草案一致()
    {
        var template = new SceneTemplate
        {
            Name = "带绑定的场景",
            StepSeconds = 0.1,
            StartTime = "08:00:00",
            Outdoor = new OutdoorTemplate
            {
                Mode = "constant",
                Temperature = 20,
                Light = 60000,
                Humidity = 60,
                Co2 = 420,
            },
            Components =
            [
                new ComponentTemplate { Id = "env", Type = "GreenhouseProcess" },
                new ComponentTemplate { Id = "lux", Type = "LightSensor" },
                new ComponentTemplate { Id = "co2", Type = "Co2Sensor" },
            ],
            Connections =
            [
                new ConnectionTemplate { From = "env.light", To = "lux.light" },
                new ConnectionTemplate { From = "env.co2", To = "co2.co2" },
            ],
            Bindings =
            [
                // 光照是 uint32，占 40001-40002；二氧化碳从 40003 起。
                new BindingTemplate { Component = "lux", Tag = "light", Area = "holding", Address = 0 },
                new BindingTemplate { Component = "co2", Tag = "co2", Area = "holding", Address = 2 },
            ],
        };

        BuiltScene scene = GreenhouseTemplate.CreateBuilder().Build(template);

        RegisterBinding lux = Assert.Single(
            scene.RegisterBindings, binding => binding.ComponentId == "lux");
        Assert.Equal(40001, lux.DisplayAddress);
        Assert.Equal(2, RegisterBinding.WordCount(DataType.UInt32));

        RegisterBinding co2 = Assert.Single(
            scene.RegisterBindings, binding => binding.ComponentId == "co2");
        Assert.Equal(40003, co2.DisplayAddress);
        Assert.Equal(1, RegisterBinding.WordCount(DataType.UInt16));
    }

    [Fact]
    public void 绑定与多字点位重叠时构建失败()
    {
        var template = new SceneTemplate
        {
            Name = "地址重叠",
            StepSeconds = 0.1,
            StartTime = "08:00:00",
            Outdoor = new OutdoorTemplate
            {
                Mode = "constant",
                Temperature = 20,
                Light = 60000,
                Humidity = 60,
                Co2 = 420,
            },
            Components =
            [
                new ComponentTemplate { Id = "env", Type = "GreenhouseProcess" },
                new ComponentTemplate { Id = "lux", Type = "LightSensor" },
                new ComponentTemplate { Id = "co2", Type = "Co2Sensor" },
            ],
            Connections =
            [
                new ConnectionTemplate { From = "env.light", To = "lux.light" },
                new ConnectionTemplate { From = "env.co2", To = "co2.co2" },
            ],
            Bindings =
            [
                // 光照占了 40001-40002，二氧化碳再放 40001 就撞上了。
                new BindingTemplate { Component = "lux", Tag = "light", Area = "holding", Address = 0 },
                new BindingTemplate { Component = "co2", Tag = "co2", Area = "holding", Address = 1 },
            ],
        };

        Assert.Throws<SceneValidationException>(() => GreenhouseTemplate.CreateBuilder().Build(template));
    }

    [Fact]
    public void 默认场景包含光照与二氧化碳传感器()
    {
        SceneTemplate template = GreenhouseTemplate.CreateDefault();

        Assert.Contains(template.Components, item => item.Id == "lux" && item.Type == "LightSensor");
        Assert.Contains(template.Components, item => item.Id == "co2" && item.Type == "Co2Sensor");
        Assert.Contains(template.Connections, item => item.From == "env.light" && item.To == "lux.light");
        Assert.Contains(template.Connections, item => item.From == "env.co2" && item.To == "co2.co2");

        BuiltScene scene = GreenhouseTemplate.CreateBuilder().Build(template);

        // 点表接在既有地址之后：光照占 40005、40006 两个字，二氧化碳接 40007。
        RegisterBinding lux = Assert.Single(
            scene.RegisterBindings, binding => binding.ComponentId == "lux");
        Assert.Equal(40005, lux.DisplayAddress);
        Assert.Equal(2, RegisterBinding.WordCount(DataType.UInt32));

        RegisterBinding co2 = Assert.Single(
            scene.RegisterBindings, binding => binding.ComponentId == "co2");
        Assert.Equal(40007, co2.DisplayAddress);
    }

    [Fact]
    public void 模板里可以声明新传感器并构建成功()
    {
        var template = new SceneTemplate
        {
            Name = "带光照与二氧化碳的场景",
            StepSeconds = 0.1,
            StartTime = "08:00:00",
            Outdoor = new OutdoorTemplate
            {
                Mode = "constant",
                Temperature = 20,
                Light = 60000,
                Humidity = 60,
                Co2 = 420,
            },
            Components =
            [
                new ComponentTemplate { Id = "env", Type = "GreenhouseProcess" },
                new ComponentTemplate { Id = "lux", Type = "LightSensor" },
                new ComponentTemplate { Id = "co2", Type = "Co2Sensor" },
            ],
            Connections =
            [
                new ConnectionTemplate { From = "env.light", To = "lux.light" },
                new ConnectionTemplate { From = "env.co2", To = "co2.co2" },
            ],
        };

        BuiltScene scene = GreenhouseTemplate.CreateBuilder().Build(template);
        var engine = scene.Engine;

        engine.Advance(600);

        Assert.True(engine.TryGetTagValue("lux", "light", out double lux));
        Assert.True(engine.TryGetTagValue("co2", "co2", out double co2));
        Assert.True(lux > 0, "光照读数应当为正。");
        Assert.True(co2 > 0, "二氧化碳读数应当为正。");
    }
}
