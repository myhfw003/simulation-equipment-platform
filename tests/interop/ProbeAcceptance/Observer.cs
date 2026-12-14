using System.Diagnostics;
using System.Text.Json;
using Modbus.Device;
using SimYard.Scenes;
using System.Threading.Channels;
using MQTTnet;
using MQTTnet.Protocol;
using SimYard.Protocols.Abstractions;

namespace ProbeAcceptance;

internal sealed class Observer(int count) : IDisposable
{
    private static readonly MqttClientFactory Factory = new();
    private readonly IMqttClient _client = Factory.CreateMqttClient();
    private readonly Channel<Reading> _messages = Channel.CreateBounded<Reading>(4 * count);
    private int _overflow;
    private bool _warmup = true;
    public List<double> Lags { get; } = [];

    public async Task ConnectAsync(int port, MqttCredentials auth, CancellationToken ct)
    {
        _client.ApplicationMessageReceivedAsync += Receive;
        MqttClientConnectResult connected = await _client.ConnectAsync(Factory.CreateClientOptionsBuilder()
            .WithTcpServer("127.0.0.1", port).WithClientId("grid-reader")
            .WithCredentials(auth.UserName, auth.Password).Build(), ct);
        if (connected.ResultCode != MqttClientConnectResultCode.Success) throw new InvalidDataException("mqtt-connect");
        MqttClientSubscribeResult subscribed = await _client.SubscribeAsync(new MqttClientSubscribeOptionsBuilder()
            .WithTopicFilter(auth.TopicPrefix + "/+/telemetry", MqttQualityOfServiceLevel.AtMostOnce).Build(), ct);
        if (subscribed.Items.Single().ResultCode != MqttClientSubscribeResultCode.GrantedQoS0)
            throw new InvalidDataException("mqtt-subscribe");
    }

    private Task Receive(MqttApplicationMessageReceivedEventArgs args)
    {
        long received = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (!_messages.Writer.TryWrite(new Reading(args.ApplicationMessage.Topic,
                args.ApplicationMessage.ConvertPayloadToString(), received))) Interlocked.Increment(ref _overflow);
        return Task.CompletedTask;
    }

