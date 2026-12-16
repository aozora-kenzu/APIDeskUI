using APIDeskUI.Core.Models.Agent;
using APIDeskUI.Core.Models.Providers;
using APIDeskUI.Core.Services.Providers;
using Xunit;

namespace APIDeskUI.Core.Tests;

public sealed class GeminiApiAdapterTests
{
    [Fact]
    public async Task StreamChatAsync_UsesHeaderAuthNeverQueryStringAndParsesThoughtAndFunctionCall()
    {
        var sse =
            "data: {\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"Thinking through plan\",\"thought\":true}]}}]}\n\n" +
            "data: {\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"Reading config...\"},{\"functionCall\":{\"name\":\"read_file\",\"args\":{\"path\":\"README.md\"}}}]},\"finishReason\":\"STOP\"}],\"usageMetadata\":{\"promptTokenCount\":500,\"candidatesTokenCount\":60,\"thoughtsTokenCount\":40,\"cachedContentTokenCount\":120}}\n\n";

        var handler = new StubHttpMessageHandler((_, _, _) => Task.FromResult(StubHttpMessageHandler.SseResponse(sse)));
        var adapter = new GeminiApiAdapter(new HttpClient(handler));

        var request = new LlmRequest
        {
            Profile = new ProviderProfile { Name = "Gemini", Protocol = ApiProtocol.GoogleGemini, BaseUrl = "https://generativelanguage.googleapis.com/v1beta" },
            ModelId = "gemini-2.5-pro",
            ApiKey = "AIzaSyTestHeaderOnlyKey1234567890abcdef",
            Parameters = new ModelParameters { ReasoningEffort = ReasoningEffortLevel.High },
            SystemPrompt = "Be precise.",
            Messages = [new LlmMessage { Role = "user", Content = "Check README" }],
            Tools = [new ToolDefinition { Name = "read_file", Description = "Reads file", ParametersSchemaJson = "{\"$schema\":\"http://json-schema.org/draft-07/schema#\",\"type\":\"object\",\"additionalProperties\":false,\"properties\":{\"path\":{\"type\":\"string\"}}}" }]
        };

        var events = new List<LlmStreamEvent>();
        await foreach (var ev in adapter.StreamChatAsync(request))
        {
            events.Add(ev);
        }

        // API key wajib lewat header x-goog-api-key dan TIDAK BOLEH ada di URL
        var captured = Assert.Single(handler.CapturedRequests);
        Assert.DoesNotContain("AIzaSy", captured.Uri!.ToString());
        Assert.DoesNotContain("key=", captured.Uri.ToString());
        Assert.Equal("AIzaSyTestHeaderOnlyKey1234567890abcdef", captured.Headers["x-goog-api-key"]);

        // Schema sanitization: $schema & additionalProperties harus sudah dibuang
        Assert.DoesNotContain("$schema", captured.Body);
        Assert.DoesNotContain("additionalProperties", captured.Body);

        Assert.Contains(events, e => e.Kind == LlmStreamEventKind.ThoughtDelta && e.Text == "Thinking through plan");
        Assert.Contains(events, e => e.Kind == LlmStreamEventKind.TextDelta && e.Text == "Reading config...");
        Assert.Contains(events, e => e.Kind == LlmStreamEventKind.ToolCallStart && e.ToolName == "read_file");
        Assert.Contains(events, e => e.Kind == LlmStreamEventKind.ToolCallArgsDelta && e.ToolArgumentsDelta!.Contains("README.md"));

        var usage = Assert.Single(events, e => e.Kind == LlmStreamEventKind.UsageUpdate).Usage!;
        Assert.Equal(500, usage.InputTokens);
        Assert.Equal(100, usage.OutputTokens); // 60 candidates + 40 thoughts
        Assert.Equal(40, usage.ReasoningTokens);
        Assert.Equal(120, usage.CachedInputTokens);
    }

    [Fact]
    public async Task FetchModelsAsync_FiltersGenerateContentModelsAndStripsPrefix()
    {
        var json = """
        {
          "models": [
            {
              "name": "models/gemini-2.5-pro",
              "displayName": "Gemini 2.5 Pro",
              "inputTokenLimit": 1048576,
              "supportedGenerationMethods": ["generateContent"]
            },
            {
              "name": "models/text-embedding-004",
              "displayName": "Text Embedding",
              "supportedGenerationMethods": ["embedContent"]
            }
          ]
        }
        """;

        var handler = new StubHttpMessageHandler((_, _, _) => Task.FromResult(StubHttpMessageHandler.JsonResponse(json)));
        var adapter = new GeminiApiAdapter(new HttpClient(handler));

        var models = await adapter.FetchModelsAsync(
            new ProviderProfile { Protocol = ApiProtocol.GoogleGemini, BaseUrl = "https://generativelanguage.googleapis.com/v1beta" },
            "AIzaSyTestHeaderOnlyKey1234567890abcdef",
            new Dictionary<string, string>());

        var single = Assert.Single(models);
        Assert.Equal("gemini-2.5-pro", single.Id);
        Assert.Equal(1048576, single.ContextWindow);
    }
}
