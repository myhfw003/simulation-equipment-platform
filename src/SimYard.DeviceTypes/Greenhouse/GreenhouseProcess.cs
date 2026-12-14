using SimYard.Core;
using SimYard.Core.Components;

namespace SimYard.DeviceTypes.Greenhouse;

/// <summary>
/// 温室环境的过程模型：温度、湿度、光照、CO₂ 四个状态量。
/// </summary>
/// <remarks>
/// <para>模型按「教学用小型温室箱」标定，时间常数在分钟级，45 分钟课堂内能观察到完整过程。</para>
/// <para>数值与推导见 <c>docs/01-需求规格.md</c> §7.2。</para>
/// </remarks>
public sealed class GreenhouseProcess : IComponent
{
    private readonly GreenhouseParameters _parameters;
    private readonly OutdoorConditions _outdoor;

    private IComponentContext _context = null!;
    private double _temperature;
    private double _lastPublishedTemperature;
    private double _humidity;
    private double _co2;
    private double _dTemperature;
    private double _dHumidity;
    private double _dCo2;
    private double _lightIn;

    /// <summary>创建温室过程模型。</summary>
    public GreenhouseProcess(GreenhouseParameters? parameters = null, OutdoorConditions? outdoor = null)
    {
        _parameters = parameters ?? new GreenhouseParameters();
        _outdoor = outdoor ?? new OutdoorConditions();
    }

    /// <inheritdoc />
    public string Id { get; init; } = "env";

    /// <inheritdoc />
    public IReadOnlyList<Port> Ports { get; } =
    [
        new("fanSpeed", PortDirection.In, PortKind.Analog),
        new("heaterPower", PortDirection.In, PortKind.Analog),
        new("shade", PortDirection.In, PortKind.Analog),
        new("irrigation", PortDirection.In, PortKind.Digital),
        new("growLight", PortDirection.In, PortKind.Analog),
        new("westTemperature", PortDirection.In, PortKind.Analog),
        new("eastTemperature", PortDirection.In, PortKind.Analog),
        new("outdoorTemperature", PortDirection.Out, PortKind.Analog),
        new("heatActive", PortDirection.Out, PortKind.Digital),
        new("temperature", PortDirection.Out, PortKind.Analog),
        new("humidity", PortDirection.Out, PortKind.Analog),
        new("co2", PortDirection.Out, PortKind.Analog),
        new("light", PortDirection.Out, PortKind.Analog),
    ];

    /// <summary>当前室内温度（℃）。</summary>
    public double Temperature => _temperature;

    /// <summary>当前室内相对湿度（%）。</summary>
    public double Humidity => _humidity;

    /// <summary>当前室内 CO₂ 浓度（ppm）。</summary>
    public double Co2 => _co2;

    /// <summary>当前室内光照（lux）。</summary>
    public double Light => _lightIn;

    /// <inheritdoc />
    public void Initialize(IComponentContext context)
    {
        _context = context;
        _temperature = _parameters.InitialTemperature ?? _outdoor.Temperature;
        _lastPublishedTemperature = _temperature;
        _humidity = _outdoor.Humidity;
        _co2 = _outdoor.Co2;
    }

