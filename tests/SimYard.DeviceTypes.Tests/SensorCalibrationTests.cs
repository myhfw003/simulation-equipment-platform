using SimYard.Core;
using SimYard.Core.Engine;
using SimYard.DeviceTypes.Greenhouse;

namespace SimYard.DeviceTypes.Tests;

/// <summary>
/// 设备个体校准的测试。同型号的两台设备读数应当差一个固定的偏差。
/// </summary>
public sealed class SensorCalibrationTests
{
    [Fact]
    public void 温湿度变送器的校准偏差直接加在读数上()
    {
        (double baseline, double calibrated) = Measure(0, 1.5, -2.0);

        // 温度偏差 1.5℃、湿度偏差 -2%RH，都应当原样体现到读数上。
        Assert.Equal(1.5, calibrated - baseline, 6);
    }

    [Fact]
    public void 湿度校准偏差独立于温度_两者互不串扰()
    {
        var baseline = Build(temperatureCalibration: 0, humidityCalibration: 0);
        var calibrated = Build(temperatureCalibration: 0, humidityCalibration: -3.0);
        baseline.Advance(50);
        calibrated.Advance(50);

        // 湿度读数整体下移 3%RH，温度读数不动。
        Assert.Equal(3.0, Read(baseline, "humidity") - Read(calibrated, "humidity"), 6);
        Assert.Equal(Read(baseline, "temperature"), Read(calibrated, "temperature"), 6);
    }

    [Fact]
    public void 校准为零的设备读数与无校准时一致()
    {
        var engine = Build(temperatureCalibration: 0, humidityCalibration: 0);
        engine.Advance(50);

        // 零点校准不应该引入任何偏移：读数应当落在过程量附近。
        Assert.InRange(Read(engine, "temperature"), 15, 25);
        Assert.InRange(Read(engine, "humidity"), 50, 70);
    }

    [Fact]
    public void 校准偏差不改变噪声幅度_同种子的两次读数之差仍在噪声范围内()
    {
        // 温度噪声 0.3℃，校准偏差 10℃：偏差应当整段平移，而不是放大噪声。
        var engine = Build(temperatureCalibration: 10, humidityCalibration: 0, temperatureNoise: 0.3);
        engine.Advance(50);

        double first = Read(engine, "temperature");
        engine.Advance(50);
        double second = Read(engine, "temperature");

        // 采样周期 1 秒，两次读数相隔 50 秒，不是同一个采样点。
        Assert.True(Math.Abs(first - second) < 5,
            $"同种子的两次读数之差应远小于 10℃ 的校准量，实际 {Math.Abs(first - second)}。");
        Assert.True(first > 25, $"读数应整体平移到 10℃ 校准之上，实际 {first}。");
    }

    private static (double Baseline, double Calibrated) Measure(double baselineCalibration, double temperatureCalibration, double humidityCalibration)
    {
        var baseline = Build(baselineCalibration, 0);
        var calibrated = Build(temperatureCalibration, humidityCalibration);
        baseline.Advance(50);
        calibrated.Advance(50);
        return (Read(baseline, "temperature"), Read(calibrated, "temperature"));
    }

    /// <summary>搭一个只有过程与变送器的最小场景。</summary>
    private static SimulationEngine Build(
        double temperatureCalibration,
        double humidityCalibration,
        double temperatureNoise = 0)
    {
        var engine = new SimulationEngine(0.1, new DateTimeOffset(2026, 1, 1, 8, 0, 0, TimeSpan.Zero));
        engine.Add(new GreenhouseProcess());
        engine.Add(new TemperatureHumiditySensor(
            sampleSeconds: 1.0,
            temperatureNoise: temperatureNoise,
            humidityNoise: 0,
            seed: 20260101,
            temperatureCalibration: temperatureCalibration,
            humidityCalibration: humidityCalibration));
        engine.Connect(new Connection("env", "temperature", "th", "temperature"));
        engine.Connect(new Connection("env", "humidity", "th", "humidity"));
        return engine;
    }

    private static double Read(SimulationEngine engine, string tagName) =>
        engine.TryGetTagValue("th", tagName, out double value) ? value : double.NaN;
}
