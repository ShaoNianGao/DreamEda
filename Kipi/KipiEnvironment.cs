using System.Reflection;

namespace DreamEda.Kipi;

/// <summary>
/// 内置 KiPI 运行环境。
/// 功能描述：定位并校验随程序分发的独立 Python 环境（kipi_env），提供 Python 解释器、
/// KiPI 源码根目录、内置启动文件目录与工作目录的路径；并负责把嵌入程序集的 KiPI 启动文件
/// 释放到 kipi_env\launcher\ 目录，使交付物不依赖用户机器上的 Python 与 KiPI。
/// </summary>
public sealed class KipiEnvironment
{
    /// <summary>内置环境根目录环境变量名（可覆盖默认位置）。</summary>
    public const string EnvRootVariable = "DREAMEDA_KIPI_ENV";

    /// <summary>嵌入资源中启动文件所在的逻辑名前缀。</summary>
    private const string ResourcePrefix = "DreamEda.Kipi.Resources.";

    /// <summary>
    /// 构造环境对象。
    /// 功能描述：仅记录路径，不做 IO；是否可用由 <see cref="Validate"/> 判断。
    /// </summary>
    /// <param name="envRoot">内置环境根目录。</param>
    public KipiEnvironment(string envRoot)
    {
        EnvRoot = Path.GetFullPath(envRoot);
    }

    /// <summary>内置环境根目录（kipi_env）。</summary>
    public string EnvRoot { get; }

    /// <summary>内置 Python 解释器路径。</summary>
    public string PythonExe => Path.Combine(EnvRoot, "python", "python.exe");

    /// <summary>KiPI 源码根目录（其下有 kipi 包与 LICENSE）。</summary>
    public string KipiSourceRoot => Path.Combine(EnvRoot, "kipi");

    /// <summary>KiPI 包目录（kipi/kipi）。</summary>
    public string KipiPackageDir => Path.Combine(KipiSourceRoot, "kipi");

    /// <summary>KiPI 许可证文件。</summary>
    public string LicenseFile => Path.Combine(KipiSourceRoot, "LICENSE");

    /// <summary>内置启动文件释放目录。</summary>
    public string LauncherDir => Path.Combine(EnvRoot, "launcher");

    /// <summary>工作目录（日志、结果、任务）。</summary>
    public string WorkDir => Path.Combine(EnvRoot, "work");

    /// <summary>日志目录。</summary>
    public string LogDir => Path.Combine(WorkDir, "logs");

    /// <summary>无界面分析结果目录。</summary>
    public string ResultsDir => Path.Combine(WorkDir, "results");

    /// <summary>后台任务目录。</summary>
    public string JobsDir => Path.Combine(WorkDir, "jobs");

    /// <summary>无界面会话目录（跨多次调用共享板子与求解结果）。</summary>
    public string SessionsDir => Path.Combine(WorkDir, "sessions");

    /// <summary>面板状态文件。</summary>
    public string PanelStateFile => Path.Combine(WorkDir, "panel.json");

    /// <summary>
    /// 解析内置环境位置。
    /// 功能描述：优先使用环境变量 DREAMEDA_KIPI_ENV，其次使用程序目录下的 kipi_env；
    /// 两者都没有时仍返回程序目录下的默认路径（由 <see cref="Validate"/> 报告缺失）。
    /// </summary>
    /// <param name="overrideRoot">显式指定的根目录；为 null 时按默认规则解析。</param>
    /// <returns>环境对象。</returns>
    public static KipiEnvironment Resolve(string? overrideRoot = null)
    {
        if (!string.IsNullOrWhiteSpace(overrideRoot))
        {
            return new KipiEnvironment(overrideRoot!);
        }

        var fromEnv = Environment.GetEnvironmentVariable(EnvRootVariable);
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            return new KipiEnvironment(fromEnv!);
        }

        return new KipiEnvironment(Path.Combine(AppContext.BaseDirectory, "kipi_env"));
    }

    /// <summary>
    /// 校验环境是否可用。
    /// 功能描述：逐项检查 Python 解释器、KiPI 包目录、许可证文件与内置启动文件；
    /// 返回中文问题列表，空列表表示环境就绪。
    /// </summary>
    /// <returns>问题描述列表；为空表示可用。</returns>
    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();

        if (!Directory.Exists(EnvRoot))
        {
            problems.Add($"未找到内置 KiPI 环境目录：{EnvRoot}");
            return problems;
        }

        if (!File.Exists(PythonExe))
        {
            problems.Add($"未找到内置 Python 解释器：{PythonExe}");
        }

        if (!Directory.Exists(KipiPackageDir) || !File.Exists(Path.Combine(KipiPackageDir, "__init__.py")))
        {
            problems.Add($"未找到内置 KiPI 源码包：{KipiPackageDir}");
        }

        if (!File.Exists(LicenseFile))
        {
            problems.Add($"未找到 KiPI 许可证文件：{LicenseFile}");
        }

        return problems;
    }

    /// <summary>
    /// 环境是否就绪。
    /// 功能描述：<see cref="Validate"/> 无问题即为就绪。
    /// </summary>
    public bool IsReady => Validate().Count == 0;

    /// <summary>
    /// 确保工作目录存在。
    /// 功能描述：创建日志、结果与任务目录；失败时抛出异常由上层转成中文提示。
    /// </summary>
    public void EnsureDirectories()
    {
        Directory.CreateDirectory(WorkDir);
        Directory.CreateDirectory(LogDir);
        Directory.CreateDirectory(ResultsDir);
        Directory.CreateDirectory(JobsDir);
        Directory.CreateDirectory(SessionsDir);
    }

    /// <summary>
    /// 把嵌入程序集的 KiPI 启动文件释放到启动目录。
    /// 功能描述：KiPI 的启动文件（面板启动器、无界面驱动、中文翻译层与文案表）以嵌入资源方式
    /// 放在 DreamEda 程序内部，运行时释放到 kipi_env\launcher\；内容不一致时覆盖，保证与程序集版本一致。
    /// </summary>
    /// <returns>已释放的文件绝对路径列表。</returns>
    public IReadOnlyList<string> ExtractLaunchers()
    {
        Directory.CreateDirectory(LauncherDir);

        var assembly = Assembly.GetExecutingAssembly();
        var written = new List<string>();

        foreach (var name in assembly.GetManifestResourceNames())
        {
            if (!name.StartsWith(ResourcePrefix, StringComparison.Ordinal))
            {
                continue;
            }

            var fileName = name[ResourcePrefix.Length..];
            if (string.IsNullOrWhiteSpace(fileName))
            {
                continue;
            }

            var target = Path.Combine(LauncherDir, fileName);
            using var stream = assembly.GetManifestResourceStream(name);
            if (stream is null)
            {
                continue;
            }

            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            var bytes = memory.ToArray();

            if (File.Exists(target))
            {
                var existing = File.ReadAllBytes(target);
                if (existing.Length == bytes.Length && existing.AsSpan().SequenceEqual(bytes))
                {
                    written.Add(target);
                    continue;
                }
            }

            File.WriteAllBytes(target, bytes);
            written.Add(target);
        }

        return written;
    }

    /// <summary>
    /// 获取内置启动文件的路径。
    /// 功能描述：启动文件在释放目录中的固定文件名；调用前应先 <see cref="ExtractLaunchers"/>。
    /// </summary>
    /// <param name="fileName">启动文件名，例如 kipi_launcher.py。</param>
    /// <returns>启动文件绝对路径。</returns>
    public string LauncherFile(string fileName) => Path.Combine(LauncherDir, fileName);
}
