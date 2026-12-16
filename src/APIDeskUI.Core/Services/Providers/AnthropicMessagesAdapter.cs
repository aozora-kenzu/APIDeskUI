using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using APIDeskUI.Core.Models.Providers;
using APIDeskUI.Core.Models.Usage;
using APIDeskUI.Core.Services.Abstractions;

namespace APIDeskUI.Core.Services.Providers;

// Adapter untuk Anthropic Messages API (/v1/messages & /v1/models) dengan dukungan Extended Thinking & Tool Use
public sealed class AnthropicMessagesAdapter : ILlmProviderAdapter
{
    private const string DefaultAnthropicVersion = "2023-06-01";
    private readonly HttpClient _httpClient;

    public AnthropicMessagesAdapter(HttpClient httpClient)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    public ApiProtocol Protocol => ApiProtocol.AnthropicMessages;

    public async IAsyncEnumerable<LlmStreamEvent> StreamChatAsync(
        LlmRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var endpoint = BuildUrl(request.Profile.GetNormalizedBaseUrl(), "messages");
        var payloadJson = BuildMessagesPayload(request);

        using var httpReq = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(payloadJson, Encoding.UTF8, "application/json")
        };
        ApplyAuthAndHeaders(httpReq, request.ApiKey, request.ResolvedHeaders);

        using var response = await _httpClient.SendAsync(httpReq, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            var errBody = await ReadErrorSummaryAsync(response, cancellationToken).ConfigureAwait(false);
            yield return LlmStreamEvent.Error($"HTTP {(int)response.StatusCode}: {errBody}");
            yield break;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);

        var usage = new TokenUsageRecord();
        var blockIndexToToolIndex = new Dictionary<int, (int ToolIdx, string Id)>();
        var nextToolIdx = 0;
        string? stopReason = null;

