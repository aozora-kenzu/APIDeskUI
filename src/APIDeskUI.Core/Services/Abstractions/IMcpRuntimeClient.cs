using APIDeskUI.Core.Models;
using APIDeskUI.Core.Models.Agent;

namespace APIDeskUI.Core.Services.Abstractions;

// Metadata satu tool yang ditemukan dari server MCP eksternal
public sealed class McpDiscoveredTool
{
    public string ServerName { get; init; } = string.Empty;
    public string OriginalName { get; init; } = string.Empty;
    public string QualifiedName { get; init; } = string.Empty; // mcp__<server>__<tool>
    public string Description { get; init; } = string.Empty;
    public string InputSchemaJson { get; init; } = "{\"type\":\"object\",\"properties\":{}}";
}

// Kontrak klien transport MCP (stdio atau HTTP/SSE)
public interface IMcpRuntimeClient
{
    Task<IReadOnlyList<McpDiscoveredTool>> ListToolsAsync(
        McpServerConfig server,
        CancellationToken cancellationToken = default);

    Task<ToolExecutionResult> CallToolAsync(
        McpServerConfig server,
        string originalToolName,
        string argumentsJson,
        CancellationToken cancellationToken = default);
}
