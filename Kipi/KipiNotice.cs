using DreamEda.Console;

namespace DreamEda.Kipi;

/// <summary>
/// KiPI 开源声明。
/// 功能描述：集中维护「使用开源工具：KiPI」的声明内容（名称、作者与年份、仓库地址、许可证、
/// 源码与许可证在项目内的存放位置），供启动流程打印、README/使用说明与发布说明复用，
/// 保证各处措辞一致，且明确表述为「使用」开源工具而非本项目原创。
/// </summary>
public static class KipiNotice
{
    /// <summary>开源工具名称。</summary>
    public const string ToolName = "KiPI";

    /// <summary>开源工具一句话定位。</summary>
    public const string Summary = "PCB 电源完整性（Power Integrity）仿真工具";

    /// <summary>上游仓库地址。</summary>
    public const string RepositoryUrl = "https://github.com/drewsum/KiPI";

    /// <summary>上游许可证（SPDX 标识）。</summary>
    public const string License = "GPL-3.0-or-later";

    /// <summary>上游作者。</summary>
    public const string Author = "Drew Maatman";

    /// <summary>上游版权年份。</summary>
    public const string CopyrightYear = "2026";

    /// <summary>随本项目分发的 KiPI 版本号（与内置源码 kipi/__init__.py 的 __version__ 一致）。</summary>
    public const string BundledVersion = "1.0.3";

    /// <summary>运行时必须原样出现的那句声明。</summary>
    public const string Headline = "使用开源工具：KiPI";

    /// <summary>
    /// 获取源码与许可证在项目内的存放位置说明。
    /// 功能描述：按内置环境根目录拼出 KiPI 源码目录与许可证文件路径，用于声明里告诉用户去哪里看原始许可。
    /// </summary>
    /// <param name="envRoot">内置 KiPI 环境根目录（kipi_env）。</param>
    /// <returns>源码目录与许可证文件路径。</returns>
    public static (string SourceDir, string LicenseFile) Locations(string envRoot)
    {
        var sourceDir = Path.Combine(envRoot, "kipi");
        return (sourceDir, Path.Combine(sourceDir, "LICENSE"));
    }

    /// <summary>
    /// 生成声明正文行。
    /// 功能描述：返回一组「键 + 值」文本行，供控制台打印与文档复用；不涉及任何 IO。
    /// </summary>
    /// <param name="envRoot">内置 KiPI 环境根目录；为 null 时只输出不含本地路径的通用行。</param>
    /// <returns>声明行列表，每项为 (键, 值)。</returns>
    public static IReadOnlyList<(string Key, string Value)> Lines(string? envRoot)
    {
        var lines = new List<(string, string)>
        {
            ("声明", $"{Headline}（{Summary}）"),
            ("说明", "本项目「使用」开源工具 KiPI；KiPI 及其源码、许可证版权归原作者所有，并非本项目原创。"),
            ("名称", $"{ToolName} v{BundledVersion}"),
            ("作者", $"{Author}（Copyright © {CopyrightYear}）"),
            ("仓库", RepositoryUrl),
            ("许可证", License),
        };

        if (!string.IsNullOrWhiteSpace(envRoot))
        {
            var (sourceDir, licenseFile) = Locations(envRoot!);
            lines.Add(("源码位置", sourceDir));
            lines.Add(("许可证文件", licenseFile));
        }

        lines.Add(("第三方提示", "KiPI 依赖的 triangle（Shewchuk）库条款禁止用于商业产品；分发前请自行确认合规。"));
        return lines;
    }

    /// <summary>
    /// 生成纯文本声明。
    /// 功能描述：把 <see cref="Lines"/> 拼成多行文本，用于写入 README、使用说明与发布说明。
    /// </summary>
    /// <param name="envRoot">内置 KiPI 环境根目录；为 null 时省略本地路径。</param>
    /// <returns>多行声明文本。</returns>
    public static string Text(string? envRoot = null)
    {
        var builder = new System.Text.StringBuilder();
        foreach (var (key, value) in Lines(envRoot))
        {
            builder.Append(key).Append('：').Append(value).AppendLine();
        }

        return builder.ToString();
    }

    /// <summary>
    /// 在控制台打印开源声明。
    /// 功能描述：启动流程中在大标题之后、RAG/MCP 启动信息附近调用；彩色输出键名与值。
    /// </summary>
    /// <param name="envRoot">内置 KiPI 环境根目录；为 null 时打印通用声明。</param>
    public static void Print(string? envRoot)
    {
        Ui.Rule("开源声明");
        foreach (var (key, value) in Lines(envRoot))
        {
            Ui.KeyValue(key, value, key == "声明" ? Ui.Success : Ui.Text);
        }

        Ui.WriteLine();
    }
}
