namespace DreamEda.Console.Banners;

/// <summary>
/// 插画风格大标题（参考图一）。
/// 功能描述：左侧一幅 ASCII 芯片插画，右侧是方块大字“DREAM EDA”，两者左右拼版后按列做
/// 深蓝→蓝→青→绿→黄的横向渐变着色；顶部左上角带一个标签行。终端较窄时自动改为上下堆叠。
/// </summary>
public sealed class ArtBannerStyle : IBannerStyle
{
    /// <summary>插画占用宽度（列数）。</summary>
    private const int ArtWidth = 22;

    /// <summary>左右拼版所需的最小终端宽度。</summary>
    private const int SideBySideMinConsoleWidth = 92;

    /// <summary>
    /// ASCII 芯片插画：一颗带引脚的双列芯片，内部两个焊盘。
    /// </summary>
    private static readonly string[] ArtLines =
    {
        "    ______________",
        "   |              |",
        "===|  []      []  |===",
        "   |              |",
        "===|  []      []  |===",
        "   |______________|",
    };

    /// <summary>横向渐变色标（从左到右）。</summary>
    private static readonly ConsoleColor[] GradientStops =
    {
        ConsoleColor.DarkBlue,
        ConsoleColor.Blue,
        ConsoleColor.Cyan,
        ConsoleColor.Green,
        ConsoleColor.Yellow,
    };

    /// <inheritdoc />
    public string Name => "art";

    /// <inheritdoc />
    public string Title => "插画";

    /// <inheritdoc />
    public string Description => "ASCII 芯片插画 + 方块大字，横向深蓝→蓝→青→绿→黄渐变";

    /// <summary>
    /// 打印插画风格大标题。
    /// 功能描述：输出标签行、拼版后的渐变字符画与副标题。
    /// </summary>
    /// <param name="subtitle">副标题文本。</param>
    public void Print(string subtitle)
    {
        var title = BlockFont.Render("DREAM EDA");
        var composed = CanPlaceSideBySide()
            ? BannerPainter.ComposeSideBySide(ArtLines, title, gap: 2, leftWidth: ArtWidth)
            : ArtLines.Concat(new[] { string.Empty }).Concat(title).ToList();

        var width = 0;
        foreach (var line in composed)
        {
            width = Math.Max(width, line.Length);
        }

        Ui.Write("  ", Ui.Dim);
        Ui.WriteLine("< dream-eda >", ConsoleColor.Magenta);

        foreach (var line in composed)
        {
            Ui.Write("  ", Ui.Dim);
            BannerPainter.WriteGradientLine(line, GradientStops, width);
        }

        Ui.WriteLine();
        Ui.Write("  ", Ui.Dim);
        Ui.WriteLine(subtitle, Ui.Dim);
    }

    /// <summary>
    /// 判断是否可以把插画与标题左右拼版。
    /// 功能描述：终端宽度足够或输出被重定向时左右拼版，否则改为上下堆叠以避免折行。
    /// </summary>
    /// <returns>可以左右拼版返回 true。</returns>
    private static bool CanPlaceSideBySide()
    {
        try
        {
            if (System.Console.IsOutputRedirected)
            {
                return true;
            }

            return System.Console.WindowWidth >= SideBySideMinConsoleWidth;
        }
        catch (Exception)
        {
            return true;
        }
    }
}
