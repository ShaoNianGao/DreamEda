namespace DreamEda.Console.Banners;

/// <summary>
/// 方块字符画字形表。
/// 功能描述：用实心方块字符（█）拼出 5 行高的粗体字，供“方块”与“插画”两种风格共用。
/// </summary>
public static class BlockFont
{
    /// <summary>字形行数。</summary>
    public const int Rows = 5;

    /// <summary>
    /// 字形数据：每个字母 5 行，未收录的字符按空格处理。
    /// </summary>
    private static readonly Dictionary<char, string[]> Glyphs = new()
    {
        ['D'] = new[]
        {
            "█████ ",
            "██  ██",
            "██  ██",
            "██  ██",
            "█████ ",
        },
        ['R'] = new[]
        {
            "█████ ",
            "██  ██",
            "█████ ",
            "██ ██ ",
            "██  ██",
        },
        ['E'] = new[]
        {
            "██████",
            "██    ",
            "█████ ",
            "██    ",
            "██████",
        },
        ['A'] = new[]
        {
            " ████ ",
            "██  ██",
            "██████",
            "██  ██",
            "██  ██",
        },
        ['M'] = new[]
        {
            "██   ██",
            "███ ███",
            "███████",
            "██ █ ██",
            "██   ██",
        },
        [' '] = new[]
        {
            "   ",
            "   ",
            "   ",
            "   ",
            "   ",
        },
    };

    /// <summary>
    /// 渲染整段文本的字符画。
    /// 功能描述：逐行拼接各字母字形，字母之间加 1 个空格分隔。
    /// </summary>
    /// <param name="text">要渲染的文本。</param>
    /// <returns>字符画行列表（行数恒为 <see cref="Rows"/>）。</returns>
    public static IReadOnlyList<string> Render(string text)
    {
        var rows = new List<string>(Rows);
        for (var row = 0; row < Rows; row++)
        {
            var parts = new List<string>(text.Length);
            foreach (var ch in text)
            {
                parts.Add(Glyphs.TryGetValue(ch, out var glyph) ? glyph[row] : "   ");
            }

            rows.Add(string.Join(' ', parts));
        }

        return rows;
    }
}
