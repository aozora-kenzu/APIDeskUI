using System.Diagnostics;
using System.Text;
using APIDeskUI.Core.Models;
using APIDeskUI.Core.Models.Agent;
using APIDeskUI.Core.Models.Providers;
using APIDeskUI.Core.Models.Usage;
using APIDeskUI.Core.Services.Mcp;
using APIDeskUI.Core.Services.Providers;

namespace APIDeskUI.Core.Services.Agent;

// Konteks eksekusi satu giliran (turn) pada AgentOrchestratorService
public sealed class AgentTurnRequest
{
    public required string SessionId { get; init; }
    public required ProviderProfile Profile { get; init; }
    public required string ModelId { get; init; }
    public required AgentMode Mode { get; init; }
    public required ToolApprovalPolicy ApprovalPolicy { get; init; }
    public required ModelParameters Parameters { get; init; }
    public required List<LlmMessage> ConversationHistory { get; init; }
    public string WorkspacePath { get; init; } = string.Empty;
    public IReadOnlyList<string> AllowedDirectories { get; init; } = [];
    public string? WorkspaceInstructionsPreview { get; init; }
}

// Callback real-time untuk menyinkronkan UI Chat (TimelineBlocks, ActivityTree, Usage) selama turn berjalan
public sealed class AgentTurnCallbacks
{
    public Action<string>? OnTextDelta { get; init; }
    public Action<string>? OnThoughtDelta { get; init; }
    public Action<ChatToolEvent>? OnToolStarted { get; init; }
    public Action<ChatToolEvent>? OnToolUpdated { get; init; }
    public Action<TokenUsageRecord>? OnUsageUpdated { get; init; }
    public Action<string>? OnStatusChanged { get; init; }
}

// Hasil lengkap satu giliran eksekusi Agent / Chat-Only
public sealed class AgentTurnResult
{
    public bool Success { get; init; }
    public bool WasCancelled { get; init; }
    public string? ErrorMessage { get; init; }
    public string FinalText { get; init; } = string.Empty;
    public string FinalThinking { get; init; } = string.Empty;
    public int StepsExecuted { get; init; }
    public double DurationSeconds { get; init; }
    public TokenUsageRecord TotalUsage { get; init; } = new();
    public List<ChatToolEvent> ToolEvents { get; init; } = [];
    public List<ChatTimelineBlock> TimelineBlocks { get; init; } = [];
}

// Mesin orkestrasi ReAct loop untuk Coding Agent + mode Chat-Only lintas protokol Custom API
public sealed class AgentOrchestratorService
{
    private readonly ProviderRouterService _router;
    private readonly BuiltInToolRegistry _builtInTools;
    private readonly McpRuntimeManager? _mcpManager;
    private readonly ToolApprovalCoordinator _approvalCoordinator;
    private readonly UsageCostService? _usageCostService;
    private readonly LogService? _logService;

    public AgentOrchestratorService(
        ProviderRouterService router,
        BuiltInToolRegistry builtInTools,
        ToolApprovalCoordinator approvalCoordinator,
        McpRuntimeManager? mcpManager = null,
        UsageCostService? usageCostService = null,
        LogService? logService = null)
    {
        _router = router ?? throw new ArgumentNullException(nameof(router));
        _builtInTools = builtInTools ?? throw new ArgumentNullException(nameof(builtInTools));
        _approvalCoordinator = approvalCoordinator ?? throw new ArgumentNullException(nameof(approvalCoordinator));
        _mcpManager = mcpManager;
        _usageCostService = usageCostService;
        _logService = logService;
    }

