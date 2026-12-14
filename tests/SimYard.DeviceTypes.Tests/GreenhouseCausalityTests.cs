using SimYard.DeviceTypes.Greenhouse;

namespace SimYard.DeviceTypes.Tests;

/// <summary>
/// 六条因果关系断言：需求规格 §7.2 规定的验证方法。
/// </summary>
public sealed class GreenhouseCausalityTests
{
    [Fact]
    public void 开风机_温度下降()
    {
        var harness = new GreenhouseHarness();
        harness.Advance(300);

        var before = harness.Process.Temperature;
        harness.Write("fan", "run", 1);
        harness.Advance(60);

        Assert.True(harness.Process.Temperature < before,
            $"开风机后温度应下降：{before:F2} → {harness.Process.Temperature:F2}");
    }

    [Fact]
    public void 开风机_湿度趋向室外()
    {
        var harness = new GreenhouseHarness();
        harness.Advance(600);

        var before = harness.Process.Humidity;
        harness.Write("fan", "run", 1);
        harness.Advance(60);

        Assert.True(harness.Process.Humidity < before,
            $"开风机后湿度应向室外 60% 回落：{before:F2} → {harness.Process.Humidity:F2}");
    }

    [Fact]
    public void 开风机_CO2回升()
    {
        var harness = new GreenhouseHarness();
        harness.Advance(600);

        var before = harness.Process.Co2;
        harness.Write("fan", "run", 1);
        harness.Advance(60);

        Assert.True(harness.Process.Co2 > before,
            $"开风机后 CO₂ 应回升：{before:F1} → {harness.Process.Co2:F1}");
    }

    [Fact]
    public void 展开遮阳帘_光照下降()
    {
        var harness = new GreenhouseHarness();
        harness.Advance(60);

        GreenhouseHarness control = new();
        control.Advance(120);
        var before = harness.Process.Light;
        harness.Write("shade", "position", 100);
        harness.Advance(60);
        Assert.True(harness.Process.Temperature < control.Process.Temperature);

        Assert.True(harness.Process.Light < before,
            $"展开遮阳帘后光照应下降：{before:F0} → {harness.Process.Light:F0}");
    }

    [Fact]
    public void 开加热器_温度上升()
    {
        var harness = new GreenhouseHarness();
        harness.Advance(300);

        var before = harness.Process.Temperature;
        harness.Write("heater", "run", 1);
        harness.Write("heater", "powerSetpoint", 800);
        harness.Advance(60);
        GreenhouseHarness control = new();
        control.Advance(360);
        Assert.True(harness.Process.Temperature > control.Process.Temperature);

        Assert.True(harness.Process.Temperature > before,
            $"开加热器后温度应上升：{before:F2} → {harness.Process.Temperature:F2}");
    }

    [Fact]
    public void 开喷淋阀_湿度上升()
    {
        var harness = new GreenhouseHarness();
        harness.Advance(300);

        var before = harness.Process.Humidity;
        harness.Write("valve", "open", 1);
        harness.Advance(60);
        GreenhouseHarness control = new();
        control.Advance(360);
        Assert.True(harness.Process.Humidity > control.Process.Humidity);
        Assert.True(harness.Process.Temperature < control.Process.Temperature);

        Assert.True(harness.Process.Humidity > before,
            $"开喷淋阀后湿度应上升：{before:F2} → {harness.Process.Humidity:F2}");
    }

    [Fact]
    public void 开补光灯_光照上升()
    {
        var harness = new GreenhouseHarness();
        harness.Advance(60);

        var before = harness.Process.Light;
        harness.Write("lamp", "on", 1);
        harness.Write("lamp", "power", 200);
        harness.Advance(10);
        GreenhouseHarness control = new();
        control.Advance(70);
        Assert.True(harness.Process.Temperature > control.Process.Temperature);

        Assert.True(harness.Process.Light > before,
            $"开补光灯后光照应上升：{before:F0} → {harness.Process.Light:F0}");
    }

    [Fact]
    public void 室外更热_室内温度更高()
    {
        // Temperature 设定相同初始室温；日变化模式取常数均温，关闭太阳得热。
        OutdoorConditions baseline = new()
        {
            Mode = "diurnal", Temperature = 20, MeanTemperature = 20, TemperatureAmplitude = 0, PeakLight = 0,
        };
        GreenhouseHarness cold = new(baseline);
        GreenhouseHarness warm = new(baseline with { MeanTemperature = 26 });
        Assert.Equal(cold.Process.Temperature, warm.Process.Temperature);

        cold.Advance(300);
        warm.Advance(300);

        Assert.True(warm.Process.Temperature > cold.Process.Temperature,
            $"室外更热时室内应更暖：{cold.Process.Temperature:F2} vs {warm.Process.Temperature:F2}");
    }

    [Fact]
    public void 写入立即生效_但设备反应在下一仿真步()
    {
        var harness = new GreenhouseHarness();
        harness.Write("fan", "run", 1);

        // 点位值立即更新。
        Assert.Equal(1, harness.Read("fan", "run"));

        // 但设备的行为还没反应，要等下一个仿真步。
        Assert.Equal(0, harness.Fan.ActualSpeed);

        harness.Advance(0.1);
        Assert.True(harness.Fan.ActualSpeed > 0);
    }

    [Fact]
    public void 风机转速按爬升时间跟上给定值()
    {
        var harness = new GreenhouseHarness();
        harness.Write("fan", "run", 1);

        harness.Advance(5);
        Assert.Equal(100, harness.Fan.ActualSpeed, 6);

        harness.Write("fan", "run", 0);
        harness.Advance(5);
        Assert.Equal(0, harness.Fan.ActualSpeed, 6);
    }
}
