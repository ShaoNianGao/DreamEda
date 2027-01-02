using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DreamEda.Console;

namespace DreamEda.Kipi;

/// <summary>
/// KiPI 面板状态。
/// 功能描述：描述当前是否有 KiPI 图形面板进程在运行，以及它的 PID、启动时间、板文件与日志路径。
/// </summary>
/// <param name="Running">是否有面板进程在运行。</param>
/// <param name="Pid">面板进程 PID；未运行为 0。</param>
/// <param name="StartedAt">面板启动时间；未知为 null。</param>
/// <param name="BoardPath">启动时指定的板文件；未指定为 null。</param>
/// <param name="LogFile">面板日志文件路径。</param>
/// <param name="Message">中文状态说明。</param>
public sealed record KipiPanelStatus(
    bool Running,
    int Pid,
    DateTime? StartedAt,
    string? BoardPath,
    string LogFile,
    string Message);

/// <summary>
/// KiPI 面板启动结果。
/// 功能描述：启动成功与失败都带明确中文反馈，成功时给出进程 PID 与日志路径。
/// </summary>
/// <param name="Ok">面板是否处于运行状态（含「已在运行」的情形）。</param>
/// <param name="Message">中文反馈信息。</param>
/// <param name="Pid">面板进程 PID；未运行为 0。</param>
/// <param name="LogFile">面板日志文件路径。</param>
/// <param name="AlreadyRunning">本次调用是否发现面板已在运行。</param>
public sealed record KipiPanelStartResult(
    bool Ok,
    string Message,
    int Pid,
    string LogFile,
    bool AlreadyRunning);

/// <summary>
/// KiPI 无界面命令执行结果。
/// 功能描述：封装一次 headless 调用的成败、中文说明、结构化数据、结果文件与日志文件路径。
/// </summary>
/// <param name="Ok">命令是否成功。</param>
/// <param name="Message">中文说明（成功摘要或失败原因）。</param>
/// <param name="Data">驱动脚本返回的结构化数据；失败时为 null。</param>
/// <param name="ResultFile">结果 JSON 文件路径；不存在时为空字符串。</param>
/// <param name="LogFile">本次调用的日志文件路径。</param>
/// <param name="ExitCode">进程退出码。</param>
/// <param name="ElapsedMs">耗时（毫秒）。</param>
public sealed record KipiCommandResult(
    bool Ok,
    string Message,
    JsonNode? Data,
    string ResultFile,
    string LogFile,
    int ExitCode,
    double ElapsedMs);

/// <summary>
/// KiPI 后台任务信息。
/// 功能描述：描述一次异步分析任务的状态、起止时间与产物路径。
/// </summary>
/// <param name="JobId">任务 ID。</param>
/// <param name="Command">驱动命令名。</param>
/// <param name="State">任务状态：running / succeeded / failed。</param>
/// <param name="StartedAt">开始时间。</param>
/// <param name="FinishedAt">结束时间；未结束为 null。</param>
/// <param name="Message">中文状态说明。</param>
/// <param name="ResultFile">结果 JSON 文件路径。</param>
/// <param name="LogFile">任务日志文件路径。</param>
/// <param name="OutputDir">任务输出目录。</param>
public sealed record KipiJobInfo(
    string JobId,
    string Command,
    string State,
    DateTime StartedAt,
    DateTime? FinishedAt,
    string Message,
    string ResultFile,
    string LogFile,
    string OutputDir);

/// <summary>
/// KiPI 服务。
/// 功能描述：负责三件事——
/// 1. 图形面板的生命周期（启动 / 状态 / 停止），用内置 Python 环境与内置启动文件拉起中文界面；
/// 2. 无界面（headless）驱动 KiPI 完成仿真分析，供 MCP 工具与终端命令调用；
/// 3. 后台任务登记与查询。
/// 所有对外反馈均为中文；环境缺失、无桌面会话、进程异常退出等都会转成明确的中文原因而不是崩溃。
/// </summary>
public sealed class KipiService
{
    /// <summary>面板启动器文件名（嵌入程序集，运行时释放）。</summary>
    public const string PanelLauncherFile = "kipi_launcher.py";

