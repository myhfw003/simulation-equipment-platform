using System.Text.Json;
using SimYard.Core;
using SimYard.Core.Engine;
using SimYard.DeviceTypes.Greenhouse;
using SimYard.Scenes;
using Xunit.Abstractions;

namespace SimYard.DeviceTypes.Tests;

public sealed class HeatLessonTests(ITestOutputHelper output)
{
    [Fact]
    public void 热源状态与首个超温实测值分开_停测保留旧值时间戳且能恢复()
    {
        BuiltScene scene = Load(GreenhouseTemplate.CreateHeatLesson());
        SimulationEngine engine = scene.Engine;
        List<SimulationEvent> events = [];
        engine.EventOccurred += e =>
        {
            Assert.Equal(engine.StepCount, e.StepCount);
            Assert.Equal(engine.SimTime, e.SimTime);
            Assert.Equal(scene.StartTime.AddMilliseconds(e.StepCount * 100), e.SimTime);
            Assert.Equal("temperature", e.TagName);
            // 故障事件属于被注入故障的探头，其余属于临窗探头。
            Assert.Equal(e.EventId.StartsWith("fault.", StringComparison.Ordinal) ? "th2" : "th3", e.ComponentId);
            TagState tag = Read(engine, e.ComponentId);
            output.WriteLine($"{e.EventId} step={e.StepCount} {e.ComponentId}.{e.TagName}={tag.Value:F2} {tag.Quality}");
            events.Add(e);
        };

        Assert.Equal(8, engine.Snapshot().Count);
        Assert.Equal(40007, scene.RegisterBindings.Single(b => b.ComponentId == "th2" && b.TagName == "quality").DisplayAddress);
        Assert.Equal(TagQuality.Uncertain, Read(engine, "th2").Quality);
        Assert.Equal(2, Read(engine, "th2", "quality").Value);

        engine.Advance(299);
        Assert.Empty(events);
        engine.Advance();
        Assert.Equal("heat.on", Assert.Single(events).EventId);
        Assert.True(Read(engine, "th3").Value < GreenhouseTemplate.OverheatThresholdCelsius);
        Assert.Equal(0, Read(engine, "th2", "quality").Value);

        long? firstCrossing = null;
        while (engine.StepCount < 449)
        {
            engine.Advance();
            TagState sample = Read(engine, "th3");
            if (sample.Quality == TagQuality.Good && sample.Value >= GreenhouseTemplate.OverheatThresholdCelsius)
            {
                firstCrossing ??= engine.StepCount;
            }
        }

        Assert.NotNull(firstCrossing);
        Assert.Equal(firstCrossing, Assert.Single(events, e => e.EventId == "overheat").StepCount);
        TagState last = Read(engine, "th2");
        engine.Advance();
        Assert.Equal(450, Assert.Single(events, e => e.EventId == "fault.offline").StepCount);
        Assert.Equal(last with { Quality = TagQuality.Bad }, Read(engine, "th2"));
        Assert.Equal(1, Read(engine, "th2", "quality").Value);
        engine.Advance(199);
        Assert.Equal(last with { Quality = TagQuality.Bad }, Read(engine, "th2"));
        Assert.True(Read(engine, "th3").Timestamp > last.Timestamp);

        engine.Advance();
        Assert.Equal(650, Assert.Single(events, e => e.EventId == "fault.cleared").StepCount);
        Assert.Equal(TagQuality.Good, Read(engine, "th2").Quality);
        Assert.True(Read(engine, "th2").Timestamp > last.Timestamp);
        Assert.Equal(0, Read(engine, "th2", "quality").Value);

        engine.Advance(250);
        Assert.Equal(900, Assert.Single(events, e => e.EventId == "heat.off").StepCount);
        double hot = Read(engine, "th3").Value;
        engine.Advance(300);
        Assert.True(Read(engine, "th3").Value < hot);
        Assert.Equal(["heat.on", "overheat", "fault.offline", "fault.cleared", "heat.off"], events.Select(e => e.EventId));
    }

