using System.Globalization;
using System.Text;

namespace SimYard.Host.Simulation;

/// <summary>
/// 点位历史的 CSV 导出：长表，每帧每个点位一行。
/// 列：elapsedSeconds,simTime,point,value,quality；值为不变文化格式，质量原样。
/// </summary>
internal static class HistoryCsv
{
    /// <summary>拼历史 CSV（UTF-8 带 BOM，便于表格软件识别中文表头）。</summary>
    public static byte[] Build(string runId, IReadOnlyList<HistoryFrame> frames)
    {
        using MemoryStream stream = new();
        using (StreamWriter writer = new(stream, new UTF8Encoding(true), leaveOpen: true) { NewLine = "\r\n" })
        {
            writer.WriteLine("elapsedSeconds,simTime,point,value,quality");
            foreach (HistoryFrame frame in frames)
            {
                foreach ((string point, double value) in frame.Values)
                {
                    string quality = frame.Qualities.TryGetValue(point, out string? q) ? q : string.Empty;
                    writer.WriteLine(string.Join(',',
                        frame.ElapsedSeconds.ToString(CultureInfo.InvariantCulture),
                        frame.SimTime.ToString("O", CultureInfo.InvariantCulture),
                        Cell(point),
                        value.ToString("R", CultureInfo.InvariantCulture),
                        quality));
                }
            }
        }

        return stream.ToArray();
    }

    private static string Cell(string text) =>
        text.Contains(',') || text.Contains('"') || text.Contains('\n')
            ? "\"" + text.Replace("\"", "\"\"") + "\""
            : text;
}
