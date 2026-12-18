namespace SimYard.Protocols.Abstractions;

/// <summary>
/// 平台内置的 MQTT Broker。
/// </summary>
/// <remarks>
/// 整个平台共用一个 Broker（监听 1883），实例之间的隔离靠凭据与主题前缀实现，
/// 而不是靠端口——端口隔离对 MQTT 没有意义。
/// </remarks>
public interface IMqttBroker
{
    /// <summary>Broker 的对外地址。</summary>
    Uri Endpoint { get; }

    /// <summary>实际监听的端口。配置为 0 时由系统分配。</summary>
    int BoundPort { get; }

    /// <summary>
    /// 为运行实例发放一组凭据。
    /// </summary>
    /// <param name="runId">运行实例 Id。</param>
    /// <param name="readOnlyPrefixes">
    /// 只读主题前缀。落在这些前缀下的主题，发布一律拒绝。
    /// </param>
    MqttCredentials IssueCredentials(string runId, IReadOnlyList<string>? readOnlyPrefixes = null);

    /// <summary>
    /// 替换某个实例的只读主题前缀。
    /// </summary>
    /// <param name="runId">运行实例 Id。</param>
    /// <param name="prefixes">新的只读主题前缀。落在这些前缀下的主题，发布一律拒绝。</param>
    /// <remarks>
    /// 实例级写开关切换时用：开关关掉时把该实例的命令主题加进只读清单，
    /// 打开时再拿掉。
    /// </remarks>
    void SetReadOnlyPrefixes(string runId, IReadOnlyList<string> prefixes);

    /// <summary>回收运行实例的凭据。</summary>
    void RevokeCredentials(string runId);

    /// <summary>断开某个运行实例名下的 MQTT 会话。凭据撤销后连接仍可能挂着，需显式断开。</summary>
    Task DisconnectClientsAsync(string runId);
}
