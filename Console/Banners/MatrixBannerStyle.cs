namespace DreamEda.Console.Banners;

/// <summary>
/// 点阵风格大标题（参考图二）。
/// 功能描述：把每个像素画成一对“88”数字字符，拼出点阵“DREAM EDA”，整体使用黄色；
/// 标题下方按标题宽度居中输出副标题信息行。终端较窄时自动改用单个“8”字符，避免超宽折行。
/// </summary>
public sealed class MatrixBannerStyle : IBannerStyle
{
    /// <summary>点阵行数。</summary>
    private const int Rows = 5;

    /// <summary>点阵列数。</summary>
    private const int Columns = 5;

    /// <summary>使用双字符像素所需的最小终端宽度。</summary>
    private const int WidePixelMinConsoleWidth = 104;

    /// <summary>
    /// 点阵数据：每个字母 5 行 5 列，'#' 表示点亮，'.' 表示空。
    /// </summary>
    private static readonly Dictionary<char, string[]> Bitmaps = new()
    {
        ['D'] = new[]
        {
            "####.",
            "#...#",
            "#...#",
            "#...#",
            "####.",
        },
        ['R'] = new[]
        {
            "####.",
            "#...#",
            "####.",
            "#..#.",
            "#...#",
        },
        ['E'] = new[]
        {
            "#####",
            "#....",
            "####.",
            "#....",
            "#####",
        },
        ['A'] = new[]
        {
            ".###.",
            "#...#",
            "#####",
            "#...#",
            "#...#",
        },
        ['M'] = new[]
        {
            "#...#",
            "##.##",
            "#.#.#",
            "#...#",
            "#...#",
        },
        [' '] = new[]
        {
            "...",
            "...",
            "...",
            "...",
            "...",
        },
    };

    /// <inheritdoc />
    public string Name => "matrix";

    /// <inheritdoc />
    public string Title => "点阵";

    /// <inheritdoc />
    public string Description => "“88”数字点阵字，黄色标题 + 居中信息行";

    /// <summary>
    /// 打印点阵风格大标题。
    /// 功能描述：渲染点阵标题（黄色），随后居中输出副标题。
    /// </summary>
    /// <param name="subtitle">副标题文本。</param>
    public void Print(string subtitle)
    {
        var pixelWidth = ResolvePixelWidth();
        var rows = Render("DREAM EDA", pixelWidth);

        var width = 0;
        foreach (var row in rows)
        {
            width = Math.Max(width, row.Length);
        }

        foreach (var row in rows)
        {
            Ui.Write("  ", Ui.Dim);
            Ui.WriteLine(row, ConsoleColor.Yellow);
        }

        Ui.WriteLine();
        Ui.WriteLine(BannerPainter.Center(subtitle, width + 2), Ui.Text);
    }

    /// <summary>
    /// 渲染整段文本的点阵字符画。
    /// 功能描述：按像素宽度把点阵展开成字符行，字形之间插入间隔。
    /// </summary>
    /// <param name="text">要渲染的文本。</param>
    /// <param name="pixelWidth">单个像素占用的字符数（1 或 2）。</param>
    /// <returns>字符画行列表。</returns>
    private static IReadOnlyList<string> Render(string text, int pixelWidth)
    {
        var on = pixelWidth >= 2 ? "88" : "8";
        var off = new string(' ', pixelWidth);
        var gap = new string(' ', pixelWidth >= 2 ? 2 : 1);

        var rows = new List<string>(Rows);
        for (var row = 0; row < Rows; row++)
        {
            var parts = new List<string>(text.Length);
            foreach (var ch in text)
            {
                var bitmap = Bitmaps.TryGetValue(ch, out var found) ? found : Bitmaps[' '];
                var line = bitmap[row];
                var builder = new System.Text.StringBuilder(Columns * pixelWidth);
                foreach (var cell in line)
                {
                    builder.Append(cell == '#' ? on : off);
                }

                parts.Add(builder.ToString());
            }

            rows.Add(string.Join(gap, parts));
        }

        return rows;
    }

    /// <summary>
    /// 决定单个像素使用几个字符。
    /// 功能描述：终端宽度足够（或输出被重定向）时用“88”双字符像素，否则退回单字符“8”。
    /// </summary>
    /// <returns>像素宽度（1 或 2）。</returns>
    private static int ResolvePixelWidth()
    {
        try
        {
            if (System.Console.IsOutputRedirected)
            {
                return 2;
            }

            return System.Console.WindowWidth >= WidePixelMinConsoleWidth ? 2 : 1;
        }
        catch (Exception)
        {
            return 2;
        }
    }
}
