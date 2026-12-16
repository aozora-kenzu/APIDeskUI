using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using APIDeskUI.Core.Models.Providers;
using APIDeskUI.Core.Models.Usage;
using APIDeskUI.Core.Services.Abstractions;

namespace APIDeskUI.Core.Services.Providers;

// Adapter utama untuk endpoint OpenAI-Compatible (/chat/completions & /models): OpenRouter, LiteLLM, DeepSeek, Groq, Ollama, vLLM, dll.
public sealed class OpenAiCompatibleAdapter : ILlmProviderAdapter
{
    private readonly HttpClient _httpClient;

    public OpenAiCompatibleAdapter(HttpClient httpClient)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    public ApiProtocol Protocol => ApiProtocol.OpenAiCompatible;

    public async IAsyncEnumerable<LlmStreamEvent> StreamChatAsync(
        LlmRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var endpoint = BuildUrl(request.Profile.GetNormalizedBaseUrl(), "chat/completions");
        var response = await SendChatRequestWithFallbackAsync(endpoint, request, includeStreamOptions: true, cancellationToken)
            .ConfigureAwait(false);

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var errBody = await ReadErrorSummaryAsync(response, cancellationToken).ConfigureAwait(false);
                yield return LlmStreamEvent.Error($"HTTP {(int)response.StatusCode}: {errBody}");
                yield break;
            }

