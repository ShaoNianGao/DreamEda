using System.Text.Json;
using System.Text.Json.Serialization;

namespace DreamEda.Rag;

/// <summary>
/// RAG 运行模式。
/// 功能描述：local 为进程内直连 cat_rag 库；remote 为通过 HTTP 调用远程 RAG 库（接口与本地完全一致）。
/// </summary>
public enum RagMode
{
    /// <summary>进程内直连。</summary>
    Local,

    /// <summary>远程 HTTP。</summary>
    Remote,
}

/// <summary>
/// Dream EDA 的 RAG 运行配置。
/// 功能描述：保存 RAG 的调用方式（本地/远程）、Web 页面监听地址、数据目录与默认知识库；
/// 持久化在程序目录下的 dreameda.rag.json，可用环境变量或启动参数覆盖。
/// </summary>
public sealed class RagOptions
{
    /// <summary>配置文件名。</summary>
    public const string FileName = "dreameda.rag.json";

    /// <summary>调用方式：local（进程内直连）或 remote（远程 HTTP）。</summary>
    [JsonPropertyName("mode")]
    public RagMode Mode { get; set; } = RagMode.Local;

    /// <summary>远程 RAG 库的基础地址，例如 http://192.168.1.10:3088；mode=remote 时必填。</summary>
    [JsonPropertyName("remote_url")]
    public string RemoteUrl { get; set; } = "";

    /// <summary>Web 页面监听地址，默认仅本机回环。</summary>
    [JsonPropertyName("web_host")]
    public string WebHost { get; set; } = "127.0.0.1";

    /// <summary>Web 页面起始监听端口（被占用时自动顺延）。</summary>
    [JsonPropertyName("web_port")]
    public int WebPort { get; set; } = 3088;

    /// <summary>RAG 数据根目录；为空时取程序目录下的 rag_data。</summary>
    [JsonPropertyName("data_root")]
    public string DataRoot { get; set; } = "";

    /// <summary>RAG 内部日志目录；为空时取程序目录下的 logs。</summary>
    [JsonPropertyName("log_dir")]
    public string LogDirectory { get; set; } = "";

    /// <summary>运行时默认创建并使用的知识库 ID。</summary>
    [JsonPropertyName("default_kb")]
    public string DefaultKnowledgeBase { get; set; } = "数据文档库";

    /// <summary>是否在启动时自动展开 RAG 服务与 Web 页面。</summary>
    [JsonPropertyName("auto_start")]
    public bool AutoStart { get; set; } = true;

    /// <summary>
    /// 解析配置文件路径。
    /// 功能描述：优先使用环境变量 DREAMEDA_RAG_CONFIG（便于多实例与测试隔离），否则取程序目录下的 dreameda.rag.json。
    /// </summary>
    /// <param name="baseDirectory">程序目录。</param>
    /// <returns>配置文件完整路径。</returns>
    public static string ResolveConfigPath(string baseDirectory)
    {
        var overridePath = Environment.GetEnvironmentVariable("DREAMEDA_RAG_CONFIG");
        return string.IsNullOrWhiteSpace(overridePath)
            ? Path.Combine(baseDirectory, FileName)
            : Path.GetFullPath(overridePath.Trim());
    }

    /// <summary>
    /// 从配置文件加载配置。
    /// 功能描述：读取 dreameda.rag.json（路径见 <see cref="ResolveConfigPath"/>）；文件不存在或解析失败时返回默认配置。
    /// </summary>
    /// <param name="baseDirectory">程序目录。</param>
    /// <returns>配置对象。</returns>
    public static RagOptions Load(string baseDirectory)
    {
        var path = ResolveConfigPath(baseDirectory);
        try
        {
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path);
                var options = JsonSerializer.Deserialize<RagOptions>(json);
                if (options is not null)
                {
                    return options;
                }
            }
        }
        catch (Exception)
        {
            // 配置损坏时退回默认值
        }

        return new RagOptions();
    }

    /// <summary>
    /// 应用环境变量覆盖。
    /// 功能描述：DREAMEDA_RAG_MODE / DREAMEDA_RAG_REMOTE / DREAMEDA_RAG_HOST / DREAMEDA_RAG_PORT / DREAMEDA_RAG_DATA。
    /// </summary>
    public void ApplyEnvironment()
    {
        var mode = Environment.GetEnvironmentVariable("DREAMEDA_RAG_MODE");
        if (!string.IsNullOrWhiteSpace(mode))
        {
            Mode = mode.Trim().Equals("remote", StringComparison.OrdinalIgnoreCase) ? RagMode.Remote : RagMode.Local;
        }

        var remote = Environment.GetEnvironmentVariable("DREAMEDA_RAG_REMOTE");
        if (!string.IsNullOrWhiteSpace(remote))
        {
            RemoteUrl = remote.Trim();
        }

        var host = Environment.GetEnvironmentVariable("DREAMEDA_RAG_HOST");
        if (!string.IsNullOrWhiteSpace(host))
        {
            WebHost = host.Trim();
        }

        var port = Environment.GetEnvironmentVariable("DREAMEDA_RAG_PORT");
        if (!string.IsNullOrWhiteSpace(port) && int.TryParse(port, out var portValue) && portValue is >= 1 and <= 65535)
        {
            WebPort = portValue;
        }

        var data = Environment.GetEnvironmentVariable("DREAMEDA_RAG_DATA");
        if (!string.IsNullOrWhiteSpace(data))
        {
            DataRoot = data.Trim();
        }

        var logDir = Environment.GetEnvironmentVariable("DREAMEDA_RAG_LOG");
        if (!string.IsNullOrWhiteSpace(logDir))
        {
            LogDirectory = logDir.Trim();
        }

        var kb = Environment.GetEnvironmentVariable("DREAMEDA_RAG_KB");
        if (!string.IsNullOrWhiteSpace(kb))
        {
            DefaultKnowledgeBase = kb.Trim();
        }
    }

    /// <summary>
    /// 保存配置到程序目录。
    /// 功能描述：把当前配置写回 dreameda.rag.json（路径见 <see cref="ResolveConfigPath"/>）；写入失败时静默忽略（不影响运行）。
    /// </summary>
    /// <param name="baseDirectory">程序目录。</param>
    public void Save(string baseDirectory)
    {
        try
        {
            var path = ResolveConfigPath(baseDirectory);
            var json = JsonSerializer.Serialize(this, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            });
            File.WriteAllText(path, json);
        }
        catch (Exception)
        {
            // 只读目录等场景下不阻塞运行
        }
    }

    /// <summary>
    /// 获取数据根目录。
    /// 功能描述：未显式配置时使用程序目录下的 rag_data。
    /// </summary>
    /// <param name="baseDirectory">程序目录。</param>
    /// <returns>数据根目录完整路径。</returns>
    public string ResolveDataRoot(string baseDirectory)
        => string.IsNullOrWhiteSpace(DataRoot)
            ? Path.Combine(baseDirectory, "rag_data")
            : Path.GetFullPath(DataRoot);

    /// <summary>
    /// 生成调用方式的中文描述。
    /// 功能描述：用于控制台与状态展示。
    /// </summary>
    /// <returns>描述文本。</returns>
    public string DescribeMode()
        => Mode == RagMode.Remote
            ? $"远程 HTTP（{(string.IsNullOrWhiteSpace(RemoteUrl) ? "未配置地址" : RemoteUrl)}）"
            : "进程内直连（local）";
}
