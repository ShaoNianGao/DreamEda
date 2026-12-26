using System.Text.Json;
using System.Text.Json.Nodes;
using DreamEda.Console;
using DreamEda.Terminal;
using RagSystem;

namespace DreamEda.Rag;

/// <summary>
/// rag 系列终端指令。
/// 功能描述：延续 v1.0 的终端命令体系（help -c 列命令、list cli 列接口），用 `rag xxx` 形式操作 RAG 库：
/// 服务启停与调用方式切换、重排序/嵌入接口配置、文本与关键词检索、图片检索、文本入库、图文混合入库、
/// 知识库管理、数据浏览、条目删除、原始 action 调用与内部日志查看。
/// </summary>
public static class RagTerminalCommands
{
    /// <summary>
    /// 构造全部 rag 指令。
    /// 功能描述：返回可直接并入终端命令清单的指令列表。
    /// </summary>
    /// <param name="rag">RAG 服务。</param>
    /// <returns>指令列表。</returns>
    public static List<TerminalCommand> Build(RagService rag) => new()
    {
        new TerminalCommand("rag", "rag", "查看 RAG 服务状态（同 rag status）", _ => ShowStatusAsync(rag)),
        new TerminalCommand("rag help", "rag help", "列出全部 rag 指令", _ => Task.Run(() => ShowHelp(rag))),
        new TerminalCommand("rag status", "rag status", "查看 RAG 服务、调用方式、知识库与接口配置状态", _ => ShowStatusAsync(rag)),
        new TerminalCommand("rag start", "rag start", "启动 RAG 服务与 Web 页面", _ => Task.Run(() => StartService(rag))),
        new TerminalCommand("rag stop", "rag stop", "停止 RAG 服务与 Web 页面", _ => StopServiceAsync(rag)),
        new TerminalCommand("rag web", "rag web", "打印 RAG Web 页面地址", _ => Task.Run(() => ShowWeb(rag))),
        new TerminalCommand("rag mode", "rag mode [local|remote] [--url 地址]", "查看或切换 RAG 调用方式（进程内直连 / 远程 HTTP）", args => Task.Run(() => SwitchMode(rag, args))),
        new TerminalCommand("rag rerank", "rag rerank [show]", "查看重排序接口配置", _ => ShowModelConfigAsync(rag, "rerank")),
        new TerminalCommand("rag rerank show", "rag rerank show", "查看重排序接口配置", _ => ShowModelConfigAsync(rag, "rerank")),
        new TerminalCommand("rag rerank set", "rag rerank set --provider <ollama|bailian|openai|siliconflow|cohere> --url <地址> --key <密钥> --model <模型名>", "配置重排序接口（未配置时检索自动降级）", args => SetModelConfigAsync(rag, "rerank", args)),
        new TerminalCommand("rag rerank clear", "rag rerank clear", "清空重排序接口配置", _ => ClearModelConfigAsync(rag, "rerank")),
        new TerminalCommand("rag rerank test", "rag rerank test", "测试重排序接口连通性", _ => TestModelAsync(rag, "test_rerank")),
        new TerminalCommand("rag embedding", "rag embedding [show]", "查看嵌入接口配置", _ => ShowModelConfigAsync(rag, "embedding")),
        new TerminalCommand("rag embedding show", "rag embedding show", "查看嵌入接口配置", _ => ShowModelConfigAsync(rag, "embedding")),
        new TerminalCommand("rag embedding set", "rag embedding set --provider <ollama|bailian|openai|siliconflow> --url <地址> --key <密钥> --model <模型名>", "配置嵌入接口", args => SetModelConfigAsync(rag, "embedding", args)),
        new TerminalCommand("rag embedding test", "rag embedding test", "测试嵌入接口连通性", _ => TestModelAsync(rag, "test_embedding")),
        new TerminalCommand("rag search", "rag search <查询词...> [--kb 库] [--top N] [--threshold x] [--tags a,b] [--no-rerank] [--json]", "向量检索：返回相似文本及其关联图片", args => SearchAsync(rag, args)),
        new TerminalCommand("rag keyword", "rag keyword <查询词...> [--kb 库] [--top N] [--json]", "关键词检索（倒排索引，不走向量）", args => KeywordAsync(rag, args)),
        new TerminalCommand("rag image", "rag image <图片路径> [--kb 库] [--top N] [--threshold x] [--tags a,b] [--json]", "图片检索：返回相似图片及其关联文本", args => ImageSearchAsync(rag, args)),
        new TerminalCommand("rag ingest", "rag ingest <文本...> | --file <路径> [--kb 库] [--source 来源] [--tags a,b] [--chunk-size N] [--chunk-overlap N] [--json]", "文本入库（自动分块 + 嵌入）", args => IngestAsync(rag, args)),
        new TerminalCommand("rag ingest-mixed", "rag ingest-mixed (--text 文本 | --file 路径) [--image 图片]... [--caption 说明] [--kb 库] [--source 来源] [--tags a,b] [--json]", "图片 + 文本同批次入库（图片超 1920x1080 驳回）", args => IngestMixedAsync(rag, args)),
        new TerminalCommand("rag kb", "rag kb [list]", "列出知识库", _ => ListKbAsync(rag)),
        new TerminalCommand("rag kb list", "rag kb list", "列出知识库", _ => ListKbAsync(rag)),
        new TerminalCommand("rag kb create", "rag kb create <名称> [--id 库ID] [--desc 描述]", "创建知识库", args => CreateKbAsync(rag, args)),
        new TerminalCommand("rag kb delete", "rag kb delete <库ID>", "删除知识库（默认库不可删）", args => DeleteKbAsync(rag, args)),
        new TerminalCommand("rag kb use", "rag kb use <库ID>", "设置默认知识库", args => Task.Run(() => UseKb(rag, args))),
        new TerminalCommand("rag list", "rag list [--kb 库] [--page N] [--page-size N] [--no-text]", "分页浏览知识库条目（文本与图片）", args => ListEntriesAsync(rag, args)),
        new TerminalCommand("rag delete", "rag delete <条目ID> [--kb 库]", "软删除一个条目", args => DeleteEntryAsync(rag, args)),
        new TerminalCommand("rag config", "rag config", "查看 RAG 完整配置", _ => ShowConfigAsync(rag)),
        new TerminalCommand("rag raw", "rag raw <action> [JSON 参数]", "原样调用一个 RAG action（调试用）", args => RawAsync(rag, args)),
        new TerminalCommand("rag logs", "rag logs [行数]", "查看最近的 RAG 内部日志（控制台平时不输出）", args => Task.Run(() => ShowLogs(rag, args))),
    };

