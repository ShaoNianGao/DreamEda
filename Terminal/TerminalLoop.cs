using System.Text;
using DreamEda.Cli;
using DreamEda.Console;
using DreamEda.Core;
using DreamEda.Mcp;
using DreamEda.Rag;

namespace DreamEda.Terminal;

/// <summary>
/// 终端命令定义。
/// 功能描述：描述一条控制台命令的代码、用法、说明与处理函数；同一份清单既用于分发，也用于 help -c 展示。
/// </summary>
/// <param name="Code">命令代码（可含空格，例如 list cli）。</param>
/// <param name="Usage">用法文本。</param>
/// <param name="Description">命令说明。</param>
/// <param name="Handler">处理函数，参数为命令代码之后的剩余参数。</param>
public sealed record TerminalCommand(
    string Code,
    string Usage,
    string Description,
    Func<string[], Task> Handler);

/// <summary>
/// 终端命令循环。
/// 功能描述：启动完成后进入交互式控制台，读取用户输入并分发到对应命令；
/// 命令清单可通过 help -c 查看，list cli 用于列出嘉立创 CLI 的接口。
/// </summary>
public sealed class TerminalLoop
{
    /// <summary>运行状态。</summary>
    private readonly AppState _state;

    /// <summary>命令清单。</summary>
    private readonly List<TerminalCommand> _commands;

    /// <summary>是否已请求退出。</summary>
    private bool _exitRequested;

    /// <summary>
    /// 构造终端命令循环。
    /// 功能描述：登记全部终端命令。
    /// </summary>
    /// <param name="state">运行状态。</param>
    public TerminalLoop(AppState state)
    {
        _state = state;
        _commands = BuildCommands();

        // v1.1：RAG 服务已启动时追加 rag 系列指令
        if (_state.Rag is not null)
        {
            _commands.AddRange(RagTerminalCommands.Build(_state.Rag));
        }

        // v1.2：KiPI 服务已创建时追加 KiPI 指令族（含 KiPI -s）
        if (_state.Kipi is not null)
        {
            _commands.AddRange(Kipi.KipiTerminalCommands.Build(_state.Kipi));
        }
    }

    /// <summary>
    /// 运行命令循环。
    /// 功能描述：打印提示符、读取输入、分发命令，直到用户执行 exit 或输入流结束。
    /// </summary>
    /// <param name="ct">取消令牌（Ctrl+C 时取消）。</param>
    /// <returns>循环结束后的任务。</returns>
    public async Task RunAsync(CancellationToken ct)
    {
        Ui.Info("输入 help -c 查看支持的终端命令，输入 list cli 查看嘉立创 CLI 接口，输入 rag help 查看 RAG 指令，输入 KiPI -s 开启 KiPI 面板。");

        while (!_exitRequested && !ct.IsCancellationRequested)
        {
            var line = Ui.ReadLine("dream-eda> ");
            if (line is null)
            {
                break;
            }

            var tokens = SplitArguments(line);
            if (tokens.Count == 0)
            {
                continue;
            }
            var command = Match(tokens, out var rest);
            if (command is null)
            {
                Ui.ErrorLine($"未知命令：{string.Join(' ', tokens)}（输入 help -c 查看支持的命令）");
                continue;
            }

            try
            {
                await command.Handler(rest);
            }
            catch (OperationCanceledException)
            {
                Ui.Warning("命令已取消。");
            }
            catch (Exception ex)
            {
                Ui.ErrorLine($"命令执行出错：{ex.Message}");
            }

            Ui.WriteLine();
        }
    }

