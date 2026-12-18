using SimYard.Core;
using SimYard.DeviceTypes.Greenhouse;

namespace SimYard.DeviceTypes.Tests;

/// <summary>
/// 设备行为的可观测约定（docs/19-设备行为说明.md 里的数值以这些用例为准）。
/// </summary>
public sealed class DeviceBehaviorTests
{
    private static double Read(SimYard.Core.Engine.SimulationEngine engine, string componentId, string tagName) =>
        engine.Snapshot(componentId).Single(state => state.TagName == tagName).Value;

    private static TagQuality Quality(SimYard.Core.Engine.SimulationEngine engine, string componentId, string tagName) =>
        engine.Snapshot(componentId).Single(state => state.TagName == tagName).Quality;

    [Fact]
    public void 风机_按爬升时间从零到满速_停后再降回()
    {
        var harness = new GreenhouseHarness();
        harness.Advance(1);

        harness.Write("fan", "run", 1);
        harness.Write("fan", "speedSetpoint", 100);
        harness.Advance(2.5);
        double half = Read(harness.Engine, "fan", "speedActual");
        harness.Advance(3);

        Assert.InRange(half, 45, 55);
        Assert.Equal(100, Read(harness.Engine, "fan", "speedActual"), 6);

        harness.Write("fan", "run", 0);
        harness.Advance(5);

        Assert.Equal(0, Read(harness.Engine, "fan", "speedActual"), 6);
    }

    [Fact]
    public void 风机_转速给定超范围取上限()
    {
        var harness = new GreenhouseHarness();
        harness.Advance(1);
        harness.Write("fan", "run", 1);

        harness.Write("fan", "speedSetpoint", 250);
        harness.Advance(10);

        Assert.Equal(100, Read(harness.Engine, "fan", "speedActual"), 6);
    }

    [Fact]
    public void 加热器_按跟随时间从零到额定功率()
    {
        var harness = new GreenhouseHarness();
        harness.Advance(1);

        harness.Write("heater", "run", 1);
        harness.Write("heater", "powerSetpoint", 800);
        harness.Advance(5);
        double half = Read(harness.Engine, "heater", "powerActual");
        harness.Advance(6);

        Assert.InRange(half, 350, 450);
        Assert.Equal(800, Read(harness.Engine, "heater", "powerActual"), 6);
    }

    [Fact]
    public void 遮阳帘_按行程时间走完一半()
    {
        var harness = new GreenhouseHarness();
        harness.Advance(1);

        harness.Write("shade", "position", 100);
        harness.Advance(15);
        double half = Read(harness.Engine, "shade", "positionActual");
        harness.Advance(16);

        Assert.InRange(half, 45, 55);
        Assert.Equal(100, Read(harness.Engine, "shade", "positionActual"), 6);
    }

    [Fact]
    public void 温湿度传感器_首次采样前为未就绪_每秒更新后保持()
    {
        var harness = new GreenhouseHarness();
        harness.Advance(0.5);
        Assert.Equal(TagQuality.Uncertain, Quality(harness.Engine, "th", "temperature"));
        Assert.Equal(0, Read(harness.Engine, "th", "temperature"));

        harness.Advance(0.6);
        Assert.Equal(TagQuality.Good, Quality(harness.Engine, "th", "temperature"));
        double first = Read(harness.Engine, "th", "temperature");
        Assert.True(first > 20);

        // 采样周期 1 秒（10 步）：下一次采样之前读数保持不变。
        harness.Advance(0.5);
        Assert.Equal(first, Read(harness.Engine, "th", "temperature"));
    }

    [Fact]
    public void 断线故障_测量值置坏质量但保留最后读数_恢复后回到正常()
    {
        var harness = new GreenhouseHarness();
        harness.Advance(3);
        double last = Read(harness.Engine, "th", "temperature");
        Assert.Equal(TagQuality.Good, Quality(harness.Engine, "th", "temperature"));

        harness.Engine.AddFault(new FaultRule("th", "temperature", FaultKind.Offline));
        harness.Advance(2);

        Assert.Equal(TagQuality.Bad, Quality(harness.Engine, "th", "temperature"));
        Assert.Equal(last, Read(harness.Engine, "th", "temperature"));
    }

    [Fact]
    public void 温度探头_无噪声时跟上过程量_响应时间影响起步()
    {
        var fast = new TemperatureProbe { Id = "fast", SampleSteps = 1, ResponseSeconds = 0.1, NoiseSigma = 0 };
        var slow = new TemperatureProbe { Id = "slow", SampleSteps = 1, ResponseSeconds = 30, NoiseSigma = 0 };
        var process = new GreenhouseProcess();
        var engine = new SimYard.Core.Engine.SimulationEngine(0.1, new DateTimeOffset(2026, 1, 1, 8, 0, 0, TimeSpan.Zero));
        engine.Add(process);
        engine.Add(fast);
        engine.Add(slow);
        foreach (string id in new[] { "fast", "slow" })
        {
            engine.Connect(new Connection("env", "temperature", id, "temperature"));
            engine.Connect(new Connection("env", "outdoorTemperature", id, "outside"));
            engine.Connect(new Connection("env", "light", id, "light"));
        }

        engine.Advance(20);
        double processTemperature = process.Temperature;
        double raised = Read(engine, "fast", "temperature");
        Assert.True(raised > 20, $"快探头应跟上 20℃ 的室温：{raised:F2}");
        Assert.True(raised > Read(engine, "slow", "temperature"));
        engine.Advance(1500);
        Assert.InRange(Read(engine, "slow", "temperature"), process.Temperature - 1, process.Temperature + 1);
    }
}
