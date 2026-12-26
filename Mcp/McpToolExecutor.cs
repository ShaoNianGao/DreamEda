using System.Text.Json;
using System.Text.Json.Nodes;
using DreamEda.Cli;

namespace DreamEda.Mcp;

/// <summary>
/// MCP 工具执行器。
/// 功能描述：校验 MCP 客户端传入的参数，把参数映射成 CLI 命令并执行，再把 CLI 输出包装成 MCP 工具结果。
/// </summary>
public sealed class McpToolExecutor
{
    /// <summary>嘉立创 CLI 客户端。</summary>
    private readonly LcedaCliClient _client;

    /// <summary>
    /// 构造工具执行器。
    /// 功能描述：保存 CLI 客户端引用。
    /// </summary>
    /// <param name="client">嘉立创 CLI 客户端。</param>
    public McpToolExecutor(LcedaCliClient client)
    {
        _client = client;
    }

    /// <summary>
    /// 执行一个 MCP 工具。
    /// 功能描述：参数校验 → （带处理器的工具直接执行；否则映射为 CLI 参数并调用 CLI）→ 包装结果；
    /// 任何校验失败都返回 isError 结果而不是抛异常。
    /// </summary>
    /// <param name="tool">工具定义。</param>
    /// <param name="arguments">客户端传入的参数对象；可为 null。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>工具执行结果。</returns>
    public async Task<McpToolResult> ExecuteAsync(McpToolDefinition tool, JsonObject? arguments, CancellationToken ct)
    {
        var args = arguments ?? new JsonObject();

        var validationError = Validate(tool, args);
        if (validationError is not null)
        {
            return new McpToolResult
            {
                Text = $"参数错误：{validationError}",
                IsError = true,
            };
        }

        // v1.1：带处理器的工具（RAG 入库/检索等）不经过嘉立创 CLI，直接执行
        if (tool.Handler is not null)
        {
            try
            {
                return await tool.Handler(args, ct);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return new McpToolResult
                {
                    Text = $"工具执行失败：{ex.Message}",
                    IsError = true,
                };
            }
        }

        if (tool.BuildArgs is null)
        {
            return new McpToolResult
            {
                Text = "工具未实现：既没有 CLI 映射也没有处理器",
                IsError = true,
            };
        }

        IReadOnlyList<string> cliArgs;
        try
        {
            cliArgs = tool.BuildArgs(args);
        }
        catch (Exception ex)
        {
            return new McpToolResult
            {
                Text = $"参数映射失败：{ex.Message}",
                IsError = true,
            };
        }

        var stdin = tool.BuildStdin?.Invoke(args);
        var timeoutMs = tool.ResolveTimeoutMs?.Invoke(args) ?? LcedaCliClient.DefaultTimeoutMs;

        CliInvocationResult result;
        try
        {
            result = await _client.RunAsync(cliArgs, stdin, timeoutMs, ct);
        }
        catch (Exception ex)
        {
            return new McpToolResult
            {
                Text = $"调用 CLI 失败：{ex.Message}",
                IsError = true,
            };
        }

        var text = result.ToToolText();
        if (!result.Success && !string.IsNullOrWhiteSpace(result.StdErr) && !text.Contains(result.StdErr.Trim()))
        {
            text += Environment.NewLine + "[stderr] " + result.StdErr.Trim();
        }

        return new McpToolResult
        {
            Text = text,
            IsError = !result.Success,
        };
    }

    /// <summary>
    /// 校验工具参数。
    /// 功能描述：依次检查必填参数、Schema 类型与工具自定义校验规则，返回第一条错误描述。
    /// </summary>
    /// <param name="tool">工具定义。</param>
    /// <param name="args">参数对象。</param>
    /// <returns>错误描述；全部通过返回 null。</returns>
    private static string? Validate(McpToolDefinition tool, JsonObject args)
    {
        foreach (var name in tool.RequiredArguments)
        {
            if (args[name] is null)
            {
                return $"缺少必填参数 {name}";
            }
        }

        if (tool.InputSchema["properties"] is JsonObject properties)
        {
            foreach (var property in properties)
            {
                if (args[property.Key] is not JsonNode value || value is null)
                {
                    continue;
                }

                var expected = property.Value?["type"]?.GetValue<string>();
                if (expected is not null && !MatchesType(expected, value))
                {
                    return $"参数 {property.Key} 类型应为 {expected}";
                }
            }
        }

        return tool.ValidateArguments?.Invoke(args);
    }

    /// <summary>
    /// 判断参数值是否符合 Schema 声明的类型。
    /// 功能描述：字符串/布尔/整数/数字/数组/对象六类基础校验；整数与数字允许数字字符串以便兼容部分客户端。
    /// </summary>
    /// <param name="expected">Schema 中的类型名。</param>
    /// <param name="value">参数值节点。</param>
    /// <returns>类型匹配返回 true。</returns>
    private static bool MatchesType(string expected, JsonNode value)
    {
        switch (expected)
        {
            case "string":
                return value is JsonValue sv && sv.TryGetValue<string>(out _);
            case "boolean":
                return value is JsonValue bv && bv.TryGetValue<bool>(out _);
            case "integer":
                return value is JsonValue iv && (iv.TryGetValue<int>(out _)
                    || (iv.TryGetValue<string>(out var text) && int.TryParse(text, out _)));
            case "number":
                return value is JsonValue nv && (nv.TryGetValue<double>(out _)
                    || (nv.TryGetValue<string>(out var numberText) && double.TryParse(numberText, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out _)));
            case "array":
                return value is JsonArray;
            case "object":
                return value is JsonObject;
            default:
                return true;
        }
    }

    /// <summary>
    /// 把参数对象序列化为用于日志展示的紧凑文本。
    /// 功能描述：日志里展示“调用了什么内容”，过长时由调用方截断。
    /// </summary>
    /// <param name="arguments">参数对象；可为 null。</param>
    /// <returns>JSON 文本。</returns>
    public static string DescribeArguments(JsonObject? arguments)
    {
        if (arguments is null || arguments.Count == 0)
        {
            return "（无参数）";
        }

        try
        {
            return arguments.ToJsonString(new JsonSerializerOptions
            {
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            });
        }
        catch (JsonException)
        {
            return "（参数无法序列化）";
        }
    }
}
