using DreamEda.Console;

namespace DreamEda.Mcp;

/// <summary>
/// MCP 接入与调用日志。
/// 功能描述：把“谁接入了、调用了什么工具、传了什么内容、结果如何、耗时多少”用彩色行打印到控制台，
/// 满足 v1.0“当有 MCP 接入/调用时控制台打印对应信息”的要求。
/// 每个日志块打印完成后会重绘终端提示符，避免打断用户正在输入的命令行。
/// </summary>
public static class McpLog
{
    /// <summary>
    /// 打印 MCP 客户端接入日志。
    /// 功能描述：传输层首次发现一个新连接（HTTP 新会话或 stdio 通道就绪）时调用。
    /// </summary>
    /// <param name="connection">连接信息。</param>
    public static void Connected(McpConnectionInfo connection)
    {
        Ui.McpLine("MCP 接入", Ui.Mcp,
            $"连接 {ShortId(connection.ConnectionId)} · 来源 {connection.RemoteEndpoint} · 客户端 {connection.DescribeClient()}");
        Ui.Reprompt();
    }

    /// <summary>
    /// 打印 MCP 握手日志。
    /// 功能描述：initialize 成功后调用，展示客户端名称、版本与协商出的协议版本。
    /// </summary>
    /// <param name="connection">连接信息。</param>
    public static void Handshake(McpConnectionInfo connection)
    {
        Ui.McpLine("MCP 握手", Ui.Mcp,
            $"连接 {ShortId(connection.ConnectionId)} · 客户端 {connection.DescribeClient()} · 协议 {connection.ProtocolVersion ?? "-"}");
        Ui.Reprompt();
    }

    /// <summary>
    /// 打印 MCP 调用日志。
    /// 功能描述：每次请求处理完成后调用，包含来源、工具名、参数摘要、结果摘要与耗时。
    /// </summary>
    /// <param name="connection">连接信息。</param>
    /// <param name="sequence">请求序号。</param>
    /// <param name="method">JSON-RPC 方法名。</param>
    /// <param name="toolName">工具名；非 tools/call 时为 null。</param>
    /// <param name="argumentsSummary">参数摘要。</param>
    /// <param name="success">是否成功。</param>
    /// <param name="durationMs">耗时（毫秒）。</param>
    /// <param name="resultSummary">结果摘要。</param>
    public static void Call(
        McpConnectionInfo connection,
        long sequence,
        string method,
        string? toolName,
        string argumentsSummary,
        bool success,
        long durationMs,
        string resultSummary)
    {
        var target = toolName is null ? method : $"{method} → {toolName}";
        Ui.McpLine("MCP 调用", Ui.Mcp,
            $"#{sequence} · 来源 {connection.RemoteEndpoint}（{connection.DescribeClient()}）· 调用 {target} · {durationMs}ms · "
            + (success ? "成功" : "失败"));

        if (!string.IsNullOrWhiteSpace(argumentsSummary))
        {
            Ui.Write("    内容 ", Ui.Dim);
            Ui.WriteLine(Ui.Truncate(argumentsSummary, 300), Ui.Text);
        }

        if (!string.IsNullOrWhiteSpace(resultSummary))
        {
            Ui.Write("    结果 ", Ui.Dim);
            Ui.WriteLine(Ui.Truncate(resultSummary, 300), success ? Ui.Success : Ui.Error);
        }

        Ui.Reprompt();
    }

    /// <summary>
    /// 打印 MCP 协议级错误日志。
    /// 功能描述：请求无法解析或方法不存在时调用。
    /// </summary>
    /// <param name="connection">连接信息。</param>
    /// <param name="message">错误描述。</param>
    public static void ProtocolError(McpConnectionInfo connection, string message)
    {
        Ui.McpLine("MCP 异常", Ui.Error, $"来源 {connection.RemoteEndpoint} · {Ui.Truncate(message, 200)}");
        Ui.Reprompt();
    }

    /// <summary>
    /// 打印 MCP 连接断开日志。
    /// 功能描述：stdio 通道结束时调用。
    /// </summary>
    /// <param name="connection">连接信息。</param>
    public static void Disconnected(McpConnectionInfo connection)
    {
        Ui.McpLine("MCP 断开", Ui.Dim, $"连接 {ShortId(connection.ConnectionId)} · 来源 {connection.RemoteEndpoint}");
        Ui.Reprompt();
    }

    /// <summary>
    /// 打印 MCP 服务自身的普通信息。
    /// 功能描述：服务启动、停止、端口顺延等事件。
    /// </summary>
    /// <param name="message">消息正文。</param>
    public static void Service(string message)
    {
        Ui.McpLine("MCP 服务", Ui.Mcp, message);
        Ui.Reprompt();
    }

    /// <summary>
    /// 截短连接 ID。
    /// 功能描述：日志中只展示前 8 位，便于阅读。
    /// </summary>
    /// <param name="id">连接 ID。</param>
    /// <returns>短 ID。</returns>
    private static string ShortId(string id) => id.Length <= 8 ? id : id[..8];
}
