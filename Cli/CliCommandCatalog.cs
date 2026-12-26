using System.Text.RegularExpressions;

namespace DreamEda.Cli;

/// <summary>
/// CLI 命令条目。
/// 功能描述：描述嘉立创 CLI 的一个命令（或命令分组、全局开关）及其说明文字。
/// </summary>
/// <param name="Name">命令名，例如 open、session list、--search。</param>
/// <param name="Description">命令说明文字。</param>
/// <param name="Group">所属分组名；顶层命令为 null。</param>
/// <param name="IsGroupHeader">是否为分组标题行（例如 session/）。</param>
public sealed record CliCommandEntry(string Name, string Description, string? Group, bool IsGroupHeader)
{
    /// <summary>
    /// 获取用于展示的完整命令名。
    /// 功能描述：子命令返回“分组 子命令”，其余返回命令名本身。
    /// </summary>
    /// <returns>完整命令名。</returns>
    public string FullName() => Group is null ? Name : $"{Group} {Name}";

    /// <summary>
    /// 获取截断后的简短说明。
    /// 功能描述：用于控制台列表展示，避免超长描述换行刷屏。
    /// </summary>
    /// <param name="maxLength">最大字符数。</param>
    /// <returns>简短说明文本。</returns>
    public string ShortDescription(int maxLength = 96)
    {
        var text = Description.Trim();
        return text.Length <= maxLength ? text : text[..maxLength].TrimEnd() + "…";
    }
}

/// <summary>
/// CLI 命令目录。
/// 功能描述：解析嘉立创 CLI 的 --help 输出，得到命令清单与全局开关清单，供 list cli 命令展示。
/// 以本机实测 help 为准（官方在线文档可能落后于已安装版本）。
/// </summary>
public sealed class CliCommandCatalog
{
    /// <summary>子命令名合法性判断：短小的英文小写标识符。</summary>
    private static readonly Regex CommandToken = new(@"^[a-z][a-z0-9._-]{0,23}$", RegexOptions.Compiled);

    /// <summary>解析得到的命令条目（含分组标题）。</summary>
    public IReadOnlyList<CliCommandEntry> Commands { get; }

    /// <summary>解析得到的全局开关条目。</summary>
    public IReadOnlyList<CliCommandEntry> GlobalFlags { get; }

    /// <summary>原始 help 文本。</summary>
    public string RawHelp { get; }

    /// <summary>
    /// 构造命令目录。
    /// 功能描述：由 <see cref="Parse"/> 调用，外部请使用解析方法。
    /// </summary>
    /// <param name="commands">命令条目列表。</param>
    /// <param name="globalFlags">全局开关条目列表。</param>
    /// <param name="rawHelp">原始 help 文本。</param>
    private CliCommandCatalog(IReadOnlyList<CliCommandEntry> commands, IReadOnlyList<CliCommandEntry> globalFlags, string rawHelp)
    {
        Commands = commands;
        GlobalFlags = globalFlags;
        RawHelp = rawHelp;
    }

