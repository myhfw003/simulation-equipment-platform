using System.Text.Json;
using SimYard.Core;
using SimYard.Core.Engine;
using SimYard.DeviceTypes.Greenhouse;
using SimYard.Protocols.Abstractions;
using SimYard.Scenes;

namespace SimYard.DeviceTypes.Tests;

/// <summary>仅离线建模与点表核对，不启动宿主、网络或数据存储。</summary>
public sealed class ProbeGridTests
{
    [Fact]
    public void 千支探头逐个核对坐标身份地址和质量_不是只比较条数()
    {
        SceneTemplate template = GreenhouseTemplate.CreateProbeGrid();
        string json = JsonSerializer.Serialize(template, SceneTemplateSerializer.Options);
        SceneTemplate restored = JsonSerializer.Deserialize<SceneTemplate>(json, SceneTemplateSerializer.Options)!;
        BuiltScene scene = GreenhouseTemplate.CreateBuilder().Build(restored);
        Assert.Equal(10, scene.Engine.Components.OfType<GreenhouseProcess>().Count());
        Assert.Equal(1000, scene.Engine.Components.OfType<TemperatureProbe>().Select(p => p.Seed).Distinct().Count());

        // 让错峰采样跨过第一个双缓冲发布周期。
        scene.Engine.Advance(20);
        Dictionary<string, TagState> states = scene.Engine.Snapshot().ToDictionary(s => s.ComponentId);
        Dictionary<int, RegisterBinding> bindings = scene.RegisterBindings.ToDictionary(b => (int)b.StartAddress);
        Assert.Equal(1000, states.Count);
        Assert.Equal(1000, bindings.Count);
        Assert.Equal(10, states.Values.Select(s => s.Timestamp).Distinct().Count());

        for (int address = 0; address < 1000; address++)
        {
            string expected = $"z{1 + address / 100:D2}-r{1 + address / 10 % 10:D2}-c{1 + address % 10:D2}";
            RegisterBinding binding = bindings[address];
            Assert.Equal(RegisterArea.HoldingRegister, binding.Area);
            Assert.Equal(40001 + address, binding.DisplayAddress);
            Assert.Equal(expected, binding.ComponentId);
            Assert.Equal("temperature", binding.TagName);
            TagState state = states[expected];
            Assert.Equal(binding.TagName, state.TagName);
            Assert.Equal(TagQuality.Good, state.Quality);
            Assert.InRange(state.Value, 25, 32);
            Assert.True(scene.Engine.TryGetTag(expected, "temperature", out Tag? point));
            Assert.Equal(TagAccess.Read, point.Access);
            Assert.Equal(0.1, point.Scale);
        }
    }

    [Fact]
    public void 同时同种子只减少首区采光_相邻区变化小于首区且早于远区()
    {
        SceneTemplate a = GreenhouseTemplate.CreateProbeGrid(3, 2, 2);
        SceneTemplate b = GreenhouseTemplate.CreateProbeGrid(3, 2, 2);
        b.Components.Single(c => c.Id == "zone01").Parameters["solarToSensibleRatio"] = 0;
        SimulationEngine baseline = GreenhouseTemplate.CreateBuilder().Build(a).Engine;
        SimulationEngine shaded = GreenhouseTemplate.CreateBuilder().Build(b).Engine;
        baseline.Advance(600);
        shaded.Advance(600);
        double Difference(string id) => Assert.Single(baseline.Snapshot(id)).Value - Assert.Single(shaded.Snapshot(id)).Value;
        Assert.True(Difference("z01-r01-c01") > 1);
        Assert.True(Difference("z02-r01-c01") > 0.01);
        Assert.True(Difference("z01-r01-c01") > Difference("z02-r01-c01"));
        Assert.True(Difference("z02-r01-c01") > Difference("z03-r01-c01"));
    }

    [Theory]
    [InlineData(1, 2, 2)]
    [InlineData(10, 10, 10)]
    public void 单独校准仅影响被选中探头_不能改写相邻读数(int zones, int rows, int columns)
    {
        SceneTemplate template = GreenhouseTemplate.CreateProbeGrid(zones, rows, columns);
        SceneBuilder builder = GreenhouseTemplate.CreateBuilder();
        SimulationEngine a = builder.Build(template).Engine;
        const string target = "z01-r02-c01";
        template.Components.Single(c => c.Id == target).Parameters["calibration"] += 0.5;
        SimulationEngine b = builder.Build(template).Engine;
        a.Advance(20);
        b.Advance(20);
        foreach (TagState sample in a.Snapshot())
        {
            TagState second = Assert.Single(b.Snapshot(sample.ComponentId));
            Assert.Equal(sample.ComponentId == target ? 0.5 : 0, second.Value - sample.Value, 10);
        }
    }
}
