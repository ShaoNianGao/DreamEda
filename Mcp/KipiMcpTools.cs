using System.Text.Json;
using System.Text.Json.Nodes;
using DreamEda.Kipi;

namespace DreamEda.Mcp;

/// <summary>
/// KiPI 仿真相关的 MCP 工具。
/// 功能描述：在已有 MCP 服务上扩展一组 kipi_* 工具，覆盖 KiPI 仿真全流程——
/// 环境与版本自检、面板启动/停止/状态、载入板文件、设置仿真目标与参数、
/// DC 导电/电源树分析、AC 阻抗扫频分析、噪声/热环路分析、后台任务状态查询、
/// 获取结果与报告文件路径与内容摘要。
/// 这些工具优先走无界面（headless）路径：用内置 Python 环境运行内置驱动脚本完成分析，
/// 图形面板只是额外入口；因此在无桌面的会话里同样可用。
/// </summary>
public static class KipiMcpTools
{
    /// <summary>KiPI 服务不可用时的提示。</summary>
    private const string NotAvailableMessage =
        "KiPI 服务不可用：内置 kipi_env 环境缺失或未初始化。请确认发布包完整后重试，或在终端执行 kipi env 查看具体原因。";

    /// <summary>默认会话 ID。</summary>
    private const string DefaultSession = "default";