    /// <summary>
    /// 解析 CLI 的 --help 输出。
    /// 功能描述：识别 Commands 与 Global flags 两个区块，按缩进区分顶层命令、分组与子命令；
    /// 无法识别的缩进行视为上一条说明的续行。
    /// </summary>
    /// <param name="helpText">--help 输出文本。</param>
    /// <returns>解析后的命令目录。</returns>
    public static CliCommandCatalog Parse(string helpText)
    {
        var commands = new List<CliCommandEntry>();
        var flags = new List<CliCommandEntry>();
        var section = Section.None;
        string? currentGroup = null;
        var lastCommandIndex = -1;
        var lastFlagIndex = -1;

        foreach (var rawLine in helpText.Replace("\r\n", "\n").Split('\n'))
        {
            if (rawLine.Trim().Length == 0)
            {
                continue;
            }

            var indent = CountIndent(rawLine);
            var trimmed = rawLine.Trim();

            if (indent == 0)
            {
                if (trimmed.StartsWith("Commands:", StringComparison.OrdinalIgnoreCase))
                {
                    section = Section.Commands;
                    currentGroup = null;
                    lastCommandIndex = -1;
                }
                else if (trimmed.StartsWith("Global flags:", StringComparison.OrdinalIgnoreCase))
                {
                    section = Section.Flags;
                    lastFlagIndex = -1;
                }
                else
                {
                    section = Section.None;
                }

                continue;
            }

            if (section == Section.Commands)
            {
                if (indent == 2)
                {
                    var (token, description) = SplitToken(trimmed);
                    if (token.EndsWith('/'))
                    {
                        currentGroup = token.TrimEnd('/');
                        commands.Add(new CliCommandEntry(currentGroup, description, null, true));
                    }
                    else
                    {
                        currentGroup = null;
                        commands.Add(new CliCommandEntry(token, description, null, false));
                    }

                    lastCommandIndex = commands.Count - 1;
                    continue;
                }

                if (indent is >= 4 and <= 6 && currentGroup is not null)
                {
                    var (token, description) = SplitToken(trimmed);
                    if (CommandToken.IsMatch(token))
                    {
                        commands.Add(new CliCommandEntry(token, description, currentGroup, false));
                        lastCommandIndex = commands.Count - 1;
                        continue;
                    }
                }

                AppendContinuation(commands, lastCommandIndex, trimmed);
                continue;
            }

            if (section == Section.Flags)
            {
                if (indent == 2 && trimmed.StartsWith("--", StringComparison.Ordinal))
                {
                    var (token, description) = SplitToken(trimmed);

                    // 形如“--search <query>”“--mcp stdio|http”：第二个片段是取值占位符，并入名称
                    if (description.Length > 0)
                    {
                        var (placeholder, remainder) = SplitToken(description);
                        var isPlaceholder = (placeholder.StartsWith('<') && placeholder.EndsWith('>'))
                            || (placeholder.Contains('|') && placeholder.Length <= 24);

                        if (isPlaceholder)
                        {
                            token = token + " " + placeholder;
                            description = remainder;
                        }
                    }

                    flags.Add(new CliCommandEntry(token, description, null, false));
                    lastFlagIndex = flags.Count - 1;
                    continue;
                }

                AppendContinuation(flags, lastFlagIndex, trimmed);
            }
        }

        return new CliCommandCatalog(commands, flags, helpText);
    }

    /// <summary>
    /// 统计行首空格数。
    /// 功能描述：help 输出用缩进表达层级，需要精确区分 2 空格与 4 空格。
    /// </summary>
    /// <param name="line">原始行。</param>
    /// <returns>行首空格数量。</returns>
    private static int CountIndent(string line)
    {
        var count = 0;
        while (count < line.Length && line[count] == ' ')
        {
            count++;
        }

        return count;
    }

    /// <summary>
    /// 把一行拆成“名称 + 说明”。
    /// 功能描述：名称是第一个以空白分隔的片段，其余部分作为说明文字。
    /// </summary>
    /// <param name="trimmed">已去除首尾空白的行。</param>
    /// <returns>名称与说明。</returns>
    private static (string Token, string Description) SplitToken(string trimmed)
    {
        var index = 0;
        while (index < trimmed.Length && !char.IsWhiteSpace(trimmed[index]))
        {
            index++;
        }

        var token = trimmed[..index];
        var description = index < trimmed.Length ? trimmed[index..].Trim() : string.Empty;
        return (token, description);
    }

    /// <summary>
    /// 把续行文本追加到指定条目的说明末尾。
    /// 功能描述：help 中超长说明可能折行，需要拼回同一条目。
    /// </summary>
    /// <param name="list">条目列表。</param>
    /// <param name="index">目标条目索引；小于 0 时忽略。</param>
    /// <param name="continuation">续行文本。</param>
    private static void AppendContinuation(List<CliCommandEntry> list, int index, string continuation)
    {
        if (index < 0 || index >= list.Count)
        {
            return;
        }

        var entry = list[index];
        list[index] = entry with { Description = (entry.Description + " " + continuation).Trim() };
    }

    /// <summary>解析过程中的区块枚举。</summary>
    private enum Section
    {
        /// <summary>未进入任何区块。</summary>
        None,

        /// <summary>Commands 区块。</summary>
        Commands,

        /// <summary>Global flags 区块。</summary>
        Flags,
    }
}
