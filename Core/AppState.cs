using DreamEda.Cli;
using DreamEda.Mcp;
using DreamEda.Rag;

namespace DreamEda.Core;

/// <summary>
/// 程序运行状态。
/// 功能描述：保存启动参数、CLI 定位与连通性结果、CLI 客户端、MCP 服务管理器、RAG 服务等运行时对象，
/// 供终端命令读取与更新。
/// </summary>
public sealed class AppState
{
    /// <summary>启动参数。</summary>
    public required AppOptions Options { get; init; }

    /// <summary>CLI 可执行文件定位结果；未找到为 null。</summary>
    public CliLocation? Location { get; set; }

    /// <summary>最近一次连通性测试报告。</summary>
    public ConnectivityReport? Report { get; set; }

    /// <summary>CLI 客户端；CLI 可用时创建。</summary>
    public LcedaCliClient? Client { get; set; }

    /// <summary>MCP 服务管理器；CLI 可用时创建。</summary>
    public McpServiceManager? Mcp { get; set; }

    /// <summary>RAG 服务（v1.1）；未启用或启动失败时为 null。</summary>
    public RagService? Rag { get; set; }

    /// <summary>KiPI 服务（v1.2）；内置环境缺失时仍会创建（工具返回中文错误），未创建为 null。</summary>
    public Kipi.KipiService? Kipi { get; set; }

    /// <summary>最近一次解析到的 CLI 命令目录（list cli 的结果缓存）。</summary>
    public CliCommandCatalog? Catalog { get; set; }

    /// <summary>
    /// 确保 CLI 客户端与 MCP 管理器已创建。
    /// 功能描述：连通性测试通过后调用；若已创建则直接复用。MCP 工具集包含 RAG 工具（当 RAG 服务已启动时）
    /// 与 KiPI 仿真工具（当 KiPI 服务已创建时）。
    /// </summary>
    public void EnsureClient()
    {
        if (Client is not null && Mcp is not null)
        {
            return;
        }

        if (Location is null)
        {
            return;
        }

        Client ??= new LcedaCliClient(Location.Path);
        Mcp ??= new McpServiceManager(Client, () => Rag?.Client, () => Kipi);
    }
}
