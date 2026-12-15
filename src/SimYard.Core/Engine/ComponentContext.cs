using SimYard.Core.Components;

namespace SimYard.Core.Engine;

/// <summary>组件上下文。引擎内部实现，组件通过它访问输入、点位与参数。</summary>
internal sealed class ComponentContext(SimulationEngine engine, IComponent owner) : IComponentContext
{
    public DateTimeOffset SimTime => engine.SimTime;

    public long StepCount => engine.StepCount;

    public void MarkUnavailable(string tagName) => engine.MarkUnavailable(owner.Id, tagName);

    public void RecordEvent(string eventId, string tagName) => engine.RecordEvent(owner.Id, tagName, eventId);

    public IReadOnlyDictionary<string, double> Inputs => engine.GetInputs(owner.Id);

    public IReadOnlyDictionary<string, Tag> Tags => engine.GetTagDefinitions(owner.Id);

    public IReadOnlyDictionary<string, double> TagValues => engine.GetTagValues(owner.Id);

    public IReadOnlyDictionary<string, double> Parameters => engine.GetParameters(owner.Id);

    public void DeclareTag(Tag tag, double initialValue = 0) => engine.DeclareTag(owner.Id, tag, initialValue);

    public void WriteOutput(string portName, double value) => engine.WriteOutput(owner.Id, portName, value);

    public void WriteTag(string tagName, double value) => engine.WriteTag(owner.Id, tagName, value);

    public void Log(string level, string message) => engine.Log(owner.Id, level, message);
}
