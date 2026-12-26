using RagSystem.Bridge;

namespace DreamEda.Rag;

/// <summary>
/// 进程内直连的 RAG 客户端。
/// 功能描述：直接在当前进程内调用 cat_rag 库（<see cref="RagBridge"/>），不经过任何网络；
/// 这是 v1.1 的默认通信方式。
/// </summary>
public sealed class LocalRagClient : IRagClient
{
    /// <summary>调用方式。</summary>
    public string Mode => "local";

    /// <summary>调用方式的中文描述。</summary>
    public string Description => "进程内直连（local）";

    /// <summary>
    /// 以 JSON 文本调用一个 action。
    /// 功能描述：转发给 <see cref="RagBridge.InvokeJsonAsync"/>。
    /// </summary>
    /// <param name="requestJson">请求 JSON。</param>
    /// <param name="origin">调用来源描述。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>响应 JSON。</returns>
    public Task<string> InvokeJsonAsync(string requestJson, string origin = "in-process", CancellationToken ct = default)
        => RagBridge.InvokeJsonAsync(requestJson, origin, ct);
}
