using SimYard.Core;
using SimYard.Core.Components;
using SimYard.Core.Engine;

namespace SimYard.Core.Tests;

/// <summary>仿真内核的行为测试。对应 docs/02-架构设计.md §4.2、§4.3。</summary>
public sealed class EngineTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Advance_按固定步长推进仿真时间()
    {
        var engine = new SimulationEngine(0.1, Start);

        engine.Advance(10);

        Assert.Equal(Start.AddSeconds(1), engine.SimTime);
        Assert.Equal(10, engine.StepCount);
    }

    [Fact]
    public void 连线把源端口的值送到目标端口_目标读到的是上一轮发布的值()
    {
        var engine = new SimulationEngine(0.1, Start);
        var source = new CounterComponent("source");
        var sink = new SinkComponent("sink");
        engine.Add(source);
        engine.Add(sink);
        engine.Connect(new Connection("source", "out", "sink", "in"));

        engine.Advance(3);

        // 第 1 步 source 输出 0；第 2 步输出 0.1；第 3 步 sink 才读到 0.1。
        Assert.Equal(0.1, sink.LastInput, 9);
    }

    [Fact]
    public void 同名输入按组件分别索引_冲突后保留原连线()
    {
        SimulationEngine engine = new(0.1, Start);
        SinkComponent near = new("near");
        SinkComponent far = new("far");
        engine.Add(new CounterComponent("source"));
        engine.Add(near);
        engine.Add(far);
        engine.Connect(new Connection("source", "out", "near", "in"));
        engine.Connect(new Connection("source", "out", "far", "in"));
        engine.Advance(3);
        engine.Add(new CounterComponent("second")); // 迟三步启动，误覆盖就会读到不同的数。
        Assert.Throws<InvalidOperationException>(() =>
            engine.Connect(new Connection("second", "out", "near", "in")));

        engine.Advance(3);
        Assert.Equal(0.4, near.LastInput, 9);
        Assert.Equal(near.LastInput, far.LastInput);
    }

    [Fact]
    public void 选择快照按请求顺序复制_保留重复项且缺失时失败()
    {
        SimulationEngine engine = new(0.1, Start);
        engine.Add(new CounterComponent("count"));
        engine.Add(new SetpointComponent("setpoint"));
        engine.EnqueueWrite(new TagWriteCommand("setpoint", "target", 42, "test"));
        engine.Advance();

        double[] captured = engine.SnapshotValues([("count", "value"), ("setpoint", "target"), ("count", "value")]);
        engine.Advance();
        Assert.Equal([0.1, 42.0, 0.1], captured);
        Assert.Empty(engine.SnapshotValues([]));
        Assert.Throws<KeyNotFoundException>(() =>
            engine.SnapshotValues([("count", "value"), ("setpoint", "missing")]));
    }

    [Fact]
    public void 测量中断只改变质量_整步结束后发事件_相同值恢复也会通知()
    {
        SimulationEngine engine = new(0.1, Start);
        engine.Add(new IntermittentMeter());
        List<TagState> changes = [];
        List<SimulationEvent> events = [];
        engine.TagChanged += changes.Add;
        engine.EventOccurred += transition =>
        {
            Assert.Equal(engine.StepCount, transition.StepCount);
            Assert.Equal(engine.SimTime, transition.SimTime);
            Assert.Equal(TagQuality.Bad, Assert.Single(engine.Snapshot()).Quality);
            events.Add(transition);
        };
        engine.Advance();
        TagState sample = Assert.Single(engine.Snapshot());
        engine.Advance(2);
        Assert.Equal(sample with { Quality = TagQuality.Bad }, Assert.Single(engine.Snapshot()));
        Assert.Equal(new SimulationEvent("pause", "meter", "reading", 2, Start.AddMilliseconds(200)), Assert.Single(events));
        engine.Advance();
        Assert.Equal([TagQuality.Good, TagQuality.Bad, TagQuality.Good], changes.Select(x => x.Quality));
        Assert.Equal(sample.Value, changes[^1].Value);
        Assert.True(changes[^1].Timestamp > sample.Timestamp);
    }

    private sealed class IntermittentMeter : IComponent
    {
        private IComponentContext _context = null!;
        public string Id => "meter";
        public IReadOnlyList<Port> Ports => [];

        public void Initialize(IComponentContext context)
        {
            _context = context;
            context.DeclareTag(new Tag { Name = "reading", InitialQuality = TagQuality.Uncertain });
        }

        public void ComputeOutputs(double dt)
        {
            if (_context.StepCount is 1 or 2)
            {
                _context.MarkUnavailable("reading");
                if (_context.StepCount == 1)
                {
                    _context.RecordEvent("pause", "reading");
                }
                return;
            }

            _context.WriteTag("reading", 21);
        }

        public void ApplyState(double dt) { }
    }

    [Fact]
    public void 外部写入立即生效_读回即为新值()
    {
        var engine = new SimulationEngine(0.1, Start);
        engine.Add(new SetpointComponent("setpoint"));

        engine.EnqueueWrite(new TagWriteCommand("setpoint", "target", 42, "test"));

        Assert.True(engine.TryGetTagValue("setpoint", "target", out var value));
        Assert.Equal(42, value);
    }

    [Fact]
    public void 外部写入的给定值不会被组件覆盖()
    {
        var engine = new SimulationEngine(0.1, Start);
        engine.Add(new SetpointComponent("setpoint"));

        engine.EnqueueWrite(new TagWriteCommand("setpoint", "target", 42, "test"));
        engine.Advance(1);
        engine.Advance(1);

        Assert.True(engine.TryGetTagValue("setpoint", "target", out var value));
        Assert.Equal(42, value);
    }

    [Fact]
    public void 只读的测量值不接受外部写入()
    {
        var engine = new SimulationEngine(0.1, Start);
        engine.Add(new CounterComponent("counter"));

        engine.EnqueueWrite(new TagWriteCommand("counter", "value", 42, "test"));
        Assert.True(engine.TryGetTagValue("counter", "value", out double immediate));
        Assert.Equal(0, immediate);
        engine.Advance(1);

        Assert.True(engine.TryGetTagValue("counter", "value", out var value));
        Assert.Equal(0.1, value, 9);
    }

    [Fact]
    public void 相同初始条件下推进相同步数_结果逐位一致()
    {
        static IReadOnlyList<TagState> Run()
        {
            var engine = new SimulationEngine(0.1, Start);
            engine.Add(new CounterComponent("counter"));
            engine.Advance(1000);
            return engine.Snapshot();
        }

        var first = Run();
        var second = Run();

        Assert.Equal(first.Count, second.Count);
        for (var i = 0; i < first.Count; i++)
        {
            Assert.Equal(first[i].TagName, second[i].TagName);
            Assert.Equal(first[i].Value, second[i].Value);
            Assert.Equal(first[i].Timestamp, second[i].Timestamp);
        }
    }

    [Fact]
    public void 组件声明的点位出现在快照中()
    {
        var engine = new SimulationEngine(0.1, Start);
        engine.Add(new CounterComponent("counter"));

        engine.Advance(3);

        var snapshot = engine.Snapshot();
        var state = Assert.Single(snapshot);
        Assert.Equal("counter", state.ComponentId);
        Assert.Equal("value", state.TagName);
        Assert.Equal(0.3, state.Value, 9);
    }
}

