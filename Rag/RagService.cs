using System.Collections.Concurrent;
using System.Text;
using RagSystem;
using RagSystem.Bridge;

namespace DreamEda.Rag;

/// <summary>
/// Dream EDA 的 RAG 服务。
/// 功能描述：把 cat_rag 库作为一个子服务运行在专用子线程上——子线程负责初始化 RAG 库（配置、知识库、action 路由）
/// 与开启 Web 代理；RAG 内部日志只写文件与内存缓冲，不向控制台输出；主线程只打印 Web 页面地址。
/// 同时持有当前生效的 <see cref="IRagClient"/>（进程内直连或远程 HTTP），供终端指令、MCP 工具与 Web 页面调用。
/// </summary>
public sealed class RagService : IAsyncDisposable
{
    /// <summary>子线程命令队列。</summary>
    private readonly BlockingCollection<Action> _commands = new();

    /// <summary>取消令牌源。</summary>
    private readonly CancellationTokenSource _cts = new();

    /// <summary>状态锁。</summary>
    private readonly object _gate = new();

    /// <summary>程序目录。</summary>
    private readonly string _baseDirectory;

    /// <summary>进程内直连客户端。</summary>
    private readonly LocalRagClient _local = new();

    /// <summary>当前生效的客户端。</summary>
    private volatile IRagClient _client;

    /// <summary>远程客户端；未使用远程模式时为 null。</summary>
    private RemoteRagClient? _remote;

    /// <summary>RAG 子线程。</summary>
    private Thread? _thread;

    /// <summary>Web 监听子线程。</summary>
    private Thread? _webThread;

    /// <summary>Web 代理。</summary>
    private RagWebHost? _web;

    /// <summary>本地 RAG 库是否已初始化。</summary>
    private volatile bool _localInitialized;

    /// <summary>
    /// 构造 RAG 服务。
    /// 功能描述：根据配置选择初始调用方式；不会启动任何线程，调用 <see cref="Start"/> 后才真正运行。
    /// </summary>
    /// <param name="options">运行配置。</param>
    /// <param name="baseDirectory">程序目录；为空时取当前程序目录。</param>
    public RagService(RagOptions options, string? baseDirectory = null)
    {
        Options = options;
        _baseDirectory = baseDirectory ?? AppContext.BaseDirectory;
        _client = _local;
    }

    /// <summary>运行配置。</summary>
    public RagOptions Options { get; }

    /// <summary>服务是否已启动。</summary>
    public bool IsRunning
    {
        get { lock (_gate) { return _thread is not null; } }
    }

    /// <summary>本地 RAG 库是否已初始化。</summary>
    public bool LocalInitialized => _localInitialized;

    /// <summary>当前生效的 RAG 客户端。</summary>
    public IRagClient Client => _client;

    /// <summary>Web 页面地址；未启动为 null。</summary>
    public string? WebUrl => _web?.Url;

    /// <summary>RAG JSON 接口地址；未启动为 null。</summary>
    public string? ApiUrl => _web?.ApiUrl;

    /// <summary>RAG 数据根目录。</summary>
    public string DataRoot => Options.ResolveDataRoot(_baseDirectory);

    /// <summary>RAG 内部日志文件。</summary>
    public string LogFile => Path.Combine(
        string.IsNullOrWhiteSpace(Options.LogDirectory) ? Path.Combine(_baseDirectory, "logs") : Path.GetFullPath(Options.LogDirectory),
        "rag.log");

    /// <summary>文档目录（页面“文档”视图读取其中的 *.md）。</summary>
    public string DocsDirectory => Path.Combine(_baseDirectory, "docs");

    /// <summary>MCP 服务地址（用于在 Web 页面展示；由启动流程写入）。</summary>
    public string? McpEndpoint { get; set; }

    /// <summary>
    /// 启动 RAG 服务。
    /// 功能描述：创建 RAG 子线程 → 在子线程上初始化本地 RAG 库（本地模式）→ 开启 Web 代理并启动监听子线程。
    /// 失败时抛出异常，调用方负责提示用户。
    /// </summary>
    public void Start()
    {
        if (Options.Mode == RagMode.Remote && string.IsNullOrWhiteSpace(Options.RemoteUrl))
        {
            throw new InvalidOperationException("远程模式需要先配置 RAG 库地址（rag mode remote --url http://主机:端口）");
        }

        lock (_gate)
        {
            if (_thread is not null)
            {
                return;
            }

            _thread = new Thread(ThreadMain)
            {
                IsBackground = true,
                Name = "dream-eda-rag",
            };
            _thread.Start();
        }

        if (Options.Mode == RagMode.Remote)
        {
            _remote?.Dispose();
            _remote = new RemoteRagClient(Options.RemoteUrl);
            _client = _remote;
        }

        RunOnRagThread(() =>
        {
            if (Options.Mode == RagMode.Local)
            {
                InitializeLocal();
            }

            var web = new RagWebHost(this, Options.WebHost, Options.WebPort, DocsDirectory);
            web.Start();
            _web = web;

            var webThread = new Thread(() =>
            {
                try
                {
                    web.RunAsync(_cts.Token).GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    RagLog.WriteLine($"[RagService] Web 监听线程结束：{ex.Message}");
                }
            })
            {
                IsBackground = true,
                Name = "dream-eda-rag-web",
            };
            webThread.Start();
            _webThread = webThread;

            RagLog.WriteLine($"[RagService] Web 页面已开启：{web.Url}（调用方式：{_client.Description}）");
        });
    }

