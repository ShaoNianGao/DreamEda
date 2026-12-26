using System.Text;

namespace DreamEda.Console;

/// <summary>
/// 控制台彩色输出工具类。
/// 功能描述：统一封装本程序所有控制台输出，负责颜色控制、线程安全（HTTP MCP 多线程并发写日志）
/// 以及输出目标切换（普通模式写 stdout；stdio MCP 模式下协议占用 stdout，日志改写 stderr）。
/// </summary>
public static class Ui
{
    /// <summary>全局输出锁，保证多线程日志不互相穿插。</summary>
    private static readonly object Gate = new();

    /// <summary>当前输出目标，默认标准输出。</summary>
    private static TextWriter _output = System.Console.Out;

    /// <summary>是否启用彩色输出。</summary>
    private static bool _useColor = true;

    /// <summary>当前正在等待输入的提示符文本；为 null 表示不在等待输入。</summary>
    private static string? _activePrompt;

    /// <summary>主题色：普通文本。</summary>
    public const ConsoleColor Text = ConsoleColor.Gray;

    /// <summary>主题色：次要文本（提示、注释）。</summary>
    public const ConsoleColor Dim = ConsoleColor.DarkGray;

    /// <summary>主题色：强调（命令、参数、地址）。</summary>
    public const ConsoleColor Accent = ConsoleColor.Cyan;

    /// <summary>主题色：成功。</summary>
    public const ConsoleColor Success = ConsoleColor.Green;

    /// <summary>主题色：警告。</summary>
    public const ConsoleColor Warn = ConsoleColor.Yellow;

    /// <summary>主题色：错误。</summary>
    public const ConsoleColor Error = ConsoleColor.Red;

    /// <summary>主题色：MCP 相关。</summary>
    public const ConsoleColor Mcp = ConsoleColor.Magenta;

    /// <summary>
    /// 配置输出目标与颜色开关。
    /// 功能描述：在程序启动时调用一次，决定日志写到哪里、是否上色。
    /// </summary>
    /// <param name="output">输出目标文本写入器。</param>
    /// <param name="useColor">是否启用彩色输出。</param>
    public static void Configure(TextWriter output, bool useColor)
    {
        lock (Gate)
        {
            _output = output;
            _useColor = useColor;
        }
    }

    /// <summary>
    /// 获取当前是否启用彩色输出。
    /// 功能描述：供其他模块判断是否需要输出 ANSI/颜色信息。
    /// </summary>
    /// <returns>启用彩色返回 true。</returns>
    public static bool ColorEnabled
    {
        get { lock (Gate) { return _useColor; } }
    }

    /// <summary>
    /// 输出一段文本（不换行），可指定颜色。
    /// 功能描述：所有输出的最底层方法，内部加锁并负责颜色还原。
    /// </summary>
    /// <param name="text">要输出的文本。</param>
    /// <param name="color">文本颜色；为 null 时使用当前控制台颜色。</param>
    public static void Write(string text, ConsoleColor? color = null)
    {
        lock (Gate)
        {
            if (color.HasValue && _useColor)
            {
                System.Console.ForegroundColor = color.Value;
            }

            _output.Write(text);

            if (color.HasValue && _useColor)
            {
                System.Console.ResetColor();
            }

            _output.Flush();
        }
    }

    /// <summary>
    /// 输出一行文本，可指定颜色。
    /// 功能描述：<see cref="Write"/> 的换行版本。
    /// </summary>
    /// <param name="text">要输出的文本，默认为空行。</param>
    /// <param name="color">文本颜色。</param>
    public static void WriteLine(string text = "", ConsoleColor? color = null)
    {
        Write(text + Environment.NewLine, color);
    }

    /// <summary>
    /// 输出带标签的一行日志，例如“[信息] xxx”。
    /// 功能描述：用于分类日志，标签使用指定颜色，消息正文使用普通色。
    /// </summary>
    /// <param name="tag">标签文本，不含方括号。</param>
    /// <param name="tagColor">标签颜色。</param>
    /// <param name="message">消息正文。</param>
    public static void Tag(string tag, ConsoleColor tagColor, string message)
    {
        lock (Gate)
        {
            Write("[", Dim);
            Write(tag, tagColor);
            Write("] ", Dim);
            WriteLine(message, Text);
        }
    }

    /// <summary>
    /// 输出“信息”级别日志。
    /// 功能描述：一般性流程说明。
    /// </summary>
    /// <param name="message">消息正文。</param>
    public static void Info(string message) => Tag("信息", Accent, message);

    /// <summary>
    /// 输出“成功”级别日志。
    /// 功能描述：表示某一步骤通过。
    /// </summary>
    /// <param name="message">消息正文。</param>
    public static void Ok(string message) => Tag("通过", Success, message);

    /// <summary>
    /// 输出“警告”级别日志。
    /// 功能描述：表示流程可继续但存在需要注意的情况。
    /// </summary>
    /// <param name="message">消息正文。</param>
    public static void Warning(string message) => Tag("警告", Warn, message);

    /// <summary>
    /// 输出“错误”级别日志。
    /// 功能描述：表示某一步骤失败。
    /// </summary>
    /// <param name="message">消息正文。</param>
    public static void ErrorLine(string message) => Tag("失败", Error, message);

