using System.Diagnostics;
using System.Text.Json.Nodes;
using DreamEda.Console;
using DreamEda.Core;

namespace DreamEda.Mcp;

/// <summary>
/// MCP 协议处理器。
/// 功能描述：实现 MCP（Model Context Protocol）服务端的核心方法：initialize、ping、tools/list、tools/call，
/// 并在每次接入与调用时通过 <see cref="McpLog"/> 打印彩色日志。传输层（HTTP / stdio）只负责收发 JSON。
/// </summary>
public sealed class McpServer
{
    /// <summary>工具注册表。</summary>
    private readonly McpToolRegistry _registry;

    /// <summary>工具执行器。</summary>
    private readonly McpToolExecutor _executor;

    /// <summary>请求序号计数器。</summary>
    private long _sequence;

    /// <summary>
    /// 构造 MCP 协议处理器。
    /// 功能描述：保存工具注册表与执行器。
    /// </summary>
    /// <param name="registry">工具注册表。</param>
    /// <param name="executor">工具执行器。</param>
    public McpServer(McpToolRegistry registry, McpToolExecutor executor)
    {
        _registry = registry;
        _executor = executor;
    }

    /// <summary>
    /// 获取工具注册表。
    /// 功能描述：供终端命令 mcp tools 展示工具清单。
    /// </summary>
    public McpToolRegistry Registry => _registry;

    /// <summary>
    /// 处理一条已解析的 JSON-RPC 请求。
    /// 功能描述：支持单条请求与批量请求；通知（无 id）不返回响应，返回 null 表示“无需应答”。
    /// </summary>
    /// <param name="request">请求 JSON 节点。</param>
    /// <param name="connection">连接信息，用于日志与客户端识别。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>响应 JSON 节点；通知或全为通知的批量请求返回 null。</returns>
    public async Task<JsonNode?> HandleAsync(JsonNode request, McpConnectionInfo connection, CancellationToken ct)
    {
        switch (request)
        {
            case JsonArray batch:
            {
                var responses = new JsonArray();
                foreach (var item in batch)
                {
                    if (item is JsonObject obj)
                    {
                        var response = await HandleSingleAsync(obj, connection, ct);
                        if (response is not null)
                        {
                            responses.Add(response);
                        }
                    }
                    else
                    {
                        responses.Add(JsonRpc.Error(null, JsonRpc.InvalidRequest, "批量请求中的元素必须是 JSON 对象"));
                    }
                }

                return responses.Count == 0 ? null : responses;

            }

            case JsonObject single:
                return await HandleSingleAsync(single, connection, ct);

            default:
                return JsonRpc.Error(null, JsonRpc.InvalidRequest, "请求必须是 JSON 对象或数组");
        }
    }

    /// <summary>
    /// 处理单条请求。
    /// 功能描述：识别方法名并分发；未知方法返回 -32601；通知直接忽略。
    /// </summary>
    /// <param name="request">请求对象。</param>
    /// <param name="connection">连接信息。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>响应对象；通知返回 null。</returns>
    private async Task<JsonObject?> HandleSingleAsync(JsonObject request, McpConnectionInfo connection, CancellationToken ct)
    {
        var id = request["id"];
        var isNotification = id is null;

        if (!TryGetString(request["method"], out var method))
        {
            return isNotification
                ? null
                : JsonRpc.Error(id, JsonRpc.InvalidRequest, "请求缺少 method 字段");
        }

        if (method.StartsWith("notifications/", StringComparison.Ordinal))
        {
            return null;
        }

        var sequence = Interlocked.Increment(ref _sequence);

        try
        {
            switch (method)
            {
                case "initialize":
                    return HandleInitialize(id, request["params"] as JsonObject, connection);

                case "ping":
                    LogSimpleCall(connection, sequence, method, true, 0, "pong");
                    return JsonRpc.Success(id, new JsonObject());

                case "tools/list":
                {
                    var tools = new JsonArray();
                    foreach (var tool in _registry.Tools)
                    {
                        tools.Add(tool.ToJson());
                    }

                    LogSimpleCall(connection, sequence, method, true, 0, $"共 {_registry.Tools.Count} 个工具");
                    return JsonRpc.Success(id, new JsonObject { ["tools"] = tools });
                }

                case "tools/call":
                    return await HandleToolCallAsync(id, request["params"] as JsonObject, connection, sequence, ct);

                default:
                    McpLog.ProtocolError(connection, $"不支持的方法 {method}");
                    return isNotification
                        ? null
                        : JsonRpc.Error(id, JsonRpc.MethodNotFound, $"不支持的方法：{method}");
            }
        }
        catch (OperationCanceledException)
        {
            McpLog.ProtocolError(connection, $"{method} 已取消");
            return isNotification ? null : JsonRpc.Error(id, JsonRpc.InternalError, "请求已取消");
        }
        catch (Exception ex)
        {
            McpLog.ProtocolError(connection, $"{method} 处理异常：{ex.Message}");
            return isNotification ? null : JsonRpc.Error(id, JsonRpc.InternalError, $"内部错误：{ex.Message}");
        }
    }

