namespace SimYard.DeviceTypes.Greenhouse;

/// <summary>室外条件。场景模板可在「恒定」与「日变化」两种模式间选择。</summary>
public sealed record OutdoorConditions
{
    /// <summary>模式：<c>constant</c> 恒定，<c>diurnal</c> 日变化。</summary>
    public string Mode { get; init; } = "constant";

    /// <summary>室外温度（℃，恒定模式）。</summary>
    public double Temperature { get; init; } = 20;

    /// <summary>室外光照（lux，恒定模式）。</summary>
    public double Light { get; init; } = 60000;

    /// <summary>室外相对湿度（%）。</summary>
    public double Humidity { get; init; } = 60;

    /// <summary>室外 CO₂ 浓度（ppm）。</summary>
    public double Co2 { get; init; } = 420;

    /// <summary>日均温度（℃，日变化模式）。</summary>
    public double MeanTemperature { get; init; } = 18;

    /// <summary>日温度波动幅度（℃，日变化模式）。</summary>
    public double TemperatureAmplitude { get; init; } = 8;

    /// <summary>正午峰值光照（lux，日变化模式）。</summary>
    public double PeakLight { get; init; } = 80000;
}
