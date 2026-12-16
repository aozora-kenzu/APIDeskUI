namespace APIDeskUI.Core.Models;

// Tipe transport server MCP yang didukung (stdio lokal atau HTTP/SSE)
public enum McpServerType
{
    LocalStdio = 0,
    Http = 1,
    Sse = 2
}

// Definisi satu MCP server untuk data/mcp-servers.json
public sealed class McpServerConfig
{
    public string Name { get; set; } = string.Empty;
    public McpServerType Type { get; set; } = McpServerType.LocalStdio;
    public bool Enabled { get; set; } = true;

    // Untuk tipe LocalStdio
    public string Command { get; set; } = string.Empty;
    public List<string> Args { get; set; } = [];

    // Untuk tipe Http / Sse
    public string Url { get; set; } = string.Empty;

    // Environment variables atau headers tambahan
    public Dictionary<string, string> Env { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> Headers { get; set; } = new(StringComparer.Ordinal);

    // Filter nama tool khusus server MCP ini (opsional, default "*" = semua tool)
    public List<string> Tools { get; set; } = ["*"];
}
