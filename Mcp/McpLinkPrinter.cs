using DreamEda.Console;
using DreamEda.Core;

namespace DreamEda.Mcp;

/// <summary>
/// MCP 连接信息打印器。
/// 功能描述：服务启动后把“如何连接”以彩色块打印到控制台，包含连接地址、传输方式、鉴权状态与客户端配置示例。
/// </summary>
public static class McpLinkPrinter
{
    /// <summary>
    /// 打印 HTTP 模式的连接信息。
    /// 功能描述：输出 URL、传输方式、鉴权状态、工具数量与 MCP 客户端配置示例。
    /// </summary>
    /// <param name="endpoint">MCP 连接地址。</param>
    /// <param name="tokenEnabled">是否启用 Bearer 鉴权。</param>
    /// <param name="toolCount">对外暴露的工具数量。</param>
    public static void PrintHttp(string endpoint, bool tokenEnabled, int toolCount)
    {
        Ui.Rule("MCP 服务已启动");
        Ui.KeyValue("连接地址", endpoint, Ui.Success);
        Ui.KeyValue("传输方式", "HTTP（Streamable HTTP，POST JSON-RPC）");
        Ui.KeyValue("鉴权", tokenEnabled ? "Bearer Token（已启用）" : "无（建议仅在本机回环使用）", tokenEnabled ? Ui.Success : Ui.Warn);
        Ui.KeyValue("工具数量", toolCount.ToString());
        Ui.KeyValue("健康检查", endpoint.Replace("/mcp", "/health", StringComparison.Ordinal), Ui.Dim);

        Ui.WriteLine();
        Ui.WriteLine("  客户端配置示例（mcpServers）：", Ui.Dim);

        var lines = new List<string>
        {
            "{",
            "  \"mcpServers\": {",
            "    \"dream-eda\": {",
            $"      \"url\": \"{endpoint}\"",
        };

        if (tokenEnabled)
        {
            lines.Add("      ,\"headers\": { \"Authorization\": \"Bearer <你的令牌>\" }");
        }

        lines.Add("    }");
        lines.Add("  }");
        lines.Add("}");

        foreach (var line in lines)
        {
            Ui.WriteLine("  " + line, Ui.Text);
        }

        Ui.WriteLine();
    }

    /// <summary>
    /// 打印 stdio 模式的连接信息。
    /// 功能描述：stdio 模式没有地址，改为打印客户端应当使用的启动命令与配置示例。
    /// </summary>
    /// <param name="toolCount">对外暴露的工具数量。</param>
    public static void PrintStdio(int toolCount)
    {
        Ui.Rule("MCP 服务已启动（stdio）");
        Ui.KeyValue("传输方式", "stdio（标准输入输出，按行 JSON-RPC）");
        Ui.KeyValue("启动命令", $"{AppInfo.ProductName.Replace(" ", string.Empty)}.exe --mcp stdio", Ui.Success);
        Ui.KeyValue("工具数量", toolCount.ToString());
        Ui.KeyValue("说明", "由 MCP 客户端以子进程方式拉起，日志输出到标准错误", Ui.Dim);

        Ui.WriteLine();
        Ui.WriteLine("  客户端配置示例（mcpServers）：", Ui.Dim);

        var exePath = Environment.ProcessPath ?? "DreamEda.exe";
        foreach (var line in new[]
                 {
                     "{",
                     "  \"mcpServers\": {",
                     "    \"dream-eda\": {",
                     $"      \"command\": \"{exePath.Replace("\\", "\\\\")}\",",
                     "      \"args\": [\"--mcp\", \"stdio\"]",
                     "    }",
                     "  }",
                     "}",
                 })
        {
            Ui.WriteLine("  " + line, Ui.Text);
        }

        Ui.WriteLine();
    }
}
