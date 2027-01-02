using System.Text;
using DreamEda.Cli;
using DreamEda.Console;
using DreamEda.Core;
using DreamEda.Mcp;
using DreamEda.Rag;
using DreamEda.Terminal;

namespace DreamEda;

/// <summary>
/// 程序入口。
/// 功能描述：v1.1 的完整启动流程——打印字符画大标题 → 测试与本机嘉立创 EDA CLI 的连通性 →
/// 在子线程上启动 RAG 服务并打印 Web 页面地址 → 连通性通过后展开 MCP 服务并打印连接地址 →
/// 进入交互式终端命令循环（stdio 模式下改为服务 MCP 协议直到输入结束）。
/// </summary>
internal static class Program
{
    /// <summary>
    /// 程序主入口。
    /// 功能描述：捕获所有未处理异常并给出友好提示，保证双击 exe 运行时不会一闪而过。
    /// </summary>
    /// <param name="args">命令行参数。</param>
    /// <returns>进程退出码：0 正常，1 未处理异常，2 参数错误或 stdio 模式缺少 CLI。</returns>
    private static async Task<int> Main(string[] args)
    {
        try
        {
            return await RunAsync(args);
        }
        catch (Exception ex)
        {
            Ui.ErrorLine($"程序出现未处理的异常：{ex}");
            WaitForKeyIfInteractive();
            return 1;
        }
    }

    /// <summary>
    /// 执行启动流程。
    /// 功能描述：按顺序完成控制台配置、参数解析、标题打印、连通性测试、MCP 启动与终端循环。
    /// </summary>
    /// <param name="args">命令行参数。</param>
    /// <returns>进程退出码。</returns>
    private static async Task<int> RunAsync(string[] args)
    {
        ConfigureConsole();

        var options = AppOptions.Parse(args);

        if (options.ShowHelp)
        {
            System.Console.WriteLine(AppOptions.HelpText());
            return 0;
        }

        if (options.ShowVersion)
        {
            System.Console.WriteLine($"{AppInfo.FullVersion()}（程序集 {AppInfo.AssemblyVersion()}）");
            return 0;
        }

        var stdioMode = options.Transport == McpTransportMode.Stdio;
        var colorAllowed = !options.NoColor && !(stdioMode ? System.Console.IsErrorRedirected : System.Console.IsOutputRedirected);

        // stdio 模式下标准输出被 MCP 协议占用，所有界面与日志改写标准错误
        Ui.Configure(stdioMode ? System.Console.Error : System.Console.Out, colorAllowed);

        if (options.ParseError is not null)
        {
            Ui.ErrorLine(options.ParseError);
            Ui.WriteLine();
            Ui.Block(AppOptions.HelpText(), Ui.Dim);
            WaitForKeyIfInteractive();
            return 2;
        }

        Banner.Print($"{AppInfo.FullVersion()} · 嘉立创 EDA CLI 桥接 · MCP 服务 · RAG 知识库", options.Banner);

        using var cts = new CancellationTokenSource();
        System.Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        var state = new AppState { Options = options };

        // v1.2：创建 KiPI 服务（内置独立 Python 环境）并打印开源声明
        state.Kipi = new Kipi.KipiService(Kipi.KipiEnvironment.Resolve(options.KipiEnv));
        Kipi.KipiNotice.Print(state.Kipi.Environment.EnvRoot);

        // 第一步：与本机嘉立创 EDA CLI 的连通性测试
        var location = LcedaCliLocator.Locate(options.CliPath);
        var report = await ConnectivityTester.RunAsync(location, cts.Token);
        state.Location = location;
        state.Report = report;

        if (report.Success)
        {
            Ui.Ok($"连通性测试通过：{report.Summary}（耗时 {report.DurationMs}ms）");
            state.EnsureClient();
        }
        else
        {
            Ui.ErrorLine($"连通性测试未通过：{report.FailureReason ?? report.Summary}");
        }

        // 第二步：在子线程上启动 RAG 服务，并打印 Web 页面地址（RAG 内部日志只写文件，不输出到控制台）
        if (options.RagEnabled)
        {
            StartRag(options, state);
        }
        else
        {
            Ui.Info("本次启动不展开 RAG 服务（--no-rag）。");
        }

        // 第三步：连通性通过后展开 MCP 服务
        Task? stdioTask = null;
        if (options.AutoStartMcp && options.Transport != McpTransportMode.None)
        {
            stdioTask = StartMcp(options, state, stdioMode, cts.Token);
        }
        else
        {
            Ui.Info("本次启动不展开 MCP 服务（--mcp none / --no-mcp）。");
        }

        // 第四步：stdio 模式服务协议直到输入结束；否则进入交互式终端
        if (stdioMode)
        {
            if (stdioTask is null)
            {
                Ui.ErrorLine("stdio 模式需要可用的嘉立创 CLI，程序退出。");
                if (state.Rag is not null)
                {
                    await state.Rag.StopAsync();
                }

                return 2;
            }

            try
            {
                await stdioTask;
            }
            catch (OperationCanceledException)
            {
                // Ctrl+C 或取消，正常结束
            }

            if (state.Rag is not null)
            {
                await state.Rag.StopAsync();
            }

            return 0;
        }

        var loop = new TerminalLoop(state);
        try
        {
            await loop.RunAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            Ui.Warning("收到中断信号，正在退出。");
        }
        finally
        {
            if (state.Mcp is not null)
            {
                await state.Mcp.DisposeAsync();
            }

            if (state.Rag is not null)
            {
                await state.Rag.StopAsync();
            }
        }

        Ui.Info($"{AppInfo.ProductName} 已退出。");
        return 0;
    }