            var contentType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);

            // Fallback bila server mengembalikan JSON non-streaming alih-alih text/event-stream
            if (contentType.Contains("application/json", StringComparison.OrdinalIgnoreCase))
            {
                await foreach (var ev in ParseSingleJsonResponseAsync(stream, cancellationToken).ConfigureAwait(false))
                {
                    yield return ev;
                }
                yield break;
            }

            var thinkSplitter = new ThinkTagStreamSplitter();
            var startedToolCalls = new Dictionary<int, (string Id, string Name)>();
            string? finishReason = null;

            await foreach (var sse in SseStreamReader.ReadEventsAsync(stream, cancellationToken).ConfigureAwait(false))
            {
                var data = sse.Data.Trim();
                if (string.IsNullOrEmpty(data))
                {
                    continue;
                }

                if (string.Equals(data, "[DONE]", StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }

                using var doc = TryParseJson(data);
                if (doc is null)
                {
                    continue;
                }

                var root = doc.RootElement;

                if (root.TryGetProperty("error", out var errEl))
                {
                    var msg = ExtractJsonErrorMessage(errEl);
                    yield return LlmStreamEvent.Error(SecretMasker.Mask(msg));
                    yield break;
                }

                if (root.TryGetProperty("usage", out var usageEl) && usageEl.ValueKind == JsonValueKind.Object)
                {
                    var usage = ParseUsage(usageEl);
                    if (usage is not null)
                    {
                        yield return LlmStreamEvent.UsageUpdate(usage);
                    }
                }

                if (!root.TryGetProperty("choices", out var choicesEl) || choicesEl.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var choice in choicesEl.EnumerateArray())
                {
                    if (choice.TryGetProperty("finish_reason", out var finishEl) && finishEl.ValueKind == JsonValueKind.String)
                    {
                        finishReason = finishEl.GetString();
                    }

                    if (!choice.TryGetProperty("delta", out var deltaEl) || deltaEl.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    // 1. Reasoning eksplisit (DeepSeek reasoning_content / OpenRouter reasoning)
                    if (TryGetNonEmptyString(deltaEl, "reasoning_content", out var reasoningText) ||
                        TryGetNonEmptyString(deltaEl, "reasoning", out reasoningText))
                    {
                        yield return LlmStreamEvent.ThoughtDelta(reasoningText);
                    }

                    // 2. Konten teks (dengan pemisahan tag <think>...</think> bila disisipkan oleh model lokal)
                    if (TryGetNonEmptyString(deltaEl, "content", out var contentText))
                    {
                        foreach (var (isThought, segment) in thinkSplitter.Push(contentText))
                        {
                            if (!string.IsNullOrEmpty(segment))
                            {
                                yield return isThought
                                    ? LlmStreamEvent.ThoughtDelta(segment)
                                    : LlmStreamEvent.TextDelta(segment);
                            }
                        }
                    }

                    // 3. Tool calls streaming berdasarkan index
                    if (deltaEl.TryGetProperty("tool_calls", out var toolCallsEl) && toolCallsEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var tc in toolCallsEl.EnumerateArray())
                        {
                            var index = tc.TryGetProperty("index", out var idxEl) && idxEl.TryGetInt32(out var parsedIdx)
                                ? parsedIdx
                                : 0;

                            var callId = tc.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String
                                ? idEl.GetString()
                                : null;

                            string? fnName = null;
                            string? fnArgs = null;
                            if (tc.TryGetProperty("function", out var fnEl) && fnEl.ValueKind == JsonValueKind.Object)
                            {
                                if (fnEl.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String)
                                {
                                    fnName = nEl.GetString();
                                }
                                if (fnEl.TryGetProperty("arguments", out var aEl) && aEl.ValueKind == JsonValueKind.String)
                                {
                                    fnArgs = aEl.GetString();
                                }
                            }

                            if (!startedToolCalls.TryGetValue(index, out var existing))
                            {
                                var resolvedId = string.IsNullOrWhiteSpace(callId) ? $"call_{index}_{Guid.NewGuid():N}" : callId;
                                var resolvedName = fnName ?? string.Empty;
                                startedToolCalls[index] = (resolvedId, resolvedName);
                                yield return LlmStreamEvent.ToolCallStart(index, resolvedId, resolvedName);
                            }
                            else if (!string.IsNullOrWhiteSpace(fnName) && string.IsNullOrWhiteSpace(existing.Name))
                            {
                                var resolvedId = string.IsNullOrWhiteSpace(callId) ? existing.Id : callId;
                                startedToolCalls[index] = (resolvedId, fnName);
                                yield return LlmStreamEvent.ToolCallStart(index, resolvedId, fnName);
                            }

                            if (!string.IsNullOrEmpty(fnArgs))
                            {
                                var resolvedId = startedToolCalls[index].Id;
                                yield return LlmStreamEvent.ToolCallArgsDelta(index, fnArgs, resolvedId);
                            }
                        }
                    }
                }
            }

            foreach (var (isThought, tail) in thinkSplitter.Flush())
            {
                if (!string.IsNullOrEmpty(tail))
                {
                    yield return isThought
                        ? LlmStreamEvent.ThoughtDelta(tail)
                        : LlmStreamEvent.TextDelta(tail);
                }
            }

            yield return LlmStreamEvent.Completed(finishReason ?? "stop");
        }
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
            throw new HttpRequestException($"Failed to fetch models (HTTP {(int)resp.StatusCode}): {err}");
        }

        await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);

        var models = new List<ModelDescriptor>();
        JsonElement listElement;

        if (doc.RootElement.ValueKind == JsonValueKind.Array)
        {
            listElement = doc.RootElement;
        }
        else if (doc.RootElement.TryGetProperty("data", out var dataEl) && dataEl.ValueKind == JsonValueKind.Array)
        {
            listElement = dataEl;
        }
        else if (doc.RootElement.TryGetProperty("models", out var modelsEl) && modelsEl.ValueKind == JsonValueKind.Array)
        {
            listElement = modelsEl;
        }
        else
        {
            return models;
        }

        foreach (var item in listElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var id = item.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String
                ? idEl.GetString()
                : item.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String
                    ? nameEl.GetString()
                    : null;

            if (string.IsNullOrWhiteSpace(id))
            {
                continue;
            }

            var displayName = item.TryGetProperty("name", out var dispEl) && dispEl.ValueKind == JsonValueKind.String
                ? dispEl.GetString() ?? id
                : id;

            var ctx = 128000;
            if (item.TryGetProperty("context_length", out var ctxEl) && ctxEl.TryGetInt32(out var parsedCtx) && parsedCtx > 0)
            {
                ctx = parsedCtx;
            }

            var pricing = new ModelPricing();
            if (item.TryGetProperty("pricing", out var pricingEl) && pricingEl.ValueKind == JsonValueKind.Object)
            {
                if (TryParseDecimalFlexible(pricingEl, "prompt", out var promptPerToken))
                {
                    pricing.InputPerMillionUsd = promptPerToken * 1_000_000m;
                }
                if (TryParseDecimalFlexible(pricingEl, "completion", out var completionPerToken))
                {
                    pricing.OutputPerMillionUsd = completionPerToken * 1_000_000m;
                }
            }

            models.Add(new ModelDescriptor
            {
                Id = id.Trim(),
                DisplayName = displayName.Trim(),
                ContextWindow = ctx,
                SupportsTools = true,
                SupportsVision = true,
                IsManual = false,
                Pricing = pricing
            });
        }

        return models
            .GroupBy(static m => m.Id, StringComparer.OrdinalIgnoreCase)
            .Select(static g => g.First())
            .OrderBy(static m => m.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();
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
                Message = $"Connected successfully — discovered {models.Count} model(s) in {sw.ElapsedMilliseconds} ms."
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

    private async Task<HttpResponseMessage> SendChatRequestWithFallbackAsync(
        string endpoint,
        LlmRequest request,
        bool includeStreamOptions,
        CancellationToken cancellationToken)
    {
        var payloadJson = BuildChatPayload(request, includeStreamOptions);
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(payloadJson, Encoding.UTF8, "application/json")
        };

        ApplyAuthAndHeaders(httpRequest, request.ApiKey, request.ResolvedHeaders);

        var response = await _httpClient.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        // Beberapa server lokal (vLLM lama / gateway kustom) menolak field stream_options dengan HTTP 400 atau 422
        if (includeStreamOptions &&
            (response.StatusCode == HttpStatusCode.BadRequest || response.StatusCode == HttpStatusCode.UnprocessableEntity))
        {
            response.Dispose();
            return await SendChatRequestWithFallbackAsync(endpoint, request, includeStreamOptions: false, cancellationToken)
                .ConfigureAwait(false);
        }

        return response;
    }

    internal static string BuildChatPayload(LlmRequest request, bool includeStreamOptions)
    {
        var root = new JsonObject
        {
            ["model"] = request.ModelId,
            ["stream"] = true
        };

        if (includeStreamOptions)
        {
            root["stream_options"] = new JsonObject { ["include_usage"] = true };
        }

        var p = request.Parameters;
        if (p.MaxOutputTokens > 0)
        {
            root["max_tokens"] = p.MaxOutputTokens;
        }

        if (p.ReasoningEffort == ReasoningEffortLevel.Off)
        {
            root["temperature"] = Math.Clamp(p.Temperature, 0.0, 2.0);
            if (p.TopP is > 0.0 and < 1.0)
            {
                root["top_p"] = p.TopP;
            }
        }
        else
        {
            root["reasoning_effort"] = p.ReasoningEffort.ToString().ToLowerInvariant();
        }

        var messagesArray = new JsonArray();
        if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
        {
            messagesArray.Add(new JsonObject
            {
                ["role"] = "system",
                ["content"] = request.SystemPrompt
            });
        }

        foreach (var msg in request.Messages)
        {
            var msgObj = new JsonObject { ["role"] = msg.Role };

            if (string.Equals(msg.Role, "tool", StringComparison.OrdinalIgnoreCase))
            {
                msgObj["tool_call_id"] = msg.ToolCallId ?? string.Empty;
                msgObj["content"] = msg.Content;
            }
            else if (string.Equals(msg.Role, "assistant", StringComparison.OrdinalIgnoreCase) && msg.ToolCalls.Count > 0)
            {
                msgObj["content"] = string.IsNullOrEmpty(msg.Content) ? null : msg.Content;
                var tcArray = new JsonArray();
                foreach (var tc in msg.ToolCalls)
                {
                    tcArray.Add(new JsonObject
                    {
                        ["id"] = tc.Id,
                        ["type"] = "function",
                        ["function"] = new JsonObject
                        {
                            ["name"] = tc.Name,
                            ["arguments"] = string.IsNullOrWhiteSpace(tc.ArgumentsJson) ? "{}" : tc.ArgumentsJson
                        }
                    });
                }
                msgObj["tool_calls"] = tcArray;
            }
            else if (msg.Attachments.Any(static a => a.IsImage && !string.IsNullOrWhiteSpace(a.Base64Data)))
            {
                var contentParts = new JsonArray();
                if (!string.IsNullOrWhiteSpace(msg.Content))
                {
                    contentParts.Add(new JsonObject
                    {
                        ["type"] = "text",
                        ["text"] = msg.Content
                    });
                }

                foreach (var att in msg.Attachments)
                {
                    if (att.IsImage && !string.IsNullOrWhiteSpace(att.Base64Data))
                    {
                        contentParts.Add(new JsonObject
                        {
                            ["type"] = "image_url",
                            ["image_url"] = new JsonObject
                            {
                                ["url"] = $"data:{att.MimeType};base64,{att.Base64Data}"
                            }
                        });
                    }
                    else if (!string.IsNullOrWhiteSpace(att.TextExcerpt))
                    {
                        contentParts.Add(new JsonObject
                        {
                            ["type"] = "text",
                            ["text"] = $"[Attached file: {att.FileName}]\n{att.TextExcerpt}"
                        });
                    }
                }

                msgObj["content"] = contentParts;
            }
            else
            {
                var textContent = msg.Content;
                foreach (var att in msg.Attachments.Where(static a => !a.IsImage && !string.IsNullOrWhiteSpace(a.TextExcerpt)))
                {
                    textContent += $"\n\n[Attached file: {att.FileName}]\n{att.TextExcerpt}";
                }
                msgObj["content"] = textContent;
            }

            messagesArray.Add(msgObj);
        }

        root["messages"] = messagesArray;

        if (request.Tools.Count > 0)
        {
            var toolsArray = new JsonArray();
            foreach (var tool in request.Tools)
            {
                JsonNode parametersNode;
                try
                {
                    parametersNode = JsonNode.Parse(tool.ParametersSchemaJson) ?? new JsonObject { ["type"] = "object" };
                }
                catch
                {
                    parametersNode = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() };
                }

                toolsArray.Add(new JsonObject
                {
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = tool.Name,
                        ["description"] = tool.Description,
                        ["parameters"] = parametersNode
                    }
                });
            }

            root["tools"] = toolsArray;
        }

        return root.ToJsonString();
    }

    private static async IAsyncEnumerable<LlmStreamEvent> ParseSingleJsonResponseAsync(
        Stream stream,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        var root = doc.RootElement;

        if (root.TryGetProperty("usage", out var usageEl) && usageEl.ValueKind == JsonValueKind.Object)
        {
            var usage = ParseUsage(usageEl);
            if (usage is not null)
            {
                yield return LlmStreamEvent.UsageUpdate(usage);
            }
        }

        if (root.TryGetProperty("choices", out var choicesEl) && choicesEl.ValueKind == JsonValueKind.Array && choicesEl.GetArrayLength() > 0)
        {
            var first = choicesEl[0];
            if (first.TryGetProperty("message", out var msgEl) && msgEl.ValueKind == JsonValueKind.Object)
            {
                if (TryGetNonEmptyString(msgEl, "reasoning_content", out var reasoning))
                {
                    yield return LlmStreamEvent.ThoughtDelta(reasoning);
                }
                if (TryGetNonEmptyString(msgEl, "content", out var content))
                {
                    yield return LlmStreamEvent.TextDelta(content);
                }
                if (msgEl.TryGetProperty("tool_calls", out var tcs) && tcs.ValueKind == JsonValueKind.Array)
                {
                    var idx = 0;
                    foreach (var tc in tcs.EnumerateArray())
                    {
                        var id = tc.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? $"call_{idx}" : $"call_{idx}";
                        var fn = tc.GetProperty("function");
                        var name = fn.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? string.Empty : string.Empty;
                        var args = fn.TryGetProperty("arguments", out var aEl) ? aEl.GetString() ?? "{}" : "{}";
                        yield return LlmStreamEvent.ToolCallStart(idx, id, name);
                        yield return LlmStreamEvent.ToolCallArgsDelta(idx, args, id);
                        idx++;
                    }
                }
            }
        }

        yield return LlmStreamEvent.Completed("stop");
    }

    private static void ApplyAuthAndHeaders(
        HttpRequestMessage request,
        string? apiKey,
        IReadOnlyDictionary<string, string> resolvedHeaders)
    {
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
        }

        foreach (var kv in resolvedHeaders)
        {
            if (string.IsNullOrWhiteSpace(kv.Key) || string.IsNullOrWhiteSpace(kv.Value))
            {
                continue;
            }

            request.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
        }
    }

    private static TokenUsageRecord? ParseUsage(JsonElement usageEl)
    {
        var input = GetLong(usageEl, "prompt_tokens");
        var output = GetLong(usageEl, "completion_tokens");
        long cached = 0;
        long reasoning = 0;

        if (usageEl.TryGetProperty("prompt_tokens_details", out var pDetails) && pDetails.ValueKind == JsonValueKind.Object)
        {
            cached = GetLong(pDetails, "cached_tokens");
        }
        else if (usageEl.TryGetProperty("prompt_cache_hit_tokens", out var hitEl) && hitEl.TryGetInt64(out var hitVal))
        {
            cached = hitVal;
        }

        if (usageEl.TryGetProperty("completion_tokens_details", out var cDetails) && cDetails.ValueKind == JsonValueKind.Object)
        {
            reasoning = GetLong(cDetails, "reasoning_tokens");
        }

        if (input == 0 && output == 0 && cached == 0 && reasoning == 0)
        {
            return null;
        }

        return new TokenUsageRecord
        {
            InputTokens = input,
            OutputTokens = output,
            CachedInputTokens = cached,
            ReasoningTokens = reasoning
        };
    }

    private static string BuildUrl(string baseUrl, string relativeSegment)
    {
        var clean = string.IsNullOrWhiteSpace(baseUrl) ? "https://api.openai.com/v1" : baseUrl.Trim().TrimEnd('/');
        if (clean.EndsWith("/" + relativeSegment, StringComparison.OrdinalIgnoreCase))
        {
            return clean;
        }

        return $"{clean}/{relativeSegment}";
    }

    private static async Task<string> ReadErrorSummaryAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var raw = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(raw))
            {
                return response.ReasonPhrase ?? "Request failed";
            }

            using var doc = TryParseJson(raw);
            if (doc is not null && doc.RootElement.TryGetProperty("error", out var errEl))
            {
                return SecretMasker.Mask(ExtractJsonErrorMessage(errEl));
            }

            var trimmed = raw.Length > 320 ? raw[..320] + "..." : raw;
            return SecretMasker.Mask(trimmed);
        }
        catch
        {
            return response.ReasonPhrase ?? "Request failed";
        }
    }

    private static string ExtractJsonErrorMessage(JsonElement errEl)
    {
        if (errEl.ValueKind == JsonValueKind.String)
        {
            return errEl.GetString() ?? "Unknown API error";
        }

        if (errEl.ValueKind == JsonValueKind.Object && errEl.TryGetProperty("message", out var msgEl) && msgEl.ValueKind == JsonValueKind.String)
        {
            return msgEl.GetString() ?? "Unknown API error";
        }

        return errEl.ToString();
    }

    private static JsonDocument? TryParseJson(string raw)
    {
        try
        {
            return JsonDocument.Parse(raw);
        }
        catch
        {
            return null;
        }
    }

    private static bool TryGetNonEmptyString(JsonElement el, string propName, out string value)
    {
        if (el.TryGetProperty(propName, out var prop) && prop.ValueKind == JsonValueKind.String)
        {
            var str = prop.GetString();
            if (!string.IsNullOrEmpty(str))
            {
                value = str;
                return true;
            }
        }

        value = string.Empty;
        return false;
    }

    private static long GetLong(JsonElement el, string propName) =>
        el.TryGetProperty(propName, out var prop) && prop.TryGetInt64(out var val) ? Math.Max(0, val) : 0;

    private static bool TryParseDecimalFlexible(JsonElement el, string propName, out decimal value)
    {
        value = 0m;
        if (!el.TryGetProperty(propName, out var prop))
        {
            return false;
        }

        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDecimal(out value))
        {
            return true;
        }

        if (prop.ValueKind == JsonValueKind.String &&
            decimal.TryParse(prop.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value))
        {
            return true;
        }

        return false;
    }
}
