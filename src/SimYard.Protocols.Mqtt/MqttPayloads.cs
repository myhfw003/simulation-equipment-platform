using System.Text.Json;
using SimYard.Core;
using SimYard.Core.Engine;

namespace SimYard.Protocols.Mqtt;

/// <summary>
/// MQTT 载荷的构造与解析。格式见 docs/01-需求规格.md §7.5。
/// </summary>
internal static class MqttPayloads
{
    /// <summary>遥测载荷：<c>{"ts":"...","tags":{...}}</c>，质量非 Good 时附带 <c>quality</c>。</summary>
    public static string Telemetry(DateTimeOffset timestamp, IReadOnlyList<TagState> states)
    {
        var tags = new Dictionary<string, double>(StringComparer.Ordinal);
        var quality = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var state in states)
        {
            tags[state.TagName] = Math.Round(state.Value, 4);

            if (state.Quality != TagQuality.Good)
            {
                quality[state.TagName] = state.Quality.ToString().ToLowerInvariant();
            }
        }

        var payload = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["ts"] = timestamp.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
            ["tags"] = tags,
        };

        if (quality.Count > 0)
        {
            payload["quality"] = quality;
        }

        return JsonSerializer.Serialize(payload);
    }

    /// <summary>命令载荷：<c>{"tags":{"fan":1}}</c>。</summary>
    public static string Command(IReadOnlyDictionary<string, double> tags) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal) { ["tags"] = tags });

    /// <summary>状态载荷：<c>{"online":true}</c>。</summary>
    public static string Status(bool online) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>(StringComparer.Ordinal) { ["online"] = online });

    /// <summary>解析命令载荷。键可以是 <c>tagName</c> 或 <c>component.tagName</c>。</summary>
    public static IReadOnlyDictionary<string, double> ParseCommands(string payload)
    {
        var result = new Dictionary<string, double>(StringComparer.Ordinal);

        if (string.IsNullOrWhiteSpace(payload))
        {
            return result;
        }

        try
        {
            using var document = JsonDocument.Parse(payload);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("tags", out var tags)
                || tags.ValueKind != JsonValueKind.Object)
            {
                return result;
            }

            foreach (var property in tags.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.Number
                    && property.Value.TryGetDouble(out var value))
                {
                    result[property.Name] = value;
                }
            }
        }
        catch (JsonException)
        {
            // 载荷不合法：忽略这一条命令，不影响连接。
        }

        return result;
    }
}
