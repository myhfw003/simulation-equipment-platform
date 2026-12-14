using Microsoft.AspNetCore.SignalR;

namespace SimYard.Host.Hubs;

/// <summary>
/// 运行实例的实时推送通道。消息契约见 <c>docs/02-架构设计.md</c> §7.2。
/// </summary>
public sealed class RunHub : Hub
{
    /// <summary>订阅一个运行实例的实时数据。</summary>
    public Task Subscribe(string runId) => Task.CompletedTask;

    /// <summary>取消订阅。</summary>
    public Task Unsubscribe(string runId) => Task.CompletedTask;
}
