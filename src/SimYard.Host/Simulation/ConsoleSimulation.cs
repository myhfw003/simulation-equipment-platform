using System.Net;
using SimYard.Core;
using SimYard.Core.Engine;
using SimYard.Protocols.Abstractions;
using SimYard.Protocols.ModbusTcp;
using SimYard.Protocols.Mqtt;
using SimYard.Scenes;

namespace SimYard.Host.Simulation;

/// <summary>
/// 命令行形态：启动一个仿真实例、Modbus 从站与内置 MQTT Broker，按真实时间推进，
/// 把连接信息、寄存器表与主题表打到控制台，学生程序即可接入。
/// </summary>
internal static class ConsoleSimulation
{
    /// <summary>是否以命令行形态启动。</summary>
    public static bool IsRequested(string[] args) =>
        args.Any(argument => argument.Equals("--console", StringComparison.OrdinalIgnoreCase));

    /// <summary>运行命令行形态。</summary>
    public static async Task RunAsync(string[] args)
    {
        bool interop = args.Contains("--interop-ready", StringComparer.OrdinalIgnoreCase);
        if (interop && (args.Length != 3 || args[0] != "--console" || args[1] != "--interop-ready"
            || !Guid.TryParseExact(args[2], "N", out _) || !Console.IsInputRedirected || !Console.IsOutputRedirected))
        {
            throw new ArgumentException("互操作模式仅供仓库测试入口使用，不能指定端口。");
        }

        int port = interop ? 0 : ParsePort(args, "--port", 1502);
        int mqttPort = interop ? 0 : ParsePort(args, "--mqtt-port", 1883);
        var template = GreenhouseTemplate.CreateDefault();
        var scene = GreenhouseTemplate.CreateBuilder().Build(template);

        await using MqttBroker broker = new(new MqttBrokerOptions { Port = mqttPort, BoundAddress = IPAddress.Loopback });
        await broker.StartAsync();
        var credentials = broker.IssueCredentials("console");

        var run = new RunContext
        {
            RunId = "console",
            Engine = scene.Engine,
            ConnectionInfo = new RunConnectionInfo
            {
                Host = "127.0.0.1",
                Port = port,
                MqttHost = "127.0.0.1",
                MqttPort = broker.BoundPort,
                MqttUserName = credentials.UserName,
                MqttPassword = credentials.Password,
                MqttTopicPrefix = credentials.TopicPrefix,
            },
            RegisterBindings = scene.RegisterBindings,
            MqttBindings = MqttDeviceBindings.For(scene.Engine),
        };

        await using ModbusTcpAdapter adapter = new(new ModbusTcpOptions { BoundAddress = IPAddress.Loopback });
        await adapter.StartAsync(run, CancellationToken.None);

        await using MqttAdapter mqttAdapter = new();
        await mqttAdapter.StartAsync(run, CancellationToken.None);

        using CancellationTokenSource cancellation = new();
        void Cancel(object? sender, ConsoleCancelEventArgs eventArgs)
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        }

        Console.CancelKeyPress += Cancel;
        Task status = Task.CompletedTask;
        try
        {
            SimulationRunner runner = new(scene.Engine);
            if (interop)
            {
                // 由父进程的独占管道确认本次启动；不输出连接凭据，也不接受外部端口。
                Console.WriteLine($"SIMYARD_READY {args[2]} {Environment.ProcessId} {adapter.BoundPort!.Value}");
                Console.Out.Flush();
                Task running = runner.RunAsync(cancellation.Token);
                Task parentClosed = Task.Run(Console.ReadLine);
                if (await Task.WhenAny(running, parentClosed) == parentClosed)
                {
                    await cancellation.CancelAsync();
                }

                await running;
            }
            else
            {
                PrintConnectionInfo(run, adapter.BoundPort!.Value);
                status = PrintStatusAsync(scene.Engine, cancellation.Token);
                await runner.RunAsync(cancellation.Token);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Ctrl+C 或测试入口关闭管道均属正常结束。
        }
        finally
        {
            Console.CancelKeyPress -= Cancel;
            await cancellation.CancelAsync();
            await status;
        }
    }

