using System.Net;
using System.Text;
using APIDeskUI.Core.Models.Agent;
using APIDeskUI.Core.Models.Providers;
using APIDeskUI.Core.Services.Providers;
using Xunit;

namespace APIDeskUI.Core.Tests;

public sealed class OpenAiCompatibleAdapterTests
{
    [Fact]
    public async Task StreamChatAsync_ParsesReasoningTextToolCallsAndUsage()
    {
        var sse =
            ": OPENROUTER PROCESSING\n\n" +
            "data: {\"choices\":[{\"delta\":{\"reasoning_content\":\"Analyzing files\"}}]}\n\n" +
            "data: {\"choices\":[{\"delta\":{\"content\":\"Checking code...\"}}]}\n\n" +
            "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"call_1\",\"type\":\"function\",\"function\":{\"name\":\"read_file\",\"arguments\":\"{\\\"path\\\":\\\"\"}}]}}]}\n\n" +
            "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"function\":{\"arguments\":\"Program.cs\\\"}\"}}]},\"finish_reason\":\"tool_calls\"}]}\n\n" +
            "data: {\"choices\":[],\"usage\":{\"prompt_tokens\":420,\"completion_tokens\":85,\"prompt_tokens_details\":{\"cached_tokens\":100},\"completion_tokens_details\":{\"reasoning_tokens\":30}}}\n\n" +
            "data: [DONE]\n\n";

        var handler = new StubHttpMessageHandler((_, _, _) => Task.FromResult(StubHttpMessageHandler.SseResponse(sse)));
        var adapter = new OpenAiCompatibleAdapter(new HttpClient(handler));

        var request = new LlmRequest
        {
            Profile = new ProviderProfile { Name = "OpenRouter", BaseUrl = "https://openrouter.ai/api/v1" },
            ModelId = "deepseek/deepseek-r1",
            ApiKey = "sk-or-v1-test1234567890abcdef",
            ResolvedHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["X-Title"] = "APIDeskUI" },
            SystemPrompt = "Be concise",
            Messages = [new LlmMessage { Role = "user", Content = "Read Program.cs" }],
            Tools = [new ToolDefinition { Name = "read_file", Description = "Reads file" }]
        };

        var events = new List<LlmStreamEvent>();
        await foreach (var ev in adapter.StreamChatAsync(request))
        {
            events.Add(ev);
        }

        Assert.Single(handler.CapturedRequests);
        Assert.Equal("Bearer sk-or-v1-test1234567890abcdef", handler.CapturedRequests[0].Headers["Authorization"]);
        Assert.Equal("APIDeskUI", handler.CapturedRequests[0].Headers["X-Title"]);

        Assert.Contains(events, e => e.Kind == LlmStreamEventKind.ThoughtDelta && e.Text == "Analyzing files");
        Assert.Contains(events, e => e.Kind == LlmStreamEventKind.TextDelta && e.Text == "Checking code...");
        Assert.Contains(events, e => e.Kind == LlmStreamEventKind.ToolCallStart && e.ToolCallId == "call_1" && e.ToolName == "read_file");

        var argsCombined = string.Concat(events.Where(e => e.Kind == LlmStreamEventKind.ToolCallArgsDelta).Select(e => e.ToolArgumentsDelta));
        Assert.Equal("{\"path\":\"Program.cs\"}", argsCombined);

        var usageEv = Assert.Single(events, e => e.Kind == LlmStreamEventKind.UsageUpdate);
        Assert.Equal(420, usageEv.Usage!.InputTokens);
        Assert.Equal(85, usageEv.Usage.OutputTokens);
        Assert.Equal(100, usageEv.Usage.CachedInputTokens);
        Assert.Equal(30, usageEv.Usage.ReasoningTokens);
        Assert.Contains(events, e => e.Kind == LlmStreamEventKind.Completed && e.FinishReason == "tool_calls");
    }

    [Fact]
    public async Task StreamChatAsync_RetriesWithoutStreamOptionsOnHttp400()
    {
        var callCount = 0;
        var handler = new StubHttpMessageHandler((_, body, _) =>
        {
            callCount++;
            if (callCount == 1)
            {
                Assert.Contains("stream_options", body);
                return Task.FromResult(StubHttpMessageHandler.JsonResponse("{\"error\":{\"message\":\"unknown field stream_options\"}}", HttpStatusCode.BadRequest));
            }

            Assert.DoesNotContain("stream_options", body);
            var sse = "data: {\"choices\":[{\"delta\":{\"content\":\"Fallback OK\"},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n";
            return Task.FromResult(StubHttpMessageHandler.SseResponse(sse));
        });

        var adapter = new OpenAiCompatibleAdapter(new HttpClient(handler));
        var request = new LlmRequest
        {
            Profile = new ProviderProfile { Name = "Local Ollama", BaseUrl = "http://localhost:11434/v1", RequiresApiKey = false },
            ModelId = "qwen2.5-coder:14b",
            Messages = [new LlmMessage { Role = "user", Content = "Hi" }]
        };

        var events = new List<LlmStreamEvent>();
        await foreach (var ev in adapter.StreamChatAsync(request))
        {
            events.Add(ev);
        }

        Assert.Equal(2, callCount);
        Assert.False(handler.CapturedRequests[0].Headers.ContainsKey("Authorization"));
        Assert.Contains(events, e => e.Kind == LlmStreamEventKind.TextDelta && e.Text == "Fallback OK");
    }

    [Fact]
    public async Task FetchModelsAsync_ParsesOpenAiAndOpenRouterPricingFormat()
    {
        var json = """
        {
          "data": [
            {
              "id": "openai/gpt-4.1",
              "name": "OpenAI GPT-4.1",
              "context_length": 1000000,
              "pricing": { "prompt": "0.000002", "completion": "0.000008" }
            },
            {
              "id": "deepseek/deepseek-chat"
            }
          ]
        }
        """;

        var handler = new StubHttpMessageHandler((_, _, _) => Task.FromResult(StubHttpMessageHandler.JsonResponse(json)));
        var adapter = new OpenAiCompatibleAdapter(new HttpClient(handler));
        var profile = new ProviderProfile { BaseUrl = "https://openrouter.ai/api/v1" };

        var models = await adapter.FetchModelsAsync(profile, "sk-test", new Dictionary<string, string>());

        Assert.Equal(2, models.Count);
        var gpt = Assert.Single(models, m => m.Id == "openai/gpt-4.1");
        Assert.Equal(1000000, gpt.ContextWindow);
        Assert.Equal(2.0m, gpt.Pricing.InputPerMillionUsd);
        Assert.Equal(8.0m, gpt.Pricing.OutputPerMillionUsd);
    }

    [Fact]
    public void BuildChatPayload_EncodesMultimodalImageAsDataUri()
    {
        var request = new LlmRequest
        {
            Profile = new ProviderProfile(),
            ModelId = "gpt-4.1",
            Messages =
            [
                new LlmMessage
                {
                    Role = "user",
                    Content = "Describe this screenshot",
                    Attachments =
                    [
                        new LlmAttachment
                        {
                            FileName = "screen.png",
                            MimeType = "image/png",
                            IsImage = true,
                            Base64Data = Convert.ToBase64String(Encoding.UTF8.GetBytes("png-bytes"))
                        }
                    ]
                }
            ]
        };

        var payload = OpenAiCompatibleAdapter.BuildChatPayload(request, includeStreamOptions: true);
        Assert.Contains("image_url", payload);
        Assert.Contains("data:image/png;base64,", payload);
    }
}