    /// <summary>
    /// 登记全部终端命令。
    /// 功能描述：返回命令清单；help -c 展示的就是这份清单。
    /// </summary>
    /// <returns>命令清单。</returns>
    private List<TerminalCommand> BuildCommands() => new()
    {
        new TerminalCommand("help -c", "help -c", "列出本终端支持的全部命令代码", _ => Task.Run(ShowHelp)),
        new TerminalCommand("help", "help", "同 help -c", _ => Task.Run(ShowHelp)),
        new TerminalCommand("list cli", "list cli", "列举嘉立创 CLI 提供的接口（读取本机 --help）", _ => ListCliAsync()),
        new TerminalCommand("test", "test", "重新执行嘉立创 CLI 连通性测试", _ => TestAsync()),
        new TerminalCommand("status", "status", "查看 CLI、连通性、MCP 服务与编辑器会话状态", _ => StatusAsync()),
        new TerminalCommand("mcp start", "mcp start [http] [--port N] [--host H] [--token T]", "启动 MCP 服务（默认 HTTP 并打印连接地址）", StartMcpAsync),
        new TerminalCommand("mcp stop", "mcp stop", "停止 MCP 服务", _ => StopMcpAsync()),
        new TerminalCommand("mcp status", "mcp status", "查看 MCP 服务状态与连接地址", _ => Task.Run(ShowMcpStatus)),
        new TerminalCommand("mcp tools", "mcp tools", "列出 MCP 暴露的工具及其对应的 CLI 命令", _ => Task.Run(ShowMcpTools)),
        new TerminalCommand("mcp", "mcp", "同 mcp status", _ => Task.Run(ShowMcpStatus)),
        new TerminalCommand("cli", "cli <参数...>", "原样调用嘉立创 CLI，例如 cli session list", RunCliAsync),
        new TerminalCommand("version", "version", "显示程序、运行时与系统版本信息", _ => Task.Run(ShowVersion)),
        new TerminalCommand("clear", "clear", "清屏", _ => Task.Run(Ui.Clear)),
        new TerminalCommand("exit", "exit", "退出程序（quit 同效）", _ => Task.Run(RequestExit)),
        new TerminalCommand("quit", "quit", "退出程序", _ => Task.Run(RequestExit)),
    };

    /// <summary>
    /// 按输入匹配命令。
    /// 功能描述：优先匹配代码词数最多的命令（例如优先匹配 list cli 而不是 list），剩余参数交给处理函数。
    /// </summary>
    /// <param name="tokens">输入的词列表。</param>
    /// <param name="rest">命令代码之后的剩余参数。</param>
    /// <returns>匹配到的命令；未匹配返回 null。</returns>
    private TerminalCommand? Match(List<string> tokens, out string[] rest)
    {
        foreach (var command in _commands.OrderByDescending(c => c.Code.Split(' ').Length))
        {
            var codeTokens = command.Code.Split(' ');
            if (codeTokens.Length > tokens.Count)
            {
                continue;
            }

            var matched = true;
            for (var i = 0; i < codeTokens.Length; i++)
            {
                if (!string.Equals(codeTokens[i], tokens[i], StringComparison.OrdinalIgnoreCase))
                {
                    matched = false;
                    break;
                }
            }

            if (matched)
            {
                rest = tokens.Skip(codeTokens.Length).ToArray();
                return command;
            }
        }

        rest = Array.Empty<string>();
        return null;
    }

    /// <summary>
    /// 展示终端命令清单。
    /// 功能描述：对应 help -c，逐条打印命令用法与说明。
    /// </summary>
    private void ShowHelp()
    {
        Ui.Rule("终端命令（输入命令代码回车执行）");
        foreach (var command in _commands)
        {
            Ui.Write("  ", Ui.Dim);
            Ui.Write(command.Usage.PadRight(42), Ui.Accent);
            Ui.WriteLine(command.Description, Ui.Text);
        }

        Ui.WriteLine();
        Ui.WriteLine("  示例：list cli   |   status   |   mcp tools   |   cli session list   |   mcp start http --port 3200", Ui.Dim);
        if (_state.Rag is not null)
        {
            Ui.WriteLine("        rag status |   rag search 电源滤波   |   rag ingest-mixed --text 说明 --image D:/board.png   |   rag help", Ui.Dim);
        }

        if (_state.Kipi is not null)
        {
            Ui.WriteLine("        KiPI -s [板文件]   |   kipi status   |   kipi env   |   kipi analyze D:/board.kicad_pcb   |   kipi help", Ui.Dim);
        }
    }