    /// <summary>无界面驱动文件名（嵌入程序集，运行时释放）。</summary>
    public const string HeadlessDriverFile = "kipi_headless.py";

    /// <summary>默认无界面命令超时时间。</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(10);

    /// <summary>内置环境。</summary>
    private readonly KipiEnvironment _env;

    /// <summary>后台任务表（任务 ID → 任务信息）。</summary>
    private readonly Dictionary<string, KipiJobInfo> _jobs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>后台任务表锁。</summary>
    private readonly object _jobGate = new();

    /// <summary>面板进程（本次运行内启动的）；为 null 表示面板不是本进程启动的或已退出。</summary>
    private Process? _panelProcess;

    /// <summary>
    /// 构造 KiPI 服务。
    /// 功能描述：绑定内置环境对象；不产生任何 IO。
    /// </summary>
    /// <param name="env">内置 KiPI 环境。</param>
    public KipiService(KipiEnvironment env)
    {
        _env = env;
    }

    /// <summary>内置环境。</summary>
    public KipiEnvironment Environment => _env;

    /// <summary>
    /// 判断当前会话是否具备桌面（可以显示图形窗口）。
    /// 功能描述：服务会话（Session 0）或非交互会话无法显示 Qt 窗口；此时应给出中文提示而不是直接崩溃。
    /// </summary>
    /// <returns>具备桌面返回 true。</returns>
    public static bool HasDesktopSession()
    {
        try
        {
            if (!System.Environment.UserInteractive)
            {
                return false;
            }

            return Process.GetCurrentProcess().SessionId != 0;
        }
        catch (Exception)
        {
            // 读取失败时保守认为无桌面，由上层给出提示
            return false;
        }
    }

    /// <summary>
    /// 读取面板状态。
    /// 功能描述：优先看本次运行启动的进程，其次读状态文件里的 PID 并探测进程是否还活着；
    /// 进程已退出时清理状态文件并返回「未运行」。
    /// </summary>
    /// <returns>面板状态。</returns>
    public KipiPanelStatus GetPanelStatus()
    {
        var logFile = Path.Combine(_env.LogDir, "kipi-panel.log");
        var state = ReadPanelState();

        if (_panelProcess is { HasExited: false } process)
        {
            return new KipiPanelStatus(true, process.Id, state?.StartedAt, state?.BoardPath, logFile, "KiPI 面板运行中。");
        }

        if (state is { Pid: > 0 } && TryGetProcess(state.Pid) is { HasExited: false } alive)
        {
            return new KipiPanelStatus(true, alive.Id, state.StartedAt, state.BoardPath, logFile, "KiPI 面板运行中（由上一次运行启动）。");
        }

        if (state is not null)
        {
            DeletePanelState();
        }

        return new KipiPanelStatus(false, 0, null, null, logFile, "KiPI 面板未运行。");
    }

