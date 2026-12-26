using System.Text.Json;
using System.Text.Json.Nodes;

namespace DreamEda.Mcp;

/// <summary>
/// MCP 标准输入输出传输层。
/// 功能描述：以子进程方式被 MCP 客户端拉起，从标准输入按行读取 JSON-RPC 请求，把响应按行写到标准输出。
/// 该模式下标准输出被协议占用，所有界面与日志输出改走标准错误（由 Program 启动时配置）。
/// </summary>
public sealed class StdioMcpTransport
{
    /// <summary>MCP 协议处理器。</summary>
    private readonly McpServer _server;

    /// <summary>
    /// 构造 stdio 传输层。
    /// 功能描述：保存协议处理器。
    /// </summary>
    /// <param name="server">MCP 协议处理器。</param>
    public StdioMcpTransport(McpServer server)
    {
        _server = server;
    }

    /// <summary>
    /// 运行读写循环直到标准输入结束。
    /// 功能描述：逐行读取请求、交给协议处理器、把响应写回标准输出；输入流结束（EOF）时退出。
    /// </summary>
    /// <param name="ct">取消令牌。</param>
    /// <returns>循环结束后的任务。</returns>
    public async Task RunAsync(CancellationToken ct)
    {
        var connection = new McpConnectionInfo
        {
            ConnectionId = "stdio",
            RemoteEndpoint = "stdio（标准输入输出）",
        };

        McpLog.Connected(connection);
        McpLog.Service("stdio 通道已就绪，等待 MCP 客户端发送请求……");

        while (!ct.IsCancellationRequested)
        {
            string? line;
            try
            {
                line = await System.Console.In.ReadLineAsync(ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (line is null)
            {
                break;
            }

            // 个别客户端（或管道）会在首行带 UTF-8 BOM，这里剥掉以免 JSON 解析失败
            line = line.TrimStart('\uFEFF');

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            JsonNode? request;
            try
            {
                request = JsonNode.Parse(line);
            }
            catch (JsonException ex)
            {
                McpLog.ProtocolError(connection, $"输入不是合法 JSON：{ex.Message}");
                WriteLine(JsonRpc.Error(null, JsonRpc.ParseError, $"输入不是合法 JSON：{ex.Message}"));
                continue;
            }

            if (request is null)
            {
                WriteLine(JsonRpc.Error(null, JsonRpc.InvalidRequest, "请求为空"));
                continue;
            }

            var response = await _server.HandleAsync(request, connection, ct);
            if (response is not null)
            {
                WriteLine(response);
            }
        }

        McpLog.Disconnected(connection);
    }

    /// <summary>
    /// 把响应按行写到标准输出。
    /// 功能描述：MCP stdio 传输要求一条消息一行，写完立即刷新。
    /// </summary>
    /// <param name="node">响应 JSON 节点。</param>
    private static void WriteLine(JsonNode node)
    {
        System.Console.Out.WriteLine(node.ToJsonString());
        System.Console.Out.Flush();
    }
}
