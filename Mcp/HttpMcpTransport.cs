using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DreamEda.Core;

namespace DreamEda.Mcp;

/// <summary>
/// MCP HTTP 传输层。
/// 功能描述：以 Streamable HTTP 方式承载 MCP 服务：客户端向 /mcp 发送 POST JSON-RPC 请求，服务端返回 JSON 响应；
/// 同时提供 /health 健康检查。只监听本机回环地址时无需管理员权限。
/// 安全约束：仅接受 application/json 请求体、拒绝非本机 Origin、不返回 CORS 允许头，
/// 以避免浏览器页面跨站驱动本地编辑器；对外暴露时请务必设置 --token。
/// </summary>
public sealed class HttpMcpTransport : IAsyncDisposable
{
    /// <summary>端口被占用时最多顺延的次数。</summary>
    private const int MaxPortAttempts = 20;

    /// <summary>MCP 协议处理器。</summary>
    private readonly McpServer _server;

    /// <summary>监听地址。</summary>
    private readonly string _host;

    /// <summary>起始端口。</summary>
    private readonly int _startPort;

    /// <summary>鉴权令牌；为 null 表示不鉴权。</summary>
    private readonly string? _token;

    /// <summary>已建立的会话表（键为会话 ID）。</summary>
    private readonly ConcurrentDictionary<string, McpConnectionInfo> _connections = new();

    /// <summary>HTTP 监听器。</summary>
    private HttpListener? _listener;

    /// <summary>
    /// 构造 HTTP 传输层。
    /// 功能描述：保存协议处理器与监听配置；真正绑定端口在 <see cref="Start"/> 中完成。
    /// </summary>
    /// <param name="server">MCP 协议处理器。</param>
    /// <param name="host">监听地址。</param>
    /// <param name="port">起始监听端口。</param>
    /// <param name="token">Bearer 鉴权令牌；可为空。</param>
    public HttpMcpTransport(McpServer server, string host, int port, string? token)
    {
        _server = server;
        _host = host;
        _startPort = port;
        _token = string.IsNullOrWhiteSpace(token) ? null : token;
    }

    /// <summary>实际绑定的端口。</summary>
    public int Port { get; private set; }

    /// <summary>是否启用了 Bearer 鉴权。</summary>
    public bool TokenEnabled => _token is not null;

    /// <summary>
    /// 获取 MCP 连接地址。
    /// 功能描述：返回客户端应当配置的 URL。
    /// </summary>
    public string Endpoint => $"http://{_host}:{Port}/mcp";

    /// <summary>
    /// 绑定端口并启动监听。
    /// 功能描述：从起始端口开始尝试绑定，被占用则顺延；全部失败时抛出异常。
    /// </summary>
    /// <exception cref="InvalidOperationException">所有候选端口都无法绑定时抛出。</exception>
    public void Start()
    {
        for (var attempt = 0; attempt < MaxPortAttempts; attempt++)
        {
            var candidate = _startPort + attempt;
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://{_host}:{candidate}/");

            try
            {
                listener.Start();
                _listener = listener;
                Port = candidate;

                if (attempt > 0)
                {
                    McpLog.Service($"端口 {_startPort} 已被占用，改用 {candidate}");
                }

                return;
            }
            catch (HttpListenerException)
            {
                listener.Close();
            }
        }

        throw new InvalidOperationException(
            $"无法绑定端口 {_startPort}-{_startPort + MaxPortAttempts - 1}（{_host}）。"
            + "若要监听非本机地址，需要以管理员身份运行或先注册 URL 保留。");
    }

