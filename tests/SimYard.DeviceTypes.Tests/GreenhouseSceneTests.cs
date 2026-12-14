using SimYard.Core.Engine;
using SimYard.Scenes;

namespace SimYard.DeviceTypes.Tests;

/// <summary>温室场景模板与 M0 验收标准的测试。</summary>
public sealed class GreenhouseSceneTests
{
    [Fact]
    public void 默认模板的寄存器地址符合点表()
    {
        var scene = Build();

        var addresses = scene.RegisterBindings
            .OrderBy(binding => binding.Area)
            .ThenBy(binding => binding.StartAddress)
            .Select(binding => $"{binding.Area}:{binding.DisplayAddress}")
            .ToArray();

        Assert.Equal(
            [
                "Coil:1",
                "HoldingRegister:40001",
                "HoldingRegister:40002",
                "HoldingRegister:40003",
                "HoldingRegister:40004",
            ],
            addresses);
    }

    [Fact]
    public void 温度连续变化_没有跳变()
    {
        var scene = Build();
        var samples = SampleTemperature(scene.Engine, seconds: 600);

        var maxJump = 0.0;
        for (var i = 1; i < samples.Count; i++)
        {
            maxJump = Math.Max(maxJump, Math.Abs(samples[i] - samples[i - 1]));
        }

        var rise = samples[^1] - samples[0];

        // 真实模型的最大斜率约 0.04℃/s，采样间隔 1 秒，噪声标准差 0.1℃。
        Assert.True(maxJump <= 1.0, $"相邻采样差值应不超过 1.0℃，实际最大 {maxJump:F2}℃。");
        Assert.True(rise is > 3 and < 15, $"10 分钟升温应在 3~15℃ 之间，实际 {rise:F2}℃。");
    }

    [Fact]
    public void 采样保持_两次采样之间点位不变()
    {
        var scene = Build();

        // 先跑过第一个采样周期，让变送器产生第一个样本。
        scene.Engine.Advance(10);
        scene.Engine.TryGetTagValue("th", "temperature", out var first);

        // 再走半秒，采样周期未到，点位应保持不变。
        scene.Engine.Advance(5);
        scene.Engine.TryGetTagValue("th", "temperature", out var second);

        Assert.Equal(first, second);
    }

    [Fact]
    public void 相同种子与初始条件下_两次运行结果逐位一致()
    {
        var first = Build();
        var second = Build();

        first.Engine.Advance(10000);
        second.Engine.Advance(10000);

        var firstSnapshot = first.Engine.Snapshot();
        var secondSnapshot = second.Engine.Snapshot();

        Assert.Equal(firstSnapshot.Count, secondSnapshot.Count);
        for (var i = 0; i < firstSnapshot.Count; i++)
        {
            Assert.Equal(firstSnapshot[i].ComponentId, secondSnapshot[i].ComponentId);
            Assert.Equal(firstSnapshot[i].TagName, secondSnapshot[i].TagName);
            Assert.Equal(firstSnapshot[i].Value, secondSnapshot[i].Value);
            Assert.Equal(firstSnapshot[i].Timestamp, secondSnapshot[i].Timestamp);
        }
    }

    [Fact]
    public void 场景模板可以存成JSON再读回来()
    {
        var template = GreenhouseTemplate.CreateDefault();
        var json = System.Text.Json.JsonSerializer.Serialize(template, SceneTemplateSerializer.Options);

        var restored = System.Text.Json.JsonSerializer.Deserialize<SceneTemplate>(json, SceneTemplateSerializer.Options);

        Assert.NotNull(restored);
        Assert.Equal(template.Components.Count, restored.Components.Count);
        Assert.Equal(template.Connections.Count, restored.Connections.Count);
        Assert.Equal(template.Bindings.Count, restored.Bindings.Count);

        // 读回来的模板仍能构建出可运行的场景。
        var scene = GreenhouseTemplate.CreateBuilder().Build(restored);
        Assert.NotEmpty(scene.Engine.Components);
    }

    private static BuiltScene Build()
    {
        var template = GreenhouseTemplate.CreateDefault();
        return GreenhouseTemplate.CreateBuilder().Build(template);
    }

    private static List<double> SampleTemperature(SimulationEngine engine, int seconds)
    {
        var samples = new List<double>();
        const int stepsPerSample = 10; // 步长 0.1 秒，1 秒采样一次

        for (var i = 0; i < seconds; i++)
        {
            engine.Advance(stepsPerSample);
            engine.TryGetTagValue("th", "temperature", out var value);
            samples.Add(value);
        }

        return samples;
    }
}
