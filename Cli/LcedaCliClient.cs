using System.Diagnostics;
using System.Text;

namespace DreamEda.Cli;

/// <summary>
/// 嘉立创 CLI 客户端。
/// 功能描述：封装对 lceda-pro / easyeda-pro 可执行文件的进程调用，负责参数传递、标准输入输出捕获、
/// 超时控制与 JSON 信封解析，是本程序与嘉立创 EDA 通信的唯一通道。
/// </summary>
public sealed class LcedaCliClient
{
    /// <summary>默认单次调用超时时间（毫秒）。</summary>
    public const int DefaultTimeoutMs = 120_000;

    /// <summary>CLI 可执行文件完整路径。</summary>
    public string ExecutablePath { get; }

    /// <summary>
    /// 构造 CLI 客户端。
    /// 功能描述：保存可执行文件路径，供后续所有调用使用。
    /// </summary>
    /// <param name="executablePath">CLI 可执行文件完整路径。</param>
    public LcedaCliClient(string executablePath)
    {
        ExecutablePath = executablePath;
    }

    /// <summary>
    /// 执行一次 CLI 命令。
    /// 功能描述：启动子进程、传入参数、可选写入标准输入、并发读取标准输出与标准错误，
    /// 并在超时后终止该进程（只终止 CLI 进程本身，不影响正在运行的编辑器窗口）。
    /// </summary>
    /// <param name="args">命令行参数列表（不含可执行文件名）。</param>
    /// <param name="stdin">需要写入标准输入的内容；为 null 表示不重定向标准输入。</param>
    /// <param name="timeoutMs">超时时间（毫秒）。</param>
    /// <param name="ct">外部取消令牌。</param>
    /// <returns>调用结果，含输出文本与解析出的 JSON 信封。</returns>
    public async Task<CliInvocationResult> RunAsync(
        IReadOnlyList<string> args,
        string? stdin = null,
        int timeoutMs = DefaultTimeoutMs,
        CancellationToken ct = default)
    {
        var stopwatch = Stopwatch.StartNew();

        var startInfo = new ProcessStartInfo
        {
            FileName = ExecutablePath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = stdin is not null,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = AppContext.BaseDirectory,
        };

        foreach (var arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        using var process = new Process { StartInfo = startInfo };

        try
        {
            if (!process.Start())
            {
                return new CliInvocationResult
                {
                    Args = args,
                    ExitCode = -1,
                    StdErr = "无法启动 CLI 进程：" + ExecutablePath,
                    DurationMs = stopwatch.ElapsedMilliseconds,
                };
            }
        }
        catch (Exception ex)
        {
            return new CliInvocationResult
            {
                Args = args,
                ExitCode = -1,
                StdErr = $"启动 CLI 进程失败：{ex.Message}",
                DurationMs = stopwatch.ElapsedMilliseconds,
            };
        }

        var stdOutTask = process.StandardOutput.ReadToEndAsync();
        var stdErrTask = process.StandardError.ReadToEndAsync();

        if (stdin is not null)
        {
            try
            {
                await process.StandardInput.WriteAsync(stdin);
                await process.StandardInput.FlushAsync();
            }
            catch (IOException)
            {
                // 进程提前退出或未读取标准输入，忽略
            }
            finally
            {
                try
                {
                    process.StandardInput.Close();
                }
                catch (IOException)
                {
                    // 已关闭，忽略
                }
            }
        }

        var timedOut = false;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeoutMs);

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            timedOut = true;
            TryKill(process);
        }

        var stdOut = await ReadSafeAsync(stdOutTask);
        var stdErr = await ReadSafeAsync(stdErrTask);

        if (timedOut)
        {
            stdErr = string.IsNullOrEmpty(stdErr)
                ? $"CLI 调用超过 {timeoutMs}ms 未返回，已终止该 CLI 进程（编辑器窗口不受影响）。"
                : stdErr + Environment.NewLine + $"CLI 调用超过 {timeoutMs}ms 未返回，已终止该 CLI 进程。";
        }

        stopwatch.Stop();

        return new CliInvocationResult
        {
            Args = args,
            ExitCode = timedOut ? -1 : SafeExitCode(process),
            StdOut = stdOut,
            StdErr = stdErr,
            TimedOut = timedOut,
            DurationMs = stopwatch.ElapsedMilliseconds,
            Envelope = CliEnvelope.Parse(stdOut),
        };
    }

    /// <summary>
    /// 安全读取异步任务结果。
    /// 功能描述：进程被强制终止后，读流任务理论上会结束；为避免极端情况下挂死，最多等待 5 秒。
    /// </summary>
    /// <param name="task">读取任务。</param>
    /// <returns>读取到的文本；超时返回空字符串。</returns>
    private static async Task<string> ReadSafeAsync(Task<string> task)
    {
        var completed = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5)));
        return completed == task ? await task : string.Empty;
    }

    /// <summary>
    /// 尝试终止 CLI 进程。
    /// 功能描述：仅终止 CLI 进程本身，不递归杀子进程树，避免误伤编辑器窗口。
    /// </summary>
    /// <param name="process">目标进程。</param>
    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill();
            }
        }
        catch (InvalidOperationException)
        {
            // 进程已退出
        }
        catch (SystemException)
        {
            // 权限或系统层面失败，忽略
        }
    }

    /// <summary>
    /// 安全获取进程退出码。
    /// 功能描述：进程未正常退出或信息不可用时返回 -1，避免抛出异常。
    /// </summary>
    /// <param name="process">目标进程。</param>
    /// <returns>退出码。</returns>
    private static int SafeExitCode(Process process)
    {
        try
        {
            return process.ExitCode;
        }
        catch (InvalidOperationException)
        {
            return -1;
        }
    }

    /// <summary>
    /// 读取 CLI 的版本行。
    /// 功能描述：执行 --help 并取第一行非空文本，即“产品名 + 版本号”。
    /// </summary>
    /// <param name="ct">取消令牌。</param>
    /// <returns>版本行文本；失败返回 null。</returns>
    public async Task<string?> GetVersionLineAsync(CancellationToken ct = default)
    {
        var result = await RunAsync(new[] { "--help" }, null, 30_000, ct);
        if (result.TimedOut || result.ExitCode != 0)
        {
            return null;
        }

        foreach (var line in result.StdOut.Replace("\r\n", "\n").Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length > 0)
            {
                return trimmed;
            }
        }

        return null;
    }

    /// <summary>
    /// 执行 doctor 探测。
    /// 功能描述：探测本地桥接端点身份与编辑器连接状态，返回完整调用结果。
    /// </summary>
    /// <param name="ct">取消令牌。</param>
    /// <returns>doctor 调用结果。</returns>
    public Task<CliInvocationResult> DoctorAsync(CancellationToken ct = default)
        => RunAsync(new[] { "doctor" }, null, 30_000, ct);
}
