namespace DreamEda.Console;

/// <summary>
/// 字符画风格接口。
/// 功能描述：每种风格实现一种大标题的画法（参考图：方块字、斜线线条字、数字点阵字、插画 + 渐变），
/// 启动时由 <see cref="Banner"/> 随机挑选一种打印。
/// </summary>
public interface IBannerStyle
{
    /// <summary>风格英文标识，用于 --banner 参数（例如 block、slash、matrix、art）。</summary>
    string Name { get; }

    /// <summary>风格中文名，用于控制台展示。</summary>
    string Title { get; }

    /// <summary>风格说明，描述画法与配色特点。</summary>
    string Description { get; }

    /// <summary>
    /// 打印该风格的大标题。
    /// 功能描述：输出字符画本体与副标题；具体排版与配色由各风格自行决定。
    /// </summary>
    /// <param name="subtitle">副标题文本，通常为版本与功能定位。</param>
    void Print(string subtitle);
}

/// <summary>
/// 字符画绘制辅助。
/// 功能描述：提供渐变着色、左右拼版、居中与显示宽度计算等公共能力，供各风格复用。
/// </summary>
public static class BannerPainter
{
    /// <summary>
    /// 按列渐变输出一行文本。
    /// 功能描述：把一行文本按列位置映射到渐变色标，把连续同色的字符合并成一段输出，减少颜色切换次数。
    /// </summary>
    /// <param name="line">要输出的文本行。</param>
    /// <param name="stops">渐变色标（从左到右）。</param>
    /// <param name="totalWidth">渐变覆盖的总宽度（字符数）。</param>
    /// <param name="offset">本行在渐变中的起始列偏移。</param>
    public static void WriteGradientLine(string line, IReadOnlyList<ConsoleColor> stops, int totalWidth, int offset = 0)
    {
        if (line.Length == 0)
        {
            Ui.WriteLine();
            return;
        }

        var start = 0;
        while (start < line.Length)
        {
            var color = ColorAt(start + offset, totalWidth, stops);
            var end = start;
            while (end < line.Length && ColorAt(end + offset, totalWidth, stops) == color)
            {
                end++;
            }

            Ui.Write(line[start..end], color);
            start = end;
        }

        Ui.WriteLine();
    }

    /// <summary>
    /// 计算某一列对应的渐变颜色。
    /// 功能描述：把列位置线性映射到色标区间，返回最接近的色标。
    /// </summary>
    /// <param name="column">列位置。</param>
    /// <param name="totalWidth">渐变总宽度。</param>
    /// <param name="stops">渐变色标。</param>
    /// <returns>该列使用的颜色。</returns>
    private static ConsoleColor ColorAt(int column, int totalWidth, IReadOnlyList<ConsoleColor> stops)
    {
        if (stops.Count == 1 || totalWidth <= 1)
        {
            return stops[0];
        }

        var ratio = Math.Clamp(column / (double)(totalWidth - 1), 0d, 1d);
        var index = (int)Math.Round(ratio * (stops.Count - 1));
        return stops[Math.Clamp(index, 0, stops.Count - 1)];
    }

    /// <summary>
    /// 把两块字符画左右拼成一块。
    /// 功能描述：左侧按固定宽度补齐，右侧紧跟其后；行数不足的一侧用空行补齐。
    /// </summary>
    /// <param name="left">左侧字符画行。</param>
    /// <param name="right">右侧字符画行。</param>
    /// <param name="gap">左右之间的间隔空格数。</param>
    /// <param name="leftWidth">左侧占用宽度；小于左侧实际最宽行时按实际宽度。</param>
    /// <returns>拼接后的行列表。</returns>
    public static IReadOnlyList<string> ComposeSideBySide(
        IReadOnlyList<string> left,
        IReadOnlyList<string> right,
        int gap = 3,
        int leftWidth = 0)
    {
        var width = leftWidth;
        foreach (var line in left)
        {
            width = Math.Max(width, line.Length);
        }

        var rows = Math.Max(left.Count, right.Count);
        var result = new List<string>(rows);
        var separator = new string(' ', Math.Max(0, gap));

        for (var i = 0; i < rows; i++)
        {
            var leftLine = i < left.Count ? left[i].PadRight(width) : new string(' ', width);
            var rightLine = i < right.Count ? right[i] : string.Empty;
            result.Add((leftLine + separator + rightLine).TrimEnd());
        }

        return result;
    }

    /// <summary>
    /// 计算文本在终端中的显示宽度。
    /// 功能描述：中日韩等全角字符按 2 列计算，其余按 1 列，用于居中对齐。
    /// </summary>
    /// <param name="text">文本。</param>
    /// <returns>显示宽度（列数）。</returns>
    public static int DisplayWidth(string text)
    {
        var width = 0;
        foreach (var ch in text)
        {
            width += ch >= 0x2E80 ? 2 : 1;
        }

        return width;
    }

    /// <summary>
    /// 把文本按显示宽度居中。
    /// 功能描述：在总宽度内左右补空格，使文本视觉居中。
    /// </summary>
    /// <param name="text">文本。</param>
    /// <param name="totalWidth">总宽度（列数）。</param>
    /// <returns>居中后的文本。</returns>
    public static string Center(string text, int totalWidth)
    {
        var pad = Math.Max(0, (totalWidth - DisplayWidth(text)) / 2);
        return new string(' ', pad) + text;
    }
}