    /// <summary>
    /// 把 KiPI 工具登记到注册表。
    /// 功能描述：在 McpTools.CreateDefault 末尾调用；每个工具都带一个直接执行的处理器。
    /// </summary>
    /// <param name="registry">工具注册表。</param>
    /// <param name="kipiProvider">KiPI 服务提供者；返回 null 表示服务不可用。</param>
    public static void AddKipiTools(McpToolRegistry registry, Func<KipiService?> kipiProvider)
    {
        registry.Add(new McpToolDefinition
        {
            Name = "kipi_env_check",
            Title = "KiPI 环境自检",
            Description = "检查内置 KiPI 运行环境：Python 解释器、KiPI 版本、依赖模块是否齐全、能否导入核心求解模块。"
                + "调用任何 kipi_* 仿真工具前建议先调用它确认环境可用。",
            CliCommand = "(KiPI 内置环境)",
            InputSchema = new McpTools.SchemaBuilder().Build(),
            Handler = async (_, ct) =>
            {
                if (kipiProvider() is not { } kipi)
                {
                    return NotAvailable();
                }

                var problems = kipi.Environment.Validate();
                if (problems.Count > 0)
                {
                    return Error("内置 KiPI 环境不可用：" + string.Join("；", problems));
                }

                var result = await kipi.RunHeadlessAsync("env", new JsonObject(), null, TimeSpan.FromMinutes(2), ct);
                return ToToolResult("kipi_env_check", result, extra: new JsonObject
                {
                    ["env_root"] = kipi.Environment.EnvRoot,
                    ["python"] = kipi.Environment.PythonExe,
                    ["source_root"] = kipi.Environment.KipiSourceRoot,
                });
            },
        });

        registry.Add(new McpToolDefinition
        {
            Name = "kipi_panel_start",
            Title = "启动 KiPI 面板",
            Description = "启动 KiPI 图形面板（中文界面，PySide6 窗口）。需要桌面会话；无桌面时返回明确的中文错误而不是崩溃。"
                + "可选传入板文件路径直接打开。面板与无界面分析相互独立。",
            CliCommand = "(KiPI 面板)",
            InputSchema = new McpTools.SchemaBuilder()
                .String("board", "启动时打开的板文件绝对路径（.kicad_pcb / .kipi.json.gz 等）；留空则打开空面板")
                .Build(),
            Handler = (args, _) =>
            {
                if (kipiProvider() is not { } kipi)
                {
                    return Task.FromResult(NotAvailable());
                }

                var board = GetString(args, "board");
                var result = kipi.StartPanel(board);
                return Task.FromResult(new McpToolResult
                {
                    Text = new JsonObject
                    {
                        ["ok"] = result.Ok,
                        ["message"] = result.Message,
                        ["pid"] = result.Pid,
                        ["already_running"] = result.AlreadyRunning,
                        ["log_file"] = result.LogFile,
                        ["desktop_session"] = KipiService.HasDesktopSession(),
                    }.ToJsonString(Json),
                    IsError = !result.Ok,
                });
            },
        });

        registry.Add(new McpToolDefinition
        {
            Name = "kipi_panel_stop",
            Title = "停止 KiPI 面板",
            Description = "停止正在运行的 KiPI 图形面板进程（含其子进程）。面板未运行时返回成功并说明无需停止。",
            CliCommand = "(KiPI 面板)",
            InputSchema = new McpTools.SchemaBuilder().Build(),
            Handler = (args, _) =>
            {
                if (kipiProvider() is not { } kipi)
                {
                    return Task.FromResult(NotAvailable());
                }

                var (ok, message) = kipi.StopPanel();
                return Task.FromResult(new McpToolResult
                {
                    Text = new JsonObject
                    {
                        ["ok"] = ok,
                        ["message"] = message,
                    }.ToJsonString(Json),
                    IsError = !ok,
                });
            },
        });

        registry.Add(new McpToolDefinition
        {
            Name = "kipi_panel_status",
            Title = "KiPI 面板状态",
            Description = "查看 KiPI 图形面板是否在运行、进程 PID、启动时间、板文件与日志路径，并同时返回内置环境校验结果。",
            CliCommand = "(KiPI 面板)",
            InputSchema = new McpTools.SchemaBuilder().Build(),
            Handler = (args, _) =>
            {
                if (kipiProvider() is not { } kipi)
                {
                    return Task.FromResult(NotAvailable());
                }

                var status = kipi.GetPanelStatus();
                var problems = kipi.Environment.Validate();
                return Task.FromResult(new McpToolResult
                {
                    Text = new JsonObject
                    {
                        ["ok"] = true,
                        ["message"] = status.Message,
                        ["data"] = new JsonObject
                        {
                            ["running"] = status.Running,
                            ["pid"] = status.Pid,
                            ["started_at"] = status.StartedAt?.ToString("yyyy-MM-dd HH:mm:ss"),
                            ["board"] = status.BoardPath,
                            ["log_file"] = status.LogFile,
                            ["desktop_session"] = KipiService.HasDesktopSession(),
                            ["env_ready"] = problems.Count == 0,
                            ["env_problems"] = new JsonArray(problems.Select(p => (JsonNode)p!).ToArray()),
                        },
                    }.ToJsonString(Json),
                    IsError = false,
                });
            },
        });

        registry.Add(new McpToolDefinition
        {
            Name = "kipi_load_board",
            Title = "载入 KiPI 板文件",
            Description = "载入一块 PCB 板文件（.kicad_pcb / .kipi.json.gz 快照 / ODB++ / HyperLynx），返回板子概要（层数、网络、器件、尺寸等）。"
                + "同一 session 下后续的设置与分析命令会复用这块板。",
            CliCommand = "(KiPI 无界面驱动)",
            RequiredArguments = new[] { "path" },
            InputSchema = new McpTools.SchemaBuilder()
                .String("path", "板文件绝对路径", true)
                .String("session", "会话 ID；留空使用 default")
                .Build(),
            Handler = async (args, ct) =>
            {
                if (kipiProvider() is not { } kipi)
                {
                    return NotAvailable();
                }

                var path = GetString(args, "path");
                if (path is null || !File.Exists(path))
                {
                    return Error($"板文件不存在：{path ?? "(未提供)"}");
                }

                var result = await kipi.RunHeadlessAsync("load_board", BuildArgs(args), null, ResolveTimeout(args), ct);
                return ToToolResult("kipi_load_board", result);
            },
        });

        registry.Add(new McpToolDefinition
        {
            Name = "kipi_set_target",
            Title = "设置 KiPI 仿真目标",
            Description = "设置或应用仿真目标与参数：载入 .kipi-setup.yml 设置文件（电源轨、稳压器、负载、串联器件、网格与求解参数），"
                + "返回解析后的目标概要。可与 kipi_load_board 使用同一 session。",
            CliCommand = "(KiPI 无界面驱动)",
            InputSchema = new McpTools.SchemaBuilder()
                .String("setup", "设置文件（.kipi-setup.yml）绝对路径")
                .String("path", "板文件绝对路径；留空则使用同一 session 已载入的板")
                .String("session", "会话 ID；留空使用 default")
                .Object("targets", "直接给出的仿真目标对象（电源轨/负载/VRM 等），结构与设置文件一致")
                .Build(),
            ValidateArguments = args =>
                GetString(args, "setup") is null && GetString(args, "path") is null && args["targets"] is null
                    ? "setup、path、targets 至少要提供一个"
                    : null,
            Handler = async (args, ct) =>
            {
                if (kipiProvider() is not { } kipi)
                {
                    return NotAvailable();
                }

                var result = await kipi.RunHeadlessAsync("setup", BuildArgs(args), null, ResolveTimeout(args), ct);
                return ToToolResult("kipi_set_target", result);
            },
        });

        AddAnalysisTool(registry, kipiProvider, new AnalysisToolSpec(
            "kipi_run_dc",
            "KiPI DC 导电/电源树分析",
            "执行 DC 电源完整性分析：导电有限元求解（IR drop / 电流密度）、电源树、过孔电流与可选电热协同仿真。"
                + "可直接传入板文件与设置文件一次完成载入与分析，也可复用同一 session 已载入的板。"
                + "async=true 时立即返回 job_id，用 kipi_job_status 查询进度。",
            ExtraSchema: b => b
                .Boolean("include_thermal", "是否同时做电热协同仿真（默认 false）")));

        AddAnalysisTool(registry, kipiProvider, new AnalysisToolSpec(
            "kipi_run_ac",
            "KiPI AC 阻抗扫频分析",
            "执行 AC PDN 阻抗扫频分析：返回各探测点的阻抗曲线关键点（峰值阻抗、对应频率、目标阻抗对比）。"
                + "可通过 f_start / f_stop / points 指定扫频范围与点数。",
            ExtraSchema: b => b
                .String("rail", "AC 仿真的电源轨（VRM 名）；留空则用设置文件里的 ac.rail，仅一个 VRM 时自动取它")
                .String("ground", "AC 仿真的地网络名；留空则用设置文件里的 ac.ground 或 VRM 的默认地")
                .Number("f_start", "扫频起始频率（Hz）；留空用设置文件里的值")
                .Number("f_stop", "扫频终止频率（Hz）；留空用设置文件里的值")
                .Integer("points", "每十倍频程的扫频点数（对应设置文件的 points_per_decade）；留空用设置文件里的值", false, 1, 100_000)));

        AddAnalysisTool(registry, kipiProvider, new AnalysisToolSpec(
            "kipi_run_noise",
            "KiPI 噪声/热环路分析",
            "执行噪声分析：耦合噪声、热环路寄生电感、受害网络（victim）求解，返回关键指标与最差情况。",
            ExtraSchema: b => b
                .String("aggressor", "噪声分析的干扰源（aggressor）名称；留空则用设置文件里的值，仅一个时自动取它")));

        registry.Add(new McpToolDefinition
        {
            Name = "kipi_job_status",
            Title = "KiPI 任务状态",
            Description = "查询后台分析任务状态。传 job_id 查单个任务；不传则列出全部任务（含状态、起止时间、结果与日志路径）。",
            CliCommand = "(KiPI 无界面驱动)",
            InputSchema = new McpTools.SchemaBuilder()
                .String("job_id", "任务 ID；留空列出全部任务")
                .Build(),
            Handler = (args, _) =>
            {
                if (kipiProvider() is not { } kipi)
                {
                    return Task.FromResult(NotAvailable());
                }

                var jobId = GetString(args, "job_id");
                if (jobId is not null)
                {
                    var job = kipi.GetJob(jobId);
                    if (job is null)
                    {
                        return Task.FromResult(Error($"任务不存在：{jobId}"));
                    }

                    return Task.FromResult(Ok("任务状态", JobToJson(job)));
                }

                var jobs = kipi.ListJobs();
                return Task.FromResult(Ok($"共 {jobs.Count} 个任务", new JsonObject
                {
                    ["jobs"] = new JsonArray(jobs.Select(j => (JsonNode)JobToJson(j)).ToArray()),
                }));
            },
        });

        registry.Add(new McpToolDefinition
        {
            Name = "kipi_result",
            Title = "KiPI 结果与报告",
            Description = "获取分析结果：返回结果 JSON 的内容摘要、输出目录下的全部产物（JSON/HTML/PDF 报告）绝对路径与大小。"
                + "可用 job_id 指定后台任务，或用 output_dir 直接指定一次分析留下的输出目录。",
            CliCommand = "(KiPI 无界面驱动)",
            InputSchema = new McpTools.SchemaBuilder()
                .String("job_id", "后台任务 ID")
                .String("output_dir", "分析输出目录绝对路径；与 job_id 二选一")
                .Integer("max_chars", "结果内容摘要的最大字符数", false, 100, 100_000)
                .Build(),
            ValidateArguments = args =>
                GetString(args, "job_id") is null && GetString(args, "output_dir") is null
                    ? "job_id 与 output_dir 至少要提供一个"
                    : null,
            Handler = (args, _) =>
            {
                if (kipiProvider() is not { } kipi)
                {
                    return Task.FromResult(NotAvailable());
                }

                var jobId = GetString(args, "job_id");
                var dir = GetString(args, "output_dir");
                if (jobId is not null)
                {
                    var job = kipi.GetJob(jobId);
                    if (job is null)
                    {
                        return Task.FromResult(Error($"任务不存在：{jobId}"));
                    }

                    dir = job.OutputDir;
                }

                if (dir is null || !Directory.Exists(dir))
                {
                    return Task.FromResult(Error($"输出目录不存在：{dir ?? "(未提供)"}"));
                }

                var maxChars = GetInt(args, "max_chars") ?? 4000;
                var files = new JsonArray();
                foreach (var file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories).OrderBy(f => f))
                {
                    var info = new FileInfo(file);
                    files.Add(new JsonObject
                    {
                        ["path"] = info.FullName,
                        ["name"] = info.Name,
                        ["bytes"] = info.Length,
                        ["modified"] = info.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss"),
                    });
                }

                string summary;
                var resultJson = Directory.GetFiles(dir, "*.json", SearchOption.TopDirectoryOnly)
                    .OrderByDescending(f => new FileInfo(f).Length)
                    .FirstOrDefault();
                if (resultJson is null)
                {
                    summary = "（该目录下没有 JSON 结果文件）";
                }
                else
                {
                    try
                    {
                        var text = File.ReadAllText(resultJson);
                        summary = text.Length <= maxChars ? text : text[..maxChars] + "…（已截断）";
                    }
                    catch (Exception ex)
                    {
                        summary = $"（读取结果文件失败：{ex.Message}）";
                    }
                }

                return Task.FromResult(Ok("结果与报告", new JsonObject
                {
                    ["output_dir"] = dir,
                    ["files"] = files,
                    ["result_summary"] = summary,
                }));
            },
        });