    /// <summary>
    /// 列举嘉立创 CLI 接口。
    /// 功能描述：对应 list cli。执行本机 CLI 的 --help 并解析出命令与全局开关清单，同时标注哪些接口已被封装为 MCP 工具。
    /// </summary>
    /// <returns>执行完成后的任务。</returns>
    private async Task ListCliAsync()
    {
        if (_state.Client is null)
        {
            Ui.ErrorLine("CLI 不可用：请先执行 test 确认已找到嘉立创 CLI。");
            return;
        }

        var result = await _state.Client.RunAsync(new[] { "--help" }, null, 30_000);
        if (result.TimedOut || result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.StdOut))
        {
            Ui.ErrorLine($"读取 CLI --help 失败（退出码 {result.ExitCode}）。");
            if (!string.IsNullOrWhiteSpace(result.StdErr))
            {
                Ui.Block(result.StdErr.Trim(), Ui.Error);
            }

            return;
        }

        var catalog = CliCommandCatalog.Parse(result.StdOut);
        _state.Catalog = catalog;

        Ui.Rule($"嘉立创 CLI 接口清单 · {result.StdOut.Split('\n').FirstOrDefault(l => l.Trim().Length > 0)?.Trim()}");

        if (catalog.Commands.Count == 0)
        {
            Ui.Warning("未能从 --help 解析出命令清单，以下为原始输出：");
            Ui.Block(result.StdOut.Trim(), Ui.Text);
            return;
        }

        Ui.WriteLine("  命令：", Ui.Dim);
        foreach (var entry in catalog.Commands)
        {
            if (entry.IsGroupHeader)
            {
                Ui.Write("  " + entry.Name + "/", Ui.Warn);
                Ui.WriteLine("  " + entry.ShortDescription(80), Ui.Dim);
                continue;
            }

            var indent = entry.Group is null ? "  " : "    ";
            var tools = _state.Mcp?.Server.Registry.ToolsForCliCommand(entry.FullName()) ?? Array.Empty<string>();

            Ui.Write(indent + entry.Name.PadRight(18), Ui.Accent);
            Ui.Write(entry.ShortDescription(72).PadRight(74), Ui.Text);
            Ui.WriteLine(tools.Count > 0 ? "MCP: " + string.Join(", ", tools) : "MCP: 未封装", tools.Count > 0 ? Ui.Success : Ui.Dim);
        }

        if (catalog.GlobalFlags.Count > 0)
        {
            Ui.WriteLine();
            Ui.WriteLine("  全局开关：", Ui.Dim);
            foreach (var flag in catalog.GlobalFlags)
            {
                var flagKey = flag.Name.Split(' ')[0];
                var tools = _state.Mcp?.Server.Registry.ToolsForCliCommand(flagKey) ?? Array.Empty<string>();
                Ui.Write("  " + flag.Name.PadRight(18), Ui.Accent);
                Ui.Write(flag.ShortDescription(72).PadRight(74), Ui.Text);
                Ui.WriteLine(tools.Count > 0 ? "MCP: " + string.Join(", ", tools) : "MCP: 未封装", tools.Count > 0 ? Ui.Success : Ui.Dim);
            }
        }

