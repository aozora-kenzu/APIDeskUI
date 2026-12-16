namespace APIDeskUI.Core.Models.Providers;

// Tingkat penalaran / extended thinking lintas protokol
public enum ReasoningEffortLevel
{
    Off = 0,
    Low = 1,
    Medium = 2,
    High = 3
}

// Preset System Prompt yang dapat dipilih dan diedit oleh pengguna
public sealed class SystemPromptPreset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Default Assistant";
    public string Content { get; set; } = string.Empty;
    public bool IsBuiltIn { get; set; }

    public static List<SystemPromptPreset> CreateDefaults() =>
    [
        new SystemPromptPreset
        {
            Id = "preset-coding-agent",
            Name = "Senior Coding Agent",
            IsBuiltIn = true,
            Content = "You are APIDeskUI, a precise, pragmatic senior software engineering assistant. Inspect files before editing, keep changes minimal and clean, and verify your work with tests when appropriate."
        },
        new SystemPromptPreset
        {
            Id = "preset-concise-chat",
            Name = "Concise Technical Chat",
            IsBuiltIn = true,
            Content = "You are a helpful, direct technical assistant. Give accurate, concise answers with clear code examples."
        },
        new SystemPromptPreset
        {
            Id = "preset-code-reviewer",
            Name = "Security & Code Reviewer",
            IsBuiltIn = true,
            Content = "Review code critically for bugs, race conditions, security vulnerabilities, and maintainability issues. Cite exact file paths and lines."
        }
    ];
}

// Parameter inferensi model (default global maupun override per sesi)
public sealed class ModelParameters
{
    public string SystemPromptPresetId { get; set; } = "preset-coding-agent";
    public string SystemPrompt { get; set; } = "You are APIDeskUI, a precise, pragmatic senior software engineering assistant. Inspect files before editing, keep changes minimal and clean, and verify your work with tests when appropriate.";
    public double Temperature { get; set; } = 0.3;
    public double TopP { get; set; } = 1.0;
    public int MaxOutputTokens { get; set; } = 4096;
    public ReasoningEffortLevel ReasoningEffort { get; set; } = ReasoningEffortLevel.Off;
    public int MaxAgentSteps { get; set; } = 25;

    public ModelParameters Clone() => new()
    {
        SystemPromptPresetId = SystemPromptPresetId,
        SystemPrompt = SystemPrompt,
        Temperature = Temperature,
        TopP = TopP,
        MaxOutputTokens = MaxOutputTokens,
        ReasoningEffort = ReasoningEffort,
        MaxAgentSteps = MaxAgentSteps
    };
}
