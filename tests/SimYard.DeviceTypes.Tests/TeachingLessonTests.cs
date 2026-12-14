using System.Text.Json;
using SimYard.Core;
using SimYard.Core.Engine;
using SimYard.DeviceTypes.Greenhouse;
using SimYard.Scenes;

namespace SimYard.DeviceTypes.Tests;

public sealed class TeachingLessonTests
{
    [Fact]
    public void 课件往返后仅交换两支温感地址_设备身份和时间序列不变()
    {
        BuiltScene a = Load(GreenhouseTemplate.CreateTeachingLesson());
        BuiltScene b = Load(GreenhouseTemplate.CreateTeachingLesson(swapProbeAddresses: true));
        Assert.Equal(7, a.RegisterBindings.Count);
        Assert.Equal(7, a.Engine.Snapshot().Count);
        Assert.Equal(4, a.Engine.Snapshot().Select(s => s.ComponentId).Distinct().Count());
        foreach (var mapping in a.RegisterBindings)
        {
            var second = b.RegisterBindings.Single(x => x.ComponentId == mapping.ComponentId && x.TagName == mapping.TagName);
            Assert.Equal(mapping.Area, second.Area);
            Assert.Equal(mapping.ComponentId switch
            {
                "th2" => 40006,
                "th3" => 40005,
                _ => mapping.DisplayAddress,
            }, second.DisplayAddress);
        }

        Assert.Equal(40005, a.RegisterBindings.Single(x => x.ComponentId == "th2").DisplayAddress);
        Assert.Equal(40006, a.RegisterBindings.Single(x => x.ComponentId == "th3").DisplayAddress);
        for (int step = 0; step < 120; step++)
        {
            if (step == 20)
            {
                TagWriteCommand start = new("fan", "run", 1, "lesson");
                a.Engine.EnqueueWrite(start);
                b.Engine.EnqueueWrite(start);
            }

            a.Engine.Advance();
            b.Engine.Advance();
            Assert.Equal(a.Engine.Snapshot(), b.Engine.Snapshot());
        }
    }

    [Fact]
    public void 先有有效采样再区分位置_风口比临窗更早感到通风()
    {
        SimulationEngine experiment = Load(GreenhouseTemplate.CreateTeachingLesson()).Engine;
        SimulationEngine control = Load(GreenhouseTemplate.CreateTeachingLesson()).Engine;
        experiment.Advance(9);
        Assert.All(experiment.Snapshot().Where(s => s.TagName == "temperature"),
            s => Assert.Equal(TagQuality.Uncertain, s.Quality));
        experiment.Advance();
        control.Advance(10);
        Assert.InRange(Read(experiment, "th"), 29.8, 30.2);
        Assert.InRange(Read(experiment, "th2"), 28.7, 29.2);
        Assert.InRange(Read(experiment, "th3"), 31.2, 31.7);

        IReadOnlyList<TagState> held = experiment.Snapshot("th2");
        experiment.EnqueueWrite(new TagWriteCommand("fan", "run", 1, "lesson"));
        Assert.Equal(0, experiment.Components.OfType<Fan>().Single().ActualSpeed);
        experiment.Advance(9);
        Assert.Equal(held, experiment.Snapshot("th2"));
        experiment.Advance(41);
        control.Advance(50);

        Assert.Equal(100, experiment.Components.OfType<Fan>().Single().ActualSpeed);
        double ventDrop = Read(control, "th2") - Read(experiment, "th2");
        double windowDrop = Read(control, "th3") - Read(experiment, "th3");
        Assert.True(ventDrop > 1);
        Assert.InRange(windowDrop, 0.001, 0.5);
        Assert.True(experiment.Components.OfType<GreenhouseProcess>().Single().Temperature
            < control.Components.OfType<GreenhouseProcess>().Single().Temperature);
    }

    private static double Read(SimulationEngine engine, string id)
    {
        TagState state = engine.Snapshot(id).Single(s => s.TagName == "temperature");
        Assert.Equal(TagQuality.Good, state.Quality);
        return state.Value;
    }

    private static BuiltScene Load(SceneTemplate template)
    {
        string json = JsonSerializer.Serialize(template, SceneTemplateSerializer.Options);
        SceneTemplate restored = JsonSerializer.Deserialize<SceneTemplate>(json, SceneTemplateSerializer.Options)!;
        return GreenhouseTemplate.CreateBuilder().Build(restored);
    }
}
