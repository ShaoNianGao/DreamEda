namespace DreamEda.Console.Banners;

/// <summary>
/// 方块风格大标题。
/// 功能描述：v1.0 原有风格——用实心方块字符拼出粗体“DREAM EDA”，逐行使用青→蓝→品红渐变色。
/// </summary>
public sealed class BlockBannerStyle : IBannerStyle
{
    /// <summary>每行使用的渐变颜色，自上而下。</summary>
    private static readonly ConsoleColor[] RowColors =
    {
        ConsoleColor.Cyan,
        ConsoleColor.Blue,
        ConsoleColor.Magenta,
        ConsoleColor.Blue,
        ConsoleColor.Cyan,
    };

    /// <inheritdoc />
    public string Name => "block";

    /// <inheritdoc />
    public string Title => "方块";

    /// <inheritdoc />
    public string Description => "实心方块粗体字，逐行青→蓝→品红渐变";

    /// <summary>
    /// 打印方块风格大标题。
    /// 功能描述：渲染“DREAM EDA”字符画，逐行着色后输出副标题。
    /// </summary>
    /// <param name="subtitle">副标题文本。</param>
    public void Print(string subtitle)
    {
        var rows = BlockFont.Render("DREAM EDA");
        for (var i = 0; i < rows.Count; i++)
        {
            Ui.Write("  ", Ui.Dim);
            Ui.WriteLine(rows[i], RowColors[i % RowColors.Length]);
        }

        Ui.WriteLine();
        Ui.Write("  ", Ui.Dim);
        Ui.WriteLine(subtitle, Ui.Dim);
    }
}
