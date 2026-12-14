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
    public void 外部写入在下一个仿真步生效()
    {
        var engine = new SimulationEngine(0.1, Start);
        engine.Add(new SetpointComponent("setpoint"));

        engine.EnqueueWrite(new TagWriteCommand("setpoint", "target", 42, "test"));

        // 写入尚未消费。
        Assert.False(engine.TryGetTagValue("setpoint", "target", out var before) && before == 42);

        engine.Advance(1);

        Assert.True(engine.TryGetTagValue("setpoint", "target", out var after));
        Assert.Equal(42, after);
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

/// <summary>测试用给定值组件：声明一个只允许外部写入的点位，自身不写。</summary>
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

    public void ComputeOutputs(double dt)
    {
    }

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
