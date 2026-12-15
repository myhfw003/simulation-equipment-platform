using SimYard.Core;

namespace SimYard.Core.Tests;

/// <summary>
/// 设备参数的描述约定。参数值一律是数值：模板里的组件参数按数值存，
/// 枚举的选项因此必须能写成数字，界面、模板与设备读到的才是同一个值。
/// </summary>
public sealed class DeviceParameterTests
{
    [Fact]
    public void 数值参数把默认值放在数值位上()
    {
        DeviceParameterDescriptor parameter = DeviceParameter.Number("rampSeconds", "爬升时间", 5, "s", 0.1);

        Assert.Equal(DeviceParameterKind.Number, parameter.Kind);
        Assert.Equal(5, parameter.DefaultNumber);
        Assert.Null(parameter.DefaultText);
        Assert.Equal(0.1, parameter.Min);
        Assert.Null(parameter.Max);
    }

    [Fact]
    public void 枚举参数的默认值是选项本身()
    {
        DeviceParameterDescriptor parameter = DeviceParameter.Choice("exposeQualityPoint", "质量寄存器", ["0", "1"], 1);

        Assert.Equal(DeviceParameterKind.Enum, parameter.Kind);
        Assert.Equal("1", parameter.DefaultText);
        Assert.Null(parameter.DefaultNumber);
    }

    [Fact]
    public void 枚举选项不能是数字以外的文本()
    {
        // 模板里的参数是数值字典，存不下 on / off 这类文本。
        ArgumentException error = Assert.Throws<ArgumentException>(
            () => DeviceParameter.Choice("mode", "模式", ["on", "off"]));
        Assert.Contains("必须是数字", error.Message);
    }

    [Fact]
    public void 枚举默认下标越界要当场报错()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => DeviceParameter.Choice("mode", "模式", ["0", "1"], 2));
    }
}
