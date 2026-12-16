using SimYard.Core;
using SimYard.Protocols.Abstractions;
using SimYard.Scenes;

namespace SimYard.DeviceTypes.Tests;

/// <summary>寄存器地址段分配的测试。</summary>
public sealed class AddressAllocatorTests
{
    [Fact]
    public void 组内多台设备按排序键连续分配地址()
    {
        IReadOnlyList<RegisterBinding> bindings = AddressAllocator.Allocate(
        [
            Plan("b", "SN-002", Temperature(), Humidity()),
            Plan("a", "SN-001", Temperature(), Humidity()),
        ]);

        // 排序键决定先后：SN-001 在前。
        Assert.Equal(
            [("a", "temperature"), ("a", "humidity"), ("b", "temperature"), ("b", "humidity")],
            bindings.Select(binding => (binding.ComponentId, binding.TagName)));

        Assert.Equal([40001, 40002, 40003, 40004], bindings.Select(binding => binding.DisplayAddress));
    }

    [Fact]
    public void 布尔点位进线圈区其余进保持寄存器区()
    {
        IReadOnlyList<RegisterBinding> bindings = AddressAllocator.Allocate(
            [Plan("a", "SN-001", Temperature(), Switch())]);

        RegisterBinding temperature = bindings.Single(binding => binding.TagName == "temperature");
        RegisterBinding toggle = bindings.Single(binding => binding.TagName == "run");

        Assert.Equal(RegisterArea.HoldingRegister, temperature.Area);
        Assert.Equal(40001, temperature.DisplayAddress);
        Assert.Equal(RegisterArea.Coil, toggle.Area);
        Assert.Equal(1, toggle.DisplayAddress);
    }

    [Fact]
    public void 多字点位占两个字且不会跨设备拆开()
    {
        IReadOnlyList<RegisterBinding> bindings = AddressAllocator.Allocate(
        [
            Plan("a", "SN-001", Float32()),
            Plan("b", "SN-002", Temperature()),
        ]);

        RegisterBinding wide = bindings.Single(binding => binding.ComponentId == "a");
        Assert.Equal(40001, wide.DisplayAddress);

        // 下一台设备从第三个字开始，不插进 float32 的两字中间。
        RegisterBinding next = bindings.Single(binding => binding.ComponentId == "b");
        Assert.Equal(40003, next.DisplayAddress);
    }

    [Fact]
    public void 同样的设备清单与排序键两次算出的地址完全一致()
    {
        IReadOnlyList<DevicePointPlan> plans =
        [
            Plan("a", "SN-001", Temperature(), Humidity()),
            Plan("b", "SN-002", Temperature(), Humidity()),
            Plan("c", "SN-003", Temperature(), Humidity()),
        ];

        int[] first = AddressAllocator.Allocate(plans).Select(binding => binding.DisplayAddress).ToArray();
        int[] second = AddressAllocator.Allocate(plans).Select(binding => binding.DisplayAddress).ToArray();

        Assert.Equal(first, second);
    }

    [Fact]
    public void 排序键重复时直接报错而不是静默覆盖地址()
    {
        SceneValidationException exception = Assert.Throws<SceneValidationException>(() =>
            AddressAllocator.Allocate(
            [
                Plan("a", "SN-001", Temperature()),
                Plan("b", "SN-001", Temperature()),
            ]));

        Assert.Contains("排序键重复", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 同一设备出现两次时直接报错()
    {
        SceneValidationException exception = Assert.Throws<SceneValidationException>(() =>
            AddressAllocator.Allocate(
            [
                Plan("a", "SN-001", Temperature()),
                Plan("a", "SN-002", Temperature()),
            ]));

        Assert.Contains("出现了两次", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void 点位数据类型无法识别时直接报错()
    {
        DevicePointPlan plan = new()
        {
            ComponentId = "a",
            SortKey = "SN-001",
            Tags = [new DeviceTagDescriptor("temperature", "温度", "Measurement", "Read", "Decimal", "℃", 0, 100, 0.1, 0)],
        };

        SceneValidationException exception = Assert.Throws<SceneValidationException>(() =>
            AddressAllocator.Allocate([plan]));

        Assert.Contains("数据类型无法识别", exception.Message, StringComparison.Ordinal);
    }

    private static DevicePointPlan Plan(string componentId, string sortKey, params DeviceTagDescriptor[] tags) => new()
    {
        ComponentId = componentId,
        SortKey = sortKey,
        Tags = tags,
    };

    private static DeviceTagDescriptor Temperature() =>
        new("temperature", "温度", "Measurement", "Read", nameof(DataType.Int16), "℃", -40, 80, 0.1, 0);

    private static DeviceTagDescriptor Humidity() =>
        new("humidity", "湿度", "Measurement", "Read", nameof(DataType.UInt16), "%RH", 0, 100, 0.1, 0);

    private static DeviceTagDescriptor Switch() =>
        new("run", "启停", "Status", "ReadWrite", nameof(DataType.Bool), "", 0, 1, 1, 0);

    private static DeviceTagDescriptor Float32() =>
        new("power", "功率", "Measurement", "Read", nameof(DataType.Float32), "W", 0, 10000, 1, 0);
}
