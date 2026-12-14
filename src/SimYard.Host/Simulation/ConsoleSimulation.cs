using SimYard.Core;
using SimYard.Core.Engine;
using SimYard.Protocols.Abstractions;
using SimYard.Protocols.ModbusTcp;
using SimYard.Scenes;

namespace SimYard.Host.Simulation;

/// <summary>
/// M0 的命令行形态：启动一个仿真实例与 Modbus 从站，按真实时间推进，
/// 把连接信息与寄存器表打到控制台，学生程序即可接入。
/// </summary>
internal static class ConsoleSimulation
{
    /// <summary>是否以命令行形态启动。</summary>
    public static bool IsRequested(string[] args) =>
        args.Any(argument => argument.Equals("--console", StringComparison.OrdinalIgnoreCase));

    /// <summary>运行命令行形态。</summary>
    public static async Task RunAsync(string[] args)
    {
        var port = ParsePort(args);
        var template = GreenhouseTemplate.CreateDefault();
        var scene = GreenhouseTemplate.CreateBuilder().Build(template);

        var run = new RunContext
        {
            RunId = "console",
            Engine = scene.Engine,
            ConnectionInfo = new RunConnectionInfo { Host = "127.0.0.1", Port = port },
            RegisterBindings = scene.RegisterBindings,
        };

        var adapter = new ModbusTcpAdapter();
        await adapter.StartAsync(run, CancellationToken.None);

        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            cancellation.Cancel();
        };

        PrintConnectionInfo(run, adapter.BoundPort!.Value);

        var runner = new SimulationRunner(scene.Engine);
        var status = PrintStatusAsync(scene.Engine, cancellation.Token);

        try
        {
            await runner.RunAsync(cancellation.Token);
        }
        finally
        {
            await adapter.DisposeAsync();
            await status;
        }
    }

    private static int ParsePort(string[] args)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals("--port", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(args[i + 1], out var port))
            {
                return port;
            }
        }

        return 1502;
    }

    private static void PrintConnectionInfo(RunContext run, int port)
    {
        Console.WriteLine("SimYard 虚拟设备仿真平台 · 命令行形态");
        Console.WriteLine($"场景：{run.Engine.Components.Count} 个组件，步长 {run.Engine.StepSeconds:0.###} 秒，1 倍速运行");
        Console.WriteLine();
        Console.WriteLine("连接信息");
        Console.WriteLine($"  Modbus TCP：127.0.0.1:{port}，单元号 1");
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
