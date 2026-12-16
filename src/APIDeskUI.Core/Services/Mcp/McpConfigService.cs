using System.Text;
using System.Text.Json;
using APIDeskUI.Core.Models;

namespace APIDeskUI.Core.Services.Mcp;

// Mengelola konfigurasi server MCP lokal (stdio) maupun remote (HTTP/SSE) di data/mcp-servers.json
public sealed class McpConfigService
{
    private readonly PortableStorageService _storage;
    private readonly object _syncRoot = new();

    public McpConfigService(PortableStorageService storage)
    {
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
    }

    public List<McpServerConfig> LoadServers()
    {
        lock (_syncRoot)
        {
            _storage.EnsureDirectories();
            if (!File.Exists(_storage.McpConfigFilePath))
            {
                return [];
            }

            try
            {
                var json = File.ReadAllText(_storage.McpConfigFilePath, Encoding.UTF8);
                var parsed = JsonSerializer.Deserialize<List<McpServerConfig>>(json, PortableStorageService.JsonOptions);
                return parsed ?? [];
            }
            catch
            {
                return [];
            }
        }
    }

    public void SaveServers(IEnumerable<McpServerConfig> servers)
    {
        ArgumentNullException.ThrowIfNull(servers);

        lock (_syncRoot)
        {
            _storage.EnsureDirectories();
            var cleaned = servers
                .Where(static s => !string.IsNullOrWhiteSpace(s.Name))
                .Select(static s => new McpServerConfig
                {
                    Name = s.Name.Trim(),
                    Type = s.Type,
                    Enabled = s.Enabled,
                    Command = s.Command.Trim(),
                    Args = s.Args?.Where(static a => !string.IsNullOrWhiteSpace(a)).ToList() ?? [],
                    Url = s.Url.Trim(),
                    Env = s.Env is null ? new(StringComparer.Ordinal) : new(s.Env, StringComparer.Ordinal),
                    Headers = s.Headers is null ? new(StringComparer.Ordinal) : new(s.Headers, StringComparer.Ordinal),
                    Tools = s.Tools is { Count: > 0 } ? [.. s.Tools] : ["*"]
                })
                .ToList();

            var json = JsonSerializer.Serialize(cleaned, PortableStorageService.JsonOptions);
            PortableStorageService.WriteTextAtomic(_storage.McpConfigFilePath, json);
        }
    }

    public void UpsertServer(McpServerConfig server)
    {
        ArgumentNullException.ThrowIfNull(server);
        if (string.IsNullOrWhiteSpace(server.Name))
        {
            throw new ArgumentException("MCP server name cannot be empty.", nameof(server));
        }

        lock (_syncRoot)
        {
            var servers = LoadServers();
            var idx = servers.FindIndex(s => string.Equals(s.Name, server.Name.Trim(), StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
            {
                servers[idx] = server;
            }
            else
            {
                servers.Add(server);
            }

            SaveServers(servers);
        }
    }

    public void RemoveServer(string serverName)
    {
        if (string.IsNullOrWhiteSpace(serverName))
        {
            return;
        }

        lock (_syncRoot)
        {
            var servers = LoadServers();
            if (servers.RemoveAll(s => string.Equals(s.Name, serverName.Trim(), StringComparison.OrdinalIgnoreCase)) > 0)
            {
                SaveServers(servers);
            }
        }
    }

    public static string SanitizeIdentifier(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "mcp";
        }

        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw.Trim())
        {
            if (char.IsLetterOrDigit(ch) || ch == '_' || ch == '-')
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
            else
            {
                sb.Append('_');
            }
        }

        return sb.Length == 0 ? "mcp" : sb.ToString();
    }

    public static string BuildQualifiedToolName(string serverName, string originalToolName) =>
        $"mcp__{SanitizeIdentifier(serverName)}__{SanitizeIdentifier(originalToolName)}";
}
