using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Modbus.Device;
using SimYard.Host.Simulation;
using SimYard.Protocols.Abstractions;
using SimYard.Protocols.ModbusTcp;
using SimYard.Protocols.Mqtt;
using SimYard.Scenes;

namespace ProbeAcceptance;

/// <summary>
/// 一次只建一座温室：每个探头一个 MQTT 会话，全部寄存器共用一个网关。
/// 这里核对的是设备与采样，不经过账号、课次及实例分配，不能当成整班并发测试。
/// </summary>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        if (args is not ["100" or "1000-modbus" or "1000" or "1000-live"])
        {
            Console.Error.WriteLine("Usage: ProbeAcceptance 100 | 1000-modbus | 1000 | 1000-live (loopback only)");
            return 2;
        }
        using CancellationTokenSource stop = new(TimeSpan.FromSeconds(90));
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
        Stopwatch duration = Stopwatch.StartNew();
        try
        {
            await RunAsync(args[0] == "100" ? 100 : 1000, args[0] != "1000-modbus", args[0] == "1000-live", stop.Token);
            Console.WriteLine($"PASS errors=0 elapsed_ms={duration.Elapsed.TotalMilliseconds:F1}");
            return 0;
        }
        catch (Exception ex)
        {
            // 只打印本工具生成的诊断；第三方错误可能包含连接参数。
            string reason = ex is InvalidDataException ? ex.Message : ex.GetType().Name;
            Console.Error.WriteLine($"FAIL errors>=1 reason={reason} elapsed_ms={duration.Elapsed.TotalMilliseconds:F1}");
            return 1;
        }
    }

    private static async Task RunAsync(int count, bool useMqtt, bool live, CancellationToken ct)
    {
        Console.WriteLine($"loopback probes={count} modbus_gateways=1 mqtt_devices={(useMqtt ? count : 0)} " +
            $"mqtt_observers={(useMqtt ? 1 : 0)} sampling_hz=1 step_s=0.1 mode={(live ? "paced" : "fixed-step")}");
        BuiltScene grid = Build(count);
        // 两个引擎同种子、同步数。参考引擎不接协议，避免把被测端的映射结果当作正确答案。
        BuiltScene reference = Build(count);
        grid.Engine.Advance(20);
        reference.Engine.Advance(20);
        string id = "grid-" + Guid.NewGuid().ToString("N")[..8];
        Stopwatch setup = Stopwatch.StartNew();
        await using MqttBroker? broker = useMqtt
            ? new MqttBroker(new MqttBrokerOptions { BoundAddress = IPAddress.Loopback, Port = 0 }) : null;
        if (broker != null) await broker.StartAsync(ct);
        MqttCredentials? auth = broker?.IssueCredentials(id);
        RunContext run = new()
        {
            RunId = id,
            Engine = grid.Engine,
            RegisterBindings = grid.RegisterBindings,
            MqttBindings = MqttDeviceBindings.For(grid.Engine),
            ConnectionInfo = new RunConnectionInfo
            {
                Port = 0, MqttPort = broker?.BoundPort ?? 0, MqttUserName = auth?.UserName,
                MqttPassword = auth?.Password, MqttTopicPrefix = auth?.TopicPrefix ?? string.Empty,
            },
        };
        GridChecks.VerifySheet(WiringSheet.From(run), count);
        await using ModbusTcpAdapter server = new(new ModbusTcpOptions { BoundAddress = IPAddress.Loopback });
        await server.StartAsync(run, ct);
        using TcpClient socket = new() { ReceiveTimeout = 3000, SendTimeout = 3000 };
        await socket.ConnectAsync(IPAddress.Loopback, server.BoundPort!.Value, ct);
        using ModbusIpMaster master = ModbusIpMaster.CreateIp(socket);
        master.Transport.Retries = 0;
        master.Transport.ReadTimeout = 3000;
        master.Transport.WriteTimeout = 3000;

        await using MqttAdapter? devices = useMqtt ? new MqttAdapter() : null;
        using Observer? observer = useMqtt ? new Observer(count) : null;
        if (devices != null)
        {
            await devices.StartAsync(run, ct);
            await observer!.ConnectAsync(broker!.BoundPort, auth!, ct);
        }
        Console.WriteLine($"setup_ms={setup.Elapsed.TotalMilliseconds:F1} wiring={count}/{count} " +
            $"swap_checks=2 mqtt_sessions={broker?.ConnectedClientCount ?? 0}");
        List<double> requests = [];
        // 第 0 轮只预热。固定组每轮推进整整一秒再停下等收齐，便于逐值对照；
        // 墙钟组只借此预热，后续按 100 ms 连续推进，不为每轮 MQTT 收齐而停表。
        for (int round = 0; round <= (live ? 0 : 3); round++)
        {
            if (Environment.WorkingSet > 768L * 1024 * 1024) throw new InvalidDataException("memory-limit");
            if (round > 0) reference.Engine.Advance(10);
            double[] expected = GridChecks.Values(reference, count);
            Stopwatch cycle = Stopwatch.StartNew();
            if (round > 0) grid.Engine.Advance(10);
            double advance = cycle.Elapsed.TotalMilliseconds;
            // 遥测 ts 只有毫秒精度。跨过本毫秒排除推进中的旧帧；也可能略过合法变化包，
            // 因而此处测的是稳定窗口的首条有效值，不是采样到上报的全链路时延。
            long earliest = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 1;
            List<double> batch = GridChecks.ReadModbus(master, expected, ct);
            if (round > 0) requests.AddRange(batch);
            Console.Write($"round={round} advance_ms={advance:F2} modbus={count}/{count} read_ms={batch.Sum():F2} ");
            if (observer != null)
            {
                await observer.CheckAsync(id, expected, earliest, ct);
                if (broker!.ConnectedClientCount != count + 1) throw new InvalidDataException("session-count");
            }
            Console.WriteLine($"round_ms={cycle.Elapsed.TotalMilliseconds:F1} rss_mib={Environment.WorkingSet / 1048576.0:F1}");
        }
        if (live)
        {
            requests = await observer!.RunLiveAsync(id, grid, reference, master, ct);
            if (broker!.ConnectedClientCount != count + 1) throw new InvalidDataException("session-count");
        }
        Console.WriteLine($"modbus_rtt_ms {GridChecks.Summary(requests)}");
        if (observer != null) Console.WriteLine($"mqtt_receive_ms {GridChecks.Summary(observer.Lags)}");
    }

    private static BuiltScene Build(int count) =>
        GreenhouseTemplate.CreateBuilder().Build(GreenhouseTemplate.CreateProbeGrid(count / 100, 10, 10));
}
