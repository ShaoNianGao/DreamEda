namespace DreamEda.Core;

/// <summary>
/// MCP 传输方式枚举。
/// 功能描述：描述本程序对外提供 MCP 服务时使用的通道类型。
/// </summary>
public enum McpTransportMode
{
    /// <summary>不启动 MCP 服务（仅作为终端使用）。</summary>
    None,

    /// <summary>HTTP 方式（Streamable HTTP，POST JSON-RPC），启动后打印连接地址。</summary>
    Http,

    /// <summary>标准输入输出方式，由 MCP 客户端以子进程方式拉起。</summary>
    Stdio,
}

/// <summary>
/// 程序启动参数。
/// 功能描述：解析命令行参数，得到 MCP 传输方式、监听地址、鉴权令牌、CLI 路径等运行配置。
/// </summary>
public sealed class AppOptions
{
    /// <summary>MCP 传输方式，默认 HTTP。</summary>
    public McpTransportMode Transport { get; private set; } = McpTransportMode.Http;

    /// <summary>是否在连通性测试通过后自动启动 MCP 服务。</summary>
    public bool AutoStartMcp { get; private set; } = true;

    /// <summary>HTTP 监听地址，默认仅本机回环。</summary>
    public string Host { get; private set; } = "127.0.0.1";

    /// <summary>HTTP 监听端口，默认 3099（被占用时自动顺延）。</summary>
    public int Port { get; private set; } = 3099;

    /// <summary>HTTP 鉴权 Bearer Token；为 null 表示不鉴权。</summary>
    public string? Token { get; private set; }

    /// <summary>显式指定的嘉立创 CLI 可执行文件路径。</summary>
    public string? CliPath { get; private set; }

    /// <summary>指定的大标题字符画风格名；为空表示每次运行随机一种。</summary>
    public string? Banner { get; private set; }

    /// <summary>是否禁用彩色输出。</summary>
    public bool NoColor { get; private set; }

    /// <summary>是否跳过连通性测试强制启动 MCP 服务。</summary>
    public bool SkipCheck { get; private set; }

    /// <summary>是否启用 RAG 服务与 Web 页面（默认启用，--no-rag 关闭）。</summary>
    public bool RagEnabled { get; private set; } = true;

    /// <summary>RAG Web 页面监听地址；为 null 表示使用 dreameda.rag.json 或默认值。</summary>
    public string? RagHost { get; private set; }

    /// <summary>RAG Web 页面起始端口；为 null 表示使用 dreameda.rag.json 或默认值。</summary>
    public int? RagPort { get; private set; }

    /// <summary>远程 RAG 库地址；指定后本次运行使用远程 HTTP 调用。</summary>
    public string? RagRemote { get; private set; }

    /// <summary>RAG 数据根目录；为 null 表示使用 dreameda.rag.json 或默认值。</summary>
    public string? RagDataRoot { get; private set; }

    /// <summary>内置 KiPI 环境根目录；为 null 表示使用环境变量 DREAMEDA_KIPI_ENV 或程序目录下的 kipi_env。</summary>
    public string? KipiEnv { get; private set; }

    /// <summary>是否只显示帮助并退出。</summary>
    public bool ShowHelp { get; private set; }

    /// <summary>是否只显示版本并退出。</summary>
    public bool ShowVersion { get; private set; }

    /// <summary>解析失败时的错误信息；为 null 表示参数合法。</summary>
    public string? ParseError { get; private set; }

