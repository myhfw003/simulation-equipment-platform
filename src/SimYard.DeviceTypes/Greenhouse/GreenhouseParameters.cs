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

/// <summary>室外条件。场景模板可在「恒定」与「日变化」两种模式间选择。</summary>
public sealed record OutdoorConditions
{
    /// <summary>室外温度（℃）。</summary>
    public double Temperature { get; init; } = 20;

    /// <summary>室外光照（lux）。</summary>
    public double Light { get; init; } = 60000;

    /// <summary>室外相对湿度（%）。</summary>
    public double Humidity { get; init; } = 60;

    /// <summary>室外 CO₂ 浓度（ppm）。</summary>
    public double Co2 { get; init; } = 420;
}
