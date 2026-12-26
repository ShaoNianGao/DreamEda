using System.Text.Json;
using System.Text.Json.Nodes;

namespace DreamEda.Rag;

/// <summary>
/// RAG 调用结果。
/// 功能描述：把 cat_rag 的 { type, action, request_id, message, data } 响应解析成便于终端与 MCP 使用的结构。
/// </summary>
public sealed class RagCallResult
{
    /// <summary>消息类型：response / error / progress。</summary>
    public required string Type { get; init; }

    /// <summary>对应的 action。</summary>
    public string Action { get; init; } = "";

    /// <summary>消息文本。</summary>
    public string Message { get; init; } = "";

    /// <summary>业务数据；可能为 null。</summary>
    public JsonNode? Data { get; init; }

    /// <summary>原始响应 JSON。</summary>
    public required string Raw { get; init; }

    /// <summary>是否成功（type=response）。</summary>
    public bool Ok => string.Equals(Type, "response", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 读取 data 中的字符串字段。
    /// 功能描述：字段不存在或不是字符串时返回 null。
    /// </summary>
    /// <param name="name">字段名。</param>
    /// <returns>字符串值或 null。</returns>
    public string? GetString(string name)
        => Data is JsonObject obj && obj[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>
    /// 读取 data 中的整数字段。
    /// 功能描述：字段不存在或不是数字时返回 null。
    /// </summary>
    /// <param name="name">字段名。</param>
    /// <returns>整数值或 null。</returns>
    public int? GetInt(string name)
    {
        if (Data is not JsonObject obj || obj[name] is not JsonValue value)
        {
            return null;
        }

        if (value.TryGetValue<int>(out var number))
        {
            return number;
        }

        return value.TryGetValue<string>(out var text) && int.TryParse(text, out var parsed) ? parsed : null;
    }

    /// <summary>
    /// 读取 data 中的布尔字段。
    /// 功能描述：字段不存在或不是布尔时返回 null。
    /// </summary>
    /// <param name="name">字段名。</param>
    /// <returns>布尔值或 null。</returns>
    public bool? GetBool(string name)
        => Data is JsonObject obj && obj[name] is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : null;

    /// <summary>
    /// 读取 data 中的数组字段。
    /// 功能描述：字段不存在或不是数组时返回 null。
    /// </summary>
    /// <param name="name">字段名。</param>
    /// <returns>数组节点或 null。</returns>
    public JsonArray? GetArray(string name)
        => Data is JsonObject obj && obj[name] is JsonArray array ? array : null;

    /// <summary>
    /// 把 data 序列化为缩进 JSON，便于终端展示。
    /// 功能描述：data 为 null 时返回空串。
    /// </summary>
    /// <returns>缩进 JSON 文本。</returns>
    public string PrettyData()
        => Data is null
            ? string.Empty
            : Data.ToJsonString(new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            });
}

/// <summary>
/// RAG 客户端接口。
/// 功能描述：本地进程内直连与远程 HTTP 实现同一个接口——输入输出都是 cat_rag 原有的 JSON 消息格式，
/// 因此切换调用方式不影响上层（终端指令、MCP 工具、Web 页面）。
/// </summary>
public interface IRagClient
{
    /// <summary>调用方式：local 或 remote。</summary>
    string Mode { get; }

    /// <summary>调用方式的中文描述。</summary>
    string Description { get; }

    /// <summary>
    /// 以 JSON 文本调用一个 action。
    /// 功能描述：请求与响应都是 { action, request_id, data } / { type, action, request_id, message, data }。
    /// </summary>
    /// <param name="requestJson">请求 JSON。</param>
    /// <param name="origin">调用来源描述（写日志用）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>响应 JSON。</returns>
    Task<string> InvokeJsonAsync(string requestJson, string origin = "in-process", CancellationToken ct = default);

    /// <summary>
    /// 以 action + 参数对象调用。
    /// 功能描述：组装请求 JSON、调用并解析响应；任何异常都转成 type=error 的结果而不是抛出。
    /// </summary>
    /// <param name="action">action 名称。</param>
    /// <param name="data">参数对象；可为空。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>调用结果。</returns>
    async Task<RagCallResult> CallAsync(string action, JsonObject? data = null, CancellationToken ct = default)
    {
        var request = new JsonObject
        {
            ["action"] = action,
            ["request_id"] = Guid.NewGuid().ToString("N")[..12],
            ["data"] = data ?? new JsonObject(),
        };

        string raw;
        try
        {
            raw = await InvokeJsonAsync(request.ToJsonString(), "in-process", ct);
        }
        catch (Exception ex)
        {
            return new RagCallResult
            {
                Type = "error",
                Action = action,
                Message = $"RAG 调用失败：{ex.Message}",
                Data = null,
                Raw = string.Empty,
            };
        }

        return Parse(raw, action);
    }

    /// <summary>
    /// 解析响应 JSON。
    /// 功能描述：无法解析时返回 type=error 的结果，原始文本保留在 Raw 中。
    /// </summary>
    /// <param name="raw">响应 JSON。</param>
    /// <param name="action">请求的 action（解析失败时用于回填）。</param>
    /// <returns>调用结果。</returns>
    static RagCallResult Parse(string raw, string action)
    {
        try
        {
            if (JsonNode.Parse(raw) is JsonObject obj)
            {
                return new RagCallResult
                {
                    Type = obj["type"]?.GetValue<string>() ?? "error",
                    Action = obj["action"]?.GetValue<string>() ?? action,
                    Message = obj["message"]?.GetValue<string>() ?? "",
                    Data = obj["data"]?.DeepClone(),
                    Raw = raw,
                };
            }
        }
        catch (Exception)
        {
            // 落到下面的错误结果
        }

        return new RagCallResult
        {
            Type = "error",
            Action = action,
            Message = $"RAG 响应不是合法 JSON：{raw[..Math.Min(200, raw.Length)]}",
            Data = null,
            Raw = raw,
        };
    }
}
