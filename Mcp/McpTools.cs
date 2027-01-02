using System.Text.Json.Nodes;

namespace DreamEda.Mcp;

/// <summary>
/// MCP 工具集定义。
/// 功能描述：把嘉立创 CLI 的每条命令封装成一个 MCP 工具，参数一一对应；
/// 这里是纯数据 + 参数映射，不含任何网络或进程逻辑。
/// </summary>
public static class McpTools
{
    /// <summary>使用 --code 直接传源码的安全长度上限（Windows 命令行约 32KB，留足余量）。</summary>
    private const int MaxInlineCodeLength = 7000;

    /// <summary>invoke 默认超时时间（毫秒），与 CLI 默认值一致。</summary>
    private const int DefaultInvokeTimeoutMs = 60_000;

    /// <summary>
    /// 创建默认工具注册表。
    /// 功能描述：登记 v1.0 暴露的全部 CLI 封装工具；传入 RAG 客户端提供者时追加 v1.1 的 RAG 工具；
    /// 传入 KiPI 服务提供者时追加 v1.2 的 KiPI 仿真工具。
    /// </summary>
    /// <param name="ragProvider">RAG 客户端提供者；为 null 表示不登记 RAG 工具。</param>
    /// <param name="kipiProvider">KiPI 服务提供者；为 null 表示不登记 KiPI 工具。</param>
    /// <returns>工具注册表。</returns>
    public static McpToolRegistry CreateDefault(
        Func<Rag.IRagClient?>? ragProvider = null,
        Func<Kipi.KipiService?>? kipiProvider = null)
    {
        var registry = new McpToolRegistry();

        registry.Add(new McpToolDefinition
        {
            Name = "eda_doctor",
            Title = "探测编辑器桥接",
            Description = "对应 CLI 命令 `doctor`。探测本地桥接端点身份与编辑器连接状态；不需要编辑器窗口即可执行，返回 ok/endpoint/connected/bridgeVersion/versionMatch。",
            CliCommand = "doctor",
            InputSchema = new SchemaBuilder().Build(),
            BuildArgs = _ => new[] { "doctor" },
            ResolveTimeoutMs = _ => 30_000,
        });

        registry.Add(new McpToolDefinition
        {
            Name = "eda_cli_help",
            Title = "查看 CLI 帮助",
            Description = "对应 CLI 全局开关 `--help`。查看某个命令的用法与参数说明，例如 command=[\"session\",\"list\"]；不传 command 时返回总帮助。本机 help 是最权威的接口说明。",
            CliCommand = "--help",
            InputSchema = new SchemaBuilder()
                .StringArray("command", "命令路径，例如 [\"session\",\"list\"]、[\"doc\",\"api\"]；留空表示总帮助")
                .Build(),
            BuildArgs = args =>
            {
                var list = new List<string>();
                var command = GetStringArray(args, "command");
                if (command is { Length: > 0 })
                {
                    list.AddRange(command);
                }

                list.Add("--help");
                return list;
            },
            ResolveTimeoutMs = _ => 30_000,
        });

        registry.Add(new McpToolDefinition
        {
            Name = "eda_cli_search",
            Title = "模糊搜索 CLI 命令",
            Description = "对应 CLI 全局开关 `--search <query>`。不确定命令名时用它模糊搜索，返回匹配的命令及说明（纯文本）。",
            CliCommand = "--search",
            RequiredArguments = new[] { "query" },
            InputSchema = new SchemaBuilder()
                .String("query", "搜索关键词，例如 session、validate、invoke", true)
                .Build(),
            BuildArgs = args => new List<string> { "--search", GetString(args, "query") ?? string.Empty },
            ResolveTimeoutMs = _ => 30_000,
        });

        registry.Add(new McpToolDefinition
        {
            Name = "eda_activate",
            Title = "激活编辑器窗口",
            Description = "对应 CLI 命令 `activate`。把编辑器服务窗口唤到前台并聚焦；newWindow=true 时打开一个新窗口。",
            CliCommand = "activate",
            InputSchema = new SchemaBuilder()
                .Boolean("newWindow", "是否打开新窗口而不是聚焦已有窗口（默认 false）")
                .Build(),
            BuildArgs = args =>
            {
                var list = new List<string> { "activate" };
                AddBool(list, "--new-window", GetBool(args, "newWindow"));
                return list;
            },
        });

        registry.Add(new McpToolDefinition
        {
            Name = "eda_open",
            Title = "打开工程/会话",
            Description = "对应 CLI 命令 `open`。打开一个工程并返回会话 ID（sessionId），后续命令都要复用这个 ID；不传 path 时打开一个空白编辑器。"
                + "本机默认 headless（隐藏渲染），headless=false 才显示窗口。.eprj3 文件夹工程与编辑器双向同步，不要直接改磁盘文件。",
            CliCommand = "open",
            InputSchema = new SchemaBuilder()
                .String("path", "工程文件路径（.eprj/.eprj2/.eprj3/.elib）；留空打开空白编辑器")
                .Boolean("headless", "是否隐藏窗口渲染；默认 true，传 false 显示可见窗口")
                .String("mode", "本会话运行模式", false, new[] { "online", "half_offline", "offline" })
                .Build(),
            BuildArgs = args =>
            {
                var list = new List<string> { "open" };
                AddOption(list, "--path", GetString(args, "path"));
                AddBool(list, "--headless", GetBool(args, "headless"));
                AddOption(list, "--mode", GetString(args, "mode"));
                return list;
            },
            ResolveTimeoutMs = _ => 300_000,
        });

        registry.Add(new McpToolDefinition
        {
            Name = "eda_stop",
            Title = "停止编辑器服务",
            Description = "对应 CLI 命令 `stop`。优雅停止编辑器服务进程，会关闭所有编辑器窗口，未保存修改可能丢失——调用前必须向用户确认。",
            CliCommand = "stop",
            InputSchema = new SchemaBuilder().Build(),
            BuildArgs = _ => new[] { "stop" },
            ResolveTimeoutMs = _ => 60_000,
        });

        registry.Add(new McpToolDefinition
        {
            Name = "eda_session_list",
            Title = "列出会话",
            Description = "对应 CLI 命令 `session list`。列出所有会话（CLI 打开的与用户在界面打开的），含 sessionId、origin、status、工程路径与窗口标题。优先复用已有会话，不要反复 open。",
            CliCommand = "session list",
            InputSchema = new SchemaBuilder().Build(),
            BuildArgs = _ => new[] { "session", "list" },
        });

        registry.Add(new McpToolDefinition
        {
            Name = "eda_session_close",
            Title = "关闭会话",
            Description = "对应 CLI 命令 `session close`。结束指定会话；destroy=true 时连窗口一起关闭（脚本自己 open 的窗口用完应传 true，避免窗口堆积）。用户自己打开的窗口默认会被销毁，调用前需确认。",
            CliCommand = "session close",
            RequiredArguments = new[] { "session" },
            InputSchema = new SchemaBuilder()
                .String("session", "会话 ID（字符串或正整数）", true)
                .Boolean("destroy", "是否连同窗口一起关闭（默认 false）")
                .Build(),
            BuildArgs = args =>
            {
                var list = new List<string> { "session", "close" };
                AddOption(list, "--session", GetString(args, "session"));
                AddBool(list, "--destroy", GetBool(args, "destroy"));
                return list;
            },
        });

        registry.Add(new McpToolDefinition
        {
            Name = "eda_session_abort",
            Title = "强制终止会话",
            Description = "对应 CLI 命令 `session abort`。最后手段：强制结束会话并关闭窗口，窗口内未保存的修改会丢失。优先使用 eda_session_close。",
            CliCommand = "session abort",
            RequiredArguments = new[] { "session" },
            InputSchema = new SchemaBuilder()
                .String("session", "会话 ID（字符串或正整数）", true)
                .Build(),
            BuildArgs = args =>
            {
                var list = new List<string> { "session", "abort" };
                AddOption(list, "--session", GetString(args, "session"));
                return list;
            },
        });

        registry.Add(new McpToolDefinition
        {
            Name = "eda_mode_query",
            Title = "查询运行模式",
            Description = "对应 CLI 命令 `mode query`。不传 session 时返回全局生效模式（ONLINE/OFFLINE/HALF_OFFLINE）；传 session 时返回该会话的模式与状态。",
            CliCommand = "mode query",
            InputSchema = new SchemaBuilder()
                .String("session", "会话 ID；留空查询全局模式")
                .Build(),
            BuildArgs = args =>
            {
                var list = new List<string> { "mode", "query" };
                AddOption(list, "--session", GetString(args, "session"));
                return list;
            },
        });

        registry.Add(new McpToolDefinition
        {
            Name = "eda_mode_switch",
            Title = "切换会话运行模式",
            Description = "对应 CLI 命令 `mode switch`。切换某个由 CLI 打开的会话的运行模式（online/half_offline/offline），该会话窗口会就地重载；进行中的调用会以 SESSION_RELOADING 失败。用户自己打开的窗口不可切换。",
            CliCommand = "mode switch",
            RequiredArguments = new[] { "session", "target" },
            InputSchema = new SchemaBuilder()
                .String("session", "会话 ID", true)
                .String("target", "目标模式", true, new[] { "online", "half_offline", "offline" })
                .Build(),
            BuildArgs = args =>
            {
                var list = new List<string> { "mode", "switch" };
                AddOption(list, "--session", GetString(args, "session"));
                AddOption(list, "--target", GetString(args, "target"));
                return list;
            },
            ResolveTimeoutMs = _ => 300_000,
        });

        registry.Add(new McpToolDefinition
        {
            Name = "eda_invoke",
            Title = "在编辑器内执行 JavaScript",
            Description = "对应 CLI 命令 `invoke`。在指定会话的编辑器命令空间执行一段 JavaScript（async 函数体，用 return 返回结果，可直接 await），"
                + "通过 eda 对象访问全部扩展 API。顶层 ok:true 只代表代码跑完了，业务结果要看 value，必要时在源码里自行校验并 throw。"
                + "源码超过约 7KB 时会自动改用标准输入传递，避免 Windows 命令行长度限制；也可用 codeFile 传脚本文件路径。"
                + "路径请用正斜杠；引脚坐标必须用 sch_SourcePin.getGeometry() 读回，不要自己计算。",
            CliCommand = "invoke",
            RequiredArguments = new[] { "session" },
            InputSchema = new SchemaBuilder()
                .String("session", "会话 ID", true)
                .String("code", "JavaScript 源码（async 函数体），与 codeFile 二选一")
                .String("codeFile", "脚本文件路径（传给 CLI 的 --code-file），与 code 二选一")
                .String("fn", "函数名（默认 run）")
                .Object("args", "调用参数 JSON 对象，源码中通过 __CLI__.args 读取")
                .String("extUuid", "扩展 ID（默认 eda）")
                .Integer("timeout", "调用超时毫秒数（1-86400000，默认 60000）", false, 1, 86_400_000)
                .Build(),
            ValidateArguments = args =>
            {
                var code = GetString(args, "code");
                var codeFile = GetString(args, "codeFile");
                if (string.IsNullOrEmpty(code) && string.IsNullOrEmpty(codeFile))
                {
                    return "必须提供 code 或 codeFile 之一";
                }

                if (!string.IsNullOrEmpty(code) && !string.IsNullOrEmpty(codeFile))
                {
                    return "code 与 codeFile 互斥，只能提供一个";
                }

                return null;
            },
            BuildArgs = args =>
            {
                var list = new List<string> { "invoke" };
                AddOption(list, "--session", GetString(args, "session"));

                var code = GetString(args, "code");
                var codeFile = GetString(args, "codeFile");
                if (!string.IsNullOrEmpty(codeFile))
                {
                    list.Add("--code-file");
                    list.Add(codeFile!);
                }
                else if (!string.IsNullOrEmpty(code))
                {
                    if (code!.Length <= MaxInlineCodeLength)
                    {
                        list.Add("--code");
                        list.Add(code);
                    }
                    else
                    {
                        // 超长源码改走标准输入，规避 Windows 命令行长度限制
                        list.Add("--code-file");
                        list.Add("-");
                    }
                }

                AddOption(list, "--fn", GetString(args, "fn"));
                AddOption(list, "--ext-uuid", GetString(args, "extUuid"));

                if (args["args"] is JsonObject callArgs && callArgs.Count > 0)
                {
                    list.Add("--args");
                    list.Add(callArgs.ToJsonString());
                }

                var timeout = GetInt(args, "timeout");
                if (timeout is not null)
                {
                    list.Add("--timeout");
                    list.Add(timeout.Value.ToString());
                }

                return list;
            },
            BuildStdin = args =>
            {
                var code = GetString(args, "code");
                return !string.IsNullOrEmpty(code) && code!.Length > MaxInlineCodeLength ? code : null;
            },
            ResolveTimeoutMs = args => (GetInt(args, "timeout") ?? DefaultInvokeTimeoutMs) + 30_000,
        });

        registry.Add(new McpToolDefinition
        {
            Name = "eda_functions",
            Title = "列出扩展",
            Description = "对应 CLI 命令 `functions`。列出该会话已知的扩展（编辑器命令空间扩展索引）。",
            CliCommand = "functions",
            RequiredArguments = new[] { "session" },
            InputSchema = new SchemaBuilder()
                .String("session", "会话 ID", true)
                .Build(),
            BuildArgs = args =>
            {
                var list = new List<string> { "functions" };
                AddOption(list, "--session", GetString(args, "session"));
                return list;
            },
        });

        registry.Add(new McpToolDefinition
        {
            Name = "eda_extension_install",
            Title = "安装扩展",
            Description = "对应 CLI 命令 `extension install`。向会话安装扩展：市场安装用 uuid + version，本地包用 path，两种形式必须二选一。",
            CliCommand = "extension install",
            RequiredArguments = new[] { "session" },
            InputSchema = new SchemaBuilder()
                .String("session", "会话 ID", true)
                .String("uuid", "扩展市场中的扩展 ID（需配合 version）")
                .String("version", "要安装的市场版本（需配合 uuid）")
                .String("path", "本地扩展包路径（与 uuid/version 互斥）")
                .Build(),
            ValidateArguments = args =>
            {
                var uuid = GetString(args, "uuid");
                var version = GetString(args, "version");
                var path = GetString(args, "path");
                var hasMarket = !string.IsNullOrEmpty(uuid) && !string.IsNullOrEmpty(version);
                var hasPath = !string.IsNullOrEmpty(path);

                if (hasMarket && hasPath)
                {
                    return "uuid+version 与 path 互斥，只能选择一种安装形式";
                }

                if (!hasMarket && !hasPath)
                {
                    return "必须提供 uuid+version（市场安装）或 path（本地包）之一";
                }

                if (!string.IsNullOrEmpty(uuid) ^ !string.IsNullOrEmpty(version))
                {
                    return "uuid 与 version 必须同时提供";
                }

                return null;
            },
            BuildArgs = args =>
            {
                var list = new List<string> { "extension", "install" };
                AddOption(list, "--session", GetString(args, "session"));
                AddOption(list, "--uuid", GetString(args, "uuid"));
                AddOption(list, "--version", GetString(args, "version"));
                AddOption(list, "--path", GetString(args, "path"));
                return list;
            },
            ResolveTimeoutMs = _ => 300_000,
        });

        registry.Add(new McpToolDefinition
        {
            Name = "eda_extension_uninstall",
            Title = "卸载扩展",
            Description = "对应 CLI 命令 `extension uninstall`。从会话中卸载指定 uuid 的扩展。",
            CliCommand = "extension uninstall",
            RequiredArguments = new[] { "session", "uuid" },
            InputSchema = new SchemaBuilder()
                .String("session", "会话 ID", true)
                .String("uuid", "扩展 ID", true)
                .Build(),
            BuildArgs = args =>
            {
                var list = new List<string> { "extension", "uninstall" };
                AddOption(list, "--session", GetString(args, "session"));
                AddOption(list, "--uuid", GetString(args, "uuid"));
                return list;
            },
        });

        registry.Add(new McpToolDefinition
        {
            Name = "eda_extension_set_status",
            Title = "修改扩展设置",
            Description = "对应 CLI 命令 `extension set-status`。修改某个扩展的一项设置：statusName 必须是 isEnable / isAllowExternalInteractions / isAutoUpdate / isOnlineSync / isShowAtHeaderMenu（大小写敏感），status 为 true 或 false。",
            CliCommand = "extension set-status",
            RequiredArguments = new[] { "session", "uuid", "statusName", "status" },
            InputSchema = new SchemaBuilder()
                .String("session", "会话 ID", true)
                .String("uuid", "扩展 ID", true)
                .String("statusName", "设置名（大小写敏感）", true, new[]
                {
                    "isEnable",
                    "isAllowExternalInteractions",
                    "isAutoUpdate",
                    "isOnlineSync",
                    "isShowAtHeaderMenu",
                })
                .Boolean("status", "设置的新值：true 或 false", true)
                .Build(),
            BuildArgs = args =>
            {
                var list = new List<string> { "extension", "set-status" };
                AddOption(list, "--session", GetString(args, "session"));
                AddOption(list, "--uuid", GetString(args, "uuid"));
                AddOption(list, "--status-name", GetString(args, "statusName"));
                AddBool(list, "--status", GetBool(args, "status"));
                return list;
            },
        });

        registry.Add(new McpToolDefinition
        {
            Name = "eda_doc_api",
            Title = "查询编辑器 API 文档",
            Description = "对应 CLI 命令 `doc api`。渐进查询 eda 命名空间的扩展 API：不带参数列出所有类；className 列出该类方法；"
                + "className+methodName 给出单个方法的完整签名与示例；search 按关键词搜索类与方法（与 className/methodName 互斥）。写 API 代码前必须先查文档，不要凭记忆猜签名。",
            CliCommand = "doc api",
            InputSchema = new SchemaBuilder()
                .String("className", "类名，例如 DMT_Project、PCB_ManufactureData")
                .String("methodName", "方法名，需配合 className")
                .String("search", "关键词搜索（与 className/methodName 互斥）")
                .Build(),
            ValidateArguments = args =>
            {
                var search = GetString(args, "search");
                var className = GetString(args, "className");
                var methodName = GetString(args, "methodName");
                if (!string.IsNullOrEmpty(search) && (!string.IsNullOrEmpty(className) || !string.IsNullOrEmpty(methodName)))
                {
                    return "search 与 className/methodName 互斥，不能同时使用";
                }

                if (!string.IsNullOrEmpty(methodName) && string.IsNullOrEmpty(className))
                {
                    return "methodName 需要配合 className 使用";
                }

                return null;
            },
            BuildArgs = args =>
            {
                var list = new List<string> { "doc", "api" };
                AddOption(list, "--class-name", GetString(args, "className"));
                AddOption(list, "--method-name", GetString(args, "methodName"));
                AddOption(list, "--search", GetString(args, "search"));
                return list;
            },
        });

        registry.Add(new McpToolDefinition
        {
            Name = "eda_doc_external",
            Title = "查询扩展注入 API",
            Description = "对应 CLI 命令 `doc external`。查询 external 命名空间（扩展注入的 API），需要会话；className 定位分组，methodName 定位单个接口。",
            CliCommand = "doc external",
            RequiredArguments = new[] { "session" },
            InputSchema = new SchemaBuilder()
                .String("session", "会话 ID", true)
                .String("className", "分组名")
                .String("methodName", "接口名，需配合 className")
                .Build(),
            BuildArgs = args =>
            {
                var list = new List<string> { "doc", "external" };
                AddOption(list, "--session", GetString(args, "session"));
                AddOption(list, "--class-name", GetString(args, "className"));
                AddOption(list, "--method-name", GetString(args, "methodName"));
                return list;
            },
        });

        registry.Add(new McpToolDefinition
        {
            Name = "eda_doc_format",
            Title = "查询设计文件格式",
            Description = "对应 CLI 命令 `doc format`。查询 eprj3 设计文件格式参考：不带参数列出所有类型；className 查看单个类型的字段定义；search 按关键词搜索类型（与 className 互斥）。手写 .esch2/.epcb2 记录前必须逐字段阅读。",
            CliCommand = "doc format",
            InputSchema = new SchemaBuilder()
                .String("className", "类型名，例如 TMSchComponent、TWire")
                .String("search", "关键词搜索（与 className 互斥）")
                .Build(),
            ValidateArguments = args =>
            {
                var search = GetString(args, "search");
                var className = GetString(args, "className");
                return !string.IsNullOrEmpty(search) && !string.IsNullOrEmpty(className)
                    ? "search 与 className 互斥，不能同时使用"
                    : null;
            },
            BuildArgs = args =>
            {
                var list = new List<string> { "doc", "format" };
                AddOption(list, "--class-name", GetString(args, "className"));
                AddOption(list, "--search", GetString(args, "search"));
                return list;
            },
        });

        registry.Add(new McpToolDefinition
        {
            Name = "eda_format_validate",
            Title = "校验 eprj3 源文件",
            Description = "对应 CLI 命令 `format validate`。校验一份完整的 eprj3 记录流文件（.esch2/.epcb2/.epan2/.ecfg 等）：结构、JSON、文档头、必填字段、跨记录引用与分组。"
                + "注意：顶层 ok:true 只表示校验器跑完了，是否有问题要看 value.ok 与 value.summary/problems。手写或生成记录后、打开或保存前必须先校验。",
            CliCommand = "format validate",
            RequiredArguments = new[] { "file" },
            InputSchema = new SchemaBuilder()
                .String("file", "待校验文件的完整路径", true)
                .Boolean("lenient", "把缺失的必填字段降级为警告（用于旧版编辑器文件）")
                .Boolean("noSchema", "跳过逐记录 JSON Schema 字段检查")
                .Integer("maxProblems", "最多返回多少条问题（汇总计数仍完整）", false, 1, 100_000)
                .Build(),
            BuildArgs = args =>
            {
                var list = new List<string> { "format", "validate" };
                AddOption(list, "--file", GetString(args, "file"));
                AddBool(list, "--lenient", GetBool(args, "lenient"));
                AddFlagWhenTrue(list, "--no-schema", GetBool(args, "noSchema"));
                var maxProblems = GetInt(args, "maxProblems");
                if (maxProblems is not null)
                {
                    list.Add("--max-problems");
                    list.Add(maxProblems.Value.ToString());
                }

                return list;
            },
            ResolveTimeoutMs = _ => 180_000,
        });

        registry.Add(new McpToolDefinition
        {
            Name = "eda_cli_raw",
            Title = "原样调用 CLI",
            Description = "兜底工具：把参数数组原样传给嘉立创 CLI（例如 args=[\"session\",\"list\"] 或 [\"--search\",\"invoke\"]），用于本服务尚未封装的新命令。"
                + "参数必须与本机 `lceda-pro --help` 一致；不要用它绕过危险操作确认。",
            CliCommand = "(原样透传)",
            RequiredArguments = new[] { "args" },
            InputSchema = new SchemaBuilder()
                .StringArray("args", "CLI 参数数组，不含可执行文件名", true)
                .Integer("timeoutMs", "本次调用超时毫秒数（默认 120000）", false, 1_000, 3_600_000)
                .Build(),
            BuildArgs = args => GetStringArray(args, "args") ?? Array.Empty<string>(),
            ResolveTimeoutMs = args => GetInt(args, "timeoutMs") ?? 120_000,
        });

        // v1.1：RAG 入库与检索工具（进程内直连或远程 RAG 库，不经过嘉立创 CLI）
        if (ragProvider is not null)
        {
            RagMcpTools.AddRagTools(registry, ragProvider);
        }

        // v1.2：KiPI 仿真工具（内置 Python 环境 + 无界面驱动，不经过嘉立创 CLI）
        if (kipiProvider is not null)
        {
            KipiMcpTools.AddKipiTools(registry, kipiProvider);
        }

        return registry;
    }

