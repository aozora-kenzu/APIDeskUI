using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using APIDeskUI.Core.Models.Providers;
using APIDeskUI.Core.Models.Usage;
using APIDeskUI.Core.Services.Abstractions;

namespace APIDeskUI.Core.Services.Providers;

// Adapter untuk Google Gemini API (:streamGenerateContent?alt=sse & /models) dengan header x-goog-api-key (zero query key)
public sealed class GeminiApiAdapter : ILlmProviderAdapter
{
    private readonly HttpClient _httpClient;

    public GeminiApiAdapter(HttpClient httpClient)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    public ApiProtocol Protocol => ApiProtocol.GoogleGemini;

    public async IAsyncEnumerable<LlmStreamEvent> StreamChatAsync(
        LlmRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var normalizedModel = NormalizeModelPath(request.ModelId);
        var baseUrl = NormalizeBaseUrl(request.Profile.GetNormalizedBaseUrl());
        var endpoint = $"{baseUrl}/{normalizedModel}:streamGenerateContent?alt=sse";
        var payloadJson = BuildGenerateContentPayload(request);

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
        var nextToolIdx = 0;
        string? finishReason = null;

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

            if (root.TryGetProperty("error", out var errEl))
            {
                var msg = errEl.TryGetProperty("message", out var mEl) ? mEl.GetString() ?? errEl.ToString() : errEl.ToString();
                yield return LlmStreamEvent.Error(SecretMasker.Mask(msg));
                yield break;
            }

            if (root.TryGetProperty("usageMetadata", out var usageEl) && usageEl.ValueKind == JsonValueKind.Object)
            {
                var input = GetLong(usageEl, "promptTokenCount");
                var output = GetLong(usageEl, "candidatesTokenCount");
                var thoughts = GetLong(usageEl, "thoughtsTokenCount");
                var cached = GetLong(usageEl, "cachedContentTokenCount");

                if (input > 0 || output > 0 || thoughts > 0)
                {
                    yield return LlmStreamEvent.UsageUpdate(new TokenUsageRecord
                    {
                        InputTokens = input,
                        OutputTokens = output + thoughts,
                        CachedInputTokens = cached,
                        ReasoningTokens = thoughts
                    });
                }
            }

            if (!root.TryGetProperty("candidates", out var candidatesEl) || candidatesEl.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var cand in candidatesEl.EnumerateArray())
            {
                if (cand.TryGetProperty("finishReason", out var frEl) && frEl.ValueKind == JsonValueKind.String)
                {
                    finishReason = frEl.GetString();
                }

                if (!cand.TryGetProperty("content", out var contentEl) ||
                    !contentEl.TryGetProperty("parts", out var partsEl) ||
                    partsEl.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var part in partsEl.EnumerateArray())
                {
                    if (part.TryGetProperty("functionCall", out var fcEl) && fcEl.ValueKind == JsonValueKind.Object)
                    {
                        var fnName = fcEl.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? string.Empty : string.Empty;
                        var argsJson = fcEl.TryGetProperty("args", out var argsEl) ? argsEl.GetRawText() : "{}";
                        var callId = $"gemini_call_{nextToolIdx}_{Guid.NewGuid():N}";
                        var idx = nextToolIdx++;

                        yield return LlmStreamEvent.ToolCallStart(idx, callId, fnName);
                        yield return LlmStreamEvent.ToolCallArgsDelta(idx, argsJson, callId);
                        continue;
                    }

                    if (part.TryGetProperty("text", out var textEl) && textEl.ValueKind == JsonValueKind.String)
                    {
                        var text = textEl.GetString();
                        if (string.IsNullOrEmpty(text))
                        {
                            continue;
                        }

                        var isThought = part.TryGetProperty("thought", out var thoughtEl) &&
                                        thoughtEl.ValueKind == JsonValueKind.True;

                        yield return isThought
                            ? LlmStreamEvent.ThoughtDelta(text)
                            : LlmStreamEvent.TextDelta(text);
                    }
                }
            }
        }

