using System.Collections.Concurrent;
using APIDeskUI.Core.Models;
using APIDeskUI.Core.Models.Agent;
using APIDeskUI.Core.Services.Abstractions;

namespace APIDeskUI.Core.Services.Mcp;

// Mengoordinasikan discovery & eksekusi tool MCP lintas transport (LocalStdio dan Http/Sse)
public sealed class McpRuntimeManager
{
    private readonly McpConfigService _configService;
    private readonly IMcpRuntimeClient _stdioClient;
    private readonly IMcpRuntimeClient _httpSseClient;
    private readonly LogService? _logService;

    private readonly ConcurrentDictionary<string, (McpServerConfig Server, McpDiscoveredTool Tool)> _discoveredByQualifiedName
        = new(StringComparer.OrdinalIgnoreCase);

    public McpRuntimeManager(
        McpConfigService configService,
        IMcpRuntimeClient stdioClient,
        IMcpRuntimeClient httpSseClient,
        LogService? logService = null)
    {
        _configService = configService ?? throw new ArgumentNullException(nameof(configService));
        _stdioClient = stdioClient ?? throw new ArgumentNullException(nameof(stdioClient));
        _httpSseClient = httpSseClient ?? throw new ArgumentNullException(nameof(httpSseClient));
        _logService = logService;
    }

    public IReadOnlyList<ToolDefinition> GetActiveToolDefinitions() =>
        _discoveredByQualifiedName.Values
            .Select(static pair => new ToolDefinition
            {
                Name = pair.Tool.QualifiedName,
                Description = $"[MCP:{pair.Server.Name}] {pair.Tool.Description}",
                ParametersSchemaJson = pair.Tool.InputSchemaJson,
                RiskCategory = ToolRiskCategory.ExternalMcp,
                Source = $"mcp:{pair.Server.Name}"
            })
            .OrderBy(static d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public IReadOnlyList<McpDiscoveredTool> GetDiscoveredToolsForServer(string serverName) =>
        _discoveredByQualifiedName.Values
            .Where(v => string.Equals(v.Server.Name, serverName, StringComparison.OrdinalIgnoreCase))
            .Select(static v => v.Tool)
            .OrderBy(static t => t.OriginalName, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public bool IsMcpTool(string qualifiedToolName) =>
        _discoveredByQualifiedName.ContainsKey(qualifiedToolName);

    public async Task<IReadOnlyList<McpDiscoveredTool>> RefreshServerAsync(
        McpServerConfig server,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(server);

        // Bersihkan cache tool lama milik server ini
        foreach (var key in _discoveredByQualifiedName.Keys.ToArray())
        {
            if (_discoveredByQualifiedName.TryGetValue(key, out var entry) &&
                string.Equals(entry.Server.Name, server.Name, StringComparison.OrdinalIgnoreCase))
            {
                _discoveredByQualifiedName.TryRemove(key, out _);
            }
        }

        if (!server.Enabled)
        {
            return [];
        }

        var client = ResolveClient(server.Type);
        var tools = await client.ListToolsAsync(server, cancellationToken).ConfigureAwait(false);
        foreach (var tool in tools)
        {
            _discoveredByQualifiedName[tool.QualifiedName] = (server, tool);
        }

        _logService?.Info("MCP", $"Loaded {tools.Count} tool(s) from MCP server '{server.Name}' ({server.Type}).");
        return tools;
    }

    public async Task<int> RefreshAllEnabledServersAsync(CancellationToken cancellationToken = default)
    {
        _discoveredByQualifiedName.Clear();
        var servers = _configService.LoadServers();
        var total = 0;

        foreach (var server in servers.Where(static s => s.Enabled))
        {
            try
            {
                var found = await RefreshServerAsync(server, cancellationToken).ConfigureAwait(false);
                total += found.Count;
            }
            catch (Exception ex)
            {
                _logService?.Warning("MCP", $"Failed to refresh server '{server.Name}': {SecretMasker.Mask(ex.Message)}");
            }
        }

        return total;
    }

    public async Task<ToolExecutionResult> ExecuteToolAsync(
        string qualifiedToolName,
        string argumentsJson,
        CancellationToken cancellationToken = default)
    {
        if (!_discoveredByQualifiedName.TryGetValue(qualifiedToolName, out var entry))
        {
            return ToolExecutionResult.Fail($"MCP tool '{qualifiedToolName}' is not registered or server is disabled.");
        }

        var client = ResolveClient(entry.Server.Type);
        return await client.CallToolAsync(entry.Server, entry.Tool.OriginalName, argumentsJson, cancellationToken)
            .ConfigureAwait(false);
    }

    private IMcpRuntimeClient ResolveClient(McpServerType type) => type switch
    {
        McpServerType.LocalStdio => _stdioClient,
        _ => _httpSseClient
    };
}