    [Fact]
    public void 相同种子与风机指令逐步重放_过程采样及事件一致()
    {
        SimulationEngine a = Load(GreenhouseTemplate.CreateHeatLesson()).Engine;
        SimulationEngine b = Load(GreenhouseTemplate.CreateHeatLesson()).Engine;
        List<SimulationEvent> first = [];
        List<SimulationEvent> replay = [];
        a.EventOccurred += first.Add;
        b.EventOccurred += replay.Add;

        for (int step = 0; step < 1200; step++)
        {
            if (step == 100)
            {
                TagWriteCommand run = new("fan", "run", 1, "test");
                a.EnqueueWrite(run);
                b.EnqueueWrite(run);
            }

            a.Advance();
            b.Advance();
            Assert.Equal(a.Snapshot(), b.Snapshot());
            Assert.Equal(Zone(a, "window"), Zone(b, "window"));
            Assert.Equal(Zone(a, "env"), Zone(b, "env"));
        }

        Assert.Equal(5, first.Count);
        Assert.Equal(first, replay);
    }

    [Fact]
    public void 低功率仍开启热源但不越阈_故障解除与恢复采样之间不伪造新读数()
    {
        SceneTemplate low = GreenhouseTemplate.CreateHeatLesson();
        low.Components.Single(c => c.Id == "window").Parameters["pulseWatts"] = 10;
        // 故障窗口延到 65.3 秒：解除在第 653 步，新读数要等下一次采样（第 660 步）。
        low.Faults.Single(f => f.Component == "th2").EndSeconds = 65.3;
        SimulationEngine engine = Load(low).Engine;
        SimulationEngine hot = Load(GreenhouseTemplate.CreateHeatLesson()).Engine;
        List<SimulationEvent> events = [];
        engine.EventOccurred += events.Add;

        engine.Advance(659);
        hot.Advance(659);
        Assert.True(Zone(hot, "window") - Zone(engine, "window") > 10);
        Assert.InRange(Zone(hot, "env") - Zone(engine, "env"), 0.01, 1);
        Assert.Equal(TagQuality.Bad, Read(engine, "th2").Quality);
        engine.Advance();
        Assert.Equal(653, Assert.Single(events, e => e.EventId == "fault.cleared").StepCount);
        engine.Advance(300);
        Assert.Contains(events, e => e.EventId == "heat.on");
        Assert.Contains(events, e => e.EventId == "heat.off");
        Assert.DoesNotContain(events, e => e.EventId == "overheat");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void 旧课没有质量寄存器或热事件(bool swap)
    {
        SceneTemplate original = GreenhouseTemplate.CreateTeachingLesson(swapProbeAddresses: swap);
        Assert.False(GreenhouseTemplate.IsHeatLesson(original));
        SimulationEngine engine = GreenhouseTemplate.CreateBuilder().Build(original).Engine;
        List<SimulationEvent> events = [];
        engine.EventOccurred += events.Add;
        engine.Advance(1200);
        Assert.Equal(7, engine.Snapshot().Count);
        Assert.Empty(events);
    }

    private static double Zone(SimulationEngine engine, string id) =>
        engine.Components.OfType<GreenhouseProcess>().Single(p => p.Id == id).Temperature;

    private static TagState Read(SimulationEngine engine, string id, string name = "temperature") =>
        engine.Snapshot(id).Single(s => s.TagName == name);

    private static BuiltScene Load(SceneTemplate template)
    {
        string json = JsonSerializer.Serialize(template, SceneTemplateSerializer.Options);
        SceneTemplate restored = JsonSerializer.Deserialize<SceneTemplate>(json, SceneTemplateSerializer.Options)!;
        Assert.True(GreenhouseTemplate.IsHeatLesson(restored));
        return GreenhouseTemplate.CreateBuilder().Build(restored);
    }
}
