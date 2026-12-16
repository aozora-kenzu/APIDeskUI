using System.Collections.Concurrent;
using APIDeskUI.Core.Models.Agent;

namespace APIDeskUI.Core.Services.Agent;

// Mengoordinasikan evaluasi kebijakan persetujuan tool dan jembatan async ke kartu approval UI
public sealed class ToolApprovalCoordinator
{
    private readonly ConcurrentDictionary<string, TaskCompletionSource<ToolApprovalDecision>> _pending = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _sessionApprovedTools = new(StringComparer.OrdinalIgnoreCase);

    public event Action<ToolApprovalPrompt>? ApprovalRequested;

    public static bool IsAutoApprovedByPolicy(ToolApprovalPolicy policy, ToolRiskCategory risk) => policy switch
    {
        ToolApprovalPolicy.AutoApproveWorkspace => risk is ToolRiskCategory.ReadOnly or ToolRiskCategory.WorkspaceWrite,
        ToolApprovalPolicy.AutoApproveReadOnly => risk == ToolRiskCategory.ReadOnly,
        _ => false
    };

    public async Task<bool> RequestApprovalAsync(
        ToolApprovalPolicy policy,
        ToolApprovalPrompt prompt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(prompt);

        if (IsAutoApprovedByPolicy(policy, prompt.RiskCategory) ||
            _sessionApprovedTools.ContainsKey(prompt.ToolName))
        {
            return true;
        }

        var handler = ApprovalRequested;
        if (handler is null)
        {
            // Tanpa handler UI yang mendengarkan, default aman: tolak
            return false;
        }

        var tcs = new TaskCompletionSource<ToolApprovalDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[prompt.RequestId] = tcs;

        using var reg = cancellationToken.Register(() =>
        {
            if (_pending.TryRemove(prompt.RequestId, out var cancelled))
            {
                cancelled.TrySetCanceled(cancellationToken);
            }
        });

        handler.Invoke(prompt);
        var decision = await tcs.Task.ConfigureAwait(false);

        if (decision == ToolApprovalDecision.AllowAlwaysForSession)
        {
            _sessionApprovedTools[prompt.ToolName] = 0;
            return true;
        }

        return decision == ToolApprovalDecision.AllowOnce;
    }

    public bool TryComplete(string requestId, ToolApprovalDecision decision)
    {
        if (string.IsNullOrWhiteSpace(requestId))
        {
            return false;
        }

        if (_pending.TryRemove(requestId, out var tcs))
        {
            return tcs.TrySetResult(decision);
        }

        return false;
    }

    public void ResetSessionApprovals()
    {
        _sessionApprovedTools.Clear();
    }

    public void CancelAllPending()
    {
        foreach (var kv in _pending.ToArray())
        {
            if (_pending.TryRemove(kv.Key, out var tcs))
            {
                tcs.TrySetResult(ToolApprovalDecision.Deny);
            }
        }
    }
}