    private static int ParsePort(string[] args, string name, int fallback)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase)
                && int.TryParse(args[i + 1], out var port))
            {
                return port;
            }
        }

        return fallback;
    }

    private static void PrintConnectionInfo(RunContext run, int port)
    {
        Console.WriteLine("SimYard 虚拟设备仿真平台 · 命令行形态");
        Console.WriteLine($"场景：{run.Engine.Components.Count} 个组件，步长 {run.Engine.StepSeconds:0.###} 秒，1 倍速运行");
        Console.WriteLine();
        Console.WriteLine("连接信息");
        Console.WriteLine($"  Modbus TCP：127.0.0.1:{port}，单元号 1");
        Console.WriteLine($"  MQTT：tcp://{run.ConnectionInfo.MqttHost}:{run.ConnectionInfo.MqttPort}，"
            + $"用户名 {run.ConnectionInfo.MqttUserName}，密码 {run.ConnectionInfo.MqttPassword}");
        Console.WriteLine($"  MQTT 主题前缀：{run.ConnectionInfo.MqttTopicPrefix}");
        Console.WriteLine();

        Console.WriteLine("MQTT 主题表");
        Console.WriteLine($"  {"设备",-10}{"遥测",-40}{"命令",-40}");
        Console.WriteLine($"  {new string('-', 90)}");

        foreach (var binding in run.MqttBindings)
        {
            Console.WriteLine(
                $"  {binding.DeviceId,-10}" +
                $"{Expand(run, binding.TelemetryTopicTemplate, binding),-40}" +
                $"{Expand(run, binding.CommandTopicTemplate, binding),-40}");
        }

        Console.WriteLine();

        Console.WriteLine("寄存器表");
        Console.WriteLine($"  {"地址",-8}{"点位",-12}{"类型",-10}{"换算",-12}{"读写",-8}");
        Console.WriteLine($"  {new string('-', 48)}");

        foreach (var binding in run.RegisterBindings.OrderBy(binding => binding.Area).ThenBy(binding => binding.StartAddress))
        {
            var key = $"{binding.ComponentId}.{binding.TagName}";
            var tag = run.Tags.GetValueOrDefault(key);
            var scale = tag is null ? string.Empty : $"×{tag.Scale:0.####}";
            var access = tag?.Access switch
            {
                TagAccess.Read => "读",
                TagAccess.Write => "写",
                _ => "读写",
            };

            var type = tag?.DataType.ToString() ?? string.Empty;
            var address = binding.Area switch
            {
                RegisterArea.Coil => binding.DisplayAddress.ToString("D5"),
                RegisterArea.DiscreteInput => binding.DisplayAddress.ToString("D5"),
                _ => binding.DisplayAddress.ToString(),
            };

            Console.WriteLine($"  {address,-8}{binding.TagName,-12}{type,-10}{scale,-12}{access,-8}");
        }

        Console.WriteLine();
        Console.WriteLine("按 Ctrl+C 结束。");
        Console.WriteLine();
    }

    private static string Expand(RunContext run, string template, MqttBinding binding) =>
        template
            .Replace("{run}", run.RunId, StringComparison.Ordinal)
            .Replace("{device}", binding.DeviceId, StringComparison.Ordinal);

    private static async Task PrintStatusAsync(SimulationEngine engine, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            engine.TryGetTagValue("th", "temperature", out var temperature);
            engine.TryGetTagValue("th", "humidity", out var humidity);
            engine.TryGetTagValue("fan", "speedActual", out var fanSpeed);

            Console.WriteLine(
                $"[{engine.SimTime:HH:mm:ss}] 仿真 {engine.StepCount} 步    " +
                $"温度 {temperature,6:F1} ℃    湿度 {humidity,6:F1} %RH    风机 {fanSpeed,5:F0} %");
        }
    }
}
