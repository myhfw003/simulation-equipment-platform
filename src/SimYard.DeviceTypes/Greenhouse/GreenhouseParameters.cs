namespace SimYard.DeviceTypes.Greenhouse;

/// <summary>
/// 温室过程模型的参数默认值。
/// </summary>
/// <remarks>
/// 模型按「教学用小型温室箱」标定：热时间常数在分钟级，45 分钟课堂内能观察到完整过程。
/// 真实温室的时间常数是小时级，照搬会导致 1 倍速下看不出变化。
/// 数值与推导见 <c>docs/01-需求规格.md</c> §7.2。
/// </remarks>
public sealed record GreenhouseParameters
{
    /// <summary>初始室温（℃）；未指定时沿用原场景，从室外温度起步。</summary>
    public double? InitialTemperature { get; init; }

    /// <summary>每个相邻温区的传热系数（W/K），单温室默认为零。</summary>
    public double NeighborConductance { get; init; }

    /// <summary>可选的局部附加热源，时间窗取完整仿真步。</summary>
    public StepWindow? HeatWindow { get; init; }

    /// <summary>热源开启时的输入功率（W）。</summary>
    public double PulseWatts { get; init; }

    /// <summary>有效热容（J/K）。</summary>
    public double ThermalCapacity { get; init; } = 1.5e4;

    /// <summary>围护结构散热系数（W/K）。</summary>
    public double EnvelopeLoss { get; init; } = 50;

    /// <summary>采光面积（m²）。</summary>
    public double FloorArea { get; init; } = 2;

    /// <summary>光能转为显热的比例。</summary>
    public double SolarToSensibleRatio { get; init; } = 0.5;

    /// <summary>遮阳帘满遮时的遮光比例。</summary>
    public double ShadeBlockingRatio { get; init; } = 0.8;

    /// <summary>加热器额定功率（W）。</summary>
    public double HeaterRatedPower { get; init; } = 800;

    /// <summary>补光灯功率（W）。</summary>
    public double GrowLightPower { get; init; } = 200;

    /// <summary>补光灯每瓦产生的光照（lux/W）。</summary>
    public double GrowLightLuxPerWatt { get; init; } = 100;

    /// <summary>风机满速时的换热系数（W/K）。</summary>
    public double FanHeatTransfer { get; init; } = 60;

    /// <summary>喷淋的蒸发降温（W）。</summary>
    public double EvaporativeCooling { get; init; } = 150;

    /// <summary>光照归一化基准（lux）。</summary>
    public double ReferenceLight { get; init; } = 100000;

    /// <summary>蒸腾导致的湿度上升系数（1/s）。</summary>
    public double TranspirationCoefficient { get; init; } = 0.02;

    /// <summary>喷淋导致的湿度上升系数（1/s）。</summary>
    public double IrrigationCoefficient { get; init; } = 0.1;

    /// <summary>湿度自然散失系数（1/s）。</summary>
    public double HumidityNaturalLoss { get; init; } = 0.00083;

    /// <summary>通风导致的湿度交换系数（1/s，满风速）。</summary>
    public double HumidityVentilation { get; init; } = 0.0074;

    /// <summary>光合作用消耗 CO₂ 的速率（ppm/s，满光照）。</summary>
    public double PhotosynthesisRate { get; init; } = 0.33;

    /// <summary>呼吸作用产生 CO₂ 的速率（ppm/s）。</summary>
    public double RespirationRate { get; init; } = 0.03;

    /// <summary>CO₂ 自然交换系数（1/s）。</summary>
    public double Co2NaturalExchange { get; init; } = 0.0005;

    /// <summary>光合作用停止的 CO₂ 浓度阈值（ppm）。</summary>
    public double PhotosynthesisCutoff { get; init; } = 150;
}

/// <summary>以已完成步数为坐标的仿真时间窗，左闭右开。</summary>
public readonly record struct StepWindow(long Start, long End)
{
    public bool Contains(long step) => step >= Start && step < End;
}
