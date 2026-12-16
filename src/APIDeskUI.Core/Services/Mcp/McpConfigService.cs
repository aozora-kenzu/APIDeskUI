using System.Text;
using System.Text.Json;
using APIDeskUI.Core.Models;
using APIDeskUI.Core.Services.Abstractions;

namespace APIDeskUI.Core.Services.Mcp;

// Mengelola konfigurasi server MCP lokal (stdio) maupun remote (HTTP/SSE) di data/mcp-servers.json
// Nilai Env & Headers sensitif dienkripsi lokal lewat Windows DPAPI (ISecretStore) sehingga tidak pernah plain text di disk
public sealed class McpConfigService
{
    public const string EncryptedValuePlaceholder = "__DPAPI__";

    private readonly PortableStorageService _storage;
    private readonly ISecretStore? _secretStore;
    private readonly object _syncRoot = new();

    public McpConfigService(PortableStorageService storage, ISecretStore? secretStore = null)
    {
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _secretStore = secretStore;
    }

    public List<McpServerConfig> LoadServers()
    {
        lock (_syncRoot)
        {
            var rawServers = ReadRawServersFromDisk();
            if (_secretStore is null)
            {
                return rawServers;
            }

            var resolved = new List<McpServerConfig>(rawServers.Count);
            foreach (var server in rawServers)
            {
                var serverKey = SanitizeIdentifier(server.Name);
                var copy = new McpServerConfig
                {
                    Name = server.Name,
                    Type = server.Type,
                    Enabled = server.Enabled,
                    Command = server.Command,
                    Args = [.. server.Args],
                    Url = server.Url,
                    Tools = server.Tools is { Count: > 0 } ? [.. server.Tools] : ["*"],
                    Env = ResolveSecretDictionary(server.Env, k => DpapiSecretStore.GetMcpEnvSlot(serverKey, k)),
                    Headers = ResolveSecretDictionary(server.Headers, k => DpapiSecretStore.GetMcpHeaderSlot(serverKey, k))
                };
                resolved.Add(copy);
            }

            return resolved;
        }
    }

    public void SaveServers(IEnumerable<McpServerConfig> servers)
    {
        ArgumentNullException.ThrowIfNull(servers);

        lock (_syncRoot)
        {
            _storage.EnsureDirectories();
            var previousRaw = _secretStore is not null ? ReadRawServersFromDisk() : [];

            var incoming = servers
                .Where(static s => !string.IsNullOrWhiteSpace(s.Name))
                .ToList();

            var activeSecretSlots = new HashSet<string>(StringComparer.Ordinal);
            var diskModels = new List<McpServerConfig>(incoming.Count);

            foreach (var s in incoming)
            {
                var trimmedName = s.Name.Trim();
                var serverKey = SanitizeIdentifier(trimmedName);

                var persistedEnv = PersistSecretDictionary(
                    s.Env,
                    k => DpapiSecretStore.GetMcpEnvSlot(serverKey, k),
                    activeSecretSlots);

                var persistedHeaders = PersistSecretDictionary(
                    s.Headers,
                    k => DpapiSecretStore.GetMcpHeaderSlot(serverKey, k),
                    activeSecretSlots);

                diskModels.Add(new McpServerConfig
                {
                    Name = trimmedName,
                    Type = s.Type,
                    Enabled = s.Enabled,
                    Command = s.Command.Trim(),
                    Args = s.Args?.Where(static a => !string.IsNullOrWhiteSpace(a)).ToList() ?? [],
                    Url = s.Url.Trim(),
                    Env = persistedEnv,
                    Headers = persistedHeaders,
                    Tools = s.Tools is { Count: > 0 } ? [.. s.Tools] : ["*"]
                });
            }

            // Bersihkan slot DPAPI lama milik server/kunci yang sudah dihapus
            if (_secretStore is not null)
            {
                foreach (var old in previousRaw)
                {
                    var oldServerKey = SanitizeIdentifier(old.Name);
                    foreach (var key in old.Env.Keys)
                    {
                        var slot = DpapiSecretStore.GetMcpEnvSlot(oldServerKey, key);
                        if (!activeSecretSlots.Contains(slot))
                        {
                            _secretStore.RemoveSecret(slot);
                        }
                    }

                    foreach (var key in old.Headers.Keys)
                    {
                        var slot = DpapiSecretStore.GetMcpHeaderSlot(oldServerKey, key);
                        if (!activeSecretSlots.Contains(slot))
                        {
                            _secretStore.RemoveSecret(slot);
                        }
                    }
                }
            }

            var json = JsonSerializer.Serialize(diskModels, PortableStorageService.JsonOptions);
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
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
            else if (ch is '_' or '-' or ' ' or '.')
            {
                sb.Append('_');
            }
        }

        var result = sb.ToString().Trim('_');
        return string.IsNullOrWhiteSpace(result) ? "mcp" : result;
    }

    public static string BuildQualifiedToolName(string serverName, string toolName) =>
        $"mcp__{SanitizeIdentifier(serverName)}__{SanitizeIdentifier(toolName)}";

    private List<McpServerConfig> ReadRawServersFromDisk()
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

    private Dictionary<string, string> ResolveSecretDictionary(
        Dictionary<string, string>? source,
        Func<string, string> slotResolver)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (source is null)
        {
            return result;
        }

        foreach (var kv in source)
        {
            if (string.IsNullOrWhiteSpace(kv.Key))
            {
                continue;
            }

            var key = kv.Key.Trim();
            if (string.Equals(kv.Value, EncryptedValuePlaceholder, StringComparison.Ordinal))
            {
                var decrypted = _secretStore?.GetSecret(slotResolver(key));
                result[key] = decrypted ?? string.Empty;
            }
            else
            {
                // Kompatibilitas file konfigurasi lama sebelum migrasi DPAPI
                if (!string.IsNullOrWhiteSpace(kv.Value))
                {
                    SecretMasker.RegisterSecret(kv.Value);
                }
                result[key] = kv.Value;
            }
        }

        return result;
    }

    private Dictionary<string, string> PersistSecretDictionary(
        Dictionary<string, string>? source,
        Func<string, string> slotResolver,
        HashSet<string> activeSlots)
    {
        var diskMap = new Dictionary<string, string>(StringComparer.Ordinal);
        if (source is null)
        {
            return diskMap;
        }

        foreach (var kv in source)
        {
            if (string.IsNullOrWhiteSpace(kv.Key))
            {
                continue;
            }

            var key = kv.Key.Trim();
            var value = kv.Value ?? string.Empty;

            if (_secretStore is null)
            {
                diskMap[key] = value;
                continue;
            }

            var slot = slotResolver(key);
            if (string.IsNullOrWhiteSpace(value))
            {
                _secretStore.RemoveSecret(slot);
                diskMap[key] = string.Empty;
            }
            else
            {
                if (!string.Equals(value, EncryptedValuePlaceholder, StringComparison.Ordinal))
                {
                    _secretStore.SetSecret(slot, value);
                }

                activeSlots.Add(slot);
                diskMap[key] = EncryptedValuePlaceholder;
            }
        }

        return diskMap;
    }
}
