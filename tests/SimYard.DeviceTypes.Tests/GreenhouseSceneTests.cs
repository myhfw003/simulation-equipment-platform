using SimYard.Core;
using SimYard.Core.Engine;
using SimYard.DeviceTypes.Greenhouse;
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
                "HoldingRegister:40005",
                "HoldingRegister:40007",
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

        GreenhouseProcess firstProcess = first.Engine.Components.OfType<GreenhouseProcess>().Single();
        GreenhouseProcess secondProcess = second.Engine.Components.OfType<GreenhouseProcess>().Single();

        for (int step = 0; step < 10000; step++)
        {
            if (step is 3700 or 6000)
            {
                TagWriteCommand command = new("fan", "run", step == 3700 ? 1 : 0, "replay");
                first.Engine.EnqueueWrite(command);
                second.Engine.EnqueueWrite(command);
            }

            first.Engine.Advance();
            second.Engine.Advance();
            Assert.Equal(first.Engine.SimTime, second.Engine.SimTime);
            AssertBits(firstProcess.Temperature, secondProcess.Temperature);
            AssertBits(firstProcess.Humidity, secondProcess.Humidity);
            AssertBits(firstProcess.Co2, secondProcess.Co2);
            AssertBits(firstProcess.Light, secondProcess.Light);

            IReadOnlyList<TagState> a = first.Engine.Snapshot();
            IReadOnlyList<TagState> b = second.Engine.Snapshot();
            Assert.Equal(a.Count, b.Count);
            for (int i = 0; i < a.Count; i++)
            {
                Assert.Equal(a[i].ComponentId, b[i].ComponentId);
                Assert.Equal(a[i].TagName, b[i].TagName);
                Assert.Equal(a[i].Quality, b[i].Quality);
                Assert.Equal(a[i].Timestamp, b[i].Timestamp);
                AssertBits(a[i].Value, b[i].Value);
            }
        }

        static void AssertBits(double a, double b) =>
            Assert.Equal(BitConverter.DoubleToInt64Bits(a), BitConverter.DoubleToInt64Bits(b));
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

    [Fact]
    public void 首次有效采样前不可把零值标为正常()
    {
        SimulationEngine engine = Build().Engine;
        Assert.All(engine.Snapshot("th"), state => Assert.Equal(TagQuality.Uncertain, state.Quality));
        engine.Advance(9);
        Assert.All(engine.Snapshot("th"), state => Assert.Equal(TagQuality.Uncertain, state.Quality));
        engine.Advance();
        Assert.All(engine.Snapshot("th"), state =>
        {
            Assert.Equal(TagQuality.Good, state.Quality);
            Assert.True(state.Value > 0);
        });
    }

    [Fact]
    public void 每步采样也须等到首次信号发布()
    {
        SceneTemplate template = GreenhouseTemplate.CreateDefault();
        template.Components.Single(c => c.Id == "th").Parameters["sampleSeconds"] = template.StepSeconds;
        SimulationEngine engine = GreenhouseTemplate.CreateBuilder().Build(template).Engine;
        engine.Advance();
        Assert.All(engine.Snapshot("th"), state => Assert.Equal(TagQuality.Uncertain, state.Quality));
        engine.Advance();
        Assert.All(engine.Snapshot("th"), state => Assert.Equal(TagQuality.Good, state.Quality));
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