    /// <summary>
    /// 启动 RAG 服务。
    /// 功能描述：读取 dreameda.rag.json 并应用环境变量与启动参数覆盖 → 创建 RAG 服务并启动（子线程）→
    /// 在控制台打印 Web 页面地址与调用方式。启动失败只提示错误，不影响其余功能。
    /// </summary>
    /// <param name="options">启动参数。</param>
    /// <param name="state">运行状态。</param>
    private static void StartRag(AppOptions options, AppState state)
    {
        try
        {
            var ragOptions = RagOptions.Load(AppContext.BaseDirectory);
            ragOptions.ApplyEnvironment();

            if (options.RagHost is not null)
            {
                ragOptions.WebHost = options.RagHost;
            }

            if (options.RagPort is not null)
            {
                ragOptions.WebPort = options.RagPort.Value;
            }

            if (options.RagDataRoot is not null)
            {
                ragOptions.DataRoot = options.RagDataRoot;
            }

            if (!string.IsNullOrWhiteSpace(options.RagRemote))
            {
                ragOptions.Mode = RagMode.Remote;
                ragOptions.RemoteUrl = options.RagRemote!;
            }

            var rag = new RagService(ragOptions);
            rag.Start();
            state.Rag = rag;

            Ui.Rule("RAG 服务已启动");
            Ui.KeyValue("Web 页面", rag.WebUrl ?? "-", Ui.Success);
            Ui.KeyValue("调用方式", rag.Client.Description, Ui.Accent);
            Ui.KeyValue("接口地址", rag.ApiUrl ?? "-", Ui.Dim);
            Ui.KeyValue("默认知识库", ragOptions.DefaultKnowledgeBase);
            if (rag.LocalInitialized)
            {
                Ui.KeyValue("数据目录", rag.DataRoot, Ui.Dim);
            }

            Ui.KeyValue("内部日志", rag.LogFile, Ui.Dim);
            Ui.WriteLine();
        }
        catch (Exception ex)
        {
            Ui.ErrorLine($"RAG 服务启动失败：{ex.Message}");
            Ui.KeyValue("提示", "可执行 rag start 重试，或用 --no-rag 跳过 RAG", Ui.Dim);
        }
    }

    /// <summary>
    /// 按启动参数展开 MCP 服务。
    /// 功能描述：连通性测试通过（或显式 --skip-check）时启动 MCP；HTTP 模式打印连接地址，
    /// stdio 模式返回协议服务任务；未通过时给出修复提示且不启动。
    /// </summary>
    /// <param name="options">启动参数。</param>
    /// <param name="state">运行状态。</param>
    /// <param name="stdioMode">是否为 stdio 模式。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>stdio 模式下的协议服务任务；HTTP 模式返回 null。</returns>
    private static Task? StartMcp(AppOptions options, AppState state, bool stdioMode, CancellationToken ct)
    {
        if (!state.Report!.Success && !options.SkipCheck)
        {
            Ui.Warning("连通性测试未通过，MCP 服务未展开。");
            Ui.KeyValue("下一步", "安装/启动嘉立创 EDA 专业版后执行 test 重测，再执行 mcp start", Ui.Accent);
            Ui.KeyValue("强制启动", "DreamEda.exe --skip-check", Ui.Dim);
            return null;
        }

        state.EnsureClient();

        if (state.Mcp is null)
        {
            Ui.ErrorLine("未找到嘉立创 CLI，无法展开 MCP 服务。");
            return null;
        }

        if (stdioMode)
        {
            var transport = new StdioMcpTransport(state.Mcp.Server);
            McpLinkPrinter.PrintStdio(state.Mcp.Server.Registry.Tools.Count);
            return Task.Run(() => transport.RunAsync(ct), CancellationToken.None);
        }

        try
        {
            state.Mcp.StartHttp(options.Host, options.Port, options.Token);
        }
        catch (Exception ex)
        {
            Ui.ErrorLine($"MCP 服务启动失败：{ex.Message}");
            return null;
        }

        McpLinkPrinter.PrintHttp(state.Mcp.Endpoint!, state.Mcp.TokenEnabled, state.Mcp.Server.Registry.Tools.Count);
        McpLog.Service($"监听 {state.Mcp.Endpoint}，等待 MCP 客户端接入……");
        if (state.Rag is not null)
        {
            state.Rag.McpEndpoint = state.Mcp.Endpoint;
        }

        return null;
    }

    /// <summary>
    /// 配置控制台环境。
    /// 功能描述：设置 UTF-8 输入输出编码（保证中文不乱码）与窗口标题；失败时静默忽略。
    /// </summary>
    private static void ConfigureConsole()
    {
        try
        {
            var utf8 = new UTF8Encoding(false);
            System.Console.OutputEncoding = utf8;
            System.Console.InputEncoding = utf8;
        }
        catch (Exception)
        {
            // 某些宿主不支持修改编码，忽略
        }

        try
        {
            System.Console.Title = $"{AppInfo.ProductName} v{AppInfo.Version}";
        }
        catch (Exception)
        {
            // 无控制台窗口时忽略
        }
    }

    /// <summary>
    /// 交互式运行时等待用户按键。
    /// 功能描述：双击 exe 出现错误时避免窗口立即关闭；输入被重定向（自动化调用）时不等待。
    /// </summary>
    private static void WaitForKeyIfInteractive()
    {
        try
        {
            if (!System.Console.IsInputRedirected)
            {
                Ui.WriteLine("按任意键退出……", Ui.Dim);
                System.Console.ReadKey(true);
            }
        }
        catch (Exception)
        {
            // 无法读取按键时直接退出
        }
    }
}
