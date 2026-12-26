using DreamEda.Core;
using RagSystem.Web;

namespace DreamEda.Rag;

/// <summary>
/// Dream EDA 的 RAG Web 后端。
/// 功能描述：把 cat_rag 自带的 Web 服务（<see cref="RagWebServer"/>）接到 Dream EDA 的 RAG 服务上——
/// action 调用走当前生效的 <see cref="IRagClient"/>（进程内直连或远程 HTTP）；
/// 远程模式下图片、导出、整库 ZIP、文档等接口直接透传给远程 RAG 库；
/// 状态信息里的服务名、版本号与 MCP 端点取自 Dream EDA 自身。
/// 这样 Web 服务的协议层代码只有 cat_rag 里的一份，Dream EDA 不再重复实现。
/// </summary>
public sealed class RagWebBackend : IRagWebBackend
{
    /// <summary>所属的 RAG 服务。</summary>
    private readonly RagService _service;

    /// <summary>
    /// 构造 Web 后端。
    /// 功能描述：只保存 RAG 服务引用；各项状态在每次请求时实时读取，因此切换调用方式后无需重建后端。
    /// </summary>
    /// <param name="service">所属的 RAG 服务。</param>
    public RagWebBackend(RagService service)
    {
        _service = service;
    }

    /// <summary>服务名（dream-eda）。</summary>
    public string ServerName => AppInfo.ServerName;

    /// <summary>服务版本号。</summary>
    public string Version => AppInfo.Version;

    /// <summary>MCP 端点；未启动 MCP 服务时为 null。</summary>
    public string? McpEndpoint => _service.McpEndpoint;

    /// <summary>RAG 服务是否已启动。</summary>
    public bool IsRunning => _service.IsRunning;

    /// <summary>调用方式：local 或 remote。</summary>
    public string Mode => _service.Client.Mode;

    /// <summary>调用方式的中文描述。</summary>
    public string Description => _service.Client.Description;

    /// <summary>当前是否为远程模式（远程模式下二进制/文件类接口走透传）。</summary>
    public bool IsRemote => _service.Client is RemoteRagClient;

    /// <summary>本地 RAG 库是否已初始化。</summary>
    public bool LocalInitialized => _service.LocalInitialized;

    /// <summary>RAG 数据根目录。</summary>
    public string? DataRoot => _service.DataRoot;

    /// <summary>默认知识库 ID。</summary>
    public string? DefaultKnowledgeBase => _service.Options.DefaultKnowledgeBase;

    /// <summary>RAG 内部日志文件。</summary>
    public string? LogFile => _service.LogFile;

    /// <summary>
    /// 以 JSON 文本调用一个 action。
    /// 功能描述：转发给当前生效的客户端（进程内直连或远程 HTTP），两种方式接口完全一致。
    /// </summary>
    /// <param name="requestJson">请求 JSON。</param>
    /// <param name="origin">调用来源描述（写日志用）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>响应 JSON。</returns>
    public Task<string> InvokeJsonAsync(string requestJson, string origin, CancellationToken ct)
        => _service.Client.InvokeJsonAsync(requestJson, origin, ct);

    /// <summary>
    /// 把一个 GET 请求透传给远程 RAG 库。
    /// 功能描述：用于图片、导出文本、整库 ZIP、文档等二进制/文件类接口。
    /// </summary>
    /// <param name="pathAndQuery">相对路径（含查询串）。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>透传响应。</returns>
    /// <exception cref="InvalidOperationException">当前不是远程模式时抛出。</exception>
    public async Task<RagWebProxyResult> ProxyGetAsync(string pathAndQuery, CancellationToken ct)
    {
        var remote = RequireRemote();
        var (status, contentType, body, fileName) = await remote.GetAsync(pathAndQuery, ct);
        return new RagWebProxyResult
        {
            Status = status,
            ContentType = contentType,
            Body = body,
            FileName = fileName,
        };
    }

    /// <summary>
    /// 把一个二进制 POST 请求透传给远程 RAG 库。
    /// 功能描述：用于上传 ZIP 覆盖知识库。
    /// </summary>
    /// <param name="pathAndQuery">相对路径（含查询串）。</param>
    /// <param name="body">请求体字节。</param>
    /// <param name="contentType">请求内容类型。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>透传响应。</returns>
    /// <exception cref="InvalidOperationException">当前不是远程模式时抛出。</exception>
    public async Task<RagWebProxyResult> ProxyPostBytesAsync(string pathAndQuery, byte[] body, string contentType, CancellationToken ct)
    {
        var remote = RequireRemote();
        var (status, responseType, responseBody) = await remote.PostBytesAsync(pathAndQuery, body, contentType, ct);
        return new RagWebProxyResult
        {
            Status = status,
            ContentType = responseType,
            Body = responseBody,
        };
    }

    /// <summary>
    /// 取出远程客户端。
    /// 功能描述：只有远程模式才会走透传；本地模式下调用透传属于逻辑错误，直接抛异常。
    /// </summary>
    /// <returns>远程客户端。</returns>
    /// <exception cref="InvalidOperationException">当前不是远程模式时抛出。</exception>
    private RemoteRagClient RequireRemote()
        => _service.Client as RemoteRagClient
           ?? throw new InvalidOperationException("当前不是远程模式，无法透传请求");
}
