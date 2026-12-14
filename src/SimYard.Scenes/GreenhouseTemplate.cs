using SimYard.Core;
using SimYard.Core.Components;
using SimYard.DeviceTypes.Greenhouse;

namespace SimYard.Scenes;

/// <summary>
/// 温室场景：默认场景模板与组件注册。
/// </summary>
/// <remarks>
/// 寄存器布局（M0）：
/// <list type="bullet">
/// <item>40001 温度（int16，×0.1℃）</item>
/// <item>40002 湿度（uint16，×0.1%RH）</item>
/// <item>40003 风机转速给定（uint16，%）</item>
/// <item>40004 风机实际转速（uint16，%）</item>
/// <item>00001 风机启停（bool）</item>
/// </list>
/// </remarks>
public static class GreenhouseTemplate
{
    /// <summary>创建一个已注册温室组件的场景构建器。</summary>
    public static SceneBuilder CreateBuilder()
    {
        var builder = new SceneBuilder();

        builder.Register("GreenhouseProcess", (template, component) => new GreenhouseProcess(
                BuildParameters(component),
                BuildOutdoor(template))
            {
                Id = component.Id,
            });

        builder.Register("TempHumiditySensor", (_, component) => new TemperatureHumiditySensor(
                sampleSeconds: Parameter(component, "sampleSeconds", 1.0),
                temperatureNoise: Parameter(component, "temperatureNoise", 0.1),
                humidityNoise: Parameter(component, "humidityNoise", 0.5),
                seed: (ulong)Parameter(component, "seed", 20260101))
            {
                Id = component.Id,
            });

        builder.Register("Fan", (_, component) => new Fan(rampSeconds: Parameter(component, "rampSeconds", 5.0))
        {
            Id = component.Id,
        });

        builder.Register("Heater", (_, component) => new Heater(
                rampSeconds: Parameter(component, "rampSeconds", 10.0),
                ratedPower: Parameter(component, "ratedPower", 800))
            {
            Id = component.Id,
        });

        builder.Register("Shade", (_, component) => new Shade(travelSeconds: Parameter(component, "travelSeconds", 30.0))
        {
            Id = component.Id,
        });

        builder.Register("IrrigationValve", (_, component) => new IrrigationValve { Id = component.Id });

        builder.Register("GrowLight", (_, component) => new GrowLight { Id = component.Id });

        return builder;
    }

    /// <summary>默认温室场景模板。</summary>
    public static SceneTemplate CreateDefault(string? name = null) => new()
    {
        Name = name ?? "温室教学箱（默认）",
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
            new ComponentTemplate { Id = "th", Type = "TempHumiditySensor", Parameters = { ["sampleSeconds"] = 1.0 } },
            new ComponentTemplate { Id = "fan", Type = "Fan", Parameters = { ["rampSeconds"] = 5.0 } },
            new ComponentTemplate { Id = "heater", Type = "Heater", Parameters = { ["rampSeconds"] = 10.0, ["ratedPower"] = 800 } },
            new ComponentTemplate { Id = "shade", Type = "Shade", Parameters = { ["travelSeconds"] = 30.0 } },
            new ComponentTemplate { Id = "valve", Type = "IrrigationValve" },
            new ComponentTemplate { Id = "lamp", Type = "GrowLight" },
        ],
        Connections =
        [
            new ConnectionTemplate { From = "env.temperature", To = "th.temperature" },
            new ConnectionTemplate { From = "env.humidity", To = "th.humidity" },
            new ConnectionTemplate { From = "fan.speed", To = "env.fanSpeed" },
            new ConnectionTemplate { From = "heater.power", To = "env.heaterPower" },
            new ConnectionTemplate { From = "shade.position", To = "env.shade" },
            new ConnectionTemplate { From = "valve.flow", To = "env.irrigation" },
            new ConnectionTemplate { From = "lamp.power", To = "env.growLight" },
        ],
        Bindings =
        [
            new BindingTemplate { Component = "th", Tag = "temperature", Area = "holding", Address = 0 },
            new BindingTemplate { Component = "th", Tag = "humidity", Area = "holding", Address = 1 },
            new BindingTemplate { Component = "fan", Tag = "speedSetpoint", Area = "holding", Address = 2 },
            new BindingTemplate { Component = "fan", Tag = "speedActual", Area = "holding", Address = 3 },
            new BindingTemplate { Component = "fan", Tag = "run", Area = "coil", Address = 0 },
        ],
    };

    private static double Parameter(ComponentTemplate component, string name, double fallback) =>
        component.Parameters.TryGetValue(name, out var value) ? value : fallback;

    private static OutdoorConditions BuildOutdoor(SceneTemplate template) => new()
    {
        Mode = template.Outdoor.Mode,
        Temperature = template.Outdoor.Temperature,
        Light = template.Outdoor.Light,
        Humidity = template.Outdoor.Humidity,
        Co2 = template.Outdoor.Co2,
        MeanTemperature = template.Outdoor.MeanTemperature,
        TemperatureAmplitude = template.Outdoor.TemperatureAmplitude,
        PeakLight = template.Outdoor.PeakLight,
    };

    private static GreenhouseParameters BuildParameters(ComponentTemplate component)
    {
        var defaults = new GreenhouseParameters();

        return new GreenhouseParameters
        {
            ThermalCapacity = Parameter(component, "thermalCapacity", defaults.ThermalCapacity),
            EnvelopeLoss = Parameter(component, "envelopeLoss", defaults.EnvelopeLoss),
            FloorArea = Parameter(component, "floorArea", defaults.FloorArea),
            SolarToSensibleRatio = Parameter(component, "solarToSensibleRatio", defaults.SolarToSensibleRatio),
            ShadeBlockingRatio = Parameter(component, "shadeBlockingRatio", defaults.ShadeBlockingRatio),
            HeaterRatedPower = Parameter(component, "heaterRatedPower", defaults.HeaterRatedPower),
            GrowLightPower = Parameter(component, "growLightPower", defaults.GrowLightPower),
            FanHeatTransfer = Parameter(component, "fanHeatTransfer", defaults.FanHeatTransfer),
            EvaporativeCooling = Parameter(component, "evaporativeCooling", defaults.EvaporativeCooling),
            ReferenceLight = Parameter(component, "referenceLight", defaults.ReferenceLight),
            TranspirationCoefficient = Parameter(component, "transpirationCoefficient", defaults.TranspirationCoefficient),
            IrrigationCoefficient = Parameter(component, "irrigationCoefficient", defaults.IrrigationCoefficient),
            HumidityNaturalLoss = Parameter(component, "humidityNaturalLoss", defaults.HumidityNaturalLoss),
            HumidityVentilation = Parameter(component, "humidityVentilation", defaults.HumidityVentilation),
            PhotosynthesisRate = Parameter(component, "photosynthesisRate", defaults.PhotosynthesisRate),
            RespirationRate = Parameter(component, "respirationRate", defaults.RespirationRate),
            Co2NaturalExchange = Parameter(component, "co2NaturalExchange", defaults.Co2NaturalExchange),
            PhotosynthesisCutoff = Parameter(component, "photosynthesisCutoff", defaults.PhotosynthesisCutoff),
        };
    }
}
