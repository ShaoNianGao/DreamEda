using RagSystem.Web;

namespace DreamEda.Rag;

/// <summary>
/// RAG Web 代理（薄封装）。
/// 功能描述：v1.1 收尾后，HTTP 服务的协议层实现已下沉到 cat_rag（<see cref="RagWebServer"/>），
/// 独立程序与 Dream EDA 共用同一份代码；本类只负责把 Dream EDA 的 RAG 服务包装成后端
/// （<see cref="RagWebBackend"/>）并转发启动、监听循环与释放调用，对外接口与行为保持不变。
/// 提供的服务：AKARI 风格 RAG 管理页面（内嵌 webui.html，无密码登录）、POST /api/rag JSON 调用入口，
/// 以及状态、配置、知识库列表、文档、日志、图片、知识库导出/导入等辅助接口。
/// 安全约束：默认只监听本机回环地址；带 Origin 头的请求只允许来自本机。
/// </summary>
public sealed class RagWebHost : IDisposable
{
    /// <summary>cat_rag 提供的 Web 服务。</summary>
    private readonly RagWebServer _server;

    /// <summary>
    /// 构造 Web 代理。
    /// 功能描述：保存监听配置与文档目录；真正绑定端口在 <see cref="Start"/> 中完成。
    /// </summary>
    /// <param name="service">所属的 RAG 服务。</param>
    /// <param name="host">监听地址。</param>
    /// <param name="port">起始监听端口。</param>
    /// <param name="docsDirectory">文档目录（页面“文档”视图读取其中的 *.md）。</param>
    public RagWebHost(RagService service, string host, int port, string docsDirectory)
    {
        _server = new RagWebServer(new RagWebBackend(service), host, port, docsDirectory);
    }

    /// <summary>文档目录。</summary>
    public string DocsDirectory => _server.DocsDirectory;

    /// <summary>实际绑定的端口。</summary>
    public int Port => _server.Port;

    /// <summary>Web 页面地址。</summary>
    public string Url => _server.Url;

    /// <summary>RAG JSON 接口地址（远程 RAG 库接入地址）。</summary>
    public string ApiUrl => _server.ApiUrl;

    /// <summary>
    /// 绑定端口并启动监听。
    /// 功能描述：从起始端口开始尝试绑定，被占用则顺延；全部失败时抛出异常。
    /// </summary>
    /// <exception cref="InvalidOperationException">所有候选端口都无法绑定时抛出。</exception>
    public void Start() => _server.Start();

    /// <summary>
    /// 运行请求接收循环。
    /// 功能描述：持续接收 HTTP 请求并交给后台任务处理，直到取消或监听器关闭。
    /// </summary>
    /// <param name="ct">取消令牌。</param>
    /// <returns>循环结束后的任务。</returns>
    public Task RunAsync(CancellationToken ct) => _server.RunAsync(ct);

    /// <summary>
    /// 停止监听并释放资源。
    /// 功能描述：关闭监听器；重复调用安全。
    /// </summary>
    public void Dispose() => _server.Dispose();
}
