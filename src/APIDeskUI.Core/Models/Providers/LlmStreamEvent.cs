using APIDeskUI.Core.Models.Agent;
using APIDeskUI.Core.Models.Usage;

namespace APIDeskUI.Core.Models.Providers;

// Lampiran multimodal (gambar atau file teks) pada pesan pengguna
public sealed class LlmAttachment
{
    public string FilePath { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string MimeType { get; set; } = "application/octet-stream";
    public bool IsImage { get; set; }
    public string? Base64Data { get; set; }
    public string? TextExcerpt { get; set; }
}

// Representasi satu pemanggilan tool dalam riwayat pesan LLM
public sealed class LlmToolCall
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string ArgumentsJson { get; set; } = "{}";
}

// Pesan terstandardisasi untuk semua adapter protokol (OpenAI / Anthropic / Gemini)
public sealed class LlmMessage
{
    public string Role { get; set; } = "user"; // system | user | assistant | tool
    public string Content { get; set; } = string.Empty;
    public string? ReasoningContent { get; set; }
    public List<LlmAttachment> Attachments { get; set; } = [];
    public List<LlmToolCall> ToolCalls { get; set; } = [];
    public string? ToolCallId { get; set; }
    public string? ToolName { get; set; }
    public bool IsToolError { get; set; }
}

// Permintaan inferensi terstandardisasi lintas protokol
public sealed class LlmRequest
{
    public required ProviderProfile Profile { get; init; }
    public required string ModelId { get; init; }
    public string? ApiKey { get; init; }
    public Dictionary<string, string> ResolvedHeaders { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public string SystemPrompt { get; init; } = string.Empty;
    public ModelParameters Parameters { get; init; } = new();
    public List<LlmMessage> Messages { get; init; } = [];
    public List<ToolDefinition> Tools { get; init; } = [];
}

// Jenis event streaming yang dinormalisasi dari seluruh adapter LLM
public enum LlmStreamEventKind
{
    TextDelta = 0,
    ThoughtDelta = 1,
    ToolCallStart = 2,
    ToolCallArgsDelta = 3,
    UsageUpdate = 4,
    Completed = 5,
    Error = 6
}

// Satu unit event streaming dari adapter LLM
public sealed class LlmStreamEvent
{
    public LlmStreamEventKind Kind { get; init; }
    public string? Text { get; init; }
    public int ToolCallIndex { get; init; }
    public string? ToolCallId { get; init; }
    public string? ToolName { get; init; }
    public string? ToolArgumentsDelta { get; init; }
    public TokenUsageRecord? Usage { get; init; }
    public string? FinishReason { get; init; }
    public string? ErrorMessage { get; init; }

    public static LlmStreamEvent TextDelta(string text) => new() { Kind = LlmStreamEventKind.TextDelta, Text = text };
    public static LlmStreamEvent ThoughtDelta(string text) => new() { Kind = LlmStreamEventKind.ThoughtDelta, Text = text };
    public static LlmStreamEvent ToolCallStart(int index, string id, string name) => new()
    {
        Kind = LlmStreamEventKind.ToolCallStart,
        ToolCallIndex = index,
        ToolCallId = id,
        ToolName = name
    };
    public static LlmStreamEvent ToolCallArgsDelta(int index, string argsDelta, string? id = null) => new()
    {
        Kind = LlmStreamEventKind.ToolCallArgsDelta,
        ToolCallIndex = index,
        ToolCallId = id,
        ToolArgumentsDelta = argsDelta
    };
    public static LlmStreamEvent UsageUpdate(TokenUsageRecord usage) => new() { Kind = LlmStreamEventKind.UsageUpdate, Usage = usage };
    public static LlmStreamEvent Completed(string? finishReason = null) => new() { Kind = LlmStreamEventKind.Completed, FinishReason = finishReason };
    public static LlmStreamEvent Error(string message) => new() { Kind = LlmStreamEventKind.Error, ErrorMessage = message };
}

// Hasil uji koneksi endpoint provider
public sealed class ProviderConnectionTestResult
{
    public bool Success { get; init; }
    public int? StatusCode { get; init; }
    public long LatencyMs { get; init; }
    public int ModelCount { get; init; }
    public string Message { get; init; } = string.Empty;
}
