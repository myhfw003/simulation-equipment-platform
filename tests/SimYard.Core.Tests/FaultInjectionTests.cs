using SimYard.Core;
using SimYard.Core.Components;
using SimYard.Core.Engine;

namespace SimYard.Core.Tests;

/// <summary>
/// 内核层故障注入的行为测试。
/// </summary>
/// <remarks>
/// 故障由内核统一施加，设备类型不实现故障逻辑。这里用一个最简组件验证：
/// 测量值走 WriteTag，给定值走外部写入，两条路径对故障的反应必须不同。
/// </remarks>
public sealed class FaultInjectionTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void 断线让测量停止更新并保留最后有效值()
    {
        SimulationEngine engine = new(0.1, Start);
        engine.Add(new CounterComponent("probe"));
        engine.Advance(5);
        double before = engine.Snapshot("probe").Single(s => s.TagName == "value").Value;

        engine.AddFault(new FaultRule("probe", "value", FaultKind.Offline, StartSeconds: 0));
        engine.Advance(5);

        TagState state = engine.Snapshot("probe").Single(s => s.TagName == "value");
        Assert.Equal(before, state.Value, 9);
        Assert.Equal(TagQuality.Bad, state.Quality);
    }

    [Fact]
    public void 卡滞让测量停止更新但质量仍是正常()
    {
        SimulationEngine engine = new(0.1, Start);
        engine.Add(new CounterComponent("probe"));
        engine.Advance(5);
        double before = engine.Snapshot("probe").Single(s => s.TagName == "value").Value;

        engine.AddFault(new FaultRule("probe", "value", FaultKind.Stuck));
        engine.Advance(5);

        TagState state = engine.Snapshot("probe").Single(s => s.TagName == "value");
        Assert.Equal(before, state.Value, 9);
        // 通信正常但数据陈旧：质量戳帮不上忙，学生只能靠时间戳判断。
        Assert.Equal(TagQuality.Good, state.Quality);
    }

    [Fact]
    public void 漂移随时间线性增加偏差()
    {
        SimulationEngine engine = new(0.1, Start);
        engine.Add(new CounterComponent("probe"));

        engine.AddFault(new FaultRule("probe", "value", FaultKind.Drift, Magnitude: 2));
        engine.Advance(10);

        // 原始读数 1.0 秒，偏差为每秒 2 × 1.0 秒。
        Assert.Equal(1.0 + 2 * 1.0, engine.Snapshot("probe").Single(s => s.TagName == "value").Value, 6);
    }

    [Fact]
    public void 噪声可重放_同一条规则两次运行结果一致()
    {
        double[] Run()
        {
            SimulationEngine engine = new(0.1, Start);
            engine.Add(new CounterComponent("probe"));
            engine.AddFault(new FaultRule("probe", "value", FaultKind.Noise, Magnitude: 3, Seed: 42));
            engine.Advance(10);
            return [.. engine.Snapshot("probe").Select(s => s.Value)];
        }

        Assert.Equal(Run(), Run());
    }

    [Fact]
    public void 故障在时间窗结束后失效()
    {
        SimulationEngine engine = new(0.1, Start);
        engine.Add(new CounterComponent("probe"));
        engine.AddFault(new FaultRule("probe", "value", FaultKind.Offline, StartSeconds: 0, EndSeconds: 1.0));

        engine.Advance(5);
        Assert.Equal(TagQuality.Bad, engine.Snapshot("probe").Single(s => s.TagName == "value").Quality);

        engine.Advance(20);
        // 窗口结束后测量恢复更新，质量也回到正常。
        Assert.Equal(TagQuality.Good, engine.Snapshot("probe").Single(s => s.TagName == "value").Quality);
    }

    [Fact]
    public void 给定值不承载故障()
    {
        SimulationEngine engine = new(0.1, Start);
        engine.Add(new SetpointComponent("fan"));
        engine.Advance(3);

        // 给定值由外部写入，不受「停测」影响：否则风机的启停命令也会被冻住。
        Assert.Throws<InvalidOperationException>(() =>
            engine.AddFault(new FaultRule("fan", "target", FaultKind.Offline)));
    }

    [Fact]
    public void 故障只能指向已声明的测量点位()
    {
        SimulationEngine engine = new(0.1, Start);
        engine.Add(new CounterComponent("probe"));

        Assert.Throws<InvalidOperationException>(() =>
            engine.AddFault(new FaultRule("probe", "missing", FaultKind.Offline)));
        Assert.Throws<InvalidOperationException>(() =>
            engine.AddFault(new FaultRule("missing", "value", FaultKind.Offline)));
    }

    [Fact]
    public void 清除故障后测量恢复()
    {
        SimulationEngine engine = new(0.1, Start);
        engine.Add(new CounterComponent("probe"));
        engine.AddFault(new FaultRule("probe", "value", FaultKind.Offline));
        engine.Advance(5);

        Assert.True(engine.ClearFaults("probe", "value"));
        engine.Advance(5);

        Assert.Equal(TagQuality.Good, engine.Snapshot("probe").Single(s => s.TagName == "value").Quality);
        Assert.False(engine.ClearFaults("probe", "value"));
    }

    [Fact]
    public void 故障开始与结束都有事件()
    {
        SimulationEngine engine = new(0.1, Start);
        engine.Add(new CounterComponent("probe"));
        engine.AddFault(new FaultRule("probe", "value", FaultKind.Offline, StartSeconds: 0, EndSeconds: 0.5));

        List<string> events = [];
        engine.EventOccurred += occurrence => events.Add(occurrence.EventId);
        engine.Advance(5);
        engine.Advance(20);

        Assert.Contains("fault.offline", events);
        Assert.Contains("fault.cleared", events);
    }
}