    /// <summary>
    /// 读取字符串参数。
    /// 功能描述：仅接受非空白的 JSON 字符串，其他类型或空值返回 null。
    /// </summary>
    /// <param name="args">参数对象。</param>
    /// <param name="key">参数名。</param>
    /// <returns>字符串值或 null。</returns>
    private static string? GetString(JsonObject args, string key)
    {
        if (args[key] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text))
        {
            return text;
        }

        return null;
    }

    /// <summary>
    /// 读取布尔参数。
    /// 功能描述：仅接受 JSON 布尔值，其他类型返回 null（表示“未指定”）。
    /// </summary>
    /// <param name="args">参数对象。</param>
    /// <param name="key">参数名。</param>
    /// <returns>布尔值或 null。</returns>
    private static bool? GetBool(JsonObject args, string key)
    {
        if (args[key] is JsonValue value && value.TryGetValue<bool>(out var flag))
        {
            return flag;
        }

        return null;
    }

    /// <summary>
    /// 读取整数参数。
    /// 功能描述：接受 JSON 数字或数字字符串，其他情况返回 null。
    /// </summary>
    /// <param name="args">参数对象。</param>
    /// <param name="key">参数名。</param>
    /// <returns>整数值或 null。</returns>
    private static int? GetInt(JsonObject args, string key)
    {
        if (args[key] is not JsonValue value)
        {
            return null;
        }

        if (value.TryGetValue<int>(out var number))
        {
            return number;
        }

        if (value.TryGetValue<string>(out var text) && int.TryParse(text, out var parsed))
        {
            return parsed;
        }

        return null;
    }

    /// <summary>
    /// 读取字符串数组参数。
    /// 功能描述：接受 JSON 字符串数组；元素必须是字符串，否则整体返回 null。
    /// </summary>
    /// <param name="args">参数对象。</param>
    /// <param name="key">参数名。</param>
    /// <returns>字符串数组或 null。</returns>
    private static string[]? GetStringArray(JsonObject args, string key)
    {
        if (args[key] is not JsonArray array)
        {
            return null;
        }

        var result = new List<string>(array.Count);
        foreach (var item in array)
        {
            if (item is JsonValue value && value.TryGetValue<string>(out var text))
            {
                result.Add(text);
            }
            else
            {
                return null;
            }
        }

        return result.ToArray();
    }

    /// <summary>
    /// 追加“开关 + 取值”形式的可选参数。
    /// 功能描述：值为空时跳过，不向 CLI 传递该参数。
    /// </summary>
    /// <param name="args">目标参数列表。</param>
    /// <param name="flag">开关名，例如 --session。</param>
    /// <param name="value">取值；为空则跳过。</param>
    private static void AddOption(List<string> args, string flag, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        args.Add(flag);
        args.Add(value);
    }

    /// <summary>
    /// 追加布尔开关参数。
    /// 功能描述：true 传“--flag true”，false 传“--no-flag”，null 表示不传（使用 CLI 默认值）。
    /// </summary>
    /// <param name="args">目标参数列表。</param>
    /// <param name="flag">开关名，例如 --headless。</param>
    /// <param name="value">布尔值或 null。</param>
    private static void AddBool(List<string> args, string flag, bool? value)
    {
        if (value is null)
        {
            return;
        }

        if (value.Value)
        {
            args.Add(flag);
            args.Add("true");
            return;
        }

        args.Add("--no-" + flag.TrimStart('-'));
    }

    /// <summary>
    /// 仅在值为 true 时追加开关参数。
    /// 功能描述：用于 --no-schema 这类本身以 no- 开头的开关，false 时直接省略。
    /// </summary>
    /// <param name="args">目标参数列表。</param>
    /// <param name="flag">开关名。</param>
    /// <param name="value">布尔值或 null。</param>
    private static void AddFlagWhenTrue(List<string> args, string flag, bool? value)
    {
        if (value == true)
        {
            args.Add(flag);
            args.Add("true");
        }
    }

    /// <summary>
    /// JSON Schema 构造器。
    /// 功能描述：用链式调用快速拼出工具的 inputSchema（type=object，additionalProperties=false）。
    /// </summary>
    internal sealed class SchemaBuilder
    {
        /// <summary>属性集合。</summary>
        private readonly JsonObject _properties = new();

        /// <summary>必填属性名集合。</summary>
        private readonly JsonArray _required = new();

        /// <summary>
        /// 追加字符串属性。
        /// 功能描述：可指定是否必填以及可选枚举值。
        /// </summary>
        /// <param name="name">属性名。</param>
        /// <param name="description">属性说明。</param>
        /// <param name="required">是否必填。</param>
        /// <param name="enumValues">可选枚举值列表。</param>
        /// <returns>构造器自身，便于链式调用。</returns>
        public SchemaBuilder String(string name, string description, bool required = false, IReadOnlyList<string>? enumValues = null)
        {
            var property = new JsonObject
            {
                ["type"] = "string",
                ["description"] = description,
            };

            if (enumValues is { Count: > 0 })
            {
                var values = new JsonArray();
                foreach (var item in enumValues)
                {
                    values.Add(item);
                }

                property["enum"] = values;
            }

            Add(name, property, required);
            return this;
        }

        /// <summary>
        /// 追加布尔属性。
        /// 功能描述：可指定是否必填。
        /// </summary>
        /// <param name="name">属性名。</param>
        /// <param name="description">属性说明。</param>
        /// <param name="required">是否必填。</param>
        /// <returns>构造器自身。</returns>
        public SchemaBuilder Boolean(string name, string description, bool required = false)
        {
            Add(name, new JsonObject
            {
                ["type"] = "boolean",
                ["description"] = description,
            }, required);

            return this;
        }

        /// <summary>
        /// 追加整数属性。
        /// 功能描述：可指定是否必填与取值范围。
        /// </summary>
        /// <param name="name">属性名。</param>
        /// <param name="description">属性说明。</param>
        /// <param name="required">是否必填。</param>
        /// <param name="minimum">最小值。</param>
        /// <param name="maximum">最大值。</param>
        /// <returns>构造器自身。</returns>
        public SchemaBuilder Integer(string name, string description, bool required = false, int? minimum = null, int? maximum = null)
        {
            var property = new JsonObject
            {
                ["type"] = "integer",
                ["description"] = description,
            };

            if (minimum is not null)
            {
                property["minimum"] = minimum.Value;
            }

            if (maximum is not null)
            {
                property["maximum"] = maximum.Value;
            }

            Add(name, property, required);
            return this;
        }

        /// <summary>
        /// 追加字符串数组属性。
        /// 功能描述：用于命令路径、参数数组等。
        /// </summary>
        /// <param name="name">属性名。</param>
        /// <param name="description">属性说明。</param>
        /// <param name="required">是否必填。</param>
        /// <returns>构造器自身。</returns>
        public SchemaBuilder StringArray(string name, string description, bool required = false)
        {
            Add(name, new JsonObject
            {
                ["type"] = "array",
                ["description"] = description,
                ["items"] = new JsonObject { ["type"] = "string" },
            }, required);

            return this;
        }

        /// <summary>
        /// 追加数字（浮点）属性。
        /// 功能描述：用于相似度阈值等小数参数；可指定是否必填与取值范围。
        /// </summary>
        /// <param name="name">属性名。</param>
        /// <param name="description">属性说明。</param>
        /// <param name="required">是否必填。</param>
        /// <param name="minimum">最小值。</param>
        /// <param name="maximum">最大值。</param>
        /// <returns>构造器自身。</returns>
        public SchemaBuilder Number(string name, string description, bool required = false, double? minimum = null, double? maximum = null)
        {
            var property = new JsonObject
            {
                ["type"] = "number",
                ["description"] = description,
            };

            if (minimum is not null)
            {
                property["minimum"] = minimum.Value;
            }

            if (maximum is not null)
            {
                property["maximum"] = maximum.Value;
            }

            Add(name, property, required);
            return this;
        }

        /// <summary>
        /// 追加对象数组属性。
        /// 功能描述：用于图文混合入库的图片列表（每项是 { path | data_base64, name?, caption? }）。
        /// </summary>
        /// <param name="name">属性名。</param>
        /// <param name="description">属性说明。</param>
        /// <param name="required">是否必填。</param>
        /// <returns>构造器自身。</returns>
        public SchemaBuilder ObjectArray(string name, string description, bool required = false)
        {
            Add(name, new JsonObject
            {
                ["type"] = "array",
                ["description"] = description,
                ["items"] = new JsonObject
                {
                    ["type"] = "object",
                    ["additionalProperties"] = true,
                },
            }, required);

            return this;
        }

        /// <summary>
        /// 追加对象属性。
        /// 功能描述：用于需要整体传递 JSON 对象的参数（例如 invoke 的 args）。
        /// </summary>
        /// <param name="name">属性名。</param>
        /// <param name="description">属性说明。</param>
        /// <param name="required">是否必填。</param>
        /// <returns>构造器自身。</returns>
        public SchemaBuilder Object(string name, string description, bool required = false)
        {
            Add(name, new JsonObject
            {
                ["type"] = "object",
                ["description"] = description,
                ["additionalProperties"] = true,
            }, required);

            return this;
        }

        /// <summary>
        /// 登记一个属性。
        /// 功能描述：写入属性集合，必要时同时登记为必填。
        /// </summary>
        /// <param name="name">属性名。</param>
        /// <param name="property">属性 Schema。</param>
        /// <param name="required">是否必填。</param>
        private void Add(string name, JsonObject property, bool required)
        {
            _properties[name] = property;
            if (required)
            {
                _required.Add(name);
            }
        }

        /// <summary>
        /// 生成最终的 inputSchema。
        /// 功能描述：输出 { type, properties, required?, additionalProperties }。
        /// </summary>
        /// <returns>Schema 对象。</returns>
        public JsonObject Build()
        {
            var schema = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = _properties.DeepClone(),
                ["additionalProperties"] = false,
            };

            if (_required.Count > 0)
            {
                schema["required"] = _required.DeepClone();
            }

            return schema;
        }
    }
}