        Ui.WriteLine();
        Ui.Info("以上清单读取自本机 CLI 的 --help（最权威）；未封装的接口可用 cli <参数...> 或 MCP 工具 eda_cli_raw 调用。");
    }

    /// <summary>
    /// 重新执行连通性测试。
    /// 功能描述：对应 test。重新定位 CLI 并测试；通过后更新状态并提示可启动 MCP。
    /// </summary>
    /// <returns>执行完成后的任务。</returns>
    private async Task TestAsync()
    {
        var location = LcedaCliLocator.Locate(_state.Options.CliPath);
        var report = await ConnectivityTester.RunAsync(location);
        _state.Location = location;
        _state.Report = report;

        if (!report.Success)
        {
            Ui.ErrorLine($"连通性测试未通过：{report.FailureReason ?? report.Summary}");
            return;
        }

        Ui.Ok($"连通性测试通过：{report.Summary}");
        _state.EnsureClient();

        if (_state.Mcp is { IsRunning: false })
        {
            Ui.Info("MCP 服务尚未启动，可执行 mcp start 启动。");
        }
    }

    /// <summary>
    /// 展示运行状态。
    /// 功能描述：对应 status。汇总程序、CLI、连通性、MCP 与编辑器会话信息。
    /// </summary>
    /// <returns>执行完成后的任务。</returns>
    private async Task StatusAsync()
    {
        Ui.Rule("运行状态");
        Ui.KeyValue("程序", AppInfo.FullVersion());
        Ui.KeyValue("CLI 路径", _state.Location?.Path ?? "未找到", _state.Location is null ? Ui.Error : Ui.Text);
        Ui.KeyValue("CLI 版本", _state.Report?.VersionLine ?? "-");
        Ui.KeyValue("连通性", _state.Report is null ? "未测试" : (_state.Report.Success ? "通过" : "未通过"),
            _state.Report is null ? Ui.Dim : (_state.Report.Success ? Ui.Success : Ui.Error));
        Ui.KeyValue("测试结论", _state.Report?.Summary ?? "-");
        Ui.KeyValue("编辑器在线", _state.Report?.Connected == true ? "是" : "否", _state.Report?.Connected == true ? Ui.Success : Ui.Warn);

        var mcp = _state.Mcp;
        Ui.KeyValue("MCP 传输", mcp?.TransportName ?? "未启动", mcp?.IsRunning == true ? Ui.Success : Ui.Dim);
        Ui.KeyValue("MCP 地址", mcp?.Endpoint ?? "-", mcp?.IsRunning == true ? Ui.Success : Ui.Dim);
        Ui.KeyValue("MCP 鉴权", mcp?.IsRunning == true ? (mcp.TokenEnabled ? "Bearer Token" : "无") : "-");
        Ui.KeyValue("MCP 工具数", mcp is null ? "-" : mcp.Server.Registry.Tools.Count.ToString());

        var rag = _state.Rag;
        if (rag is not null)
        {
            Ui.KeyValue("RAG 服务", rag.IsRunning ? "运行中" : "未运行", rag.IsRunning ? Ui.Success : Ui.Dim);
            Ui.KeyValue("RAG 调用", rag.Client.Description, Ui.Accent);
            Ui.KeyValue("RAG 页面", rag.WebUrl ?? "-", rag.IsRunning ? Ui.Success : Ui.Dim);
            Ui.KeyValue("RAG 知识库", rag.Options.DefaultKnowledgeBase);
        }
        else
        {
            Ui.KeyValue("RAG 服务", "未启用（--no-rag 或启动失败）", Ui.Dim);
        }

        if (_state.Client is null)
        {
            return;
        }

        var sessions = await _state.Client.RunAsync(new[] { "session", "list" }, null, 30_000);
        if (sessions.Envelope?.Ok == true && sessions.Envelope.Value is { ValueKind: System.Text.Json.JsonValueKind.Array } array)
        {
            Ui.KeyValue("编辑器会话", $"{array.GetArrayLength()} 个", array.GetArrayLength() > 0 ? Ui.Success : Ui.Dim);
            foreach (var item in array.EnumerateArray())
            {
                var id = item.TryGetProperty("sessionId", out var idProp) ? idProp.ToString() : "?";
                var status = item.TryGetProperty("status", out var statusProp) ? statusProp.ToString() : "?";
                var title = item.TryGetProperty("title", out var titleProp) ? titleProp.ToString() : string.Empty;
                Ui.WriteLine($"    {id}  [{status}]  {Ui.Truncate(title, 60)}", Ui.Dim);
            }
        }
        else
        {
            Ui.KeyValue("编辑器会话", "读取失败", Ui.Warn);
        }
    }

    /// <summary>
    /// 启动 MCP 服务。
    /// 功能描述：对应 mcp start。解析传输方式与监听参数，启动 HTTP 传输并打印连接地址。
    /// </summary>
    /// <param name="args">命令参数：可选 http，以及 --port/--host/--token。</param>
    /// <returns>执行完成后的任务。</returns>
    private Task StartMcpAsync(string[] args)
    {
        _state.EnsureClient();

        if (_state.Mcp is null || _state.Client is null)
        {
            Ui.ErrorLine("CLI 不可用，无法启动 MCP 服务。请先执行 test。");
            return Task.CompletedTask;
        }

        if (_state.Mcp.IsRunning)
        {
            Ui.Warning($"MCP 服务已在运行：{_state.Mcp.Endpoint}（如需更换端口请先 mcp stop）");
            return Task.CompletedTask;
        }

        var transport = "http";
        var host = _state.Options.Host;
        var port = _state.Options.Port;
        string? token = _state.Options.Token;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "http":
                case "stdio":
                    transport = args[i].ToLowerInvariant();
                    break;
                case "--host" when i + 1 < args.Length:
                    host = args[++i];
                    break;
                case "--port" when i + 1 < args.Length && int.TryParse(args[i + 1], out var parsedPort):
                    port = parsedPort;
                    i++;
                    break;
                case "--token" when i + 1 < args.Length:
                    token = args[++i];
                    break;
                default:
                    Ui.ErrorLine($"无法识别的参数：{args[i]}");
                    return Task.CompletedTask;
            }
        }

        if (transport == "stdio")
        {
            Ui.Warning("stdio 模式必须由 MCP 客户端以子进程方式拉起，不能在当前交互控制台里切换。");
            Ui.KeyValue("请改用", $"{Environment.ProcessPath ?? "DreamEda.exe"} --mcp stdio", Ui.Accent);
            return Task.CompletedTask;
        }

        try
        {
            _state.Mcp.StartHttp(host, port, token);
        }
        catch (Exception ex)
        {
            Ui.ErrorLine($"MCP 服务启动失败：{ex.Message}");
            return Task.CompletedTask;
        }

        McpLinkPrinter.PrintHttp(_state.Mcp.Endpoint!, _state.Mcp.TokenEnabled, _state.Mcp.Server.Registry.Tools.Count);
        McpLog.Service($"监听 {_state.Mcp.Endpoint}，等待 MCP 客户端接入……");
        return Task.CompletedTask;
    }

    /// <summary>
    /// 停止 MCP 服务。
    /// 功能描述：对应 mcp stop。
    /// </summary>
    /// <returns>执行完成后的任务。</returns>
    private async Task StopMcpAsync()
    {
        if (_state.Mcp is null || !_state.Mcp.IsRunning)
        {
            Ui.Warning("MCP 服务未在运行。");
            return;
        }

        await _state.Mcp.StopAsync();
        McpLog.Service("已停止。");
    }

    /// <summary>
    /// 展示 MCP 服务状态。
    /// 功能描述：对应 mcp status / mcp。
    /// </summary>
    private void ShowMcpStatus()
    {
        var mcp = _state.Mcp;
        Ui.Rule("MCP 服务状态");
        Ui.KeyValue("运行状态", mcp?.IsRunning == true ? "运行中" : "未运行", mcp?.IsRunning == true ? Ui.Success : Ui.Dim);
        Ui.KeyValue("传输方式", mcp?.TransportName ?? "未启动");
        Ui.KeyValue("连接地址", mcp?.Endpoint ?? "-", mcp?.IsRunning == true ? Ui.Success : Ui.Dim);
        Ui.KeyValue("监听端口", mcp?.IsRunning == true ? mcp.Port.ToString() : "-");
        Ui.KeyValue("鉴权", mcp?.IsRunning == true ? (mcp.TokenEnabled ? "Bearer Token" : "无") : "-");
        Ui.KeyValue("工具数量", mcp is null ? "-" : mcp.Server.Registry.Tools.Count.ToString());
    }

    /// <summary>
    /// 展示 MCP 工具清单。
    /// 功能描述：对应 mcp tools，逐条列出工具名、标题与对应的 CLI 命令。
    /// </summary>
    private void ShowMcpTools()
    {
        if (_state.Mcp is null)
        {
            Ui.ErrorLine("CLI 不可用，MCP 工具集未创建。");
            return;
        }

        var tools = _state.Mcp.Server.Registry.Tools;
        Ui.Rule($"MCP 工具清单（共 {tools.Count} 个）");
        foreach (var tool in tools)
        {
            Ui.Write("  " + tool.Name.PadRight(28), Ui.Accent);
            Ui.Write(tool.Title.PadRight(20), Ui.Text);
            Ui.WriteLine($"CLI: {tool.CliCommand}", Ui.Dim);
        }

        Ui.WriteLine();
        Ui.Info("工具参数与说明可通过 MCP 的 tools/list 获取；未封装的 CLI 接口可用 eda_cli_raw。");
    }

    /// <summary>
    /// 原样调用嘉立创 CLI。
    /// 功能描述：对应终端命令 cli 加若干参数。把参数透传给 CLI，并彩色打印返回的 JSON 或文本。
    /// </summary>
    /// <param name="args">透传给 CLI 的参数。</param>
    /// <returns>执行完成后的任务。</returns>
    private async Task RunCliAsync(string[] args)
    {
        if (_state.Client is null)
        {
            Ui.ErrorLine("CLI 不可用：请先执行 test。");
            return;
        }

        if (args.Length == 0)
        {
            Ui.Warning("用法：cli <参数...>，例如 cli session list 或 cli doctor");
            return;
        }

        Ui.Write("> lceda-pro ", Ui.Dim);
        Ui.WriteLine(string.Join(' ', args), Ui.Accent);

        var result = await _state.Client.RunAsync(args, null, LcedaCliClient.DefaultTimeoutMs);

        if (!string.IsNullOrWhiteSpace(result.StdOut))
        {
            var text = result.StdOut.Trim();
            Ui.Block(Ui.TryPrettyJson(text, out var pretty) ? pretty : text, Ui.Text);
        }

        if (!string.IsNullOrWhiteSpace(result.StdErr))
        {
            Ui.Block(result.StdErr.Trim(), Ui.Error);
        }

        var status = result.TimedOut ? "超时" : $"退出码 {result.ExitCode}";
        Ui.Write($"[{status} · {result.DurationMs}ms]", result.Success ? Ui.Success : Ui.Error);

        if (result.Envelope is not null)
        {
            Ui.Write(" ", Ui.Dim);
            Ui.WriteLine(result.Envelope.Summary(), result.Envelope.Ok ? Ui.Success : Ui.Error);
        }
        else
        {
            Ui.WriteLine();
        }
    }

    /// <summary>
    /// 展示版本信息。
    /// 功能描述：对应 version。输出程序版本、程序集版本、.NET 运行时与操作系统版本。
    /// </summary>
    private void ShowVersion()
    {
        Ui.Rule("版本信息");
        Ui.KeyValue("程序", AppInfo.FullVersion());
        Ui.KeyValue("程序集版本", AppInfo.AssemblyVersion());
        Ui.KeyValue("MCP 服务名", AppInfo.ServerName);
        Ui.KeyValue(".NET 运行时", Environment.Version.ToString());
        Ui.KeyValue("操作系统", Environment.OSVersion.VersionString);
        Ui.KeyValue("进程架构", System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString());
    }

    /// <summary>
    /// 请求退出命令循环。
    /// 功能描述：对应 exit / quit。
    /// </summary>
    private void RequestExit() => _exitRequested = true;

    /// <summary>
    /// 把一行输入拆成参数列表。
    /// 功能描述：支持双引号与单引号包裹带空格的参数，其余按空白分隔；
    /// 同时忽略 BOM 与零宽字符（管道输入时可能出现在首行，避免命令无法识别）。
    /// </summary>
    /// <param name="line">输入行。</param>
    /// <returns>参数列表。</returns>
    private static List<string> SplitArguments(string line)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        char? quote = null;

        foreach (var ch in line)
        {
            if (ch is '\uFEFF' or '\u200B' or '\u200C' or '\u200D')
            {
                continue;
            }

            if (quote is not null)
            {
                if (ch == quote)
                {
                    quote = null;
                }
                else
                {
                    current.Append(ch);
                }

                continue;
            }

            if (ch is '"' or '\'')
            {
                quote = ch;
                continue;
            }

            if (char.IsWhiteSpace(ch))
            {
                if (current.Length > 0)
                {
                    result.Add(current.ToString());
                    current.Clear();
                }

                continue;
            }

            current.Append(ch);
        }

        if (current.Length > 0)
        {
            result.Add(current.ToString());
        }

        return result;
    }
}