    /// <summary>
    /// 切换调用方式。
    /// 功能描述：local 时在子线程上初始化本地 RAG 库并切换为进程内直连；remote 时创建远程客户端。
    /// 配置会写回 dreameda.rag.json。
    /// </summary>
    /// <param name="mode">目标调用方式。</param>
    /// <param name="remoteUrl">远程地址；切换到远程模式时必填。</param>
    /// <param name="persist">是否把配置写回磁盘。</param>
    public void SetMode(RagMode mode, string? remoteUrl = null, bool persist = true)
    {
        if (mode == RagMode.Remote)
        {
            var url = string.IsNullOrWhiteSpace(remoteUrl) ? Options.RemoteUrl : remoteUrl!;
            if (string.IsNullOrWhiteSpace(url))
            {
                throw new ArgumentException("远程模式需要提供 RAG 库地址", nameof(remoteUrl));
            }

            var old = _remote;
            _remote = new RemoteRagClient(url);
            _client = _remote;
            old?.Dispose();
            Options.RemoteUrl = url;
        }
        else
        {
            if (IsRunning)
            {
                RunOnRagThread(InitializeLocal);
            }

            _client = _local;
        }

        Options.Mode = mode;
        if (persist)
        {
            Options.Save(_baseDirectory);
        }

        RagLog.WriteLine($"[RagService] 调用方式已切换为：{_client.Description}");
    }

    /// <summary>
    /// 停止 RAG 服务。
    /// 功能描述：取消监听、释放远程客户端、结束子线程；可重复调用。
    /// </summary>
    /// <returns>停止完成后的任务。</returns>
    public Task StopAsync()
    {
        Thread? thread;
        Thread? webThread;
        lock (_gate)
        {
            thread = _thread;
            webThread = _webThread;
            _thread = null;
            _webThread = null;
        }

        if (thread is null)
        {
            return Task.CompletedTask;
        }

        try
        {
            _cts.Cancel();
        }
        catch (Exception)
        {
            // 已取消
        }

        _web?.Dispose();
        _web = null;

        _commands.CompleteAdding();

        try
        {
            thread.Join(TimeSpan.FromSeconds(5));
            webThread?.Join(TimeSpan.FromSeconds(5));
        }
        catch (Exception)
        {
            // 线程已结束
        }

        _remote?.Dispose();
        _remote = null;
        _client = _local;

        return Task.CompletedTask;
    }

    /// <summary>
    /// 释放服务。
    /// 功能描述：等价于停止服务。
    /// </summary>
    /// <returns>释放完成后的任务。</returns>
    public async ValueTask DisposeAsync() => await StopAsync();

    /// <summary>
    /// RAG 子线程主循环。
    /// 功能描述：顺序执行投递到队列里的命令（初始化、开启 Web 等），直到队列结束或被取消。
    /// </summary>
    private void ThreadMain()
    {
        try
        {
            foreach (var command in _commands.GetConsumingEnumerable(_cts.Token))
            {
                try
                {
                    command();
                }
                catch (Exception ex)
                {
                    RagLog.WriteLine($"[RagService] 子线程命令异常：{ex}");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 正常停止
        }
        catch (Exception ex)
        {
            RagLog.WriteLine($"[RagService] 子线程异常结束：{ex}");
        }
    }

    /// <summary>
    /// 在 RAG 子线程上执行一个动作并等待完成。
    /// 功能描述：保证 RAG 库的初始化与 Web 代理的开启都发生在专用子线程上。
    /// </summary>
    /// <param name="action">要执行的动作。</param>
    /// <param name="timeoutMs">等待超时（毫秒）。</param>
    /// <exception cref="TimeoutException">子线程在超时时间内没有完成时抛出。</exception>
    private void RunOnRagThread(Action action, int timeoutMs = 120_000)
    {
        using var done = new ManualResetEventSlim(false);
        Exception? error = null;

        _commands.Add(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                error = ex;
            }
            finally
            {
                done.Set();
            }
        });

        if (!done.Wait(timeoutMs))
        {
            throw new TimeoutException("RAG 子线程在限定时间内没有完成初始化");
        }

        if (error is not null)
        {
            throw new InvalidOperationException($"RAG 服务启动失败：{error.Message}", error);
        }
    }

    /// <summary>
    /// 初始化本地 RAG 库。
    /// 功能描述：准备数据目录与配置文件 → 配置日志出口（只写文件）→ 调用 <see cref="RagBridge.Initialize"/>。
    /// 重复调用直接返回。
    /// </summary>
    private void InitializeLocal()
    {
        if (_localInitialized)
        {
            return;
        }

        var dataRoot = DataRoot;
        var configPath = Path.Combine(dataRoot, "config.json");
        EnsureRagConfigFile(configPath);

        RagBridge.Initialize(new RagHostOptions
        {
            DataRoot = dataRoot,
            ConfigPath = configPath,
            DefaultKnowledgeBaseId = Options.DefaultKnowledgeBase,
            DefaultKnowledgeBaseName = Options.DefaultKnowledgeBase,
            DefaultKnowledgeBaseDescription = "Dream EDA 运行时默认添加的数据文档库",
            StartBackupScheduler = true,
            LogSink = new FileRagLogSink(LogFile),
        });

        _localInitialized = true;
    }

    /// <summary>
    /// 确保 RAG 配置文件存在。
    /// 功能描述：首次运行时生成默认配置——嵌入接口沿用 cat_rag 默认值（本地 Ollama），
    /// 重排序接口默认留空（未配置，检索时自动降级并明确提示）。默认内容由 cat_rag 的
    /// <see cref="RagDefaultConfig"/> 统一提供，独立程序与 Dream EDA 共用同一份。
    /// </summary>
    /// <param name="configPath">配置文件路径。</param>
    private static void EnsureRagConfigFile(string configPath) => RagDefaultConfig.EnsureFile(configPath);
}
