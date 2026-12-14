using SimYard.Core;
using SimYard.Protocols.Abstractions;

namespace SimYard.Protocols.ModbusTcp;

/// <summary>
/// 点位绑定到协议地址的索引。启动时建立，运行期按地址反查绑定。
/// </summary>
internal sealed class BindingIndex
{
    private readonly Dictionary<(RegisterArea Area, int Address), Entry> _entries = new();

    /// <summary>建立索引。发现地址冲突或引用了不存在的点位时直接失败。</summary>
    public BindingIndex(IEnumerable<RegisterBinding> bindings, Func<string, string, Tag?> resolveTag)
    {
        foreach (var binding in bindings)
        {
            var tag = resolveTag(binding.ComponentId, binding.TagName)
                ?? throw new InvalidOperationException(
                    $"Modbus 绑定引用了不存在的点位：{binding.ComponentId}.{binding.TagName}");

            var isBit = IsBitArea(binding.Area);
            var span = isBit ? 1 : RegisterCodec.WordCount(tag.DataType);

            if (isBit && tag.DataType != DataType.Bool)
            {
                throw new InvalidOperationException(
                    $"线圈与离散输入只能绑定布尔点位：{binding.ComponentId}.{binding.TagName} 的类型是 {tag.DataType}。");
            }

            for (var i = 0; i < span; i++)
            {
                var address = binding.StartAddress + i;
                var key = (binding.Area, address);

                if (_entries.TryGetValue(key, out var existing))
                {
                    throw new InvalidOperationException(
                        $"Modbus 地址冲突：{binding.Area} 区地址 {address} 同时被 " +
                        $"{existing.Binding.ComponentId}.{existing.Binding.TagName} 与 " +
                        $"{binding.ComponentId}.{binding.TagName} 占用。");
                }

                _entries[key] = new Entry(binding, tag, span);
            }
        }
    }

    /// <summary>按地址取绑定。地址未映射时抛出非法数据地址异常。</summary>
    public Entry GetEntry(RegisterArea area, int address)
    {
        if (!_entries.TryGetValue((area, address), out var entry))
        {
            throw new ModbusException(ModbusExceptionCode.IllegalDataAddress);
        }

        return entry;
    }

    /// <summary>位区域（线圈、离散输入）。</summary>
    public static bool IsBitArea(RegisterArea area) =>
        area is RegisterArea.Coil or RegisterArea.DiscreteInput;

    /// <summary>一个地址对应的绑定。</summary>
    public sealed record Entry(RegisterBinding Binding, Tag Tag, int Span);
}