    public async Task<AgentTurnResult> RunTurnAsync(
        AgentTurnRequest request,
        AgentTurnCallbacks? callbacks = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var sw = Stopwatch.StartNew();
        var workingMessages = request.ConversationHistory.ToList();
        var activeTools = BuildActiveTools(request);
        var systemPrompt = BuildEffectiveSystemPrompt(request, activeTools);

        var maxSteps = request.Mode == AgentMode.ChatOnly
            ? 1
            : Math.Clamp(request.Parameters.MaxAgentSteps, 1, 50);

        var allText = new StringBuilder();
        var allThought = new StringBuilder();
        var toolEvents = new List<ChatToolEvent>();
        var timelineBlocks = new List<ChatTimelineBlock>();
        var accumulatedUsage = new TokenUsageRecord();
        var stepsExecuted = 0;

        try
        {
            for (var step = 1; step <= maxSteps; step++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                stepsExecuted = step;

                callbacks?.OnStatusChanged?.Invoke(
                    request.Mode == AgentMode.Agent && step > 1
                        ? $"Thinking (step {step}/{maxSteps})..."
                        : "Streaming response...");

                var llmRequest = new LlmRequest
                {
                    Profile = request.Profile,
                    ModelId = request.ModelId,
                    SystemPrompt = systemPrompt,
                    Parameters = request.Parameters,
                    Messages = workingMessages,
                    Tools = activeTools
                };

                var stepText = new StringBuilder();
                var stepThought = new StringBuilder();
                var pendingCalls = new Dictionary<int, (string Id, string Name, StringBuilder Args)>();
                TokenUsageRecord? stepUsage = null;
                string? streamError = null;

                await foreach (var ev in _router.StreamChatAsync(llmRequest, cancellationToken).ConfigureAwait(false))
                {
                    switch (ev.Kind)
                    {
                        case LlmStreamEventKind.ThoughtDelta when !string.IsNullOrEmpty(ev.Text):
                            stepThought.Append(ev.Text);
                            allThought.Append(ev.Text);
                            AppendOrExtendBlock(timelineBlocks, ChatTimelineBlockKind.Thought, ev.Text);
                            callbacks?.OnThoughtDelta?.Invoke(ev.Text);
                            break;

                        case LlmStreamEventKind.TextDelta when !string.IsNullOrEmpty(ev.Text):
                            stepText.Append(ev.Text);
                            allText.Append(ev.Text);
                            AppendOrExtendBlock(timelineBlocks, ChatTimelineBlockKind.Text, ev.Text);
                            callbacks?.OnTextDelta?.Invoke(ev.Text);
                            break;

                        case LlmStreamEventKind.ToolCallStart:
                            var startId = string.IsNullOrWhiteSpace(ev.ToolCallId)
                                ? $"call_{step}_{ev.ToolCallIndex}"
                                : ev.ToolCallId;
                            if (!pendingCalls.TryGetValue(ev.ToolCallIndex, out var existing))
                            {
                                pendingCalls[ev.ToolCallIndex] = (startId, ev.ToolName ?? string.Empty, new StringBuilder());
                            }
                            else
                            {
                                var mergedName = string.IsNullOrWhiteSpace(ev.ToolName) ? existing.Name : ev.ToolName;
                                pendingCalls[ev.ToolCallIndex] = (existing.Id, mergedName, existing.Args);
                            }
                            break;

                        case LlmStreamEventKind.ToolCallArgsDelta:
                            if (!pendingCalls.TryGetValue(ev.ToolCallIndex, out var target))
                            {
                                target = (ev.ToolCallId ?? $"call_{step}_{ev.ToolCallIndex}", string.Empty, new StringBuilder());
                                pendingCalls[ev.ToolCallIndex] = target;
                            }
                            if (!string.IsNullOrEmpty(ev.ToolArgumentsDelta))
                            {
                                target.Args.Append(ev.ToolArgumentsDelta);
                            }
                            break;

                        case LlmStreamEventKind.UsageUpdate when ev.Usage is not null:
                            stepUsage = ev.Usage.Clone();
                            break;

                        case LlmStreamEventKind.Error:
                            streamError = ev.ErrorMessage ?? "Unknown provider error";
                            break;
                    }

                    if (!string.IsNullOrEmpty(streamError))
                    {
                        break;
                    }
                }

                // Catat penggunaan token & biaya per step
                if (stepUsage is not null)
                {
                    if (_usageCostService is not null)
                    {
                        stepUsage = _usageCostService.RecordUsage(request.SessionId, request.Profile, request.ModelId, stepUsage);
                    }
                    else
                    {
                        var pricing = UsageCostService.ResolveEffectivePricing(request.Profile, request.ModelId);
                        stepUsage.EstimatedCostUsd = UsageCostService.CalculateCostUsd(stepUsage, pricing);
                    }

                    accumulatedUsage.Add(stepUsage);
                    callbacks?.OnUsageUpdated?.Invoke(accumulatedUsage.Clone());
                }

                if (!string.IsNullOrEmpty(streamError))
                {
                    sw.Stop();
                    return new AgentTurnResult
                    {
                        Success = false,
                        ErrorMessage = SecretMasker.Mask(streamError),
                        FinalText = allText.ToString(),
                        FinalThinking = allThought.ToString(),
                        StepsExecuted = stepsExecuted,
                        DurationSeconds = sw.Elapsed.TotalSeconds,
                        TotalUsage = accumulatedUsage,
                        ToolEvents = toolEvents,
                        TimelineBlocks = timelineBlocks
                    };
                }

                var finalizedCalls = pendingCalls
                    .OrderBy(static kv => kv.Key)
                    .Select(static kv => new LlmToolCall
                    {
                        Id = kv.Value.Id,
                        Name = kv.Value.Name,
                        ArgumentsJson = kv.Value.Args.Length == 0 ? "{}" : kv.Value.Args.ToString()
                    })
                    .Where(static tc => !string.IsNullOrWhiteSpace(tc.Name))
                    .ToList();

                // Jika tidak ada tool call atau sedang mode Chat-Only -> selesai!
                if (request.Mode == AgentMode.ChatOnly || finalizedCalls.Count == 0)
                {
                    sw.Stop();
                    return new AgentTurnResult
                    {
                        Success = true,
                        FinalText = allText.ToString(),
                        FinalThinking = allThought.ToString(),
                        StepsExecuted = stepsExecuted,
                        DurationSeconds = sw.Elapsed.TotalSeconds,
                        TotalUsage = accumulatedUsage,
                        ToolEvents = toolEvents,
                        TimelineBlocks = timelineBlocks
                    };
                }

                // Tambahkan pesan assistant dengan tool_calls ke riwayat loop
                workingMessages.Add(new LlmMessage
                {
                    Role = "assistant",
                    Content = stepText.ToString(),
                    ReasoningContent = stepThought.Length > 0 ? stepThought.ToString() : null,
                    ToolCalls = finalizedCalls
                });

                // Eksekusi setiap tool call berurutan melalui Approval Gate
                foreach (var call in finalizedCalls)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var risk = ResolveToolRisk(call.Name);
                    var kind = ResolveToolKind(call.Name);
                    var inputSummary = ToolDetailsFormatter.FormatInput(call.ArgumentsJson);
                    var initialTitle = BuildInitialToolTitle(call.Name, call.ArgumentsJson);

                    var toolEvent = new ChatToolEvent
                    {
                        ToolCallId = call.Id,
                        Title = initialTitle,
                        Kind = kind,
                        Status = "pending",
                        InputSummary = inputSummary,
                        OutputSummary = string.Empty
                    };
                    toolEvents.Add(toolEvent);
                    timelineBlocks.Add(new ChatTimelineBlock
                    {
                        Kind = ChatTimelineBlockKind.ToolCall,
                        ToolEvent = toolEvent
                    });
                    callbacks?.OnToolStarted?.Invoke(toolEvent);

                    // 1. Approval Gate
                    callbacks?.OnStatusChanged?.Invoke($"Waiting approval for {call.Name}...");
                    var approved = await _approvalCoordinator.RequestApprovalAsync(
                        request.ApprovalPolicy,
                        new ToolApprovalPrompt
                        {
                            ToolCallId = call.Id,
                            ToolName = call.Name,
                            DisplayTitle = initialTitle,
                            InputSummary = inputSummary,
                            RiskCategory = risk
                        },
                        cancellationToken).ConfigureAwait(false);

                    ToolExecutionResult execResult;
                    if (!approved)
                    {
                        execResult = ToolExecutionResult.Fail("Tool execution denied by user.", displayTitle: initialTitle);
                        toolEvent.Status = "denied";
                        toolEvent.OutputSummary = execResult.Output;
                        callbacks?.OnToolUpdated?.Invoke(toolEvent);
                    }
                    else
                    {
                        toolEvent.Status = "running";
                        callbacks?.OnStatusChanged?.Invoke($"Running {initialTitle}...");
                        callbacks?.OnToolUpdated?.Invoke(toolEvent);

                        execResult = await ExecuteSingleToolAsync(request, call, risk, cancellationToken).ConfigureAwait(false);

                        if (!string.IsNullOrWhiteSpace(execResult.DisplayTitle))
                        {
                            toolEvent.Title = execResult.DisplayTitle;
                        }
                        toolEvent.Status = execResult.Success ? "completed" : "failed";
                        toolEvent.OutputSummary = ToolDetailsFormatter.FormatOutput(execResult.FormattedOutput ?? execResult.Output);
                        callbacks?.OnToolUpdated?.Invoke(toolEvent);
                    }

                    workingMessages.Add(new LlmMessage
                    {
                        Role = "tool",
                        ToolCallId = call.Id,
                        ToolName = call.Name,
                        Content = SecretMasker.Mask(execResult.Output),
                        IsToolError = !execResult.Success
                    });
                }
            }

            // Mencapai batas MaxAgentSteps
            var limitNote = $"\n\n*(Reached maximum agent step limit: {maxSteps}. Increase Max Agent Steps in Parameters if needed.)*";
            allText.Append(limitNote);
            AppendOrExtendBlock(timelineBlocks, ChatTimelineBlockKind.Text, limitNote);
            callbacks?.OnTextDelta?.Invoke(limitNote);

            sw.Stop();
            return new AgentTurnResult
            {
                Success = true,
                FinalText = allText.ToString(),
                FinalThinking = allThought.ToString(),
                StepsExecuted = stepsExecuted,
                DurationSeconds = sw.Elapsed.TotalSeconds,
                TotalUsage = accumulatedUsage,
                ToolEvents = toolEvents,
                TimelineBlocks = timelineBlocks
            };
        }
        catch (OperationCanceledException)
        {
            sw.Stop();
            _logService?.Info("Agent", "Turn cancelled by user.");
            return new AgentTurnResult
            {
                Success = false,
                WasCancelled = true,
                ErrorMessage = "Cancelled by user.",
                FinalText = allText.ToString(),
                FinalThinking = allThought.ToString(),
                StepsExecuted = stepsExecuted,
                DurationSeconds = sw.Elapsed.TotalSeconds,
                TotalUsage = accumulatedUsage,
                ToolEvents = toolEvents,
                TimelineBlocks = timelineBlocks
            };
        }
        catch (Exception ex)
        {
            sw.Stop();
            var masked = SecretMasker.Mask(ex.Message);
            _logService?.Error("Agent", $"Unhandled turn failure: {masked}");
            return new AgentTurnResult
            {
                Success = false,
                ErrorMessage = masked,
                FinalText = allText.ToString(),
                FinalThinking = allThought.ToString(),
                StepsExecuted = stepsExecuted,
                DurationSeconds = sw.Elapsed.TotalSeconds,
                TotalUsage = accumulatedUsage,
                ToolEvents = toolEvents,
                TimelineBlocks = timelineBlocks
            };
        }
    }

    private async Task<ToolExecutionResult> ExecuteSingleToolAsync(
        AgentTurnRequest request,
        LlmToolCall call,
        ToolRiskCategory risk,
        CancellationToken cancellationToken)
    {
        if (_builtInTools.TryGetTool(call.Name, out var builtIn))
        {
            return await builtIn.ExecuteAsync(new ToolExecutionRequest
            {
                ToolCallId = call.Id,
                ToolName = call.Name,
                ArgumentsJson = call.ArgumentsJson,
                WorkspacePath = request.WorkspacePath,
                AllowedDirectories = request.AllowedDirectories,
                RiskCategory = risk
            }, cancellationToken).ConfigureAwait(false);
        }

        if (_mcpManager is not null && _mcpManager.IsMcpTool(call.Name))
        {
            return await _mcpManager.ExecuteToolAsync(call.Name, call.ArgumentsJson, cancellationToken).ConfigureAwait(false);
        }

        return ToolExecutionResult.Fail($"Unknown tool '{call.Name}'.");
    }

    private List<ToolDefinition> BuildActiveTools(AgentTurnRequest request)
    {
        if (request.Mode == AgentMode.ChatOnly)
        {
            return [];
        }

        var list = new List<ToolDefinition>();
        if (!string.IsNullOrWhiteSpace(request.WorkspacePath) || request.AllowedDirectories.Count > 0)
        {
            list.AddRange(_builtInTools.GetDefinitions());
        }

        if (_mcpManager is not null)
        {
            list.AddRange(_mcpManager.GetActiveToolDefinitions());
        }

        return list;
    }

    private static string BuildEffectiveSystemPrompt(AgentTurnRequest request, IReadOnlyList<ToolDefinition> activeTools)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(request.Parameters.SystemPrompt))
        {
            sb.AppendLine(request.Parameters.SystemPrompt.Trim());
        }

        if (request.Mode == AgentMode.Agent && !string.IsNullOrWhiteSpace(request.WorkspacePath))
        {
            sb.AppendLine();
            sb.AppendLine("## Active Workspace Context");
            sb.AppendLine($"- Workspace root: `{request.WorkspacePath}`");
            if (activeTools.Count > 0)
            {
                sb.AppendLine($"- Available tools: {string.Join(", ", activeTools.Select(static t => t.Name))}");
            }

            if (!string.IsNullOrWhiteSpace(request.WorkspaceInstructionsPreview))
            {
                sb.AppendLine();
                sb.AppendLine("## Workspace Instructions");
                sb.AppendLine(request.WorkspaceInstructionsPreview.Trim());
            }
        }

        return sb.ToString().Trim();
    }

    private ToolRiskCategory ResolveToolRisk(string toolName)
    {
        if (_builtInTools.TryGetTool(toolName, out var tool))
        {
            return tool.Definition.RiskCategory;
        }

        return ToolRiskCategory.ExternalMcp;
    }

    private static string ResolveToolKind(string toolName) => toolName.ToLowerInvariant() switch
    {
        "read_file" or "list_directory" => "read",
        "search_files" => "search",
        "write_file" or "edit_file" => "edit",
        "run_command" => "execute",
        _ => "mcp"
    };

    private static string BuildInitialToolTitle(string toolName, string argsJson)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(string.IsNullOrWhiteSpace(argsJson) ? "{}" : argsJson);
            var root = doc.RootElement;
            if (root.ValueKind == System.Text.Json.JsonValueKind.Object)
            {
                if (root.TryGetProperty("path", out var p) && p.ValueKind == System.Text.Json.JsonValueKind.String && !string.IsNullOrWhiteSpace(p.GetString()))
                {
                    return $"{toolName} {p.GetString()}";
                }
                if (root.TryGetProperty("command", out var c) && c.ValueKind == System.Text.Json.JsonValueKind.String && !string.IsNullOrWhiteSpace(c.GetString()))
                {
                    var cmd = c.GetString()!.Trim();
                    return $"{toolName} {(cmd.Length > 52 ? cmd[..52] + "..." : cmd)}";
                }
                if (root.TryGetProperty("query", out var q) && q.ValueKind == System.Text.Json.JsonValueKind.String && !string.IsNullOrWhiteSpace(q.GetString()))
                {
                    return $"{toolName} \"{q.GetString()}\"";
                }
            }
        }
        catch { }

        return toolName;
    }

    private static void AppendOrExtendBlock(List<ChatTimelineBlock> blocks, ChatTimelineBlockKind kind, string delta)
    {
        if (blocks.Count > 0 && blocks[^1].Kind == kind)
        {
            blocks[^1].Text += delta;
        }
        else
        {
            blocks.Add(new ChatTimelineBlock { Kind = kind, Text = delta });
        }
    }
}