    /// <summary>
    /// 运行请求接收循环。
    /// 功能描述：持续接收 HTTP 请求并交给后台任务处理，直到取消或监听器关闭。
    /// </summary>
    /// <param name="ct">取消令牌。</param>
    /// <returns>循环结束后的任务。</returns>
    public async Task RunAsync(CancellationToken ct)
    {
        var listener = _listener ?? throw new InvalidOperationException("请先调用 Start()");

        while (!ct.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync().WaitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (HttpListenerException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            _ = Task.Run(() => HandleContextAsync(context, ct), CancellationToken.None);
        }
    }

    /// <summary>
    /// 处理一个 HTTP 请求。
    /// 功能描述：完成鉴权、路由、请求体解析、协议处理与响应写回；任何异常都尽量转成 JSON 错误响应。
    /// </summary>
    /// <param name="context">HTTP 上下文。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>处理完成后的任务。</returns>
    private async Task HandleContextAsync(HttpListenerContext context, CancellationToken ct)
    {
        try
        {
            var path = context.Request.Url?.AbsolutePath ?? "/";
            var method = context.Request.HttpMethod;

            if (method == "OPTIONS")
            {
                context.Response.StatusCode = 204;
                return;
            }

            if (!IsAllowedOrigin(context.Request))
            {
                await WriteJsonAsync(context.Response, 403, """{"error":"拒绝跨站请求：仅允许本机 Origin"}""");
                return;
            }

            if (!IsAuthorized(context.Request))
            {
                context.Response.Headers["WWW-Authenticate"] = "Bearer";
                await WriteJsonAsync(context.Response, 401, """{"error":"缺少或错误的 Bearer Token"}""");
                return;
            }

            if (method == "GET")
            {
                if (path is "/" or "/health")
                {
                    var status = new JsonObject
                    {
                        ["status"] = "ok",
                        ["server"] = AppInfo.ServerName,
                        ["version"] = AppInfo.Version,
                        ["mcpEndpoint"] = Endpoint,
                        ["tools"] = _server.Registry.Tools.Count,
                        ["sessions"] = _connections.Count,
                    };

                    await WriteJsonAsync(context.Response, 200, status.ToJsonString());
                    return;
                }

                if (path == "/mcp")
                {
                    await WriteJsonAsync(context.Response, 405,
                        """{"error":"v1.0 不提供 GET /mcp 的 SSE 流，请使用 POST 发送 JSON-RPC 请求"}""");
                    return;
                }

                await WriteJsonAsync(context.Response, 404, """{"error":"未找到该路径"}""");
                return;
            }

            if (method != "POST")
            {
                await WriteJsonAsync(context.Response, 405, """{"error":"仅支持 POST /mcp"}""");
                return;
            }

            if (path is not ("/mcp" or "/"))
            {
                await WriteJsonAsync(context.Response, 404, """{"error":"MCP 端点为 /mcp"}""");
                return;
            }

            var contentType = context.Request.ContentType ?? string.Empty;
            if (!contentType.Contains("application/json", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonAsync(context.Response, 415, """{"error":"Content-Type 必须是 application/json"}""");
                return;
            }

            string body;
            using (var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8))
            {
                body = await reader.ReadToEndAsync(ct);
            }

            JsonNode? request;
            try
            {
                request = JsonNode.Parse(body);
            }
            catch (JsonException ex)
            {
                var connection = ResolveConnection(context.Request);
                McpLog.ProtocolError(connection, $"请求体不是合法 JSON：{ex.Message}");
                await WriteJsonAsync(context.Response, 200,
                    JsonRpc.Error(null, JsonRpc.ParseError, $"请求体不是合法 JSON：{ex.Message}").ToJsonString());
                return;
            }

            if (request is null)
            {
                await WriteJsonAsync(context.Response, 200,
                    JsonRpc.Error(null, JsonRpc.InvalidRequest, "请求体为空").ToJsonString());
                return;
            }

            var connectionInfo = ResolveConnection(context.Request);
            var response = await _server.HandleAsync(request, connectionInfo, ct);

            if (response is null)
            {
                context.Response.StatusCode = 202;
                return;
            }

            context.Response.Headers["Mcp-Session-Id"] = connectionInfo.ConnectionId;
            await WriteJsonAsync(context.Response, 200, response.ToJsonString());
        }
        catch (Exception ex)
        {
            McpLog.Service($"HTTP 请求处理异常：{ex.Message}");
            try
            {
                await WriteJsonAsync(context.Response, 500, """{"error":"内部错误"}""");
            }
            catch (Exception)
            {
                // 响应已发出或连接已断开，忽略
            }
        }
        finally
        {
            try
            {
                context.Response.Close();
            }
            catch (Exception)
            {
                // 连接已关闭，忽略
            }
        }
    }

    /// <summary>
    /// 解析或创建该请求对应的连接信息。
    /// 功能描述：请求头带 Mcp-Session-Id 且已知时复用会话，否则按远端地址新建一个会话记录。
    /// </summary>
    /// <param name="request">HTTP 请求。</param>
    /// <returns>连接信息。</returns>
    private McpConnectionInfo ResolveConnection(HttpListenerRequest request)
    {
        var sessionId = request.Headers["Mcp-Session-Id"];
        if (!string.IsNullOrWhiteSpace(sessionId) && _connections.TryGetValue(sessionId, out var existing))
        {
            return existing;
        }

        var connection = new McpConnectionInfo
        {
            ConnectionId = string.IsNullOrWhiteSpace(sessionId) ? Guid.NewGuid().ToString("N") : sessionId!,
            RemoteEndpoint = request.RemoteEndPoint?.ToString() ?? "未知来源",
            UserAgent = request.UserAgent,
        };

        _connections[connection.ConnectionId] = connection;
        McpLog.Connected(connection);
        return connection;
    }

    /// <summary>
    /// 校验 Bearer Token。
    /// 功能描述：未配置令牌时直接放行；配置后要求 Authorization: Bearer &lt;token&gt; 完全匹配。
    /// </summary>
    /// <param name="request">HTTP 请求。</param>
    /// <returns>通过返回 true。</returns>
    private bool IsAuthorized(HttpListenerRequest request)
    {
        if (_token is null)
        {
            return true;
        }

        var header = request.Headers["Authorization"];
        if (string.IsNullOrWhiteSpace(header) || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return string.Equals(header["Bearer ".Length..].Trim(), _token, StringComparison.Ordinal);
    }

    /// <summary>
    /// 校验请求来源是否为本地页面。
    /// 功能描述：带 Origin 头的请求只允许来自 localhost/127.0.0.1/::1，防止网页跨站调用本地编辑器。
    /// </summary>
    /// <param name="request">HTTP 请求。</param>
    /// <returns>允许返回 true。</returns>
    private static bool IsAllowedOrigin(HttpListenerRequest request)
    {
        var origin = request.Headers["Origin"];
        if (string.IsNullOrWhiteSpace(origin))
        {
            return true;
        }

        return Uri.TryCreate(origin, UriKind.Absolute, out var uri)
            && (uri.Host is "localhost" or "127.0.0.1" or "::1"
                || (IPAddress.TryParse(uri.Host, out var ip) && IPAddress.IsLoopback(ip)));
    }

    /// <summary>
    /// 写出 JSON 响应。
    /// 功能描述：设置状态码与内容类型，并以 UTF-8 写回响应体。
    /// </summary>
    /// <param name="response">HTTP 响应。</param>
    /// <param name="statusCode">状态码。</param>
    /// <param name="json">响应体 JSON 文本。</param>
    /// <returns>写回完成后的任务。</returns>
    private static async Task WriteJsonAsync(HttpListenerResponse response, int statusCode, string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        response.StatusCode = statusCode;
        response.ContentType = "application/json; charset=utf-8";
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes);
    }

    /// <summary>
    /// 停止监听并释放资源。
    /// 功能描述：关闭监听器并清空会话表。
    /// </summary>
    /// <returns>释放完成后的任务。</returns>
    public ValueTask DisposeAsync()
    {
        try
        {
            _listener?.Stop();
            _listener?.Close();
        }
        catch (Exception)
        {
            // 已关闭，忽略
        }

        _listener = null;
        _connections.Clear();
        return ValueTask.CompletedTask;
    }
}