    /// <summary>
    /// 启动 KiPI 图形面板。
    /// 功能描述：校验内置环境 → 检查桌面会话 → 释放内置启动文件 → 用内置 Python 拉起中文界面 →
    /// 观察数秒确认进程存活 → 写入状态文件。任何一步失败都返回明确的中文原因。
    /// </summary>
    /// <param name="boardPath">启动时打开的板文件；可为空。</param>
    /// <returns>启动结果。</returns>
    public KipiPanelStartResult StartPanel(string? boardPath)
    {
        var logFile = Path.Combine(_env.LogDir, "kipi-panel.log");

        var problems = _env.Validate();
        if (problems.Count > 0)
        {
            return new KipiPanelStartResult(
                false,
                "内置 KiPI 环境不可用：" + string.Join("；", problems) + "。请确认发布包完整（kipi_env 目录），或重新执行 src\\DreamEda\\Kipi\\tools\\build-kipi-env.ps1 重建环境。",
                0,
                logFile,
                false);
        }

        var status = GetPanelStatus();
        if (status.Running)
        {
            return new KipiPanelStartResult(true, $"KiPI 面板已在运行（PID {status.Pid}），无需重复启动。", status.Pid, status.LogFile, true);
        }

        if (!HasDesktopSession())
        {
            return new KipiPanelStartResult(
                false,
                "当前会话没有桌面（可能是服务会话或无界面的远程会话），无法显示 KiPI 图形面板。"
                    + "请在有桌面的会话里执行 KiPI -s；无界面分析仍可通过 MCP 的 kipi_* 工具或 kipi analyze 命令完成。",
                0,
                logFile,
                false);
        }

        if (!string.IsNullOrWhiteSpace(boardPath) && !File.Exists(boardPath))
        {
            return new KipiPanelStartResult(false, $"板文件不存在：{boardPath}", 0, logFile, false);
        }

        try
        {
            _env.EnsureDirectories();
            _env.ExtractLaunchers();
        }
        catch (Exception ex)
        {
            return new KipiPanelStartResult(false, $"准备内置启动文件失败：{ex.Message}", 0, logFile, false);
        }

        var launcher = _env.LauncherFile(PanelLauncherFile);
        if (!File.Exists(launcher))
        {
            return new KipiPanelStartResult(false, $"未找到内置启动文件：{launcher}", 0, logFile, false);
        }

        Process process;
        try
        {
            process = StartPython(launcher, boardPath, logFile, _env.KipiSourceRoot);
        }
        catch (Exception ex)
        {
            return new KipiPanelStartResult(false, $"启动 KiPI 面板进程失败：{ex.Message}", 0, logFile, false);
        }

        // 观察数秒：进程立刻退出通常意味着启动失败（例如单实例冲突、缺少依赖）
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline && !process.HasExited)
        {
            Thread.Sleep(250);
        }

        if (process.HasExited)
        {
            var tail = ReadLogTail(logFile, 40);
            var reason = string.IsNullOrWhiteSpace(tail) ? "进程启动后立即退出。" : "进程启动后立即退出，日志尾部：\n" + tail;
            return new KipiPanelStartResult(false, $"KiPI 面板启动失败：{reason}", 0, logFile, false);
        }

        _panelProcess = process;
        WritePanelState(new PanelState
        {
            Pid = process.Id,
            StartedAt = DateTime.Now,
            BoardPath = string.IsNullOrWhiteSpace(boardPath) ? null : Path.GetFullPath(boardPath!),
        });

