using DreamEda.Console.Banners;

namespace DreamEda.Console;

/// <summary>
/// 控制台大标题（字符画）打印器。
/// 功能描述：程序启动时用字符组合打印“DREAM EDA”大标题。内置多种画法（参考图：方块字、线条字、
/// 数字点阵字、插画 + 渐变），每次运行随机挑一种；也可用 --banner 指定风格。
/// </summary>
public static class Banner
{
    /// <summary>全部可用风格。</summary>
    private static readonly IBannerStyle[] AllStyles =
    {
        new BlockBannerStyle(),
        new SlashBannerStyle(),
        new MatrixBannerStyle(),
        new ArtBannerStyle(),
    };

    /// <summary>
    /// 获取全部风格（只读）。
    /// 功能描述：供帮助文本与日志展示可用风格清单。
    /// </summary>
    public static IReadOnlyList<IBannerStyle> Styles => AllStyles;

    /// <summary>
    /// 获取全部风格的英文标识。
    /// 功能描述：用于 --banner 参数的取值说明。
    /// </summary>
    /// <returns>风格标识列表。</returns>
    public static IReadOnlyList<string> StyleNames() => AllStyles.Select(s => s.Name).ToArray();

    /// <summary>
    /// 选择一种风格。
    /// 功能描述：未指定或指定 random 时随机挑选；指定名称（英文标识或中文名）时精确匹配；
    /// 名称无法识别时回退为随机，并通过 <paramref name="exact"/> 告知调用方。
    /// </summary>
    /// <param name="name">风格名称；为空表示随机。</param>
    /// <param name="exact">是否按名称精确匹配到了风格。</param>
    /// <returns>选中的风格。</returns>
    public static IBannerStyle Pick(string? name, out bool exact)
    {
        exact = true;

        if (string.IsNullOrWhiteSpace(name) || string.Equals(name, "random", StringComparison.OrdinalIgnoreCase))
        {
            exact = false;
            return AllStyles[Random.Shared.Next(AllStyles.Length)];
        }

        var found = AllStyles.FirstOrDefault(s =>
            string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)
            || string.Equals(s.Title, name, StringComparison.OrdinalIgnoreCase));

        if (found is not null)
        {
            return found;
        }

        exact = false;
        return AllStyles[Random.Shared.Next(AllStyles.Length)];
    }

    /// <summary>
    /// 打印大标题。
    /// 功能描述：按参数选定风格并打印字符画与副标题，最后输出一行说明本次使用的风格及其来源（随机/指定）。
    /// </summary>
    /// <param name="subtitle">副标题文本，通常为版本与功能定位。</param>
    /// <param name="styleName">风格名称；为空表示随机。</param>
    /// <returns>实际使用的风格。</returns>
    public static IBannerStyle Print(string subtitle, string? styleName = null)
    {
        var style = Pick(styleName, out var exact);

        Ui.WriteLine();
        style.Print(subtitle);

        var source = exact
            ? "指定"
            : string.IsNullOrWhiteSpace(styleName) || string.Equals(styleName, "random", StringComparison.OrdinalIgnoreCase)
                ? "随机"
                : $"随机（未识别的风格名 {styleName}）";

        Ui.Write("  ", Ui.Dim);
        Ui.WriteLine($"字符画风格：{style.Title}（{style.Name}）· {source} · 可用 --banner {string.Join('/', StyleNames())}", Ui.Dim);
        Ui.WriteLine();

        return style;
    }
}