    /// <summary>
    /// 输出带时间戳的 MCP 日志行。
    /// 功能描述：MCP 接入/调用日志专用，格式为“[MCP 接入] 12:34:56 xxx”。
    /// 日志块打印完成后由调用方调用 <see cref="Reprompt"/> 重绘提示符。
    /// </summary>
    /// <param name="tag">MCP 标签文本，例如“MCP 接入”“MCP 调用”。</param>
    /// <param name="tagColor">标签颜色。</param>
    /// <param name="message">消息正文。</param>
    public static void McpLine(string tag, ConsoleColor tagColor, string message)
    {
        lock (Gate)
        {
            Write("[", Dim);
            Write(tag, tagColor);
            Write("] ", Dim);
            Write(DateTime.Now.ToString("HH:mm:ss"), Dim);
            Write(" ", Dim);
            WriteLine(message, Text);
        }
    }

    /// <summary>
    /// 重绘当前提示符。
    /// 功能描述：后台线程打印日志后调用，保证用户正在输入的那一行不被日志打断；
    /// 当前没有等待输入时不做任何事。
    /// </summary>
    public static void Reprompt()
    {
        lock (Gate)
        {
            if (_activePrompt is not null)
            {
                Write(_activePrompt, Accent);
            }
        }
    }

    /// <summary>
    /// 输出一条水平分隔线，可带标题。
    /// 功能描述：用于分隔控制台中的不同区块。
    /// </summary>
    /// <param name="title">标题文本；为 null 时输出纯分隔线。</param>
    /// <param name="color">标题颜色。</param>
    public static void Rule(string? title = null, ConsoleColor color = Accent)
    {
        lock (Gate)
        {
            if (string.IsNullOrEmpty(title))
            {
                WriteLine(new string('─', 72), Dim);
                return;
            }

            Write("── ", Dim);
            Write(title, color);
            WriteLine(" " + new string('─', Math.Max(4, 68 - title.Length)), Dim);
        }
    }

    /// <summary>
    /// 输出“键: 值”一行，键与值使用不同颜色。
    /// 功能描述：用于展示状态信息、连接地址等。
    /// </summary>
    /// <param name="key">键名。</param>
    /// <param name="value">值文本。</param>
    /// <param name="valueColor">值颜色。</param>
    /// <param name="indent">左侧缩进空格数。</param>
    public static void KeyValue(string key, string value, ConsoleColor valueColor = Text, int indent = 2)
    {
        lock (Gate)
        {
            Write(new string(' ', indent), Dim);
            Write(key.PadRight(16), Dim);
            WriteLine(value, valueColor);
        }
    }

    /// <summary>
    /// 输出多行文本块，保留原始换行。
    /// 功能描述：用于打印 CLI 原始输出、JSON 内容等。
    /// </summary>
    /// <param name="text">文本内容。</param>
    /// <param name="color">文本颜色。</param>
    public static void Block(string text, ConsoleColor color = Text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            WriteLine(line, color);
        }
    }

    /// <summary>
    /// 显示彩色提示符并读取一行用户输入。
    /// 功能描述：终端命令循环使用；读取失败（输入流关闭）返回 null。
    /// 读取期间记录当前提示符，MCP 后台日志打印后会重绘提示符。
    /// </summary>
    /// <param name="prompt">提示符文本。</param>
    /// <returns>用户输入的原始行；输入流结束时返回 null。</returns>
    public static string? ReadLine(string prompt)
    {
        lock (Gate)
        {
            _activePrompt = prompt;
            Write(prompt, Accent);
        }

        try
        {
            return System.Console.In.ReadLine();
        }
        finally
        {
            lock (Gate)
            {
                _activePrompt = null;
            }
        }
    }

    /// <summary>
    /// 把长文本截断为适合日志展示的短文本。
    /// 功能描述：MCP 调用日志打印参数/结果摘要时使用，避免刷屏。
    /// </summary>
    /// <param name="text">原始文本。</param>
    /// <param name="maxLength">最大保留字符数。</param>
    /// <returns>截断后的文本；超长时以“…”结尾。</returns>
    public static string Truncate(string? text, int maxLength = 240)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var normalized = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return normalized.Length <= maxLength
            ? normalized
            : normalized[..maxLength] + "…";
    }

    /// <summary>
    /// 清空控制台屏幕。
    /// 功能描述：对应终端命令 clear；输出被重定向时不做任何事。
    /// </summary>
    public static void Clear()
    {
        try
        {
            if (!System.Console.IsOutputRedirected)
            {
                System.Console.Clear();
            }
        }
        catch (IOException)
        {
            // 某些宿主不支持清屏，忽略即可
        }
    }

    /// <summary>
    /// 尝试把一段文本解析为 JSON 并以缩进格式重新输出。
    /// 功能描述：用于把 CLI 返回的紧凑 JSON 展示得更易读；不是 JSON 时返回 false。
    /// </summary>
    /// <param name="text">待解析文本。</param>
    /// <param name="pretty">解析成功时返回缩进后的 JSON。</param>
    /// <returns>解析成功返回 true。</returns>
    public static bool TryPrettyJson(string text, out string pretty)
    {
        pretty = text;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(text);
            pretty = JsonSerializerOptionsHelper.Pretty(doc.RootElement);
            return true;
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// JSON 序列化辅助。
    /// 功能描述：集中提供缩进序列化配置，供日志与结果展示复用。
    /// </summary>
    private static class JsonSerializerOptionsHelper
    {
        /// <summary>缩进输出配置。</summary>
        private static readonly System.Text.Json.JsonSerializerOptions Options = new()
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        /// <summary>
        /// 把 JSON 元素序列化为缩进文本。
        /// 功能描述：内部使用宽松编码器，避免中文被转义成 \uXXXX。
        /// </summary>
        /// <param name="element">JSON 元素。</param>
        /// <returns>缩进后的 JSON 文本。</returns>
        public static string Pretty(System.Text.Json.JsonElement element)
        {
            return System.Text.Json.JsonSerializer.Serialize(element, Options);
        }
    }
}
