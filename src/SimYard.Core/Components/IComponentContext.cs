namespace SimYard.Core.Components;

/// <summary>组件与仿真内核之间的接口。由内核实现，组件只通过它访问外部。</summary>
public interface IComponentContext
{
    /// <summary>当前仿真时刻。</summary>
    DateTimeOffset SimTime { get; }

    /// <summary>输入端口的当前值，按端口名索引。</summary>
    IReadOnlyDictionary<string, double> Inputs { get; }

    /// <summary>本组件声明的点位定义，按点位名索引。</summary>
    IReadOnlyDictionary<string, Tag> Tags { get; }

    /// <summary>本组件点位的当前值，按点位名索引。</summary>
    IReadOnlyDictionary<string, double> TagValues { get; }

    /// <summary>本组件的参数，来自场景模板。</summary>
    IReadOnlyDictionary<string, double> Parameters { get; }

    /// <summary>声明一个对外暴露的点位，只能在 <see cref="IComponent.Initialize"/> 阶段调用。</summary>
    void DeclareTag(Tag tag, double initialValue = 0);

    /// <summary>写出本组件的输出端口值。</summary>
    void WriteOutput(string portName, double value);

    /// <summary>更新本组件的点位值。</summary>
    void WriteTag(string tagName, double value);

    /// <summary>已完成的仿真步数。当前计算中的步号为 StepCount + 1。</summary>
    long StepCount => throw new NotSupportedException();

    /// <summary>测量中断，保留最后有效值及其采样时刻，仅把质量改为 Bad。</summary>
    void MarkUnavailable(string tagName) => throw new NotSupportedException();

    /// <summary>登记本步已发生的转换，内核在整步提交后统一发送。</summary>
    void RecordEvent(string eventId, string tagName) => throw new NotSupportedException();

    /// <summary>记录一条日志。</summary>
    void Log(string level, string message);
}
