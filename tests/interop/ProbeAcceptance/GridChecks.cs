using System.Diagnostics;
using Modbus.Device;
using SimYard.Core;
using SimYard.Core.Engine;
using SimYard.Host.Simulation;
using SimYard.Scenes;

namespace ProbeAcceptance;

internal static class GridChecks
{
    // 由规格中的物理坐标推导，不用接线单顺序、设备枚举或协议响应生成答案。
    public static string Id(int i) => $"z{1 + i / 100:D2}-r{1 + i / 10 % 10:D2}-c{1 + i % 10:D2}";

    public static void VerifySheet(WiringSheet sheet, int count)
    {
        VerifyRows(sheet, count);
        // 点数正确、两台温度又恰巧相同，靠计数或比读数都发现不了错接。
        // 保留设备 ID，仅在内存副本里互换两台的协议映射；校验器必须分别拒绝这两种互换。
        DetectSwap((a, b) => a with { Modbus = b.Modbus });
        DetectSwap((a, b) => a with { Mqtt = b.Mqtt });

        void DetectSwap(Func<WiringPoint, WiringPoint, WiringPoint> replace)
        {
            WiringPoint[] rows = sheet.Rows.ToArray();
            (rows[0], rows[1]) = (replace(rows[0], rows[1]), replace(rows[1], rows[0]));
            try
            {
                VerifyRows(sheet with { Rows = rows }, count);
            }
            catch (InvalidDataException)
            {
                return;
            }
            throw new InvalidDataException("undetected-swap");
        }
    }

    private static void VerifyRows(WiringSheet sheet, int count)
    {
        Dictionary<string, WiringPoint> rows = sheet.Rows.ToDictionary(r => r.PointId);
        if (rows.Count != count) throw new InvalidDataException("sheet-count");
        for (int i = 0; i < count; i++)
        {
            string id = Id(i);
            WiringPoint row = rows[id + ".temperature"];
            ModbusMapping m = row.Modbus.Single();
            MqttMapping t = row.Mqtt.Single();
            if (row.DeviceId != id || row.TagName != "temperature" || row.Unit != "℃" ||
                row.DataType != "Int16" || row.Access != "Read" || m.Area != "HoldingRegister" ||
                m.UnitId != 1 || m.Offset != i || m.DisplayAddress != i + 40001 || m.Scale != 0.1 ||
                m.ValueOffset != 0 || m.ByteOrder != "ABCD" || m.WordCount != 1 || m.Writable || t.DeviceId != id ||
                t.TelemetryTopic != $"sim/{sheet.RunId}/{id}/telemetry" || t.Field != "temperature" ||
                t.CommandTopic != null) throw new InvalidDataException($"mapping={id}");
        }
    }

    public static double[] Values(BuiltScene reference, int count)
    {
        Dictionary<string, TagState> states = reference.Engine.Snapshot().ToDictionary(s => s.ComponentId);
        double[] result = new double[count];
        for (int i = 0; i < count; i++)
        {
            TagState state = states[Id(i)];
            if (state.Quality != TagQuality.Good || state.TagName != "temperature" || !double.IsFinite(state.Value))
                throw new InvalidDataException($"reference={Id(i)}");
            result[i] = state.Value;
        }
        return result;
    }

    public static List<double> ReadModbus(ModbusIpMaster master, double[] expected, CancellationToken ct)
    {
        List<double> rtt = [];
        for (int start = 0; start < expected.Length; start += 100)
        {
            ct.ThrowIfCancellationRequested();
            long stamp = Stopwatch.GetTimestamp();
            ushort[] raw = master.ReadHoldingRegisters(1, (ushort)start, 100);
            rtt.Add(Stopwatch.GetElapsedTime(stamp).TotalMilliseconds);
            if (raw.Length != 100) throw new InvalidDataException($"block={start}");
            for (int j = 0; j < raw.Length; j++)
            {
                int i = start + j;
                if ((short)raw[j] != Math.Round(expected[i] / 0.1))
                    throw new InvalidDataException($"modbus={Id(i)} offset={i}");
            }
        }
        return rtt;
    }

    public static string Summary(List<double> samples)
    {
        samples.Sort();
        double P(double percentile) => samples[(int)Math.Ceiling(percentile * samples.Count) - 1];
        return $"n={samples.Count} p50={P(.5):F2} p95={P(.95):F2} p99={P(.99):F2} max={samples[^1]:F2}";
    }
}
