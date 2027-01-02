using System.Text.Json.Nodes;
using DreamEda.Console;
using DreamEda.Terminal;

namespace DreamEda.Kipi;

/// <summary>
/// KiPI 终端命令。
/// 功能描述：提供一组可扩展的 KiPI 指令，其中 <c>KiPI -s</c> 用于开启 KiPI 图形面板；
/// 另含 status / stop / env / analyze / help 等辅助指令。所有指令的成功与失败都给出明确的中文反馈，
/// 并且都会出现在 <c>help -c</c> 的命令清单里。
/// </summary>
public static class KipiTerminalCommands
{
    /// <summary>
    /// 构造 KiPI 指令族。
    /// 功能描述：返回可直接追加到终端命令清单的指令列表。
    /// </summary>
    /// <param name="kipi">KiPI 服务。</param>
    /// <returns>指令列表。</returns>
    public static IReadOnlyList<TerminalCommand> Build(KipiService kipi) => new List<TerminalCommand>
    {
        new TerminalCommand("kipi -s", "KiPI -s [板文件]", "开启 KiPI 图形面板（中文界面，可选打开板文件）", args => Task.Run(() => StartPanel(kipi, args))),
        new TerminalCommand("kipi status", "kipi status", "查看 KiPI 面板进程与内置环境状态", _ => Task.Run(() => ShowStatus(kipi))),
        new TerminalCommand("kipi stop", "kipi stop", "停止 KiPI 面板进程", _ => Task.Run(() => StopPanel(kipi))),
        new TerminalCommand("kipi env", "kipi env", "内置 Python 环境与 KiPI 版本自检（无界面）", _ => EnvAsync(kipi)),
        new TerminalCommand("kipi analyze", "kipi analyze <板文件> [设置文件]", "无界面跑一次 DC 电源完整性分析并打印摘要", args => AnalyzeAsync(kipi, args)),
        new TerminalCommand("kipi help", "kipi help", "查看 KiPI 指令说明", _ => Task.Run(ShowHelp)),
        new TerminalCommand("kipi", "kipi", "同 kipi help", _ => Task.Run(ShowHelp)),
    };

    /// <summary>
    /// 处理 <c>KiPI -s</c>。
    /// 功能描述：启动 KiPI 图形面板；成功打印进程 PID 与日志路径，失败打印中文原因。
    /// </summary>
    /// <param name="kipi">KiPI 服务。</param>
    /// <param name="args">命令参数，第一个参数可以是板文件路径。</param>
    private static void StartPanel(KipiService kipi, string[] args)
    {
        var board = args.FirstOrDefault(a => !a.StartsWith("-", StringComparison.Ordinal));
        var result = kipi.StartPanel(board);

        if (result.Ok)
        {
            Ui.Ok(result.Message);
            Ui.KeyValue("进程 PID", result.Pid.ToString(), Ui.Success);
            Ui.KeyValue("面板日志", result.LogFile, Ui.Dim);
            if (result.AlreadyRunning)
            {
                Ui.KeyValue("提示", "如需重新打开面板，请先执行 kipi stop", Ui.Dim);
            }
        }
        else
        {
            Ui.ErrorLine(result.Message);
            Ui.KeyValue("面板日志", result.LogFile, Ui.Dim);
            Ui.KeyValue("替代方案", "无界面分析：kipi analyze <板文件>，或使用 MCP 的 kipi_* 工具", Ui.Dim);
        }
    }

    /// <summary>
    /// 处理 <c>kipi status</c>。
    /// 功能描述：打印面板进程状态与内置环境校验结果。
    /// </summary>
    /// <param name="kipi">KiPI 服务。</param>
    private static void ShowStatus(KipiService kipi)
    {
        var status = kipi.GetPanelStatus();
        Ui.Rule("KiPI 状态");
        Ui.KeyValue("面板进程", status.Running ? $"运行中（PID {status.Pid}）" : "未运行", status.Running ? Ui.Success : Ui.Dim);
        if (status.StartedAt is { } started)
        {
            Ui.KeyValue("启动时间", started.ToString("yyyy-MM-dd HH:mm:ss"));
        }

        if (!string.IsNullOrWhiteSpace(status.BoardPath))
        {
            Ui.KeyValue("板文件", status.BoardPath!);
        }

        Ui.KeyValue("面板日志", status.LogFile, Ui.Dim);

        var problems = kipi.Environment.Validate();
        Ui.KeyValue("内置环境", problems.Count == 0 ? "就绪" : "不可用", problems.Count == 0 ? Ui.Success : Ui.Error);
        Ui.KeyValue("环境目录", kipi.Environment.EnvRoot, Ui.Dim);
        Ui.KeyValue("桌面会话", KipiService.HasDesktopSession() ? "可用" : "无（无法显示图形面板）",
            KipiService.HasDesktopSession() ? Ui.Success : Ui.Warn);

        foreach (var problem in problems)
        {
            Ui.WriteLine("    " + problem, Ui.Error);
        }

        var jobs = kipi.ListJobs();
        if (jobs.Count > 0)
        {
            Ui.KeyValue("后台任务", $"{jobs.Count} 个", Ui.Accent);
            foreach (var job in jobs.Take(5))
            {
                Ui.WriteLine($"    {job.JobId}  [{job.State}]  {Ui.Truncate(job.Message, 60)}", Ui.Dim);
            }
        }
    }

