using SimYard.Core.Engine;
using SimYard.DeviceTypes.Greenhouse;

namespace SimYard.Core.Tests;

public sealed class BatchWriteTests
{
    [Fact]
    public void 提交后才通知_重复给定与稳态刷新不再上报()
    {
        SimulationEngine engine = new();
        engine.Add(new Fan());
        List<string> events = [];
        engine.TagChanged += state =>
        {
            Assert.True(engine.TryGetTagValue("fan", "run", out double run));
            Assert.True(engine.TryGetTagValue("fan", "speedSetpoint", out double target));
            Assert.Equal(1, run);
            Assert.Equal(2, target);
            events.Add(state.TagName);
        };

        TagWriteCommand[] batch = [new("fan", "run", 1, "test"), new("fan", "speedSetpoint", 2, "test")];
        Assert.True(engine.TryWriteBatch(batch));
        Assert.True(engine.TryWriteBatch(batch));
        Assert.Equal(["run", "speedSetpoint"], events);
        engine.Advance(3);
        Assert.Equal(["run", "speedSetpoint", "speedActual"], events);
        Assert.Equal(2, engine.Snapshot("fan").Single(s => s.TagName == "speedActual").Value);
    }

    [Fact]
    public void 整批混入测量值时保留原状态且不通知()
    {
        SimulationEngine engine = new();
        engine.Add(new Fan());
        IReadOnlyList<TagState> before = engine.Snapshot();
        List<TagState> events = [];
        engine.TagChanged += events.Add;

        Assert.False(engine.TryWriteBatch([new("fan", "run", 1, "test"), new("fan", "speedActual", 50, "test")]));

        Assert.Equal(before, engine.Snapshot());
        Assert.Empty(events);
    }

    [Fact]
    public void 读改写基于当前快照_计算出错不提交()
    {
        SimulationEngine engine = new();
        engine.Add(new Fan());
        Assert.True(engine.TryWriteBatch(snapshot =>
        {
            double previous = snapshot.Single(s => s.TagName == "speedSetpoint").Value;
            return [new TagWriteCommand("fan", "speedSetpoint", previous / 2, "test")];
        }));

        Assert.Throws<InvalidOperationException>(() =>
            engine.TryWriteBatch(_ => throw new InvalidOperationException("计算中止")));
        Assert.Equal(50, engine.Snapshot().Single(s => s.TagName == "speedSetpoint").Value);
    }

    [Fact]
    public void 端点给定立即可读_实际值按爬升跟随()
    {
        SimulationEngine engine = new();
        Fan fan = new();
        engine.Add(fan);
        Assert.True(engine.TryGetTag("fan", "speedSetpoint", out Tag? tag));
        Assert.Equal(0, tag.Min);
        Assert.Equal(100, tag.Max);
        engine.EnqueueWrite(new TagWriteCommand("fan", "run", 1, "test"));
        engine.Advance(50);
        Assert.Equal(100, fan.ActualSpeed);
        engine.EnqueueWrite(new TagWriteCommand("fan", "speedSetpoint", 0, "test"));
        Assert.Equal(0, engine.Snapshot().Single(s => s.TagName == "speedSetpoint").Value);
        Assert.Equal(100, fan.ActualSpeed);
        engine.Advance(50);
        Assert.Equal(0, fan.ActualSpeed);
    }
}