    /// <inheritdoc />
    public void ComputeOutputs(double dt)
    {
        var fanSpeed = Math.Clamp(Read("fanSpeed") / 100.0, 0, 1);
        var heaterPower = Math.Max(0, Read("heaterPower"));
        var shade = Math.Clamp(Read("shade") / 100.0, 0, 1);
        var irrigation = Read("irrigation");
        var growLight = Math.Max(0, Read("growLight"));

        var (outdoorTemperature, outdoorLight, outdoorHumidity, outdoorCo2) = OutdoorNow();

        // 屋顶进光（受遮阳帘影响）与补光灯照射到的植物冠层光照分开算：
        // 前者决定太阳得热，后者决定蒸腾与光合。
        var roofLight = outdoorLight * (1 - (_parameters.ShadeBlockingRatio * shade));
        _lightIn = roofLight + (growLight * _parameters.GrowLightLuxPerWatt);

        // 温度：太阳得热 + 加热 + 补光灯折算 − 围护散热 − 通风散热 − 蒸发降温
        var solar = _parameters.SolarToSensibleRatio
            * _parameters.FloorArea
            * (outdoorLight / 100.0)
            * (1 - (_parameters.ShadeBlockingRatio * shade));
        var loss = (_parameters.EnvelopeLoss + (_parameters.FanHeatTransfer * fanSpeed))
            * (_temperature - outdoorTemperature);
        var evaporative = _parameters.EvaporativeCooling * irrigation;

        // 邻区取上一轮发布值，本区也取同一轮，双向等传热系数时净交换热量为零。
        double exchange = _parameters.NeighborConductance == 0 ? 0
            : NeighborHeat("westTemperature") + NeighborHeat("eastTemperature");
        if (_parameters.HeatWindow is StepWindow window)
        {
            // 在 [t,t+dt) 按起点状态积分；提交给下游的是 t+dt 时刻的热源状态。
            long step = _context.StepCount;
            if (window.Contains(step))
            {
                heaterPower += _parameters.PulseWatts;
            }

            _context.WriteOutput("heatActive", window.Contains(step + 1) ? 1 : 0);
        }

        _dTemperature = (solar + heaterPower + (0.5 * growLight) - loss - evaporative + exchange)
            / _parameters.ThermalCapacity;

        // 湿度：蒸腾 + 喷淋 − 自然散失 − 通风交换
        var transpiration = _parameters.TranspirationCoefficient * (_lightIn / _parameters.ReferenceLight);
        var irrigationGain = _parameters.IrrigationCoefficient * irrigation;
        var humidityLoss = (_parameters.HumidityNaturalLoss + (_parameters.HumidityVentilation * fanSpeed))
            * (_humidity - outdoorHumidity);

        _dHumidity = ((transpiration + irrigationGain) * (1 - (_humidity / 100.0))) - humidityLoss;

        // CO₂：光合消耗（随浓度饱和）+ 呼吸产生 + 自然与通风交换
        var photosynthesis = _parameters.PhotosynthesisRate
            * (_lightIn / _parameters.ReferenceLight)
            * Math.Max(0, _co2 - _parameters.PhotosynthesisCutoff)
            / (_co2 + _parameters.PhotosynthesisCutoff);
        var co2Exchange = (_parameters.Co2NaturalExchange + (_parameters.HumidityVentilation * fanSpeed))
            * (outdoorCo2 - _co2);

        _dCo2 = -photosynthesis + _parameters.RespirationRate + co2Exchange;

        _lastPublishedTemperature = _temperature;
        _context.WriteOutput("outdoorTemperature", outdoorTemperature);
        _context.WriteOutput("temperature", _temperature);
        _context.WriteOutput("humidity", _humidity);
        _context.WriteOutput("co2", _co2);
        _context.WriteOutput("light", _lightIn);
    }

    /// <inheritdoc />
    public void ApplyState(double dt)
    {
        _temperature += _dTemperature * dt;
        _humidity += _dHumidity * dt;
        _co2 += _dCo2 * dt;
    }

    private double NeighborHeat(string portName) =>
        _context.Inputs.TryGetValue(portName, out double other)
            ? _parameters.NeighborConductance * (other - _lastPublishedTemperature)
            : 0;

    private double Read(string portName) =>
        _context.Inputs.TryGetValue(portName, out var value) ? value : 0;

    private (double Temperature, double Light, double Humidity, double Co2) OutdoorNow()
    {
        if (!string.Equals(_outdoor.Mode, "diurnal", StringComparison.OrdinalIgnoreCase))
        {
            return (_outdoor.Temperature, _outdoor.Light, _outdoor.Humidity, _outdoor.Co2);
        }

        var hour = _context.SimTime.Hour
            + (_context.SimTime.Minute / 60.0)
            + (_context.SimTime.Second / 3600.0);

        var temperature = _outdoor.MeanTemperature
            + (_outdoor.TemperatureAmplitude * Math.Sin(2 * Math.PI * (hour - 9) / 24));

        var light = Math.Max(0, _outdoor.PeakLight * Math.Sin(Math.PI * (hour - 6) / 12));

        return (temperature, light, _outdoor.Humidity, _outdoor.Co2);
    }
}
