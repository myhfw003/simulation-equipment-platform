using System.Net.Sockets;

namespace SimYard.Host;

/// <summary>启动失败时给运维看的话。</summary>
public static class StartupDiagnostics
{
    /// <summary>端口被占用时的提示。</summary>
    public const string PortConflictMessage =
        "启动失败：端口已被占用。请检查 Web 端口（ASPNETCORE_URLS）、"
        + "Modbus 端口池（Modbus:PortStart/PortEnd）与 MQTT 端口（Mqtt:Port），"
        + "或停止占用该端口的进程后重试。";

    /// <summary>这个异常是不是端口被占用。</summary>
    /// <param name="exception">启动异常。</param>
    public static bool IsPortConflict(Exception exception) => exception switch
    {
        SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse } => true,
        IOException { } io => io.Message.Contains("address already in use", StringComparison.OrdinalIgnoreCase),
        AggregateException aggregate => aggregate.InnerExceptions.Any(IsPortConflict),
        _ => false,
    };
}