    #region 服务与状态

    /// <summary>
    /// 列出全部 rag 指令。
    /// 功能描述：对应 rag help。
    /// </summary>
    /// <param name="rag">RAG 服务。</param>
    private static void ShowHelp(RagService rag)
    {
        Ui.Rule("RAG 指令（rag xxx）");
        foreach (var command in Build(rag))
        {
            Ui.Write("  ", Ui.Dim);
            Ui.Write(command.Usage.PadRight(64), Ui.Accent);
            Ui.WriteLine(command.Description, Ui.Text);
        }

        Ui.WriteLine();
        Ui.WriteLine("  示例：rag status   |   rag search 电源滤波   |   rag ingest-mixed --text 原理图说明 --image D:/board.png", Ui.Dim);
    }

    /// <summary>
    /// 启动 RAG 服务。
    /// 功能描述：对应 rag start；启动后打印 Web 页面地址。
    /// </summary>
    /// <param name="rag">RAG 服务。</param>
    private static void StartService(RagService rag)
    {
        if (rag.IsRunning)
        {
            Ui.Warning($"RAG 服务已在运行：{rag.WebUrl}");
            return;
        }

        try
        {
            rag.Start();
            Ui.Ok($"RAG 服务已启动，Web 页面：{rag.WebUrl}");
        }
        catch (Exception ex)
        {
            Ui.ErrorLine($"RAG 服务启动失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 停止 RAG 服务。
    /// 功能描述：对应 rag stop。
    /// </summary>
    /// <param name="rag">RAG 服务。</param>
    /// <returns>停止完成后的任务。</returns>
    private static async Task StopServiceAsync(RagService rag)
    {
        if (!rag.IsRunning)
        {
            Ui.Warning("RAG 服务未在运行。");
            return;
        }

        await rag.StopAsync();
        Ui.Ok("RAG 服务已停止。");
    }

    /// <summary>
    /// 打印 Web 页面地址。
    /// 功能描述：对应 rag web。
    /// </summary>
    /// <param name="rag">RAG 服务。</param>
    private static void ShowWeb(RagService rag)
    {
        if (!rag.IsRunning || rag.WebUrl is null)
        {
            Ui.Warning("RAG 服务未在运行，请先执行 rag start。");
            return;
        }

        Ui.Rule("RAG Web 页面");
        Ui.KeyValue("页面地址", rag.WebUrl, Ui.Success);
        Ui.KeyValue("接口地址", rag.ApiUrl ?? "-", Ui.Accent);
    }

    /// <summary>
    /// 查看或切换调用方式。
    /// 功能描述：对应 rag mode；不带参数时只展示当前方式。
    /// </summary>
    /// <param name="rag">RAG 服务。</param>
    /// <param name="args">参数：local | remote，可带 --url。</param>
    private static void SwitchMode(RagService rag, string[] args)
    {
        var parsed = RagArgs.Parse(args);
        if (parsed.Positional.Count == 0)
        {
            Ui.Rule("RAG 调用方式");
            Ui.KeyValue("当前方式", rag.Client.Description, Ui.Success);
            Ui.KeyValue("可选方式", "rag mode local   |   rag mode remote --url http://主机:端口", Ui.Dim);
            return;
        }

        var target = parsed.Positional[0].ToLowerInvariant();
        try
        {
            switch (target)
            {
                case "local":
                    rag.SetMode(RagMode.Local);
                    Ui.Ok($"已切换为 {rag.Client.Description}");
                    break;

                case "remote":
                    rag.SetMode(RagMode.Remote, parsed.Get("url"));
                    Ui.Ok($"已切换为 {rag.Client.Description}");
                    Ui.Info("现在所有 rag 指令、MCP 工具与 Web 页面都会调用远程 RAG 库。");
                    break;

                default:
                    Ui.ErrorLine($"未知的调用方式：{target}（可选 local / remote）");
                    break;
            }
        }
        catch (Exception ex)
        {
            Ui.ErrorLine($"切换失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 展示 RAG 服务状态。
    /// 功能描述：对应 rag / rag status；汇总服务、调用方式、知识库与接口配置。
    /// </summary>
    /// <param name="rag">RAG 服务。</param>
    /// <returns>执行完成后的任务。</returns>
    private static async Task ShowStatusAsync(RagService rag)
    {
        Ui.Rule("RAG 服务状态");
        Ui.KeyValue("运行状态", rag.IsRunning ? "运行中" : "未运行", rag.IsRunning ? Ui.Success : Ui.Dim);
        Ui.KeyValue("调用方式", rag.Client.Description, Ui.Accent);
        Ui.KeyValue("Web 页面", rag.WebUrl ?? "-", rag.IsRunning ? Ui.Success : Ui.Dim);
        Ui.KeyValue("接口地址", rag.ApiUrl ?? "-", Ui.Dim);
        Ui.KeyValue("数据目录", rag.LocalInitialized ? rag.DataRoot : "-", Ui.Dim);
        Ui.KeyValue("默认知识库", rag.Options.DefaultKnowledgeBase, Ui.Text);
        Ui.KeyValue("内部日志", rag.LogFile, Ui.Dim);

        if (!rag.IsRunning)
        {
            Ui.Warning("RAG 服务未在运行：执行 rag start 启动。");
            return;
        }

        var config = await rag.Client.CallAsync("get_config");
        if (config.Ok && config.Data is JsonObject configData && configData["model"] is JsonObject model)
        {
            var embeddingConfigured = model["embedding_configured"]?.GetValue<bool>() == true;
            var rerankConfigured = model["rerank_configured"]?.GetValue<bool>() == true;
            Ui.KeyValue("嵌入接口", embeddingConfigured
                ? $"{model["embedding_provider"]} · {model["embedding_model_name"]} · {model["embedding_api_url"]}"
                : "未配置", embeddingConfigured ? Ui.Text : Ui.Error);
            Ui.KeyValue("重排序接口", rerankConfigured
                ? $"{model["rerank_provider"]} · {model["rerank_model_name"]} · {model["rerank_api_url"]}"
                : "未配置（检索时自动降级为向量相似度排序）", rerankConfigured ? Ui.Text : Ui.Warn);
        }
        else
        {
            Ui.KeyValue("接口配置", $"读取失败：{config.Message}", Ui.Warn);
        }

        var kbs = await rag.Client.CallAsync("kb_list");
        if (kbs.Ok && kbs.GetArray("knowledge_bases") is { } list)
        {
            Ui.WriteLine();
            Ui.WriteLine($"  知识库（{list.Count} 个）：", Ui.Dim);
            foreach (var item in list.OfType<JsonObject>())
            {
                var id = item["id"]?.GetValue<string>() ?? "";
                var name = item["name"]?.GetValue<string>() ?? "";
                var entries = item["entry_count"]?.ToString() ?? "0";
                var images = item["image_count"]?.ToString() ?? "0";
                var mark = id == rag.Options.DefaultKnowledgeBase ? "（默认）" : "";
                Ui.Write("    " + id.PadRight(18), Ui.Accent);
                Ui.WriteLine($"{name} · {entries} 条（图片 {images}）{mark}", Ui.Text);
            }
        }
    }

    /// <summary>
    /// 查看 RAG 完整配置。
    /// 功能描述：对应 rag config。
    /// </summary>
    /// <param name="rag">RAG 服务。</param>
    /// <returns>执行完成后的任务。</returns>
    private static async Task ShowConfigAsync(RagService rag)
    {
        var result = await rag.Client.CallAsync("get_config");
        if (!result.Ok)
        {
            Ui.ErrorLine(result.Message);
            return;
        }

        Ui.Rule("RAG 配置");
        Ui.Block(result.PrettyData(), Ui.Text);
    }

    /// <summary>
    /// 查看最近的 RAG 内部日志。
    /// 功能描述：对应 rag logs；RAG 日志平时只写文件与内存缓冲，不输出到控制台。
    /// </summary>
    /// <param name="rag">RAG 服务。</param>
    /// <param name="args">参数：可选行数。</param>
    private static void ShowLogs(RagService rag, string[] args)
    {
        var count = 40;
        if (args.Length > 0 && int.TryParse(args[0], out var parsed) && parsed > 0)
        {
            count = parsed;
        }

        if (!rag.LocalInitialized)
        {
            Ui.Warning("本地 RAG 库尚未初始化，没有日志可看。");
            return;
        }

        Ui.Rule($"RAG 内部日志（最近 {count} 行）");
        foreach (var line in RagLog.Recent(count))
        {
            Ui.WriteLine("  " + line, Ui.Text);
        }

        Ui.WriteLine();
        Ui.KeyValue("日志文件", rag.LogFile, Ui.Dim);
    }

    #endregion

    #region 接口配置

    /// <summary>
    /// 查看嵌入或重排序接口配置。
    /// 功能描述：对应 rag rerank show / rag embedding show；密钥只显示是否已配置。
    /// </summary>
    /// <param name="rag">RAG 服务。</param>
    /// <param name="kind">rerank 或 embedding。</param>
    /// <returns>执行完成后的任务。</returns>
    private static async Task ShowModelConfigAsync(RagService rag, string kind)
    {
        var result = await rag.Client.CallAsync("get_config");
        if (!result.Ok)
        {
            Ui.ErrorLine(result.Message);
            return;
        }

        if (result.Data?["model"] is not JsonObject model)
        {
            Ui.ErrorLine("配置中没有 model 节点");
            return;
        }

        var title = kind == "rerank" ? "重排序接口配置" : "嵌入接口配置";
        Ui.Rule(title);
        Ui.KeyValue("提供方", model[$"{kind}_provider"]?.GetValue<string>() is { Length: > 0 } provider ? provider : "未配置",
            model[$"{kind}_provider"]?.GetValue<string>() is { Length: > 0 } ? Ui.Text : Ui.Warn);
        Ui.KeyValue("API 地址", model[$"{kind}_api_url"]?.GetValue<string>() is { Length: > 0 } url ? url : "未配置",
            model[$"{kind}_api_url"]?.GetValue<string>() is { Length: > 0 } ? Ui.Text : Ui.Warn);
        var key = model[$"{kind}_api_key"]?.GetValue<string>() ?? "";
        Ui.KeyValue("API 密钥", key.Length > 0 ? $"已配置（{key.Length} 字符）" : "未配置", key.Length > 0 ? Ui.Success : Ui.Warn);
        Ui.KeyValue("模型名称", model[$"{kind}_model_name"]?.GetValue<string>() is { Length: > 0 } modelName ? modelName : "未配置",
            model[$"{kind}_model_name"]?.GetValue<string>() is { Length: > 0 } ? Ui.Text : Ui.Warn);

        if (kind == "rerank")
        {
            var configured = model["rerank_configured"]?.GetValue<bool>() == true;
            Ui.KeyValue("状态", configured ? "已配置，检索时生效" : "未配置，检索时自动降级并提示", configured ? Ui.Success : Ui.Warn);
            Ui.WriteLine();
            Ui.WriteLine("  配置方式：rag rerank set --provider openai --url https://<地址>/v1/rerank --key <密钥> --model <模型名>", Ui.Dim);
        }
        else
        {
            var configured = model["embedding_configured"]?.GetValue<bool>() == true;
            Ui.KeyValue("状态", configured ? "已配置" : "未配置（入库与检索都需要嵌入接口）", configured ? Ui.Success : Ui.Error);
            Ui.WriteLine();
            Ui.WriteLine("  配置方式：rag embedding set --provider openai --url https://<地址>/v1/embeddings --key <密钥> --model <模型名>", Ui.Dim);
        }
    }

    /// <summary>
    /// 配置嵌入或重排序接口。
    /// 功能描述：对应 rag rerank set / rag embedding set；只更新提供的字段。
    /// </summary>
    /// <param name="rag">RAG 服务。</param>
    /// <param name="kind">rerank 或 embedding。</param>
    /// <param name="args">参数：--provider --url --key --model。</param>
    /// <returns>执行完成后的任务。</returns>
    private static async Task SetModelConfigAsync(RagService rag, string kind, string[] args)
    {
        var parsed = RagArgs.Parse(args);
        var model = new JsonObject();

        AddIfPresent(model, $"{kind}_provider", parsed.Get("provider"));
        AddIfPresent(model, $"{kind}_api_url", parsed.Get("url"));
        AddIfPresent(model, $"{kind}_api_key", parsed.Get("key"));
        AddIfPresent(model, $"{kind}_model_name", parsed.Get("model"));

        if (model.Count == 0)
        {
            Ui.Warning("没有提供任何配置项。用法示例：rag rerank set --provider openai --url https://... --key sk-xxx --model bge-reranker");
            return;
        }

        var result = await rag.Client.CallAsync("update_config", new JsonObject { ["model"] = model });
        if (!result.Ok)
        {
            Ui.ErrorLine(result.Message);
            return;
        }

        Ui.Ok(result.Message);
        await ShowModelConfigAsync(rag, kind);
    }

    /// <summary>
    /// 清空接口配置。
    /// 功能描述：对应 rag rerank clear；清空后检索自动降级。
    /// </summary>
    /// <param name="rag">RAG 服务。</param>
    /// <param name="kind">rerank 或 embedding。</param>
    /// <returns>执行完成后的任务。</returns>
    private static async Task ClearModelConfigAsync(RagService rag, string kind)
    {
        var model = new JsonObject
        {
            [$"{kind}_provider"] = "",
            [$"{kind}_api_url"] = "",
            [$"{kind}_api_key"] = "",
            [$"{kind}_model_name"] = "",
        };

        var result = await rag.Client.CallAsync("update_config", new JsonObject { ["model"] = model });
        if (!result.Ok)
        {
            Ui.ErrorLine(result.Message);
            return;
        }

        Ui.Ok($"已清空{(kind == "rerank" ? "重排序" : "嵌入")}接口配置。");
    }

    /// <summary>
    /// 测试接口连通性。
    /// 功能描述：对应 rag rerank test / rag embedding test。
    /// </summary>
    /// <param name="rag">RAG 服务。</param>
    /// <param name="action">test_rerank 或 test_embedding。</param>
    /// <returns>执行完成后的任务。</returns>
    private static async Task TestModelAsync(RagService rag, string action)
    {
        var result = await rag.Client.CallAsync(action);
        if (result.Ok)
        {
            Ui.Ok(result.Message);
        }
        else
        {
            Ui.ErrorLine(result.Message);
        }

        if (result.Data is not null)
        {
            Ui.Block(result.PrettyData(), Ui.Text);
        }
    }

    #endregion

    #region 检索

    /// <summary>
    /// 向量检索。
    /// 功能描述：对应 rag search；返回相似文本及其关联图片，并展示重排序是否生效。
    /// </summary>
    /// <param name="rag">RAG 服务。</param>
    /// <param name="args">参数：查询词与选项。</param>
    /// <returns>执行完成后的任务。</returns>
    private static async Task SearchAsync(RagService rag, string[] args)
    {
        var parsed = RagArgs.Parse(args);
        var query = string.Join(' ', parsed.Positional);
        if (string.IsNullOrWhiteSpace(query))
        {
            Ui.Warning("用法：rag search <查询词...> [--kb 库] [--top N] [--threshold x] [--tags a,b] [--no-rerank] [--json]");
            return;
        }

        var data = new JsonObject
        {
            ["query"] = query,
            ["kb_id"] = parsed.Get("kb") ?? rag.Options.DefaultKnowledgeBase,
            ["rerank"] = !parsed.HasFlag("no-rerank"),
        };

        if (parsed.GetInt("top") is { } top)
        {
            data["top_k"] = top;
        }

        if (parsed.GetDouble("threshold") is { } threshold)
        {
            data["threshold"] = threshold;
        }

        var tags = parsed.GetTags();
        if (tags is not null)
        {
            data["tags"] = tags;
        }

        var result = await rag.Client.CallAsync("recall", data);
        if (parsed.HasFlag("json"))
        {
            PrintRaw(result);
            return;
        }

        if (!result.Ok)
        {
            Ui.ErrorLine(result.Message);
            return;
        }

        Ui.Ok(result.Message);

        if (result.Data?["rerank"] is JsonObject rerank)
        {
            var applied = rerank["applied"]?.GetValue<bool>() == true;
            var reason = rerank["reason"]?.GetValue<string>() ?? "";
            Ui.KeyValue("重排序", applied ? "已应用" : (string.IsNullOrEmpty(reason) ? "未应用" : $"未应用（{reason}）"),
                applied ? Ui.Success : Ui.Warn);
        }

        if (result.GetArray("results") is not { Count: > 0 } results)
        {
            Ui.Warning("没有命中任何结果。");
            return;
        }

        var index = 0;
        foreach (var item in results.OfType<JsonObject>())
        {
            index++;
            var score = item["score"]?.ToString() ?? item["vector_score"]?.ToString() ?? "-";
            var text = item["text"]?.GetValue<string>() ?? "";
            Ui.Write($"  #{index} ", Ui.Dim);
            Ui.Write($"[{item["id"]}] ", Ui.Accent);
            Ui.WriteLine($"score {score} · {Ui.Truncate(text, 160)}", Ui.Text);

            var meta = new List<string>();
            if (item["source"]?.GetValue<string>() is { Length: > 0 } source) meta.Add($"来源 {source}");
            if (item["group_id"]?.GetValue<string>() is { Length: > 0 } group) meta.Add($"关联组 {group}");
            if (item["tags"] is JsonArray tagArray && tagArray.Count > 0) meta.Add($"标签 {string.Join(",", tagArray.Select(t => t?.ToString()))}");
            if (meta.Count > 0)
            {
                Ui.WriteLine("      " + string.Join(" · ", meta), Ui.Dim);
            }

            if (item["images"] is JsonArray { Count: > 0 } images)
            {
                foreach (var image in images.OfType<JsonObject>())
                {
                    Ui.WriteLine($"      关联图片 {image["name"]} {image["width"]}x{image["height"]} {image["bytes"]}B · {image["url"]}", Ui.Mcp);
                }
            }
            else
            {
                Ui.WriteLine("      关联图片：无", Ui.Dim);
            }
        }
    }

    /// <summary>
    /// 关键词检索。
    /// 功能描述：对应 rag keyword；走倒排索引，不生成向量。
    /// </summary>
    /// <param name="rag">RAG 服务。</param>
    /// <param name="args">参数：查询词与选项。</param>
    /// <returns>执行完成后的任务。</returns>
    private static async Task KeywordAsync(RagService rag, string[] args)
    {
        var parsed = RagArgs.Parse(args);
        var query = string.Join(' ', parsed.Positional);
        if (string.IsNullOrWhiteSpace(query))
        {
            Ui.Warning("用法：rag keyword <查询词...> [--kb 库] [--top N] [--json]");
            return;
        }

        var data = new JsonObject
        {
            ["query"] = query,
            ["kb_id"] = parsed.Get("kb") ?? rag.Options.DefaultKnowledgeBase,
        };

        if (parsed.GetInt("top") is { } top)
        {
            data["top_k"] = top;
        }

        var result = await rag.Client.CallAsync("keyword_search", data);
        if (parsed.HasFlag("json"))
        {
            PrintRaw(result);
            return;
        }

        if (!result.Ok)
        {
            Ui.ErrorLine(result.Message);
            return;
        }

        Ui.Ok(result.Message);
        if (result.Data?["keywords"] is JsonArray keywords)
        {
            Ui.KeyValue("关键词", string.Join("、", keywords.Select(k => k?.ToString())), Ui.Accent);
        }

        if (result.GetArray("results") is not { Count: > 0 } results)
        {
            Ui.Warning("没有命中任何结果。");
            return;
        }

        var index = 0;
        foreach (var item in results.OfType<JsonObject>())
        {
            index++;
            var text = item["text"]?.GetValue<string>() ?? "";
            Ui.Write($"  #{index} ", Ui.Dim);
            Ui.Write($"[{item["id"]}] ", Ui.Accent);
            Ui.WriteLine($"score {item["score"] ?? item["fts_score"]} · {Ui.Truncate(text, 160)}", Ui.Text);
        }
    }

    /// <summary>
    /// 图片检索。
    /// 功能描述：对应 rag image；只在图片向量中检索，返回相似图片及其关联文本。
    /// </summary>
    /// <param name="rag">RAG 服务。</param>
    /// <param name="args">参数：图片路径与选项。</param>
    /// <returns>执行完成后的任务。</returns>
    private static async Task ImageSearchAsync(RagService rag, string[] args)
    {
        var parsed = RagArgs.Parse(args);
        if (parsed.Positional.Count == 0)
        {
            Ui.Warning("用法：rag image <图片路径> [--kb 库] [--top N] [--threshold x] [--tags a,b] [--json]");
            return;
        }

        var path = Path.GetFullPath(parsed.Positional[0]);
        if (!File.Exists(path))
        {
            Ui.ErrorLine($"图片文件不存在：{path}");
            return;
        }

        var data = new JsonObject
        {
            ["path"] = path,
            ["name"] = Path.GetFileName(path),
            ["kb_id"] = parsed.Get("kb") ?? rag.Options.DefaultKnowledgeBase,
        };

        if (parsed.GetInt("top") is { } top)
        {
            data["top_k"] = top;
        }

        if (parsed.GetDouble("threshold") is { } threshold)
        {
            data["threshold"] = threshold;
        }

        var tags = parsed.GetTags();
        if (tags is not null)
        {
            data["tags"] = tags;
        }

        var result = await rag.Client.CallAsync("recall_image", data);
        if (parsed.HasFlag("json"))
        {
            PrintRaw(result);
            return;
        }

        if (!result.Ok)
        {
            Ui.ErrorLine(result.Message);
            if (result.Data?["error_code"]?.GetValue<string>() is { Length: > 0 } code)
            {
                Ui.KeyValue("错误码", code, Ui.Error);
            }

            return;
        }

        Ui.Ok(result.Message);
        if (result.GetArray("results") is not { Count: > 0 } results)
        {
            Ui.Warning("没有找到相似图片。");
            return;
        }

        var index = 0;
        foreach (var item in results.OfType<JsonObject>())
        {
            index++;
            var image = item["image"] as JsonObject;
            Ui.Write($"  #{index} ", Ui.Dim);
            Ui.Write($"[{item["id"]}] ", Ui.Accent);
            Ui.WriteLine($"score {item["score"]} · {image?["name"]} {image?["width"]}x{image?["height"]} {image?["bytes"]}B", Ui.Text);
            Ui.WriteLine($"      图片地址 {image?["url"]}", Ui.Dim);

            if (item["texts"] is JsonArray { Count: > 0 } texts)
            {
                foreach (var text in texts.OfType<JsonObject>())
                {
                    Ui.WriteLine($"      关联文本 [{text["id"]}] {Ui.Truncate(text["text"]?.GetValue<string>(), 120)}", Ui.Text);
                }
            }
            else
            {
                Ui.WriteLine("      关联文本：无", Ui.Dim);
            }
        }
    }

    #endregion

    #region 入库

    /// <summary>
    /// 文本入库。
    /// 功能描述：对应 rag ingest；支持直接给文本或用 --file 读文件。
    /// </summary>
    /// <param name="rag">RAG 服务。</param>
    /// <param name="args">参数：文本或 --file 与选项。</param>
    /// <returns>执行完成后的任务。</returns>
    private static async Task IngestAsync(RagService rag, string[] args)
    {
        var parsed = RagArgs.Parse(args);
        string text;

        if (parsed.Get("file") is { Length: > 0 } file)
        {
            if (!File.Exists(file))
            {
                Ui.ErrorLine($"文件不存在：{file}");
                return;
            }

            text = await File.ReadAllTextAsync(file);
        }
        else
        {
            text = string.Join(' ', parsed.Positional);
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            Ui.Warning("用法：rag ingest <文本...> | --file <路径> [--kb 库] [--source 来源] [--tags a,b] [--json]");
            return;
        }

        var data = new JsonObject
        {
            ["text"] = text,
            ["kb_id"] = parsed.Get("kb") ?? rag.Options.DefaultKnowledgeBase,
            ["source"] = parsed.Get("source") ?? (parsed.Get("file") is { Length: > 0 } f ? Path.GetFileName(f) : "cli"),
        };

        if (parsed.Get("category") is { Length: > 0 } category)
        {
            data["category"] = category;
        }

        if (parsed.GetInt("chunk-size") is { } chunkSize)
        {
            data["chunk_size"] = chunkSize;
        }

        if (parsed.GetInt("chunk-overlap") is { } chunkOverlap)
        {
            data["chunk_overlap"] = chunkOverlap;
        }

        var tags = parsed.GetTags();
        if (tags is not null)
        {
            data["tags"] = tags;
        }

        var result = await rag.Client.CallAsync("ingest", data);
        if (parsed.HasFlag("json"))
        {
            PrintRaw(result);
            return;
        }

        if (!result.Ok)
        {
            Ui.ErrorLine(result.Message);
            return;
        }

        Ui.Ok(result.Message);
        Ui.KeyValue("知识库", result.GetString("kb_id") ?? "-");
        Ui.KeyValue("入库条数", result.GetInt("inserted")?.ToString() ?? "0", Ui.Success);
        Ui.KeyValue("重复跳过", result.GetInt("skipped")?.ToString() ?? "0", Ui.Dim);
    }

    /// <summary>
    /// 图文混合入库。
    /// 功能描述：对应 rag ingest-mixed；同一批次可同时带文本片段与多张图片，任何一张图片超限都会整批驳回。
    /// </summary>
    /// <param name="rag">RAG 服务。</param>
    /// <param name="args">参数：--text/--file 与若干 --image。</param>
    /// <returns>执行完成后的任务。</returns>
    private static async Task IngestMixedAsync(RagService rag, string[] args)
    {
        var parsed = RagArgs.Parse(args);
        var texts = new JsonArray();

        if (parsed.Get("text") is { Length: > 0 } text)
        {
            texts.Add(text);
        }

        if (parsed.Get("file") is { Length: > 0 } file)
        {
            if (!File.Exists(file))
            {
                Ui.ErrorLine($"文本文件不存在：{file}");
                return;
            }

            texts.Add(await File.ReadAllTextAsync(file));
        }

        foreach (var positional in parsed.Positional)
        {
            texts.Add(positional);
        }

        var images = new JsonArray();
        foreach (var imagePath in parsed.GetAll("image"))
        {
            var full = Path.GetFullPath(imagePath);
            if (!File.Exists(full))
            {
                Ui.ErrorLine($"图片文件不存在：{full}");
                return;
            }

            images.Add(new JsonObject
            {
                ["path"] = full,
                ["name"] = Path.GetFileName(full),
                ["caption"] = parsed.Get("caption") ?? "",
            });
        }

        if (texts.Count == 0 && images.Count == 0)
        {
            Ui.Warning("用法：rag ingest-mixed (--text 文本 | --file 路径) [--image 图片]... [--caption 说明] [--kb 库] [--json]");
            return;
        }

        var data = new JsonObject
        {
            ["kb_id"] = parsed.Get("kb") ?? rag.Options.DefaultKnowledgeBase,
            ["texts"] = texts,
            ["images"] = images,
            ["source"] = parsed.Get("source") ?? "cli",
        };

        if (parsed.Get("category") is { Length: > 0 } category)
        {
            data["category"] = category;
        }

        if (parsed.GetInt("chunk-size") is { } chunkSize)
        {
            data["chunk_size"] = chunkSize;
        }

        if (parsed.GetInt("chunk-overlap") is { } chunkOverlap)
        {
            data["chunk_overlap"] = chunkOverlap;
        }

        var tags = parsed.GetTags();
        if (tags is not null)
        {
            data["tags"] = tags;
        }

        var result = await rag.Client.CallAsync("ingest_mixed", data);
        if (parsed.HasFlag("json"))
        {
            PrintRaw(result);
            return;
        }

        if (!result.Ok)
        {
            Ui.ErrorLine(result.Message);
            if (result.Data?["error_code"]?.GetValue<string>() is { Length: > 0 } code)
            {
                Ui.KeyValue("错误码", code, Ui.Error);
            }

            return;
        }

        Ui.Ok(result.Message);
        Ui.KeyValue("知识库", result.GetString("kb_id") ?? "-");
        Ui.KeyValue("关联组", result.GetString("group_id") ?? "-", Ui.Accent);
        Ui.KeyValue("文本条目", result.GetInt("text_inserted")?.ToString() ?? "0", Ui.Success);
        Ui.KeyValue("图片条目", result.GetInt("image_inserted")?.ToString() ?? "0", Ui.Success);
        Ui.KeyValue("重复跳过", result.GetInt("text_skipped")?.ToString() ?? "0", Ui.Dim);
    }

    #endregion

    #region 知识库与数据

    /// <summary>
    /// 列出知识库。
    /// 功能描述：对应 rag kb / rag kb list。
    /// </summary>
    /// <param name="rag">RAG 服务。</param>
    /// <returns>执行完成后的任务。</returns>
    private static async Task ListKbAsync(RagService rag)
    {
        var result = await rag.Client.CallAsync("kb_list");
        if (!result.Ok)
        {
            Ui.ErrorLine(result.Message);
            return;
        }

        Ui.Rule($"知识库（{result.Message}）");
        if (result.GetArray("knowledge_bases") is not { } list)
        {
            return;
        }

        foreach (var item in list.OfType<JsonObject>())
        {
            var id = item["id"]?.GetValue<string>() ?? "";
            var name = item["name"]?.GetValue<string>() ?? "";
            var mark = id == rag.Options.DefaultKnowledgeBase ? "（默认）" : "";
            Ui.Write("  " + id.PadRight(18), Ui.Accent);
            Ui.WriteLine($"{name} · 条目 {item["entry_count"]}（文本 {item["text_count"]} / 图片 {item["image_count"]}）· 分片 {item["shard_count"]}{mark}", Ui.Text);
            if (item["description"]?.GetValue<string>() is { Length: > 0 } description)
            {
                Ui.WriteLine("      " + description, Ui.Dim);
            }
        }
    }

    /// <summary>
    /// 创建知识库。
    /// 功能描述：对应 rag kb create。
    /// </summary>
    /// <param name="rag">RAG 服务。</param>
    /// <param name="args">参数：名称，可带 --id 与 --desc。</param>
    /// <returns>执行完成后的任务。</returns>
    private static async Task CreateKbAsync(RagService rag, string[] args)
    {
        var parsed = RagArgs.Parse(args);
        if (parsed.Positional.Count == 0)
        {
            Ui.Warning("用法：rag kb create <名称> [--id 库ID] [--desc 描述]");
            return;
        }

        var data = new JsonObject
        {
            ["name"] = string.Join(' ', parsed.Positional),
            ["description"] = parsed.Get("desc") ?? "",
        };

        if (parsed.Get("id") is { Length: > 0 } id)
        {
            data["kb_id"] = id;
        }

        var result = await rag.Client.CallAsync("kb_create", data);
        if (!result.Ok)
        {
            Ui.ErrorLine(result.Message);
            return;
        }

        Ui.Ok(result.Message);
        if (result.Data?["knowledge_base"] is JsonObject kb)
        {
            Ui.KeyValue("库 ID", kb["id"]?.GetValue<string>() ?? "-", Ui.Accent);
            Ui.KeyValue("名称", kb["name"]?.GetValue<string>() ?? "-");
        }
    }

    /// <summary>
    /// 删除知识库。
    /// 功能描述：对应 rag kb delete；默认库不可删除。
    /// </summary>
    /// <param name="rag">RAG 服务。</param>
    /// <param name="args">参数：库 ID。</param>
    /// <returns>执行完成后的任务。</returns>
    private static async Task DeleteKbAsync(RagService rag, string[] args)
    {
        var parsed = RagArgs.Parse(args);
        if (parsed.Positional.Count == 0)
        {
            Ui.Warning("用法：rag kb delete <库ID>");
            return;
        }

        var kbId = parsed.Positional[0];
        if (kbId == rag.Options.DefaultKnowledgeBase)
        {
            Ui.Warning($"当前默认知识库是 {kbId}，请先用 rag kb use 切换默认库再删除。");
            return;
        }

        var result = await rag.Client.CallAsync("kb_delete", new JsonObject { ["kb_id"] = kbId });
        if (!result.Ok)
        {
            Ui.ErrorLine(result.Message);
            return;
        }

        Ui.Ok(result.Message);
    }

    /// <summary>
    /// 设置默认知识库。
    /// 功能描述：对应 rag kb use；写入 dreameda.rag.json。
    /// </summary>
    /// <param name="rag">RAG 服务。</param>
    /// <param name="args">参数：库 ID。</param>
    private static void UseKb(RagService rag, string[] args)
    {
        var parsed = RagArgs.Parse(args);
        if (parsed.Positional.Count == 0)
        {
            Ui.Warning("用法：rag kb use <库ID>");
            return;
        }

        rag.Options.DefaultKnowledgeBase = parsed.Positional[0];
        rag.Options.Save(AppContext.BaseDirectory);
        Ui.Ok($"默认知识库已设为：{rag.Options.DefaultKnowledgeBase}");
    }

    /// <summary>
    /// 分页浏览知识库条目。
    /// 功能描述：对应 rag list；展示文本与图片条目。
    /// </summary>
    /// <param name="rag">RAG 服务。</param>
    /// <param name="args">参数：--kb --page --page-size --no-text。</param>
    /// <returns>执行完成后的任务。</returns>
    private static async Task ListEntriesAsync(RagService rag, string[] args)
    {
        var parsed = RagArgs.Parse(args);
        var data = new JsonObject
        {
            ["kb_id"] = parsed.Get("kb") ?? rag.Options.DefaultKnowledgeBase,
            ["page"] = parsed.GetInt("page") ?? 1,
            ["page_size"] = parsed.GetInt("page-size") ?? 10,
            ["include_text"] = !parsed.HasFlag("no-text"),
        };

        var result = await rag.Client.CallAsync("list_kb_contents", data);
        if (!result.Ok)
        {
            Ui.ErrorLine(result.Message);
            return;
        }

        Ui.Rule($"数据浏览 · {result.Message}");
        if (result.GetArray("entries") is not { } entries)
        {
            return;
        }

        foreach (var item in entries.OfType<JsonObject>())
        {
            var kind = item["kind"]?.GetValue<string>() ?? "text";
            Ui.Write("  [" + (item["entry_id"]?.GetValue<string>() ?? "") + "] ", Ui.Accent);
            if (kind == "image")
            {
                Ui.WriteLine($"图片 {item["image_name"]} {item["image_width"]}x{item["image_height"]} {item["image_bytes"]}B · {item["image_url"]}", Ui.Mcp);
            }
            else
            {
                Ui.WriteLine(Ui.Truncate(item["text"]?.GetValue<string>(), 140), Ui.Text);
            }

            Ui.WriteLine($"      {item["timestamp"]} · 来源 {item["source"]} · 关联组 {item["group_id"]}", Ui.Dim);
        }
    }

    /// <summary>
    /// 软删除一个条目。
    /// 功能描述：对应 rag delete；分片由 RAG 库自动定位。
    /// </summary>
    /// <param name="rag">RAG 服务。</param>
    /// <param name="args">参数：条目 ID，可带 --kb。</param>
    /// <returns>执行完成后的任务。</returns>
    private static async Task DeleteEntryAsync(RagService rag, string[] args)
    {
        var parsed = RagArgs.Parse(args);
        if (parsed.Positional.Count == 0)
        {
            Ui.Warning("用法：rag delete <条目ID> [--kb 库]");
            return;
        }

        var result = await rag.Client.CallAsync("db_delete", new JsonObject
        {
            ["entry_id"] = parsed.Positional[0],
            ["kb_id"] = parsed.Get("kb") ?? rag.Options.DefaultKnowledgeBase,
        });

        if (!result.Ok)
        {
            Ui.ErrorLine(result.Message);
            return;
        }

        Ui.Ok(result.Message);
    }

    /// <summary>
    /// 原样调用一个 action。
    /// 功能描述：对应 rag raw；用于本终端尚未封装的接口。
    /// </summary>
    /// <param name="rag">RAG 服务。</param>
    /// <param name="args">参数：action 名称与可选的 JSON 参数对象。</param>
    /// <returns>执行完成后的任务。</returns>
    private static async Task RawAsync(RagService rag, string[] args)
    {
        if (args.Length == 0)
        {
            Ui.Warning("用法：rag raw <action> [JSON 参数]，例如 rag raw db_status {\"kb_id\":\"all\"}");
            return;
        }

        JsonObject? data = null;
        if (args.Length > 1)
        {
            var json = string.Join(' ', args.Skip(1));
            try
            {
                data = JsonNode.Parse(json) as JsonObject;
            }
            catch (JsonException ex)
            {
                Ui.ErrorLine($"参数不是合法 JSON：{ex.Message}");
                return;
            }
        }

        var result = await rag.Client.CallAsync(args[0], data);
        PrintRaw(result);
    }

    #endregion

    #region 辅助

    /// <summary>
    /// 打印原始响应 JSON。
    /// 功能描述：用于 --json 与 rag raw。
    /// </summary>
    /// <param name="result">调用结果。</param>
    private static void PrintRaw(RagCallResult result)
    {
        if (string.IsNullOrEmpty(result.Raw))
        {
            Ui.ErrorLine(result.Message);
            return;
        }

        Ui.Block(Ui.TryPrettyJson(result.Raw, out var pretty) ? pretty : result.Raw, result.Ok ? Ui.Text : Ui.Error);
    }

    /// <summary>
    /// 仅在值非空时写入字段。
    /// 功能描述：配置更新时只提交用户明确给出的字段。
    /// </summary>
    /// <param name="target">目标对象。</param>
    /// <param name="name">字段名。</param>
    /// <param name="value">字段值；为空则跳过。</param>
    private static void AddIfPresent(JsonObject target, string name, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            target[name] = value;
        }
    }

    /// <summary>
    /// rag 指令参数解析结果。
    /// 功能描述：把词列表拆成位置参数、命名选项与开关；支持 --name value 与 --name=value 两种写法。
    /// </summary>
    private sealed class RagArgs
    {
        /// <summary>已知的开关（不带取值）。</summary>
        private static readonly HashSet<string> FlagNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "json", "no-rerank", "no-text", "force",
        };

        /// <summary>位置参数。</summary>
        public List<string> Positional { get; } = new();

        /// <summary>命名选项（可重复）。</summary>
        private Dictionary<string, List<string>> Options { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>开关集合。</summary>
        private HashSet<string> Flags { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// 解析参数。
        /// 功能描述：遇到 --name 时按开关表判断是开关还是带值选项。
        /// </summary>
        /// <param name="tokens">词列表。</param>
        /// <returns>解析结果。</returns>
        public static RagArgs Parse(string[] tokens)
        {
            var result = new RagArgs();
            for (var i = 0; i < tokens.Length; i++)
            {
                var token = tokens[i];
                if (!token.StartsWith("--", StringComparison.Ordinal) || token.Length <= 2)
                {
                    result.Positional.Add(token);
                    continue;
                }

                var name = token[2..];
                var equals = name.IndexOf('=');
                if (equals >= 0)
                {
                    var key = name[..equals];
                    var value = name[(equals + 1)..];
                    result.Add(key, value);
                    continue;
                }

                if (FlagNames.Contains(name))
                {
                    result.Flags.Add(name);
                    continue;
                }

                if (i + 1 < tokens.Length)
                {
                    result.Add(name, tokens[++i]);
                }
                else
                {
                    result.Flags.Add(name);
                }
            }

            return result;
        }

        /// <summary>
        /// 追加一个选项值。
        /// 功能描述：同名选项可重复出现。
        /// </summary>
        /// <param name="name">选项名。</param>
        /// <param name="value">选项值。</param>
        private void Add(string name, string value)
        {
            if (!Options.TryGetValue(name, out var list))
            {
                list = new List<string>();
                Options[name] = list;
            }

            list.Add(value);
        }

        /// <summary>
        /// 读取选项的最后一个值。
        /// 功能描述：选项不存在时返回 null。
        /// </summary>
        /// <param name="name">选项名。</param>
        /// <returns>选项值或 null。</returns>
        public string? Get(string name)
            => Options.TryGetValue(name, out var list) && list.Count > 0 ? list[^1] : null;

        /// <summary>
        /// 读取选项的全部值。
        /// 功能描述：用于可重复的 --image。
        /// </summary>
        /// <param name="name">选项名。</param>
        /// <returns>选项值列表；不存在时返回空列表。</returns>
        public List<string> GetAll(string name)
            => Options.TryGetValue(name, out var list) ? list : new List<string>();

        /// <summary>
        /// 读取整数选项。
        /// 功能描述：不是整数时返回 null。
        /// </summary>
        /// <param name="name">选项名。</param>
        /// <returns>整数值或 null。</returns>
        public int? GetInt(string name)
            => int.TryParse(Get(name), out var value) ? value : null;

        /// <summary>
        /// 读取浮点选项。
        /// 功能描述：不是数字时返回 null。
        /// </summary>
        /// <param name="name">选项名。</param>
        /// <returns>浮点值或 null。</returns>
        public double? GetDouble(string name)
            => double.TryParse(Get(name), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : null;

        /// <summary>
        /// 判断开关是否出现。
        /// 功能描述：用于 --json、--no-rerank 等。
        /// </summary>
        /// <param name="name">开关名。</param>
        /// <returns>出现返回 true。</returns>
        public bool HasFlag(string name) => Flags.Contains(name);

        /// <summary>
        /// 读取标签列表。
        /// 功能描述：--tags a,b,c 形式；未提供时返回 null。
        /// </summary>
        /// <returns>标签 JSON 数组或 null。</returns>
        public JsonArray? GetTags()
        {
            var raw = Get("tags");
            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }

            var array = new JsonArray();
            foreach (var tag in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                array.Add(tag);
            }

            return array;
        }
    }

    #endregion
}