        yield return LlmStreamEvent.Completed(finishReason ?? "STOP");
    }

    public async Task<IReadOnlyList<ModelDescriptor>> FetchModelsAsync(
        ProviderProfile profile,
        string? apiKey,
        IReadOnlyDictionary<string, string> resolvedHeaders,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var endpoint = $"{NormalizeBaseUrl(profile.GetNormalizedBaseUrl())}/models";
        using var req = new HttpRequestMessage(HttpMethod.Get, endpoint);
        ApplyAuthAndHeaders(req, apiKey, resolvedHeaders);

        using var resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        if (!resp.IsSuccessStatusCode)
        {
            var err = await ReadErrorSummaryAsync(resp, cancellationToken).ConfigureAwait(false);
            throw new HttpRequestException($"Failed to fetch Gemini models (HTTP {(int)resp.StatusCode}): {err}");
        }

        await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);

        var models = new List<ModelDescriptor>();
        if (doc.RootElement.TryGetProperty("models", out var modelsEl) && modelsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in modelsEl.EnumerateArray())
            {
                var rawName = item.TryGetProperty("name", out var nEl) ? nEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(rawName))
                {
                    continue;
                }

                // Filter hanya model yang mendukung generateContent jika metadata tersedia
                if (item.TryGetProperty("supportedGenerationMethods", out var methodsEl) &&
                    methodsEl.ValueKind == JsonValueKind.Array)
                {
                    var supportsGenerate = methodsEl.EnumerateArray()
                        .Any(static m => string.Equals(m.GetString(), "generateContent", StringComparison.OrdinalIgnoreCase));
                    if (!supportsGenerate)
                    {
                        continue;
                    }
                }

                var cleanId = rawName.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
                    ? rawName["models/".Length..]
                    : rawName;

                var displayName = item.TryGetProperty("displayName", out var dEl) ? dEl.GetString() ?? cleanId : cleanId;
                var ctx = item.TryGetProperty("inputTokenLimit", out var limEl) && limEl.TryGetInt32(out var lim) && lim > 0
                    ? lim
                    : 1000000;

                models.Add(new ModelDescriptor
                {
                    Id = cleanId.Trim(),
                    DisplayName = displayName.Trim(),
                    ContextWindow = ctx,
                    SupportsTools = true,
                    SupportsVision = true,
                    IsManual = false
                });
            }
        }

        return models.OrderBy(static m => m.Id, StringComparer.OrdinalIgnoreCase).ToList();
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
                Message = $"Gemini endpoint connected ({models.Count} models in {sw.ElapsedMilliseconds} ms)."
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

    internal static string BuildGenerateContentPayload(LlmRequest request)
    {
        var root = new JsonObject();

        if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
        {
            root["systemInstruction"] = new JsonObject
            {
                ["parts"] = new JsonArray
                {
                    new JsonObject { ["text"] = request.SystemPrompt }
                }
            };
        }

        var contents = new JsonArray();
        foreach (var msg in request.Messages)
        {
            if (string.Equals(msg.Role, "tool", StringComparison.OrdinalIgnoreCase))
            {
                var responsePart = new JsonObject
                {
                    ["functionResponse"] = new JsonObject
                    {
                        ["name"] = string.IsNullOrWhiteSpace(msg.ToolName) ? "tool" : msg.ToolName,
                        ["response"] = new JsonObject
                        {
                            ["result"] = msg.Content,
                            ["isError"] = msg.IsToolError
                        }
                    }
                };

                contents.Add(new JsonObject
                {
                    ["role"] = "user",
                    ["parts"] = new JsonArray { responsePart }
                });
                continue;
            }

            var geminiRole = string.Equals(msg.Role, "assistant", StringComparison.OrdinalIgnoreCase) ? "model" : "user";
            var parts = new JsonArray();

            if (!string.IsNullOrEmpty(msg.Content))
            {
                parts.Add(new JsonObject { ["text"] = msg.Content });
            }

            foreach (var att in msg.Attachments)
            {
                if (att.IsImage && !string.IsNullOrWhiteSpace(att.Base64Data))
                {
                    parts.Add(new JsonObject
                    {
                        ["inlineData"] = new JsonObject
                        {
                            ["mimeType"] = att.MimeType,
                            ["data"] = att.Base64Data
                        }
                    });
                }
                else if (!string.IsNullOrWhiteSpace(att.TextExcerpt))
                {
                    parts.Add(new JsonObject
                    {
                        ["text"] = $"[Attached file: {att.FileName}]\n{att.TextExcerpt}"
                    });
                }
            }

            foreach (var tc in msg.ToolCalls)
            {
                JsonNode argsNode;
                try
                {
                    argsNode = JsonNode.Parse(string.IsNullOrWhiteSpace(tc.ArgumentsJson) ? "{}" : tc.ArgumentsJson)
                        ?? new JsonObject();
                }
                catch
                {
                    argsNode = new JsonObject();
                }

                parts.Add(new JsonObject
                {
                    ["functionCall"] = new JsonObject
                    {
                        ["name"] = tc.Name,
                        ["args"] = argsNode
                    }
                });
            }

            if (parts.Count == 0)
            {
                parts.Add(new JsonObject { ["text"] = string.Empty });
            }

            contents.Add(new JsonObject
            {
                ["role"] = geminiRole,
                ["parts"] = parts
            });
        }

        root["contents"] = contents;

        var p = request.Parameters;
        var genConfig = new JsonObject
        {
            ["temperature"] = Math.Clamp(p.Temperature, 0.0, 2.0)
        };
        if (p.MaxOutputTokens > 0)
        {
            genConfig["maxOutputTokens"] = p.MaxOutputTokens;
        }
        if (p.TopP is > 0.0 and < 1.0)
        {
            genConfig["topP"] = p.TopP;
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
            genConfig["thinkingConfig"] = new JsonObject
            {
                ["thinkingBudget"] = budget,
                ["includeThoughts"] = true
            };
        }

        root["generationConfig"] = genConfig;

        if (request.Tools.Count > 0)
        {
            var declarations = new JsonArray();
            foreach (var tool in request.Tools)
            {
                JsonNode schemaNode;
                try
                {
                    schemaNode = SanitizeSchemaForGemini(JsonNode.Parse(tool.ParametersSchemaJson) ?? new JsonObject { ["type"] = "object" });
                }
                catch
                {
                    schemaNode = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() };
                }

                declarations.Add(new JsonObject
                {
                    ["name"] = tool.Name,
                    ["description"] = tool.Description,
                    ["parameters"] = schemaNode
                });
            }

            root["tools"] = new JsonArray
            {
                new JsonObject { ["functionDeclarations"] = declarations }
            };
        }

        return root.ToJsonString();
    }

    private static JsonNode SanitizeSchemaForGemini(JsonNode node)
    {
        if (node is JsonObject obj)
        {
            // Gemini menolak field JSON Schema standar tertentu seperti $schema & additionalProperties
            obj.Remove("$schema");
            obj.Remove("additionalProperties");
            obj.Remove("$id");

            foreach (var kv in obj.ToList())
            {
                if (kv.Value is not null)
                {
                    SanitizeSchemaForGemini(kv.Value);
                }
            }
        }
        else if (node is JsonArray arr)
        {
            foreach (var item in arr)
            {
                if (item is not null)
                {
                    SanitizeSchemaForGemini(item);
                }
            }
        }

        return node;
    }

    private static void ApplyAuthAndHeaders(
        HttpRequestMessage request,
        string? apiKey,
        IReadOnlyDictionary<string, string> resolvedHeaders)
    {
        // Wajib kirim API key melalui header x-goog-api-key, BUKAN query string
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            request.Headers.TryAddWithoutValidation("x-goog-api-key", apiKey.Trim());
        }

        foreach (var kv in resolvedHeaders)
        {
            if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
            {
                request.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
            }
        }
    }

    private static string NormalizeBaseUrl(string baseUrl) =>
        string.IsNullOrWhiteSpace(baseUrl)
            ? "https://generativelanguage.googleapis.com/v1beta"
            : baseUrl.Trim().TrimEnd('/');

    private static string NormalizeModelPath(string modelId)
    {
        var trimmed = modelId.Trim();
        return trimmed.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : $"models/{trimmed}";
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
