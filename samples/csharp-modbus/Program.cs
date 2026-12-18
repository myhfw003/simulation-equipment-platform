// C# 上位机示例：按接线单用 Modbus TCP 读温湿度，超限报警，并可经 MQTT 给风机发命令。
//
// 用法（先登录平台、开一个实例，从实例页复制实例 ID）：
//   dotnet run --project samples/csharp-modbus -- --url http://127.0.0.1:8080 --user student1 --run-id run-xxxx --seconds 30
// 登录口令在终端输入，不回显、不落盘。脚本只连本机仿真服务（--url 限 http://127.0.0.1:端口）。
// 学生程序就是控制器：平台提供设备，判定与命令都在学生程序里。

using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Modbus.Device;
using MQTTnet;
using MQTTnet.Formatter;
using MQTTnet.Protocol;

namespace SimYard.Samples.CSharpModbus;

/// <summary>程序入口。</summary>
public static class Program
{
    private const double DefaultLimitC = 30.0;

    /// <summary>走完整流程：登录、取接线单与连接信息、Modbus 轮询、超限时 MQTT 下命令。</summary>
    public static async Task<int> Main(string[] args)
    {
        Options options;
        try
        {
            options = Options.Parse(args);
        }
        catch (ArgumentException exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 2;
        }

        try
        {
            await RunAsync(options);
            return 0;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidOperationException or TimeoutException)
        {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
    }

    private static async Task RunAsync(Options options)
    {
        Console.Write("登录密码：");
        string password = ReadPassword();
        Console.WriteLine();

        using HttpClient http = new() { BaseAddress = new Uri(options.Url) };
        http.DefaultRequestHeaders.Add("Accept", "application/json");

        await LoginAsync(http, options.User, password);

        string run = "/api/runs/" + Uri.EscapeDataString(options.RunId);
        WiringSheet wiring = await GetAsync<WiringSheet>(http, run + "/wiring");
        ConnectionInfo info = await GetAsync<ConnectionInfo>(http, run + "/connection-info");

        List<WiringRow> rows = wiring.Rows;
        if (rows.Count == 0)
        {
            throw new InvalidOperationException("接线单没有点位：先确认实例已由场景展开。");
        }

        // Modbus 部分：从接线单里挑出保持寄存器的读数点（测量类，工程值）。
        List<Point> readings = Point.FromWiring(rows, info.UnitId);
        if (readings.Count == 0)
        {
            throw new InvalidOperationException("接线单没有可读的保持寄存器点位。");
        }

        // MQTT 部分：风机的遥测与命令主题；没有风机时只订阅遥测、不发命令。
        List<string> telemetryTopics = rows.SelectMany(row => row.Mqtt)
            .Select(mapping => mapping.TelemetryTopic).Distinct(StringComparer.Ordinal).ToList();
        string? fanCommandTopic = rows.SelectMany(row => row.Mqtt)
            .Where(mapping => mapping.CommandTopic is not null)
            .Select(mapping => mapping.CommandTopic).Distinct(StringComparer.Ordinal).FirstOrDefault();

        if (info.Host != "127.0.0.1" || info.Port is <= 0 or > 65535)
        {
            throw new InvalidOperationException($"Modbus 端点不可用（{info.Host}:{info.Port}）：先在实例页激活 Modbus。");
        }

        if (info.MqttHost != "127.0.0.1" || info.MqttPort is <= 0 or > 65535 || info.MqttUserName is null || info.MqttPassword is null)
        {
            throw new InvalidOperationException("连接信息缺少 MQTT 地址或凭据。");
        }

        Console.WriteLine($"Modbus {info.Host}:{info.Port}（站号 {info.UnitId}） · MQTT {info.MqttHost}:{info.MqttPort} · 主题前缀 {info.MqttTopicPrefix}");
        Console.WriteLine($"将轮询 {readings.Count} 个保持寄存器点位，超 {options.LimitC:0.0} ℃ 报警" +
            (options.SendCommand && fanCommandTopic is not null ? "，并向风机下发命令" : ""));

        // MQTT 客户端：MQTT 3.1.1，按实例凭据登录，订阅接线单给出的遥测主题。
        MqttClientFactory factory = new();
        using IMqttClient mqtt = factory.CreateMqttClient();
        MqttClientOptions mqttOptions = factory.CreateClientOptionsBuilder()
            .WithClientId($"sim-{options.RunId}-csharp")
            .WithTcpServer(info.MqttHost, info.MqttPort)
            .WithCredentials(info.MqttUserName, info.MqttPassword)
            .WithProtocolVersion(MqttProtocolVersion.V311)
            .Build();

        Dictionary<string, string> topicsByDevice = rows.SelectMany(row => row.Mqtt)
            .GroupBy(mapping => mapping.DeviceId, StringComparer.Ordinal)
            .ToDictionary(group => group.First().TelemetryTopic, group => group.Key, StringComparer.Ordinal);
        Dictionary<string, JsonElement> latestMqtt = new(StringComparer.Ordinal);
        System.Threading.Channels.Channel<string> messages = System.Threading.Channels.Channel.CreateUnbounded<string>();

        mqtt.ApplicationMessageReceivedAsync += args =>
        {
            messages.Writer.TryWrite(args.ApplicationMessage.Topic + "\n" + args.ApplicationMessage.ConvertPayloadToString());
            return Task.CompletedTask;
        };

        MqttClientConnectResult connect = await mqtt.ConnectAsync(mqttOptions).ConfigureAwait(false);
        if (connect.ResultCode != MqttClientConnectResultCode.Success)
        {
            throw new InvalidOperationException($"MQTT 连接被拒：{connect.ResultCode}");
        }

        MqttClientSubscribeOptionsBuilder subscription = new();
        foreach (string topic in telemetryTopics)
        {
            subscription.WithTopicFilter(topic, MqttQualityOfServiceLevel.AtMostOnce);
        }

        var subscribeResult = await mqtt.SubscribeAsync(subscription.Build()).ConfigureAwait(false);
        if (subscribeResult.Items.Any(item => item.ResultCode is not MqttClientSubscribeResultCode.GrantedQoS0
                and not MqttClientSubscribeResultCode.GrantedQoS1 and not MqttClientSubscribeResultCode.GrantedQoS2))
        {
            throw new InvalidOperationException("MQTT 订阅被拒：凭据或主题前缀不对。");
        }

        // Modbus 主站：先连接，超时 2 秒。
        using System.Net.Sockets.TcpClient socket = new();
        await socket.ConnectAsync(info.Host, info.Port).ConfigureAwait(false);
        socket.ReceiveTimeout = 2000;
        socket.SendTimeout = 2000;
        using ModbusIpMaster master = ModbusIpMaster.CreateIp(socket);

        DateTime deadline = DateTime.UtcNow.AddSeconds(options.Seconds);
        bool? fanDesired = null; // null：还没发过命令。
        int alarmCount = 0;

        while (DateTime.UtcNow < deadline)
        {
            // 取走 MQTT 收到的遥测（只保留最新一份，供对照）。
            while (messages.Reader.TryRead(out string? message))
            {
                int split = message.IndexOf('\n');
                ParseTelemetry(message[..split], message[(split + 1)..], topicsByDevice, latestMqtt);
            }

            // Modbus：按点位分组读取。一次读相邻地址，避免把不同轮次的值拼在一起。
            Dictionary<string, double> values = ReadValues(master, info.UnitId, readings);
            bool anyOverLimit = false;
            foreach (Point point in readings)
            {
                double value = values[point.Name];
                bool alarm = point.IsTemperature && value >= options.LimitC;
                anyOverLimit |= alarm;
                if (alarm)
                {
                    alarmCount++;
                }

                Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {point.Name} = {value:F1} {point.Unit}"
                    + (alarm ? "  ← 超限" : "")
                    + (latestMqtt.TryGetValue(point.Name, out JsonElement last) ? $"   MQTT 最近 {last}" : string.Empty));
            }

            if (options.SendCommand && fanCommandTopic is not null && anyOverLimit != fanDesired)
            {
                // 任一温度超限就开风机；全部回落后停风机。只在状态变化时发，免得每秒重复下命令。
                await SendCommandAsync(mqtt, fanCommandTopic,
                    anyOverLimit ? """{"tags":{"run":1,"speedSetpoint":80}}""" : """{"tags":{"run":0}}""").ConfigureAwait(false);
                fanDesired = anyOverLimit;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(options.IntervalMs)).ConfigureAwait(false);
        }

        Console.WriteLine($"结束：共轮询 {options.Seconds} 秒，超限 {alarmCount} 次。");
        await mqtt.DisconnectAsync().ConfigureAwait(false);

        // 退出登录：会话 Cookie 失效，不留在服务端。
        using HttpResponseMessage logout = await http.PostAsync("/api/auth/logout", content: null).ConfigureAwait(false);
        if (!logout.IsSuccessStatusCode)
        {
            Console.Error.WriteLine($"退出登录失败：HTTP {(int)logout.StatusCode}");
        }
    }

