using System.Net;
using System.Text.Json;
using APIDeskUI.Core.Models;
using APIDeskUI.Core.Models.Agent;
using APIDeskUI.Core.Models.Providers;
using APIDeskUI.Core.Models.Usage;
using APIDeskUI.Core.Services;
using APIDeskUI.Core.Services.Agent;
using APIDeskUI.Core.Services.Providers;
using Xunit;

namespace APIDeskUI.Core.Tests;

// Pengujian edge-case, error handling, keamanan, dan ketahanan seluruh modul Core
public sealed class EdgeCaseAndResilienceTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "apideskui-edge-" + Guid.NewGuid().ToString("N"));

    public EdgeCaseAndResilienceTests()
    {
        Directory.CreateDirectory(_tempRoot);
    }

    [Fact]
    public void ProviderTemplates_AllBuiltInTemplatesHaveValidUrlsAndProtocols()
    {
        var storage = new PortableStorageService(Path.Combine(_tempRoot, "tpl-check"));
        var store = new ProviderStoreService(storage, new DpapiSecretStore(storage));
        var templates = ProviderProfileTemplates.CreateBuiltInTemplates();
        Assert.True(templates.Count >= 7);

        foreach (var tpl in templates)
        {
            Assert.False(string.IsNullOrWhiteSpace(tpl.Id));
            Assert.False(string.IsNullOrWhiteSpace(tpl.Name));
            Assert.True(Uri.TryCreate(tpl.BaseUrl, UriKind.Absolute, out var uri), $"Invalid URL for template {tpl.Name}");
            Assert.True(uri!.Scheme is "http" or "https");

            var profile = store.CreateFromTemplate(tpl.Id);
            Assert.NotEqual(tpl.Id, profile.Id);
            Assert.Equal(tpl.Protocol, profile.Protocol);
            Assert.Equal(tpl.RequiresApiKey, profile.RequiresApiKey);
        }
    }

    [Fact]
    public void ProviderProfile_GetNormalizedBaseUrl_TrimsWhitespaceAndTrailingSlash()
    {
        var p = new ProviderProfile { BaseUrl = "  https://api.example.com/v1///  " };
        Assert.Equal("https://api.example.com/v1", p.GetNormalizedBaseUrl());
    }

    [Fact]
    public async Task OpenAiAdapter_HandlesHttp401UnauthorizedWithErrorEvent()
    {
        var handler = new StubHttpMessageHandler((_, _, _) =>
            Task.FromResult(StubHttpMessageHandler.JsonResponse("{\"error\":{\"message\":\"Invalid API key provided\"}}", HttpStatusCode.Unauthorized)));
        var adapter = new OpenAiCompatibleAdapter(new HttpClient(handler));

        var events = new List<LlmStreamEvent>();
        await foreach (var ev in adapter.StreamChatAsync(new LlmRequest
        {
            Profile = new ProviderProfile { BaseUrl = "https://api.openai.com/v1" },
            ModelId = "gpt-4.1",
            ApiKey = "sk-bad-key-1234567890",
            Messages = [new LlmMessage { Role = "user", Content = "Hello" }]
        }))
        {
            events.Add(ev);
        }

        var err = Assert.Single(events, e => e.Kind == LlmStreamEventKind.Error);
        Assert.Contains("401", err.ErrorMessage);
        Assert.Contains("Invalid API key", err.ErrorMessage);
    }

    [Fact]
    public async Task OpenAiAdapter_SplitsInlineThinkTagsIntoThoughtAndText()
    {
        var sse =
            "data: {\"choices\":[{\"delta\":{\"content\":\"<think>Step \"}}]}\n\n" +
            "data: {\"choices\":[{\"delta\":{\"content\":\"one</think>Final answer.\"},\"finish_reason\":\"stop\"}]}\n\n" +
            "data: [DONE]\n\n";

        var handler = new StubHttpMessageHandler((_, _, _) => Task.FromResult(StubHttpMessageHandler.SseResponse(sse)));
        var adapter = new OpenAiCompatibleAdapter(new HttpClient(handler));

        var events = new List<LlmStreamEvent>();
        await foreach (var ev in adapter.StreamChatAsync(new LlmRequest
        {
            Profile = new ProviderProfile { BaseUrl = "http://localhost:11434/v1", RequiresApiKey = false },
            ModelId = "deepseek-r1:8b",
            Messages = [new LlmMessage { Role = "user", Content = "Test think tags" }]
        }))
        {
            events.Add(ev);
        }

        var thought = string.Concat(events.Where(e => e.Kind == LlmStreamEventKind.ThoughtDelta).Select(e => e.Text));
        var text = string.Concat(events.Where(e => e.Kind == LlmStreamEventKind.TextDelta).Select(e => e.Text));
        Assert.Equal("Step one", thought);
        Assert.Equal("Final answer.", text);
    }

    [Fact]
    public async Task OpenAiAdapter_ParsesParallelToolCallsWithDistinctIndices()
    {
        var sse =
            "data: {\"choices\":[{\"delta\":{\"tool_calls\":[{\"index\":0,\"id\":\"c1\",\"type\":\"function\",\"function\":{\"name\":\"read_file\",\"arguments\":\"{\\\"path\\\":\\\"a.cs\\\"}\"}},{\"index\":1,\"id\":\"c2\",\"type\":\"function\",\"function\":{\"name\":\"read_file\",\"arguments\":\"{\\\"path\\\":\\\"b.cs\\\"}\"}}]},\"finish_reason\":\"tool_calls\"}]}\n\n" +
            "data: [DONE]\n\n";

        var handler = new StubHttpMessageHandler((_, _, _) => Task.FromResult(StubHttpMessageHandler.SseResponse(sse)));
        var adapter = new OpenAiCompatibleAdapter(new HttpClient(handler));

        var events = new List<LlmStreamEvent>();
        await foreach (var ev in adapter.StreamChatAsync(new LlmRequest
        {
            Profile = new ProviderProfile { BaseUrl = "https://api.openai.com/v1" },
            ModelId = "gpt-4.1",
            Messages = [new LlmMessage { Role = "user", Content = "Read both" }]
        }))
        {
            events.Add(ev);
        }

        Assert.Equal(2, events.Count(e => e.Kind == LlmStreamEventKind.ToolCallStart));
        Assert.Contains(events, e => e.Kind == LlmStreamEventKind.ToolCallStart && e.ToolCallId == "c1");
        Assert.Contains(events, e => e.Kind == LlmStreamEventKind.ToolCallStart && e.ToolCallId == "c2");
    }

    [Fact]
    public async Task AnthropicAdapter_EncodesMultimodalImageAndCustomHeaders()
    {
        var sse =
            "event: message_start\n" +
            "data: {\"type\":\"message_start\",\"message\":{\"usage\":{\"input_tokens\":100,\"output_tokens\":0}}}\n\n" +
            "event: content_block_delta\n" +
            "data: {\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"text_delta\",\"text\":\"Image seen.\"}}\n\n" +
            "event: message_stop\n" +
            "data: {\"type\":\"message_stop\"}\n\n";

        var handler = new StubHttpMessageHandler((_, _, _) => Task.FromResult(StubHttpMessageHandler.SseResponse(sse)));
        var adapter = new AnthropicMessagesAdapter(new HttpClient(handler));

        var request = new LlmRequest
        {
            Profile = new ProviderProfile { Protocol = ApiProtocol.AnthropicMessages, BaseUrl = "https://api.anthropic.com/v1" },
            ModelId = "claude-sonnet-4-20250514",
            ApiKey = "sk-ant-demo12345",
            ResolvedHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["x-custom-trace"] = "trace-01" },
            Messages =
            [
                new LlmMessage
                {
                    Role = "user",
                    Content = "Describe this image",
                    Attachments =
                    [
                        new LlmAttachment
                        {
                            FileName = "sample.png",
                            MimeType = "image/png",
                            IsImage = true,
                            Base64Data = "iVBORw0KGgo="
                        }
                    ]
                }
            ]
        };

        var events = new List<LlmStreamEvent>();
        await foreach (var ev in adapter.StreamChatAsync(request))
        {
            events.Add(ev);
        }

        var captured = Assert.Single(handler.CapturedRequests);
        Assert.Equal("trace-01", captured.Headers["x-custom-trace"]);
        Assert.Contains("\"type\":\"image\"", captured.Body);
        Assert.Contains("\"media_type\":\"image/png\"", captured.Body);
        Assert.Contains(events, e => e.Kind == LlmStreamEventKind.TextDelta && e.Text == "Image seen.");
    }

    [Fact]
    public async Task AnthropicAdapter_HandlesHttpErrorWithErrorEvent()
    {
        var handler = new StubHttpMessageHandler((_, _, _) =>
            Task.FromResult(StubHttpMessageHandler.JsonResponse("{\"error\":{\"type\":\"rate_limit_error\",\"message\":\"Too many requests\"}}", HttpStatusCode.TooManyRequests)));
        var adapter = new AnthropicMessagesAdapter(new HttpClient(handler));

        var events = new List<LlmStreamEvent>();
        await foreach (var ev in adapter.StreamChatAsync(new LlmRequest
        {
            Profile = new ProviderProfile { Protocol = ApiProtocol.AnthropicMessages, BaseUrl = "https://api.anthropic.com/v1" },
            ModelId = "claude-sonnet-4-20250514",
            ApiKey = "sk-ant-demo12345",
            Messages = [new LlmMessage { Role = "user", Content = "Hi" }]
        }))
        {
            events.Add(ev);
        }

        var err = Assert.Single(events, e => e.Kind == LlmStreamEventKind.Error);
        Assert.Contains("429", err.ErrorMessage);
    }

    [Fact]
    public async Task GeminiAdapter_EncodesInlineImageAndHandlesHttpError()
    {
        var handler = new StubHttpMessageHandler((_, _, _) =>
            Task.FromResult(StubHttpMessageHandler.JsonResponse("{\"error\":{\"message\":\"Quota exceeded\"}}", HttpStatusCode.TooManyRequests)));
        var adapter = new GeminiApiAdapter(new HttpClient(handler));

        var request = new LlmRequest
        {
            Profile = new ProviderProfile { Protocol = ApiProtocol.GoogleGemini, BaseUrl = "https://generativelanguage.googleapis.com/v1beta" },
            ModelId = "gemini-2.5-flash",
            ApiKey = "AIzaSyEdgeTestKey1234567890",
            SystemPrompt = "Act as reviewer",
            Messages =
            [
                new LlmMessage
                {
                    Role = "user",
                    Content = "Inspect screenshot",
                    Attachments =
                    [
                        new LlmAttachment
                        {
                            FileName = "shot.jpg",
                            MimeType = "image/jpeg",
                            IsImage = true,
                            Base64Data = "/9j/4AAQSkZJRg=="
                        }
                    ]
                }
            ]
        };

        var events = new List<LlmStreamEvent>();
        await foreach (var ev in adapter.StreamChatAsync(request))
        {
            events.Add(ev);
        }

        var captured = Assert.Single(handler.CapturedRequests);
        Assert.Contains("\"inlineData\"", captured.Body);
        Assert.Contains("\"systemInstruction\"", captured.Body);
        Assert.DoesNotContain("AIzaSy", captured.Uri!.ToString());
        Assert.Contains(events, e => e.Kind == LlmStreamEventKind.Error && e.ErrorMessage!.Contains("429"));
    }

    [Fact]
    public async Task ToolApprovalCoordinator_AutoApprovePoliciesAndSessionRememberingWork()
    {
        var coordinator = new ToolApprovalCoordinator();

        // AutoApproveReadOnly hanya meloloskan ReadOnly, bukan WorkspaceWrite / ShellExecution
        Assert.True(ToolApprovalCoordinator.IsAutoApprovedByPolicy(ToolApprovalPolicy.AutoApproveReadOnly, ToolRiskCategory.ReadOnly));
        Assert.False(ToolApprovalCoordinator.IsAutoApprovedByPolicy(ToolApprovalPolicy.AutoApproveReadOnly, ToolRiskCategory.WorkspaceWrite));
        Assert.False(ToolApprovalCoordinator.IsAutoApprovedByPolicy(ToolApprovalPolicy.AutoApproveReadOnly, ToolRiskCategory.ShellExecution));

        // AutoApproveWorkspace meloloskan ReadOnly dan WorkspaceWrite, menolak ShellExecution/ExternalMcp
        Assert.True(ToolApprovalCoordinator.IsAutoApprovedByPolicy(ToolApprovalPolicy.AutoApproveWorkspace, ToolRiskCategory.ReadOnly));
        Assert.True(ToolApprovalCoordinator.IsAutoApprovedByPolicy(ToolApprovalPolicy.AutoApproveWorkspace, ToolRiskCategory.WorkspaceWrite));
        Assert.False(ToolApprovalCoordinator.IsAutoApprovedByPolicy(ToolApprovalPolicy.AutoApproveWorkspace, ToolRiskCategory.ShellExecution));
        Assert.False(ToolApprovalCoordinator.IsAutoApprovedByPolicy(ToolApprovalPolicy.AutoApproveWorkspace, ToolRiskCategory.ExternalMcp));

        // AskEveryTime tidak pernah auto-approve
        Assert.False(ToolApprovalCoordinator.IsAutoApprovedByPolicy(ToolApprovalPolicy.AskEveryTime, ToolRiskCategory.ReadOnly));

        // AllowAlwaysForSession mengingat nama tool untuk panggilan berikutnya tanpa prompt ulang
        var promptCount = 0;
        coordinator.ApprovalRequested += prompt =>
        {
            promptCount++;
            coordinator.TryComplete(prompt.RequestId, ToolApprovalDecision.AllowAlwaysForSession);
        };

        var first = await coordinator.RequestApprovalAsync(ToolApprovalPolicy.AskEveryTime, new ToolApprovalPrompt
        {
            ToolName = "write_file",
            RiskCategory = ToolRiskCategory.WorkspaceWrite
        });
        var second = await coordinator.RequestApprovalAsync(ToolApprovalPolicy.AskEveryTime, new ToolApprovalPrompt
        {
            ToolName = "write_file",
            RiskCategory = ToolRiskCategory.WorkspaceWrite
        });

        Assert.True(first);
        Assert.True(second);
        Assert.Equal(1, promptCount);

        // Setelah ResetSessionApprovals, harus meminta izin lagi
        coordinator.ResetSessionApprovals();
        var third = await coordinator.RequestApprovalAsync(ToolApprovalPolicy.AskEveryTime, new ToolApprovalPrompt
        {
            ToolName = "write_file",
            RiskCategory = ToolRiskCategory.WorkspaceWrite
        });
        Assert.True(third);
        Assert.Equal(2, promptCount);
    }

    [Fact]
    public async Task ToolApprovalCoordinator_WithoutUiHandler_DefaultsSafeDeny()
    {
        var coordinator = new ToolApprovalCoordinator();
        var allowed = await coordinator.RequestApprovalAsync(ToolApprovalPolicy.AskEveryTime, new ToolApprovalPrompt
        {
            ToolName = "run_command",
            RiskCategory = ToolRiskCategory.ShellExecution
        });
        Assert.False(allowed);
    }

    [Fact]
    public async Task ToolApprovalCoordinator_CancelAllPending_ResolvesAsDenied()
    {
        var coordinator = new ToolApprovalCoordinator();
        coordinator.ApprovalRequested += _ => { /* sengaja biarkan menunggu */ };

        var task = coordinator.RequestApprovalAsync(ToolApprovalPolicy.AskEveryTime, new ToolApprovalPrompt
        {
            ToolName = "run_command",
            RiskCategory = ToolRiskCategory.ShellExecution
        });

        coordinator.CancelAllPending();
        var allowed = await task;
        Assert.False(allowed);
    }

    [Fact]
    public void WorkspacePathGuard_RejectsSiblingPrefixSpoofingAndEmptyWorkspace()
    {
        var ws = Path.Combine(_tempRoot, "proj");
        var sibling = Path.Combine(_tempRoot, "proj-evil");
        Directory.CreateDirectory(ws);
        Directory.CreateDirectory(sibling);

        // Path sibling dengan awalan nama sama ("proj-evil") wajib ditolak
        var evilFile = Path.Combine(sibling, "steal.txt");
        Assert.False(WorkspacePathGuard.TryResolveSafePath(evilFile, ws, [], out _, out var err));
        Assert.Contains("Access denied", err);

        // Workspace kosong wajib ditolak
        Assert.False(WorkspacePathGuard.TryResolveSafePath("README.md", "", [], out _, out _));
    }

    [Fact]
    public async Task BuiltInToolRegistry_ReadFile_ClampsOutOfRangeLinesAndRejectsMissingFile()
    {
        var ws = Path.Combine(_tempRoot, "ws-read");
        Directory.CreateDirectory(ws);
        File.WriteAllText(Path.Combine(ws, "lines.txt"), "L1\nL2\nL3");

        var registry = new BuiltInToolRegistry();
        Assert.True(registry.TryGetTool("read_file", out var readTool));

        var ok = await readTool.ExecuteAsync(new ToolExecutionRequest
        {
            ToolName = "read_file",
            WorkspacePath = ws,
            ArgumentsJson = JsonSerializer.Serialize(new { path = "lines.txt", start_line = 2, end_line = 999 })
        });
        Assert.True(ok.Success);
        Assert.Contains("2: L2", ok.Output);
        Assert.Contains("3: L3", ok.Output);

        var missing = await readTool.ExecuteAsync(new ToolExecutionRequest
        {
            ToolName = "read_file",
            WorkspacePath = ws,
            ArgumentsJson = JsonSerializer.Serialize(new { path = "does-not-exist.txt" })
        });
        Assert.False(missing.Success);
    }

    [Fact]
    public async Task BuiltInToolRegistry_WriteFile_BlocksOutsideWorkspace()
    {
        var ws = Path.Combine(_tempRoot, "ws-write");
        Directory.CreateDirectory(ws);

        var registry = new BuiltInToolRegistry();
        Assert.True(registry.TryGetTool("write_file", out var writeTool));

        var res = await writeTool.ExecuteAsync(new ToolExecutionRequest
        {
            ToolName = "write_file",
            WorkspacePath = ws,
            ArgumentsJson = JsonSerializer.Serialize(new { path = "../escaped.txt", content = "bad" })
        });
        Assert.False(res.Success);
        Assert.Contains("Access denied", res.Output);
    }

    [Fact]
    public void BuiltInToolRegistry_ExposesSixToolsWithValidJsonSchemas()
    {
        var registry = new BuiltInToolRegistry();
        var defs = registry.GetDefinitions();
        Assert.Equal(6, defs.Count);

        foreach (var def in defs)
        {
            Assert.False(string.IsNullOrWhiteSpace(def.Name));
            Assert.False(string.IsNullOrWhiteSpace(def.Description));
            using var doc = JsonDocument.Parse(def.ParametersSchemaJson);
            Assert.Equal("object", doc.RootElement.GetProperty("type").GetString());
        }
    }

    [Fact]
    public void SessionStoreService_ListFilterDeleteAndReservedFileNameSafety()
    {
        var storage = new PortableStorageService(Path.Combine(_tempRoot, "sess-store"));
        var store = new SessionStoreService(storage);

        var s1 = new ChatSessionRecord { Id = "s1", Title = "Project A Chat", WorkspacePath = @"C:\RepoA" };
        var s2 = new ChatSessionRecord { Id = "s2", Title = "Standalone Chat", WorkspacePath = "" };
        var sReserved = new ChatSessionRecord { Id = "CON", Title = "CON", WorkspacePath = "" };

        store.SaveSession(s1);
        store.SaveSession(s2);
        store.SaveSession(sReserved);

        var all = store.ListSessions();
        Assert.True(all.Count >= 2);

        var repoAOnly = store.ListSessions(@"C:\RepoA");
        Assert.Single(repoAOnly);
        Assert.Equal("s1", repoAOnly[0].Id);

        // Export file untuk judul reserved Windows ("CON") tetap aman tanpa error OS
        var exportedPath = store.ExportToMarkdownFile(sReserved);
        Assert.True(File.Exists(exportedPath));

        store.DeleteSession("s1");
        Assert.Null(store.LoadSession("s1"));
    }

    [Fact]
    public void SessionStoreService_SkipsCorruptedSessionFilesGracefully()
    {
        var storage = new PortableStorageService(Path.Combine(_tempRoot, "sess-corrupt"));
        storage.EnsureDirectories();
        File.WriteAllText(Path.Combine(storage.SessionsDirectory, "broken.json"), "{ not-valid-json");

        var store = new SessionStoreService(storage);
        var sessions = store.ListSessions();
        Assert.Empty(sessions);
        Assert.Null(store.LoadSession("broken"));
    }

    [Fact]
    public void UsageCostService_ClearLedgerResetsAllTotals()
    {
        var storage = new PortableStorageService(Path.Combine(_tempRoot, "usage-clear"));
        var service = new UsageCostService(storage);
        var profile = new ProviderProfile
        {
            Id = "p-clear",
            Name = "Demo",
            DefaultPricing = new ModelPricing { InputPerMillionUsd = 2m, OutputPerMillionUsd = 4m }
        };

        service.RecordUsage("sess-1", profile, "demo-model", new TokenUsageRecord { InputTokens = 1000, OutputTokens = 500 });
        Assert.True(service.GetSummary().AllTime.TotalTokens > 0);

        service.ClearLedger();
        var after = service.GetSummary();
        Assert.Equal(0, after.AllTime.TotalTokens);
        Assert.Equal(0m, after.AllTime.EstimatedCostUsd);
        Assert.Equal(0, after.RequestsToday);
    }

    [Fact]
    public void SecretMasker_MasksGoogleAnthropicOpenRouterAndBearerTokens()
    {
        var sample =
            "OpenAI=sk-proj-AbCdEfGhIjKlMnOpQrStUvWxYz123456 " +
            "Anthropic=sk-ant-api03-SecretValue1234567890 " +
            "Gemini=AIzaSyDummyGoogleApiKey1234567890abcd " +
            "Header: Authorization: Bearer eyJhbGciOiJIUzI1NiJ9.secretpayload";

        var masked = SecretMasker.Mask(sample);

        Assert.DoesNotContain("AbCdEfGhIjKlMnOpQrStUvWxYz123456", masked);
        Assert.DoesNotContain("SecretValue1234567890", masked);
        Assert.DoesNotContain("AIzaSyDummyGoogleApiKey", masked);
        Assert.DoesNotContain("secretpayload", masked);
    }

    [Fact]
    public void ChatListHelper_IgnoresNonListLinesAndHandlesEmptyBullets()
    {
        Assert.False(ChatListHelper.TryContinueList("Plain paragraph", 15, out _, out _));
        Assert.False(ChatListHelper.TryContinueList("", 0, out _, out _));

        // Daftar bernomor berlanjut ke angka berikutnya
        Assert.True(ChatListHelper.TryContinueList("1. First item", 13, out var nextText, out var nextCaret));
        Assert.Equal("1. First item\n2. ", nextText);
        Assert.Equal(nextText.Length, nextCaret);
    }

    [Fact]
    public void ThinkTagStreamSplitter_HandlesUnclosedThinkTagOnFlush()
    {
        var splitter = new ThinkTagStreamSplitter();
        var chunks = new List<(bool IsThought, string Text)>();
        chunks.AddRange(splitter.Push("<think>partial reasoning"));
        chunks.AddRange(splitter.Flush());

        Assert.Contains(chunks, c => c.IsThought && c.Text.Contains("partial reasoning"));
    }

    [Fact]
    public void ModelDescriptor_EffectiveLabel_FallsBackToIdWhenDisplayNameBlank()
    {
        var m1 = new ModelDescriptor { Id = "deepseek-chat", DisplayName = "" };
        var m2 = new ModelDescriptor { Id = "gpt-4.1", DisplayName = "GPT-4.1" };
        Assert.Equal("deepseek-chat", m1.EffectiveLabel);
        Assert.Equal("GPT-4.1", m2.EffectiveLabel);
    }

    [Fact]
    public void AppSettings_DefaultValuesMatchPortableSecurityBaseline()
    {
        var settings = new AppSettings();
        Assert.Equal(AgentMode.Agent, settings.DefaultAgentMode);
        Assert.Equal(ToolApprovalPolicy.AskEveryTime, settings.ApprovalPolicy);
        Assert.True(settings.ShowSetupModalOnStartup);
        Assert.True(settings.AutoCheckUpdatesOnStartup);
        Assert.True(settings.EnableDesktopNotifications);
        Assert.True(settings.EnableNotificationSound);
        Assert.True(settings.NotifyOnlyWhenUnfocused);
        Assert.NotEmpty(settings.SystemPromptPresets);
    }

    [Fact]
    public void ToolDetailsFormatter_TruncatesVeryLongOutputsSafely()
    {
        var huge = new string('A', 20_000);
        var formatted = ToolDetailsFormatter.FormatOutput(huge);
        Assert.True(formatted.Length < huge.Length);
    }

    [Fact]
    public void ActivityTreeBuilder_HandlesEmptyAndMultiToolGroups()
    {
        Assert.Equal("< 1s", ActivityTreeBuilder.FormatDuration(0));
        Assert.Equal("2m 5s", ActivityTreeBuilder.FormatDuration(125));

        var summary = ActivityTreeBuilder.BuildGroupSummary(["explored", "edited", "ran"], 3);
        Assert.False(string.IsNullOrWhiteSpace(summary));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }
}
