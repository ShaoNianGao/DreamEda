using System.Reflection;

namespace DreamEda.Core;

/// <summary>
/// 程序基础信息。
/// 功能描述：集中提供产品名、版本号、服务名等常量，避免散落在各处。
/// </summary>
public static class AppInfo
{
    /// <summary>产品名称。</summary>
    public const string ProductName = "Dream EDA";

    /// <summary>版本号（v1.2：集成开源 KiPI 仿真、内置独立 Python 环境与 kipi_* MCP 工具）。</summary>
    public const string Version = "1.2.0";

    /// <summary>MCP 服务端名称（对外暴露给客户端）。</summary>
    public const string ServerName = "dream-eda";

    /// <summary>默认 HTTP 监听端口。</summary>
    public const int DefaultPort = 3099;

    /// <summary>
    /// 获取带产品名的完整版本字符串。
    /// 功能描述：用于标题副标题、version 命令与 MCP serverInfo。
    /// </summary>
    /// <returns>形如“Dream EDA v1.0.0”的字符串。</returns>
    public static string FullVersion() => $"{ProductName} v{Version}";

    /// <summary>
    /// 获取程序集文件版本。
    /// 功能描述：用于核对发布产物与源码版本是否一致。
    /// </summary>
    /// <returns>程序集版本字符串。</returns>
    public static string AssemblyVersion()
    {
        var asm = Assembly.GetExecutingAssembly();
        return asm.GetName().Version?.ToString() ?? Version;
    }
}
