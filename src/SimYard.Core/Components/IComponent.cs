namespace SimYard.Core.Components;

/// <summary>仿真组件。一个组件可以是对外暴露点位的设备，也可以是不暴露点位的工艺过程。</summary>
public interface IComponent
{
    /// <summary>组件 Id，在场景内唯一。</summary>
    string Id { get; }

    /// <summary>组件的端口定义。</summary>
    IReadOnlyList<Port> Ports { get; }

    /// <summary>初始化。组件在此声明自己的点位。</summary>
    void Initialize(IComponentContext context);

    /// <summary>计算输出：读入参（已发布值），写待提交输出。</summary>
    void ComputeOutputs(double dt);

    /// <summary>推进内部状态：积分、行程、采样等。</summary>
    void ApplyState(double dt);
}
