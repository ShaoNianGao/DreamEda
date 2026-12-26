using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DreamEda.Rag;

/// <summary>
/// 远程 RAG 客户端。
/// 功能描述：通过 HTTP 调用远程 RAG 库。请求体与响应体都是 cat_rag 原有的 JSON 消息格式
/// （POST {基础地址}/api/rag），与进程内直连完全一致；远程地址既可以是另一台 Dream EDA，
/// 也可以是任何实现了同一接口的 RAG 服务。
/// </summary>
public sealed class RemoteRagClient : IRagClient, IDisposable
{
    /// <summary>HTTP 客户端。</summary>
    private readonly HttpClient _http;

    /// <summary>远程基础地址（不含 /api/rag）。</summary>
    public string BaseUrl { get; }

    /// <summary>
    /// 构造远程客户端。
    /// 功能描述：规范化基础地址（去掉末尾斜杠），创建带超时控制的 HTTP 客户端。
    /// </summary>
    /// <param name="baseUrl">远程基础地址，例如 http://127.0.0.1:3088。</param>
    /// <param name="timeout">单次调用超时时间。</param>
    public RemoteRagClient(string baseUrl, TimeSpan? timeout = null)
    {
        BaseUrl = baseUrl.Trim().TrimEnd('/');
        _http = new HttpClient
        {
            Timeout = timeout ?? TimeSpan.FromMinutes(5),
        };
    }

    /// <summary>调用方式。</summary>
    public string Mode => "remote";

    /// <summary>调用方式的中文描述。</summary>
    public string Description => $"远程 HTTP（{BaseUrl}）";

    /// <summary>
    /// 以 JSON 文本调用一个 action。
    /// 功能描述：POST 到 {基础地址}/api/rag；HTTP 失败或响应不是 JSON 时返回 type=error 的响应 JSON。
    /// </summary>
    /// <param name="requestJson">请求 JSON。</param>
    /// <param name="origin">调用来源描述（写日志用）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>响应 JSON。</returns>
    public async Task<string> InvokeJsonAsync(string requestJson, string origin = "remote", CancellationToken ct = default)
    {
        try
        {
            using var content = new StringContent(requestJson, Encoding.UTF8, "application/json");
            using var response = await _http.PostAsync($"{BaseUrl}/api/rag", content, ct);
            var body = await response.Content.ReadAsStringAsync(ct);

            if (!response.IsSuccessStatusCode)
            {
                return ErrorJson($"远程 RAG 返回 HTTP {(int)response.StatusCode}：{Truncate(body, 300)}");
            }

            return string.IsNullOrWhiteSpace(body) ? ErrorJson("远程 RAG 返回空响应") : body;
        }
        catch (Exception ex)
        {
            return ErrorJson($"远程 RAG 调用失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 透传一个 GET 请求到远程。
    /// 功能描述：用于图片、导出文本、整库 ZIP、文档等二进制/文件类接口。
    /// </summary>
    /// <param name="pathAndQuery">相对路径（含查询串），例如 /api/rag/image?kb_id=default&amp;entry_id=xxx。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>状态码、内容类型、响应体与附件文件名。</returns>
    public async Task<(int Status, string ContentType, byte[] Body, string? FileName)> GetAsync(string pathAndQuery, CancellationToken ct = default)
    {
        using var response = await _http.GetAsync($"{BaseUrl}{pathAndQuery}", ct);
        var body = await response.Content.ReadAsByteArrayAsync(ct);
        var contentType = response.Content.Headers.ContentType?.ToString() ?? "application/octet-stream";
        var fileName = response.Content.Headers.ContentDisposition?.FileNameStar
            ?? response.Content.Headers.ContentDisposition?.FileName;
        return ((int)response.StatusCode, contentType, body, fileName?.Trim('"'));
    }

    /// <summary>
    /// 透传一个二进制 POST 请求到远程。
    /// 功能描述：用于上传 ZIP 覆盖知识库。
    /// </summary>
    /// <param name="pathAndQuery">相对路径（含查询串）。</param>
    /// <param name="body">请求体字节。</param>
    /// <param name="contentType">内容类型。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>状态码、内容类型与响应体。</returns>
    public async Task<(int Status, string ContentType, byte[] Body)> PostBytesAsync(string pathAndQuery, byte[] body, string contentType, CancellationToken ct = default)
    {
        using var content = new ByteArrayContent(body);
        content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        using var response = await _http.PostAsync($"{BaseUrl}{pathAndQuery}", content, ct);
        var responseBody = await response.Content.ReadAsByteArrayAsync(ct);
        var responseType = response.Content.Headers.ContentType?.ToString() ?? "application/json; charset=utf-8";
        return ((int)response.StatusCode, responseType, responseBody);
    }

    /// <summary>
    /// 生成错误响应 JSON。
    /// 功能描述：与 cat_rag 的错误响应格式保持一致。
    /// </summary>
    /// <param name="message">错误描述。</param>
    /// <returns>响应 JSON。</returns>
    private static string ErrorJson(string message) => new JsonObject
    {
        ["type"] = "error",
        ["message"] = message,
    }.ToJsonString(new JsonSerializerOptions
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });

    /// <summary>
    /// 截断文本。
    /// 功能描述：错误信息里只带一段响应体，避免刷屏。
    /// </summary>
    /// <param name="text">原始文本。</param>
    /// <param name="max">最大字符数。</param>
    /// <returns>截断后的文本。</returns>
    private static string Truncate(string text, int max)
        => text.Length <= max ? text : text[..max] + "…";

    /// <summary>
    /// 释放 HTTP 客户端。
    /// 功能描述：服务停止或切换调用方式时调用。
    /// </summary>
    public void Dispose() => _http.Dispose();
}
