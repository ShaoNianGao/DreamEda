using System.Text.Json.Nodes;

namespace DreamEda.Mcp;

/// <summary>
/// MCP 工具定义。
/// 功能描述：以数据驱动方式描述一个 MCP 工具：名称、说明、输入 Schema，以及“如何把 MCP 参数映射为嘉立创 CLI 参数”。
/// 新增工具只需在注册表里追加一条定义，不需要改协议层代码。
/// </summary>
public sealed class McpToolDefinition
{
    /// <summary>工具名（对外暴露给 MCP 客户端）。</summary>
    public required string Name { get; init; }

    /// <summary>工具标题（简短中文名）。</summary>
    public required string Title { get; init; }

    /// <summary>工具说明：告诉 AI 什么时候用、有什么风险。</summary>
    public required string Description { get; init; }

    /// <summary>输入参数 JSON Schema。</summary>
    public required JsonObject InputSchema { get; init; }

    /// <summary>
    /// 对应的嘉立创 CLI 命令（用于 list cli 展示映射关系）。
    /// 功能描述：RAG 类工具不经过 CLI，这里填说明文字（例如“(RAG 内部调用)”）。
    /// </summary>
    public string CliCommand { get; init; } = "";

    /// <summary>必填参数名列表。</summary>
    public IReadOnlyList<string> RequiredArguments { get; init; } = Array.Empty<string>();

    /// <summary>
    /// 把 MCP 参数对象映射为 CLI 参数列表。
    /// 功能描述：CLI 类工具必填；带 <see cref="Handler"/> 的工具（v1.1 的 RAG 工具）不需要。
    /// </summary>
    public Func<JsonObject, IReadOnlyList<string>>? BuildArgs { get; init; }

    /// <summary>
    /// 直接执行的处理器（v1.1 新增）。
    /// 功能描述：用于不经过嘉立创 CLI 的工具（RAG 入库/检索等）；设置后 <see cref="BuildArgs"/> 被忽略。
    /// </summary>
    public Func<JsonObject, CancellationToken, Task<McpToolResult>>? Handler { get; init; }

    /// <summary>可选：把 MCP 参数映射为写入 CLI 标准输入的内容（用于 --code-file -）。</summary>
    public Func<JsonObject, string?>? BuildStdin { get; init; }

    /// <summary>可选：根据参数决定本次 CLI 调用的超时时间（毫秒）。</summary>
    public Func<JsonObject, int>? ResolveTimeoutMs { get; init; }

    /// <summary>可选：参数合法性校验，返回错误描述表示校验不通过。</summary>
    public Func<JsonObject, string?>? ValidateArguments { get; init; }

    /// <summary>
    /// 生成 tools/list 中的工具条目。
    /// 功能描述：输出符合 MCP 规范的对象（name/title/description/inputSchema）。
    /// </summary>
    /// <returns>工具条目 JSON 对象。</returns>
    public JsonObject ToJson() => new()
    {
        ["name"] = Name,
        ["title"] = Title,
        ["description"] = Description,
        ["inputSchema"] = InputSchema.DeepClone(),
    };
}

/// <summary>
/// MCP 工具注册表。
/// 功能描述：集中登记本服务对外暴露的全部工具，并提供按名称查找的能力。
/// </summary>
public sealed class McpToolRegistry
{
    /// <summary>工具定义列表。</summary>
    private readonly List<McpToolDefinition> _tools = new();

    /// <summary>
    /// 获取全部工具定义（只读）。
    /// 功能描述：供 tools/list 与 mcp tools 命令使用。
    /// </summary>
    public IReadOnlyList<McpToolDefinition> Tools => _tools;

    /// <summary>
    /// 追加一个工具定义。
    /// 功能描述：注册表构建时使用；同名工具会被拒绝。
    /// </summary>
    /// <param name="tool">工具定义。</param>
    public void Add(McpToolDefinition tool)
    {
        if (_tools.Any(t => string.Equals(t.Name, tool.Name, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException($"重复的 MCP 工具名：{tool.Name}");
        }

        _tools.Add(tool);
    }

    /// <summary>
    /// 按名称查找工具定义。
    /// 功能描述：tools/call 时定位工具；名称大小写不敏感。
    /// </summary>
    /// <param name="name">工具名。</param>
    /// <returns>工具定义；未找到返回 null。</returns>
    public McpToolDefinition? Find(string name)
        => _tools.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 查找某个 CLI 命令对应的 MCP 工具名列表。
    /// 功能描述：用于 list cli 展示“该 CLI 接口由哪些 MCP 工具封装”。
    /// </summary>
    /// <param name="cliCommand">CLI 命令，例如 open、session list、doctor。</param>
    /// <returns>工具名列表；没有对应工具时返回空列表。</returns>
    public IReadOnlyList<string> ToolsForCliCommand(string cliCommand)
        => _tools
            .Where(t => string.Equals(t.CliCommand, cliCommand, StringComparison.OrdinalIgnoreCase))
            .Select(t => t.Name)
            .ToList();
}
