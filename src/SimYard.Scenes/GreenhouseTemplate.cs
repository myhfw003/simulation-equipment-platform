using SimYard.Core;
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
public static partial class GreenhouseTemplate
{
    /// <summary>创建一个已注册温室组件的场景构建器。</summary>
    public static SceneBuilder CreateBuilder()
    {
        var builder = new SceneBuilder();

        builder.Register("GreenhouseProcess", (template, component) => new GreenhouseProcess(
                BuildParameters(template, component),
                BuildOutdoor(template))
            {
                Id = component.Id,
            }, new DeviceTypeSpec
            {
                DisplayName = "温室过程",
                ShortName = "env",
                Category = "过程",
                Manufacturer = "",
                Model = "",
                Parameters =
                [
                    DeviceParameter.Number("initialTemperature", "初始温度", 30, "℃", -40, 80),
                    DeviceParameter.Number("thermalCapacity", "热容", 13500, "J/℃", 100),
                    DeviceParameter.Number("envelopeLoss", "围护散热", 50, "W/℃", 0),
                    DeviceParameter.Number("floorArea", "地面面积", 1.6, "m²", 0),
                    DeviceParameter.Number("neighborConductance", "邻区传热", 15, "W/(㎡·℃)", 0),
                ],
            });

        builder.Register("TemperatureProbe", BuildProbe, new DeviceTypeSpec
        {
            DisplayName = "温度探头",
            ShortName = "tp",
            Category = "传感器",
            // 接线端子：对端是过程对象或另一种设备，方向由端口自身声明决定。
            Wires =
            [
                new DeviceWireDescriptor("GreenhouseProcess", "temperature", "temperature"),
                new DeviceWireDescriptor("GreenhouseProcess", "outdoorTemperature", "outside"),
                new DeviceWireDescriptor("GreenhouseProcess", "light", "light"),
                new DeviceWireDescriptor("GreenhouseProcess", "heatActive", "heatActive"),
                new DeviceWireDescriptor("Fan", "speed", "fanSpeed"),
            ],
            Manufacturer = "SimYard 虚拟仪表",
            Model = "TS-101",
            Parameters =
            [
                DeviceParameter.Number("sampleSeconds", "采样周期", 1, "s", 0.1),
                DeviceParameter.Number("phaseSteps", "采样相位", 0, "步", 0),
                DeviceParameter.Number("responseSeconds", "热惯性时间", 3, "s", 0.1),
                DeviceParameter.Number("calibration", "校准偏差", 0, "℃", -40, 40),
                DeviceParameter.Number("temperatureNoise", "噪声标准差", 0.03, "℃", 0),
                DeviceParameter.Number("seed", "随机种子", 20260101, "", 1),
                DeviceParameter.Choice("exposeQualityPoint", "质量寄存器", ["0", "1"], 0,
                    "是否把质量做成独立数值点，好让寄存器客户端识别停测"),
            ],
            // 同型号的探头之间有校准差异：设备库批量创建时按此派生个体偏差。
            Calibrations =
            [
                new DeviceCalibrationDescriptor("temperature", "calibration", "℃", 0.2, 1.0),
            ],
        });

        builder.Register("TempHumiditySensor", (template, component) => new TemperatureHumiditySensor(
                sampleSeconds: SamplePeriod(template, component),
                temperatureNoise: Parameter(component, "temperatureNoise", 0.1),
                humidityNoise: Parameter(component, "humidityNoise", 0.5),
                seed: (ulong)Parameter(component, "seed", 20260101),
                temperatureCalibration: Parameter(component, "temperatureCalibration", 0),
                humidityCalibration: Parameter(component, "humidityCalibration", 0))
            {
                Id = component.Id,
            }, new DeviceTypeSpec
            {
                DisplayName = "温湿度变送器",
                ShortName = "th",
                Category = "传感器",
                // 接线端子：对端是过程对象或另一种设备，方向由端口自身声明决定。
                Wires =
                [
                    new DeviceWireDescriptor("GreenhouseProcess", "temperature", "temperature"),
                    new DeviceWireDescriptor("GreenhouseProcess", "humidity", "humidity"),
                ],
                Manufacturer = "SimYard 虚拟仪表",
                Model = "TH-202",
                Parameters =
                [
                    DeviceParameter.Number("sampleSeconds", "采样周期", 1, "s", 0.1),
                    DeviceParameter.Number("temperatureNoise", "温度噪声", 0.1, "℃", 0),
                    DeviceParameter.Number("humidityNoise", "湿度噪声", 0.5, "%RH", 0),
                    DeviceParameter.Number("temperatureCalibration", "温度校准偏差", 0, "℃", -40, 40),
                    DeviceParameter.Number("humidityCalibration", "湿度校准偏差", 0, "%RH", -100, 100),
                    DeviceParameter.Number("seed", "随机种子", 20260101, "", 1),
                ],
                Calibrations =
                [
                    new DeviceCalibrationDescriptor("temperature", "temperatureCalibration", "℃", 0.2, 1.0),
                    new DeviceCalibrationDescriptor("humidity", "humidityCalibration", "%RH", 0.5, 2.0),
                ],
            });

        builder.Register("LightSensor", (template, component) => new LightSensor(
                sampleSeconds: SamplePeriod(template, component),
                responseSeconds: Parameter(component, "responseSeconds", 0.5),
                noiseSigma: Parameter(component, "lightNoise", 200),
                fullScale: Parameter(component, "fullScale", 100000),
                seed: (ulong)Parameter(component, "seed", 20260101))
            {
                Id = component.Id,
                ExposeQualityPoint = Parameter(component, "exposeQualityPoint", 0) != 0,
            }, new DeviceTypeSpec
            {
                DisplayName = "光照传感器",
                ShortName = "ls",
                Category = "传感器",
                // 接线端子：对端是过程对象或另一种设备，方向由端口自身声明决定。
                Wires =
                [
                    new DeviceWireDescriptor("GreenhouseProcess", "light", "light"),
                ],
                Manufacturer = "SimYard 虚拟仪表",
                Model = "LS-301",
                Parameters =
                [
                    DeviceParameter.Number("sampleSeconds", "采样周期", 1, "s", 0.1),
                    DeviceParameter.Number("responseSeconds", "响应时间", 0.5, "s", 0.1),
                    DeviceParameter.Number("lightNoise", "噪声标准差", 200, "lx", 0),
                    DeviceParameter.Number("fullScale", "量程上限", 100000, "lx", 1),
                    DeviceParameter.Number("seed", "随机种子", 20260101, "", 1),
                    DeviceParameter.Choice("exposeQualityPoint", "质量寄存器", ["0", "1"], 0,
                        "是否把质量做成独立数值点，好让寄存器客户端识别停测"),
                ],
            });

        builder.Register("Co2Sensor", (template, component) => new Co2Sensor(
                sampleSeconds: SamplePeriod(template, component),
                responseSeconds: Parameter(component, "responseSeconds", 5),
                noiseSigma: Parameter(component, "co2Noise", 5),
                fullScale: Parameter(component, "fullScale", 5000),
                seed: (ulong)Parameter(component, "seed", 20260101))
            {
                Id = component.Id,
                ExposeQualityPoint = Parameter(component, "exposeQualityPoint", 0) != 0,
            }, new DeviceTypeSpec
            {
                DisplayName = "二氧化碳传感器",
                ShortName = "co2",
                Category = "传感器",
                // 接线端子：对端是过程对象或另一种设备，方向由端口自身声明决定。
                Wires =
                [
                    new DeviceWireDescriptor("GreenhouseProcess", "co2", "co2"),
                ],
                Manufacturer = "SimYard 虚拟仪表",
                Model = "CO2-410",
                Parameters =
                [
                    DeviceParameter.Number("sampleSeconds", "采样周期", 2, "s", 0.1),
                    DeviceParameter.Number("responseSeconds", "响应时间", 5, "s", 0.1),
                    DeviceParameter.Number("co2Noise", "噪声标准差", 5, "ppm", 0),
                    DeviceParameter.Number("fullScale", "量程上限", 5000, "ppm", 1),
                    DeviceParameter.Number("seed", "随机种子", 20260101, "", 1),
                    DeviceParameter.Choice("exposeQualityPoint", "质量寄存器", ["0", "1"], 0,
                        "是否把质量做成独立数值点，好让寄存器客户端识别停测"),
                ],
            });

        builder.Register("Fan", (_, component) => new Fan(rampSeconds: Parameter(component, "rampSeconds", 5.0))
        {
            Id = component.Id,
        }, new DeviceTypeSpec
        {
            DisplayName = "风机",
            ShortName = "fan",
            Category = "执行器",
            // 接线端子：对端是过程对象或另一种设备，方向由端口自身声明决定。
            Wires =
            [
                new DeviceWireDescriptor("GreenhouseProcess", "fanSpeed", "speed"),
            ],
            Manufacturer = "SimYard 虚拟仪表",
            Model = "FN-501",
            Parameters =
            [
                DeviceParameter.Number("rampSeconds", "转速爬升时间", 5, "s", 0.1),
            ],
        });

        builder.Register("Heater", (template, component) => new Heater(
                rampSeconds: Parameter(component, "rampSeconds", 10.0),
                ratedPower: RatedPower(template, component, "heaterPower", "heaterRatedPower", 800))
            {
                Id = component.Id,
            }, new DeviceTypeSpec
        {
            DisplayName = "加热器",
            ShortName = "ht",
            Category = "执行器",
            // 接线端子：对端是过程对象或另一种设备，方向由端口自身声明决定。
            Wires =
            [
                new DeviceWireDescriptor("GreenhouseProcess", "heaterPower", "power"),
            ],
            Manufacturer = "SimYard 虚拟仪表",
            Model = "HT-502",
            Parameters =
            [
                DeviceParameter.Number("rampSeconds", "功率跟随时间", 10, "s", 0.1),
                DeviceParameter.Number("ratedPower", "额定功率", 800, "W", 1),
            ],
        });

        builder.Register("Shade", (_, component) => new Shade(travelSeconds: Parameter(component, "travelSeconds", 30.0))
        {
            Id = component.Id,
        }, new DeviceTypeSpec
        {
            DisplayName = "遮阳帘",
            ShortName = "sh",
            Category = "执行器",
            // 接线端子：对端是过程对象或另一种设备，方向由端口自身声明决定。
            Wires =
            [
                new DeviceWireDescriptor("GreenhouseProcess", "shade", "position"),
            ],
            Manufacturer = "SimYard 虚拟仪表",
            Model = "SH-503",
            Parameters =
            [
                DeviceParameter.Number("travelSeconds", "行程时间", 30, "s", 0.1),
            ],
        });

        builder.Register("SprayValve", (_, component) => new SprayValve { Id = component.Id },
            new DeviceTypeSpec
            {
                DisplayName = "喷淋阀",
                ShortName = "sv",
                Category = "执行器",
                // 接线端子：对端是过程对象或另一种设备，方向由端口自身声明决定。
                Wires =
                [
                    new DeviceWireDescriptor("GreenhouseProcess", "irrigation", "flow"),
                ],
                Manufacturer = "SimYard 虚拟仪表",
                Model = "SV-504",
            });

        builder.Register("GrowLight", (template, component) => new GrowLight
        {
            Id = component.Id,
            RatedPower = RatedPower(template, component, "growLight", "growLightPower", ushort.MaxValue),
        }, new DeviceTypeSpec
        {
            DisplayName = "补光灯",
            ShortName = "gl",
            Category = "执行器",
            // 接线端子：对端是过程对象或另一种设备，方向由端口自身声明决定。
            Wires =
            [
                new DeviceWireDescriptor("GreenhouseProcess", "growLight", "power"),
            ],
            Manufacturer = "SimYard 虚拟仪表",
            Model = "GL-505",
            Parameters =
            [
                DeviceParameter.Number("ratedPower", "额定功率", 65535, "W", 1),
            ],
        });

        return builder;
    }

