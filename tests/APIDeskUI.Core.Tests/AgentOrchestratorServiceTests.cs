using System.Runtime.CompilerServices;
using APIDeskUI.Core.Models;
using APIDeskUI.Core.Models.Agent;
using APIDeskUI.Core.Models.Providers;
using APIDeskUI.Core.Models.Usage;
using APIDeskUI.Core.Services;
using APIDeskUI.Core.Services.Abstractions;
using APIDeskUI.Core.Services.Agent;
using APIDeskUI.Core.Services.Providers;
using Xunit;

namespace APIDeskUI.Core.Tests;

public sealed class AgentOrchestratorServiceTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "apideskui-orch-" + Guid.NewGuid().ToString("N"));
    private readonly string _workspaceRoot;

    public AgentOrchestratorServiceTests()
    {
        _workspaceRoot = Path.Combine(_tempRoot, "workspace");
        Directory.CreateDirectory(_workspaceRoot);
        File.WriteAllText(Path.Combine(_workspaceRoot, "hello.txt"), "Secret-Free Hello Content");
    }

    [Fact]
    public async Task RunTurnAsync_AgentMode_ExecutesMultiStepToolLoopAndRecordsUsage()
    {
        var storage = new PortableStorageService(_tempRoot);
        var secrets = new DpapiSecretStore(storage);
        var store = new ProviderStoreService(storage, secrets);
        var usageService = new UsageCostService(storage);
        var profile = new ProviderProfile
        {
            Id = "p1",
            Name = "MockProvider",
            Protocol = ApiProtocol.OpenAiCompatible,
            DefaultPricing = new ModelPricing { InputPerMillionUsd = 1m, OutputPerMillionUsd = 2m }
        };

        var stepCalls = 0;
        var fakeAdapter = new ScriptedLlmAdapter(req =>
        {
            stepCalls++;
            if (stepCalls == 1)
            {
                Assert.NotEmpty(req.Tools);
                return
                [
                    LlmStreamEvent.ThoughtDelta("Need to read hello.txt"),
                    LlmStreamEvent.TextDelta("Reading file..."),
                    LlmStreamEvent.ToolCallStart(0, "tc_1", "read_file"),
                    LlmStreamEvent.ToolCallArgsDelta(0, "{\"path\":\"hello.txt\"}", "tc_1"),
                    LlmStreamEvent.UsageUpdate(new TokenUsageRecord { InputTokens = 500, OutputTokens = 50 }),
                    LlmStreamEvent.Completed("tool_calls")
                ];
            }

            // Pastikan hasil tool sudah dikirim kembali ke LLM di step 2
            Assert.Contains(req.Messages, m => m.Role == "tool" && m.Content.Contains("Secret-Free Hello Content"));
            return
            [
                LlmStreamEvent.TextDelta("\nFile contains: Secret-Free Hello Content"),
                LlmStreamEvent.UsageUpdate(new TokenUsageRecord { InputTokens = 700, OutputTokens = 80 }),
                LlmStreamEvent.Completed("stop")
            ];
        });

        var router = new ProviderRouterService(store, [fakeAdapter]);
        var approval = new ToolApprovalCoordinator();
        var orchestrator = new AgentOrchestratorService(router, new BuiltInToolRegistry(), approval, null, usageService);

        var result = await orchestrator.RunTurnAsync(new AgentTurnRequest
        {
            SessionId = "s1",
            Profile = profile,
            ModelId = "mock-model",
            Mode = AgentMode.Agent,
            ApprovalPolicy = ToolApprovalPolicy.AutoApproveReadOnly,
            Parameters = new ModelParameters { MaxAgentSteps = 10 },
            WorkspacePath = _workspaceRoot,
            ConversationHistory = [new LlmMessage { Role = "user", Content = "Read hello.txt" }]
        });

        Assert.True(result.Success);
        Assert.Equal(2, result.StepsExecuted);
        Assert.Contains("Secret-Free Hello Content", result.FinalText);
        Assert.Equal("Need to read hello.txt", result.FinalThinking);
        Assert.Single(result.ToolEvents);
        Assert.Equal("completed", result.ToolEvents[0].Status);
        Assert.Equal(1200, result.TotalUsage.InputTokens);
        Assert.Equal(130, result.TotalUsage.OutputTokens);
        Assert.True(result.TimelineBlocks.Count >= 4); // Thought, Text, ToolCall, Text
    }

    [Fact]
    public async Task RunTurnAsync_ChatOnlyMode_NeverSendsToolsAndStopsAfterOneStep()
    {
        var storage = new PortableStorageService(_tempRoot);
        var store = new ProviderStoreService(storage, new DpapiSecretStore(storage));
        var capturedToolCount = -1;

        var fakeAdapter = new ScriptedLlmAdapter(req =>
        {
            capturedToolCount = req.Tools.Count;
            return
            [
                LlmStreamEvent.TextDelta("Pure chat response."),
                LlmStreamEvent.Completed("stop")
            ];
        });

        var router = new ProviderRouterService(store, [fakeAdapter]);
        var orchestrator = new AgentOrchestratorService(router, new BuiltInToolRegistry(), new ToolApprovalCoordinator());

        var result = await orchestrator.RunTurnAsync(new AgentTurnRequest
        {
            SessionId = "s-chat",
            Profile = new ProviderProfile { Protocol = ApiProtocol.OpenAiCompatible },
            ModelId = "mock-chat",
            Mode = AgentMode.ChatOnly,
            ApprovalPolicy = ToolApprovalPolicy.AskEveryTime,
            Parameters = new ModelParameters(),
            WorkspacePath = _workspaceRoot,
            ConversationHistory = [new LlmMessage { Role = "user", Content = "Explain SOLID" }]
        });

        Assert.True(result.Success);
        Assert.Equal(0, capturedToolCount);
        Assert.Equal(1, result.StepsExecuted);
        Assert.Equal("Pure chat response.", result.FinalText);
    }

    [Fact]
    public async Task RunTurnAsync_AskEveryTime_RespectsUserDenyAndAllowDecisions()
    {
        var storage = new PortableStorageService(_tempRoot);
        var store = new ProviderStoreService(storage, new DpapiSecretStore(storage));

        var step = 0;
        var fakeAdapter = new ScriptedLlmAdapter(req =>
        {
            step++;
            if (step == 1)
            {
                return
                [
                    LlmStreamEvent.ToolCallStart(0, "tc_write", "write_file"),
                    LlmStreamEvent.ToolCallArgsDelta(0, "{\"path\":\"blocked.txt\",\"content\":\"nope\"}", "tc_write"),
                    LlmStreamEvent.Completed("tool_calls")
                ];
            }

            Assert.Contains(req.Messages, m => m.Role == "tool" && m.IsToolError && m.Content.Contains("denied"));
            return
            [
                LlmStreamEvent.TextDelta("Understood, I did not write the file."),
                LlmStreamEvent.Completed("stop")
            ];
        });

        var approval = new ToolApprovalCoordinator();
        approval.ApprovalRequested += prompt => approval.TryComplete(prompt.RequestId, ToolApprovalDecision.Deny);

        var router = new ProviderRouterService(store, [fakeAdapter]);
        var orchestrator = new AgentOrchestratorService(router, new BuiltInToolRegistry(), approval);

        var result = await orchestrator.RunTurnAsync(new AgentTurnRequest
        {
            SessionId = "s-deny",
            Profile = new ProviderProfile { Protocol = ApiProtocol.OpenAiCompatible },
            ModelId = "mock-agent",
            Mode = AgentMode.Agent,
            ApprovalPolicy = ToolApprovalPolicy.AskEveryTime,
            Parameters = new ModelParameters(),
            WorkspacePath = _workspaceRoot,
            ConversationHistory = [new LlmMessage { Role = "user", Content = "Create blocked.txt" }]
        });

        Assert.True(result.Success);
        Assert.False(File.Exists(Path.Combine(_workspaceRoot, "blocked.txt")));
        Assert.Single(result.ToolEvents);
        Assert.Equal("denied", result.ToolEvents[0].Status);
    }

    [Fact]
    public async Task RunTurnAsync_RespectsMaxAgentStepsAndCancellation()
    {
        var storage = new PortableStorageService(_tempRoot);
        var store = new ProviderStoreService(storage, new DpapiSecretStore(storage));

        // Selalu memanggil read_file tanpa henti -> harus berhenti di MaxAgentSteps = 2
        var loopAdapter = new ScriptedLlmAdapter(_ =>
        [
            LlmStreamEvent.ToolCallStart(0, Guid.NewGuid().ToString("N"), "read_file"),
            LlmStreamEvent.ToolCallArgsDelta(0, "{\"path\":\"hello.txt\"}"),
            LlmStreamEvent.Completed("tool_calls")
        ]);

        var router = new ProviderRouterService(store, [loopAdapter]);
        var orchestrator = new AgentOrchestratorService(router, new BuiltInToolRegistry(), new ToolApprovalCoordinator());

        var limitRes = await orchestrator.RunTurnAsync(new AgentTurnRequest
        {
            SessionId = "s-limit",
            Profile = new ProviderProfile { Protocol = ApiProtocol.OpenAiCompatible },
            ModelId = "mock",
            Mode = AgentMode.Agent,
            ApprovalPolicy = ToolApprovalPolicy.AutoApproveReadOnly,
            Parameters = new ModelParameters { MaxAgentSteps = 2 },
            WorkspacePath = _workspaceRoot,
            ConversationHistory = [new LlmMessage { Role = "user", Content = "Loop forever" }]
        });

        Assert.True(limitRes.Success);
        Assert.Equal(2, limitRes.StepsExecuted);
        Assert.Contains("maximum agent step limit: 2", limitRes.FinalText);

        // Uji Cancellation
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelRes = await orchestrator.RunTurnAsync(new AgentTurnRequest
        {
            SessionId = "s-cancel",
            Profile = new ProviderProfile { Protocol = ApiProtocol.OpenAiCompatible },
            ModelId = "mock",
            Mode = AgentMode.Agent,
            ApprovalPolicy = ToolApprovalPolicy.AutoApproveReadOnly,
            Parameters = new ModelParameters(),
            WorkspacePath = _workspaceRoot,
            ConversationHistory = [new LlmMessage { Role = "user", Content = "Cancel me" }]
        }, cancellationToken: cts.Token);

        Assert.False(cancelRes.Success);
        Assert.True(cancelRes.WasCancelled);
    }

    private sealed class ScriptedLlmAdapter : ILlmProviderAdapter
    {
        private readonly Func<LlmRequest, IEnumerable<LlmStreamEvent>> _script;
        public ScriptedLlmAdapter(Func<LlmRequest, IEnumerable<LlmStreamEvent>> script) => _script = script;
        public ApiProtocol Protocol => ApiProtocol.OpenAiCompatible;

        public async IAsyncEnumerable<LlmStreamEvent> StreamChatAsync(
            LlmRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var ev in _script(request))
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Yield();
                yield return ev;
            }
        }

        public Task<IReadOnlyList<ModelDescriptor>> FetchModelsAsync(ProviderProfile p, string? k, IReadOnlyDictionary<string, string> h, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ModelDescriptor>>([]);

        public Task<ProviderConnectionTestResult> TestConnectionAsync(ProviderProfile p, string? k, IReadOnlyDictionary<string, string> h, CancellationToken ct = default) =>
            Task.FromResult(new ProviderConnectionTestResult { Success = true });
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }
}