        await foreach (var sse in SseStreamReader.ReadEventsAsync(stream, cancellationToken).ConfigureAwait(false))
        {
            var data = sse.Data.Trim();
            if (string.IsNullOrEmpty(data))
            {
                continue;
            }

            using var doc = TryParseJson(data);
            if (doc is null)
            {
                continue;
            }

            var root = doc.RootElement;
            var eventType = sse.EventType ?? (root.TryGetProperty("type", out var tEl) ? tEl.GetString() : null);

            switch (eventType)
            {
                case "error":
                    var msg = root.TryGetProperty("error", out var errEl) && errEl.TryGetProperty("message", out var mEl)
                        ? mEl.GetString() ?? "Anthropic stream error"
                        : "Anthropic stream error";
                    yield return LlmStreamEvent.Error(SecretMasker.Mask(msg));
                    yield break;

                case "message_start":
                    if (root.TryGetProperty("message", out var msgObj) &&
                        msgObj.TryGetProperty("usage", out var startUsage) &&
                        startUsage.ValueKind == JsonValueKind.Object)
                    {
                        var baseIn = GetLong(startUsage, "input_tokens");
                        var cacheRead = GetLong(startUsage, "cache_read_input_tokens");
                        var cacheCreate = GetLong(startUsage, "cache_creation_input_tokens");
                        usage.InputTokens = baseIn + cacheRead + cacheCreate;
                        usage.CachedInputTokens = cacheRead;
                        usage.OutputTokens = GetLong(startUsage, "output_tokens");
                        yield return LlmStreamEvent.UsageUpdate(usage.Clone());
                    }
                    break;

                case "content_block_start":
                    if (root.TryGetProperty("content_block", out var blockEl) && blockEl.ValueKind == JsonValueKind.Object)
                    {
                        var blockType = blockEl.TryGetProperty("type", out var btEl) ? btEl.GetString() : null;
                        var blockIndex = root.TryGetProperty("index", out var biEl) && biEl.TryGetInt32(out var idx) ? idx : 0;

                        if (string.Equals(blockType, "tool_use", StringComparison.OrdinalIgnoreCase))
                        {
                            var toolId = blockEl.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? $"toolu_{nextToolIdx}" : $"toolu_{nextToolIdx}";
                            var toolName = blockEl.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? string.Empty : string.Empty;
                            var assignedIdx = nextToolIdx++;
                            blockIndexToToolIndex[blockIndex] = (assignedIdx, toolId);
                            yield return LlmStreamEvent.ToolCallStart(assignedIdx, toolId, toolName);
                        }
                    }
                    break;

                case "content_block_delta":
                    if (root.TryGetProperty("delta", out var deltaEl) && deltaEl.ValueKind == JsonValueKind.Object)
                    {
                        var deltaType = deltaEl.TryGetProperty("type", out var dtEl) ? dtEl.GetString() : null;
                        var blockIndex = root.TryGetProperty("index", out var biEl) && biEl.TryGetInt32(out var idx) ? idx : 0;

                        if (string.Equals(deltaType, "text_delta", StringComparison.OrdinalIgnoreCase) &&
                            deltaEl.TryGetProperty("text", out var textEl))
                        {
                            var text = textEl.GetString();
                            if (!string.IsNullOrEmpty(text))
                            {
                                yield return LlmStreamEvent.TextDelta(text);
                            }
                        }
                        else if (string.Equals(deltaType, "thinking_delta", StringComparison.OrdinalIgnoreCase) &&
                                 deltaEl.TryGetProperty("thinking", out var thinkEl))
                        {
                            var thought = thinkEl.GetString();
                            if (!string.IsNullOrEmpty(thought))
                            {
                                yield return LlmStreamEvent.ThoughtDelta(thought);
                            }
                        }
                        else if (string.Equals(deltaType, "input_json_delta", StringComparison.OrdinalIgnoreCase) &&
                                 deltaEl.TryGetProperty("partial_json", out var partialEl) &&
                                 blockIndexToToolIndex.TryGetValue(blockIndex, out var toolRef))
                        {
                            var partial = partialEl.GetString();
                            if (!string.IsNullOrEmpty(partial))
                            {
                                yield return LlmStreamEvent.ToolCallArgsDelta(toolRef.ToolIdx, partial, toolRef.Id);
                            }
                        }
                    }
                    break;

                case "message_delta":
                    if (root.TryGetProperty("delta", out var mDelta) &&
                        mDelta.TryGetProperty("stop_reason", out var srEl) &&
                        srEl.ValueKind == JsonValueKind.String)
                    {
                        stopReason = srEl.GetString();
                    }

                    if (root.TryGetProperty("usage", out var endUsage) && endUsage.ValueKind == JsonValueKind.Object)
                    {
                        var outTokens = GetLong(endUsage, "output_tokens");
                        if (outTokens > 0)
                        {
                            usage.OutputTokens = outTokens;
                            yield return LlmStreamEvent.UsageUpdate(usage.Clone());
                        }
                    }
                    break;

                case "message_stop":
                    yield return LlmStreamEvent.Completed(stopReason ?? "end_turn");
                    yield break;
            }
        }