/// <summary>测试用递增组件：每步增加 dt，并把自己的值写入点位。</summary>
internal sealed class CounterComponent(string id) : IComponent
{
    private IComponentContext _context = null!;
    private double _value;

    public string Id { get; } = id;

    public IReadOnlyList<Port> Ports { get; } = [new Port("out", PortDirection.Out, PortKind.Analog)];

    public void Initialize(IComponentContext context)
    {
        _context = context;
        _context.DeclareTag(new Tag { Name = "value", DisplayName = "计数值" });
    }

    public void ComputeOutputs(double dt) => _context.WriteOutput("out", _value);

    public void ApplyState(double dt)
    {
        _value += dt;
        _context.WriteTag("value", _value);
    }
}

/// <summary>测试用给定值组件：尝试覆盖外部给定，内核必须拒绝。</summary>
internal sealed class SetpointComponent(string id) : IComponent
{
    private IComponentContext _context = null!;

    public string Id { get; } = id;

    public IReadOnlyList<Port> Ports { get; } = [];

    public void Initialize(IComponentContext context)
    {
        _context = context;
        _context.DeclareTag(new Tag { Name = "target", Access = TagAccess.Write, DisplayName = "给定值" });
    }

    public void ComputeOutputs(double dt) => _context.WriteTag("target", 7);

    public void ApplyState(double dt)
    {
    }
}

/// <summary>测试用接收组件：记录最近一次读到的输入值。</summary>
internal sealed class SinkComponent(string id) : IComponent
{
    private IComponentContext _context = null!;

    public string Id { get; } = id;

    public IReadOnlyList<Port> Ports { get; } = [new Port("in", PortDirection.In, PortKind.Analog)];

    public double LastInput { get; private set; }

    public void Initialize(IComponentContext context) => _context = context;

    public void ComputeOutputs(double dt) =>
        LastInput = _context.Inputs.TryGetValue("in", out var value) ? value : 0;

    public void ApplyState(double dt)
    {
    }
}