    /// <summary>
    /// 处理 <c>kipi stop</c>。
    /// 功能描述：停止面板进程并打印结果。
    /// </summary>
    /// <param name="kipi">KiPI 服务。</param>
    private static void StopPanel(KipiService kipi)
    {
        var (ok, message) = kipi.StopPanel();
        if (ok)
        {
            Ui.Ok(message);
        }
        else
        {
            Ui.ErrorLine(message);
        }
    }

    /// <summary>
    /// 处理 <c>kipi env</c>。
    /// 功能描述：先做本地校验，再调用内置驱动做一次无界面环境自检并打印返回数据。
    /// </summary>
    /// <param name="kipi">KiPI 服务。</param>
    /// <returns>执行完成后的任务。</returns>
    private static async Task EnvAsync(KipiService kipi)
    {
        Ui.Rule("KiPI 内置环境自检");
        var problems = kipi.Environment.Validate();
        if (problems.Count > 0)
        {
            foreach (var problem in problems)
            {
                Ui.ErrorLine(problem);
            }

            return;
        }

        Ui.KeyValue("环境目录", kipi.Environment.EnvRoot);
        Ui.KeyValue("Python", kipi.Environment.PythonExe, Ui.Dim);

        var result = await kipi.RunHeadlessAsync("env", new JsonObject(), null, TimeSpan.FromMinutes(2));
        if (!result.Ok)
        {
            Ui.ErrorLine(result.Message);
            Ui.KeyValue("日志", result.LogFile, Ui.Dim);
            return;
        }

        Ui.Ok(result.Message);
        if (result.Data is JsonObject data)
        {
            foreach (var pair in data)
            {
                Ui.KeyValue(pair.Key, pair.Value?.ToString() ?? "-", Ui.Text);
            }
        }

        Ui.KeyValue("耗时", $"{result.ElapsedMs:F0} ms", Ui.Dim);
    }

    /// <summary>
    /// 处理 <c>kipi analyze</c>。
    /// 功能描述：无界面载入板文件并执行一次 DC 分析，打印关键指标与结果文件路径。
    /// </summary>
    /// <param name="kipi">KiPI 服务。</param>
    /// <param name="args">参数：板文件路径与可选设置文件路径。</param>
    /// <returns>执行完成后的任务。</returns>
    private static async Task AnalyzeAsync(KipiService kipi, string[] args)
    {
        var positional = args.Where(a => !a.StartsWith("-", StringComparison.Ordinal)).ToArray();
        if (positional.Length == 0)
        {
            Ui.ErrorLine("用法：kipi analyze <板文件> [设置文件]");
            return;
        }

        var board = Path.GetFullPath(positional[0]);
        if (!File.Exists(board))
        {
            Ui.ErrorLine($"板文件不存在：{board}");
            return;
        }

        var payload = new JsonObject { ["path"] = board };
        if (positional.Length > 1)
        {
            payload["setup"] = Path.GetFullPath(positional[1]);
        }

        Ui.Info($"正在无界面分析：{board}");
        var result = await kipi.RunHeadlessAsync("run_dc", payload);

        if (!result.Ok)
        {
            Ui.ErrorLine(result.Message);
            Ui.KeyValue("日志", result.LogFile, Ui.Dim);
            return;
        }

        Ui.Ok(result.Message);
        if (result.Data is JsonObject data)
        {
            foreach (var pair in data)
            {
                Ui.KeyValue(pair.Key, Ui.Truncate(pair.Value?.ToString(), 100));
            }
        }

        if (!string.IsNullOrEmpty(result.ResultFile))
        {
            Ui.KeyValue("结果文件", result.ResultFile, Ui.Success);
        }

        Ui.KeyValue("日志", result.LogFile, Ui.Dim);
        Ui.KeyValue("耗时", $"{result.ElapsedMs:F0} ms", Ui.Dim);
    }

    /// <summary>
    /// 打印 KiPI 指令说明。
    /// 功能描述：对应 <c>kipi help</c> 与裸 <c>kipi</c>。
    /// </summary>
    private static void ShowHelp()
    {
        Ui.Rule("KiPI 指令");
        Ui.WriteLine("  KiPI -s [板文件]            开启 KiPI 图形面板（中文界面）", Ui.Accent);
        Ui.WriteLine("  kipi status                 查看面板进程与内置环境状态", Ui.Accent);
        Ui.WriteLine("  kipi stop                   停止面板进程", Ui.Accent);
        Ui.WriteLine("  kipi env                    内置 Python 环境与 KiPI 版本自检（无界面）", Ui.Accent);
        Ui.WriteLine("  kipi analyze <板文件> [设置]  无界面跑一次 DC 电源完整性分析", Ui.Accent);
        Ui.WriteLine("  kipi help                   本说明", Ui.Accent);
        Ui.WriteLine();
        Ui.Info("仿真全流程（载入板文件、设置目标、DC/AC/噪声、任务状态、结果与报告）请使用 MCP 的 kipi_* 工具。");
    }
}