        yield return LlmStreamEvent.Completed(stopReason ?? "end_turn");
    }

    public async Task<IReadOnlyList<ModelDescriptor>> FetchModelsAsync(
        ProviderProfile profile,
        string? apiKey,
        IReadOnlyDictionary<string, string> resolvedHeaders,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var endpoint = BuildUrl(profile.GetNormalizedBaseUrl(), "models");
        using var req = new HttpRequestMessage(HttpMethod.Get, endpoint);
        ApplyAuthAndHeaders(req, apiKey, resolvedHeaders);

        using var resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        if (!resp.IsSuccessStatusCode)
        {
            var err = await ReadErrorSummaryAsync(resp, cancellationToken).ConfigureAwait(false);
            throw new HttpRequestException($"Failed to fetch Anthropic models (HTTP {(int)resp.StatusCode}): {err}");
        }

        await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);

        var list = new List<ModelDescriptor>();
        if (doc.RootElement.TryGetProperty("data", out var dataEl) && dataEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in dataEl.EnumerateArray())
            {
                var id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(id))
                {
                    continue;
                }

                var display = item.TryGetProperty("display_name", out var dnEl) ? dnEl.GetString() ?? id : id;
                list.Add(new ModelDescriptor
                {
                    Id = id.Trim(),
                    DisplayName = display.Trim(),
                    ContextWindow = 200000,
                    SupportsTools = true,
                    SupportsVision = true,
                    IsManual = false
                });
            }
        }

        return list.OrderBy(static m => m.Id, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<ProviderConnectionTestResult> TestConnectionAsync(
        ProviderProfile profile,
        string? apiKey,
        IReadOnlyDictionary<string, string> resolvedHeaders,
        CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var models = await FetchModelsAsync(profile, apiKey, resolvedHeaders, cancellationToken).ConfigureAwait(false);
            sw.Stop();
            return new ProviderConnectionTestResult
            {
                Success = true,
                StatusCode = 200,
                LatencyMs = sw.ElapsedMilliseconds,
                ModelCount = models.Count,
                Message = $"Anthropic endpoint connected ({models.Count} models in {sw.ElapsedMilliseconds} ms)."
            };
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new ProviderConnectionTestResult
            {
                Success = false,
                LatencyMs = sw.ElapsedMilliseconds,
                Message = SecretMasker.Mask(ex.Message)
            };
        }
    }

    internal static string BuildMessagesPayload(LlmRequest request)
    {
        var p = request.Parameters;
        var maxTokens = Math.Max(256, p.MaxOutputTokens);

        var root = new JsonObject
        {
            ["model"] = request.ModelId,
            ["max_tokens"] = maxTokens,
            ["stream"] = true
        };

        if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
        {
            root["system"] = request.SystemPrompt;
        }

        if (p.ReasoningEffort != ReasoningEffortLevel.Off)
        {
            var budget = p.ReasoningEffort switch
            {
                ReasoningEffortLevel.Low => 1024,
                ReasoningEffortLevel.Medium => 4096,
                ReasoningEffortLevel.High => 8192,
                _ => 2048
            };
            if (maxTokens <= budget)
            {
                root["max_tokens"] = budget + 2048;
            }

            root["thinking"] = new JsonObject
            {
                ["type"] = "enabled",
                ["budget_tokens"] = budget
            };
        }
        else
        {
            root["temperature"] = Math.Clamp(p.Temperature, 0.0, 1.0);
            if (p.TopP is > 0.0 and < 1.0)
            {
                root["top_p"] = p.TopP;
            }
        }

        var messagesArray = new JsonArray();
        foreach (var msg in request.Messages)
        {
            if (string.Equals(msg.Role, "tool", StringComparison.OrdinalIgnoreCase))
            {
                var toolResultBlock = new JsonObject
                {
                    ["type"] = "tool_result",
                    ["tool_use_id"] = msg.ToolCallId ?? string.Empty,
                    ["content"] = msg.Content
                };
                if (msg.IsToolError)
                {
                    toolResultBlock["is_error"] = true;
                }

                // Gabungkan tool_result berurutan ke satu pesan user sesuai aturan Anthropic
                if (messagesArray.Count > 0 &&
                    messagesArray[^1] is JsonObject prevObj &&
                    string.Equals(prevObj["role"]?.GetValue<string>(), "user", StringComparison.Ordinal) &&
                    prevObj["content"] is JsonArray prevBlocks &&
                    prevBlocks.Any(static b => b is JsonObject bo && bo["type"]?.GetValue<string>() == "tool_result"))
                {
                    prevBlocks.Add(toolResultBlock);
                }
                else
                {
                    messagesArray.Add(new JsonObject
                    {
                        ["role"] = "user",
                        ["content"] = new JsonArray { toolResultBlock }
                    });
                }

                continue;
            }

            if (string.Equals(msg.Role, "assistant", StringComparison.OrdinalIgnoreCase))
            {
                var blocks = new JsonArray();
                if (!string.IsNullOrEmpty(msg.Content))
                {
                    blocks.Add(new JsonObject { ["type"] = "text", ["text"] = msg.Content });
                }

                foreach (var tc in msg.ToolCalls)
                {
                    JsonNode inputNode;
                    try
                    {
                        inputNode = JsonNode.Parse(string.IsNullOrWhiteSpace(tc.ArgumentsJson) ? "{}" : tc.ArgumentsJson)
                            ?? new JsonObject();
                    }
                    catch
                    {
                        inputNode = new JsonObject();
                    }

                    blocks.Add(new JsonObject
                    {
                        ["type"] = "tool_use",
                        ["id"] = tc.Id,
                        ["name"] = tc.Name,
                        ["input"] = inputNode
                    });
                }

                messagesArray.Add(new JsonObject
                {
                    ["role"] = "assistant",
                    ["content"] = blocks
                });
                continue;
            }

            // Pesan user (teks + lampiran gambar / teks)
            var userBlocks = new JsonArray();
            if (!string.IsNullOrWhiteSpace(msg.Content))
            {
                userBlocks.Add(new JsonObject { ["type"] = "text", ["text"] = msg.Content });
            }

            foreach (var att in msg.Attachments)
            {
                if (att.IsImage && !string.IsNullOrWhiteSpace(att.Base64Data))
                {
                    userBlocks.Add(new JsonObject
                    {
                        ["type"] = "image",
                        ["source"] = new JsonObject
                        {
                            ["type"] = "base64",
                            ["media_type"] = att.MimeType,
                            ["data"] = att.Base64Data
                        }
                    });
                }
                else if (!string.IsNullOrWhiteSpace(att.TextExcerpt))
                {
                    userBlocks.Add(new JsonObject
                    {
                        ["type"] = "text",
                        ["text"] = $"[Attached file: {att.FileName}]\n{att.TextExcerpt}"
                    });
                }
            }

            messagesArray.Add(new JsonObject
            {
                ["role"] = "user",
                ["content"] = userBlocks
            });
        }

        root["messages"] = messagesArray;

        if (request.Tools.Count > 0)
        {
            var toolsArray = new JsonArray();
            foreach (var tool in request.Tools)
            {
                JsonNode schemaNode;
                try
                {
                    schemaNode = JsonNode.Parse(tool.ParametersSchemaJson) ?? new JsonObject { ["type"] = "object" };
                }
                catch
                {
                    schemaNode = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() };
                }

                toolsArray.Add(new JsonObject
                {
                    ["name"] = tool.Name,
                    ["description"] = tool.Description,
                    ["input_schema"] = schemaNode
                });
            }
            root["tools"] = toolsArray;
        }

        return root.ToJsonString();
    }

    private static void ApplyAuthAndHeaders(
        HttpRequestMessage request,
        string? apiKey,
        IReadOnlyDictionary<string, string> resolvedHeaders)
    {
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            request.Headers.TryAddWithoutValidation("x-api-key", apiKey.Trim());
        }

        var hasVersion = resolvedHeaders.ContainsKey("anthropic-version");
        if (!hasVersion)
        {
            request.Headers.TryAddWithoutValidation("anthropic-version", DefaultAnthropicVersion);
        }

        foreach (var kv in resolvedHeaders)
        {
            if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
            {
                request.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
            }
        }
    }

    private static string BuildUrl(string baseUrl, string segment)
    {
        var clean = string.IsNullOrWhiteSpace(baseUrl) ? "https://api.anthropic.com/v1" : baseUrl.Trim().TrimEnd('/');
        return clean.EndsWith("/" + segment, StringComparison.OrdinalIgnoreCase) ? clean : $"{clean}/{segment}";
    }

    private static async Task<string> ReadErrorSummaryAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var raw = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var doc = TryParseJson(raw);
            if (doc is not null && doc.RootElement.TryGetProperty("error", out var errEl) &&
                errEl.TryGetProperty("message", out var msgEl))
            {
                return SecretMasker.Mask(msgEl.GetString() ?? raw);
            }
            return SecretMasker.Mask(raw.Length > 320 ? raw[..320] + "..." : raw);
        }
        catch
        {
            return response.ReasonPhrase ?? "Request failed";
        }
    }

    private static JsonDocument? TryParseJson(string raw)
    {
        try { return JsonDocument.Parse(raw); }
        catch { return null; }
    }

    private static long GetLong(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var p) && p.TryGetInt64(out var val) ? Math.Max(0, val) : 0;
}
