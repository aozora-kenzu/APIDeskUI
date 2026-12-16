using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using APIDeskUI.Core.Models;
using APIDeskUI.Core.Models.Agent;
using APIDeskUI.Core.Services.Abstractions;

namespace APIDeskUI.Core.Services.Mcp;

// Klien MCP transport stdio lokal (JSON-RPC 2.0 NDJSON via stdin/stdout: initialize, notifications/initialized, tools/list, tools/call)
public sealed class StdioMcpClient : IMcpRuntimeClient
{
    private const int DefaultTimeoutMs = 30_000;
    private readonly LogService? _logService;

    public StdioMcpClient(LogService? logService = null)
    {
        _logService = logService;
    }

    public async Task<IReadOnlyList<McpDiscoveredTool>> ListToolsAsync(
        McpServerConfig server,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(server);
        if (string.IsNullOrWhiteSpace(server.Command))
        {
            throw new InvalidOperationException($"MCP server '{server.Name}' has no command configured.");
        }

        return await RunSessionAsync(server, async (stdin, stdout, ct) =>
        {
            await SendInitializeAsync(stdin, stdout, ct).ConfigureAwait(false);
            var response = await SendRpcRequestAsync(stdin, stdout, id: 2, method: "tools/list", new JsonObject(), ct)
                .ConfigureAwait(false);

            return ParseToolsListResult(server, response);
        }, cancellationToken).ConfigureAwait(false);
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
            return await RunSessionAsync(server, async (stdin, stdout, ct) =>
            {
                await SendInitializeAsync(stdin, stdout, ct).ConfigureAwait(false);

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

                var response = await SendRpcRequestAsync(stdin, stdout, id: 2, method: "tools/call", callParams, ct)
                    .ConfigureAwait(false);

                return ParseToolCallResult(server.Name, originalToolName, response);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return ToolExecutionResult.Fail(
                $"MCP stdio error ({server.Name}/{originalToolName}): {SecretMasker.Mask(ex.Message)}",
                displayTitle: $"{server.Name}:{originalToolName}");
        }
    }

    // Metode internal agar protokol JSON-RPC stdio dapat diuji deterministik 100% offline dengan in-memory stream
    internal static async Task SendInitializeAsync(TextWriter stdin, TextReader stdout, CancellationToken ct)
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

        await SendRpcRequestAsync(stdin, stdout, id: 1, method: "initialize", initParams, ct).ConfigureAwait(false);

        var notif = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["method"] = "notifications/initialized"
        };
        await stdin.WriteLineAsync(notif.ToJsonString().AsMemory(), ct).ConfigureAwait(false);
        await stdin.FlushAsync(ct).ConfigureAwait(false);
    }

    internal static async Task<JsonElement> SendRpcRequestAsync(
        TextWriter stdin,
        TextReader stdout,
        int id,
        string method,
        JsonNode parameters,
        CancellationToken ct)
    {
        var reqObj = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method,
            ["params"] = parameters
        };

        await stdin.WriteLineAsync(reqObj.ToJsonString().AsMemory(), ct).ConfigureAwait(false);
        await stdin.FlushAsync(ct).ConfigureAwait(false);

        while (!ct.IsCancellationRequested)
        {
            var line = await stdout.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null)
            {
                throw new EndOfStreamException($"MCP stdio server closed stream before responding to '{method}'.");
            }

            var trimmed = line.Trim();
            if (string.IsNullOrEmpty(trimmed) || !trimmed.StartsWith('{'))
            {
                continue;
            }

            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                var root = doc.RootElement;

                if (!root.TryGetProperty("id", out var idEl))
                {
                    // Abaikan notifikasi server sebelum response id yang cocok
                    continue;
                }

                var matchesId = (idEl.ValueKind == JsonValueKind.Number && idEl.TryGetInt32(out var numId) && numId == id) ||
                                (idEl.ValueKind == JsonValueKind.String && idEl.GetString() == id.ToString());

                if (!matchesId)
                {
                    continue;
                }

                if (root.TryGetProperty("error", out var errEl))
                {
                    var errMsg = errEl.TryGetProperty("message", out var mEl) ? mEl.GetString() ?? errEl.ToString() : errEl.ToString();
                    throw new InvalidOperationException($"MCP RPC error: {errMsg}");
                }

                if (root.TryGetProperty("result", out var resEl))
                {
                    return resEl.Clone();
                }

                return JsonDocument.Parse("{}").RootElement.Clone();
            }
            catch (JsonException)
            {
                // Lewati baris non-JSON yang mungkin tercetak ke stdout oleh tool CLI
            }
        }

        throw new OperationCanceledException(ct);
    }

    internal static List<McpDiscoveredTool> ParseToolsListResult(McpServerConfig server, JsonElement resultEl)
    {
        var tools = new List<McpDiscoveredTool>();
        if (!resultEl.TryGetProperty("tools", out var toolsEl) || toolsEl.ValueKind != JsonValueKind.Array)
        {
            return tools;
        }

        var allowAll = server.Tools is null || server.Tools.Count == 0 ||
                       server.Tools.Any(static t => t == "*");
        var allowSet = new HashSet<string>(server.Tools ?? [], StringComparer.OrdinalIgnoreCase);

        foreach (var item in toolsEl.EnumerateArray())
        {
            var name = item.TryGetProperty("name", out var nEl) ? nEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            if (!allowAll && !allowSet.Contains(name))
            {
                continue;
            }

            var desc = item.TryGetProperty("description", out var dEl) ? dEl.GetString() ?? string.Empty : string.Empty;
            var schema = item.TryGetProperty("inputSchema", out var sEl) && sEl.ValueKind == JsonValueKind.Object
                ? sEl.GetRawText()
                : "{\"type\":\"object\",\"properties\":{}}";

            tools.Add(new McpDiscoveredTool
            {
                ServerName = server.Name,
                OriginalName = name.Trim(),
                QualifiedName = McpConfigService.BuildQualifiedToolName(server.Name, name),
                Description = string.IsNullOrWhiteSpace(desc) ? $"MCP tool '{name}' from server '{server.Name}'." : desc.Trim(),
                InputSchemaJson = schema
            });
        }

        return tools;
    }

    internal static ToolExecutionResult ParseToolCallResult(string serverName, string toolName, JsonElement resultEl)
    {
        var isError = resultEl.TryGetProperty("isError", out var errEl) && errEl.ValueKind == JsonValueKind.True;
        var text = ExtractMcpContent(resultEl);
        var masked = SecretMasker.Mask(text);
        var title = $"{serverName}:{toolName}";

        return isError
            ? ToolExecutionResult.Fail(string.IsNullOrWhiteSpace(masked) ? "MCP tool reported an error." : masked, masked, title)
            : ToolExecutionResult.Ok(string.IsNullOrWhiteSpace(masked) ? "(empty response)" : masked, title);
    }

    internal static string ExtractMcpContent(JsonElement resultEl)
    {
        if (resultEl.TryGetProperty("content", out var contentEl) && contentEl.ValueKind == JsonValueKind.Array)
        {
            var parts = new List<string>();
            foreach (var item in contentEl.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object &&
                    item.TryGetProperty("text", out var tEl) &&
                    tEl.ValueKind == JsonValueKind.String)
                {
                    parts.Add(tEl.GetString() ?? string.Empty);
                }
                else
                {
                    parts.Add(item.GetRawText());
                }
            }
            return string.Join(Environment.NewLine, parts);
        }

        return resultEl.GetRawText();
    }

    private async Task<T> RunSessionAsync<T>(
        McpServerConfig server,
        Func<StreamWriter, StreamReader, CancellationToken, Task<T>> action,
        CancellationToken cancellationToken)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = server.Command,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            }
        };

        foreach (var arg in server.Args)
        {
            process.StartInfo.ArgumentList.Add(arg);
        }

        foreach (var kv in server.Env)
        {
            if (!string.IsNullOrWhiteSpace(kv.Key))
            {
                process.StartInfo.Environment[kv.Key] = kv.Value;
            }
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(DefaultTimeoutMs);

        process.Start();
        _ = Task.Run(async () =>
        {
            try
            {
                var err = await process.StandardError.ReadToEndAsync().ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(err))
                {
                    _logService?.Debug("MCP", $"[{server.Name}] {SecretMasker.Mask(err.Trim())}");
                }
            }
            catch { }
        }, CancellationToken.None);

        try
        {
            return await action(process.StandardInput, process.StandardOutput, timeoutCts.Token).ConfigureAwait(false);
        }
        finally
        {
            try { process.StandardInput.Close(); } catch { }
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch { }
        }
    }
}
