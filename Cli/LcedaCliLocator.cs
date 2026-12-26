using System.Runtime.InteropServices;

namespace DreamEda.Cli;

/// <summary>
/// CLI 可执行文件定位结果。
/// 功能描述：记录找到的可执行文件路径以及它是通过哪种途径找到的，便于在控制台向用户解释。
/// </summary>
/// <param name="Path">可执行文件完整路径。</param>
/// <param name="Source">定位途径说明。</param>
public sealed record CliLocation(string Path, string Source);

/// <summary>
/// 嘉立创 CLI 可执行文件定位器。
/// 功能描述：按“显式指定 → 环境变量 → 系统 PATH → 常见安装目录”的顺序查找 lceda-pro / easyeda-pro。
/// </summary>
public static class LcedaCliLocator
{
    /// <summary>候选可执行文件名（国内版 lceda-pro，国际版 easyeda-pro）。</summary>
    private static readonly string[] CandidateNames =
    {
        "lceda-pro.exe",
        "lceda-pro",
        "easyeda-pro.exe",
        "easyeda-pro",
    };

    /// <summary>
    /// 定位 CLI 可执行文件。
    /// 功能描述：依次尝试各条途径，返回第一个真实存在的可执行文件；全部失败返回 null。
    /// </summary>
    /// <param name="explicitPath">显式指定的路径（来自 --exe 参数）；为空时跳过。</param>
    /// <returns>定位结果；未找到返回 null。</returns>
    public static CliLocation? Locate(string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            var full = Path.GetFullPath(explicitPath.Trim().Trim('"'));
            return File.Exists(full) ? new CliLocation(full, "启动参数 --exe") : null;
        }

        foreach (var envName in new[] { "DREAMEDA_CLI", "LCEDA_PRO_EXE" })
        {
            var envValue = Environment.GetEnvironmentVariable(envName);
            if (!string.IsNullOrWhiteSpace(envValue) && File.Exists(envValue))
            {
                return new CliLocation(Path.GetFullPath(envValue), $"环境变量 {envName}");
            }
        }

        var fromPath = LocateInPath();
        if (fromPath is not null)
        {
            return fromPath;
        }

        return LocateInWellKnownDirectories();
    }

    /// <summary>
    /// 在系统 PATH 中查找 CLI。
    /// 功能描述：遍历 PATH 的每个目录，匹配候选文件名。
    /// </summary>
    /// <returns>定位结果；未找到返回 null。</returns>
    private static CliLocation? LocateInPath()
    {
        var pathValue = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(pathValue))
        {
            return null;
        }

        foreach (var dir in pathValue.Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(dir))
            {
                continue;
            }

            foreach (var name in CandidateNames)
            {
                try
                {
                    var candidate = Path.Combine(dir.Trim(), name);
                    if (File.Exists(candidate))
                    {
                        return new CliLocation(candidate, "系统 PATH");
                    }
                }
                catch (ArgumentException)
                {
                    // PATH 中存在非法路径片段，跳过
                }
            }
        }

        return null;
    }

    /// <summary>
    /// 在常见安装目录中查找 CLI。
    /// 功能描述：覆盖 Windows 默认安装位置以及用户级安装位置。
    /// </summary>
    /// <returns>定位结果；未找到返回 null。</returns>
    private static CliLocation? LocateInWellKnownDirectories()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return null;
        }

        var roots = new List<string>();
        AddIfSet(roots, Environment.GetEnvironmentVariable("ProgramFiles"));
        AddIfSet(roots, Environment.GetEnvironmentVariable("ProgramW6432"));
        AddIfSet(roots, Environment.GetEnvironmentVariable("ProgramFiles(x86)"));
        AddIfSet(roots, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"));

        foreach (var root in roots)
        {
            foreach (var folder in new[] { "lceda-pro", "easyeda-pro" })
            {
                foreach (var name in CandidateNames)
                {
                    var candidate = Path.Combine(root, folder, name);
                    if (File.Exists(candidate))
                    {
                        return new CliLocation(candidate, $"常见安装目录 {Path.Combine(root, folder)}");
                    }
                }
            }
        }

        return null;
    }

    /// <summary>
    /// 把非空的目录字符串加入列表。
    /// 功能描述：辅助方法，过滤未设置的环境变量。
    /// </summary>
    /// <param name="list">目标列表。</param>
    /// <param name="value">目录字符串。</param>
    private static void AddIfSet(List<string> list, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            list.Add(value);
        }
    }
}