        return new KipiPanelStartResult(
            true,
            $"KiPI 面板已启动（PID {process.Id}），中文界面正在显示。日志：{logFile}",
            process.Id,
            logFile,
            false);
    }

    /// <summary>
    /// 停止 KiPI 图形面板。
    /// 功能描述：按状态文件里的 PID 结束面板进程及其子进程；进程已不存在时清理状态文件并给出说明。
    /// </summary>
    /// <returns>停止结果（是否成功与中文说明）。</returns>
    public (bool Ok, string Message) StopPanel()
    {
        var status = GetPanelStatus();
        if (!status.Running)
        {
            DeletePanelState();
            return (true, "KiPI 面板未在运行，无需停止。");
        }

        try
        {
            var process = _panelProcess ?? TryGetProcess(status.Pid);
            if (process is null)
            {
                DeletePanelState();
                return (false, $"未找到面板进程（PID {status.Pid}），状态文件已清理。");
            }

            process.Kill(entireProcessTree: true);
            process.WaitForExit(5000);
        }
        catch (Exception ex)
        {
            return (false, $"停止 KiPI 面板失败：{ex.Message}");
        }
        finally
        {
            _panelProcess = null;
            DeletePanelState();
        }

        return (true, $"KiPI 面板已停止（PID {status.Pid}）。");
    }

    /// <summary>
    /// 执行一次无界面（headless）KiPI 命令。
    /// 功能描述：用内置 Python 运行内置驱动脚本，完成环境自检、载入板文件、设置仿真目标、
    /// DC/AC/噪声分析与报告生成；解析驱动打印的 RESULT_JSON 行或结果文件作为返回值。
    /// 超时或异常都会转成中文错误。
    /// </summary>
    /// <param name="command">驱动命令名，例如 env / load_board / run_dc。</param>
    /// <param name="args">命令参数对象，原样透传给驱动脚本。</param>
    /// <param name="outputDir">输出目录；为 null 时使用结果目录下的时间戳子目录。</param>
    /// <param name="timeout">超时时间；为 null 时使用 <see cref="DefaultTimeout"/>。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>命令执行结果。</returns>
    public async Task<KipiCommandResult> RunHeadlessAsync(
        string command,
        JsonObject args,
        string? outputDir = null,
        TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        var logFile = Path.Combine(_env.LogDir, $"kipi-{command}.log");

        var problems = _env.Validate();
        if (problems.Count > 0)
        {
            return new KipiCommandResult(
                false,
                "内置 KiPI 环境不可用：" + string.Join("；", problems),
                null,
                string.Empty,
                logFile,
                -1,
                0);
        }

        try
        {
            _env.EnsureDirectories();
            _env.ExtractLaunchers();
        }
        catch (Exception ex)
        {
            return new KipiCommandResult(false, $"准备内置启动文件失败：{ex.Message}", null, string.Empty, logFile, -1, 0);
        }

        var driver = _env.LauncherFile(HeadlessDriverFile);
        if (!File.Exists(driver))
        {
            return new KipiCommandResult(false, $"未找到内置驱动脚本：{driver}", null, string.Empty, logFile, -1, 0);
        }

        var outDir = outputDir ?? Path.Combine(_env.ResultsDir, $"{command}-{DateTime.Now:yyyyMMdd-HHmmss}");
        Directory.CreateDirectory(outDir);
        logFile = Path.Combine(outDir, "driver.log");
        var stageFile = Path.Combine(outDir, "stages.log");
        AppendStage(stageFile, "准备启动驱动进程");

        var psi = new ProcessStartInfo(_env.PythonExe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = _env.KipiSourceRoot,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        psi.ArgumentList.Add(driver);
        psi.ArgumentList.Add("--cmd");
        psi.ArgumentList.Add(command);
        psi.ArgumentList.Add("--args");
        psi.ArgumentList.Add(args.ToJsonString());
        psi.ArgumentList.Add("--out");
        psi.ArgumentList.Add(outDir);
        // 会话目录固定在 kipi_env\work\sessions：让 load_board / set_target / run_* / report
        // 这些分属不同调用的命令能共享同一会话里的板子与求解结果。
        psi.ArgumentList.Add("--session-dir");
        psi.ArgumentList.Add(_env.SessionsDir);
        if (args["session"]?.GetValue<string>() is { Length: > 0 } session)
        {
            psi.ArgumentList.Add("--session");
            psi.ArgumentList.Add(session);
        }

        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment["PYTHONUTF8"] = "1";
        psi.Environment["PYTHONPATH"] = _env.KipiSourceRoot;
        psi.Environment["KIPI_ZH"] = "1";
        // 不让 Python 写字节码：驱动与翻译层释放到 kipi_env\launcher\，运行时生成的
        // __pycache__\*.pyc 会污染随包分发的目录（启动脚本内另有 sys.dont_write_bytecode 兜底）。
        psi.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        psi.Environment["KIPI_DRIVER_STAGE_FILE"] = stageFile;

        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        var sw = Stopwatch.StartNew();

        using var process = new Process { StartInfo = psi };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) stdout.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) stderr.AppendLine(e.Data); };

        try
        {
            process.Start();
        }
        catch (Exception ex)
        {
            AppendStage(stageFile, $"启动驱动进程失败：{ex.Message}");
            return new KipiCommandResult(false, $"启动驱动进程失败：{ex.Message}", null, string.Empty, logFile, -1, 0);
        }

        AppendStage(stageFile, $"驱动进程已启动，PID {process.Id}");
        // 必须立刻关闭子进程的标准输入：实测「继承父进程未关闭的 stdin + CreateNoWindow」会让内置 Python
        // 在导入 KiPI 依赖时永久卡死（父进程是 MCP 服务时 stdin 是一条一直打开的管道）。
        CloseStandardInput(process);
        AppendStage(stageFile, "已关闭子进程标准输入");
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        AppendStage(stageFile, "输出读取器已启动");

        var effectiveTimeout = timeout ?? DefaultTimeout;
        try
        {
            await process.WaitForExitAsync(ct).WaitAsync(effectiveTimeout, ct);
        }
        catch (TimeoutException)
        {
            TryKill(process);
            sw.Stop();
            await WriteLogAsync(logFile, stdout, stderr, "超时");
            return new KipiCommandResult(
                false,
                $"KiPI 命令 {command} 超时（超过 {effectiveTimeout.TotalSeconds:F0} 秒），进程已结束。",
                null,
                string.Empty,
                logFile,
                -1,
                sw.Elapsed.TotalMilliseconds);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }

        sw.Stop();
        AppendStage(stageFile, $"驱动进程已退出，退出码 {process.ExitCode}");
        await WriteLogAsync(logFile, stdout, stderr, null);

        var exitCode = process.ExitCode;
        var (payload, resultFile) = ReadResult(command, outDir, stdout.ToString());

        if (payload is null)
        {
            var tail = Ui.Truncate(stderr.ToString(), 400);
            return new KipiCommandResult(
                false,
                $"KiPI 命令 {command} 未返回结果（退出码 {exitCode}）。{(string.IsNullOrWhiteSpace(tail) ? string.Empty : "错误输出：" + tail)}",
                null,
                resultFile,
                logFile,
                exitCode,
                sw.Elapsed.TotalMilliseconds);
        }

        var ok = payload["ok"]?.GetValue<bool>() ?? exitCode == 0;
        var message = payload["message"]?.GetValue<string>() ?? (ok ? "完成" : "失败");
        var data = payload["data"]?.DeepClone();

        return new KipiCommandResult(ok, message, data, resultFile, logFile, exitCode, sw.Elapsed.TotalMilliseconds);
    }

    /// <summary>
    /// 启动一个后台分析任务。
    /// 功能描述：把一次 headless 调用放到后台线程执行并登记任务信息，供 kipi_job_status 查询；
    /// 任务输出写到 kipi_env\work\jobs\&lt;任务ID&gt;\。
    /// </summary>
    /// <param name="command">驱动命令名。</param>
    /// <param name="args">命令参数。</param>
    /// <param name="timeout">超时时间；为 null 时使用默认值。</param>
    /// <returns>任务 ID。</returns>
    public string StartJob(string command, JsonObject args, TimeSpan? timeout = null)
    {
        _env.EnsureDirectories();
        var jobId = $"{command}-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
        var jobDir = Path.Combine(_env.JobsDir, jobId);
        Directory.CreateDirectory(jobDir);

        var info = new KipiJobInfo(
            jobId,
            command,
            "running",
            DateTime.Now,
            null,
            "任务已启动，正在执行。",
            string.Empty,
            Path.Combine(jobDir, "driver.log"),
            jobDir);

        lock (_jobGate)
        {
            _jobs[jobId] = info;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                var result = await RunHeadlessAsync(command, args, jobDir, timeout, CancellationToken.None);
                lock (_jobGate)
                {
                    _jobs[jobId] = info with
                    {
                        State = result.Ok ? "succeeded" : "failed",
                        FinishedAt = DateTime.Now,
                        Message = result.Message,
                        ResultFile = result.ResultFile,
                        LogFile = result.LogFile,
                    };
                }
            }
            catch (Exception ex)
            {
                lock (_jobGate)
                {
                    _jobs[jobId] = info with
                    {
                        State = "failed",
                        FinishedAt = DateTime.Now,
                        Message = $"任务执行出错：{ex.Message}",
                    };
                }
            }
        });

        return jobId;
    }

    /// <summary>
    /// 查询后台任务。
    /// 功能描述：按任务 ID 返回任务状态；任务不存在时返回 null。
    /// </summary>
    /// <param name="jobId">任务 ID。</param>
    /// <returns>任务信息；不存在返回 null。</returns>
    public KipiJobInfo? GetJob(string jobId)
    {
        lock (_jobGate)
        {
            return _jobs.TryGetValue(jobId, out var info) ? info : null;
        }
    }

    /// <summary>
    /// 列出全部后台任务。
    /// 功能描述：按开始时间倒序返回任务快照。
    /// </summary>
    /// <returns>任务信息列表。</returns>
    public IReadOnlyList<KipiJobInfo> ListJobs()
    {
        lock (_jobGate)
        {
            return _jobs.Values.OrderByDescending(j => j.StartedAt).ToList();
        }
    }

    /// <summary>
    /// 读取结果 JSON。
    /// 功能描述：优先解析驱动打印的 RESULT_JSON 行；没有时读取输出目录下的 &lt;命令&gt;.json。
    /// </summary>
    /// <param name="command">命令名。</param>
    /// <param name="outDir">输出目录。</param>
    /// <param name="stdout">驱动标准输出。</param>
    /// <returns>解析到的 JSON 对象与结果文件路径。</returns>
    private static (JsonObject? Payload, string ResultFile) ReadResult(string command, string outDir, string stdout)
    {
        var resultFile = Path.Combine(outDir, $"{command}.json");

        foreach (var line in stdout.Split('\n'))
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith("RESULT_JSON:", StringComparison.Ordinal))
            {
                continue;
            }

            var json = trimmed["RESULT_JSON:".Length..].Trim();
            try
            {
                if (JsonNode.Parse(json) is JsonObject obj)
                {
                    return (obj, File.Exists(resultFile) ? resultFile : string.Empty);
                }
            }
            catch (JsonException)
            {
                // 继续尝试结果文件
            }
        }

        if (File.Exists(resultFile))
        {
            try
            {
                if (JsonNode.Parse(File.ReadAllText(resultFile)) is JsonObject obj)
                {
                    return (obj, resultFile);
                }
            }
            catch (Exception)
            {
                // 结果文件损坏，按无结果处理
            }
        }

        return (null, File.Exists(resultFile) ? resultFile : string.Empty);
    }

    /// <summary>
    /// 启动内置 Python 进程并把输出接到日志文件。
    /// 功能描述：面板启动与无界面调用共用；不弹控制台窗口，标准输出与标准错误异步写入日志。
    /// </summary>
    /// <param name="script">要执行的 Python 脚本绝对路径。</param>
    /// <param name="boardPath">可选板文件路径。</param>
    /// <param name="logFile">日志文件路径。</param>
    /// <param name="workingDirectory">工作目录。</param>
    /// <returns>已启动的进程对象。</returns>
    private Process StartPython(string script, string? boardPath, string logFile, string workingDirectory)
    {
        var psi = new ProcessStartInfo(_env.PythonExe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        psi.ArgumentList.Add(script);
        if (!string.IsNullOrWhiteSpace(boardPath))
        {
            psi.ArgumentList.Add(boardPath!);
        }

        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment["PYTHONUTF8"] = "1";
        psi.Environment["PYTHONPATH"] = _env.KipiSourceRoot;
        psi.Environment["KIPI_ZH"] = "1";
        // 不让面板进程写字节码：翻译层释放到 kipi_env\launcher\，运行时生成的
        // __pycache__\kipi_zh.cpython-311.pyc 会污染随包分发的目录（启动脚本内另有 sys.dont_write_bytecode 兜底）。
        psi.Environment["PYTHONDONTWRITEBYTECODE"] = "1";

        Directory.CreateDirectory(Path.GetDirectoryName(logFile)!);
        var writer = new StreamWriter(new FileStream(logFile, FileMode.Append, FileAccess.Write, FileShare.ReadWrite), Encoding.UTF8)
        {
            AutoFlush = true,
        };
        writer.WriteLine($"===== {DateTime.Now:yyyy-MM-dd HH:mm:ss} 启动 {script} {boardPath} =====");

        var process = new Process { StartInfo = psi };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) { lock (writer) { writer.WriteLine(e.Data); } } };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) { lock (writer) { writer.WriteLine("[stderr] " + e.Data); } } };
        process.EnableRaisingEvents = true;
        process.Exited += (_, _) =>
        {
            try
            {
                lock (writer)
                {
                    writer.WriteLine($"===== {DateTime.Now:yyyy-MM-dd HH:mm:ss} 进程退出，退出码 {SafeExitCode(process)} =====");
                    writer.Flush();
                    writer.Dispose();
                }
            }
            catch (Exception)
            {
                // 日志写入失败不影响主流程
            }
        };

        process.Start();
        CloseStandardInput(process);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    /// <summary>
    /// 写入一次无界面调用的日志。
    /// 功能描述：把标准输出、标准错误与结束标记写入日志文件，便于排查失败原因。
    /// </summary>
    /// <param name="logFile">日志文件路径。</param>
    /// <param name="stdout">标准输出缓冲。</param>
    /// <param name="stderr">标准错误缓冲。</param>
    /// <param name="note">附加说明（例如「超时」）。</param>
    /// <returns>写入完成后的任务。</returns>
    private static async Task WriteLogAsync(string logFile, StringBuilder stdout, StringBuilder stderr, string? note)
    {
        try
        {
            var builder = new StringBuilder();
            builder.AppendLine($"===== {DateTime.Now:yyyy-MM-dd HH:mm:ss} 结束 {note} =====");
            builder.AppendLine("---- stdout ----").AppendLine(stdout.ToString());
            builder.AppendLine("---- stderr ----").AppendLine(stderr.ToString());
            await File.AppendAllTextAsync(logFile, builder.ToString(), Encoding.UTF8);
        }
        catch (Exception)
        {
            // 日志写入失败不影响结果返回
        }
    }

    /// <summary>
    /// 读取日志尾部若干行。
    /// 功能描述：启动失败时把最有用的错误信息带回控制台。
    /// </summary>
    /// <param name="logFile">日志文件路径。</param>
    /// <param name="lines">行数。</param>
    /// <returns>日志尾部文本；读不到时返回空字符串。</returns>
    private static string ReadLogTail(string logFile, int lines)
    {
        try
        {
            if (!File.Exists(logFile))
            {
                return string.Empty;
            }

            var all = File.ReadAllLines(logFile);
            return string.Join(System.Environment.NewLine, all.TakeLast(lines));
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    /// <summary>
    /// 关闭子进程的标准输入。
    /// 功能描述：子进程启动后立刻关闭其标准输入写入端，让它在 stdin 上读到 EOF。
    /// 实测「子进程继承父进程未关闭的 stdin」且以 CreateNoWindow 方式启动时，
    /// 内置 Python 会在导入 KiPI 依赖的过程中永久卡死（MCP 服务模式下父进程 stdin 是一条常开的管道），
    /// 因此无界面驱动与图形面板都不允许继承标准输入。关闭失败不影响主流程。
    /// </summary>
    /// <param name="process">已启动的子进程。</param>
    private static void CloseStandardInput(Process process)
    {
        try
        {
            process.StandardInput.Close();
        }
        catch (Exception)
        {
            // 已退出或句柄不可用时忽略
        }
    }

    /// <summary>
    /// 追加一条执行阶段标记。
    /// 功能描述：把「准备启动 / 进程已启动 / 进程已退出」等阶段按时间写入输出目录下的 stages.log，
    /// 与驱动脚本写入的阶段标记（环境变量 KIPI_DRIVER_STAGE_FILE）汇总到同一个文件，
    /// 用于定位无界面调用卡死的位置；写文件失败不影响主流程。
    /// </summary>
    /// <param name="stageFile">阶段标记文件路径。</param>
    /// <param name="tag">阶段说明。</param>
    private static void AppendStage(string stageFile, string tag)
    {
        try
        {
            File.AppendAllText(stageFile, $"{DateTime.Now:HH:mm:ss.fff} host: {tag}{System.Environment.NewLine}", Encoding.UTF8);
        }
        catch (Exception)
        {
            // 诊断写入失败不影响主流程
        }
    }

    /// <summary>
    /// 结束进程树。
    /// 功能描述：超时或取消时调用；忽略已退出等异常。
    /// </summary>
    /// <param name="process">目标进程。</param>
    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception)
        {
            // 进程可能已自行退出
        }
    }

    /// <summary>
    /// 按 PID 获取进程。
    /// 功能描述：进程不存在时返回 null。
    /// </summary>
    /// <param name="pid">进程 ID。</param>
    /// <returns>进程对象或 null。</returns>
    private static Process? TryGetProcess(int pid)
    {
        try
        {
            return Process.GetProcessById(pid);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// 安全读取退出码。
    /// 功能描述：进程尚未退出或读取失败时返回 -1。
    /// </summary>
    /// <param name="process">进程对象。</param>
    /// <returns>退出码。</returns>
    private static int SafeExitCode(Process process)
    {
        try
        {
            return process.ExitCode;
        }
        catch (Exception)
        {
            return -1;
        }
    }

    /// <summary>
    /// 面板状态文件内容。
    /// 功能描述：记录面板进程 PID、启动时间与板文件，使 Dream EDA 重启后仍能查询与停止面板。
    /// </summary>
    private sealed class PanelState
    {
        /// <summary>面板进程 PID。</summary>
        public int Pid { get; set; }

        /// <summary>启动时间。</summary>
        public DateTime StartedAt { get; set; }

        /// <summary>启动时打开的板文件。</summary>
        public string? BoardPath { get; set; }
    }

    /// <summary>
    /// 读取面板状态文件。
    /// 功能描述：文件不存在或损坏时返回 null。
    /// </summary>
    /// <returns>状态对象或 null。</returns>
    private PanelState? ReadPanelState()
    {
        try
        {
            if (!File.Exists(_env.PanelStateFile))
            {
                return null;
            }

            return JsonSerializer.Deserialize<PanelState>(File.ReadAllText(_env.PanelStateFile));
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// 写入面板状态文件。
    /// 功能描述：面板启动成功后调用。
    /// </summary>
    /// <param name="state">状态对象。</param>
    private void WritePanelState(PanelState state)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_env.PanelStateFile)!);
            File.WriteAllText(_env.PanelStateFile, JsonSerializer.Serialize(state), Encoding.UTF8);
        }
        catch (Exception)
        {
            // 状态文件写不进去不影响面板本身
        }
    }

    /// <summary>
    /// 删除面板状态文件。
    /// 功能描述：面板停止或确认进程已退出后调用。
    /// </summary>
    private void DeletePanelState()
    {
        try
        {
            if (File.Exists(_env.PanelStateFile))
            {
                File.Delete(_env.PanelStateFile);
            }
        }
        catch (Exception)
        {
            // 忽略删除失败
        }
    }
}
