using APIDeskUI.Core.Models.Agent;
using APIDeskUI.Core.Models.Providers;
using APIDeskUI.Core.Services.Providers;
using Xunit;

namespace APIDeskUI.Core.Tests;

public sealed class AnthropicMessagesAdapterTests
{
    [Fact]
    public async Task StreamChatAsync_ParsesThinkingTextToolUseAndUsage()
    {
        var sse =
            "event: message_start\n" +
            "data: {\"type\":\"message_start\",\"message\":{\"usage\":{\"input_tokens\":300,\"cache_read_input_tokens\":50,\"output_tokens\":0}}}\n\n" +
            "event: content_block_start\n" +
            "data: {\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"thinking\",\"thinking\":\"\"}}\n\n" +
            "event: content_block_delta\n" +
            "data: {\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"thinking_delta\",\"thinking\":\"Inspecting project\"}}\n\n" +
            "event: content_block_start\n" +
            "data: {\"type\":\"content_block_start\",\"index\":1,\"content_block\":{\"type\":\"text\",\"text\":\"\"}}\n\n" +
            "event: content_block_delta\n" +
            "data: {\"type\":\"content_block_delta\",\"index\":1,\"delta\":{\"type\":\"text_delta\",\"text\":\"Let me list files.\"}}\n\n" +
            "event: content_block_start\n" +
            "data: {\"type\":\"content_block_start\",\"index\":2,\"content_block\":{\"type\":\"tool_use\",\"id\":\"toolu_01\",\"name\":\"list_directory\"}}\n\n" +
            "event: content_block_delta\n" +
            "data: {\"type\":\"content_block_delta\",\"index\":2,\"delta\":{\"type\":\"input_json_delta\",\"partial_json\":\"{\\\"path\\\":\\\".\\\"}\"}}\n\n" +
            "event: message_delta\n" +
            "data: {\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"tool_use\"},\"usage\":{\"output_tokens\":95}}\n\n" +
            "event: message_stop\n" +
            "data: {\"type\":\"message_stop\"}\n\n";

        var handler = new StubHttpMessageHandler((_, _, _) => Task.FromResult(StubHttpMessageHandler.SseResponse(sse)));
        var adapter = new AnthropicMessagesAdapter(new HttpClient(handler));

        var request = new LlmRequest
        {
            Profile = new ProviderProfile { Name = "Anthropic", Protocol = ApiProtocol.AnthropicMessages, BaseUrl = "https://api.anthropic.com/v1" },
            ModelId = "claude-sonnet-4-20250514",
            ApiKey = "sk-ant-testkey1234567890",
            Parameters = new ModelParameters { ReasoningEffort = ReasoningEffortLevel.Medium, MaxOutputTokens = 2048 },
            SystemPrompt = "You are helpful.",
            Messages = [new LlmMessage { Role = "user", Content = "List workspace" }],
            Tools = [new ToolDefinition { Name = "list_directory", Description = "List files" }]
        };

        var events = new List<LlmStreamEvent>();
        await foreach (var ev in adapter.StreamChatAsync(request))
        {
            events.Add(ev);
        }

        Assert.Equal("sk-ant-testkey1234567890", handler.CapturedRequests[0].Headers["x-api-key"]);
        Assert.Equal("2023-06-01", handler.CapturedRequests[0].Headers["anthropic-version"]);
        Assert.Contains("\"thinking\"", handler.CapturedRequests[0].Body);

        Assert.Contains(events, e => e.Kind == LlmStreamEventKind.ThoughtDelta && e.Text == "Inspecting project");
        Assert.Contains(events, e => e.Kind == LlmStreamEventKind.TextDelta && e.Text == "Let me list files.");
        Assert.Contains(events, e => e.Kind == LlmStreamEventKind.ToolCallStart && e.ToolCallId == "toolu_01" && e.ToolName == "list_directory");
        Assert.Contains(events, e => e.Kind == LlmStreamEventKind.ToolCallArgsDelta && e.ToolArgumentsDelta == "{\"path\":\".\"}");

        var lastUsage = events.Last(e => e.Kind == LlmStreamEventKind.UsageUpdate).Usage!;
        Assert.Equal(350, lastUsage.InputTokens);
        Assert.Equal(50, lastUsage.CachedInputTokens);
        Assert.Equal(95, lastUsage.OutputTokens);
        Assert.Contains(events, e => e.Kind == LlmStreamEventKind.Completed && e.FinishReason == "tool_use");
    }

    [Fact]
    public async Task FetchModelsAsync_ParsesAnthropicModelsEndpoint()
    {
        var json = "{\"data\":[{\"id\":\"claude-sonnet-4-20250514\",\"display_name\":\"Claude Sonnet 4\"}]}";
        var handler = new StubHttpMessageHandler((_, _, _) => Task.FromResult(StubHttpMessageHandler.JsonResponse(json)));
        var adapter = new AnthropicMessagesAdapter(new HttpClient(handler));

        var models = await adapter.FetchModelsAsync(
            new ProviderProfile { Protocol = ApiProtocol.AnthropicMessages, BaseUrl = "https://api.anthropic.com/v1" },
            "sk-ant-1234",
            new Dictionary<string, string>());

        var single = Assert.Single(models);
        Assert.Equal("claude-sonnet-4-20250514", single.Id);
        Assert.Equal("Claude Sonnet 4", single.DisplayName);
    }
}