    private static async Task LoginAsync(HttpClient http, string userName, string password)
    {
        using HttpResponseMessage response = await http.PostAsJsonAsync("/api/auth/login",
            new { userName, password }).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"登录失败：HTTP {(int)response.StatusCode}");
        }
    }

    private static async Task<T> GetAsync<T>(HttpClient http, string path)
    {
        using HttpResponseMessage response = await http.GetAsync(path).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"GET {path} 失败：HTTP {(int)response.StatusCode}");
        }

        T? value = await response.Content.ReadFromJsonAsync<T>().ConfigureAwait(false);
        return value ?? throw new InvalidOperationException($"GET {path} 返回了空内容。");
    }

    private static Dictionary<string, double> ReadValues(ModbusIpMaster master, int unitId, IReadOnlyList<Point> points)
    {
        Dictionary<string, double> result = new(StringComparer.Ordinal);
        // 合并成一个窗口，一次读取（点数不超过 100，地址跨度为实际点位范围）。
        int low = points.Min(point => point.Offset);
        int high = points.Max(point => point.Offset + point.WordCount);
        ushort[] registers = master.ReadHoldingRegisters((byte)unitId, (ushort)low, (ushort)(high - low));
        foreach (Point point in points)
        {
            ushort[] raw = registers[(point.Offset - low)..(point.Offset - low + point.WordCount)];
            result[point.Name] = point.Decode(raw);
        }

        return result;
    }

    private static async Task SendCommandAsync(IMqttClient mqtt, string topic, string payload)
    {
        MqttApplicationMessage message = new MqttApplicationMessageBuilder()
            .WithTopic(topic)
            .WithPayload(payload)
            .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
            .Build();
        MqttClientPublishResult published = await mqtt.PublishAsync(message).ConfigureAwait(false);
        Console.WriteLine($"  → 命令 {topic} {payload}" + (published.IsSuccess ? string.Empty : $"（失败：{published.ReasonCode}）"));
    }

    private static void ParseTelemetry(string topic, string payload, Dictionary<string, string> topicsByDevice, Dictionary<string, JsonElement> latest)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(payload);
        }
        catch (JsonException)
        {
            return;
        }

        using (document)
        {
            if (!document.RootElement.TryGetProperty("tags", out JsonElement tags) || tags.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            if (!topicsByDevice.TryGetValue(topic, out string? device))
            {
                return;
            }

            foreach (JsonProperty property in tags.EnumerateObject())
            {
                // 按「设备.点位」存最新值，和 Modbus 读数并排对照。
                latest[device + "." + property.Name] = property.Value.Clone();
            }
        }
    }

    private static string ReadPassword()
    {
        if (Console.IsInputRedirected)
        {
            return Console.ReadLine() ?? string.Empty;
        }

        System.Text.StringBuilder builder = new();
        while (true)
        {
            ConsoleKeyInfo key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                break;
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                if (builder.Length > 0)
                {
                    builder.Length--;
                }
            }
            else
            {
                builder.Append(key.KeyChar);
            }
        }

        return builder.ToString();
    }
}

