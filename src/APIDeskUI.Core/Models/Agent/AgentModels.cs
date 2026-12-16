using System.Text.Json;

namespace APIDeskUI.Core.Models.Agent;

// Mode interaksi pada composer: Coding Agent penuh atau Chat-Only tanpa tool calling
public enum AgentMode
{
    Agent = 0,
    ChatOnly = 1
}

// Kebijakan persetujuan eksekusi tool (default aman: AskEveryTime)
public enum ToolApprovalPolicy
{
    AskEveryTime = 0,
    AutoApproveReadOnly = 1,
    AutoApproveWorkspace = 2
}

// Kategori risiko tool untuk evaluasi kebijakan persetujuan
public enum ToolRiskCategory
{
    ReadOnly = 0,
    WorkspaceWrite = 1,
    ShellExecution = 2,
    ExternalMcp = 3
}

// Skema definisi satu tool lintas protokol (JSON Schema)
public sealed class ToolDefinition
{
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string ParametersSchemaJson { get; set; } = "{\"type\":\"object\",\"properties\":{}}";
    public ToolRiskCategory RiskCategory { get; set; } = ToolRiskCategory.ReadOnly;
    public string Source { get; set; } = "built-in"; // built-in atau mcp:<server>
}

// Permintaan eksekusi tool dari AgentOrchestrator
public sealed class ToolExecutionRequest
{
    public string ToolCallId { get; init; } = string.Empty;
    public string ToolName { get; init; } = string.Empty;
    public string ArgumentsJson { get; init; } = "{}";
    public string WorkspacePath { get; init; } = string.Empty;
    public IReadOnlyList<string> AllowedDirectories { get; init; } = [];
    public ToolRiskCategory RiskCategory { get; init; } = ToolRiskCategory.ReadOnly;

    public JsonElement ParseArguments()
    {
        if (string.IsNullOrWhiteSpace(ArgumentsJson))
        {
            return JsonDocument.Parse("{}").RootElement.Clone();
        }

        try
        {
            using var doc = JsonDocument.Parse(ArgumentsJson);
            return doc.RootElement.Clone();
        }
        catch
        {
            return JsonDocument.Parse("{}").RootElement.Clone();
        }
    }
}

// Hasil eksekusi tool yang dikembalikan ke LLM dan ditampilkan pada Activity Tree
public sealed class ToolExecutionResult
{
    public bool Success { get; init; }
    public string Output { get; init; } = string.Empty;
    public string? ErrorMessage { get; init; }
    public string? DisplayTitle { get; init; }
    public string? FormattedOutput { get; init; }

    public static ToolExecutionResult Ok(string output, string? displayTitle = null, string? formattedOutput = null) => new()
    {
        Success = true,
        Output = output,
        DisplayTitle = displayTitle,
        FormattedOutput = formattedOutput ?? output
    };

    public static ToolExecutionResult Fail(string errorMessage, string? output = null, string? displayTitle = null) => new()
    {
        Success = false,
        ErrorMessage = errorMessage,
        Output = string.IsNullOrWhiteSpace(output) ? $"Error: {errorMessage}" : output,
        DisplayTitle = displayTitle,
        FormattedOutput = string.IsNullOrWhiteSpace(output) ? $"Error: {errorMessage}" : output
    };
}

// Keputusan pengguna pada permintaan izin eksekusi tool
public enum ToolApprovalDecision
{
    AllowOnce = 0,
    AllowAlwaysForSession = 1,
    Deny = 2
}

// Payload permintaan izin yang ditampilkan di UI Chat
public sealed class ToolApprovalPrompt
{
    public string RequestId { get; init; } = Guid.NewGuid().ToString("N");
    public string ToolCallId { get; init; } = string.Empty;
    public string ToolName { get; init; } = string.Empty;
    public string DisplayTitle { get; init; } = string.Empty;
    public string InputSummary { get; init; } = string.Empty;
    public ToolRiskCategory RiskCategory { get; init; }
}