    /// <summary>
    /// 类型名改名对照。旧名不再注册，存量模板与课次快照里的旧名字由启动时的订正改过来。
    /// </summary>
    /// <remarks>
    /// 组件类型名是模板 JSON 的一部分：改了名，库里存着旧名字的模板与课次快照就构建不了。
    /// 与其留着旧名当别名（名字统一了却挂着旧尾巴），不如把存量数据一并改过来。
    /// </remarks>
    public static IReadOnlyList<(string OldType, string NewType)> TypeRenames { get; } =
    [
        ("IrrigationValve", "SprayValve"),
    ];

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
            new ComponentTemplate { Id = "valve", Type = "SprayValve" },
            new ComponentTemplate { Id = "lamp", Type = "GrowLight" },
            new ComponentTemplate { Id = "lux", Type = "LightSensor" },
            new ComponentTemplate { Id = "co2", Type = "Co2Sensor" },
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
            new ConnectionTemplate { From = "env.light", To = "lux.light" },
            new ConnectionTemplate { From = "env.co2", To = "co2.co2" },
        ],
        Bindings =
        [
            new BindingTemplate { Component = "th", Tag = "temperature", Area = "holding", Address = 0 },
            new BindingTemplate { Component = "th", Tag = "humidity", Area = "holding", Address = 1 },
            new BindingTemplate { Component = "fan", Tag = "speedSetpoint", Area = "holding", Address = 2 },
            new BindingTemplate { Component = "fan", Tag = "speedActual", Area = "holding", Address = 3 },
            new BindingTemplate { Component = "fan", Tag = "run", Area = "coil", Address = 0 },
            // 光照是 uint32，占两个字：40005 与 40006；二氧化碳是 uint16，接 40007。
            new BindingTemplate { Component = "lux", Tag = "light", Area = "holding", Address = 4 },
            new BindingTemplate { Component = "co2", Tag = "co2", Area = "holding", Address = 6 },
        ],
    };

    private static double Parameter(ComponentTemplate component, string name, double fallback)
    {
        double value = component.Parameters.GetValueOrDefault(name, fallback);
        bool valid = name switch
        {
            "initialTemperature" or "overheatCelsius" => value is >= -40 and <= 80,
            "calibration" or "temperatureCalibration" => value is >= -120 and <= 120,
            "humidityCalibration" => value is >= -100 and <= 100,
            "outdoorFraction" or "fanFraction" => value is >= 0 and <= 1,
            "rampSeconds" or "travelSeconds" or "thermalCapacity" or "referenceLight" or "responseSeconds"
                or "photosynthesisCutoff" => value > 0,
            "ratedPower" or "heaterRatedPower" or "growLightPower" => value is > 0 and <= ushort.MaxValue,
            "fullScale" => value is > 0,
            "shadeBlockingRatio" or "solarToSensibleRatio" => value is >= 0 and <= 1,
            "seed" => value is >= 0 and <= 9007199254740991 && value == Math.Truncate(value),
            _ => value >= 0,
        };
        return valid ? value : throw new SceneValidationException($"组件 {component.Id} 的 {name} 超出有效范围。");
    }

    private static TemperatureProbe BuildProbe(SceneTemplate template, ComponentTemplate component)
    {
        int steps = (int)Math.Round(SamplePeriod(template, component) / template.StepSeconds);
        double phase = Parameter(component, "phaseSteps", 0);
        if (phase >= steps || phase != Math.Truncate(phase))
        {
            throw new SceneValidationException($"组件 {component.Id} 的 phaseSteps 必须是采样周期内的整数步。");
        }

        double outdoor = Parameter(component, "outdoorFraction", 0);
        double fan = Parameter(component, "fanFraction", 0);
        if (outdoor + fan > 1)
        {
            throw new SceneValidationException($"组件 {component.Id} 的混风比例之和不能超过 1。");
        }

        return new TemperatureProbe
        {
            Id = component.Id,
            SampleSteps = steps,
            PhaseSteps = (int)phase,
            ResponseSeconds = Parameter(component, "responseSeconds", 3),
            OutdoorFraction = outdoor,
            FanFraction = fan,
            SolarRise = Parameter(component, "solarRise", 0),
            Calibration = Parameter(component, "calibration", 0),
            NoiseSigma = Parameter(component, "temperatureNoise", 0.03),
            Seed = (ulong)Parameter(component, "seed", 20260101),
            ExposeQualityPoint = Parameter(component, "exposeQualityPoint", 0) != 0,
            OverheatCelsius = component.Parameters.ContainsKey("overheatCelsius")
                ? Parameter(component, "overheatCelsius", 0) : null,
        };
    }

    private static double SamplePeriod(SceneTemplate template, ComponentTemplate component)
    {
        double period = Parameter(component, "sampleSeconds", 1.0);
        double steps = period / template.StepSeconds;
        if (Math.Round(steps) is < 1 or > int.MaxValue || Math.Abs(steps - Math.Round(steps)) > 1e-8)
        {
            throw new SceneValidationException($"组件 {component.Id} 的 sampleSeconds 必须为步长的正整数倍。");
        }

        return period;
    }

    // 旧模板可在过程组件上设置额定功率；沿真实连线映射到设备，避免“参数保存却不生效”。
    private static double RatedPower(SceneTemplate template, ComponentTemplate device,
        string input, string legacyName, double fallback)
    {
        double? rating = device.Parameters.ContainsKey("ratedPower") ? Parameter(device, "ratedPower", fallback) : null;
        foreach (ComponentTemplate process in template.Components)
        {
            if (!process.Type.Equals("GreenhouseProcess", StringComparison.OrdinalIgnoreCase)
                || !process.Parameters.ContainsKey(legacyName)
                || !template.Connections.Any(c => c.From == $"{device.Id}.power" && c.To == $"{process.Id}.{input}"))
            {
                continue;
            }

            double legacy = Parameter(process, legacyName, fallback);
            if (rating.HasValue && rating.Value != legacy)
            {
                throw new SceneValidationException($"组件 {device.Id} 的额定功率与 {process.Id}.{legacyName} 冲突。");
            }

            rating = legacy;
        }

        return rating ?? fallback;
    }

    private static OutdoorConditions BuildOutdoor(SceneTemplate template)
    {
        OutdoorTemplate outdoor = template.Outdoor;
        if (outdoor is null || !(string.Equals(outdoor.Mode, "constant", StringComparison.OrdinalIgnoreCase)
            || string.Equals(outdoor.Mode, "diurnal", StringComparison.OrdinalIgnoreCase))
            || !double.IsFinite(outdoor.Temperature) || !double.IsFinite(outdoor.MeanTemperature)
            || !double.IsFinite(outdoor.Humidity) || outdoor.Humidity is < 0 or > 100
            || !double.IsFinite(outdoor.Co2) || outdoor.Co2 < 0
            || !double.IsFinite(outdoor.Light) || outdoor.Light < 0
            || !double.IsFinite(outdoor.PeakLight) || outdoor.PeakLight < 0
            || !double.IsFinite(outdoor.TemperatureAmplitude) || outdoor.TemperatureAmplitude < 0)
        {
            throw new SceneValidationException("outdoor 模式或室外条件无效。");
        }

        return new OutdoorConditions
        {
            Mode = outdoor.Mode,
            Temperature = outdoor.Temperature,
            Light = outdoor.Light,
            Humidity = outdoor.Humidity,
            Co2 = outdoor.Co2,
            MeanTemperature = outdoor.MeanTemperature,
            TemperatureAmplitude = outdoor.TemperatureAmplitude,
            PeakLight = outdoor.PeakLight,
        };
    }

    private static StepWindow? Window(SceneTemplate template, ComponentTemplate component, string startKey, string endKey)
    {
        if (!component.Parameters.ContainsKey(startKey) && !component.Parameters.ContainsKey(endKey))
        {
            return null;
        }

        long ToStep(string name)
        {
            double steps = Parameter(component, name, 0) / template.StepSeconds;
            if (Math.Round(steps) is < 1 or > int.MaxValue || Math.Abs(steps - Math.Round(steps)) > 1e-8)
            {
                throw new SceneValidationException($"组件 {component.Id} 的 {name} 必须为步长的正整数倍。");
            }

            return (long)Math.Round(steps);
        }

        StepWindow window = new(ToStep(startKey), ToStep(endKey));
        if (window.End <= window.Start)
        {
            throw new SceneValidationException($"组件 {component.Id} 的 {endKey} 必须晚于 {startKey}。");
        }

        return window;
    }

    private static GreenhouseParameters BuildParameters(SceneTemplate template, ComponentTemplate component)
    {
        var defaults = new GreenhouseParameters();
        StepWindow? pulse = Window(template, component, "heatStartSeconds", "heatEndSeconds");
        double watts = Parameter(component, "pulseWatts", 0);
        if (pulse.HasValue != (watts > 0))
        {
            throw new SceneValidationException($"组件 {component.Id} 必须同时配置正值 pulseWatts 和有效加热时间窗。");
        }

        return new GreenhouseParameters
        {
            InitialTemperature = component.Parameters.ContainsKey("initialTemperature")
                ? Parameter(component, "initialTemperature", 0) : null,
            NeighborConductance = Parameter(component, "neighborConductance", defaults.NeighborConductance),
            HeatWindow = pulse,
            PulseWatts = watts,
            ThermalCapacity = Parameter(component, "thermalCapacity", defaults.ThermalCapacity),
            EnvelopeLoss = Parameter(component, "envelopeLoss", defaults.EnvelopeLoss),
            FloorArea = Parameter(component, "floorArea", defaults.FloorArea),
            SolarToSensibleRatio = Parameter(component, "solarToSensibleRatio", defaults.SolarToSensibleRatio),
            ShadeBlockingRatio = Parameter(component, "shadeBlockingRatio", defaults.ShadeBlockingRatio),
            HeaterRatedPower = Parameter(component, "heaterRatedPower", defaults.HeaterRatedPower),
            GrowLightPower = Parameter(component, "growLightPower", defaults.GrowLightPower),
            GrowLightLuxPerWatt = Parameter(component, "growLightLuxPerWatt", defaults.GrowLightLuxPerWatt),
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