    public async Task CheckAsync(string runId, double[] expected, long earliest, CancellationToken ct)
    {
        Dictionary<string, int> topics = Enumerable.Range(0, count).ToDictionary(
            i => $"sim/{runId}/{GridChecks.Id(i)}/telemetry");
        HashSet<int> seen = [];
        int old = 0, repeated = 0;
        using CancellationTokenSource window = CancellationTokenSource.CreateLinkedTokenSource(ct);
        window.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            while (seen.Count < count)
            {
                Reading message = await _messages.Reader.ReadAsync(window.Token);
                (long sent, double value) = message.Decode();
                if (sent < earliest)
                {
                    old++;
                    continue;
                }
                int i = topics[message.Topic];
                if (value != Math.Round(expected[i], 4))
                    throw new InvalidDataException($"mqtt={GridChecks.Id(i)}");
                if (!seen.Add(i)) repeated++;
                else if (!_warmup) Lags.Add(message.Received - sent);
            }
            if (_overflow != 0 || !_client.IsConnected) throw new InvalidDataException("mqtt-backlog-or-disconnect");
        }
        finally
        {
            Console.Write($"mqtt={seen.Count}/{count} duplicates={repeated} stale={old} overflow={_overflow} ");
        }
        _warmup = false;
    }

    // 墙钟模式：每秒每个位置有且只有一次新采样。预先用独立引擎取各秒末的期望值。
    public async Task<List<double>> RunLiveAsync(string runId, BuiltScene grid, BuiltScene reference,
        ModbusIpMaster master, CancellationToken ct)
    {
        const int rounds = 3;
        Dictionary<string, int> index = Enumerable.Range(0, count).ToDictionary(
            i => $"sim/{runId}/{GridChecks.Id(i)}/telemetry");
        double[][] expected = new double[rounds + 1][];
        for (int r = 0; r <= rounds; r++)
        {
            if (r > 0) reference.Engine.Advance(10);
            expected[r] = GridChecks.Values(reference, count);
        }
        List<double> requests = [];
        long[] started = new long[rounds * 10 + 1];
        HashSet<(int, int)> seen = [];
        int repeated = 0, same = 0;
        double maxBehind = 0;
        Stopwatch wall = Stopwatch.StartNew();
        for (int step = 1; step <= 10 * rounds; step++)
        {
            ct.ThrowIfCancellationRequested();
            TimeSpan target = TimeSpan.FromMilliseconds(100 * step);
            TimeSpan delay = target - wall.Elapsed;
            if (delay > TimeSpan.Zero) await Task.Delay(delay, ct);
            started[step] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            grid.Engine.Advance();
            maxBehind = Math.Max(maxBehind, (wall.Elapsed - target).TotalMilliseconds);
            if (step % 10 == 0)
            {
                List<double> batch = GridChecks.ReadModbus(master, expected[step / 10], ct);
                requests.AddRange(batch);
                Console.WriteLine($"live_round={step / 10} modbus={count}/{count} " +
                    $"read_ms={batch.Sum():F2} elapsed_ms={wall.Elapsed.TotalMilliseconds:F1}");
            }
            Drain(step);
        }
        // 最后一相刚刚采样，给回环消息额外一轮周期抵达；停止推进，不补造样本。
        TimeSpan deadline = wall.Elapsed + TimeSpan.FromSeconds(1.2);
        while (seen.Count < rounds * count && wall.Elapsed < deadline)
        {
            await Task.Delay(10, ct);
            Drain(10 * rounds);
        }
        Console.WriteLine($"live_mqtt={seen.Count}/{rounds * count} repeats={repeated} " +
            $"same_as_previous={same} max_step_late_ms={maxBehind:F1} finish_ms={wall.Elapsed.TotalMilliseconds:F1}");
        if (seen.Count != rounds * count || _overflow != 0 || !_client.IsConnected)
            throw new InvalidDataException("incomplete-live");
        return requests;

        void Drain(int step)
        {
            while (_messages.Reader.TryRead(out Reading? message))
            {
                (long sent, double value) = message.Decode();
                int i = index[message.Topic];
                // 第 z 区 r 行 c 列的相位为 (z+r+c)%10；0 相在第十步采样。
                int phase = (i / 100 + 1 + i / 10 % 10 + 1 + i % 10 + 1) % 10;
                if (phase == 0) phase = 10;
                int r = 0;
                while (r * 10 + phase <= step && started[r * 10 + phase] <= sent) r++;
                // r 是该设备在报文发布时最晚可能完成的采样轮次，不是收包顺序。
                // 周期上报可能刚好读完前一帧才发包，只允许回退一轮，不能拿旧包补新一轮。
                if (r > 0 && value != Math.Round(expected[r][i], 4)) r--;
                if (value != Math.Round(expected[r][i], 4)) throw new InvalidDataException($"live={GridChecks.Id(i)}");
                if (r == 0) continue;
                if (!seen.Add((i, r))) { repeated++; continue; }
                // 发送时间不是采样序号。相邻读数保留四位后可能相同，计入数值覆盖，
                // 但必须单列：即使值正确，也不能借此断言探头确实刷新过。
                if (value == Math.Round(expected[r - 1][i], 4)) same++;
                Lags.Add(message.Received - sent);
            }
        }
    }

    public void Dispose() => _client.Dispose();
    private sealed record Reading(string Topic, string Body, long Received)
    {
        public (long Sent, double Value) Decode()
        {
            using JsonDocument doc = JsonDocument.Parse(Body);
            JsonElement root = doc.RootElement;
            if (root.TryGetProperty("quality", out _)) throw new InvalidDataException("mqtt-quality");
            return (root.GetProperty("ts").GetDateTimeOffset().ToUnixTimeMilliseconds(),
                root.GetProperty("tags").GetProperty("temperature").GetDouble());
        }
    }
}
