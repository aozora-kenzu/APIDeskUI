using APIDeskUI.Core.Models.Agent;
using APIDeskUI.Core.Models.Providers;
using APIDeskUI.Core.Models.Usage;

namespace APIDeskUI.Core.Models;

// Rekam sesi percakapan lokal yang disimpan sebagai JSON di data/sessions/{Id}.json
public sealed class ChatSessionRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "New Session";
    public string WorkspacePath { get; set; } = string.Empty;
    public string ProviderProfileId { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public AgentMode Mode { get; set; } = AgentMode.Agent;
    public ModelParameters? ParametersOverride { get; set; }
    public TokenUsageRecord TotalUsage { get; set; } = new();
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<ChatMessageItem> Messages { get; set; } = [];
}

// Ringkasan ringan sesi untuk daftar sidebar
public sealed class ChatSessionSummary
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string WorkspacePath { get; set; } = string.Empty;
    public string Model { get; set; } = string.Empty;
    public AgentMode Mode { get; set; } = AgentMode.Agent;
    public DateTimeOffset UpdatedAt { get; set; }
    public int MessageCount { get; set; }
    public string FormattedUpdatedAt => UpdatedAt.ToLocalTime().ToString("MM-dd HH:mm");

    public string RelativeTimeDisplay
    {
        get
        {
            var span = DateTimeOffset.UtcNow - UpdatedAt;
            if (span.TotalMinutes < 1) return "now";
            if (span.TotalHours < 1) return $"{Math.Max(1, (int)span.TotalMinutes)}m";
            if (span.TotalDays < 1) return $"{(int)span.TotalHours}h";
            if (span.TotalDays < 30) return $"{(int)span.TotalDays}d";
            return UpdatedAt.ToLocalTime().ToString("MM-dd");
        }
    }
}
