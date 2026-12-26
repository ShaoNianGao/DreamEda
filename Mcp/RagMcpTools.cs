using System.Text.Json;
using System.Text.Json.Nodes;
using DreamEda.Rag;

namespace DreamEda.Mcp;

/// <summary>
/// RAG 相关的 MCP 工具。
/// 功能描述：在 v1.0 已有的 MCP 服务上追加工具，让模型可以直接入库与查询 RAG 库：
/// rag_status（状态）、rag_kb_create（创建知识库）、rag_ingest（文本入库）、rag_ingest_mixed（图片 + 文本同批次入库）、
/// rag_search（文本检索，返回相似文本与关联图片）、rag_image_search（图片检索，返回相似图片与关联文本）、
/// rag_keyword_search（关键词检索）。
/// 这些工具不经过嘉立创 CLI，而是在进程内直接调用 RAG 库（或通过配置调用远程 RAG 库）。
/// </summary>
public static class RagMcpTools
{
    /// <summary>未启动 RAG 服务时的提示。</summary>
    private const string NotRunningMessage =
        "RAG 服务未启动：请在 Dream EDA 终端执行 rag start，或去掉 --no-rag 启动参数后重试。";

    /// <summary>
    /// 把 RAG 工具登记到注册表。
    /// 功能描述：在 McpTools.CreateDefault 末尾调用；每个工具都带一个直接执行的处理器。
    /// </summary>
    /// <param name="registry">工具注册表。</param>
    /// <param name="ragProvider">RAG 客户端提供者；返回 null 表示服务未启动。</param>
    public static void AddRagTools(McpToolRegistry registry, Func<IRagClient?> ragProvider)
    {
        registry.Add(new McpToolDefinition
        {
            Name = "rag_status",
            Title = "查看 RAG 状态",
            Description = "查看 RAG 库状态：知识库列表（含文本/图片条目数）、嵌入与重排序接口是否已配置。写 RAG 相关代码或入库前先调用它确认环境。",
            CliCommand = "(RAG 内部调用)",
            InputSchema = new McpTools.SchemaBuilder().Build(),
            Handler = async (args, ct) =>
            {
                if (ragProvider() is not { } rag)
                {
                    return NotRunning();
                }

                var kbs = await rag.CallAsync("kb_list", null, ct);
                var config = await rag.CallAsync("get_config", null, ct);
                if (!kbs.Ok)
                {
                    return Error(kbs.Message);
                }

                var payload = new JsonObject
                {
                    ["mode"] = rag.Mode,
                    ["description"] = rag.Description,
                    ["knowledge_bases"] = kbs.Data?["knowledge_bases"]?.DeepClone(),
                    ["model"] = config.Data?["model"]?.DeepClone(),
                    ["image"] = config.Data?["image"]?.DeepClone(),
                };

                return Ok("RAG 状态", payload);
            },
        });

        registry.Add(new McpToolDefinition
        {
            Name = "rag_kb_create",
            Title = "创建 RAG 知识库",
            Description = "创建一个新的 RAG 知识库。入库到新库之前必须先创建；不传 kb_id 时由名称生成 ID。默认知识库（数据文档库）无需创建。",
            CliCommand = "(RAG 内部调用)",
            RequiredArguments = new[] { "name" },
            InputSchema = new McpTools.SchemaBuilder()
                .String("name", "知识库名称", true)
                .String("kb_id", "知识库 ID；留空时由名称生成")
                .String("description", "知识库描述")
                .Build(),
            Handler = async (args, ct) =>
            {
                if (ragProvider() is not { } rag)
                {
                    return NotRunning();
                }

                var data = new JsonObject
                {
                    ["name"] = GetString(args, "name") ?? "",
                    ["description"] = GetString(args, "description") ?? "",
                };

                if (GetString(args, "kb_id") is { } kbId)
                {
                    data["kb_id"] = kbId;
                }

                var result = await rag.CallAsync("kb_create", data, ct);
                return ToToolResult(result);
            },
        });

        registry.Add(new McpToolDefinition
        {
            Name = "rag_ingest",
            Title = "RAG 文本入库",
            Description = "把一段文本写入 RAG 知识库（自动分块 + 向量化）。用于沉淀原理说明、案例经验、器件选型笔记等。"
                + "kb_id 不传时写入默认知识库；返回实际入库条数与重复跳过条数。",
            CliCommand = "(RAG 内部调用)",
            RequiredArguments = new[] { "text" },
            InputSchema = new McpTools.SchemaBuilder()
                .String("text", "待入库的文本", true)
                .String("kb_id", "目标知识库 ID；留空使用默认知识库")
                .String("source", "来源标识，例如文件名词")
                .String("category", "分类")
                .StringArray("tags", "标签数组")
                .Integer("chunk_size", "分块大小（字符数）；留空使用配置值", false, 1, 100_000)
                .Integer("chunk_overlap", "分块重叠（字符数）；留空使用配置值", false, 0, 100_000)
                .Build(),
            Handler = async (args, ct) =>
            {
                if (ragProvider() is not { } rag)
                {
                    return NotRunning();
                }

                var data = new JsonObject
                {
                    ["text"] = GetString(args, "text") ?? "",
                    ["kb_id"] = GetString(args, "kb_id") ?? "default",
                    ["source"] = GetString(args, "source") ?? "mcp",
                };

                CopyIfPresent(args, data, "category");
                CopyIfPresent(args, data, "chunk_size");
                CopyIfPresent(args, data, "chunk_overlap");
                CopyArrayIfPresent(args, data, "tags");

                var result = await rag.CallAsync("ingest", data, ct);
                return ToToolResult(result);
            },
        });

        registry.Add(new McpToolDefinition
        {
            Name = "rag_ingest_mixed",
            Title = "RAG 图文混合入库",
            Description = "把文本片段与图片作为同一批次写入 RAG 库：文本与图片共享一个关联组，之后文本检索会返回关联图片，图片检索会返回关联文本。"
                + "图片入库前会做尺寸校验与压缩，宽或高超过 1920x1080 的图片会被整批驳回（返回 IMAGE_TOO_LARGE）。"
                + "images 的每个元素用 path（本地文件路径）或 data_base64（二进制）二选一提供图片。",
            CliCommand = "(RAG 内部调用)",
            InputSchema = new McpTools.SchemaBuilder()
                .StringArray("texts", "文本片段数组；可与 images 同时提供")
                .ObjectArray("images", "图片数组，每项 { path | data_base64, name?, caption? }")
                .String("kb_id", "目标知识库 ID；留空使用默认知识库")
                .String("source", "来源标识")
                .String("category", "分类")
                .StringArray("tags", "标签数组")
                .Integer("chunk_size", "分块大小（字符数）；留空使用配置值", false, 1, 100_000)
                .Integer("chunk_overlap", "分块重叠（字符数）；留空使用配置值", false, 0, 100_000)
                .Build(),
            ValidateArguments = args =>
            {
                var texts = args["texts"] as JsonArray;
                var images = args["images"] as JsonArray;
                if ((texts is null || texts.Count == 0) && (images is null || images.Count == 0))
                {
                    return "texts 与 images 至少要提供一个非空数组";
                }

                if (images is not null)
                {
                    foreach (var item in images)
                    {
                        if (item is not JsonObject image)
                        {
                            return "images 的每个元素必须是对象 { path | data_base64, name?, caption? }";
                        }

                        var hasPath = GetString(image, "path") is not null;
                        var hasData = GetString(image, "data_base64") is not null;
                        if (hasPath == hasData)
                        {
                            return "images 的每个元素必须且只能提供 path 或 data_base64 之一";
                        }
                    }
                }

                return null;
            },
            Handler = async (args, ct) =>
            {
                if (ragProvider() is not { } rag)
                {
                    return NotRunning();
                }

                var data = new JsonObject
                {
                    ["kb_id"] = GetString(args, "kb_id") ?? "default",
                    ["source"] = GetString(args, "source") ?? "mcp",
                    ["texts"] = (args["texts"] as JsonArray)?.DeepClone() ?? new JsonArray(),
                    ["images"] = (args["images"] as JsonArray)?.DeepClone() ?? new JsonArray(),
                };

                CopyIfPresent(args, data, "category");
                CopyIfPresent(args, data, "chunk_size");
                CopyIfPresent(args, data, "chunk_overlap");
                CopyArrayIfPresent(args, data, "tags");

                var result = await rag.CallAsync("ingest_mixed", data, ct);
                return ToToolResult(result);
            },
        });

        registry.Add(new McpToolDefinition
        {
            Name = "rag_search",
            Title = "RAG 文本检索",
            Description = "在 RAG 库中检索与查询文本最相似的文本片段，并返回同批次入库的关联图片（没有关联图片时 images 为空数组）。"
                + "默认启用重排序；重排序接口未配置时自动降级为向量相似度排序，并在返回的 rerank.reason 中说明。"
                + "图片的 url 是相对路径，需要拼接 Dream EDA 的 RAG Web 页面地址才能访问。",
            CliCommand = "(RAG 内部调用)",
            RequiredArguments = new[] { "query" },
            InputSchema = new McpTools.SchemaBuilder()
                .String("query", "查询文本", true)
                .String("kb_id", "知识库 ID；留空使用默认知识库")
                .Integer("top_k", "返回条数；留空使用配置值", false, 1, 100)
                .Number("threshold", "最低相似度阈值（0-1）；留空使用配置值", false, 0, 1)
                .Boolean("rerank", "是否启用重排序（默认 true）")
                .StringArray("tags", "标签筛选数组")
                .Build(),
            Handler = async (args, ct) =>
            {
                if (ragProvider() is not { } rag)
                {
                    return NotRunning();
                }

                var data = new JsonObject
                {
                    ["query"] = GetString(args, "query") ?? "",
                    ["kb_id"] = GetString(args, "kb_id") ?? "default",
                    ["rerank"] = GetBool(args, "rerank") ?? true,
                };

                CopyIfPresent(args, data, "top_k");
                CopyIfPresent(args, data, "threshold");
                CopyArrayIfPresent(args, data, "tags");

                var result = await rag.CallAsync("recall", data, ct);
                return ToToolResult(result);
            },
        });

        registry.Add(new McpToolDefinition
        {
            Name = "rag_image_search",
            Title = "RAG 图片检索",
            Description = "用一张图片在 RAG 库中检索相似图片（只在图片向量中检索），并返回同批次入库的关联文本（没有关联文本时 texts 为空数组）。"
                + "path 与 data_base64 二选一；查询图片同样受 1920x1080 尺寸限制。",
            CliCommand = "(RAG 内部调用)",
            InputSchema = new McpTools.SchemaBuilder()
                .String("path", "查询图片的本地文件路径；与 data_base64 二选一")
                .String("data_base64", "查询图片的 base64 二进制；与 path 二选一")
                .String("name", "查询图片名称")
                .String("kb_id", "知识库 ID；留空使用默认知识库")
                .Integer("top_k", "返回条数；留空使用配置值", false, 1, 100)
                .Number("threshold", "最低相似度阈值（0-1）；默认 0", false, 0, 1)
                .Integer("max_related_texts", "每张图片最多返回的关联文本条数；0 表示不限制", false, 0, 1000)
                .Boolean("include_image_data", "是否在结果中附带图片 base64（默认 false，图片较大时慎用）")
                .StringArray("tags", "标签筛选数组")
                .Build(),
            ValidateArguments = args =>
            {
                var hasPath = GetString(args, "path") is not null;
                var hasData = GetString(args, "data_base64") is not null;
                if (hasPath == hasData)
                {
                    return "必须且只能提供 path 或 data_base64 之一";
                }

                return null;
            },
            Handler = async (args, ct) =>
            {
                if (ragProvider() is not { } rag)
                {
                    return NotRunning();
                }

                var data = new JsonObject
                {
                    ["kb_id"] = GetString(args, "kb_id") ?? "default",
                    ["name"] = GetString(args, "name") ?? "",
                };

                CopyIfPresent(args, data, "path");
                CopyIfPresent(args, data, "data_base64");
                CopyIfPresent(args, data, "top_k");
                CopyIfPresent(args, data, "threshold");
                CopyIfPresent(args, data, "max_related_texts");
                CopyIfPresent(args, data, "include_image_data");
                CopyArrayIfPresent(args, data, "tags");

                var result = await rag.CallAsync("recall_image", data, ct);
                return ToToolResult(result);
            },
        });

        registry.Add(new McpToolDefinition
        {
            Name = "rag_keyword_search",
            Title = "RAG 关键词检索",
            Description = "按关键词在 RAG 库中做倒排索引检索（不生成向量，速度快，适合精确词匹配）。返回命中文本与命中的关键词。",
            CliCommand = "(RAG 内部调用)",
            RequiredArguments = new[] { "query" },
            InputSchema = new McpTools.SchemaBuilder()
                .String("query", "查询文本", true)
                .String("kb_id", "知识库 ID；留空使用默认知识库")
                .Integer("top_k", "返回条数；留空使用配置值", false, 1, 100)
                .Build(),
            Handler = async (args, ct) =>
            {
                if (ragProvider() is not { } rag)
                {
                    return NotRunning();
                }

                var data = new JsonObject
                {
                    ["query"] = GetString(args, "query") ?? "",
                    ["kb_id"] = GetString(args, "kb_id") ?? "default",
                };

                CopyIfPresent(args, data, "top_k");

                var result = await rag.CallAsync("keyword_search", data, ct);
                return ToToolResult(result);
            },
        });
    }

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
    /// 复制一个标量参数。
    /// 功能描述：参数存在时原样复制到请求对象。
    /// </summary>
    /// <param name="source">来源参数对象。</param>
    /// <param name="target">目标请求对象。</param>
    /// <param name="key">参数名。</param>
    private static void CopyIfPresent(JsonObject source, JsonObject target, string key)
    {
        if (source[key] is { } node)
        {
            target[key] = node.DeepClone();
        }
    }