/// <summary>命令行参数。</summary>
public sealed record Options(string Url, string User, string RunId, double LimitC, int Seconds, int IntervalMs, bool SendCommand)
{
    /// <summary>解析并校验参数；校验失败抛 <see cref="ArgumentException"/>。</summary>
    public static Options Parse(string[] args)
    {
        string url = "http://127.0.0.1:8080";
        string? user = null;
        string? runId = null;
        double limit = 30.0;
        int seconds = 30;
        int intervalMs = 1000;
        bool sendCommand = false;

        for (int i = 0; i < args.Length; i++)
        {
            string option = args[i];
            string? Next()
            {
                if (i + 1 >= args.Length)
                {
                    throw new ArgumentException($"选项 {option} 缺少值。");
                }

                return args[++i];
            }

            switch (option)
            {
                case "--url": url = Next()!; break;
                case "--user": user = Next(); break;
                case "--run-id": runId = Next(); break;
                case "--limit": limit = double.Parse(Next()!, CultureInfo.InvariantCulture); break;
                case "--seconds": seconds = int.Parse(Next()!, CultureInfo.InvariantCulture); break;
                case "--interval-ms": intervalMs = int.Parse(Next()!, CultureInfo.InvariantCulture); break;
                case "--send-command": sendCommand = true; break;
                case "--help":
                case "-h":
                    throw new ArgumentException(Usage);
                default:
                    throw new ArgumentException($"未知选项：{option}\n{Usage}");
            }
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || uri.Scheme != "http" || uri.Host != "127.0.0.1"
            || uri.Port <= 0 || uri.PathAndQuery != "/" || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new ArgumentException("--url 必须是 http://127.0.0.1:端口");
        }

        if (string.IsNullOrWhiteSpace(user))
        {
            throw new ArgumentException("必须给 --user。\n" + Usage);
        }

        if (string.IsNullOrWhiteSpace(runId) || runId.Length > 80 || runId.Any(c => !(char.IsLetterOrDigit(c) || c is '-' or '_')))
        {
            throw new ArgumentException("--run-id 只允许字母、数字、- 与 _，最多 80 个字符。");
        }

        if (seconds is < 1 or > 3600 || intervalMs is < 100 or > 60000)
        {
            throw new ArgumentException("--seconds 取 1–3600，--interval-ms 取 100–60000。");
        }

        return new Options(url, user.Trim(), runId, limit, seconds, intervalMs, sendCommand);
    }

