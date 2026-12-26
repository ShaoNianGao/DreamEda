namespace DreamEda.Console.Banners;

/// <summary>
/// 线条风格大标题（参考图三）。
/// 功能描述：用竖线、斜线与下划线等线条字符拼出细线大字，自上而下按红→橙→黄→绿→青渐变着色，
/// 标题上下各配一条同色系横线。
/// </summary>
public sealed class SlashBannerStyle : IBannerStyle
{
    /// <summary>字形行数。</summary>
    private const int Rows = 5;

    /// <summary>字形宽度（每行字符数）。</summary>
    private const int GlyphWidth = 7;

    /// <summary>
    /// 字形数据：每个字母 5 行、每行 7 个字符，仅使用线条字符。
    /// </summary>
    private static readonly Dictionary<char, string[]> Glyphs = new()
    {
        ['D'] = new[]
        {
            " _____ ",
            @"|     \",
            "|     |",
            "|     /",
            "|_____/",
        },
        ['R'] = new[]
        {
            " _____ ",
            @"|     \",
            "|_____/",
            @"|  \   ",
            @"|   \  ",
        },
        ['E'] = new[]
        {
            " _____ ",
            "|      ",
            "|___   ",
            "|      ",
            "|_____ ",
        },
        ['A'] = new[]
        {
            "  ___  ",
            @" /   \ ",
            @"/_____\",
            @"/     \",
            @"/     \",
        },
        ['M'] = new[]
        {
            " _   _ ",
            @"| \ / |",
            "|  V  |",
            "|     |",
            "|     |",
        },
        [' '] = new[]
        {
            "    ",
            "    ",
            "    ",
            "    ",
            "    ",
        },
    };

    /// <summary>每行使用的渐变颜色，自上而下对应红→橙→黄→绿→青。</summary>
    private static readonly ConsoleColor[] RowColors =
    {
        ConsoleColor.Red,
        ConsoleColor.DarkYellow,
        ConsoleColor.Yellow,
        ConsoleColor.Green,
        ConsoleColor.Cyan,
    };

    /// <inheritdoc />
    public string Name => "slash";

    /// <inheritdoc />
    public string Title => "线条";

    /// <inheritdoc />
    public string Description => "线条字符细线大字，逐行红→橙→黄→绿→青渐变，上下配彩线";

    /// <summary>
    /// 打印线条风格大标题。
    /// 功能描述：先输出顶部红色横线，再逐行输出渐变着色的字符画，最后输出底部青色横线与副标题。
    /// </summary>
    /// <param name="subtitle">副标题文本。</param>
    public void Print(string subtitle)
    {
        var rows = Render("DREAM EDA");
        var width = 0;
        foreach (var row in rows)
        {
            width = Math.Max(width, row.Length);
        }

        Ui.Write("  ", Ui.Dim);
        Ui.WriteLine(new string('─', width), ConsoleColor.Red);

        for (var i = 0; i < rows.Count; i++)
        {
            Ui.Write("  ", Ui.Dim);
            Ui.WriteLine(rows[i], RowColors[i % RowColors.Length]);
        }

        Ui.Write("  ", Ui.Dim);
        Ui.WriteLine(new string('─', width), ConsoleColor.Cyan);

        Ui.Write("  ", Ui.Dim);
        Ui.WriteLine(subtitle, Ui.Dim);
    }

    /// <summary>
    /// 渲染整段文本的线条字符画。
    /// 功能描述：逐行拼接各字母字形，字母之间加 1 个空格分隔。
    /// </summary>
    /// <param name="text">要渲染的文本。</param>
    /// <returns>字符画行列表。</returns>
    private static IReadOnlyList<string> Render(string text)
    {
        var rows = new List<string>(Rows);
        for (var row = 0; row < Rows; row++)
        {
            var parts = new List<string>(text.Length);
            foreach (var ch in text)
            {
                parts.Add(Glyphs.TryGetValue(ch, out var glyph) ? glyph[row] : new string(' ', GlyphWidth));
            }

            rows.Add(string.Join(' ', parts));
        }

        return rows;
    }
}
