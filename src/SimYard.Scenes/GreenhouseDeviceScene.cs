namespace SimYard.Scenes;

/// <summary>
/// 温室设备场景的骨架：一个温室过程加若干执行器，设备由分配结果填进来。
/// </summary>
/// <remarks>
/// 与 <see cref="GreenhouseTemplate.CreateDefault"/> 的过程与执行器保持一致：
/// 同样 的物理参数与执行器配置，学生拿到的场景与既有温室课次手感相同。
/// </remarks>
public static class GreenhouseDeviceScene
{
    /// <summary>造一个设备场景骨架。</summary>
    /// <param name="name">场景名称。</param>
    public static DeviceSceneSpec Create(string name = "温室设备实验场景") => new()
    {
        Name = name,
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
        ProcessType = "GreenhouseProcess",
        ProcessParameters = new Dictionary<string, double>
        {
            ["initialTemperature"] = 30,
            ["thermalCapacity"] = 13500,
            ["envelopeLoss"] = 50,
            ["floorArea"] = 1.6,
            ["neighborConductance"] = 15,
        },
        Actuators =
        [
            new DeviceSceneActuator("Fan", 1, new Dictionary<string, double> { ["rampSeconds"] = 5 }),
            new DeviceSceneActuator("Heater", 1, new Dictionary<string, double>
            {
                ["rampSeconds"] = 10,
                ["ratedPower"] = 800,
            }),
            new DeviceSceneActuator("Shade", 1, new Dictionary<string, double> { ["travelSeconds"] = 30 }),
            new DeviceSceneActuator("SprayValve"),
            new DeviceSceneActuator("GrowLight"),
        ],
    };
}
