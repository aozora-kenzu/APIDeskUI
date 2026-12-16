using APIDeskUI.Core.Models.Agent;

namespace APIDeskUI.Core.Services.Abstractions;

// Abstraksi satu tool yang dapat dieksekusi oleh Coding Agent
public interface IAgentTool
{
    ToolDefinition Definition { get; }

    Task<ToolExecutionResult> ExecuteAsync(
        ToolExecutionRequest request,
        CancellationToken cancellationToken = default);
}
