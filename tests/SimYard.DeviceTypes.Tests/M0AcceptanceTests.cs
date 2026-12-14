using SimYard.DeviceTypes.Greenhouse;

namespace SimYard.DeviceTypes.Tests;

/// <summary>
/// M0 验收标准的自动化验证。见 docs/03-MVP计划.md §3。
/// </summary>
public sealed class M0AcceptanceTests
{
    private const double OutdoorTemperature = 20;

    [Fact]
    public void 密闭升温到温差八度以上()
    {
        var harness = new GreenhouseHarness();
        harness.Advance(360);

        var difference = harness.Process.Temperature - OutdoorTemperature;

        Assert.True(difference >= 8, $"6 分钟后室内外温差应达到 8℃ 以上，实际 {difference:F2}℃。");
    }

    [Fact]
    public void 温差足够时开风机_三十秒内滑动平均温度下降()
    {
        var harness = new GreenhouseHarness();
        harness.Advance(360);

        var before = MovingAverage(harness);

        DateTimeOffset started = harness.Engine.SimTime;
        harness.Write("fan", "run", 1);
        harness.Advance(20);

        // MovingAverage 会再推进 10 秒；比较的是启动后第 21 至 30 秒的样本。
        var after = MovingAverage(harness);
        Assert.Equal(started.AddSeconds(30), harness.Engine.SimTime);

        Assert.True(after < before - 0.3,
            $"开风机后 30 秒内 10 秒滑动平均温度应下降 0.3℃ 以上：{before:F2} → {after:F2}");
    }

    [Fact]
    public void 风机十秒内达到全速()
    {
        var harness = new GreenhouseHarness();
        harness.Write("fan", "run", 1);

        harness.Advance(10);

        Assert.Equal(100, harness.Fan.ActualSpeed, 6);
        Assert.Equal(100, harness.Read("fan", "speedActual"), 6);
    }

    /// <summary>推进 10 秒，返回这 10 个传感器样本的平均温度。</summary>
    private static double MovingAverage(GreenhouseHarness harness)
    {
        var readings = new List<double>();

        for (var i = 0; i < 10; i++)
        {
            harness.Advance(1);
            readings.Add(harness.Read("th", "temperature"));
        }

        return readings.Average();
    }
}
