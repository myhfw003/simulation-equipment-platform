namespace SimYard.Scenes;

public static partial class GreenhouseTemplate
{
    /// <summary>三支探头、一台风机。B 版只交换近风口和临窗温度的寄存器地址，不改变设备身份或物理模型。</summary>
    public static SceneTemplate CreateTeachingLesson(string? name = null, bool swapProbeAddresses = false)
    {
        SceneTemplate template = new()
        {
            Name = name ?? "温室实训：辨认三支探头",
            Components =
            [
                // 从已升温的教学箱开始，使学生能立即观察到通风效果。
                new() { Id = "env", Type = "GreenhouseProcess", Parameters = { ["initialTemperature"] = 30 } },
                new()
                {
                    Id = "th", Type = "TempHumiditySensor",
                    Parameters = { ["sampleSeconds"] = 1, ["temperatureNoise"] = 0.03, ["seed"] = 1501 },
                },
                new() { Id = "fan", Type = "Fan", Parameters = { ["rampSeconds"] = 5 } },
            ],
            Connections =
            [
                new() { From = "env.temperature", To = "th.temperature" },
                new() { From = "env.humidity", To = "th.humidity" },
                new() { From = "fan.speed", To = "env.fanSpeed" },
            ],
            Bindings =
            [
                new() { Component = "th", Tag = "temperature", Address = 0 },
                new() { Component = "th", Tag = "humidity", Address = 1 },
                new() { Component = "fan", Tag = "speedSetpoint", Address = 2 },
                new() { Component = "fan", Tag = "speedActual", Address = 3 },
                new() { Component = "fan", Tag = "run", Area = "coil", Address = 0 },
            ],
        };

        AddProbe(template, "env", "th2", swapProbeAddresses ? 5 : 4, new()
        {
            ["seed"] = 1502, ["responseSeconds"] = 2, ["calibration"] = -0.05,
            ["outdoorFraction"] = 0.10, ["fanFraction"] = 0.28, ["solarRise"] = 0,
        }, fanId: "fan");
        AddProbe(template, "env", "th3", swapProbeAddresses ? 4 : 5, new()
        {
            ["seed"] = 1503, ["responseSeconds"] = 6, ["calibration"] = 0.05,
            ["outdoorFraction"] = 0.01, ["fanFraction"] = 0.02, ["solarRise"] = 1.5,
        }, fanId: "fan");
        return template;
    }

    /// <summary>
    /// 离线建模用只读温感阵列。各温区共享天气且相邻传热，区内按行、列定位。
    /// 不注册到课堂目录，不分配端口或创建 MQTT 会话；规模上限不是在线并发能力。
    /// </summary>
    public static SceneTemplate CreateProbeGrid(int zones = 10, int rows = 10, int columns = 10, string? name = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(zones);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rows);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);
        if ((long)zones * rows > 1000 || zones * rows * (long)columns > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(zones), "离线阵列最多包含 1000 支探头。");
        }

        SceneTemplate template = new() { Name = name ?? $"分区温室：{zones} 区 × {rows} 行 × {columns} 列" };
        for (int zone = 1; zone <= zones; zone++)
        {
            string zoneId = $"zone{zone:D2}";
            double location = (zone - 0.5) / zones;
            template.Components.Add(new ComponentTemplate
            {
                Id = zoneId, Type = "GreenhouseProcess",
                Parameters =
                {
                    ["initialTemperature"] = 27 + 2 * location,
                    ["thermalCapacity"] = 13500 + 3000 * location,
                    ["envelopeLoss"] = zone == 1 || zone == zones ? 65 : 50,
                    ["floorArea"] = 1.6 + 0.8 * location,
                    ["neighborConductance"] = 15,
                },
            });

            if (zone > 1)
            {
                string west = $"zone{zone - 1:D2}";
                template.Connections.Add(new() { From = $"{west}.temperature", To = $"{zoneId}.westTemperature" });
                template.Connections.Add(new() { From = $"{zoneId}.temperature", To = $"{west}.eastTemperature" });
            }

            for (int row = 1; row <= rows; row++)
            {
                for (int col = 1; col <= columns; col++)
                {
                    // 身份、噪声流与校准按物理坐标确定，不依赖生成顺序或寄存器地址。
                    string id = $"z{zone:D2}-r{row:D2}-c{col:D2}";
                    int key = (zone - 1) * 1_000_000 + (row - 1) * 1000 + col;
                    double window = (col - 0.5) / columns;
                    double vent = 1 - (row - 0.5) / rows;
                    AddProbe(template, zoneId, id, template.Bindings.Count, new()
                    {
                        ["row"] = row, ["column"] = col,
                        ["seed"] = 20260101 + key,
                        ["phaseSteps"] = (zone + row + col) % 10,
                        ["calibration"] = (key * 113L % 101 - 50) * 0.002,
                        ["responseSeconds"] = 2 + 4 * window,
                        ["outdoorFraction"] = 0.01 + 0.09 * vent,
                        ["solarRise"] = 1.5 * window,
                    });
                }
            }
        }

        return template;
    }

    private static void AddProbe(SceneTemplate template, string zone, string id, int address,
        Dictionary<string, double> parameters, string? fanId = null)
    {
        parameters["sampleSeconds"] = 1;
        parameters["temperatureNoise"] = 0.03;
        template.Components.Add(new ComponentTemplate { Id = id, Type = "TemperatureProbe", Parameters = parameters });
        template.Connections.Add(new() { From = $"{zone}.temperature", To = $"{id}.temperature" });
        template.Connections.Add(new() { From = $"{zone}.outdoorTemperature", To = $"{id}.outside" });
        template.Connections.Add(new() { From = $"{zone}.light", To = $"{id}.light" });
        if (fanId is not null)
        {
            template.Connections.Add(new() { From = $"{fanId}.speed", To = $"{id}.fanSpeed" });
        }

        template.Bindings.Add(new BindingTemplate { Component = id, Tag = "temperature", Address = address });
    }
}