    /// <summary>
    /// 复制一个数组参数。
    /// 功能描述：参数存在且是数组时复制到请求对象。
    /// </summary>
    /// <param name="source">来源参数对象。</param>
    /// <param name="target">目标请求对象。</param>
    /// <param name="key">参数名。</param>
    private static void CopyArrayIfPresent(JsonObject source, JsonObject target, string key)
    {
        if (source[key] is JsonArray array)
        {
            target[key] = array.DeepClone();
        }
    }

    /// <summary>
    /// 把 RAG 调用结果包装成 MCP 工具结果。
    /// 功能描述：成功时返回 message 与 data；失败时返回错误描述与错误码，并标记 isError。
    /// </summary>
    /// <param name="result">RAG 调用结果。</param>
    /// <returns>MCP 工具结果。</returns>
    private static McpToolResult ToToolResult(RagCallResult result)
    {
        var payload = new JsonObject
        {
            ["ok"] = result.Ok,
            ["message"] = result.Message,
            ["data"] = result.Data?.DeepClone(),
        };

        return new McpToolResult
        {
            Text = payload.ToJsonString(new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            }),
            IsError = !result.Ok,
        };
    }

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
        }.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }),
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
    /// 构造“RAG 服务未启动”结果。
    /// 功能描述：提示用户先启动 RAG 服务。
    /// </summary>
    /// <returns>MCP 工具结果。</returns>
    private static McpToolResult NotRunning() => Error(NotRunningMessage);
}