    /// <summary>用法说明。</summary>
    public const string Usage = """
        用法：dotnet run --project samples/csharp-modbus -- --user <登录名> --run-id <实例ID> [选项]
          --url <地址>        本机仿真服务，默认 http://127.0.0.1:8080（仅限此形式）
          --user <登录名>     实例归属者或参与者
          --run-id <实例ID>   实例页显示的实例 ID
          --limit <℃>         报警阈值，默认 30
          --seconds <秒>      运行时长，默认 30（1–3600）
          --interval-ms <毫秒> 轮询间隔，默认 1000
          --send-command      超限时经 MQTT 给风机下发命令，并停发回退命令
        """;
}

/// <summary>接线单里的一个点位（只保留本示例需要的部分）。</summary>
public sealed class WiringRow
{
    /// <summary>组件 Id。</summary>
    [JsonPropertyName("deviceId")]
    public string DeviceId { get; set; } = string.Empty;

    /// <summary>点位名。</summary>
    [JsonPropertyName("tagName")]
    public string TagName { get; set; } = string.Empty;

    /// <summary>显示名。</summary>
    [JsonPropertyName("displayName")]
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>工程单位。</summary>
    [JsonPropertyName("unit")]
    public string Unit { get; set; } = string.Empty;

    /// <summary>协议数据类型。</summary>
    [JsonPropertyName("dataType")]
    public string DataType { get; set; } = string.Empty;

    /// <summary>读写方向：Read / Write / ReadWrite。</summary>
    [JsonPropertyName("access")]
    public string Access { get; set; } = string.Empty;

    /// <summary>Modbus 映射。</summary>
    [JsonPropertyName("modbus")]
    public List<ModbusMapping> Modbus { get; set; } = [];

    /// <summary>MQTT 映射。</summary>
    [JsonPropertyName("mqtt")]
    public List<MqttMapping> Mqtt { get; set; } = [];
}

/// <summary>接线单里的一条 Modbus 映射。</summary>
public sealed class ModbusMapping
{
    /// <summary>站号。</summary>
    [JsonPropertyName("unitId")]
    public int UnitId { get; set; }

    /// <summary>寄存器区：HoldingRegister / Coil 等。</summary>
    [JsonPropertyName("area")]
    public string Area { get; set; } = string.Empty;

    /// <summary>显示地址，如 40001。</summary>
    [JsonPropertyName("displayAddress")]
    public int DisplayAddress { get; set; }

    /// <summary>零基偏移。</summary>
    [JsonPropertyName("offset")]
    public int Offset { get; set; }

    /// <summary>占用的字数。</summary>
    [JsonPropertyName("wordCount")]
    public int WordCount { get; set; }

    /// <summary>字节序：ABCD / BADC / CDAB / DCBA。</summary>
    [JsonPropertyName("byteOrder")]
    public string ByteOrder { get; set; } = "ABCD";

    /// <summary>换算倍率。</summary>
    [JsonPropertyName("scale")]
    public double Scale { get; set; } = 1;

    /// <summary>换算偏置。</summary>
    [JsonPropertyName("valueOffset")]
    public double ValueOffset { get; set; }

    /// <summary>是否可写。</summary>
    [JsonPropertyName("writable")]
    public bool Writable { get; set; }
}

/// <summary>接线单里的一条 MQTT 映射。</summary>
public sealed class MqttMapping
{
    /// <summary>设备 Id。</summary>
    [JsonPropertyName("deviceId")]
    public string DeviceId { get; set; } = string.Empty;

    /// <summary>遥测主题。</summary>
    [JsonPropertyName("telemetryTopic")]
    public string TelemetryTopic { get; set; } = string.Empty;

