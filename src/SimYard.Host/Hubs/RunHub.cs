using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using SimYard.Host.Simulation;
using SimYard.Storage;

namespace SimYard.Host.Hubs;

/// <summary>
/// 运行实例的实时推送通道。消息契约见 <c>docs/02-架构设计.md</c> §7.2。
/// </summary>
/// <remarks>
/// 订阅按查看权判定：归属者可以订阅自己的实例，教师与管理员可以订阅任何实例，
/// 用来巡视。写权限与此无关——订阅只是读。
/// </remarks>
[Authorize]
public sealed class RunHub : Hub
{
    private readonly RunBroadcaster _broadcaster;
    private readonly RunManager _manager;

    public RunHub(RunBroadcaster broadcaster, RunManager manager)
    {
        _broadcaster = broadcaster;
        _manager = manager;
    }

    /// <summary>订阅一个运行实例的实时数据。</summary>
    public async Task Subscribe(string runId)
    {
        ClaimsPrincipal? principal = Context.User;
        string? viewer = principal?.Identity?.Name;
        if (string.IsNullOrWhiteSpace(viewer))
        {
            throw new HubException("未登录。");
        }

        RunInstance? run = _manager.Find(runId);
        if (run is null)
        {
            throw new HubException("实例不存在或已停止。");
        }

        bool mayView = run.OwnerId.Equals(viewer, StringComparison.Ordinal)
            || (principal?.IsInRole(nameof(UserRole.Admin)) ?? false)
            || (principal?.IsInRole(nameof(UserRole.Teacher)) ?? false);
        if (!mayView)
        {
            throw new HubException("无权查看该实例。");
        }

        await _broadcaster.SubscribeAsync(run, Context.ConnectionId);
    }

    /// <summary>取消订阅。</summary>
    public Task Unsubscribe(string runId) => _broadcaster.UnsubscribeAsync(runId, Context.ConnectionId);

    /// <summary>断开连接时清掉这个连接在所有实例上的订阅。</summary>
    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        await _broadcaster.UnsubscribeConnectionAsync(Context.ConnectionId);
        await base.OnDisconnectedAsync(exception);
    }
}