        registry.Add(new McpToolDefinition
        {
            Name = "kipi_report",
            Title = "生成 KiPI 报告",
            Description = "为已完成的分析生成报告文件（HTML/PDF），返回报告文件的绝对路径。"
                + "analysis 指定要出报告的分析类型（dc / ac / noise），需在同一 session 里先跑过对应的 kipi_run_* 工具。",
            CliCommand = "(KiPI 无界面驱动)",
            InputSchema = new McpTools.SchemaBuilder()
                .String("analysis", "报告对应的分析类型：dc / ac / noise（默认 dc）", false, new[] { "dc", "ac", "noise" })
                .String("path", "板文件绝对路径；留空则使用同一 session 已载入的板")
                .String("setup", "设置文件绝对路径")
                .String("session", "会话 ID；留空使用 default")
                .String("format", "报告格式：html / pdf（留空由 KiPI 决定）", false, new[] { "html", "pdf" })
                .Build(),
            Handler = async (args, ct) =>
            {
                if (kipiProvider() is not { } kipi)
                {
                    return NotAvailable();
                }

                var result = await kipi.RunHeadlessAsync("report", BuildArgs(args), null, ResolveTimeout(args), ct);
                return ToToolResult("kipi_report", result);
            },
        });
    }

    /// <summary>
    /// 分析类工具的规格。
    /// 功能描述：三个分析工具（DC / AC / 噪声）结构相同，用同一套注册逻辑生成，差别只在名称、说明与额外参数。
    /// </summary>
    /// <param name="Name">工具名。</param>
    /// <param name="Title">工具标题。</param>
    /// <param name="Description">工具说明。</param>
    /// <param name="ExtraSchema">追加专属参数的构造器。</param>
    private sealed record AnalysisToolSpec(
        string Name,
        string Title,
        string Description,
        Func<McpTools.SchemaBuilder, McpTools.SchemaBuilder> ExtraSchema);

    /// <summary>
    /// 注册一个分析类工具。
    /// 功能描述：按 <see cref="AnalysisToolSpec"/> 生成工具定义；支持同步等待与后台任务两种执行方式。
    /// </summary>
    /// <param name="registry">工具注册表。</param>
    /// <param name="kipiProvider">KiPI 服务提供者。</param>
    /// <param name="spec">工具规格。</param>
    private static void AddAnalysisTool(McpToolRegistry registry, Func<KipiService?> kipiProvider, AnalysisToolSpec spec)
    {
        var schema = new McpTools.SchemaBuilder()
            .String("path", "板文件绝对路径；留空则使用同一 session 已载入的板")
            .String("setup", "设置文件（.kipi-setup.yml）绝对路径")
            .String("session", "会话 ID；留空使用 default")
            .Boolean("async", "是否作为后台任务执行（默认 false，同步等待并直接返回结果）")
            .Integer("timeout_seconds", "超时时间（秒）；留空使用默认 600 秒", false, 1, 86_400);

        schema = spec.ExtraSchema(schema);

        registry.Add(new McpToolDefinition
        {
            Name = spec.Name,
            Title = spec.Title,
            Description = spec.Description,
            CliCommand = "(KiPI 无界面驱动)",
            InputSchema = schema.Build(),
            Handler = async (args, ct) =>
            {
                if (kipiProvider() is not { } kipi)
                {
                    return NotAvailable();
                }

                var driverArgs = BuildArgs(args);
                var timeout = ResolveTimeout(args);

                if (GetBool(args, "async") == true)
                {
                    var jobId = kipi.StartJob(DriverCommandOf(spec.Name), driverArgs, timeout);
                    var job = kipi.GetJob(jobId);
                    return Ok("已启动后台任务", new JsonObject
                    {
                        ["job_id"] = jobId,
                        ["state"] = job?.State ?? "running",
                        ["output_dir"] = job?.OutputDir,
                        ["log_file"] = job?.LogFile,
                        ["hint"] = "用 kipi_job_status 查询进度，用 kipi_result 获取结果与报告",
                    });
                }

                var result = await kipi.RunHeadlessAsync(DriverCommandOf(spec.Name), driverArgs, null, timeout, ct);
                return ToToolResult(spec.Name, result);
            },
        });
    }

    /// <summary>
    /// 工具名到驱动命令名的映射。
    /// 功能描述：kipi_run_dc → run_dc，kipi_run_ac → run_ac，kipi_run_noise → run_noise。
    /// </summary>
    /// <param name="toolName">MCP 工具名。</param>
    /// <returns>驱动命令名。</returns>
    private static string DriverCommandOf(string toolName) => toolName.Replace("kipi_", string.Empty);

    /// <summary>
    /// 构造传给驱动脚本的参数对象。
    /// 功能描述：透传 MCP 参数（去掉 async / timeout_seconds 这类仅 C# 侧使用的键），并补上默认 session。
    /// </summary>
    /// <param name="args">MCP 参数对象。</param>
    /// <returns>驱动参数对象。</returns>
    private static JsonObject BuildArgs(JsonObject args)
    {
        var payload = new JsonObject();
        foreach (var pair in args)
        {
            if (pair.Key is "async" or "timeout_seconds")
            {
                continue;
            }

            payload[pair.Key] = pair.Value?.DeepClone();
        }

        if (payload["session"] is null)
        {
            payload["session"] = DefaultSession;
        }

        return payload;
    }

    /// <summary>
    /// 解析超时时间。
    /// 功能描述：优先使用 timeout_seconds 参数，否则使用默认超时。
    /// </summary>
    /// <param name="args">MCP 参数对象。</param>
    /// <returns>超时时间。</returns>
    private static TimeSpan ResolveTimeout(JsonObject args)
    {
        var seconds = GetInt(args, "timeout_seconds");
        return seconds is > 0 ? TimeSpan.FromSeconds(seconds.Value) : KipiService.DefaultTimeout;
    }

    /// <summary>
    /// 把任务信息转成 JSON。
    /// 功能描述：供 kipi_job_status 与 kipi_result 复用。
    /// </summary>
    /// <param name="job">任务信息。</param>
    /// <returns>JSON 对象。</returns>
    private static JsonObject JobToJson(KipiJobInfo job) => new()
    {
        ["job_id"] = job.JobId,
        ["command"] = job.Command,
        ["state"] = job.State,
        ["started_at"] = job.StartedAt.ToString("yyyy-MM-dd HH:mm:ss"),
        ["finished_at"] = job.FinishedAt?.ToString("yyyy-MM-dd HH:mm:ss"),
        ["message"] = job.Message,
        ["result_file"] = job.ResultFile,
        ["log_file"] = job.LogFile,
        ["output_dir"] = job.OutputDir,
    };

    /// <summary>
    /// 把一次无界面调用结果包装成 MCP 工具结果。
    /// 功能描述：成功返回 ok/message/data 与产物路径；失败返回中文原因并标记 isError。
    /// </summary>
    /// <param name="command">命令名（用于日志与返回标识）。</param>
    /// <param name="result">调用结果。</param>
    /// <param name="extra">额外附加字段。</param>
    /// <returns>MCP 工具结果。</returns>
    private static McpToolResult ToToolResult(string command, KipiCommandResult result, JsonObject? extra = null)
    {
        var payload = new JsonObject
        {
            ["ok"] = result.Ok,
            ["command"] = command,
            ["message"] = result.Message,
            ["data"] = result.Data?.DeepClone(),
            ["result_file"] = result.ResultFile,
            ["log_file"] = result.LogFile,
            ["exit_code"] = result.ExitCode,
            ["elapsed_ms"] = Math.Round(result.ElapsedMs, 1),
        };

        if (extra is not null)
        {
            foreach (var pair in extra)
            {
                payload[pair.Key] = pair.Value?.DeepClone();
            }
        }

        return new McpToolResult
        {
            Text = payload.ToJsonString(Json),
            IsError = !result.Ok,
        };
    }

    /// <summary>JSON 输出配置（缩进 + 中文不转义）。</summary>
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// 读取字符串参数。
    /// 功能描述：仅接受非空白字符串。
    /// </summary>
    /// <param name="args">参数对象。</param>
    /// <param name="key">参数名。</param>
    /// <returns>字符串值或 null。</returns>
    private static string? GetString(JsonObject args, string key)
        => args[key] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text : null;

    /// <summary>
    /// 读取布尔参数。
    /// 功能描述：仅接受 JSON 布尔值。
    /// </summary>
    /// <param name="args">参数对象。</param>
    /// <param name="key">参数名。</param>
    /// <returns>布尔值或 null。</returns>
    private static bool? GetBool(JsonObject args, string key)
        => args[key] is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : null;

    /// <summary>
    /// 读取整数参数。
    /// 功能描述：接受整数或可解析的数字字符串。
    /// </summary>
    /// <param name="args">参数对象。</param>
    /// <param name="key">参数名。</param>
    /// <returns>整数值或 null。</returns>
    private static int? GetInt(JsonObject args, string key)
        => args[key] is JsonValue value
            ? value.TryGetValue<int>(out var number)
                ? number
                : value.TryGetValue<string>(out var text) && int.TryParse(text, out var parsed) ? parsed : null
            : null;

    /// <summary>
    /// 构造成功结果。
    /// 功能描述：返回一段说明与数据对象。
    /// </summary>
    /// <param name="message">说明。</param>
    /// <param name="data">数据对象。</param>
    /// <returns>MCP 工具结果。</returns>
    private static McpToolResult Ok(string message, JsonObject data) => new()
    {
        Text = new JsonObject
        {
            ["ok"] = true,
            ["message"] = message,
            ["data"] = data,
        }.ToJsonString(Json),
        IsError = false,
    };

    /// <summary>
    /// 构造错误结果。
    /// 功能描述：返回错误描述并标记 isError。
    /// </summary>
    /// <param name="message">错误描述。</param>
    /// <returns>MCP 工具结果。</returns>
    private static McpToolResult Error(string message) => new()
    {
        Text = message,
        IsError = true,
    };

    /// <summary>
    /// 构造「KiPI 服务不可用」结果。
    /// 功能描述：提示用户检查内置环境。
    /// </summary>
    /// <returns>MCP 工具结果。</returns>
    private static McpToolResult NotAvailable() => Error(NotAvailableMessage);
}
