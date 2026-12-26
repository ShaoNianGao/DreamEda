using System.Text.Json;
using DreamEda.Console;

namespace DreamEda.Cli;

/// <summary>
/// 嘉立创 CLI 统一 JSON 响应信封。
/// 功能描述：CLI 所有命令都返回 { ok, value, error, logs, durationMs } 结构；本类负责解析并暴露关键字段。
/// </summary>
public sealed class CliEnvelope
{
    /// <summary>顶层 ok 字段：命令本身是否成功执行。</summary>
    public bool Ok { get; init; }

    /// <summary>value 字段：业务结果；可能为空。</summary>
    public JsonElement? Value { get; init; }

    /// <summary>error.code 字段：失败时的错误码。</summary>
    public string? ErrorCode { get; init; }

    /// <summary>error.message 字段：失败时的错误描述。</summary>
    public string? ErrorMessage { get; init; }

    /// <summary>logs 字段：CLI 附带输出的日志行。</summary>
    public IReadOnlyList<string> Logs { get; init; } = Array.Empty<string>();

    /// <summary>durationMs 字段：CLI 侧统计的执行耗时（毫秒）。</summary>
    public long? DurationMs { get; init; }

    /// <summary>
    /// 从 CLI 输出文本解析信封。
    /// 功能描述：先尝试整体解析，失败时自下而上逐行尝试（兼容 CLI 先打印日志再输出 JSON 的情况）；
    /// 输出不是 JSON 信封（例如 --help、--search 的纯文本）时返回 null。
    /// </summary>
    /// <param name="text">CLI 标准输出文本。</param>
    /// <returns>解析成功返回信封对象，否则返回 null。</returns>
    public static CliEnvelope? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (TryParseSingle(text, out var envelope))
        {
            return envelope;
        }

        var lines = text.Replace("\r\n", "\n").Split('\n');
        for (var i = lines.Length - 1; i >= 0; i--)
        {
            var line = lines[i].Trim();
            if (line.StartsWith('{') && TryParseSingle(line, out envelope))
            {
                return envelope;
            }
        }

        return null;
    }

    /// <summary>
    /// 解析单段 JSON 文本为信封。
    /// 功能描述：要求根节点是对象且包含 ok 字段，否则视为非信封。
    /// </summary>
    /// <param name="text">JSON 文本。</param>
    /// <param name="envelope">解析结果。</param>
    /// <returns>解析成功返回 true。</returns>
    private static bool TryParseSingle(string text, out CliEnvelope? envelope)
    {
        envelope = null;
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("ok", out var okElement))
            {
                return false;
            }

            var logs = new List<string>();
            if (root.TryGetProperty("logs", out var logsElement) && logsElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in logsElement.EnumerateArray())
                {
                    logs.Add(item.ValueKind == JsonValueKind.String ? item.GetString() ?? string.Empty : item.ToString());
                }
            }

            string? errorCode = null;
            string? errorMessage = null;
            if (root.TryGetProperty("error", out var errorElement) && errorElement.ValueKind == JsonValueKind.Object)
            {
                if (errorElement.TryGetProperty("code", out var codeElement) && codeElement.ValueKind == JsonValueKind.String)
                {
                    errorCode = codeElement.GetString();
                }

                if (errorElement.TryGetProperty("message", out var messageElement) && messageElement.ValueKind == JsonValueKind.String)
                {
                    errorMessage = messageElement.GetString();
                }
            }

            envelope = new CliEnvelope
            {
                Ok = okElement.ValueKind == JsonValueKind.True,
                Value = root.TryGetProperty("value", out var valueElement) ? valueElement.Clone() : null,
                ErrorCode = errorCode,
                ErrorMessage = errorMessage,
                Logs = logs,
                DurationMs = root.TryGetProperty("durationMs", out var durationElement) && durationElement.TryGetInt64(out var duration)
                    ? duration
                    : null,
            };

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// 生成便于日志展示的一行摘要。
    /// 功能描述：用于控制台与 MCP 日志中快速说明本次调用结果。
    /// </summary>
    /// <returns>摘要文本。</returns>
    public string Summary()
    {
        if (Ok)
        {
            return $"ok:true, 耗时 {DurationMs?.ToString() ?? "-"}ms";
        }

        return $"ok:false, {ErrorCode ?? "UNKNOWN"}: {Ui.Truncate(ErrorMessage, 120)}";
    }
}

/// <summary>
/// 一次 CLI 调用的完整结果。
/// 功能描述：包含进程退出码、标准输出、标准错误、是否超时、耗时，以及解析出的 JSON 信封（如果有）。
/// </summary>
public sealed class CliInvocationResult
{
    /// <summary>本次调用使用的参数列表（不含可执行文件名）。</summary>
    public required IReadOnlyList<string> Args { get; init; }

    /// <summary>进程退出码；进程被超时终止时为 -1。</summary>
    public int ExitCode { get; init; }

    /// <summary>标准输出文本。</summary>
    public string StdOut { get; init; } = string.Empty;

    /// <summary>标准错误文本。</summary>
    public string StdErr { get; init; } = string.Empty;

    /// <summary>是否因超过超时时间被终止。</summary>
    public bool TimedOut { get; init; }

    /// <summary>本次调用总耗时（毫秒）。</summary>
    public long DurationMs { get; init; }

    /// <summary>解析出的 JSON 信封；输出为纯文本时为 null。</summary>
    public CliEnvelope? Envelope { get; init; }

    /// <summary>本次调用是否算“成功”：未超时、退出码为 0 且（无信封或信封 ok 为 true）。</summary>
    public bool Success => !TimedOut && ExitCode == 0 && (Envelope is null || Envelope.Ok);

    /// <summary>
    /// 生成便于展示的命令行文本。
    /// 功能描述：用于日志与错误提示，直观显示本次执行了什么命令。
    /// </summary>
    /// <returns>命令行文本。</returns>
    public string CommandLine() => string.Join(' ', Args);

    /// <summary>
    /// 生成用于 MCP 工具返回的文本内容。
    /// 功能描述：优先返回原始标准输出（保留 CLI 的 JSON 语义）；超时时附加说明。
    /// </summary>
    /// <returns>工具结果文本。</returns>
    public string ToToolText()
    {
        if (TimedOut)
        {
            return $"CLI 调用超时（{DurationMs}ms）：lceda-pro {CommandLine()}\n{StdOut}\n{StdErr}".Trim();
        }

        if (!string.IsNullOrWhiteSpace(StdOut))
        {
            return StdOut.Trim();
        }

        if (!string.IsNullOrWhiteSpace(StdErr))
        {
            return StdErr.Trim();
        }

        return $"（无输出，退出码 {ExitCode}）";
    }
}