    /// <summary>命令主题；只读点位为 null。</summary>
    [JsonPropertyName("commandTopic")]
    public string? CommandTopic { get; set; }

    /// <summary>遥测字段名。</summary>
    [JsonPropertyName("field")]
    public string Field { get; set; } = string.Empty;
}

/// <summary>接线单。</summary>
public sealed class WiringSheet
{
    /// <summary>点位行。</summary>
    [JsonPropertyName("rows")]
    public List<WiringRow> Rows { get; set; } = [];
}

/// <summary>连接信息（只取本示例需要的字段）。</summary>
public sealed class ConnectionInfo
{
    /// <summary>Modbus 主机。</summary>
    [JsonPropertyName("host")]
    public string Host { get; set; } = string.Empty;

    /// <summary>Modbus 端口。</summary>
    [JsonPropertyName("port")]
    public int Port { get; set; }

    /// <summary>站号。</summary>
    [JsonPropertyName("unitId")]
    public int UnitId { get; set; }

    /// <summary>MQTT 主机。</summary>
    [JsonPropertyName("mqttHost")]
    public string MqttHost { get; set; } = string.Empty;

    /// <summary>MQTT 端口。</summary>
    [JsonPropertyName("mqttPort")]
    public int MqttPort { get; set; }

    /// <summary>MQTT 用户名。</summary>
    [JsonPropertyName("mqttUserName")]
    public string? MqttUserName { get; set; }

    /// <summary>MQTT 密码。</summary>
    [JsonPropertyName("mqttPassword")]
    public string? MqttPassword { get; set; }

    /// <summary>主题前缀。</summary>
    [JsonPropertyName("mqttTopicPrefix")]
    public string MqttTopicPrefix { get; set; } = string.Empty;
}

/// <summary>一个可读的保持寄存器点：从接线单推导偏移、字数、字节序与倍率。</summary>
public sealed record Point(string Name, string DataType, string Unit, int Offset, int WordCount, string ByteOrder, double Scale, double ValueOffset)
{
    /// <summary>是不是温度点：只有温度参与超限判定。</summary>
    public bool IsTemperature => Unit == "℃";

    /// <summary>把接线单里该站号下的保持寄存器读点转成 <see cref="Point"/> 列表。</summary>
    public static List<Point> FromWiring(IReadOnlyList<WiringRow> rows, int unitId)
    {
        List<Point> points = [];
        foreach (WiringRow row in rows)
        {
            if (row.Access == "Write")
            {
                continue;
            }

            ModbusMapping? mapping = row.Modbus.FirstOrDefault(item =>
                item.UnitId == unitId && item.Area == "HoldingRegister");
            if (mapping is null)
            {
                continue;
            }

            // 本示例只解码单字与双子（Int16 / UInt16 / Int32 / UInt32），与默认点表吻合。
            if (mapping.WordCount is not (1 or 2) || row.DataType is not ("Int16" or "UInt16" or "Int32" or "UInt32"))
            {
                Console.Error.WriteLine($"跳过不支持的点位 {row.DeviceId}.{row.TagName}（{row.DataType}，{mapping.WordCount} 字）");
                continue;
            }

            points.Add(new Point(row.DeviceId + "." + row.TagName, row.DataType, row.Unit, mapping.Offset,
                mapping.WordCount, mapping.ByteOrder, mapping.Scale, mapping.ValueOffset));
        }

        return points;
    }

    /// <summary>按字节序拼字、按符号解码，再换算成工程值。</summary>
    public double Decode(ushort[] raw)
    {
        ushort first = raw[0];
        ushort last = WordCount > 1 ? raw[1] : (ushort)0;

        // 字内交换（小端字节）。
        if (ByteOrder is "BADC" or "DCBA")
        {
            first = SwapBytes(first);
            last = SwapBytes(last);
        }

        // 字序交换：低字在前（CDAB / DCBA）。
        if (ByteOrder is "CDAB" or "DCBA")
        {
            (first, last) = (last, first);
        }

        double rawValue = WordCount == 1
            ? first
            : ((uint)first << 16) | last;

        // 有符号类型按补码还原负数（Int16 / Int32）；无符号类型保持原值。
        if (DataType == "Int16" && rawValue >= 0x8000)
        {
            rawValue -= 0x1_0000;
        }
        else if (DataType == "Int32" && rawValue >= 0x8000_0000u)
        {
            rawValue -= 0x1_0000_0000;
        }

        return rawValue * Scale + ValueOffset;
    }

    private static ushort SwapBytes(ushort value) => (ushort)((value >> 8) | ((value & 0xFF) << 8));
}
