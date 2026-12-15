namespace SimYard.Scenes;

public static partial class GreenhouseTemplate
{
    /// <summary>热实验判据：临窗探头首个不低于此值的有效采样（℃）。</summary>
    public const double OverheatThresholdCelsius = 35;

    /// <summary>在 A 版接线上加入临窗温区的局部热源和近风口探头的测量中断。</summary>
    /// <remarks>本例只配置扰动与连线，不预填实验结果。复盘时刻以运行中组件实际报告的事件为准。</remarks>
    public static SceneTemplate CreateHeatLesson(string? name = null)
    {
        SceneTemplate template = CreateTeachingLesson(name ?? "温室实训：超温与测量中断");
        ComponentTemplate centre = template.Components.Single(c => c.Id == "env");
        ComponentTemplate vent = template.Components.Single(c => c.Id == "th2");
        ComponentTemplate window = template.Components.Single(c => c.Id == "th3");

        // 临窗温区体积约为中央的 8%，无扰动时两区升温速率相同。局部加热经区间传热影响中央。
        centre.Parameters["neighborConductance"] = 12;
        template.Components.Add(new ComponentTemplate
        {
            Id = "window", Type = "GreenhouseProcess",
            Parameters =
            {
                ["initialTemperature"] = 30, ["thermalCapacity"] = 1200,
                ["floorArea"] = 0.16, ["envelopeLoss"] = 4, ["fanHeatTransfer"] = 4.8,
                ["neighborConductance"] = 12, ["pulseWatts"] = 750,
                ["heatStartSeconds"] = 30, ["heatEndSeconds"] = 90,
            },
        });
        int inlet = template.Connections.FindIndex(c => c.To == "th3.temperature");
        if (inlet < 0)
        {
            // 底座模板必须把 th3 接在温室过程上；接不上就报清楚，不要让下标 -1 变成
            // 一个看不懂的 ArgumentOutOfRangeException。
            throw new SceneValidationException("升温课底座缺少 th3.temperature 的连线。");
        }

        template.Connections[inlet] = new() { From = "window.temperature", To = "th3.temperature" };
        template.Connections.Add(new() { From = "env.temperature", To = "window.westTemperature" });
        template.Connections.Add(new() { From = "window.temperature", To = "env.eastTemperature" });
        template.Connections.Add(new() { From = "fan.speed", To = "window.fanSpeed" });
        template.Connections.Add(new() { From = "window.heatActive", To = "th3.heatActive" });
        window.Parameters["overheatCelsius"] = OverheatThresholdCelsius;

        // 近风口探头在 45~65 秒停测。故障由内核统一施加，与设备类型无关：
        // 换一种传感器（pH、压力）声明同样的故障即可，行为完全一致。
        vent.Parameters["exposeQualityPoint"] = 1;
        template.Faults.Add(new()
        {
            Component = "th2", Tag = "temperature", Kind = "offline",
            StartSeconds = 45, EndSeconds = 65,
        });
        template.Bindings.Add(new() { Component = "th2", Tag = "quality", Address = 6 });
        return template;
    }

    /// <summary>检查示例快照是否保留热源、越阈和停测的结构特征，不验证接线和参数值。</summary>
    /// <remarks>自定义场景也可复用这些组件。宿主选择实验规则应依据发布时登记的类型，不靠此检查推断。</remarks>
    public static bool IsHeatLesson(SceneTemplate template) =>
        template.Components.Any(c => c.Id == "window" && c.Parameters.ContainsKey("pulseWatts"))
        && template.Components.Any(c => c.Id == "th3" && c.Parameters.ContainsKey("overheatCelsius"))
        && template.Faults.Any(f => f.Component == "th2" && f.Tag == "temperature")
        && template.Bindings.Any(b => b.Component == "th2" && b.Tag == "quality");
}
