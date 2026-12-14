namespace SimYard.Core;

/// <summary>
/// 点位工程值与协议原始值之间的换算。
/// </summary>
/// <remarks>
/// 约定：原始值 = (工程值 - Offset) / Scale，工程值 = 原始值 * Scale + Offset。
/// 例如温度变送器温度 25.3℃、Scale = 0.1，则原始值为 253。
/// </remarks>
public static class TagValueConverter
{
    /// <summary>工程值转原始值。</summary>
    public static double ToRaw(Tag tag, double engineeringValue)
    {
        if (tag.Scale == 0)
        {
            throw new InvalidOperationException($"点位 {tag.Name} 的换算系数不能为 0。");
        }

        return (engineeringValue - tag.Offset) / tag.Scale;
    }

    /// <summary>原始值转工程值。</summary>
    public static double ToEngineering(Tag tag, double rawValue) => rawValue * tag.Scale + tag.Offset;
}