    /// <summary>
    /// 解析命令行参数数组。
    /// 功能描述：逐个识别支持的开关与取值；遇到未知参数时记录错误而不抛异常。
    /// </summary>
    /// <param name="args">原始参数数组。</param>
    /// <returns>解析后的启动参数对象。</returns>
    public static AppOptions Parse(string[] args)
    {
        var options = new AppOptions();

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "--mcp":
                    if (!TryNext(args, ref i, out var mode))
                    {
                        options.ParseError = "--mcp 需要取值：http | stdio | none";
                        return options;
                    }

                    switch (mode.ToLowerInvariant())
                    {
                        case "http":
                            options.Transport = McpTransportMode.Http;
                            break;
                        case "stdio":
                            options.Transport = McpTransportMode.Stdio;
                            break;
                        case "none":
                        case "off":
                            options.Transport = McpTransportMode.None;
                            options.AutoStartMcp = false;
                            break;
                        default:
                            options.ParseError = $"未知的 --mcp 取值：{mode}";
                            return options;
                    }

                    break;

                case "--no-mcp":
                    options.Transport = McpTransportMode.None;
                    options.AutoStartMcp = false;
                    break;

                case "--host":
                    if (!TryNext(args, ref i, out var host))
                    {
                        options.ParseError = "--host 需要取值";
                        return options;
                    }

                    options.Host = host;
                    break;

                case "--port":
                    if (!TryNext(args, ref i, out var portText) || !int.TryParse(portText, out var port) || port is < 1 or > 65535)
                    {
                        options.ParseError = "--port 需要 1-65535 之间的整数";
                        return options;
                    }

                    options.Port = port;
                    break;

                case "--token":
                    if (!TryNext(args, ref i, out var token))
                    {
                        options.ParseError = "--token 需要取值";
                        return options;
                    }

                    options.Token = token;
                    break;

                case "--exe":
                    if (!TryNext(args, ref i, out var exe))
                    {
                        options.ParseError = "--exe 需要取值";
                        return options;
                    }

                    options.CliPath = exe;
                    break;

                case "--banner":
                    if (!TryNext(args, ref i, out var banner))
                    {
                        options.ParseError = "--banner 需要取值（风格名或 random）";
                        return options;
                    }

                    options.Banner = banner;
                    break;

                case "--no-color":
                    options.NoColor = true;
                    break;

                case "--skip-check":
                    options.SkipCheck = true;
                    break;

                case "--no-rag":
                    options.RagEnabled = false;
                    break;

                case "--rag-host":
                    if (!TryNext(args, ref i, out var ragHost))
                    {
                        options.ParseError = "--rag-host 需要取值";
                        return options;
                    }

                    options.RagHost = ragHost;
                    break;

                case "--rag-port":
                    if (!TryNext(args, ref i, out var ragPortText) || !int.TryParse(ragPortText, out var ragPort) || ragPort is < 1 or > 65535)
                    {
                        options.ParseError = "--rag-port 需要 1-65535 之间的整数";
                        return options;
                    }

                    options.RagPort = ragPort;
                    break;

                case "--rag-remote":
                    if (!TryNext(args, ref i, out var ragRemote))
                    {
                        options.ParseError = "--rag-remote 需要取值（远程 RAG 库基础地址）";
                        return options;
                    }

                    options.RagRemote = ragRemote;
                    break;

                case "--rag-data":
                    if (!TryNext(args, ref i, out var ragData))
                    {
                        options.ParseError = "--rag-data 需要取值（RAG 数据根目录）";
                        return options;
                    }

                    options.RagDataRoot = ragData;
                    break;

                case "--kipi-env":
                    if (!TryNext(args, ref i, out var kipiEnv))
                    {
                        options.ParseError = "--kipi-env 需要取值（内置 KiPI 环境目录）";
                        return options;
                    }

                    options.KipiEnv = kipiEnv;
                    break;

                case "--help":
                case "-h":
                    options.ShowHelp = true;
                    break;

                case "--version":
                case "-v":
                    options.ShowVersion = true;
                    break;

                default:
                    options.ParseError = $"未知参数：{arg}";
                    return options;
            }
        }

        return options;
    }

    /// <summary>
    /// 读取下一个参数值。
    /// 功能描述：辅助方法，安全地取出一个“开关 + 取值”形式的参数值。
    /// </summary>
    /// <param name="args">参数数组。</param>
    /// <param name="index">当前索引，成功后自增。</param>
    /// <param name="value">取到的值。</param>
    /// <returns>成功取到值返回 true。</returns>
    private static bool TryNext(string[] args, ref int index, out string value)
    {
        if (index + 1 >= args.Length)
        {
            value = string.Empty;
            return false;
        }

        index++;
        value = args[index];
        return true;
    }

    /// <summary>
    /// 启动参数帮助文本。
    /// 功能描述：供 --help 输出，说明每个开关的含义。
    /// </summary>
    /// <returns>帮助文本。</returns>
    public static string HelpText() =>
        """
        Dream EDA v1.2 —— 嘉立创 EDA CLI 桥接、MCP 服务、RAG 知识库与 KiPI 仿真

        用法：
          DreamEda.exe [选项]

        选项：
          --mcp <http|stdio|none>  连通性测试通过后启动的 MCP 传输方式（默认 http）
          --no-mcp                 不启动 MCP 服务，仅作为终端使用
          --host <地址>            HTTP 监听地址（默认 127.0.0.1）
          --port <端口>            HTTP 监听端口（默认 3099，被占用时自动顺延）
          --token <令牌>           HTTP 鉴权 Bearer Token（默认不鉴权）
          --exe <路径>             指定嘉立创 CLI 可执行文件（默认自动查找 lceda-pro / easyeda-pro）
          --banner <风格>           指定大标题字符画风格：block / slash / matrix / art / random（默认每次随机）
          --skip-check             跳过连通性测试，直接启动 MCP 服务
          --no-rag                 不启动 RAG 服务与 RAG Web 页面
          --rag-host <地址>        RAG Web 页面监听地址（默认 127.0.0.1）
          --rag-port <端口>        RAG Web 页面起始端口（默认 3088，被占用时自动顺延）
          --rag-remote <地址>      本次运行改用远程 RAG 库（HTTP，接口与本地一致）
          --rag-data <目录>        RAG 数据根目录（默认程序目录下的 rag_data）
          --kipi-env <目录>        内置 KiPI 环境目录（默认环境变量 DREAMEDA_KIPI_ENV 或程序目录下的 kipi_env）
          --no-color               禁用彩色输出
          --help, -h               显示本帮助
          --version, -v            显示版本信息

        终端命令（启动后输入 help -c 查看）：
          help -c / list cli / test / status / mcp / cli / version / clear / exit
          rag help / rag status / rag search / rag ingest / rag ingest-mixed / rag image / rag rerank
          KiPI -s [板文件] / kipi status / kipi stop / kipi env / kipi analyze <板文件>
        """;
}
