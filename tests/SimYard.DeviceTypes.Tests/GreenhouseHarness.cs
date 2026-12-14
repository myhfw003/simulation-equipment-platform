using SimYard.Core;
using SimYard.Core.Engine;
using SimYard.DeviceTypes.Greenhouse;

namespace SimYard.DeviceTypes.Tests;

/// <summary>
/// 温室场景的手工装配台。单元测试里显式连线，避免模板层的问题干扰因果关系的验证。
/// </summary>
internal sealed class GreenhouseHarness
{
    public GreenhouseHarness(OutdoorConditions? outdoor = null)
    {
        Process = new GreenhouseProcess(outdoor: outdoor);
        Sensor = new TemperatureHumiditySensor(temperatureNoise: 0, humidityNoise: 0);
        Fan = new Fan();
        Heater = new Heater();
        Shade = new Shade();
        Valve = new IrrigationValve();
        Lamp = new GrowLight();

        Engine = new SimulationEngine(0.1, new DateTimeOffset(2026, 1, 1, 8, 0, 0, TimeSpan.Zero));

        Engine.Add(Process);
        Engine.Add(Sensor);
        Engine.Add(Fan);
        Engine.Add(Heater);
        Engine.Add(Shade);
        Engine.Add(Valve);
        Engine.Add(Lamp);

        Engine.Connect(new Connection("env", "temperature", "th", "temperature"));
        Engine.Connect(new Connection("env", "humidity", "th", "humidity"));
        Engine.Connect(new Connection("fan", "speed", "env", "fanSpeed"));
        Engine.Connect(new Connection("heater", "power", "env", "heaterPower"));
        Engine.Connect(new Connection("shade", "position", "env", "shade"));
        Engine.Connect(new Connection("valve", "flow", "env", "irrigation"));
        Engine.Connect(new Connection("lamp", "power", "env", "growLight"));
    }

    public SimulationEngine Engine { get; }

    public GreenhouseProcess Process { get; }

    public TemperatureHumiditySensor Sensor { get; }

    public Fan Fan { get; }

    public Heater Heater { get; }

    public Shade Shade { get; }

    public IrrigationValve Valve { get; }

    public GrowLight Lamp { get; }

    /// <summary>推进指定秒数。</summary>
    public void Advance(double seconds) => Engine.Advance((int)Math.Round(seconds / 0.1));

    /// <summary>写入一个点位，模拟外部程序的操作。</summary>
    public void Write(string componentId, string tagName, double value) =>
        Engine.EnqueueWrite(new TagWriteCommand(componentId, tagName, value, "test"));

    /// <summary>读取一个点位的当前值。</summary>
    public double Read(string componentId, string tagName) =>
        Engine.TryGetTagValue(componentId, tagName, out var value) ? value : 0;
}
