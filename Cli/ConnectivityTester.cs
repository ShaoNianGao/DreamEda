using System.Diagnostics;
using System.Text.Json;
using DreamEda.Console;

namespace DreamEda.Cli;

/// <summary>
/// 连通性测试报告。
/// 功能描述：汇总“定位可执行文件 → 读取版本 → doctor 探测”三步结果，作为是否启动 MCP 服务的依据。
/// </summary>
public sealed class ConnectivityReport
{
    /// <summary>测试是否通过：可执行文件可用且 doctor 返回 ok:true。</summary>
    public bool Success { get; init; }

    /// <summary>CLI 可执行文件路径。</summary>
    public string? ExecutablePath { get; init; }

    /// <summary>可执行文件的定位途径。</summary>
    public string? LocationSource { get; init; }

    /// <summary>CLI 版本行（产品名 + 版本号）。</summary>
    public string? VersionLine { get; init; }

    /// <summary>doctor 命令是否返回 ok:true。</summary>
    public bool DoctorOk { get; init; }

    /// <summary>桥接端点名称。</summary>
    public string? Endpoint { get; init; }

    /// <summary>是否有编辑器窗口在线（doctor.connected）。</summary>
    public bool? Connected { get; init; }

    /// <summary>桥接版本号。</summary>
    public string? BridgeVersion { get; init; }

    /// <summary>CLI 与编辑器版本是否匹配（doctor.versionMatch）。</summary>
    public bool? VersionMatch { get; init; }

    /// <summary>一句话结论。</summary>
    public string Summary { get; init; } = string.Empty;

    /// <summary>失败原因；通过时为 null。</summary>
    public string? FailureReason { get; init; }

    /// <summary>测试总耗时（毫秒）。</summary>
    public long DurationMs { get; init; }
}

