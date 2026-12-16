using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using APIDeskUI.Core.Models;
using APIDeskUI.Core.Models.Agent;
using APIDeskUI.Core.Services.Abstractions;
using APIDeskUI.Core.Services.Providers;

namespace APIDeskUI.Core.Services.Mcp;

// Klien MCP transport Streamable HTTP / SSE untuk server MCP remote (JSON-RPC 2.0 via POST dengan respons JSON atau text/event-stream)
public sealed class HttpSseMcpClient : IMcpRuntimeClient
{
    private readonly HttpClient _httpClient;

    public HttpSseMcpClient(HttpClient httpClient)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    public async Task<IReadOnlyList<McpDiscoveredTool>> ListToolsAsync(
        McpServerConfig server,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(server);
        if (string.IsNullOrWhiteSpace(server.Url))
        {
            throw new InvalidOperationException($"MCP server '{server.Name}' has no URL configured.");
        }

        var sessionId = await InitializeIfSupportedAsync(server, cancellationToken).ConfigureAwait(false);
        var result = await PostRpcAsync(server, id: 2, method: "tools/list", new JsonObject(), sessionId, cancellationToken)
            .ConfigureAwait(false);

        return StdioMcpClient.ParseToolsListResult(server, result);
    }

    public async Task<ToolExecutionResult> CallToolAsync(
        McpServerConfig server,
        string originalToolName,
        string argumentsJson,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(server);

        try
        {
            var sessionId = await InitializeIfSupportedAsync(server, cancellationToken).ConfigureAwait(false);

            JsonNode argsNode;
            try
            {
                argsNode = JsonNode.Parse(string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson)
                    ?? new JsonObject();
            }
            catch
            {
                argsNode = new JsonObject();
            }

            var callParams = new JsonObject
            {
                ["name"] = originalToolName,
                ["arguments"] = argsNode
            };

            var result = await PostRpcAsync(server, id: 3, method: "tools/call", callParams, sessionId, cancellationToken)
                .ConfigureAwait(false);

            return StdioMcpClient.ParseToolCallResult(server.Name, originalToolName, result);
        }
        catch (Exception ex)
        {
            return ToolExecutionResult.Fail(
                $"MCP HTTP/SSE error ({server.Name}/{originalToolName}): {SecretMasker.Mask(ex.Message)}",
                displayTitle: $"{server.Name}:{originalToolName}");
        }
    }

    private async Task<string?> InitializeIfSupportedAsync(McpServerConfig server, CancellationToken cancellationToken)
    {
        try
        {
            var initParams = new JsonObject
            {
                ["protocolVersion"] = "2024-11-05",
                ["capabilities"] = new JsonObject(),
                ["clientInfo"] = new JsonObject
                {
                    ["name"] = "APIDeskUI",
                    ["version"] = AppVersionInfo.CurrentVersion
                }
            };

            var (_, sessionId) = await PostRpcRawAsync(server, id: 1, method: "initialize", initParams, sessionId: null, cancellationToken)
                .ConfigureAwait(false);
            return sessionId;
        }
        catch
        {
            // Beberapa server MCP stateless tidak mewajibkan initialize sebelum tools/list
            return null;
        }
    }

    private async Task<JsonElement> PostRpcAsync(
        McpServerConfig server,
        int id,
        string method,
        JsonNode parameters,
        string? sessionId,
        CancellationToken cancellationToken)
    {
        var (result, _) = await PostRpcRawAsync(server, id, method, parameters, sessionId, cancellationToken)
            .ConfigureAwait(false);
        return result;
    }

    private async Task<(JsonElement Result, string? SessionId)> PostRpcRawAsync(
        McpServerConfig server,
        int id,
        string method,
        JsonNode parameters,
        string? sessionId,
        CancellationToken cancellationToken)
    {
        var rpc = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method,
            ["params"] = parameters
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, server.Url.Trim())
        {
            Content = new StringContent(rpc.ToJsonString(), Encoding.UTF8, "application/json")
        };
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            req.Headers.TryAddWithoutValidation("Mcp-Session-Id", sessionId);
        }

        foreach (var kv in server.Headers)
        {
            if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
            {
                req.Headers.TryAddWithoutValidation(kv.Key.Trim(), kv.Value.Trim());
            }
        }

        using var resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        if (!resp.IsSuccessStatusCode)
        {
            var errBody = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw new HttpRequestException($"HTTP {(int)resp.StatusCode}: {SecretMasker.Mask(errBody)}");
        }

        var returnedSessionId = resp.Headers.TryGetValues("Mcp-Session-Id", out var vals)
            ? vals.FirstOrDefault()
            : sessionId;

        var mediaType = resp.Content.Headers.ContentType?.MediaType ?? string.Empty;
        await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);

        if (mediaType.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase))
        {
            await foreach (var ev in SseStreamReader.ReadEventsAsync(stream, cancellationToken).ConfigureAwait(false))
            {
                var trimmed = ev.Data.Trim();
                if (string.IsNullOrEmpty(trimmed) || !trimmed.StartsWith('{'))
                {
                    continue;
                }

                using var doc = JsonDocument.Parse(trimmed);
                var root = doc.RootElement;
                if (root.TryGetProperty("error", out var errEl))
                {
                    var msg = errEl.TryGetProperty("message", out var mEl) ? mEl.GetString() ?? errEl.ToString() : errEl.ToString();
                    throw new InvalidOperationException($"MCP SSE RPC error: {msg}");
                }
                if (root.TryGetProperty("result", out var resEl))
                {
                    return (resEl.Clone(), returnedSessionId);
                }
            }

            throw new InvalidOperationException($"MCP SSE response for '{method}' did not contain a JSON-RPC result.");
        }

        using var jsonDoc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        var jsonRoot = jsonDoc.RootElement;
        if (jsonRoot.TryGetProperty("error", out var jsonErr))
        {
            var msg = jsonErr.TryGetProperty("message", out var mEl) ? mEl.GetString() ?? jsonErr.ToString() : jsonErr.ToString();
            throw new InvalidOperationException($"MCP HTTP RPC error: {msg}");
        }

        var resultEl = jsonRoot.TryGetProperty("result", out var rEl)
            ? rEl.Clone()
            : JsonDocument.Parse("{}").RootElement.Clone();

        return (resultEl, returnedSessionId);
    }
}