    /// <summary>
    /// 处理 initialize 请求。
    /// 功能描述：记录客户端信息、协商协议版本、打印接入日志，并返回服务端能力与说明。
    /// </summary>
    /// <param name="id">请求 ID。</param>
    /// <param name="parameters">请求参数。</param>
    /// <param name="connection">连接信息。</param>
    /// <returns>initialize 响应。</returns>
    private static JsonObject HandleInitialize(JsonNode? id, JsonObject? parameters, McpConnectionInfo connection)
    {
        if (parameters?["clientInfo"] is JsonObject clientInfo)
        {
            if (TryGetString(clientInfo["name"], out var clientName))
            {
                connection.ClientName = clientName;
            }

            if (TryGetString(clientInfo["version"], out var clientVersion))
            {
                connection.ClientVersion = clientVersion;
            }
        }

        TryGetString(parameters?["protocolVersion"], out var requestedVersion);
        var protocolVersion = McpProtocol.Negotiate(requestedVersion);
        connection.ProtocolVersion = protocolVersion;

        McpLog.Handshake(connection);

        var result = new JsonObject
        {
            ["protocolVersion"] = protocolVersion,
            ["capabilities"] = new JsonObject
            {
                ["tools"] = new JsonObject { ["listChanged"] = false },
            },
            ["serverInfo"] = new JsonObject
            {
                ["name"] = AppInfo.ServerName,
                ["title"] = AppInfo.ProductName,
                ["version"] = AppInfo.Version,
            },
            ["instructions"] = McpProtocol.Instructions(),
        };

        return JsonRpc.Success(id, result);
    }

    /// <summary>
    /// 处理 tools/call 请求。
    /// 功能描述：定位工具、执行、打印调用日志，并返回 MCP 工具结果（content + isError）。
    /// </summary>
    /// <param name="id">请求 ID。</param>
    /// <param name="parameters">请求参数。</param>
    /// <param name="connection">连接信息。</param>
    /// <param name="sequence">请求序号。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>tools/call 响应。</returns>
    private async Task<JsonObject?> HandleToolCallAsync(
        JsonNode? id,
        JsonObject? parameters,
        McpConnectionInfo connection,
        long sequence,
        CancellationToken ct)
    {
        if (!TryGetString(parameters?["name"], out var toolName))
        {
            McpLog.ProtocolError(connection, "tools/call 缺少 params.name");
            return id is null ? null : JsonRpc.Error(id, JsonRpc.InvalidParams, "缺少 params.name");
        }

        var tool = _registry.Find(toolName);
        if (tool is null)
        {
            McpLog.ProtocolError(connection, $"未知工具 {toolName}");
            return id is null ? null : JsonRpc.Error(id, JsonRpc.InvalidParams, $"未知工具：{toolName}");
        }

        var arguments = parameters?["arguments"] as JsonObject;
        var argumentsSummary = McpToolExecutor.DescribeArguments(arguments);

        var stopwatch = Stopwatch.StartNew();
        var result = await _executor.ExecuteAsync(tool, arguments, ct);
        stopwatch.Stop();

        McpLog.Call(
            connection,
            sequence,
            "tools/call",
            tool.Name,
            argumentsSummary,
            !result.IsError,
            stopwatch.ElapsedMilliseconds,
            Ui.Truncate(result.Text, 240));

        var content = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "text",
                ["text"] = result.Text,
            },
        };

        return JsonRpc.Success(id, new JsonObject
        {
            ["content"] = content,
            ["isError"] = result.IsError,
        });
    }

    /// <summary>
    /// 打印非工具类请求的调用日志。
    /// 功能描述：用于 ping、tools/list 等没有参数体的请求。
    /// </summary>
    /// <param name="connection">连接信息。</param>
    /// <param name="sequence">请求序号。</param>
    /// <param name="method">方法名。</param>
    /// <param name="success">是否成功。</param>
    /// <param name="durationMs">耗时。</param>
    /// <param name="resultSummary">结果摘要。</param>
    private static void LogSimpleCall(McpConnectionInfo connection, long sequence, string method, bool success, long durationMs, string resultSummary)
        => McpLog.Call(connection, sequence, method, null, string.Empty, success, durationMs, resultSummary);

    /// <summary>
    /// 安全读取 JSON 节点的字符串值。
    /// 功能描述：节点不是字符串时返回 false，避免 GetValue 抛异常。
    /// </summary>
    /// <param name="node">JSON 节点。</param>
    /// <param name="value">读取到的字符串。</param>
    /// <returns>读取成功返回 true。</returns>
    private static bool TryGetString(JsonNode? node, out string value)
    {
        if (node is JsonValue jsonValue && jsonValue.TryGetValue<string>(out var text) && text is not null)
        {
            value = text;
            return true;
        }

        value = string.Empty;
        return false;
    }
}
