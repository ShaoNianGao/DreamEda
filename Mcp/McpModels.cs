using System.Text.Json.Nodes;
using DreamEda.Core;

namespace DreamEda.Mcp;

/// <summary>
/// MCP 连接信息。
/// 功能描述：描述一个 MCP 客户端连接（HTTP 会话或 stdio 通道），用于在控制台打印“谁接入了、调用了什么”。
/// </summary>
public sealed class McpConnectionInfo
{
    /// <summary>连接标识（HTTP 会话 ID 或 stdio 固定标识）。</summary>
    public required string ConnectionId { get; init; }

    /// <summary>远端地址，例如 127.0.0.1:54321；stdio 通道为文字说明。</summary>
    public required string RemoteEndpoint { get; init; }

    /// <summary>HTTP 请求的 User-Agent；stdio 通道为 null。</summary>
    public string? UserAgent { get; init; }

    /// <summary>客户端名称（来自 initialize 的 clientInfo.name）。</summary>
    public string? ClientName { get; set; }

    /// <summary>客户端版本（来自 initialize 的 clientInfo.version）。</summary>
    public string? ClientVersion { get; set; }

    /// <summary>协商后的协议版本。</summary>
    public string? ProtocolVersion { get; set; }

    /// <summary>接入时间。</summary>
    public DateTime ConnectedAt { get; init; } = DateTime.Now;

    /// <summary>
    /// 生成用于日志的客户端描述。
    /// 功能描述：优先展示 clientInfo，其次展示 User-Agent，最后回退为远端地址。
    /// </summary>
    /// <returns>客户端描述文本。</returns>
    public string DescribeClient()
    {
        if (!string.IsNullOrWhiteSpace(ClientName))
        {
            return string.IsNullOrWhiteSpace(ClientVersion) ? ClientName! : $"{ClientName} {ClientVersion}";
        }

        if (!string.IsNullOrWhiteSpace(UserAgent))
        {
            return UserAgent!;
        }

        return RemoteEndpoint;
    }
}

/// <summary>
/// MCP 工具执行结果。
/// 功能描述：工具执行后返回给客户端的文本内容以及是否为错误结果。
/// </summary>
public sealed class McpToolResult
{
    /// <summary>返回给客户端的文本内容（通常是 CLI 的原始 JSON 输出）。</summary>
    public required string Text { get; init; }

    /// <summary>是否为错误结果（CLI 失败、超时或信封 ok:false）。</summary>
    public bool IsError { get; init; }
}

/// <summary>
/// JSON-RPC 2.0 辅助。
/// 功能描述：集中构造成功/失败响应与标准错误码，避免在协议处理代码中重复拼装。
/// </summary>
public static class JsonRpc
{
    /// <summary>解析错误。</summary>
    public const int ParseError = -32700;

    /// <summary>无效请求。</summary>
    public const int InvalidRequest = -32600;

    /// <summary>方法不存在。</summary>
    public const int MethodNotFound = -32601;

    /// <summary>参数无效。</summary>
    public const int InvalidParams = -32602;

    /// <summary>内部错误。</summary>
    public const int InternalError = -32603;

    /// <summary>
    /// 构造成功响应。
    /// 功能描述：生成 { jsonrpc, id, result } 结构。
    /// </summary>
    /// <param name="id">请求 ID；通知请求为 null。</param>
    /// <param name="result">result 对象。</param>
    /// <returns>响应 JSON 对象。</returns>
    public static JsonObject Success(JsonNode? id, JsonObject result) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id?.DeepClone(),
        ["result"] = result,
    };

    /// <summary>
    /// 构造错误响应。
    /// 功能描述：生成 { jsonrpc, id, error: { code, message, data? } } 结构。
    /// </summary>
    /// <param name="id">请求 ID；未知时为 null。</param>
    /// <param name="code">错误码。</param>
    /// <param name="message">错误描述。</param>
    /// <param name="data">附加数据；可为空。</param>
    /// <returns>响应 JSON 对象。</returns>
    public static JsonObject Error(JsonNode? id, int code, string message, JsonNode? data = null)
    {
        var error = new JsonObject
        {
            ["code"] = code,
            ["message"] = message,
        };

        if (data is not null)
        {
            error["data"] = data.DeepClone();
        }

        return new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id?.DeepClone(),
            ["error"] = error,
        };
    }
}

/// <summary>
/// MCP 协议常量。
/// 功能描述：保存本服务支持的协议版本与默认协议版本。
/// </summary>
public static class McpProtocol
{
    /// <summary>本服务支持的协议版本（按新到旧）。</summary>
    public static readonly IReadOnlyList<string> SupportedVersions = new[]
    {
        "2025-06-18",
        "2025-03-26",
        "2024-11-05",
    };

    /// <summary>客户端请求的版本不受支持时使用的默认版本。</summary>
    public const string LatestVersion = "2025-06-18";

    /// <summary>
    /// 协商协议版本。
    /// 功能描述：客户端请求的版本在支持列表内则原样返回，否则返回本服务最新版本。
    /// </summary>
    /// <param name="requested">客户端请求的版本；可为空。</param>
    /// <returns>协商后的版本。</returns>
    public static string Negotiate(string? requested)
    {
        if (!string.IsNullOrWhiteSpace(requested) && SupportedVersions.Contains(requested))
        {
            return requested;
        }

        return LatestVersion;
    }

    /// <summary>
    /// 生成服务端使用说明。
    /// 功能描述：在 initialize 结果中告诉客户端本服务能做什么、有哪些注意事项。
    /// </summary>
    /// <returns>说明文本。</returns>
    public static string Instructions() =>
        $"""
        {AppInfo.ProductName} v{AppInfo.Version}：嘉立创 EDA 专业版 CLI（lceda-pro / easyeda-pro）的 MCP 桥接服务，外加本地 RAG 知识库工具。
        所有 eda_* 工具都是对本地 CLI 命令的封装，返回 CLI 的统一 JSON 信封；请检查顶层 ok 字段，
        invoke 类工具的 ok:true 只代表代码已执行，业务结果需要查看 value。
        会话约定：一个编辑器窗口 = 一个会话，先用 eda_open 或 eda_session_list 取得 sessionId，再复用它。
        危险操作（session abort、session close --destroy、eda_stop）会关闭窗口或丢弃未保存修改，调用前请确认。
        rag_* 工具用于 RAG 知识库：rag_ingest / rag_ingest_mixed 入库，rag_search（返回相似文本与关联图片）、
        rag_image_search（返回相似图片与关联文本）、rag_keyword_search 检索，rag_status 查看知识库与接口配置。
        不传 kb_id 时使用默认知识库；图片超过 1920x1080 会被整批驳回；重排序接口未配置时检索自动降级并在 rerank.reason 中说明。
        """;
}