/// <summary>
/// 嘉立创 CLI 连通性测试器。
/// 功能描述：依次验证本机 CLI 是否存在、能否响应、桥接端点是否可用，并在控制台彩色打印每一步结果。
/// </summary>
public static class ConnectivityTester
{
    /// <summary>
    /// 执行完整连通性测试。
    /// 功能描述：三步测试并在控制台输出过程；返回的报告用于决定是否展开 MCP 服务。
    /// </summary>
    /// <param name="location">已定位的 CLI；为 null 表示未找到可执行文件。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>连通性测试报告。</returns>
    public static async Task<ConnectivityReport> RunAsync(CliLocation? location, CancellationToken ct = default)
    {
        var stopwatch = Stopwatch.StartNew();
        Ui.Rule("连通性测试 · 嘉立创 EDA CLI");

        if (location is null)
        {
            Ui.ErrorLine("未找到嘉立创 EDA 专业版 CLI（lceda-pro / easyeda-pro）。");
            Ui.KeyValue("请确认", "已安装嘉立创 EDA 专业版桌面客户端（V4.1.70 及以上）", Ui.Warn);
            Ui.KeyValue("或指定路径", "DreamEda.exe --exe \"C:/Program Files/lceda-pro/lceda-pro.exe\"", Ui.Accent);
            return new ConnectivityReport
            {
                Success = false,
                Summary = "未找到 CLI 可执行文件",
                FailureReason = "未找到 lceda-pro / easyeda-pro 可执行文件",
                DurationMs = stopwatch.ElapsedMilliseconds,
            };
        }

        Ui.Ok($"定位到 CLI：{location.Path}");
        Ui.KeyValue("定位途径", location.Source, Ui.Dim);

        var client = new LcedaCliClient(location.Path);

        // 第二步：读取版本行，确认进程可以被启动并正常响应
        var versionLine = await client.GetVersionLineAsync(ct);
        if (versionLine is null)
        {
            Ui.ErrorLine("CLI 无法响应 --help，进程启动失败或被安全软件拦截。");
            return new ConnectivityReport
            {
                Success = false,
                ExecutablePath = location.Path,
                LocationSource = location.Source,
                Summary = "CLI 无响应",
                FailureReason = "执行 --help 失败或超时",
                DurationMs = stopwatch.ElapsedMilliseconds,
            };
        }

        Ui.Ok($"CLI 响应正常：{versionLine}");

        // 第三步：doctor 探测桥接端点
        var doctor = await client.DoctorAsync(ct);
        var envelope = doctor.Envelope;

        if (envelope is null)
        {
            Ui.ErrorLine($"doctor 未返回 JSON 信封（退出码 {doctor.ExitCode}，耗时 {doctor.DurationMs}ms）。");
            if (!string.IsNullOrWhiteSpace(doctor.StdErr))
            {
                Ui.Block(doctor.StdErr.Trim(), Ui.Error);
            }

            return new ConnectivityReport
            {
                Success = false,
                ExecutablePath = location.Path,
                LocationSource = location.Source,
                VersionLine = versionLine,
                Summary = "doctor 无有效响应",
                FailureReason = "doctor 未返回 JSON 信封",
                DurationMs = stopwatch.ElapsedMilliseconds,
            };
        }

        var connected = ReadBool(envelope.Value, "connected");
        var versionMatch = ReadBool(envelope.Value, "versionMatch");
        var endpoint = ReadString(envelope.Value, "endpoint");
        var bridgeVersion = ReadString(envelope.Value, "bridgeVersion");

        if (!envelope.Ok)
        {
            Ui.ErrorLine($"doctor 返回失败：{envelope.ErrorCode ?? "UNKNOWN"} {envelope.ErrorMessage}");
            return new ConnectivityReport
            {
                Success = false,
                ExecutablePath = location.Path,
                LocationSource = location.Source,
                VersionLine = versionLine,
                DoctorOk = false,
                Endpoint = endpoint,
                Connected = connected,
                BridgeVersion = bridgeVersion,
                VersionMatch = versionMatch,
                Summary = "doctor 报告桥接不可用",
                FailureReason = $"{envelope.ErrorCode ?? "UNKNOWN"}: {envelope.ErrorMessage}",
                DurationMs = stopwatch.ElapsedMilliseconds,
            };
        }

        Ui.Ok($"doctor 探测成功（耗时 {doctor.DurationMs}ms）");
        Ui.KeyValue("桥接端点", endpoint ?? "-", Ui.Text);
        Ui.KeyValue("桥接版本", bridgeVersion ?? "-", Ui.Text);
        Ui.KeyValue("编辑器在线", connected == true ? "是" : "否（未检测到编辑器窗口）", connected == true ? Ui.Success : Ui.Warn);
        Ui.KeyValue("版本匹配", versionMatch == false ? "否" : "是/未判定", versionMatch == false ? Ui.Warn : Ui.Text);

        var summary = connected == true
            ? "CLI 可用，编辑器在线"
            : "CLI 可用，但当前没有编辑器窗口在线";

        if (connected != true)
        {
            Ui.Warning("当前没有运行中的编辑器窗口：doctor/session list/doc/format 等命令仍可用，open 与 invoke 需要先打开编辑器。");
        }

        if (versionMatch == false)
        {
            Ui.Warning("doctor 报告版本不匹配，建议重启编辑器或升级客户端。");
        }

        return new ConnectivityReport
        {
            Success = true,
            ExecutablePath = location.Path,
            LocationSource = location.Source,
            VersionLine = versionLine,
            DoctorOk = true,
            Endpoint = endpoint,
            Connected = connected,
            BridgeVersion = bridgeVersion,
            VersionMatch = versionMatch,
            Summary = summary,
            DurationMs = stopwatch.ElapsedMilliseconds,
        };
    }

    /// <summary>
    /// 从 JSON 值中读取布尔字段。
    /// 功能描述：字段缺失或类型不符时返回 null。
    /// </summary>
    /// <param name="value">JSON 值元素。</param>
    /// <param name="propertyName">字段名。</param>
    /// <returns>布尔值或 null。</returns>
    private static bool? ReadBool(JsonElement? value, string propertyName)
    {
        if (value is { ValueKind: JsonValueKind.Object } obj
            && obj.TryGetProperty(propertyName, out var prop)
            && prop.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return prop.GetBoolean();
        }

        return null;
    }

    /// <summary>
    /// 从 JSON 值中读取字符串字段。
    /// 功能描述：字段缺失、非字符串或为 null 时返回 null。
    /// </summary>
    /// <param name="value">JSON 值元素。</param>
    /// <param name="propertyName">字段名。</param>
    /// <returns>字符串或 null。</returns>
    private static string? ReadString(JsonElement? value, string propertyName)
    {
        if (value is { ValueKind: JsonValueKind.Object } obj
            && obj.TryGetProperty(propertyName, out var prop)
            && prop.ValueKind == JsonValueKind.String)
        {
            return prop.GetString();
        }

        return null;
    }
}
