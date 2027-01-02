using DreamEda.Cli;

namespace DreamEda.Mcp;

/// <summary>
/// MCP 服务管理器。
/// 功能描述：持有协议处理器与当前传输层，负责启动/停止 HTTP 传输、暴露连接地址与状态，供启动流程与终端命令使用。
/// </summary>
public sealed class McpServiceManager : IAsyncDisposable
{
    /// <summary>MCP 协议处理器（含工具注册表）。</summary>
    private readonly McpServer _server;

    /// <summary>当前 HTTP 传输层；未启动时为 null。</summary>
    private HttpMcpTransport? _http;

    /// <summary>接收循环取消令牌源。</summary>
    private CancellationTokenSource? _cts;

    /// <summary>接收循环任务。</summary>
    private Task? _loopTask;

    /// <summary>
    /// 构造服务管理器。
    /// 功能描述：用给定的 CLI 客户端创建工具执行器与默认工具注册表；传入 RAG 客户端提供者时同时登记 v1.1 的 RAG 工具，
    /// 传入 KiPI 服务提供者时同时登记 v1.2 的 KiPI 仿真工具。
    /// </summary>
    /// <param name="client">嘉立创 CLI 客户端。</param>
    /// <param name="ragProvider">RAG 客户端提供者；为 null 表示不登记 RAG 工具。</param>
    /// <param name="kipiProvider">KiPI 服务提供者；为 null 表示不登记 KiPI 工具。</param>
    public McpServiceManager(
        LcedaCliClient client,
        Func<Rag.IRagClient?>? ragProvider = null,
        Func<Kipi.KipiService?>? kipiProvider = null)
    {
        var registry = McpTools.CreateDefault(ragProvider, kipiProvider);
        _server = new McpServer(registry, new McpToolExecutor(client));
    }

    /// <summary>
    /// 获取协议处理器。
    /// 功能描述：stdio 模式直接使用它构造 stdio 传输层；终端命令用它列出工具。
    /// </summary>
    public McpServer Server => _server;

    /// <summary>HTTP 服务是否正在运行。</summary>
    public bool IsRunning => _http is not null;

    /// <summary>当前连接地址；未运行为 null。</summary>
    public string? Endpoint { get; private set; }

    /// <summary>当前传输方式描述。</summary>
    public string TransportName { get; private set; } = "未启动";

    /// <summary>实际监听端口；未运行为 0。</summary>
    public int Port { get; private set; }

    /// <summary>是否启用了 Bearer 鉴权。</summary>
    public bool TokenEnabled { get; private set; }

    /// <summary>
    /// 启动 HTTP 传输。
    /// 功能描述：绑定端口（被占用自动顺延）并启动接收循环；失败时抛出异常且不改变当前状态。
    /// </summary>
    /// <param name="host">监听地址。</param>
    /// <param name="port">起始端口。</param>
    /// <param name="token">Bearer 令牌；可为空。</param>
    /// <exception cref="InvalidOperationException">服务已在运行或无法绑定端口时抛出。</exception>
    public void StartHttp(string host, int port, string? token)
    {
        if (IsRunning)
        {
            throw new InvalidOperationException("MCP 服务已在运行，请先执行 mcp stop");
        }

        var transport = new HttpMcpTransport(_server, host, port, token);
        transport.Start();

        _http = transport;
        _cts = new CancellationTokenSource();
        _loopTask = Task.Run(() => transport.RunAsync(_cts.Token));

        Endpoint = transport.Endpoint;
        Port = transport.Port;
        TokenEnabled = transport.TokenEnabled;
        TransportName = "HTTP（Streamable HTTP）";
    }

    /// <summary>
    /// 停止当前 MCP 服务。
    /// 功能描述：取消接收循环、关闭监听器并清理状态；服务未运行时什么都不做。
    /// </summary>
    /// <returns>停止完成后的任务。</returns>
    public async Task StopAsync()
    {
        if (_http is null)
        {
            return;
        }

        var transport = _http;
        var cts = _cts;
        var loop = _loopTask;

        _http = null;
        _cts = null;
        _loopTask = null;
        Endpoint = null;
        Port = 0;
        TokenEnabled = false;
        TransportName = "未启动";

        try
        {
            cts?.Cancel();
            await transport.DisposeAsync();

            if (loop is not null)
            {
                await loop;
            }
        }
        catch (Exception)
        {
            // 停止过程中的异常不影响状态清理
        }
        finally
        {
            cts?.Dispose();
        }
    }

    /// <summary>
    /// 释放服务管理器。
    /// 功能描述：等价于停止服务。
    /// </summary>
    /// <returns>释放完成后的任务。</returns>
    public async ValueTask DisposeAsync() => await StopAsync();
}
